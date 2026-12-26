namespace Bam.Maui.Passkeys;

/// <summary>
/// Sends a cancel, then keeps sending it on an interval until it is disposed or runs out of tries. webauthn.dll ignores
/// <c>WebAuthNCancelCurrentOperation</c> for an operation that hasn't started yet: on a device (WebAuthn API 9,
/// bam.maui#8, 2026-12-26) a cancel sent just before <c>WebAuthNAuthenticatorGetAssertion</c> returned S_OK, and the
/// Windows Hello prompt opened anyway and stayed until the user dismissed it. Repeating the cancel until the blocking
/// call returns means one that lands too early is sent again once the operation is running.
/// </summary>
internal sealed class RepeatingCancel : IDisposable
{
    /// <summary>How often the cancel is repeated.</summary>
    internal static readonly TimeSpan DefaultInterval = TimeSpan.FromMilliseconds(100);

    /// <summary>The most times the cancel is sent: 50 at 100 ms covers the first five seconds of a prompt.</summary>
    internal const int DefaultMaximumAttempts = 50;

    private readonly Action _cancel;
    private readonly TimeSpan _interval;
    private readonly int _maximumAttempts;
    private readonly CancellationTokenSource _stop = new CancellationTokenSource();
    private int _started;
    private int _attempts;

    /// <summary>
    /// Makes a repeater.
    /// </summary>
    /// <param name="cancel">Sends the cancel once. It must not throw; an exception from it is ignored.</param>
    /// <param name="interval">The wait between sends.</param>
    /// <param name="maximumAttempts">The most sends, the first included; at least 1.</param>
    internal RepeatingCancel(Action cancel, TimeSpan interval, int maximumAttempts)
    {
        _cancel = cancel ?? throw new ArgumentNullException(nameof(cancel));
        _interval = interval;
        _maximumAttempts = Math.Max(1, maximumAttempts);
    }

    /// <summary>How many times the cancel has been sent.</summary>
    internal int Attempts => Volatile.Read(ref _attempts);

    /// <summary>The background repeats, once <see cref="Start"/> has run; for tests to wait on.</summary>
    internal Task Repeats { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Sends the cancel now and starts repeating it. Only the first call does anything. A <see cref="Start"/> after
    /// <see cref="Dispose"/> sends nothing; a <see cref="Dispose"/> that races a repeat can let that one send go out,
    /// which is harmless because each call has its own cancellation id.
    /// </summary>
    internal void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 1 || _stop.IsCancellationRequested)
        {
            return;
        }
        Send();
        if (_maximumAttempts > 1)
        {
            Repeats = Task.Run(RepeatAsync);
        }
    }

    /// <summary>Stops the repeats: the blocking call has returned.</summary>
    public void Dispose() => _stop.Cancel();

    private async Task RepeatAsync()
    {
        for (int sent = 1; sent < _maximumAttempts; sent++)
        {
            try
            {
                await Task.Delay(_interval, _stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            if (_stop.IsCancellationRequested)
            {
                return;
            }
            Send();
        }
    }

    private void Send()
    {
        Interlocked.Increment(ref _attempts);
        try
        {
            _cancel();
        }
        catch (Exception)
        {
            // The cancel is a best effort: the native call returns an HRESULT, and a failure to cancel leaves the prompt
            // to the user, as before.
        }
    }
}
