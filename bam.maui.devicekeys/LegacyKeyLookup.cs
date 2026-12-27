namespace Bam.Maui.DeviceKeys;

/// <summary>
/// Decides what a "no key" answer from the Android Keystore means before Android 12 (bam.maui#49). There,
/// <c>KeyStore.getKey</c> answers null when the Keystore service can't be reached, so a healthy key the store made
/// would read as removed, and so as <c>KeyInvalidated</c>. For a key the store made, a null is checked again: a second
/// lookup runs on a freshly loaded keystore, and the keystore must then list its aliases. A keystore that can't list
/// them is a platform failure. A listed alias with no key is not one: it is how Android 11 reports a key it invalidated
/// when the lock screen was cleared (seen on the API 30 emulator), so it reads as absent like an unlisted one.
/// Android 11 also reports that key from <c>getKey</c> as an <c>UnrecoverableKeyException</c> with no invalidation
/// cause; before Android 12 <see cref="Read{TKey}"/> takes that as "no key", so it goes through the same checks.
/// </summary>
internal static class LegacyKeyLookup
{
    /// <summary>
    /// Runs one lookup. Before Android 12 a key the Keystore can't load counts as "no key", which
    /// <see cref="Confirm{TKey}"/> then checks; from Android 12 the failure is left to the caller to classify.
    /// </summary>
    /// <typeparam name="TKey">What a lookup returns.</typeparam>
    /// <param name="lookUp">The lookup.</param>
    /// <param name="answersReliably">Whether this Android reports a failed lookup as an error (Android 12 and later).</param>
    /// <param name="unloadable">Whether an exception says the Keystore couldn't load the key.</param>
    /// <returns>The key, or null.</returns>
    public static TKey? Read<TKey>(Func<TKey?> lookUp, bool answersReliably, Func<Exception, bool> unloadable)
        where TKey : class
    {
        try
        {
            return lookUp();
        }
        catch (Exception ex) when (!answersReliably && unloadable(ex))
        {
            return null;
        }
    }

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
