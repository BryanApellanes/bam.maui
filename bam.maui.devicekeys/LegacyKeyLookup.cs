namespace Bam.Maui.DeviceKeys;

/// <summary>
/// Decides what a "no key" answer from the Android Keystore means before Android 12 (bam.maui#49). There,
/// <c>KeyStore.getKey</c> answers null when the Keystore service can't be reached, so a healthy key the store made
/// would read as removed, and so as <c>KeyInvalidated</c>. For a key the store made, a null is checked again: a second
/// lookup runs on a freshly loaded keystore, and the keystore must then list its aliases. A keystore that can't list
/// them is a platform failure. A listed alias with no key is not one: it is how Android 11 reports a key it invalidated
/// when the lock screen was cleared (seen on the API 30 emulator), so it reads as absent like an unlisted one.
/// </summary>
internal static class LegacyKeyLookup
{
    /// <summary>
    /// Confirms a lookup's answer.
    /// </summary>
    /// <typeparam name="TKey">What a lookup returns.</typeparam>
    /// <param name="first">The first lookup's answer.</param>
    /// <param name="name">The key's alias.</param>
    /// <param name="answersReliably">Whether this Android reports a failed lookup as an error (Android 12 and later).</param>
    /// <param name="noted">Whether the store noted that it made this key.</param>
    /// <param name="lookAgain">A second lookup, on a freshly loaded keystore.</param>
    /// <param name="aliases">Lists the keystore's aliases; throws when it can't.</param>
    /// <returns>The key, or null when it isn't there or the OS invalidated it.</returns>
    /// <exception cref="NativeKeyException">The keystore can't list its aliases.</exception>
    public static TKey? Confirm<TKey>(TKey? first, string name, bool answersReliably, Func<bool> noted, Func<TKey?> lookAgain, Func<IEnumerable<string>> aliases)
        where TKey : class
    {
        if (first is not null || answersReliably || !noted())
        {
            return first;
        }

        TKey? second = lookAgain();
        if (second is not null)
        {
            return second;
        }

        // Asked only to learn that the keystore answers: listed or not, a key it won't return isn't usable.
        if (aliases() is null)
        {
            throw new NativeKeyException(NativeKeyFailure.Other, "The Keystore didn't list its keys.");
        }

        return null;
    }
}
