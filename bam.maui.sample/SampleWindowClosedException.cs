namespace Bam.Maui.Sample;

/// <summary>
/// Thrown by <see cref="SampleNavigator"/> when the app has no window to navigate in: before the first window exists,
/// or after Android has closed it while a reply was still on its way.
/// </summary>
public sealed class SampleWindowClosedException : InvalidOperationException
{
    /// <summary>Creates the exception.</summary>
    public SampleWindowClosedException()
        : base("The app has no window to navigate in.")
    {
    }
}
