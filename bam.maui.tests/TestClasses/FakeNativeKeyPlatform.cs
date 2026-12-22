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

    /// <summary>Runs inside Sign before the signature is returned, to let a test cancel mid-prompt.</summary>
    public Action? DuringSign { get; set; }

    /// <summary>Holds Generate this long, to widen a race.</summary>
    public int GenerateDelayMilliseconds { get; set; }

    /// <summary>Makes the key, then throws this from Generate: a read-back that failed.</summary>
    public NativeKeyException? FailAfterGenerate { get; set; }

    /// <summary>Names whose Find throws "invalidated", as Android 11 does for a key the OS disabled.</summary>
    public HashSet<string> InvalidatedOnRead { get; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>The "made" notes, kept apart from the keys as the real stores keep them.</summary>
    public HashSet<string> Notes { get; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>A raw exception (not a NativeKeyException) thrown by the call named here, to test the store's last guard.</summary>
    public Dictionary<string, Exception> RawFailures { get; } = new Dictionary<string, Exception>(StringComparer.Ordinal);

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
        lock (Generated)
        {
            Generated.Add((strongBox, policy, attestationChallenge));
        }
        if (strongBox && StrongBoxFailure is not null)
        {
            throw StrongBoxFailure;
        }
        if (GenerateDelayMilliseconds > 0)
        {
            Thread.Sleep(GenerateDelayMilliseconds);
        }
        ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        DeviceKeyProtection protection = strongBox ? StrongBoxReports ?? DeviceKeyProtection.StrongBox : TeeReports;
        IReadOnlyList<byte[]>? chain = attestationChallenge is null ? null : new[] { new byte[] { 0x30, 0x01 }, new byte[] { 0x30, 0x02 } };
        NativeKeyMaterial material = new NativeKeyMaterial(PublicOf(key), Format, protection, policy.Access, createdUtc, chain);
        lock (_keys)
        {
            _keys[name] = (key, material);
        }
        if (FailAfterGenerate is not null)
        {
            throw FailAfterGenerate;
        }
        return material;
    }

    public NativeKeyMaterial? Find(string name)
    {
        Enter("find");
        if (InvalidatedOnRead.Contains(name))
        {
            throw new NativeKeyException(NativeKeyFailure.KeyInvalidated, "invalidated");
        }
        lock (_keys)
        {
            return _keys.TryGetValue(name, out (ECDsa Key, NativeKeyMaterial Material) entry) ? entry.Material : null;
        }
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
        DuringSign?.Invoke();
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

    public void Remember(string name)
    {
        Enter("remember");
        Notes.Add(name);
    }

    public bool Remembers(string name)
    {
        Enter("remembers");
        return Notes.Contains(name);
    }

    public void Forget(string name)
    {
        Enter("forget");
        Notes.Remove(name);
    }

    /// <summary>The OS removes the key, as turning off the lock screen does; the note stays.</summary>
    public void Drop(string name)
    {
        lock (_keys)
        {
            _keys.Remove(name);
        }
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
        lock (Calls)
        {
            Calls.Add(call);
        }
        if (Failures.TryGetValue(call, out NativeKeyException? failure))
        {
            throw failure;
        }
        if (RawFailures.TryGetValue(call, out Exception? raw))
        {
            throw raw;
        }
    }
}
