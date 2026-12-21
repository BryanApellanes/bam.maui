using System.Diagnostics.CodeAnalysis;

namespace Bam.Maui.Passkeys;

/// <summary>
/// The rule for requests that change state on the server, shared by every client that sends them (bam.maui#35, #40).
/// It has two halves, and a client needs both:
/// <list type="bullet">
/// <item><b>Send</b> (<see cref="SendAsync{TValue}"/>): the caller's token cancels only up to the moment the request is
/// sent.  After that the call runs on <see cref="CancellationToken.None"/>, so the result is what the server did.  A cancel
/// that arrived while the request was in flight would otherwise report <see cref="PasskeyErrorCategory.UserCancelled"/>
/// for an account that was created, a passkey that was added or removed, or a session that ended.  The backend's own
/// timeout still bounds the exchange (<see cref="PasskeyHttpBackendOptions.Timeout"/> for the HTTP backend).</item>
/// <item><b>Unwrap</b> (<see cref="IsSent"/>): a failure from a sent request comes back wrapped, so the client's run
/// wrapper can tell it from a cancel.  The wrapper must check <see cref="IsSent"/> first, before treating anything as the
/// caller's cancellation, and report the inner failure whatever the caller's token says.</item>
/// </list>
/// </summary>
internal static class PasskeySendBoundary
{
    /// <summary>Sends a state-changing request: the caller can cancel until it is sent, and not after.</summary>
    /// <typeparam name="TValue">What the call returns.</typeparam>
    /// <param name="call">The backend call; it is given <see cref="CancellationToken.None"/>.</param>
    /// <param name="cancellationToken">The caller's token, checked once before sending.</param>
    /// <returns>What the call returned.</returns>
    /// <exception cref="OperationCanceledException">The caller cancelled before the request was sent.</exception>
    /// <exception cref="Exception">Any failure of the call itself, wrapped so <see cref="IsSent"/> recognizes it.</exception>
    internal static async Task<TValue> SendAsync<TValue>(Func<CancellationToken, Task<TValue>> call, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return await FromBackendAsync(() => call(CancellationToken.None), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            throw new SentRequestFailedException(exception);
        }
    }

    /// <summary>
    /// Awaits a backend call.  A cancellation the caller did not ask for is the transport giving up, so it is rethrown as
    /// a network failure instead of being mistaken for the user's choice.
    /// </summary>
    /// <typeparam name="TValue">What the call returns.</typeparam>
    /// <param name="call">The backend call.</param>
    /// <param name="cancellationToken">The caller's token, which decides whether a cancellation was asked for.</param>
    /// <returns>What the call returned.</returns>
    internal static async Task<TValue> FromBackendAsync<TValue>(Func<Task<TValue>> call, CancellationToken cancellationToken)
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new PasskeyException(PasskeyErrorCategory.NetworkFailure, "The backend call was cancelled without the caller cancelling.", exception);
        }
    }

    /// <summary>Whether an exception is a sent request's failure, and if so the failure to report.</summary>
    /// <param name="exception">What the work threw.</param>
    /// <param name="failure">The sent request's own failure, when it is one.</param>
    /// <returns>True when the request had been sent, so the caller's cancellation doesn't decide the outcome.</returns>
    internal static bool IsSent(Exception exception, [NotNullWhen(true)] out Exception? failure)
    {
        if (exception is SentRequestFailedException sent)
        {
            failure = sent.InnerException ?? sent;
            return true;
        }
        failure = null;
        return false;
    }

    /// <summary>
    /// Carries a failure from a state-changing call, so the caller's cancellation doesn't override it; never leaves the
    /// clients.  It also wraps a throw from before the request went out (a backend's own argument check), which is still
    /// that call's real failure rather than a cancel.
    /// </summary>
    private sealed class SentRequestFailedException : Exception
    {
        public SentRequestFailedException(Exception inner) : base("A request sent to the backend failed.", inner) { }
    }
}
