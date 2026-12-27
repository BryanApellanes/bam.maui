namespace Bam.Maui.DeviceKeys;

/// <summary>One lookup's answer: a key, the service saying the key is gone, or neither (a plain null).</summary>
/// <typeparam name="TKey">What a lookup returns.</typeparam>
/// <param name="Key">The key, or null.</param>
/// <param name="Gone">Whether the service said the key is gone (<see cref="LegacyKeystoreErrors.SaysGone"/>).</param>
internal readonly record struct LegacyLookup<TKey>(TKey? Key, bool Gone)
    where TKey : class;

/// <summary>
/// Decides what a "no key" answer from the Android Keystore means before Android 12 (bam.maui#49).
/// <list type="bullet">
/// <item>Below Android 12, <c>KeyStore.getKey</c> answers null when the service can't be reached, as well as when
/// there is no key, so a plain null for a key the store made is checked again. A second lookup runs on a freshly loaded
/// keystore. If that is null too and the keystore still lists the alias, it is a platform failure, since a key that is
/// listed but not returned is a service that failed. Only an alias the listing doesn't have reads as absent.</item>
/// <item>A listing can't prove the service answered: an outage lists no aliases rather than throwing. So a service that
/// fails both lookups and the listing still reads as <c>KeyInvalidated</c>. That is the one case this can't tell
/// apart.</item>
/// <item>A load that throws, with the service saying the key isn't found, was invalidated or has no master key
/// (<see cref="LegacyKeystoreErrors.SaysGone"/>), is that answer: Android 11 reports a key it invalidated when the lock
/// screen was cleared the last way (seen on the API 30 emulator). Every other load error stays a failure.</item>
/// </list>
/// </summary>
internal static class LegacyKeyLookup
{
    /// <summary>
    /// Runs one lookup. Before Android 12 a load error that says the key is gone is that answer; any other error, and
    /// any error from Android 12 on, goes to the caller.
    /// </summary>
    /// <typeparam name="TKey">What a lookup returns.</typeparam>
    /// <param name="lookUp">The lookup.</param>
    /// <param name="answersReliably">Whether this Android reports a failed lookup as an error (Android 12 and later).</param>
    /// <param name="saysGone">Whether an exception is the service saying the key is gone.</param>
    /// <returns>The answer.</returns>
    public static LegacyLookup<TKey> Read<TKey>(Func<TKey?> lookUp, bool answersReliably, Func<Exception, bool> saysGone)
        where TKey : class
    {
        try
        {
            return new LegacyLookup<TKey>(lookUp(), false);
        }
        catch (Exception ex) when (!answersReliably && saysGone(ex))
        {
            return new LegacyLookup<TKey>(null, true);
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
    /// <param name="aliases">Lists the keystore's aliases.</param>
    /// <returns>The key, or null when it isn't there or the OS invalidated it.</returns>
    /// <exception cref="NativeKeyException">The keystore lists the key but didn't return it.</exception>
    public static TKey? Confirm<TKey>(LegacyLookup<TKey> first, string name, bool answersReliably, Func<bool> noted, Func<LegacyLookup<TKey>> lookAgain, Func<IEnumerable<string>> aliases)
        where TKey : class
    {
        if (first.Key is not null || first.Gone || answersReliably || !noted())
        {
            return first.Key;
        }

        LegacyLookup<TKey> second = lookAgain();
        if (second.Key is not null || second.Gone)
        {
            return second.Key;
        }

        if (aliases().Contains(name, StringComparer.Ordinal))
        {
            throw new NativeKeyException(NativeKeyFailure.Other, "The Keystore lists the key but didn't return it.");
        }

        return null;
    }
}
