namespace Bam.Maui.DeviceKeys;

/// <summary>
/// Deletes a key on Android 6-11 (bam.maui#49). Android 11 throws from <c>deleteEntry</c> for a key it invalidated when
/// the lock screen was cleared (seen on the API 30 emulator), and throws the same way when the service fails, so the
/// first error proves nothing. A second delete on a freshly loaded keystore is the service's own answer: it succeeds for
/// an entry that is gone and throws while the service is failing, so only a quiet second delete counts as done. A
/// listing can't decide it: an outage lists no aliases rather than throwing. Android 6 is the exception: its
/// <c>deleteEntry</c> returns quietly when <c>containsAlias</c> is false, which is also its answer when the service fails,
/// so a quiet retry proves nothing there. The retry runs only from Android 7 (API 24); on Android 6 a first error is
/// reported.
/// </summary>
internal static class LegacyKeyDelete
{
    /// <summary>Runs a delete.</summary>
    /// <param name="delete">The delete.</param>
    /// <param name="deleteAgain">A second delete, on a freshly loaded keystore.</param>
    /// <param name="answersReliably">Whether this Android reports a delete truthfully (Android 12 and later).</param>
    /// <param name="retryProves">Whether a quiet second delete is the service's answer (Android 7, API 24, and later).</param>
    /// <param name="isStoreError">Whether an exception is the keystore's error.</param>
    public static void Run(Action delete, Action deleteAgain, bool answersReliably, bool retryProves, Func<Exception, bool> isStoreError)
    {
        try
        {
            delete();
        }
        catch (Exception ex) when (!answersReliably && retryProves && isStoreError(ex))
        {
            deleteAgain();
        }
    }
}
