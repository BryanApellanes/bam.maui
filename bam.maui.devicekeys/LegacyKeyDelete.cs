namespace Bam.Maui.DeviceKeys;

/// <summary>
/// Deletes a key on Android 6-11 (bam.maui#49). Android 11 throws from <c>deleteEntry</c> for a key it invalidated when
/// the lock screen was cleared (seen on the API 30 emulator), and throws the same way when the service fails, so the
/// first error proves nothing. A second delete on a freshly loaded keystore is the service's own answer: it succeeds for
/// an entry that is gone and throws while the service is failing, so only a quiet second delete counts as done. A
/// listing can't decide it: an outage lists no aliases rather than throwing.
/// </summary>
internal static class LegacyKeyDelete
{
    /// <summary>Runs a delete.</summary>
    /// <param name="delete">The delete.</param>
    /// <param name="deleteAgain">A second delete, on a freshly loaded keystore.</param>
    /// <param name="answersReliably">Whether this Android reports a delete truthfully (Android 12 and later).</param>
    /// <param name="isStoreError">Whether an exception is the keystore's error.</param>
    public static void Run(Action delete, Action deleteAgain, bool answersReliably, Func<Exception, bool> isStoreError)
    {
        try
        {
            delete();
        }
        catch (Exception ex) when (!answersReliably && isStoreError(ex))
        {
            deleteAgain();
        }
    }
}
