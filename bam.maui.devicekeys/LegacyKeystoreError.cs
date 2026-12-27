namespace Bam.Maui.DeviceKeys;

/// <summary>
/// What an Android 6-11 Keystore error behind a failed key load says (bam.maui#49). There, <c>getKey</c> throws
/// <c>UnrecoverableKeyException</c> for every error the service gives while reading a key, with the service's error as an
/// <c>android.security.KeyStoreException</c> cause. Only three of those errors say the key is gone; the rest are failures.
/// </summary>
internal enum LegacyKeystoreError
{
    /// <summary>The exception has no cause.</summary>
    NoCause,

    /// <summary>The service has no key under the alias: <c>KEY_NOT_FOUND</c>.</summary>
    KeyNotFound,

    /// <summary>The service invalidated the key: <c>KEY_PERMANENTLY_INVALIDATED</c>.</summary>
    PermanentlyInvalidated,

    /// <summary>The keystore is locked: <c>LOCKED</c>.</summary>
    Locked,

    /// <summary>The service failed: <c>SYSTEM_ERROR</c>.</summary>
    SystemError,

    /// <summary>
    /// The user has no master key: <c>UNINITIALIZED</c>. Android 6-11's keystore gives this for a key read only when the key
    /// is stored encrypted under the user's master key and that master key doesn't exist (AOSP 11 <c>blob.cpp</c>
    /// <c>readBlob</c>, <c>user_state.cpp</c> <c>initialize</c>). The master key exists while a lock screen is set, so a
    /// healthy key reads, or answers <c>LOCKED</c> before the first unlock. Removing the lock screen deletes it, and a new one
    /// can't decrypt the old key (<c>key_store_service.cpp</c> <c>onUserPasswordChanged</c>). This is what the API 30
    /// emulator gives for a key invalidated by clearing the lock screen.
    /// </summary>
    Uninitialized,

    /// <summary>Any other error or cause.</summary>
    Other,
}

/// <summary>Reads an Android 6-11 load error's cause as a <see cref="LegacyKeystoreError"/>.</summary>
internal static class LegacyKeystoreErrors
{
    /// <summary>The Java class of the service's error.</summary>
    public const string ServiceErrorType = "android.security.KeyStoreException";

    // The fixed messages android.security.KeyStore.getKeyStoreException gives each code on Android 6-11. They're
    // framework strings, not localized text.
    private static readonly IReadOnlyDictionary<string, LegacyKeystoreError> ByMessage = new Dictionary<string, LegacyKeystoreError>(StringComparer.Ordinal)
    {
        ["Key not found"] = LegacyKeystoreError.KeyNotFound,
        ["Key permanently invalidated"] = LegacyKeystoreError.PermanentlyInvalidated,
        ["User authentication required"] = LegacyKeystoreError.Locked,
        ["System error"] = LegacyKeystoreError.SystemError,
        ["Keystore not initialized"] = LegacyKeystoreError.Uninitialized,
    };

    /// <summary>Reads a load error's cause.</summary>
    /// <param name="causeType">The cause's Java class name, or null when there is no cause.</param>
    /// <param name="causeMessage">The cause's message.</param>
    /// <returns>What the cause says.</returns>
    public static LegacyKeystoreError Classify(string? causeType, string? causeMessage)
    {
        if (causeType is null)
        {
            return LegacyKeystoreError.NoCause;
        }
        if (!string.Equals(causeType, ServiceErrorType, StringComparison.Ordinal) || causeMessage is null)
        {
            return LegacyKeystoreError.Other;
        }
        return ByMessage.TryGetValue(causeMessage, out LegacyKeystoreError error) ? error : LegacyKeystoreError.Other;
    }

    /// <summary>Whether the error is the service saying the key is gone, rather than a failure to read it.</summary>
    /// <param name="error">The error.</param>
    /// <returns>True for <see cref="LegacyKeystoreError.KeyNotFound"/>, <see cref="LegacyKeystoreError.PermanentlyInvalidated"/>
    /// and <see cref="LegacyKeystoreError.Uninitialized"/>, which a key that can still be read never gives.</returns>
    public static bool SaysGone(LegacyKeystoreError error)
    {
        return error is LegacyKeystoreError.KeyNotFound or LegacyKeystoreError.PermanentlyInvalidated or LegacyKeystoreError.Uninitialized;
    }
}
