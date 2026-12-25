using System.Security.Cryptography;
using System.Text;
using Bam.Encryption.DeviceKeys;

namespace Bam.Maui.Sample;

/// <summary>
/// The sample's device-key demo (bam.maui#27): one key in the device's hardware that it makes, shows (fingerprint and
/// where it lives), uses to sign a tagged challenge, checks that signature against the public key, and deletes.  It
/// holds no UI so the tests drive it over a fake store; <see cref="DeviceKeyPage"/> shows it.
/// </summary>
public sealed class DeviceKeyDemo
{
    /// <summary>The scope the sample's key lives in.</summary>
    public const string Scope = "bam-sample";

    /// <summary>The sample's key alias.</summary>
    public const string Alias = "demo";

    /// <summary>The tag every challenge starts with, so a signature made here can't pass for one over something else.</summary>
    public const string ChallengeTag = "bam.maui.sample/device-key-demo/v1:";

    private static readonly DeviceKeyId Id = new DeviceKeyId(Scope, Alias);

    private readonly IDeviceKeyStore? _store;
    private IReadOnlyList<DeviceKeyAccess> _access = Array.Empty<DeviceKeyAccess>();

    /// <summary>Creates the demo.</summary>
    /// <param name="store">The device's key store, or null on a device with none.</param>
    public DeviceKeyDemo(IDeviceKeyStore? store)
    {
        _store = store;
    }

    /// <summary>The key, while there is one.</summary>
    public DeviceKeyInfo? Key { get; private set; }

    /// <summary>What the demo last did, in words for the page.</summary>
    public string Status { get; private set; } = string.Empty;

    /// <summary>Whether this device can hold a key at all.</summary>
    public bool IsSupported { get; private set; }

    /// <summary>The store for the device the sample runs on: the Android Keystore, or the Windows TPM.</summary>
    /// <returns>The store, or null where there is none.</returns>
    public static IDeviceKeyStore? ForThisDevice()
    {
        IDeviceKeyStore? native = Bam.Maui.DeviceKeys.NativeDeviceKeyStore.ForThisDevice();
        if (native is not null)
        {
            return native;
        }
        return OperatingSystem.IsWindows() ? new WindowsTpmDeviceKeyStore() : null;
    }

    /// <summary>Reads what the device can do and whether the sample's key is there.</summary>
    /// <returns>A task that completes when the page can show the result.</returns>
    public async Task LoadAsync()
    {
        if (_store is null)
        {
            IsSupported = false;
            Status = "This device has no key store.";
            return;
        }
        DeviceKeyCapabilities capabilities = await _store.GetCapabilitiesAsync();
        IsSupported = capabilities.IsSupported;
        _access = capabilities.SupportedAccess;
        if (!IsSupported)
        {
            Status = "Device keys aren't available here: " + (capabilities.Reason ?? "no reason given") + ".";
            return;
        }
        DeviceKeyResult<DeviceKeyInfo> found = await _store.GetAsync(Id);
        if (found.Error?.Category == DeviceKeyErrorCategory.KeyInvalidated)
        {
            // Cleared here, as after a failed signature, so "Make a key" works.
            await _store.DeleteAsync(Id);
            Key = null;
            Status = Failed("read the key", found.Error);
            return;
        }
        Key = found.Succeeded ? found.Value : null;
        Status = Key is null
            ? "No key yet. The best this device offers is " + Describe(capabilities.Protection) + "."
            : "The key is there.";
    }

    /// <summary>Makes the sample's key; the device asks for a fingerprint, face or PIN each time it's used.</summary>
    /// <returns>A task that completes when the key is made or refused.</returns>
    public async Task CreateAsync()
    {
        if (_store is null || !IsSupported)
        {
            return;
        }
        // A device without per-use authentication (Android before 11) still shows the key; it just isn't gated.
        DeviceKeyAccess access = _access.Contains(DeviceKeyAccess.BiometryOrDevicePasscode) ? DeviceKeyAccess.BiometryOrDevicePasscode : DeviceKeyAccess.None;
        DeviceKeyResult<DeviceKeyInfo> created = await _store.CreateAsync(new DeviceKeyCreateRequest { Scope = Scope, Alias = Alias, Access = access });
        Key = created.Succeeded ? created.Value : Key;
        Status = created.Succeeded ? "Key made in " + Describe(created.Value!.Protection) + "." : Failed("make the key", created.Error);
    }

    /// <summary>Signs a fresh tagged challenge with the key and checks the signature against its public key.</summary>
    /// <returns>True when the signature verified.</returns>
    public async Task<bool> SignAsync()
    {
        if (_store is null || Key is null)
        {
            return false;
        }
        byte[] challenge = Encoding.UTF8.GetBytes(ChallengeTag + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)));
        DeviceKeyResult<DeviceKeySignature> signed = await _store.SignAsync(Id, challenge, "Sign the sample's challenge");
        if (!signed.Succeeded || signed.Value is null)
        {
            if (signed.Error?.Category is DeviceKeyErrorCategory.KeyInvalidated or DeviceKeyErrorCategory.KeyNotFound)
            {
                // An invalidated key can still hold the alias (Android keeps a key a new fingerprint disabled), so it is
                // deleted here; otherwise "Make a new one" would meet AlreadyExists.
                await _store.DeleteAsync(Id);
                Key = null;
            }
            Status = Failed("sign", signed.Error);
            return false;
        }
        bool verified = Verifies(Key.PublicKeySpki, challenge, signed.Value.Der);
        Status = verified ? "Signed, and the signature checks out against the public key." : "Signed, but the signature didn't check out.";
        return verified;
    }

    /// <summary>Deletes the sample's key.</summary>
    /// <returns>A task that completes when the key is gone.</returns>
    public async Task DeleteAsync()
    {
        if (_store is null)
        {
            return;
        }
        DeviceKeyResult<bool> deleted = await _store.DeleteAsync(Id);
        if (deleted.Succeeded)
        {
            Key = null;
            Status = "Key deleted.";
            return;
        }
        Status = Failed("delete the key", deleted.Error);
    }

    /// <summary>Where a key lives, in words.</summary>
    /// <param name="protection">The protection.</param>
    /// <returns>The words.</returns>
    public static string Describe(DeviceKeyProtection protection)
    {
        return protection switch
        {
            DeviceKeyProtection.StrongBox => "a separate secure chip (StrongBox)",
            DeviceKeyProtection.Hardware => "the device's secure hardware",
            _ => "software"
        };
    }

    /// <summary>Whether a DER ECDSA signature over the data verifies against a P-256 public key.</summary>
    /// <param name="spki">The public key, as SubjectPublicKeyInfo.</param>
    /// <param name="data">The signed data.</param>
    /// <param name="der">The signature, DER-encoded.</param>
    /// <returns>True when it verifies.</returns>
    internal static bool Verifies(byte[] spki, byte[] data, byte[] der)
    {
        using ECDsa key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(spki, out _);
        return key.VerifyData(data, der, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
    }

    private static string Failed(string what, DeviceKeyError? error)
    {
        return error?.Category switch
        {
            DeviceKeyErrorCategory.Cancelled => "Cancelled.",
            DeviceKeyErrorCategory.UserVerificationFailed => "That wasn't recognised. Try again.",
            DeviceKeyErrorCategory.KeyInvalidated => "The device removed the key (the lock screen or fingerprints changed). Make a new one.",
            DeviceKeyErrorCategory.KeyNotFound => "There's no key. Make one first.",
            _ => "Couldn't " + what + "."
        };
    }
}
