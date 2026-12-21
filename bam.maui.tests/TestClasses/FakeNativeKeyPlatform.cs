using System.Security.Cryptography;
using Bam.Encryption.DeviceKeys;
using Bam.Maui.DeviceKeys;

namespace Bam.Maui.Tests.TestClasses;

/// <summary>
/// A key platform in memory with real P-256 keys, so the store's SPKI and DER checks run on genuine material.  A test
/// sets what the "hardware" has and which calls fail.
/// </summary>
internal sealed class FakeNativeKeyPlatform : INativeKeyPlatform
{
    private readonly Dictionary<string, (ECDsa Key, NativeKeyMaterial Material)> _keys = new Dictionary<string, (ECDsa, NativeKeyMaterial)>(StringComparer.Ordinal);

    public bool HasHardware { get; set; } = true;
    public bool HasStrongBox { get; set; } = true;
    public bool SupportsAttestation { get; set; } = true;
    public IReadOnlyList<DeviceKeyAccess> SupportedAccess { get; set; } = NativeAccessPolicy.Supported;

    /// <summary>The public-key encoding the fake hands back: Android's SPKI or Apple's raw point.</summary>
    public NativePublicKeyFormat Format { get; set; } = NativePublicKeyFormat.Spki;

    /// <summary>Reported protection when StrongBox is asked for; null reports StrongBox.  Lets a test lie.</summary>
    public DeviceKeyProtection? StrongBoxReports { get; set; }

    /// <summary>Reported protection when the TEE is asked for.</summary>
    public DeviceKeyProtection TeeReports { get; set; } = DeviceKeyProtection.Hardware;

    /// <summary>Thrown by the StrongBox attempt of Generate while set.</summary>
    public NativeKeyException? StrongBoxFailure { get; set; }

    /// <summary>Thrown by each call named here ("probe", "generate", "find", "names", "sign", "delete").</summary>
    public Dictionary<string, NativeKeyException> Failures { get; } = new Dictionary<string, NativeKeyException>(StringComparer.Ordinal);

    /// <summary>Replaces the signature Sign returns, to test the DER check.</summary>
    public byte[]? SignatureOverride { get; set; }

    /// <summary>Names of keys the "OS" holds that this store didn't make.</summary>
    public List<string> ForeignNames { get; } = new List<string>();

    /// <summary>Returns every name, ignoring the prefix, as Android's <c>KeyStore.aliases()</c> does.</summary>
    public bool NamesIgnorePrefix { get; set; }

    public List<string> Calls { get; } = new List<string>();
    public List<(bool StrongBox, NativeAccessPolicy Policy, byte[]? Challenge)> Generated { get; } = new List<(bool, NativeAccessPolicy, byte[]?)>();
    public string? LastPrompt { get; private set; }

    public NativeKeyPlatformCapabilities Probe()
    {
        Enter("probe");
        return new NativeKeyPlatformCapabilities(HasHardware, HasStrongBox, SupportsAttestation, SupportedAccess, HasHardware ? null : "no hardware");
    }

    public NativeKeyMaterial Generate(string name, NativeAccessPolicy policy, bool strongBox, byte[]? attestationChallenge, DateTimeOffset createdUtc)
    {
        Enter("generate");
        Generated.Add((strongBox, policy, attestationChallenge));
        if (strongBox && StrongBoxFailure is not null)
        {
            throw StrongBoxFailure;
        }
        ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        DeviceKeyProtection protection = strongBox ? StrongBoxReports ?? DeviceKeyProtection.StrongBox : TeeReports;
        IReadOnlyList<byte[]>? chain = attestationChallenge is null ? null : new[] { new byte[] { 0x30, 0x01 }, new byte[] { 0x30, 0x02 } };
        NativeKeyMaterial material = new NativeKeyMaterial(PublicOf(key), Format, protection, policy.Access, createdUtc, chain);
        _keys[name] = (key, material);
        return material;
    }

    public NativeKeyMaterial? Find(string name)
    {
        Enter("find");
        return _keys.TryGetValue(name, out (ECDsa Key, NativeKeyMaterial Material) entry) ? entry.Material : null;
    }

    public IReadOnlyList<string> Names(string prefix)
    {
        Enter("names");
        return _keys.Keys.Concat(ForeignNames).Where(name => NamesIgnorePrefix || name.StartsWith(prefix, StringComparison.Ordinal)).ToList();
    }

    public Task<byte[]> SignAsync(string name, byte[] data, string? promptReason, CancellationToken cancellationToken)
    {
        Enter("sign");
        LastPrompt = promptReason;
        cancellationToken.ThrowIfCancellationRequested();
        if (!_keys.TryGetValue(name, out (ECDsa Key, NativeKeyMaterial Material) entry))
        {
            throw new NativeKeyException(NativeKeyFailure.KeyNotFound, "no such key");
        }
        return Task.FromResult(SignatureOverride ?? entry.Key.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
    }

    public bool Delete(string name)
    {
        Enter("delete");
        if (_keys.Remove(name, out (ECDsa Key, NativeKeyMaterial Material) entry))
        {
            entry.Key.Dispose();
            return true;
        }
        return false;
    }

    /// <summary>Verifies a signature with the key held under <paramref name="name"/>.</summary>
    public bool Verifies(string name, byte[] data, byte[] der)
    {
        return _keys[name].Key.VerifyData(data, der, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
    }

    private byte[] PublicOf(ECDsa key)
    {
        if (Format == NativePublicKeyFormat.Spki)
        {
            return key.ExportSubjectPublicKeyInfo();
        }
        ECParameters parameters = key.ExportParameters(false);
        byte[] point = new byte[65];
        point[0] = 0x04;
        parameters.Q.X!.CopyTo(point, 1);
        parameters.Q.Y!.CopyTo(point, 33);
        return point;
    }

    private void Enter(string call)
    {
        Calls.Add(call);
        if (Failures.TryGetValue(call, out NativeKeyException? failure))
        {
            throw failure;
        }
    }
}
