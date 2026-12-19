using Bam.Logging;

namespace Bam.Maui.Passkeys;

/// <summary>
/// Runs passkey ceremonies by passing WebAuthn JSON between the <see cref="IPasskeyBackend"/>
/// and the <see cref="IPasskeyAuthenticator"/>.  It decides nothing about security: the operating
/// system owns the prompt and the key, the backend owns verification, and an operation succeeds
/// only when the backend's <c>Complete</c> call returns.
/// <para>
/// Every exception from either collaborator is caught and returned as a failed
/// <see cref="PasskeyResult"/>.  Failures are logged by operation, category and exception type
/// names only; exception messages and WebAuthn payloads are never logged.
/// </para>
/// <para>
/// A cancellation is reported as <see cref="PasskeyErrorCategory.UserCancelled"/> only when the
/// caller's token was cancelled or the authenticator reported it; once the caller's token is
/// cancelled, any failure of that operation is reported as cancelled, up to the moment its
/// state-changing request is sent.  From then on the request goes out with a token the client never
/// cancels, and the result is what the server did, success included; the backend's own timeout
/// bounds the wait.  A cancellation thrown by the
/// backend while the caller's token is live (an aborted request, the backend's own timeout) is a
/// <see cref="PasskeyErrorCategory.NetworkFailure"/>, so a network fault never looks like the
/// user's choice.
/// </para>
/// </summary>
public sealed class PasskeyClient : IPasskeyClient
{
    private readonly IPasskeyBackend _backend;
    private readonly IPasskeyAuthenticator _authenticator;
    private readonly PasskeyConfiguration _configuration;
    private readonly PasskeyErrorNormalizer _normalizer;
    private readonly ILogger? _logger;

    /// <summary>Creates the client.</summary>
    /// <param name="backend">The relying-party server.</param>
    /// <param name="authenticator">The platform authenticator.</param>
    /// <param name="configuration">The app's passkey configuration; its feature switches gate each operation.</param>
    /// <param name="normalizer">Turns exceptions into user-safe errors.</param>
    /// <param name="logger">Where failures are recorded, or null to record nothing.</param>
    public PasskeyClient(IPasskeyBackend backend, IPasskeyAuthenticator authenticator, PasskeyConfiguration configuration, PasskeyErrorNormalizer normalizer, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(backend);
        ArgumentNullException.ThrowIfNull(authenticator);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(normalizer);
        _backend = backend;
        _authenticator = authenticator;
        _configuration = configuration;
        _normalizer = normalizer;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<bool> IsSupportedAsync(CancellationToken cancellationToken = default)
    {
        PasskeyCapabilities capabilities = await GetCapabilitiesAsync(cancellationToken).ConfigureAwait(false);
        return capabilities.IsSupported;
    }

    /// <inheritdoc />
    public async Task<PasskeyCapabilities> GetCapabilitiesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            PasskeyCapabilities? capabilities = await _authenticator.GetCapabilitiesAsync(cancellationToken).ConfigureAwait(false);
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

    /// <inheritdoc />
    public Task<PasskeyResult<PasskeySignIn>> RegisterPasskeyAsync(PasskeyRegistrationRequest request, CancellationToken cancellationToken = default)
    {
        return RunAsync<PasskeySignIn>("registration", _configuration.Features.EnableRegistration, true, async token =>
        {
            if (request is null || string.IsNullOrWhiteSpace(request.Handle))
            {
                throw new PasskeyException(PasskeyErrorCategory.InvalidOptions, "A registration request with a handle is required.");
            }
            PasskeyRegistrationChallenge challenge = await FromBackend(() => _backend.BeginRegistrationAsync(request, token), token).ConfigureAwait(false);
            if (challenge?.Options is null)
            {
                throw new PasskeyException(PasskeyErrorCategory.InvalidServerResponse, "The backend returned no creation options.");
            }
            WebAuthnRegistrationResponse response = Require(await _authenticator.CreateAsync(challenge.Options, token).ConfigureAwait(false));
            PasskeyRegistrationRequest completion = string.IsNullOrWhiteSpace(challenge.Handle) ? request : request with { Handle = challenge.Handle };
            return await Sent(async sent => RequireSignIn(await _backend.CompleteRegistrationAsync(completion, response, sent).ConfigureAwait(false)), token).ConfigureAwait(false);
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<PasskeyResult<string>> AddPasskeyAsync(string? name = null, CancellationToken cancellationToken = default)
    {
        string? passkeyName = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        return RunAsync<string>("additional registration", _configuration.Features.EnableManagement, true, async token =>
        {
            WebAuthnCreationOptions options = await FromBackend(() => _backend.BeginAdditionalRegistrationAsync(token), token).ConfigureAwait(false);
            if (options is null)
            {
                throw new PasskeyException(PasskeyErrorCategory.InvalidServerResponse, "The backend returned no creation options.");
            }
            WebAuthnRegistrationResponse response = Require(await _authenticator.CreateAsync(options, token).ConfigureAwait(false));
            return await Sent(async sent => RequireNewCredentialId(await _backend.CompleteAdditionalRegistrationAsync(response, passkeyName, sent).ConfigureAwait(false)), token).ConfigureAwait(false);
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<PasskeyResult<PasskeySignIn>> AuthenticateAsync(CancellationToken cancellationToken = default)
    {
        bool enabled = _configuration.Features.EnableAuthentication && _configuration.Features.EnableUsernameLessAuthentication;
        return RunAsync<PasskeySignIn>("username-less authentication", enabled, true, token => SignInAsync(null, token), cancellationToken);
    }

    /// <inheritdoc />
    public Task<PasskeyResult<PasskeySignIn>> AuthenticateWithUsernameAsync(string handle, CancellationToken cancellationToken = default)
    {
        return RunAsync<PasskeySignIn>("authentication", _configuration.Features.EnableAuthentication, true, token =>
        {
            if (string.IsNullOrWhiteSpace(handle))
            {
                throw new PasskeyException(PasskeyErrorCategory.InvalidOptions, "A handle is required for username-first sign-in.");
            }
            return SignInAsync(handle, token);
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<PasskeyResult<IReadOnlyList<PasskeyCredential>>> GetRegisteredPasskeysAsync(CancellationToken cancellationToken = default)
    {
        return RunAsync<IReadOnlyList<PasskeyCredential>>("passkey listing", _configuration.Features.EnableManagement, false, async token =>
        {
            IReadOnlyList<PasskeyCredential> credentials = await FromBackend(() => _backend.GetPasskeysAsync(token), token).ConfigureAwait(false);
            return credentials ?? throw new PasskeyException(PasskeyErrorCategory.InvalidServerResponse, "The backend returned no credential list.");
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<PasskeyResult<PasskeyList>> GetPasskeyListAsync(CancellationToken cancellationToken = default)
    {
        return RunAsync<PasskeyList>("passkey listing", _configuration.Features.EnableManagement, false, async token =>
        {
            PasskeyList list = await FromBackend(() => _backend.GetPasskeyListAsync(token), token).ConfigureAwait(false);
            if (list?.Passkeys is null)
            {
                throw new PasskeyException(PasskeyErrorCategory.InvalidServerResponse, "The backend returned no credential list.");
            }
            return list;
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<PasskeyResult<PasskeySignOut>> DeletePasskeyAsync(string credentialId, CancellationToken cancellationToken = default)
    {
        return DeletePasskeyAsync(credentialId, PasskeyKeySetRemoval.Default, cancellationToken);
    }

    /// <inheritdoc />
    public Task<PasskeyResult<PasskeySignOut>> DeletePasskeyAsync(string credentialId, PasskeyKeySetRemoval keySet, CancellationToken cancellationToken = default)
    {
        return RunAsync<PasskeySignOut>("passkey deletion", _configuration.Features.EnableManagement, false, async token =>
        {
            RequireCredentialId(credentialId);
            if (!Enum.IsDefined(keySet))
            {
                throw new PasskeyException(PasskeyErrorCategory.InvalidOptions, "Unknown key-set removal choice.");
            }
            return await Sent(async sent => RequireSignOut(await _backend.DeletePasskeyAsync(credentialId, keySet, sent).ConfigureAwait(false)), token).ConfigureAwait(false);
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<PasskeyResult<PasskeySignOut>> HandOverKeySetAsync(string credentialId, string? heirCredentialId = null, CancellationToken cancellationToken = default)
    {
        string? heir = string.IsNullOrWhiteSpace(heirCredentialId) ? null : heirCredentialId;
        return RunAsync<PasskeySignOut>("key-set handover", _configuration.Features.EnableManagement, true, async token =>
        {
            RequireCredentialId(credentialId);
            if (string.Equals(heir, credentialId, StringComparison.Ordinal))
            {
                // The backend refuses this too; refusing here keeps the system prompt from coming up for nothing.
                throw new PasskeyException(PasskeyErrorCategory.InvalidOptions, "The key set can't be handed to the passkey being removed.");
            }
            PasskeyHandoverChallenge challenge = await FromBackend(() => _backend.BeginKeySetHandoverAsync(credentialId, heir, token), token).ConfigureAwait(false);
            if (challenge?.Options is null || string.IsNullOrWhiteSpace(challenge.HandoverId))
            {
                throw new PasskeyException(PasskeyErrorCategory.InvalidServerResponse, "The backend returned no handover challenge.");
            }
            WebAuthnAssertionResponse? response = await _authenticator.AssertAsync(challenge.Options, token).ConfigureAwait(false);
            if (response is null)
            {
                throw new PasskeyException(PasskeyErrorCategory.PlatformFailure, "The authenticator returned no assertion.");
            }
            return await Sent(async sent => RequireSignOut(await _backend.CompleteKeySetHandoverAsync(credentialId, challenge, response, sent).ConfigureAwait(false)), token).ConfigureAwait(false);
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<PasskeyResult<PasskeyRecoveryStarted>> RecoverKeySetAsync(string heirCredentialId, string? removedCredentialId = null, CancellationToken cancellationToken = default)
    {
        string? removed = string.IsNullOrWhiteSpace(removedCredentialId) ? null : removedCredentialId;
        return RunAsync<PasskeyRecoveryStarted>("key-set recovery", _configuration.Features.EnableManagement, true, async token =>
        {
            // Always named: the backend's default heir is this session's passkey, which may be the lost one.
            RequireCredentialId(heirCredentialId);
            if (string.Equals(removed, heirCredentialId, StringComparison.Ordinal))
            {
                // The backend refuses this too; refusing here keeps the system prompt from coming up for nothing.
                throw new PasskeyException(PasskeyErrorCategory.InvalidOptions, "The key set can't be recovered to the passkey being taken out of sign-in.");
            }
            PasskeyRecoveryChallenge challenge = await FromBackend(() => _backend.BeginKeySetRecoveryAsync(removed, heirCredentialId, token), token).ConfigureAwait(false);
            if (challenge?.Options is null || string.IsNullOrWhiteSpace(challenge.RecoveryId))
            {
                throw new PasskeyException(PasskeyErrorCategory.InvalidServerResponse, "The backend returned no recovery challenge.");
            }
            WebAuthnAssertionResponse? response = await _authenticator.AssertAsync(challenge.Options, token).ConfigureAwait(false);
            if (response is null)
            {
                throw new PasskeyException(PasskeyErrorCategory.PlatformFailure, "The authenticator returned no assertion.");
            }
            return await Sent(async sent => RequireRecoveryStarted(await _backend.CompleteKeySetRecoveryAsync(challenge, response, sent).ConfigureAwait(false)), token).ConfigureAwait(false);
        }, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<PasskeyResult> CancelKeySetRecoveryAsync(string recoveryId, CancellationToken cancellationToken = default)
    {
        PasskeyResult<bool> result = await RunAsync<bool>("key-set recovery cancellation", _configuration.Features.EnableManagement, false, async token =>
        {
            if (string.IsNullOrWhiteSpace(recoveryId))
            {
                throw new PasskeyException(PasskeyErrorCategory.InvalidOptions, "A recovery id is required.");
            }
            await Sent(sent => Completed(_backend.CancelKeySetRecoveryAsync(recoveryId, sent)), token).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
        return WithoutValue(result);
    }

    /// <inheritdoc />
    public async Task<PasskeyResult> RenamePasskeyAsync(string credentialId, string? name, CancellationToken cancellationToken = default)
    {
        string? passkeyName = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        PasskeyResult<bool> result = await RunAsync<bool>("passkey rename", _configuration.Features.EnableManagement, false, async token =>
        {
            RequireCredentialId(credentialId);
            await Sent(sent => Completed(_backend.RenamePasskeyAsync(credentialId, passkeyName, sent)), token).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
        return WithoutValue(result);
    }

    /// <inheritdoc />
    public Task<PasskeyResult<PasskeySignOut>> SignOutAsync(CancellationToken cancellationToken = default)
    {
        return RunAsync<PasskeySignOut>("sign-out", true, false, async token =>
        {
            return await Sent(async sent => RequireSignOut(await _backend.SignOutAsync(sent).ConfigureAwait(false)), token).ConfigureAwait(false);
        }, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<PasskeyResult> SaveProfileAsync(PasskeyProfile profile, CancellationToken cancellationToken = default)
    {
        PasskeyResult<bool> result = await RunAsync<bool>("profile write", true, false, async token =>
        {
            if (profile is null || string.IsNullOrWhiteSpace(profile.DisplayName))
            {
                throw new PasskeyException(PasskeyErrorCategory.InvalidOptions, "A profile with a display name is required.");
            }
            PasskeyProfile trimmed = new PasskeyProfile
            {
                DisplayName = profile.DisplayName.Trim(),
                Email = string.IsNullOrWhiteSpace(profile.Email) ? null : profile.Email.Trim()
            };
            await Sent(sent => Completed(_backend.SaveProfileAsync(trimmed, sent)), token).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
        return WithoutValue(result);
    }

    /// <inheritdoc />
    public async Task<PasskeyStatus> GetPasskeyStatusAsync(CancellationToken cancellationToken = default)
    {
        PasskeyCapabilities capabilities = await GetCapabilitiesAsync(cancellationToken).ConfigureAwait(false);
        int? count = null;
        if (_configuration.Features.EnableManagement)
        {
            PasskeyResult<IReadOnlyList<PasskeyCredential>> listing = await GetRegisteredPasskeysAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (listing.Succeeded && listing.Value is not null)
            {
                count = listing.Value.Count;
            }
        }
        return new PasskeyStatus { Capabilities = capabilities, RegisteredPasskeyCount = count };
    }

    private async Task<PasskeySignIn> SignInAsync(string? handle, CancellationToken cancellationToken)
    {
        PasskeyAuthenticationChallenge challenge = await FromBackend(() => _backend.BeginAuthenticationAsync(handle, cancellationToken), cancellationToken).ConfigureAwait(false);
        if (challenge?.Options is null)
        {
            throw new PasskeyException(PasskeyErrorCategory.InvalidServerResponse, "The backend returned no request options.");
        }
        WebAuthnAssertionResponse? response = await _authenticator.AssertAsync(challenge.Options, cancellationToken).ConfigureAwait(false);
        if (response is null)
        {
            throw new PasskeyException(PasskeyErrorCategory.PlatformFailure, "The authenticator returned no assertion.");
        }
        return await Sent(async sent => RequireSignIn(await _backend.CompleteAuthenticationAsync(challenge, response, sent).ConfigureAwait(false)), cancellationToken).ConfigureAwait(false);
    }

    private async Task<PasskeyResult<TValue>> RunAsync<TValue>(string operation, bool enabled, bool needsAuthenticator, Func<CancellationToken, Task<TValue>> work, CancellationToken cancellationToken)
    {
        if (!enabled)
        {
            return PasskeyResult<TValue>.Failure(_normalizer.FromCategory(PasskeyErrorCategory.FeatureDisabled));
        }
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (needsAuthenticator)
            {
                // Throws when the caller cancels during the probe, which lands in the catch below as UserCancelled.
                PasskeyCapabilities capabilities = await GetCapabilitiesAsync(cancellationToken).ConfigureAwait(false);
                if (!capabilities.IsSupported)
                {
                    return PasskeyResult<TValue>.Failure(_normalizer.FromCategory(capabilities.ToErrorCategory()));
                }
            }
            TValue value = await work(cancellationToken).ConfigureAwait(false);
            return PasskeyResult<TValue>.Success(value);
        }
        catch (SentRequestFailedException sentFailure)
        {
            // The request reached the server, so the caller's cancellation no longer decides the outcome: report the
            // failure itself, which is what the server did (or what the transport could tell us about it).
            Exception failure = sentFailure.InnerException ?? sentFailure;
            PasskeyError error = _normalizer.Normalize(failure);
            LogFailure(operation, error.Category, failure);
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
    /// Sends a request that changes state on the server.  The caller can still cancel up to the moment it is sent;
    /// after that the caller's token no longer applies, so the result is what the server did.  A cancel that arrived
    /// while the request was in flight would otherwise report <see cref="PasskeyErrorCategory.UserCancelled"/> for an
    /// account that was created, a passkey that was added or removed, or a session that ended.  The backend's own
    /// timeout still bounds the exchange (<see cref="PasskeyHttpBackendOptions.Timeout"/> for the HTTP backend).
    /// </summary>
    private static async Task<TValue> Sent<TValue>(Func<CancellationToken, Task<TValue>> call, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return await FromBackend(() => call(CancellationToken.None), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            throw new SentRequestFailedException(exception);
        }
    }

    /// <summary>
    /// Carries a failure from the state-changing call, so the caller's cancellation doesn't override it; never leaves this
    /// class.  It also wraps a throw from before the request went out (a backend's own argument check), which is still
    /// that call's real failure rather than a cancel.
    /// </summary>
    private sealed class SentRequestFailedException : Exception
    {
        public SentRequestFailedException(Exception inner) : base("A request sent to the backend failed.", inner) { }
    }

    /// <summary>
    /// Awaits a backend call.  A cancellation the caller did not ask for is the transport giving
    /// up, so it is rethrown as a network failure instead of being mistaken for the user's choice.
    /// </summary>
    private static async Task<TValue> FromBackend<TValue>(Func<Task<TValue>> call, CancellationToken cancellationToken)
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

    private static async Task<bool> Completed(Task task)
    {
        await task.ConfigureAwait(false);
        return true;
    }

    private static void RequireCredentialId(string credentialId)
    {
        if (string.IsNullOrWhiteSpace(credentialId))
        {
            throw new PasskeyException(PasskeyErrorCategory.InvalidOptions, "A credential id is required.");
        }
    }

    private static PasskeySignOut RequireSignOut(PasskeySignOut? signOut)
    {
        return signOut ?? throw new PasskeyException(PasskeyErrorCategory.InvalidServerResponse, "The backend did not say whether the session ended.");
    }

    private static string RequireNewCredentialId(string? credentialId)
    {
        if (string.IsNullOrWhiteSpace(credentialId))
        {
            throw new PasskeyException(PasskeyErrorCategory.InvalidServerResponse, "The backend did not name the new passkey.");
        }
        return credentialId;
    }

    private static PasskeyRecoveryStarted RequireRecoveryStarted(PasskeyRecoveryStarted? started)
    {
        if (started?.SignOut is null)
        {
            throw new PasskeyException(PasskeyErrorCategory.InvalidServerResponse, "The backend did not say whether the recovery ended the session.");
        }
        return started;
    }

    private static WebAuthnRegistrationResponse Require(WebAuthnRegistrationResponse? response)
    {
        return response ?? throw new PasskeyException(PasskeyErrorCategory.PlatformFailure, "The authenticator returned no credential.");
    }

    private static PasskeySignIn RequireSignIn(PasskeySignIn? signIn)
    {
        if (signIn is null || string.IsNullOrWhiteSpace(signIn.Handle))
        {
            // Success without an identity is not a sign-in; the app must never fall back to what the user typed.
            throw new PasskeyException(PasskeyErrorCategory.InvalidServerResponse, "The backend did not name the signed-in account.");
        }
        return signIn;
    }

    private static PasskeyResult WithoutValue(PasskeyResult<bool> result)
    {
        return result.Error is null ? PasskeyResult.Success() : PasskeyResult.Failure(result.Error);
    }

    private static string CauseOf(Exception exception)
    {
        return exception.InnerException is null ? "none" : exception.InnerException.GetType().Name;
    }

    private void LogFailure(string operation, PasskeyErrorCategory category, Exception exception)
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
}
