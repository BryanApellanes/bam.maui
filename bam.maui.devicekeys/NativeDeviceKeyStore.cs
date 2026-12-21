using Bam.Encryption.DeviceKeys;

namespace Bam.Maui.DeviceKeys;

/// <summary>
/// <see cref="IDeviceKeyStore"/> over the device's key hardware: the Android Keystore (StrongBox, then the TEE) or the
/// Apple Secure Enclave (bam.maui#27).  Keys are P-256, sign SHA-256 with DER signatures, and never leave the hardware:
/// there is no export path.  Aliases are scoped by <see cref="DeviceKeyId.Scope"/>; <see cref="DeleteAsync"/> is
/// idempotent; a key the OS removed (a new fingerprint, the lock screen turned off) is
/// <see cref="DeviceKeyErrorCategory.KeyInvalidated"/>.  Create one with <see cref="ForThisDevice"/>.
/// </summary>
public sealed class NativeDeviceKeyStore : IDeviceKeyStore
{
    private readonly INativeKeyPlatform _platform;
    private readonly TimeProvider _clock;

    internal NativeDeviceKeyStore(INativeKeyPlatform platform, TimeProvider clock)
    {
        _platform = platform ?? throw new ArgumentNullException(nameof(platform));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    /// <summary>The store for the device the app runs on, or null where there is none (Windows has
    /// <see cref="WindowsTpmDeviceKeyStore"/> in bam.encryption).</summary>
    /// <returns>The Android Keystore or Secure Enclave store, or null.</returns>
    public static NativeDeviceKeyStore? ForThisDevice()
    {
#if ANDROID
        return OperatingSystem.IsAndroidVersionAtLeast(23) ? new NativeDeviceKeyStore(new AndroidKeystorePlatform(), TimeProvider.System) : null;
#elif IOS || MACCATALYST
        return new NativeDeviceKeyStore(new SecureEnclavePlatform(), TimeProvider.System);
#else
        return null;
#endif
    }

    /// <inheritdoc />
    public Task<DeviceKeyCapabilities> GetCapabilitiesAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        NativeKeyPlatformCapabilities probe;
        try
        {
            probe = _platform.Probe();
        }
        catch (NativeKeyException ex)
        {
            return Task.FromResult(Unsupported(ex.Message));
        }
        if (!probe.HasHardware)
        {
            return Task.FromResult(Unsupported(probe.Reason ?? "This device has no key hardware."));
        }
        return Task.FromResult(new DeviceKeyCapabilities
        {
            IsSupported = true,
            Protection = Best(probe),
            SupportedAccess = probe.SupportedAccess,
            SupportsAttestation = probe.SupportsAttestation
        });
    }

    /// <inheritdoc />
    public Task<DeviceKeyResult<DeviceKeyInfo>> CreateAsync(DeviceKeyCreateRequest request, CancellationToken cancellationToken = default)
    {
        NativeKeyPlatformCapabilities probe;
        try
        {
            probe = _platform.Probe();
        }
        catch (NativeKeyException ex)
        {
            return Task.FromResult(Failed<DeviceKeyInfo>(ex));
        }
        if (!probe.HasHardware)
        {
            return Task.FromResult(DeviceKeyResult<DeviceKeyInfo>.Failure(DeviceKeyErrorCategory.NotSupported, probe.Reason ?? "This device has no key hardware."));
        }
        DeviceKeyResult<DeviceKeyInfo>? refused = DeviceKeyRequests.CheckCreate<DeviceKeyInfo>(request, probe.SupportedAccess, Best(probe), cancellationToken, false);
        if (refused != null)
        {
            return Task.FromResult(refused);
        }
        if (request.AttestationChallenge is { Length: > 0 } && !probe.SupportsAttestation)
        {
            return Task.FromResult(DeviceKeyResult<DeviceKeyInfo>.Failure(DeviceKeyErrorCategory.NotSupported, "This store can't attest its keys."));
        }
        DeviceKeyId id = new DeviceKeyId(request.Scope, request.Alias ?? DeviceKeyId.NewAlias());
        string name = NativeKeyAlias.For(id);
        try
        {
            if (_platform.Find(name) is not null)
            {
                return Task.FromResult(DeviceKeyResult<DeviceKeyInfo>.Failure(DeviceKeyErrorCategory.AlreadyExists, $"A key '{id.Alias}' already exists in scope '{id.Scope}'."));
            }
            NativeKeyMaterial material = Generate(name, request, probe);
            if (!NativeProtection.Meets(material.Protection, request.MinimumProtection))
            {
                // The platform made the key somewhere weaker than it said it would: never hand that key out.
                _platform.Delete(name);
                return Task.FromResult(DeviceKeyResult<DeviceKeyInfo>.Failure(DeviceKeyErrorCategory.NotSupported, $"The key was made with {material.Protection} protection; the request needs at least {request.MinimumProtection}."));
            }
            return Task.FromResult(Describe(id, material, request.AttestationChallenge is { Length: > 0 }));
        }
        catch (NativeKeyException ex)
        {
            return Task.FromResult(Failed<DeviceKeyInfo>(ex));
        }
    }

    /// <inheritdoc />
    public async Task<DeviceKeyResult<DeviceKeySignature>> SignAsync(DeviceKeyId id, byte[] data, string? promptReason = null, CancellationToken cancellationToken = default)
    {
        DeviceKeyResult<DeviceKeySignature>? refused = DeviceKeyRequests.CheckSign<DeviceKeySignature>(id, data, cancellationToken, false);
        if (refused != null)
        {
            return refused;
        }
        string name = NativeKeyAlias.For(id);
        try
        {
            byte[] der = await _platform.SignAsync(name, data, promptReason, cancellationToken).ConfigureAwait(false);
            if (!DerEcdsaSignature.IsValidP256(der))
            {
                return DeviceKeyResult<DeviceKeySignature>.Failure(DeviceKeyErrorCategory.PlatformFailure, "The platform returned a signature that isn't a DER P-256 ECDSA signature.");
            }
            return DeviceKeyResult<DeviceKeySignature>.Success(new DeviceKeySignature { Id = id, Der = der });
        }
        catch (NativeKeyException ex) when (ex.Failure == NativeKeyFailure.KeyNotFound)
        {
            return DeviceKeyRequests.NotFound<DeviceKeySignature>(id);
        }
        catch (NativeKeyException ex)
        {
            return Failed<DeviceKeySignature>(ex);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return DeviceKeyResult<DeviceKeySignature>.Failure(DeviceKeyErrorCategory.Cancelled, "Signing was cancelled.");
        }
    }

    /// <inheritdoc />
    public Task<DeviceKeyResult<DeviceKeyInfo>> GetAsync(DeviceKeyId id, CancellationToken cancellationToken = default)
    {
        DeviceKeyResult<DeviceKeyInfo>? refused = DeviceKeyRequests.CheckId<DeviceKeyInfo>(id, cancellationToken, false);
        if (refused != null)
        {
            return Task.FromResult(refused);
        }
        try
        {
            NativeKeyMaterial? material = _platform.Find(NativeKeyAlias.For(id));
            return Task.FromResult(material is null ? DeviceKeyRequests.NotFound<DeviceKeyInfo>(id) : Describe(id, material, false));
        }
        catch (NativeKeyException ex)
        {
            return Task.FromResult(Failed<DeviceKeyInfo>(ex));
        }
    }

    /// <inheritdoc />
    public Task<DeviceKeyResult<IReadOnlyList<DeviceKeyInfo>>> ListAsync(string scope, CancellationToken cancellationToken = default)
    {
        DeviceKeyResult<IReadOnlyList<DeviceKeyInfo>>? refused = DeviceKeyRequests.CheckScope<IReadOnlyList<DeviceKeyInfo>>(scope, cancellationToken, false);
        if (refused != null)
        {
            return Task.FromResult(refused);
        }
        try
        {
            List<DeviceKeyInfo> keys = new List<DeviceKeyInfo>();
            foreach (string name in _platform.Names(NativeKeyAlias.ScopePrefix(scope)))
            {
                // A name this store didn't make, or a key removed between the listing and the read, is skipped.
                if (!NativeKeyAlias.TryParse(name, out DeviceKeyId? id) || id is null || id.Scope != scope)
                {
                    continue;
                }
                NativeKeyMaterial? material = _platform.Find(name);
                if (material is not null && Describe(id, material, false) is { Succeeded: true, Value: { } info })
                {
                    keys.Add(info);
                }
            }
            IReadOnlyList<DeviceKeyInfo> sorted = keys
                .OrderBy(info => info.CreatedUtc)
                .ThenBy(info => info.Id.Alias, StringComparer.Ordinal)
                .ToList();
            return Task.FromResult(DeviceKeyResult<IReadOnlyList<DeviceKeyInfo>>.Success(sorted));
        }
        catch (NativeKeyException ex)
        {
            return Task.FromResult(Failed<IReadOnlyList<DeviceKeyInfo>>(ex));
        }
    }

    /// <inheritdoc />
    public Task<DeviceKeyResult<bool>> DeleteAsync(DeviceKeyId id, CancellationToken cancellationToken = default)
    {
        DeviceKeyResult<bool>? refused = DeviceKeyRequests.CheckId<bool>(id, cancellationToken, false);
        if (refused != null)
        {
            return Task.FromResult(refused);
        }
        try
        {
            return Task.FromResult(DeviceKeyResult<bool>.Success(_platform.Delete(NativeKeyAlias.For(id))));
        }
        catch (NativeKeyException ex) when (ex.Failure == NativeKeyFailure.KeyNotFound)
        {
            return Task.FromResult(DeviceKeyResult<bool>.Success(false));
        }
        catch (NativeKeyException ex)
        {
            return Task.FromResult(Failed<bool>(ex));
        }
    }

    // StrongBox first, then the TEE, unless the request needs StrongBox; never below what it asks for.
    private NativeKeyMaterial Generate(string name, DeviceKeyCreateRequest request, NativeKeyPlatformCapabilities probe)
    {
        NativeAccessPolicy policy = NativeAccessPolicy.For(request.Access);
        byte[]? challenge = request.AttestationChallenge is { Length: > 0 } ? request.AttestationChallenge : null;
        IReadOnlyList<bool> attempts = NativeProtection.Attempts(request.MinimumProtection, probe.HasStrongBox);
        if (attempts.Count == 0)
        {
            throw new NativeKeyException(NativeKeyFailure.NotAvailable, "This device has no StrongBox.");
        }
        NativeKeyException? last = null;
        for (int i = 0; i < attempts.Count; i++)
        {
            try
            {
                return _platform.Generate(name, policy, attempts[i], challenge, _clock.GetUtcNow());
            }
            catch (NativeKeyException ex) when (ex.Failure == NativeKeyFailure.NotAvailable && i < attempts.Count - 1)
            {
                // StrongBox turned out to be unavailable (busy, or missing a feature): try the TEE.
                last = ex;
            }
        }
        throw last ?? new NativeKeyException(NativeKeyFailure.Other, "No key was made.");
    }

    private static DeviceKeyResult<DeviceKeyInfo> Describe(DeviceKeyId id, NativeKeyMaterial material, bool attested)
    {
        DeviceKeyResult<byte[]> spki = material.Format == NativePublicKeyFormat.UncompressedPoint
            ? CanonicalSpki.FromUncompressedPoint(material.PublicKey)
            : CanonicalSpki.Canonicalize(material.PublicKey);
        if (!spki.Succeeded || spki.Value is null)
        {
            return DeviceKeyResult<DeviceKeyInfo>.Failure(DeviceKeyErrorCategory.PlatformFailure, "The platform returned a public key that isn't P-256.");
        }
        DeviceKeyAttestation? attestation = attested && material.AttestationCertificates is { Count: > 0 } certificates
            ? new DeviceKeyAttestation { Format = DeviceKeyAttestation.AndroidKey, Certificates = certificates }
            : null;
        return DeviceKeyResult<DeviceKeyInfo>.Success(CanonicalSpki.Describe(id, spki.Value, material.CreatedUtc, material.Protection, material.Access, attestation));
    }

    private static DeviceKeyProtection Best(NativeKeyPlatformCapabilities probe)
    {
        return probe.HasStrongBox ? DeviceKeyProtection.StrongBox : DeviceKeyProtection.Hardware;
    }

    private static DeviceKeyCapabilities Unsupported(string reason)
    {
        return new DeviceKeyCapabilities { IsSupported = false, Protection = DeviceKeyProtection.Hardware, Reason = reason };
    }

    private static DeviceKeyResult<T> Failed<T>(NativeKeyException ex)
    {
        return DeviceKeyResult<T>.Failure(NativeKeyErrors.Categorize(ex.Failure), ex.Message);
    }
}
