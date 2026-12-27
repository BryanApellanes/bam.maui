using Bam.Logging;

namespace Bam.Maui.Passkeys;

/// <summary>
/// The app's <see cref="IDeviceLinkClient"/>: an <see cref="IDeviceLinkBackend"/> and the platform
/// <see cref="IPasskeyAuthenticator"/>, with every call run by the same <see cref="PasskeyOperationRunner"/> the
/// <see cref="PasskeyClient"/> uses.  Finish, approve and deny change state on the server, so they go through
/// <see cref="PasskeySendBoundary.SendAsync{TValue}"/>: once sent, the caller's token no longer decides the result.
/// The new device's calls need <see cref="PasskeyFeatures.EnableAuthentication"/>; the signed-in device's need
/// <see cref="PasskeyFeatures.EnableManagement"/>.
/// </summary>
public sealed class DeviceLinkClient : IDeviceLinkClient
{
    /// <summary>The longest wait between claims once the server rate-limits them.</summary>
    internal static readonly TimeSpan MaxClaimInterval = TimeSpan.FromSeconds(60);

    private readonly IDeviceLinkBackend? _backend;

    /// <summary>The link backend in use, or null when linking is off; for tests.</summary>
    internal IDeviceLinkBackend? Backend => _backend;
    private readonly IPasskeyAuthenticator _authenticator;
    private readonly PasskeyConfiguration _configuration;
    private readonly PasskeyErrorNormalizer _normalizer;
    private readonly PasskeyOperationRunner _runner;
    private readonly TimeProvider _time;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly DeviceLinkAvailability _availability;

    /// <summary>Creates a client.</summary>
    /// <param name="backend">The server's link routes, or null when the app has none (every call is then <c>DeviceLinkDisabled</c>).</param>
    /// <param name="authenticator">The platform authenticator.</param>
    /// <param name="configuration">The app's passkey configuration.</param>
    /// <param name="normalizer">Turns exceptions into errors.</param>
    /// <param name="logger">Where failures are recorded, or null.</param>
    public DeviceLinkClient(IDeviceLinkBackend? backend, IPasskeyAuthenticator authenticator, PasskeyConfiguration configuration, PasskeyErrorNormalizer normalizer, ILogger? logger = null)
        : this(backend, authenticator, configuration, normalizer, logger, TimeProvider.System, null, null)
    {
    }

    /// <summary>Creates a client that shares what it learns about the server's linking with the registry's other clients.</summary>
    internal DeviceLinkClient(IDeviceLinkBackend? backend, IPasskeyAuthenticator authenticator, PasskeyConfiguration configuration, PasskeyErrorNormalizer normalizer, ILogger? logger, DeviceLinkAvailability availability)
        : this(backend, authenticator, configuration, normalizer, logger, TimeProvider.System, null, availability)
    {
    }

    /// <summary>Creates a client on a given clock and delay; the seam tests use.</summary>
    internal DeviceLinkClient(IDeviceLinkBackend? backend, IPasskeyAuthenticator authenticator, PasskeyConfiguration configuration, PasskeyErrorNormalizer normalizer, ILogger? logger, TimeProvider time, Func<TimeSpan, CancellationToken, Task>? delay, DeviceLinkAvailability? availability = null)
    {
        ArgumentNullException.ThrowIfNull(authenticator);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(normalizer);
        ArgumentNullException.ThrowIfNull(time);
        _backend = backend;
        _authenticator = authenticator;
        _configuration = configuration;
        _normalizer = normalizer;
        _runner = new PasskeyOperationRunner(normalizer, logger);
        _time = time;
        _delay = delay ?? ((wait, token) => Task.Delay(wait, time, token));
        _availability = availability ?? new DeviceLinkAvailability();
    }

    /// <inheritdoc />
    public bool IsAvailable => _backend is not null && _availability.IsAvailable;

    /// <inheritdoc />
    public Task<PasskeyResult<DeviceLinkTicket>> RequestLinkAsync(DeviceLinkRequest request, CancellationToken cancellationToken = default)
    {
        return RunAsync<DeviceLinkTicket>("device link request", _configuration.Features.EnableAuthentication, async (backend, token) =>
        {
            if (request is null || string.IsNullOrWhiteSpace(request.DeviceName))
            {
                throw new PasskeyException(PasskeyErrorCategory.InvalidOptions, "A link request names this device.");
            }
            // An abandoned request just expires on the server, so asking keeps the caller's token throughout.
            DeviceLinkTicket ticket = await PasskeySendBoundary.FromBackendAsync(() => backend.RequestAsync(request, token), token).ConfigureAwait(false)
                ?? throw new PasskeyException(PasskeyErrorCategory.InvalidServerResponse, "The backend returned no link ticket.");
            if (ticket.Purpose != request.Purpose)
            {
                // The server didn't open the link this device asked for.  A pairing request answered without the Pair
                // echo comes from a server that can't pair: stop, never go on as an ordinary link (bam.maui#155).
                throw request.Purpose == DeviceLinkPurpose.Pair
                    ? new PasskeyException(PasskeyErrorCategory.FeatureDisabled, "This account server can't pair devices.", null, HttpPasskeyBackend.BackendCodes.PairingDisabled)
                    : new PasskeyException(PasskeyErrorCategory.InvalidServerResponse, "The backend opened a pairing link for an ordinary request.");
            }
            return ticket;
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<PasskeyResult<WebAuthnCreationOptions>> WaitForApprovalAsync(DeviceLinkTicket ticket, CancellationToken cancellationToken = default)
    {
        return RunAsync<WebAuthnCreationOptions>("device link wait", _configuration.Features.EnableAuthentication, async (backend, token) =>
        {
            ArgumentNullException.ThrowIfNull(ticket);
            TimeSpan pace = ticket.Interval > TimeSpan.Zero ? ticket.Interval : TimeSpan.FromSeconds(5);
            TimeSpan interval = pace;
            while (true)
            {
                // Claim first and let the server decide: it keeps an approved link claimable past the request's
                // lifetime, so an approval in the last interval must still reach this device (bam.maui#42 review).
                try
                {
                    DeviceLinkClaim claim = await PasskeySendBoundary.FromBackendAsync(() => backend.ClaimAsync(ticket, token), token).ConfigureAwait(false);
                    if (claim is not null && claim.Approved)
                    {
                        return claim.Options ?? throw new PasskeyException(PasskeyErrorCategory.InvalidServerResponse, "The approved claim carried no creation options.");
                    }
                    // A pending answer means the server is answering at its pace again.
                    interval = pace;
                }
                catch (PasskeyException passing) when (!token.IsCancellationRequested && IsPassing(passing.Category))
                {
                    // A dropped connection doesn't end the wait, the request's expiry does; a rate limit slows it down.
                    if (passing.Category == PasskeyErrorCategory.RateLimited)
                    {
                        interval = TimeSpan.FromTicks(Math.Min(interval.Ticks * 2, MaxClaimInterval.Ticks));
                    }
                    _runner.LogFailure("device link claim", passing.Category, passing);
                }
                TimeSpan left = ticket.ExpiresUtc - _time.GetUtcNow();
                if (left <= TimeSpan.Zero)
                {
                    throw new PasskeyException(PasskeyErrorCategory.ExpiredChallenge, "The link request expired before it was approved.", null, HttpPasskeyBackend.BackendCodes.DeviceLinkExpired);
                }
                // The last wait ends at the expiry, so the final claim goes out then, not up to an interval late.
                await _delay(left < interval ? left : interval, token).ConfigureAwait(false);
            }
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<PasskeyResult<PasskeySignIn>> FinishLinkAsync(DeviceLinkTicket ticket, WebAuthnCreationOptions options, string? name = null, CancellationToken cancellationToken = default)
    {
        string? passkeyName = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        return RunWithAuthenticatorAsync<PasskeySignIn>("device link finish", _configuration.Features.EnableAuthentication, async (backend, token) =>
        {
            ArgumentNullException.ThrowIfNull(ticket);
            ArgumentNullException.ThrowIfNull(options);
            WebAuthnRegistrationResponse response = await _authenticator.CreateAsync(options, token).ConfigureAwait(false)
                ?? throw new PasskeyException(PasskeyErrorCategory.PlatformFailure, "The authenticator returned no credential.");
            return await PasskeySendBoundary.SendAsync(async sent => RequireSignIn(await backend.FinishAsync(ticket, response, passkeyName, sent).ConfigureAwait(false)), token).ConfigureAwait(false);
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<PasskeyResult<DeviceLinkPreview>> PreviewAsync(string code, CancellationToken cancellationToken = default)
    {
        return RunAsync<DeviceLinkPreview>("device link preview", _configuration.Features.EnableManagement, async (backend, token) =>
        {
            string typed = RequireCode(code);
            DeviceLinkPreview preview = await PasskeySendBoundary.FromBackendAsync(() => backend.PreviewAsync(typed, token), token).ConfigureAwait(false);
            return preview ?? throw new PasskeyException(PasskeyErrorCategory.InvalidServerResponse, "The backend returned no preview.");
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<PasskeyResult> ApproveAsync(string code, string linkId, CancellationToken cancellationToken = default)
    {
        return ApproveCoreAsync(code, () => linkId, false, cancellationToken);
    }

    /// <inheritdoc />
    public Task<PasskeyResult> ApproveAsync(string code, DeviceLinkPreview preview, bool pairing, CancellationToken cancellationToken = default)
    {
        return ApproveCoreAsync(code, () =>
        {
            // Checked inside the run, after the feature and backend checks and before anything is sent or the passkey
            // prompt, so the refusal is normalized with the app's own messages like every other error.
            PasskeyException? refusal = DeviceLinkPurposeCheck.Refusal(preview, pairing);
            if (refusal is not null)
            {
                throw refusal;
            }
            return preview.LinkId;
        }, pairing, cancellationToken);
    }

    private async Task<PasskeyResult> ApproveCoreAsync(string code, Func<string> previewedLinkId, bool pairing, CancellationToken cancellationToken)
    {
        PasskeyResult<bool> result = await RunWithAuthenticatorAsync<bool>(pairing ? "device pairing approval" : "device link approval", _configuration.Features.EnableManagement, async (backend, token) =>
        {
            string linkId = previewedLinkId();
            string typed = RequireCode(code);
            if (string.IsNullOrWhiteSpace(linkId))
            {
                throw new PasskeyException(PasskeyErrorCategory.InvalidOptions, "Approving needs the previewed request's id.");
            }
            DeviceLinkApproval approval = await PasskeySendBoundary.FromBackendAsync(() => backend.BeginApprovalAsync(typed, pairing, token), token).ConfigureAwait(false);
            if (approval?.Options is null)
            {
                throw new PasskeyException(PasskeyErrorCategory.InvalidServerResponse, "The backend returned no request options.");
            }
            if (approval.Pairing != pairing)
            {
                // The flag goes back with the assertion; one the backend changed would approve something else.
                throw new PasskeyException(PasskeyErrorCategory.InvalidServerResponse, "The backend's approval doesn't carry the pairing flag it was asked for.");
            }
            if (!string.Equals(approval.LinkId, linkId, StringComparison.Ordinal))
            {
                // The code now names another request than the one the person saw: never approve what they didn't see.
                throw new PasskeyException(PasskeyErrorCategory.InvalidOptions, "The approval is for another request than the one previewed.", null, HttpPasskeyBackend.BackendCodes.DeviceLinkCodeInvalid);
            }
            WebAuthnAssertionResponse response = await _authenticator.AssertAsync(approval.Options, token).ConfigureAwait(false)
                ?? throw new PasskeyException(PasskeyErrorCategory.PlatformFailure, "The authenticator returned no assertion.");
            return await PasskeySendBoundary.SendAsync(async sent =>
            {
                await backend.CompleteApprovalAsync(approval, response, sent).ConfigureAwait(false);
                return true;
            }, token).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        return WithoutValue(result);
    }

    /// <inheritdoc />
    public async Task<PasskeyResult> DenyAsync(string linkId, CancellationToken cancellationToken = default)
    {
        PasskeyResult<bool> result = await RunAsync<bool>("device link denial", _configuration.Features.EnableManagement, async (backend, token) =>
        {
            if (string.IsNullOrWhiteSpace(linkId))
            {
                throw new PasskeyException(PasskeyErrorCategory.InvalidOptions, "Denying needs the request's id.");
            }
            return await PasskeySendBoundary.SendAsync(async sent =>
            {
                await backend.DenyAsync(linkId, sent).ConfigureAwait(false);
                return true;
            }, token).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        return WithoutValue(result);
    }

    private Task<PasskeyResult<TValue>> RunAsync<TValue>(string operation, bool enabled, Func<IDeviceLinkBackend, CancellationToken, Task<TValue>> work, CancellationToken cancellationToken)
    {
        return RunCoreAsync(operation, enabled, false, work, cancellationToken);
    }

    private Task<PasskeyResult<TValue>> RunWithAuthenticatorAsync<TValue>(string operation, bool enabled, Func<IDeviceLinkBackend, CancellationToken, Task<TValue>> work, CancellationToken cancellationToken)
    {
        return RunCoreAsync(operation, enabled, true, work, cancellationToken);
    }

    private async Task<PasskeyResult<TValue>> RunCoreAsync<TValue>(string operation, bool enabled, bool needsAuthenticator, Func<IDeviceLinkBackend, CancellationToken, Task<TValue>> work, CancellationToken cancellationToken)
    {
        PasskeyResult<TValue> result = await RunOnceAsync(operation, enabled, needsAuthenticator, work, cancellationToken).ConfigureAwait(false);
        if (result.Error?.BackendCode == HttpPasskeyBackend.BackendCodes.DeviceLinkDisabled)
        {
            // The server doesn't link devices: every client the registry resolves stops offering it.
            _availability.MarkDisabled();
        }
        return result;
    }

    private Task<PasskeyResult<TValue>> RunOnceAsync<TValue>(string operation, bool enabled, bool needsAuthenticator, Func<IDeviceLinkBackend, CancellationToken, Task<TValue>> work, CancellationToken cancellationToken)
    {
        if (!enabled)
        {
            return Task.FromResult(PasskeyResult<TValue>.Failure(_normalizer.FromCategory(PasskeyErrorCategory.FeatureDisabled)));
        }
        if (_backend is null)
        {
            return Task.FromResult(PasskeyResult<TValue>.Failure(_normalizer.Normalize(Disabled())));
        }
        IDeviceLinkBackend backend = _backend;
        return _runner.RunAsync(operation, async token =>
        {
            if (needsAuthenticator)
            {
                PasskeyCapabilities capabilities = await _runner.ProbeAsync(_authenticator, token).ConfigureAwait(false);
                if (!capabilities.IsSupported)
                {
                    return PasskeyResult<TValue>.Failure(_normalizer.FromCategory(capabilities.ToErrorCategory()));
                }
            }
            TValue value = await work(backend, token).ConfigureAwait(false);
            return PasskeyResult<TValue>.Success(value);
        }, cancellationToken);
    }

    private static bool IsPassing(PasskeyErrorCategory category)
    {
        return category is PasskeyErrorCategory.NetworkFailure or PasskeyErrorCategory.RateLimited;
    }

    private static PasskeyException Disabled()
    {
        return new PasskeyException(PasskeyErrorCategory.FeatureDisabled, "No device-link backend is registered.", null, HttpPasskeyBackend.BackendCodes.DeviceLinkDisabled);
    }

    private static string RequireCode(string code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            throw new PasskeyException(PasskeyErrorCategory.InvalidOptions, "A link code is required.", null, HttpPasskeyBackend.BackendCodes.DeviceLinkCodeInvalid);
        }
        return code.Trim();
    }

    private static PasskeySignIn RequireSignIn(PasskeySignIn? signIn)
    {
        if (signIn is null || string.IsNullOrWhiteSpace(signIn.Handle))
        {
            // Success without an identity is not a sign-in.
            throw new PasskeyException(PasskeyErrorCategory.InvalidServerResponse, "The backend did not name the signed-in account.");
        }
        return signIn;
    }

    private static PasskeyResult WithoutValue(PasskeyResult<bool> result)
    {
        return result.Error is null ? PasskeyResult.Success() : PasskeyResult.Failure(result.Error);
    }
}
