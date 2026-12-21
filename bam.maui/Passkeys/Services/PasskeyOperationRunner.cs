using Bam.Logging;

namespace Bam.Maui.Passkeys;

/// <summary>
/// Runs one client operation and turns whatever it threw into a <see cref="PasskeyResult{TValue}"/>, the same way for
/// every client (bam.maui#40).  The order of its catches is the send rule's second half (<see cref="PasskeySendBoundary"/>):
/// a sent request's failure is reported as itself before anything is read as the caller's cancellation, so a client
/// built on this runner can't get that order wrong.  Failures are logged by operation, category and exception type
/// names only: exception messages can carry server text or payload fragments.
/// </summary>
internal sealed class PasskeyOperationRunner
{
    private readonly PasskeyErrorNormalizer _normalizer;
    private readonly ILogger? _logger;

    /// <summary>Creates a runner.</summary>
    /// <param name="normalizer">Turns exceptions into errors.</param>
    /// <param name="logger">Where failures are logged; null for none.</param>
    internal PasskeyOperationRunner(PasskeyErrorNormalizer normalizer, ILogger? logger)
    {
        _normalizer = normalizer ?? throw new ArgumentNullException(nameof(normalizer));
        _logger = logger;
    }

    /// <summary>The normalizer the runner reports with.</summary>
    internal PasskeyErrorNormalizer Normalizer => _normalizer;

    /// <summary>Runs an operation.</summary>
    /// <typeparam name="TValue">What the operation returns on success.</typeparam>
    /// <param name="operation">The operation's name, for the log.</param>
    /// <param name="attempt">The operation; it may return a failure itself (an unsupported device) or throw.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>The result.  Never throws.</returns>
    internal async Task<PasskeyResult<TValue>> RunAsync<TValue>(string operation, Func<CancellationToken, Task<PasskeyResult<TValue>>> attempt, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return await attempt(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception sentFailure) when (PasskeySendBoundary.IsSent(sentFailure, out Exception? sent))
        {
            // The request reached the server, so the caller's cancellation no longer decides the outcome: report the
            // failure itself, which is what the server did (or what the transport could tell us about it).
            PasskeyError error = _normalizer.Normalize(sent);
            LogFailure(operation, error.Category, sent);
            return PasskeyResult<TValue>.Failure(error);
        }
        catch (Exception exception)
        {
            // The caller's cancellation wins over whatever shape the failure took on the way out.
            PasskeyError error = cancellationToken.IsCancellationRequested
                ? _normalizer.FromCategory(PasskeyErrorCategory.UserCancelled)
                : _normalizer.Normalize(exception);
            LogFailure(operation, error.Category, exception);
            return PasskeyResult<TValue>.Failure(error);
        }
    }

    /// <summary>
    /// Asks the authenticator what the device supports.  A cancelled probe throws (it says nothing about the device);
    /// any other failure is logged and reported as unsupported.
    /// </summary>
    /// <param name="authenticator">The platform authenticator.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>The capabilities.</returns>
    internal async Task<PasskeyCapabilities> ProbeAsync(IPasskeyAuthenticator authenticator, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            PasskeyCapabilities? capabilities = await authenticator.GetCapabilitiesAsync(cancellationToken).ConfigureAwait(false);
            return capabilities ?? PasskeyCapabilities.Unsupported();
        }
        catch (Exception exception) when (cancellationToken.IsCancellationRequested)
        {
            // A cancelled probe says nothing about the device; reporting "not supported" here would hide passkeys on a
            // device that has them.  The token decides, not the exception: platform APIs signal cancellation in their
            // own ways, and whatever the authenticator threw after the caller cancelled is still a cancelled probe.
            throw new OperationCanceledException("The capability probe was cancelled.", exception, cancellationToken);
        }
        catch (Exception exception)
        {
            // A probe that fails is reported as not supported; claiming support here would send the user into a ceremony that cannot run.
            // Nobody cancelled, so a cancellation thrown here is a failed probe and is logged as one.
            PasskeyErrorCategory category = PasskeyErrorNormalizer.Categorize(exception);
            LogFailure("capability probe", category == PasskeyErrorCategory.UserCancelled ? PasskeyErrorCategory.PlatformFailure : category, exception);
            return PasskeyCapabilities.Unsupported();
        }
    }

    /// <summary>Logs a failure by type names only.  Never throws.</summary>
    /// <param name="operation">The operation's name.</param>
    /// <param name="category">The category it was reported as.</param>
    /// <param name="exception">What was thrown.</param>
    internal void LogFailure(string operation, PasskeyErrorCategory category, Exception exception)
    {
        if (_logger is null)
        {
            return;
        }
        try
        {
            // Type names only: exception messages can carry server text or payload fragments.
            if (category == PasskeyErrorCategory.UserCancelled)
            {
                // The caller's cancellation can win a race against a real failure; the type names keep that failure findable.
                _logger.Info("Passkey {0} cancelled: exception {1}, cause {2}.", operation, exception.GetType().Name, CauseOf(exception));
            }
            else
            {
                _logger.Warning("Passkey {0} failed: category {1}, exception {2}, cause {3}.", operation, category.ToString(), exception.GetType().Name, CauseOf(exception));
            }
        }
        catch (Exception)
        {
            // A logger that throws must not turn a reported failure into an unhandled one.
        }
    }

    private static string CauseOf(Exception exception)
    {
        return exception.InnerException is null ? "none" : exception.InnerException.GetType().Name;
    }
}
