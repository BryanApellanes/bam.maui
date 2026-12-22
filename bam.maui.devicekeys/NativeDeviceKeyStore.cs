using Bam.Encryption.DeviceKeys;

namespace Bam.Maui.DeviceKeys;

/// <summary>
/// <see cref="IDeviceKeyStore"/> over the device's key hardware: the Android Keystore (StrongBox, then the TEE) or the
/// Apple Secure Enclave (bam.maui#27).  Keys are P-256, sign SHA-256 with DER signatures, and never leave the hardware:
/// there is no export path.  Aliases are scoped by <see cref="DeviceKeyId.Scope"/>; <see cref="DeleteAsync"/> is
/// idempotent; a key the OS removed or disabled (a new fingerprint, the lock screen turned off) is
/// <see cref="DeviceKeyErrorCategory.KeyInvalidated"/>.  Create one with <see cref="ForThisDevice"/>.
/// </summary>
/// <remarks>
/// Creating a key runs on the caller's thread and can take a second or more on StrongBox: call it off the UI thread.
/// Signing shows the system prompt where the key needs one and may be called from any thread.
/// </remarks>
public sealed class NativeDeviceKeyStore : IDeviceKeyStore
{
    // One app holds one key store, so a create's find-then-make is serialised across every instance: two creates of
    // one alias give one key and one AlreadyExists, as the reference stores do.
    private static readonly Lock CreateGate = new Lock();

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
        NativeKeyPlatformCapabilities probe;
        try
        {
            probe = _platform.Probe();
        }
        catch (Exception ex)
        {
            return Task.FromResult(Unsupported(ex is NativeKeyException ? ex.Message : "The key store couldn't be reached."));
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
        // The request's own shape first, so a cancelled or malformed request says so on any device.
        DeviceKeyResult<DeviceKeyInfo>? refused = DeviceKeyRequests.CheckCreate<DeviceKeyInfo>(request, AllAccess, DeviceKeyProtection.StrongBox, cancellationToken, false);
        if (refused != null)
        {
            return Task.FromResult(refused);
        }
        try
        {
            NativeKeyPlatformCapabilities probe = _platform.Probe();
            if (!probe.HasHardware)
            {
                return Task.FromResult(DeviceKeyResult<DeviceKeyInfo>.Failure(DeviceKeyErrorCategory.NotSupported, probe.Reason ?? "This device has no key hardware."));
            }
            refused = DeviceKeyRequests.CheckCreate<DeviceKeyInfo>(request, probe.SupportedAccess, Best(probe), cancellationToken, false);
            if (refused != null)
            {
                return Task.FromResult(refused);
            }
            DeviceKeyId id = new DeviceKeyId(request.Scope, request.Alias ?? DeviceKeyId.NewAlias());
            // A store that can't attest ignores the challenge and returns no attestation (the contract).
            byte[]? challenge = probe.SupportsAttestation && request.AttestationChallenge is { Length: > 0 } ? request.AttestationChallenge : null;
            lock (CreateGate)
            {
                return Task.FromResult(CreateLocked(id, request, probe, challenge));
            }
        }
        catch (NativeKeyException ex)
        {
            return Task.FromResult(Failed<DeviceKeyInfo>(ex));
        }
        catch (Exception ex)
        {
            return Task.FromResult(Unexpected<DeviceKeyInfo>(ex));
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
            if (cancellationToken.IsCancellationRequested)
            {
                // The caller gave up while the prompt was up: a signature for a request it cancelled is never returned.
                return Cancelled();
            }
            if (!DerEcdsaSignature.IsValidP256(der))
            {
                return DeviceKeyResult<DeviceKeySignature>.Failure(DeviceKeyErrorCategory.PlatformFailure, "The platform returned a signature that isn't a DER P-256 ECDSA signature.");
            }
            return DeviceKeyResult<DeviceKeySignature>.Success(new DeviceKeySignature { Id = id, Der = der });
        }
        catch (NativeKeyException ex) when (ex.Failure == NativeKeyFailure.KeyNotFound)
        {
            return Missing<DeviceKeySignature>(id, name);
        }
        catch (NativeKeyException ex)
        {
            return cancellationToken.IsCancellationRequested ? Cancelled() : Failed<DeviceKeySignature>(ex);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Cancelled();
        }
        catch (Exception ex)
        {
            return Unexpected<DeviceKeySignature>(ex);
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
        string name = NativeKeyAlias.For(id);
        try
        {
            NativeKeyMaterial? material = _platform.Find(name);
            return Task.FromResult(material is null ? Missing<DeviceKeyInfo>(id, name) : Describe(id, material, null));
        }
        catch (NativeKeyException ex)
        {
            return Task.FromResult(Failed<DeviceKeyInfo>(ex));
        }
        catch (Exception ex)
        {
            return Task.FromResult(Unexpected<DeviceKeyInfo>(ex));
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
                NativeKeyMaterial? material;
                try
                {
                    material = _platform.Find(name);
                }
                catch (NativeKeyException ex) when (ex.Failure == NativeKeyFailure.KeyInvalidated)
                {
                    // An invalidated key is reported where it is used (sign, get); the list shows the usable ones.
                    continue;
                }
                if (material is not null && Describe(id, material, null) is { Succeeded: true, Value: { } info })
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
        catch (Exception ex)
        {
            return Task.FromResult(Unexpected<IReadOnlyList<DeviceKeyInfo>>(ex));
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
        string name = NativeKeyAlias.For(id);
        try
        {
            bool deleted;
            try
            {
                deleted = _platform.Delete(name);
            }
            catch (NativeKeyException ex) when (ex.Failure == NativeKeyFailure.KeyNotFound)
            {
                deleted = false;
            }
            _platform.Forget(name);
            return Task.FromResult(DeviceKeyResult<bool>.Success(deleted));
        }
        catch (NativeKeyException ex)
        {
            return Task.FromResult(Failed<bool>(ex));
        }
        catch (Exception ex)
        {
            return Task.FromResult(Unexpected<bool>(ex));
        }
    }

    private static IReadOnlyList<DeviceKeyAccess> AllAccess { get; } = Enum.GetValues<DeviceKeyAccess>();

    private DeviceKeyResult<DeviceKeyInfo> CreateLocked(DeviceKeyId id, DeviceKeyCreateRequest request, NativeKeyPlatformCapabilities probe, byte[]? challenge)
    {
        string name = NativeKeyAlias.For(id);
        // Find throws on a failed lookup rather than answering "none", so past this point there is no key under the name
        // and anything there after a failure is this create's to remove.
        if (_platform.Find(name) is not null)
        {
            return DeviceKeyResult<DeviceKeyInfo>.Failure(DeviceKeyErrorCategory.AlreadyExists, $"A key '{id.Alias}' already exists in scope '{id.Scope}'.");
        }
        // A note left by an earlier key the OS removed stays if this create fails, so that key still reads as invalidated.
        bool earlierNote = _platform.Remembers(name);
        try
        {
            NativeKeyMaterial material = Generate(name, request, probe, challenge);
            if (!NativeProtection.Meets(material.Protection, request.MinimumProtection))
            {
                // The platform made the key somewhere weaker than it said it would: never hand that key out.
                Discard(name, earlierNote);
                return DeviceKeyResult<DeviceKeyInfo>.Failure(DeviceKeyErrorCategory.NotSupported, $"The key was made with {material.Protection} protection; the request needs at least {request.MinimumProtection}.");
            }
            DeviceKeyResult<DeviceKeyInfo> described = Describe(id, material, challenge);
            if (!described.Succeeded)
            {
                Discard(name, earlierNote);
                return described;
            }
            // Noted before it's handed out: a key the store can't note is removed rather than left as an orphan.
            _platform.Remember(name);
            return described;
        }
        catch (Exception)
        {
            // Whatever the platform made before it failed is not handed out, and not left behind under the name.
            Discard(name, earlierNote);
            throw;
        }
    }

    // StrongBox first, then the TEE, unless the request needs StrongBox; never below what it asks for.
    private NativeKeyMaterial Generate(string name, DeviceKeyCreateRequest request, NativeKeyPlatformCapabilities probe, byte[]? challenge)
    {
        NativeAccessPolicy policy = NativeAccessPolicy.For(request.Access);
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

    private void Discard(string name, bool earlierNote)
    {
        try
        {
            _platform.Delete(name);
        }
        catch (Exception)
        {
            // Best effort: the caller already gets the failure that brought it here.
        }
        try
        {
            if (earlierNote)
            {
                _platform.Remember(name);
            }
            else
            {
                _platform.Forget(name);
            }
        }
        catch (Exception)
        {
            // As above.
        }
    }

    // A key this store made that the OS has since removed is invalidated, not missing.  Called from catch blocks, so it
    // never throws: a note that can't be read is a platform failure, not a guess either way.
    private DeviceKeyResult<T> Missing<T>(DeviceKeyId id, string name)
    {
        bool noted;
        try
        {
            noted = _platform.Remembers(name);
        }
        catch (Exception ex)
        {
            return ex is NativeKeyException native ? Failed<T>(native) : Unexpected<T>(ex);
        }
        return noted
            ? DeviceKeyResult<T>.Failure(DeviceKeyErrorCategory.KeyInvalidated, $"The OS removed key '{id.Alias}' in scope '{id.Scope}' (the lock screen or biometrics changed). Delete it and make a new one.")
            : DeviceKeyRequests.NotFound<T>(id);
    }

    private static DeviceKeyResult<DeviceKeyInfo> Describe(DeviceKeyId id, NativeKeyMaterial material, byte[]? challenge)
    {
        DeviceKeyResult<byte[]> spki = material.Format == NativePublicKeyFormat.UncompressedPoint
            ? CanonicalSpki.FromUncompressedPoint(material.PublicKey)
            : CanonicalSpki.Canonicalize(material.PublicKey);
        if (!spki.Succeeded || spki.Value is null)
        {
            return DeviceKeyResult<DeviceKeyInfo>.Failure(DeviceKeyErrorCategory.PlatformFailure, "The platform returned a public key that isn't P-256.");
        }
        DeviceKeyAttestation? attestation = challenge is not null && material.AttestationCertificates is { Count: > 0 } certificates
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

    private static DeviceKeyResult<DeviceKeySignature> Cancelled()
    {
        return DeviceKeyResult<DeviceKeySignature>.Failure(DeviceKeyErrorCategory.Cancelled, "Signing was cancelled.");
    }

    private static DeviceKeyResult<T> Failed<T>(NativeKeyException ex)
    {
        return DeviceKeyResult<T>.Failure(NativeKeyErrors.Categorize(ex.Failure), ex.Message);
    }

    // An adapter is meant to translate every platform exception; one that slips through is still a result, never a throw.
    private static DeviceKeyResult<T> Unexpected<T>(Exception ex)
    {
        return DeviceKeyResult<T>.Failure(DeviceKeyErrorCategory.PlatformFailure, "The key store failed unexpectedly: " + ex.GetType().Name);
    }
}
