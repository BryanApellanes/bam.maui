namespace Bam.Maui.Sample;

/// <summary>
/// Runs the probe's steps one at a time, in the order they arrive (bam.maui#86): a step that arrives while another
/// waits at the device's prompt runs after it, and a step that arrives before the activity can show a prompt waits
/// until <see cref="Start"/>.  Nothing is dropped, so every step writes its line.  Steps run off the UI thread.
/// </summary>
public sealed class DeviceKeyProbeQueue
{
    private readonly DeviceKeyProbe _probe;
    private readonly object _lock = new object();
    private readonly List<string> _held = new List<string>();
    private Task _tail = Task.CompletedTask;
    private bool _started;

    /// <summary>Creates the queue over a probe.</summary>
    /// <param name="probe">The probe that runs each step.</param>
    public DeviceKeyProbeQueue(DeviceKeyProbe probe)
    {
        ArgumentNullException.ThrowIfNull(probe);
        _probe = probe;
    }

    /// <summary>Adds a step; an intent with no step (a plain launch) adds nothing.</summary>
    /// <param name="step">The intent's step, or null.</param>
    /// <returns>True when a step was added.</returns>
    public bool Enqueue(string? step)
    {
        if (step is null)
        {
            return false;
        }
        lock (_lock)
        {
            if (_started)
            {
                Chain(step);
            }
            else
            {
                _held.Add(step);
            }
        }
        return true;
    }

    /// <summary>Lets steps run: held ones first, in order.  Later calls do nothing.</summary>
    public void Start()
    {
        lock (_lock)
        {
            if (_started)
            {
                return;
            }
            _started = true;
            foreach (string step in _held)
            {
                Chain(step);
            }
            _held.Clear();
        }
    }

    /// <summary>Completes when every step added so far has written its line.</summary>
    /// <returns>The task.</returns>
    public Task IdleAsync()
    {
        lock (_lock)
        {
            return _tail;
        }
    }

    // Each step starts when the one before it has finished, on the thread pool, whatever the previous one did.
    private void Chain(string step)
    {
        _tail = _tail.ContinueWith(_ => _probe.RunAsync(step), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
    }
}
