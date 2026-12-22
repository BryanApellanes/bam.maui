using System.Globalization;
using Bam.Encryption.DeviceKeys;
using Foundation;
using LocalAuthentication;
using Security;

namespace Bam.Maui.DeviceKeys;

/// <summary>
/// The Apple Secure Enclave under <see cref="NativeDeviceKeyStore"/> (iOS and Mac Catalyst): P-256 keys made with
/// <c>kSecAttrTokenIDSecureEnclave</c>, access through <c>SecAccessControl</c> flags, signatures through
/// <c>ecdsaSignatureMessageX962SHA256</c> (DER).  The Secure Enclave doesn't attest keys.  The access policy and creation
/// time ride in the key item's label, since the keychain keeps neither in a form it can read back.  The note that a key
/// was made is a separate generic-password item that stays when the passcode is turned off (which deletes the key).
/// </summary>
internal sealed class SecureEnclavePlatform : INativeKeyPlatform
{
    private const string LabelPrefix = "bam.devicekey;";
    private const string NoteService = "bam.devicekeys.made";

    public NativeKeyPlatformCapabilities Probe()
    {
        // The simulator has no Secure Enclave.
        bool hardware = Microsoft.Maui.Devices.DeviceInfo.Current.DeviceType != Microsoft.Maui.Devices.DeviceType.Virtual;
        return new NativeKeyPlatformCapabilities(hardware, false, false, NativeAccessPolicy.Supported, hardware ? null : "The simulator has no Secure Enclave.");
    }

    public NativeKeyMaterial Generate(string name, NativeAccessPolicy policy, bool strongBox, byte[]? attestationChallenge, DateTimeOffset createdUtc)
    {
        if (strongBox)
        {
            throw new NativeKeyException(NativeKeyFailure.NotAvailable, "Apple devices have no StrongBox.");
        }
        if (attestationChallenge is not null)
        {
            throw new NativeKeyException(NativeKeyFailure.NotAvailable, "The Secure Enclave doesn't attest keys.");
        }
        // A key nobody has to unlock mustn't need a passcode to exist; a gated key goes when the passcode does.
        SecAccessible accessible = policy.RequiresUserAuthentication ? SecAccessible.WhenPasscodeSetThisDeviceOnly : SecAccessible.WhenUnlockedThisDeviceOnly;
        SecAccessControl access = new SecAccessControl(accessible, Flags(policy));
        SecKeyGenerationParameters parameters = new SecKeyGenerationParameters
        {
            KeyType = SecKeyType.ECSecPrimeRandom,
            KeySizeInBits = 256,
            TokenID = SecTokenID.SecureEnclave,
            PrivateKeyAttrs = new SecKeyParameters
            {
                IsPermanent = true,
                ApplicationTag = NSData.FromString(name, NSStringEncoding.UTF8),
                Label = LabelPrefix + (int)policy.Access + ";" + createdUtc.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture),
                AccessControl = access
            }
        };
        SecKey key = SecKey.CreateRandomKey(parameters, out NSError? error)
            ?? throw new NativeKeyException(FailureOf(error), "The Secure Enclave refused the key: " + error?.Code);
        return new NativeKeyMaterial(PublicPoint(key), NativePublicKeyFormat.UncompressedPoint, DeviceKeyProtection.Hardware, policy.Access, createdUtc);
    }

    public NativeKeyMaterial? Find(string name)
    {
        // The binding returns null for every status but success: only ItemNotFound means "no key"; any other status is a
        // failure to look (a locked keychain, say), never a removed key (bam.maui#47 review).
        SecRecord? record = SecKeyChain.QueryAsRecord(Query(name, null), out SecStatusCode status);
        if (Absent(status))
        {
            return null;
        }
        if (record is null)
        {
            throw new NativeKeyException(NativeKeyFailure.Other, "The keychain reported the key but returned no record.");
        }
        object? found = SecKeyChain.QueryAsConcreteType(Query(name, null), out status);
        if (Absent(status))
        {
            return null;
        }
        SecKey key = found as SecKey ?? throw new NativeKeyException(NativeKeyFailure.Other, "The keychain returned something that isn't a key.");
        (DeviceKeyAccess access, DateTimeOffset created) = ParseLabel(record.Label);
        return new NativeKeyMaterial(PublicPoint(key), NativePublicKeyFormat.UncompressedPoint, DeviceKeyProtection.Hardware, access, created);
    }

    public IReadOnlyList<string> Names(string prefix)
    {
        SecRecord query = new SecRecord(SecKind.Key) { KeyClass = SecKeyClass.Private, TokenID = SecTokenID.SecureEnclave };
        SecRecord[]? records = SecKeyChain.QueryAsRecord(query, int.MaxValue, out SecStatusCode status);
        if (Absent(status))
        {
            return Array.Empty<string>();
        }
        return (records ?? Array.Empty<SecRecord>())
            .Select(record => record.ApplicationTag?.ToString(NSStringEncoding.UTF8)?.ToString())
            .Where(tag => tag is not null && tag.StartsWith(prefix, StringComparison.Ordinal))
            .Select(tag => tag!)
            .ToList();
    }

    public async Task<byte[]> SignAsync(string name, byte[] data, string? promptReason, CancellationToken cancellationToken)
    {
        // Async so the context and the registration live until the prompt is done: cancelling invalidates the context,
        // which dismisses a prompt that is up.
        using LAContext context = new LAContext();
        if (!string.IsNullOrWhiteSpace(promptReason))
        {
            context.LocalizedReason = promptReason;
        }
        using CancellationTokenRegistration registration = cancellationToken.Register(() => context.Invalidate());
        object? found = SecKeyChain.QueryAsConcreteType(Query(name, context), out SecStatusCode status);
        if (Absent(status))
        {
            throw new NativeKeyException(NativeKeyFailure.KeyNotFound, "No key under that name.");
        }
        SecKey key = found as SecKey ?? throw new NativeKeyException(NativeKeyFailure.Other, "The keychain returned something that isn't a key.");
        // The system prompt runs inside CreateSignature, on this thread; keep it off the UI thread.
        return await Task.Run(() =>
        {
            using NSData message = NSData.FromArray(data);
            using NSData? signature = key.CreateSignature(SecKeyAlgorithm.EcdsaSignatureMessageX962Sha256, message, out NSError? error);
            if (signature is null)
            {
                throw new NativeKeyException(cancellationToken.IsCancellationRequested ? NativeKeyFailure.Cancelled : FailureOf(error), "The Secure Enclave couldn't sign: " + error?.Code);
            }
            return signature.ToArray();
        }, CancellationToken.None).ConfigureAwait(false);
    }

    public bool Delete(string name)
    {
        SecStatusCode status = SecKeyChain.Remove(Query(name, null));
        if (status == SecStatusCode.ItemNotFound)
        {
            return false;
        }
        Check(status);
        return true;
    }

    public void Remember(string name)
    {
        SecStatusCode status = SecKeyChain.Add(Note(name));
        if (status != SecStatusCode.DuplicateItem)
        {
            Check(status);
        }
    }

    public bool Remembers(string name)
    {
        SecKeyChain.QueryAsRecord(Note(name), out SecStatusCode status);
        if (status == SecStatusCode.ItemNotFound)
        {
            return false;
        }
        Check(status);
        return true;
    }

    public void Forget(string name)
    {
        SecStatusCode status = SecKeyChain.Remove(Note(name));
        if (status != SecStatusCode.ItemNotFound)
        {
            Check(status);
        }
    }

    // Nothing secret: only that a key was made under this name.  Not tied to the passcode, so it outlives the key.
    private static SecRecord Note(string name)
    {
        return new SecRecord(SecKind.GenericPassword)
        {
            Service = NoteService,
            Account = name,
            Accessible = SecAccessible.AfterFirstUnlockThisDeviceOnly
        };
    }

    private static SecRecord Query(string name, LAContext? context)
    {
        SecRecord record = new SecRecord(SecKind.Key)
        {
            KeyClass = SecKeyClass.Private,
            ApplicationTag = NSData.FromString(name, NSStringEncoding.UTF8),
            TokenID = SecTokenID.SecureEnclave
        };
        if (context is not null)
        {
            record.AuthenticationContext = context;
        }
        return record;
    }

    private static SecAccessControlCreateFlags Flags(NativeAccessPolicy policy)
    {
        SecAccessControlCreateFlags flags = SecAccessControlCreateFlags.PrivateKeyUsage;
        return policy.Access switch
        {
            DeviceKeyAccess.Biometry => flags | SecAccessControlCreateFlags.BiometryAny,
            DeviceKeyAccess.BiometryOrDevicePasscode => flags | SecAccessControlCreateFlags.BiometryAny | SecAccessControlCreateFlags.Or | SecAccessControlCreateFlags.DevicePasscode,
            DeviceKeyAccess.BiometryCurrentSet => flags | SecAccessControlCreateFlags.BiometryCurrentSet,
            DeviceKeyAccess.DevicePasscode => flags | SecAccessControlCreateFlags.DevicePasscode,
            _ => flags
        };
    }

    private static byte[] PublicPoint(SecKey key)
    {
        using SecKey publicKey = key.GetPublicKey() ?? throw new NativeKeyException(NativeKeyFailure.Other, "The key has no public half.");
        using NSData point = publicKey.GetExternalRepresentation(out NSError? error)
            ?? throw new NativeKeyException(NativeKeyFailure.Other, "The public key can't be exported: " + error?.Code);
        return point.ToArray();
    }

    private static (DeviceKeyAccess Access, DateTimeOffset Created) ParseLabel(string? label)
    {
        string[] parts = label is not null && label.StartsWith(LabelPrefix, StringComparison.Ordinal)
            ? label.Substring(LabelPrefix.Length).Split(';')
            : Array.Empty<string>();
        DeviceKeyAccess access = parts.Length > 0 && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) && Enum.IsDefined(typeof(DeviceKeyAccess), value)
            ? (DeviceKeyAccess)value
            : DeviceKeyAccess.None;
        DateTimeOffset created = parts.Length > 1 && long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long ms)
            ? DateTimeOffset.FromUnixTimeMilliseconds(ms)
            : DateTimeOffset.MinValue;
        return (access, created);
    }

    private static NativeKeyFailure FailureOf(NSError? error)
    {
        if (error is null)
        {
            return NativeKeyFailure.Other;
        }
        // LocalAuthentication's own codes when the prompt failed; otherwise an OSStatus.  A CryptoTokenKit error after a
        // biometric change (reported as -3) is not yet told apart from other failures: that needs a device (bam.maui#49).
        if (error.Domain == "com.apple.LocalAuthentication")
        {
            return NativeKeyErrors.FromLocalAuthentication(error.Code);
        }
        return NativeKeyErrors.FromOSStatus((int)error.Code);
    }

    // A lookup's status: true for no such item, false for found, and a throw for anything else (a failure to look).
    private static bool Absent(SecStatusCode status)
    {
        NativeKeyFailure? failure = NativeKeyErrors.FromLookupStatus((int)status);
        if (failure == NativeKeyFailure.KeyNotFound)
        {
            return true;
        }
        if (failure is NativeKeyFailure lookupFailure)
        {
            throw new NativeKeyException(lookupFailure, "The keychain lookup failed: " + status);
        }
        return false;
    }

    private static void Check(SecStatusCode status)
    {
        if (status != SecStatusCode.Success)
        {
            throw new NativeKeyException(NativeKeyErrors.FromOSStatus((int)status), "Keychain status " + status);
        }
    }
}
