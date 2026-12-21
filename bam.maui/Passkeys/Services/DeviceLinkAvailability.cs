namespace Bam.Maui.Passkeys;

/// <summary>
/// Whether this app's server links devices, shared by every <see cref="DeviceLinkClient"/> the registry resolves.  It
/// starts available and turns off for the rest of the process once any link call ends in <c>DeviceLinkDisabled</c> (no
/// link backend, or the server answered a link route with a bare 404), so the screens stop offering linking
/// (bam.maui#40).  A server that turns linking on later is picked up on the app's next start.
/// </summary>
internal sealed class DeviceLinkAvailability
{
    private volatile bool _disabled;

    /// <summary>True until a link call has reported <c>DeviceLinkDisabled</c>.</summary>
    public bool IsAvailable => !_disabled;

    /// <summary>Records that the server doesn't link devices.</summary>
    public void MarkDisabled()
    {
        _disabled = true;
    }
}
