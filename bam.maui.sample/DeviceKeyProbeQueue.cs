namespace Bam.Maui.Sample;

/// <summary>
/// Runs the probe's steps one at a time, in the order they arrive (bam.maui#86), and only while the app can show the
/// device's prompt.  The activity opens the gate when its window gains focus and closes it when the window loses
/// focus: behind the lock screen, while another app is in front, or while the system's prompt is showing.  Each step
/// waits at the gate before it starts, so a step sent while the device is locked waits for it to be unlocked rather
/// than failing with no prompt shown.  A step that has already started finishes.  Nothing is dropped, so every step
/// writes its line.  Steps run off the UI thread.
/// </summary>
public sealed class DeviceKeyProbeQueue
{
    private readonly DeviceKeyProbe _probe;
    private readonly object _lock = new object();
    private Task _tail = Task.CompletedTask;
    private TaskCompletionSource _gate = NewGate();

    /// <summary>Creates the queue over a probe, with its gate closed.</summary>
    /// <param name="probe">The probe that runs each step.</param>
    public DeviceKeyProbeQueue(DeviceKeyProbe probe)
    {
        ArgumentNullException.ThrowIfNull(probe);
        _probe = probe;
    }

    /// <summary>Whether a step may start now.</summary>
    public bool IsOpen
    {
        get
        {
            lock (_lock)
            {
                return _gate.Task.IsCompleted;
            }
        }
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
            // Each step starts when the one before it has finished and the gate is open, on the thread pool.
            _tail = _tail.ContinueWith(_ => RunWhenOpenAsync(step), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
        }
        return true;
    }

    /// <summary>Opens the gate: the app can show a prompt.  Waiting steps start, in order.</summary>
    public void Open()
    {
        lock (_lock)
        {
            _gate.TrySetResult();
        }
    }

    /// <summary>Closes the gate: the app can't show a prompt.  The next step waits for <see cref="Open"/>.</summary>
    public void Close()
    {
        lock (_lock)
        {
            if (_gate.Task.IsCompleted)
            {
                _gate = NewGate();
            }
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

    private async Task RunWhenOpenAsync(string step)
    {
        // The gate is checked when the step is about to start, not when it was queued, and checked again after any
        // wait, because it can close between being opened and the step getting the thread.
        while (true)
        {
            Task gate;
            lock (_lock)
            {
                gate = _gate.Task;
            }
            if (gate.IsCompleted)
            {
                break;
            }
            await gate.ConfigureAwait(false);
        }
        await _probe.RunAsync(step).ConfigureAwait(false);
    }

    private static TaskCompletionSource NewGate()
    {
        return new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
