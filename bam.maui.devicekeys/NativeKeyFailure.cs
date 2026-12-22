using Bam.Encryption.DeviceKeys;

namespace Bam.Maui.DeviceKeys;

/// <summary>Why a native key operation failed, as the platform layer sees it, before it becomes a category.</summary>
internal enum NativeKeyFailure
{
    /// <summary>Anything not listed.</summary>
    Other = 0,

    /// <summary>The person dismissed the prompt, or the app cancelled it.</summary>
    Cancelled,

    /// <summary>The person was asked and didn't verify (a wrong biometric, a lockout).</summary>
    AuthenticationFailed,

    /// <summary>The platform disabled the key: biometrics or the screen lock changed under a key bound to them.</summary>
    KeyInvalidated,

    /// <summary>No key has that name.</summary>
    KeyNotFound,

    /// <summary>A key with that name already exists.</summary>
    AlreadyExists,

    /// <summary>The device can't do what the key needs (no biometric enrolled, no screen lock, no secure hardware).</summary>
    NotAvailable
}

/// <summary>
/// Maps native failures to the contract's categories, and the platforms' own codes to native failures, so each store's
/// platform code only reports what happened.  Pure: the tables are tested without a device.
/// </summary>
internal static class NativeKeyErrors
{
    /// <summary>The category for a failure.</summary>
    /// <param name="failure">What happened.</param>
    /// <returns>The category.</returns>
    internal static DeviceKeyErrorCategory Categorize(NativeKeyFailure failure)
    {
        return failure switch
        {
            NativeKeyFailure.Cancelled => DeviceKeyErrorCategory.Cancelled,
            NativeKeyFailure.AuthenticationFailed => DeviceKeyErrorCategory.UserVerificationFailed,
            NativeKeyFailure.KeyInvalidated => DeviceKeyErrorCategory.KeyInvalidated,
            NativeKeyFailure.KeyNotFound => DeviceKeyErrorCategory.KeyNotFound,
            NativeKeyFailure.AlreadyExists => DeviceKeyErrorCategory.AlreadyExists,
            NativeKeyFailure.NotAvailable => DeviceKeyErrorCategory.NotSupported,
            _ => DeviceKeyErrorCategory.PlatformFailure
        };
    }

    /// <summary>
    /// The failure for an Android <c>BiometricPrompt.AuthenticationCallback.onAuthenticationError</c> code.  The values
    /// are <c>BiometricPrompt.BIOMETRIC_ERROR_*</c> (android.hardware.biometrics, API 28-34), written out here so the
    /// mapping compiles and is tested off Android.
    /// </summary>
    /// <param name="errorCode">The code.</param>
    /// <returns>The failure.</returns>
    internal static NativeKeyFailure FromBiometricPromptError(int errorCode)
    {
        return errorCode switch
        {
            BiometricError.Canceled or BiometricError.UserCanceled or BiometricError.NegativeButton => NativeKeyFailure.Cancelled,
            BiometricError.Lockout or BiometricError.LockoutPermanent or BiometricError.Timeout => NativeKeyFailure.AuthenticationFailed,
            BiometricError.HardwareUnavailable or BiometricError.HardwareNotPresent or BiometricError.NoBiometrics
                or BiometricError.NoDeviceCredential or BiometricError.SecurityUpdateRequired => NativeKeyFailure.NotAvailable,
            _ => NativeKeyFailure.Other
        };
    }

    /// <summary>
    /// The failure for an Apple Security framework <c>OSStatus</c>.  The values are from <c>SecBase.h</c>, written out so
    /// the mapping compiles and is tested off Apple platforms.
    /// </summary>
    /// <param name="status">The status.</param>
    /// <returns>The failure.</returns>
    internal static NativeKeyFailure FromOSStatus(int status)
    {
        return status switch
        {
            AppleStatus.UserCanceled => NativeKeyFailure.Cancelled,
            AppleStatus.AuthFailed or AppleStatus.InteractionNotAllowed => NativeKeyFailure.AuthenticationFailed,
            AppleStatus.ItemNotFound => NativeKeyFailure.KeyNotFound,
            AppleStatus.DuplicateItem => NativeKeyFailure.AlreadyExists,
            AppleStatus.NotAvailable or AppleStatus.Unimplemented => NativeKeyFailure.NotAvailable,
            _ => NativeKeyFailure.Other
        };
    }

    /// <summary>The message Android gives an <c>UnrecoverableKeyException</c> for a key the OS invalidated.</summary>
    internal const string InvalidatedMessage = "User changed or deleted their auth credentials";

    /// <summary>
    /// The failure for an Android <c>UnrecoverableKeyException</c> from <c>KeyStore.getKey</c>.  Android 11-14 rethrow a
    /// key the OS invalidated with no cause and the message <see cref="InvalidatedMessage"/>; other causeless ones (an
    /// unknown algorithm, a missing or unreadable certificate) are not invalidation (bam.maui#47 review).
    /// </summary>
    /// <param name="causeIsInvalidation">Whether the cause is a <c>KeyPermanentlyInvalidatedException</c>.</param>
    /// <param name="hasCause">Whether the exception has a cause at all.</param>
    /// <param name="message">The exception's message.</param>
    /// <returns>The failure.</returns>
    internal static NativeKeyFailure FromUnrecoverableKey(bool causeIsInvalidation, bool hasCause, string? message)
    {
        if (causeIsInvalidation)
        {
            return NativeKeyFailure.KeyInvalidated;
        }
        if (!hasCause && message is not null && message.Contains(InvalidatedMessage, StringComparison.Ordinal))
        {
            return NativeKeyFailure.KeyInvalidated;
        }
        return NativeKeyFailure.Other;
    }

    /// <summary>
    /// What a keychain lookup's status means: no key only for <c>errSecItemNotFound</c>; success is a key; anything else is
    /// a failure to look, never "absent", so a locked or failing keychain is not mistaken for a removed key.
    /// </summary>
    /// <param name="status">The <c>OSStatus</c>.</param>
    /// <returns>Null when the lookup succeeded; <see cref="NativeKeyFailure.KeyNotFound"/> when there is no such item;
    /// otherwise the failure to raise.</returns>
    internal static NativeKeyFailure? FromLookupStatus(int status)
    {
        return status == 0 ? null : FromOSStatus(status);
    }

    /// <summary>
    /// The failure for a LocalAuthentication error (<c>LAError</c>, domain <c>com.apple.LocalAuthentication</c>), written
    /// out so it is tested off Apple platforms.
    /// </summary>
    /// <param name="code">The error code.</param>
    /// <returns>The failure.</returns>
    internal static NativeKeyFailure FromLocalAuthentication(long code)
    {
        return code switch
        {
            -2 or -4 or -9 => NativeKeyFailure.Cancelled,            // user, system, app cancel
            -1 or -8 => NativeKeyFailure.AuthenticationFailed,       // failed, biometry lockout
            -5 or -6 or -7 => NativeKeyFailure.NotAvailable,         // no passcode, no biometry, none enrolled
            _ => NativeKeyFailure.Other
        };
    }

    /// <summary><c>BiometricPrompt.BIOMETRIC_ERROR_*</c>.</summary>
    internal static class BiometricError
    {
        internal const int HardwareUnavailable = 1;
        internal const int UnableToProcess = 2;
        internal const int Timeout = 3;
        internal const int NoSpace = 4;
        internal const int Canceled = 5;
        internal const int Lockout = 7;
        internal const int Vendor = 8;
        internal const int LockoutPermanent = 9;
        internal const int UserCanceled = 10;
        internal const int NoBiometrics = 11;
        internal const int HardwareNotPresent = 12;
        internal const int NegativeButton = 13;
        internal const int NoDeviceCredential = 14;
        internal const int SecurityUpdateRequired = 15;
    }

    /// <summary>Security framework <c>OSStatus</c> values (<c>SecBase.h</c>).</summary>
    internal static class AppleStatus
    {
        internal const int Unimplemented = -4;
        internal const int UserCanceled = -128;
        internal const int NotAvailable = -25291;
        internal const int AuthFailed = -25293;
        internal const int DuplicateItem = -25299;
        internal const int ItemNotFound = -25300;
        internal const int InteractionNotAllowed = -25308;
    }
}
