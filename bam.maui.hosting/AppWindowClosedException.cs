namespace Bam.Maui.Hosting;

/// <summary>
/// Thrown by <see cref="AppNavigation"/> when the app has no window to navigate in: before the first window exists, or
/// after Android has closed it while a reply was still on its way. A screen that awaited the move reports a navigation
/// failure instead of waiting on a move that never happened.
/// </summary>
public sealed class AppWindowClosedException : InvalidOperationException
{
    /// <summary>Creates the exception.</summary>
    public AppWindowClosedException()
        : base("The app has no window to navigate in.")
    {
    }
}
