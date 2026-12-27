using Android.Content;
using Android.Content.PM;
using Android.Hardware.Biometrics;
using Android.OS;
using Android.Runtime;
using Android.Security.Keystore;
using Bam.Encryption.DeviceKeys;
using Java.Security;
using Java.Security.Spec;
using Java.Util.Concurrent;
using Signature = Java.Security.Signature;

// BiometricPrompt needs it; declared here so an app that takes only this library still gets it (bam.maui#47 review).
[assembly: Android.App.UsesPermission(Android.Manifest.Permission.UseBiometric)]

namespace Bam.Maui.DeviceKeys;

/// <summary>
/// The Android Keystore under <see cref="NativeDeviceKeyStore"/>: P-256 keys in StrongBox or the TEE, user
/// authentication through <c>setUserAuthenticationParameters</c> (Android 11+) and BiometricPrompt, key attestation
/// through <c>setAttestationChallenge</c>.  The access policy is read back from the key's <c>KeyInfo</c>, except whether a biometric-only key survives a new
/// enrolment, which the store notes when it makes the key because <c>KeyInfo</c> misreports it (bam.maui#49).  Every Java
/// exception is translated into a <see cref="NativeKeyException"/> here, so none reaches the app.  Whether a key exists
/// is decided by <c>KeyStore.getKey</c>, which from Android 12 (keystore2) returns null only when there is none and
/// throws on a keystore error, where <c>containsAlias</c> answers false for both.  On Android 6-11 <c>getKey</c> also
/// answers null when the keystore service can't be reached, so there a null for a noted key is checked again on a
/// freshly loaded keystore, and a key the keystore still lists is a failure rather than invalidated; a load error counts
/// as "no key" only when the service says the key is gone (<see cref="LegacyKeyLookup"/>,
/// bam.maui#49).  The store's notes live under <c>Context.NoBackupFilesDir</c>, which Auto
/// Backup never copies, so a restore onto another phone can't bring back a note without its key.
/// Hardware-backed keys with a purpose and digest need Android 6 (API 23); <see cref="NativeDeviceKeyStore.ForThisDevice"/>
/// gives no store below that.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("android23.0")]
internal sealed class AndroidKeystorePlatform : INativeKeyPlatform
{
    private const string Provider = "AndroidKeyStore";
    private const string MadeNote = "made.";
    private const string StrongBoxNote = "strongbox.";
    // KeyInfo.isInvalidatedByBiometricEnrollment answers true for a key made with setInvalidatedByBiometricEnrollment(false)
    // (seen on the API 35 emulator, bam.maui#49), though the key survives a new enrolment; so the store notes the keys it
    // binds to the enrolled set itself. A missing note reads as Biometry, the weaker claim, never the stronger one.
    private const string CurrentSetNote = "currentset.";

    // KeyProperties.AUTH_DEVICE_CREDENTIAL and AUTH_BIOMETRIC_STRONG.
    private const int AuthDeviceCredential = 1;
    private const int AuthBiometricStrong = 2;

    private static readonly IReadOnlyList<DeviceKeyAccess> NoneOnly = Array.AsReadOnly(new[] { DeviceKeyAccess.None });

    public NativeKeyPlatformCapabilities Probe()
    {
        return Guard(() =>
        {
            bool strongBox = OperatingSystem.IsAndroidVersionAtLeast(28)
                && Android.App.Application.Context.PackageManager?.HasSystemFeature(PackageManager.FeatureStrongboxKeystore) == true;
            // Per-use authentication with a chosen authenticator needs Android 11's setUserAuthenticationParameters.
            IReadOnlyList<DeviceKeyAccess> access = OperatingSystem.IsAndroidVersionAtLeast(30) ? NativeAccessPolicy.Supported : NoneOnly;
            return new NativeKeyPlatformCapabilities(true, strongBox, OperatingSystem.IsAndroidVersionAtLeast(24), access);
        });
    }

    public NativeKeyMaterial Generate(string name, NativeAccessPolicy policy, bool strongBox, byte[]? attestationChallenge, DateTimeOffset createdUtc)
    {
        return Guard(() =>
        {
            KeyGenParameterSpec.Builder builder = new KeyGenParameterSpec.Builder(name, KeyStorePurpose.Sign)
                .SetAlgorithmParameterSpec(new ECGenParameterSpec("secp256r1"))!
                .SetDigests(KeyProperties.DigestSha256)!;
            if (strongBox)
            {
                if (!OperatingSystem.IsAndroidVersionAtLeast(28))
                {
                    throw new NativeKeyException(NativeKeyFailure.NotAvailable, "StrongBox needs Android 9.");
                }
                builder.SetIsStrongBoxBacked(true);
            }
            if (policy.RequiresUserAuthentication)
            {
                if (!OperatingSystem.IsAndroidVersionAtLeast(30))
                {
                    throw new NativeKeyException(NativeKeyFailure.NotAvailable, "User-authenticated keys need Android 11.");
                }
                builder.SetUserAuthenticationRequired(true);
                // Timeout 0: every signature needs its own authentication, through BiometricPrompt.
                builder.SetUserAuthenticationParameters(0, AuthTypes(policy));
                // Biometry stays usable when a fingerprint is added; BiometryCurrentSet is the one that doesn't.
                builder.SetInvalidatedByBiometricEnrollment(policy.BoundToBiometricSet);
            }
            if (attestationChallenge is not null)
            {
                if (!OperatingSystem.IsAndroidVersionAtLeast(24))
                {
                    throw new NativeKeyException(NativeKeyFailure.NotAvailable, "Key attestation needs Android 7.");
                }
                builder.SetAttestationChallenge(attestationChallenge);
            }
            // Cleared before the key exists, so a crash between here and the note below leaves the weaker answer (Biometry).
            Note(CurrentSetNote + name, false);
            try
            {
                KeyPairGenerator generator = KeyPairGenerator.GetInstance(KeyProperties.KeyAlgorithmEc, Provider)!;
                generator.Initialize(builder.Build());
                generator.GenerateKeyPair();
            }
            catch (Java.Lang.Exception ex) when (OperatingSystem.IsAndroidVersionAtLeast(28) && ex is StrongBoxUnavailableException)
            {
                throw new NativeKeyException(NativeKeyFailure.NotAvailable, "StrongBox is unavailable.", ex);
            }
            catch (InvalidAlgorithmParameterException ex)
            {
                // What the Keystore throws for an authenticated key on a device with no secure lock screen or no
                // enrolled biometric: this device can't hold that key now.
                throw new NativeKeyException(NativeKeyFailure.NotAvailable, "The Keystore can't make that key here: " + ex.GetType().Name, ex);
            }
            // Android 9-11 can only say "secure hardware"; a generation that asked for StrongBox and succeeded is the
            // evidence that the key is in StrongBox (Android throws StrongBoxUnavailableException otherwise).
            Note(StrongBoxNote + name, strongBox);
            Note(CurrentSetNote + name, policy.RequiresUserAuthentication && policy.AllowsBiometry && !policy.AllowsDevicePasscode && policy.BoundToBiometricSet);
            NativeKeyMaterial material = Find(name) ?? throw new NativeKeyException(NativeKeyFailure.Other, "The new key can't be read back.");
            return material with { AttestationCertificates = attestationChallenge is null ? null : Chain(name) };
        });
    }

    public NativeKeyMaterial? Find(string name)
    {
        return Guard(() =>
        {
            KeyStore store = Open();
            IPrivateKey? key = PrivateKey(store, name);
            if (key is null)
            {
                return null;
            }
            byte[] spki = store.GetCertificate(name)?.PublicKey?.GetEncoded()
                ?? throw new NativeKeyException(NativeKeyFailure.Other, "The key has no public half.");
            DateTimeOffset created = store.GetCreationDate(name) is { } date ? DateTimeOffset.FromUnixTimeMilliseconds(date.Time) : DateTimeOffset.MinValue;
            KeyInfo? info = InfoOf(key);
            return new NativeKeyMaterial(spki, NativePublicKeyFormat.Spki, ProtectionOf(info, name), AccessOf(info, name), created);
        });
    }

    public IReadOnlyList<string> Names(string prefix)
    {
        return Guard<IReadOnlyList<string>>(() =>
        {
            List<string> names = new List<string>();
            Java.Util.IEnumeration? aliases = Open().Aliases();
            while (aliases is not null && aliases.HasMoreElements)
            {
                if (aliases.NextElement()?.ToString() is { } alias && alias.StartsWith(prefix, StringComparison.Ordinal))
                {
                    names.Add(alias);
                }
            }
            return names;
        });
    }

    public async Task<byte[]> SignAsync(string name, byte[] data, string? promptReason, CancellationToken cancellationToken)
    {
        (Signature signature, DeviceKeyAccess access) = Guard(() =>
        {
            KeyStore store = Open();
            IPrivateKey key = PrivateKey(store, name) ?? throw new NativeKeyException(NativeKeyFailure.KeyNotFound, "No key under that name.");
            DeviceKeyAccess keyAccess = AccessOf(InfoOf(key), name);
            Signature prepared = Signature.GetInstance("SHA256withECDSA")!;
            try
            {
                prepared.InitSign(key);
            }
            catch (KeyPermanentlyInvalidatedException ex)
            {
                throw new NativeKeyException(NativeKeyFailure.KeyInvalidated, "The OS invalidated the key (a new biometric enrolment, or the lock screen removed).", ex);
            }
            return (prepared, keyAccess);
        });
        if (access != DeviceKeyAccess.None)
        {
            if (!OperatingSystem.IsAndroidVersionAtLeast(30))
            {
                throw new NativeKeyException(NativeKeyFailure.NotAvailable, "User-authenticated keys need Android 11.");
            }
            signature = await AuthenticateAsync(signature, NativeAccessPolicy.For(access), promptReason, cancellationToken).ConfigureAwait(false);
        }
        return Guard(() =>
        {
            try
            {
                signature.Update(data);
                return signature.Sign() ?? throw new NativeKeyException(NativeKeyFailure.Other, "The Keystore returned no signature.");
            }
            catch (KeyPermanentlyInvalidatedException ex)
            {
                throw new NativeKeyException(NativeKeyFailure.KeyInvalidated, "The OS invalidated the key.", ex);
            }
        });
    }

    public bool Delete(string name)
    {
        return Guard(() =>
        {
            KeyStore store = Open();
            // A listed entry existed, even one the OS invalidated and won't return.
            bool held = store.ContainsAlias(name);
            if (!held)
            {
                try
                {
                    held = PrivateKey(store, name) is not null;
                }
                catch (UnrecoverableKeyException)
                {
                    held = true;
                }
            }
            // Always asked: deleting an alias that isn't there is a no-op, and a keystore error throws rather than
            // leaving a live key behind a "deleted" answer. On Android 7-11 a first error gets a second delete
            // (LegacyKeyDelete); on Android 6 it is reported.
            LegacyKeyDelete.Run(
                () => store.DeleteEntry(name),
                () => Open().DeleteEntry(name),
                OperatingSystem.IsAndroidVersionAtLeast(31),
                OperatingSystem.IsAndroidVersionAtLeast(24),
                ex => ex is KeyStoreException);
            Note(StrongBoxNote + name, false);
            Note(CurrentSetNote + name, false);
            return held;
        });
    }

    public void Remember(string name)
    {
        Guard(() => Note(MadeNote + name, true));
    }

    public bool Remembers(string name)
    {
        return Guard(() => Notes().Has(MadeNote + name));
    }

    public void Forget(string name)
    {
        Guard(() => Note(MadeNote + name, false));
    }

    // Every Java exception leaves this class as a NativeKeyException.
    private static T Guard<T>(Func<T> call)
    {
        try
        {
            return call();
        }
        catch (NativeKeyException)
        {
            throw;
        }
        catch (UnrecoverableKeyException ex)
        {
            // Android 11-14 report a key the OS invalidated this way from KeyStore.getKey, with no cause.
            NativeKeyFailure failure = NativeKeyErrors.FromUnrecoverableKey(ex.Cause is KeyPermanentlyInvalidatedException, ex.Cause is not null, ex.Message);
            // The mapped code, never the OS text, so a probe log names the error without carrying device detail.
            LegacyKeystoreError cause = LegacyKeystoreErrors.Classify(ex.Cause?.Class?.Name, ex.Cause?.Message);
            throw new NativeKeyException(failure, "The Keystore can't load the key: " + ex.GetType().Name + " (" + cause + ")", ex);
        }
        catch (KeyPermanentlyInvalidatedException ex)
        {
            throw new NativeKeyException(NativeKeyFailure.KeyInvalidated, "The OS invalidated the key.", ex);
        }
        catch (Java.Lang.SecurityException ex)
        {
            throw new NativeKeyException(NativeKeyFailure.NotAvailable, "The app lacks a permission the Keystore needs: " + ex.GetType().Name, ex);
        }
        catch (Java.Lang.Exception ex)
        {
            throw new NativeKeyException(NativeKeyFailure.Other, "The Keystore failed: " + ex.GetType().Name, ex);
        }
    }

    private static void Guard(Action call)
    {
        Guard(() =>
        {
            call();
            return true;
        });
    }

    private static KeyStore Open()
    {
        KeyStore store = KeyStore.GetInstance(Provider)!;
        store.Load(null);
        return store;
    }

    // KeyStore.getKey hands back a generic Java object: cast it on the Java side (as MAUI's SecureStorage does). Before
    // Android 12 a null can mean the Keystore service didn't answer, so a null for a key this store made is checked again
    // (LegacyKeyLookup, bam.maui#49).
    private static IPrivateKey? PrivateKey(KeyStore store, string name)
    {
        return LegacyKeyLookup.Confirm(
            LookUp(store, name),
            name,
            OperatingSystem.IsAndroidVersionAtLeast(31),
            () => Notes().Has(MadeNote + name),
            () => LookUp(Open(), name),
            () => Aliases(Open()));
    }

    private static LegacyLookup<IPrivateKey> LookUp(KeyStore store, string name)
    {
        // Below Android 12 getKey throws UnrecoverableKeyException for every service error while reading the key; only
        // "not found", "invalidated" and "no master key" mean the key is gone (LegacyKeystoreErrors). Android 11 reports a
        // key it invalidated when the lock screen was cleared as the last (seen on the API 30 emulator).
        return LegacyKeyLookup.Read(
            () => store.GetKey(name, null)?.JavaCast<IPrivateKey>(),
            OperatingSystem.IsAndroidVersionAtLeast(31),
            ex => ex is UnrecoverableKeyException unloadable
                && LegacyKeystoreErrors.SaysGone(LegacyKeystoreErrors.Classify(unloadable.Cause?.Class?.Name, unloadable.Cause?.Message)));
    }

    private static List<string> Aliases(KeyStore store)
    {
        List<string> aliases = new List<string>();
        // An outage lists nothing rather than failing, so an empty list proves nothing (LegacyKeyLookup).
        Java.Util.IEnumeration? enumeration = store.Aliases();
        if (enumeration is null)
        {
            return aliases;
        }
        while (enumeration.HasMoreElements)
        {
            if (enumeration.NextElement()?.ToString() is { } alias)
            {
                aliases.Add(alias);
            }
        }
        return aliases;
    }

    private static KeyInfo? InfoOf(IPrivateKey? key)
    {
        if (key is null)
        {
            return null;
        }
        KeyFactory factory = KeyFactory.GetInstance(key.Algorithm, Provider)!;
        return factory.GetKeySpec(key, Java.Lang.Class.FromType(typeof(KeyInfo)))?.JavaCast<KeyInfo>();
    }

    private static DeviceKeyProtection ProtectionOf(KeyInfo? info, string name)
    {
        if (info is null)
        {
            return DeviceKeyProtection.Software;
        }
        if (OperatingSystem.IsAndroidVersionAtLeast(31))
        {
            return info.SecurityLevel switch
            {
                (int)KeyStoreSecurityLevel.Strongbox => DeviceKeyProtection.StrongBox,
                (int)KeyStoreSecurityLevel.TrustedEnvironment => DeviceKeyProtection.Hardware,
                (int)KeyStoreSecurityLevel.UnknownSecure => DeviceKeyProtection.Hardware,
                _ => DeviceKeyProtection.Software
            };
        }
#pragma warning disable CA1422 // IsInsideSecureHardware is the only answer before Android 12.
        if (!info.IsInsideSecureHardware)
        {
            return DeviceKeyProtection.Software;
        }
#pragma warning restore CA1422
        return Notes().Has(StrongBoxNote + name) ? DeviceKeyProtection.StrongBox : DeviceKeyProtection.Hardware;
    }

    // The policy as the key itself records it; every policy this store makes is told apart by these three answers, and
    // for a biometric-only key the store's own note says whether a new enrolment invalidates it (see CurrentSetNote).
    private static DeviceKeyAccess AccessOf(KeyInfo? info, string name)
    {
        if (info is null || !info.IsUserAuthenticationRequired)
        {
            return DeviceKeyAccess.None;
        }
        if (!OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            // This store makes no authenticated key below Android 11; one made elsewhere asks for whatever unlocks it.
            return DeviceKeyAccess.BiometryOrDevicePasscode;
        }
        int types = info.UserAuthenticationType;
        bool biometric = (types & AuthBiometricStrong) != 0;
        bool credential = (types & AuthDeviceCredential) != 0;
        if (biometric && credential)
        {
            return DeviceKeyAccess.BiometryOrDevicePasscode;
        }
        if (biometric)
        {
            return Notes().Has(CurrentSetNote + name) ? DeviceKeyAccess.BiometryCurrentSet : DeviceKeyAccess.Biometry;
        }
        return DeviceKeyAccess.DevicePasscode;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("android30.0")]
    private static int AuthTypes(NativeAccessPolicy policy)
    {
        int types = 0;
        if (policy.AllowsBiometry)
        {
            types |= AuthBiometricStrong;
        }
        if (policy.AllowsDevicePasscode)
        {
            types |= AuthDeviceCredential;
        }
        return types;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("android30.0")]
    private static async Task<Signature> AuthenticateAsync(Signature signature, NativeAccessPolicy policy, string? promptReason, CancellationToken cancellationToken)
    {
        Android.App.Activity activity = Microsoft.Maui.ApplicationModel.Platform.CurrentActivity
            ?? throw new NativeKeyException(NativeKeyFailure.NotAvailable, "No activity to show the prompt in.");
        TaskCompletionSource<Signature> done = new TaskCompletionSource<Signature>(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationSignal signal = new CancellationSignal();
        using CancellationTokenRegistration registration = cancellationToken.Register(() =>
        {
            signal.Cancel();
            done.TrySetException(new NativeKeyException(NativeKeyFailure.Cancelled, "The caller cancelled the prompt."));
        });
        Guard(() =>
        {
            IExecutor executor = activity.MainExecutor!;
            int authenticators = 0;
            if (policy.AllowsBiometry)
            {
                authenticators |= (int)BiometricManagerAuthenticators.BiometricStrong;
            }
            if (policy.AllowsDevicePasscode)
            {
                authenticators |= (int)BiometricManagerAuthenticators.DeviceCredential;
            }
            // A short fixed title, and the caller's reason as the description: Android 13 and 14 show the title on
            // one line that scrolls by once, but the description wraps, so a reason's last sentence is never cut off
            // (bam.maui#116's "Its hardware can't be checked." caveat).
            BiometricPrompt.Builder builder = new BiometricPrompt.Builder(activity)
                .SetTitle("Confirm it's you")!
                .SetAllowedAuthenticators(authenticators)!;
            if (!string.IsNullOrWhiteSpace(promptReason))
            {
                builder.SetDescription(promptReason);
            }
            if (!policy.AllowsDevicePasscode)
            {
                // A prompt without the device credential must offer its own way out.
                builder.SetNegativeButton("Cancel", executor, new CancelListener(done));
            }
            builder.Build().Authenticate(new BiometricPrompt.CryptoObject(signature), signal, executor, new Callback(done));
        });
        return await done.Task.ConfigureAwait(false);
    }

    private static IReadOnlyList<byte[]> Chain(string name)
    {
        Java.Security.Cert.Certificate[] chain = Open().GetCertificateChain(name) ?? Array.Empty<Java.Security.Cert.Certificate>();
        return chain.Select(certificate => certificate.GetEncoded() ?? Array.Empty<byte>()).ToList();
    }

    private static NativeKeyNotes Notes()
    {
        string root = Android.App.Application.Context.NoBackupFilesDir?.AbsolutePath
            ?? throw new NativeKeyException(NativeKeyFailure.Other, "The app has no no-backup files directory.");
        return new NativeKeyNotes(root);
    }

    private static void Note(string key, bool value)
    {
        Notes().Set(key, value);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("android28.0")]
    private sealed class Callback : BiometricPrompt.AuthenticationCallback
    {
        private readonly TaskCompletionSource<Signature> _done;

        public Callback(TaskCompletionSource<Signature> done)
        {
            _done = done;
        }

        public override void OnAuthenticationSucceeded(BiometricPrompt.AuthenticationResult? result)
        {
            Signature? signature = result?.CryptoObject?.Signature;
            if (signature is null)
            {
                _done.TrySetException(new NativeKeyException(NativeKeyFailure.Other, "The prompt returned no signature."));
                return;
            }
            _done.TrySetResult(signature);
        }

        public override void OnAuthenticationError(BiometricErrorCode errorCode, Java.Lang.ICharSequence? errString)
        {
            NativeKeyFailure failure = NativeKeyErrors.FromBiometricPromptError((int)errorCode);
            _done.TrySetException(new NativeKeyException(failure, "BiometricPrompt error " + (int)errorCode));
        }
    }

    private sealed class CancelListener : Java.Lang.Object, IDialogInterfaceOnClickListener
    {
        private readonly TaskCompletionSource<Signature> _done;

        public CancelListener(TaskCompletionSource<Signature> done)
        {
            _done = done;
        }

        public void OnClick(IDialogInterface? dialog, int which)
        {
            _done.TrySetException(new NativeKeyException(NativeKeyFailure.Cancelled, "The person cancelled the prompt."));
        }
    }
}
