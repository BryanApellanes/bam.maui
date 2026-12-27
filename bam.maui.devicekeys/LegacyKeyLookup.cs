namespace Bam.Maui.DeviceKeys;

/// <summary>
/// Decides what a "no key" answer from the Android Keystore means before Android 12 (bam.maui#49). There,
/// <c>KeyStore.getKey</c> answers null when the Keystore service can't be reached, so a healthy key the store made
/// would read as removed, and so as <c>KeyInvalidated</c>. A null counts as a real absence only when the store never
/// made the key, or when a second lookup on a freshly loaded keystore also finds nothing and the aliases, listed
/// successfully, don't include it. A key the aliases list but the lookup won't return is a platform failure.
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
    /// <returns>The key, or null when it really isn't there.</returns>
    /// <exception cref="NativeKeyException">The keystore lists the key but won't return it.</exception>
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

        if (aliases().Contains(name, StringComparer.Ordinal))
        {
            throw new NativeKeyException(NativeKeyFailure.Other, "The Keystore lists the key but didn't return it.");
        }

        return null;
    }
}
