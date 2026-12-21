using Android.Content;
using Android.Content.PM;
using Android.Hardware.Biometrics;
using Android.OS;
using Android.Security.Keystore;
using Bam.Encryption.DeviceKeys;
using Java.Security;
using Java.Security.Spec;
using Java.Util.Concurrent;
using Signature = Java.Security.Signature;

namespace Bam.Maui.DeviceKeys;

/// <summary>
/// The Android Keystore under <see cref="NativeDeviceKeyStore"/>: P-256 keys in StrongBox or the TEE, user
/// authentication through <c>setUserAuthenticationParameters</c> (Android 11+) and BiometricPrompt, key attestation
/// through <c>setAttestationChallenge</c>.  The access policy is recorded in the app's private preferences, because the
/// Keystore can't tell "biometry or passcode" from "user presence" afterwards.
/// Hardware-backed keys with a purpose and digest need Android 6 (API 23); <see cref="NativeDeviceKeyStore.ForThisDevice"/>
/// gives no store below that.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("android23.0")]
internal sealed class AndroidKeystorePlatform : INativeKeyPlatform
{
    private const string Provider = "AndroidKeyStore";
    private const string Preferences = "bam.devicekeys";

    private static readonly IReadOnlyList<DeviceKeyAccess> NoneOnly = Array.AsReadOnly(new[] { DeviceKeyAccess.None });

    public NativeKeyPlatformCapabilities Probe()
    {
        bool strongBox = OperatingSystem.IsAndroidVersionAtLeast(28)
            && Android.App.Application.Context.PackageManager?.HasSystemFeature(PackageManager.FeatureStrongboxKeystore) == true;
        // Per-use authentication with a chosen authenticator needs Android 11's setUserAuthenticationParameters.
        IReadOnlyList<DeviceKeyAccess> access = OperatingSystem.IsAndroidVersionAtLeast(30) ? NativeAccessPolicy.Supported : NoneOnly;
        return new NativeKeyPlatformCapabilities(true, strongBox, OperatingSystem.IsAndroidVersionAtLeast(24), access);
    }

    public NativeKeyMaterial Generate(string name, NativeAccessPolicy policy, bool strongBox, byte[]? attestationChallenge, DateTimeOffset createdUtc)
    {
        try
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
            KeyPairGenerator generator = KeyPairGenerator.GetInstance(KeyProperties.KeyAlgorithmEc, Provider)!;
            generator.Initialize(builder.Build());
            generator.GenerateKeyPair();
            Remember(name, policy.Access);
            NativeKeyMaterial material = Find(name) ?? throw new NativeKeyException(NativeKeyFailure.Other, "The new key can't be read back.");
            return material with { AttestationCertificates = attestationChallenge is null ? null : Chain(name) };
        }
        catch (StrongBoxUnavailableException ex)
        {
            throw new NativeKeyException(NativeKeyFailure.NotAvailable, "StrongBox is unavailable.", ex);
        }
        catch (Java.Lang.Exception ex) when (ex is ProviderException or InvalidAlgorithmParameterException or Java.Lang.IllegalStateException)
        {
            // An authenticated key on a device with no lock screen fails here.
            Forget(name);
            throw new NativeKeyException(NativeKeyFailure.NotAvailable, "The Keystore refused the key: " + ex.GetType().Name, ex);
        }
    }

    public NativeKeyMaterial? Find(string name)
    {
        KeyStore store = Open();
        if (!store.ContainsAlias(name))
        {
            return null;
        }
        byte[] spki = store.GetCertificate(name)?.PublicKey?.GetEncoded()
            ?? throw new NativeKeyException(NativeKeyFailure.Other, "The key has no public half.");
        DateTimeOffset created = store.GetCreationDate(name) is { } date ? DateTimeOffset.FromUnixTimeMilliseconds(date.Time) : DateTimeOffset.MinValue;
        return new NativeKeyMaterial(spki, NativePublicKeyFormat.Spki, ProtectionOf(store, name), Recalled(name), created);
    }

    public IReadOnlyList<string> Names(string prefix)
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
    }

    public async Task<byte[]> SignAsync(string name, byte[] data, string? promptReason, CancellationToken cancellationToken)
    {
        KeyStore store = Open();
        if (!store.ContainsAlias(name) || store.GetKey(name, null) is not IPrivateKey key)
        {
            throw new NativeKeyException(NativeKeyFailure.KeyNotFound, "No key under that name.");
        }
        Signature signature = Signature.GetInstance("SHA256withECDSA")!;
        try
        {
            signature.InitSign(key);
        }
        catch (KeyPermanentlyInvalidatedException ex)
        {
            throw new NativeKeyException(NativeKeyFailure.KeyInvalidated, "The OS invalidated the key (a new biometric enrolment, or the lock screen removed).", ex);
        }
        DeviceKeyAccess access = Recalled(name);
        if (access != DeviceKeyAccess.None)
        {
            if (!OperatingSystem.IsAndroidVersionAtLeast(30))
            {
                throw new NativeKeyException(NativeKeyFailure.NotAvailable, "User-authenticated keys need Android 11.");
            }
            signature = await AuthenticateAsync(signature, NativeAccessPolicy.For(access), promptReason, cancellationToken).ConfigureAwait(false);
        }
        try
        {
            signature.Update(data);
            return signature.Sign() ?? throw new NativeKeyException(NativeKeyFailure.Other, "The Keystore returned no signature.");
        }
        catch (KeyPermanentlyInvalidatedException ex)
        {
            throw new NativeKeyException(NativeKeyFailure.KeyInvalidated, "The OS invalidated the key.", ex);
        }
        catch (SignatureException ex)
        {
            throw new NativeKeyException(NativeKeyFailure.Other, "The Keystore couldn't sign.", ex);
        }
    }

    public bool Delete(string name)
    {
        KeyStore store = Open();
        bool held = store.ContainsAlias(name);
        if (held)
        {
            store.DeleteEntry(name);
        }
        Forget(name);
        return held;
    }

    private static KeyStore Open()
    {
        KeyStore store = KeyStore.GetInstance(Provider)!;
        store.Load(null);
        return store;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("android30.0")]
    private static int AuthTypes(NativeAccessPolicy policy)
    {
        int types = 0;
        if (policy.AllowsBiometry)
        {
            types |= (int)KeyPropertiesAuthType.BiometricStrong;
        }
        if (policy.AllowsDevicePasscode)
        {
            types |= (int)KeyPropertiesAuthType.DeviceCredential;
        }
        return types;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("android30.0")]
    private static async Task<Signature> AuthenticateAsync(Signature signature, NativeAccessPolicy policy, string? promptReason, CancellationToken cancellationToken)
    {
        Android.App.Activity activity = Microsoft.Maui.ApplicationModel.Platform.CurrentActivity
            ?? throw new NativeKeyException(NativeKeyFailure.NotAvailable, "No activity to show the prompt in.");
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
        BiometricPrompt.Builder builder = new BiometricPrompt.Builder(activity)
            .SetTitle(string.IsNullOrWhiteSpace(promptReason) ? "Confirm it's you" : promptReason)
            .SetAllowedAuthenticators(authenticators);
        TaskCompletionSource<Signature> done = new TaskCompletionSource<Signature>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!policy.AllowsDevicePasscode)
        {
            // A prompt without the device credential must offer its own way out.
            builder.SetNegativeButton("Cancel", executor, new CancelListener(done));
        }
        using CancellationSignal signal = new CancellationSignal();
        using CancellationTokenRegistration registration = cancellationToken.Register(() =>
        {
            signal.Cancel();
            done.TrySetException(new NativeKeyException(NativeKeyFailure.Cancelled, "The caller cancelled the prompt."));
        });
        builder.Build().Authenticate(new BiometricPrompt.CryptoObject(signature), signal, executor, new Callback(done));
        return await done.Task.ConfigureAwait(false);
    }

    private static IReadOnlyList<byte[]> Chain(string name)
    {
        Java.Security.Cert.Certificate[] chain = Open().GetCertificateChain(name) ?? Array.Empty<Java.Security.Cert.Certificate>();
        return chain.Select(certificate => certificate.GetEncoded() ?? Array.Empty<byte>()).ToList();
    }

    private static DeviceKeyProtection ProtectionOf(KeyStore store, string name)
    {
        if (store.GetKey(name, null) is not IPrivateKey key)
        {
            return DeviceKeyProtection.Software;
        }
        KeyFactory factory = KeyFactory.GetInstance(key.Algorithm, Provider)!;
        KeyInfo info = (KeyInfo)factory.GetKeySpec(key, Java.Lang.Class.FromType(typeof(KeyInfo)))!;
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
        return info.IsInsideSecureHardware ? DeviceKeyProtection.Hardware : DeviceKeyProtection.Software;
#pragma warning restore CA1422
    }

    private static ISharedPreferences Prefs()
    {
        return Android.App.Application.Context.GetSharedPreferences(Preferences, FileCreationMode.Private)!;
    }

    private static void Remember(string name, DeviceKeyAccess access)
    {
        Prefs().Edit()!.PutInt(name, (int)access)!.Commit();
    }

    private static void Forget(string name)
    {
        Prefs().Edit()!.Remove(name)!.Commit();
    }

    private static DeviceKeyAccess Recalled(string name)
    {
        int stored = Prefs().GetInt(name, (int)DeviceKeyAccess.None);
        return Enum.IsDefined(typeof(DeviceKeyAccess), stored) ? (DeviceKeyAccess)stored : DeviceKeyAccess.None;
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
