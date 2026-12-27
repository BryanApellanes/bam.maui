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
    private readonly PasskeyOperationRunner _runner;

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
        _runner = new PasskeyOperationRunner(normalizer, logger);
    }

    /// <inheritdoc />
    public async Task<bool> IsSupportedAsync(CancellationToken cancellationToken = default)
    {
        PasskeyCapabilities capabilities = await GetCapabilitiesAsync(cancellationToken).ConfigureAwait(false);
        return capabilities.IsSupported;
    }

    /// <inheritdoc />
    public Task<PasskeyCapabilities> GetCapabilitiesAsync(CancellationToken cancellationToken = default)
    {
        return _runner.ProbeAsync(_authenticator, cancellationToken);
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
            PasskeyRegistrationChallenge challenge = await PasskeySendBoundary.FromBackendAsync(() => _backend.BeginRegistrationAsync(request, token), token).ConfigureAwait(false);
            if (challenge?.Options is null)
            {
                throw new PasskeyException(PasskeyErrorCategory.InvalidServerResponse, "The backend returned no creation options.");
            }
            WebAuthnRegistrationResponse response = Require(await _authenticator.CreateAsync(challenge.Options, token).ConfigureAwait(false));
            PasskeyRegistrationRequest completion = string.IsNullOrWhiteSpace(challenge.Handle) ? request : request with { Handle = challenge.Handle };
            return await PasskeySendBoundary.SendAsync(async sent => RequireSignIn(await _backend.CompleteRegistrationAsync(challenge, completion, response, sent).ConfigureAwait(false)), token).ConfigureAwait(false);
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<PasskeyResult<string>> AddPasskeyAsync(string? name = null, CancellationToken cancellationToken = default)
    {
        string? passkeyName = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        return RunAsync<string>("additional registration", _configuration.Features.EnableManagement, true, async token =>
        {
            PasskeyAdditionalRegistrationChallenge challenge = await PasskeySendBoundary.FromBackendAsync(() => _backend.BeginAdditionalRegistrationChallengeAsync(token), token).ConfigureAwait(false);
            WebAuthnCreationOptions? options = challenge?.Options;
            if (options is null)
            {
                throw new PasskeyException(PasskeyErrorCategory.InvalidServerResponse, "The backend returned no creation options.");
            }
            WebAuthnRegistrationResponse response = Require(await _authenticator.CreateAsync(options, token).ConfigureAwait(false));
            return await PasskeySendBoundary.SendAsync(async sent => RequireNewCredentialId(await _backend.CompleteAdditionalRegistrationAsync(challenge!, response, passkeyName, sent).ConfigureAwait(false)), token).ConfigureAwait(false);
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<PasskeyResult> ConfirmRecentSignInAsync(CancellationToken cancellationToken = default)
    {
        return ConfirmRecentSignInAsync(null, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<PasskeyResult> ConfirmRecentSignInAsync(string? removingCredentialId, CancellationToken cancellationToken = default)
    {
        PasskeyResult<bool> result = await RunAsync<bool>("recent sign-in", _configuration.Features.EnableManagement, true, async token =>
        {
            PasskeyAuthenticationChallenge challenge = await PasskeySendBoundary.FromBackendAsync(() => _backend.BeginReauthenticationAsync(removingCredentialId, token), token).ConfigureAwait(false);
            if (challenge?.Options is null)
            {
                throw new PasskeyException(PasskeyErrorCategory.InvalidServerResponse, "The backend returned no request options.");
            }
            // The server's options go to the prompt as sent: the server decides what the confirmation needs.
            WebAuthnAssertionResponse? response = await _authenticator.AssertAsync(challenge.Options, token).ConfigureAwait(false);
            if (response is null)
            {
                throw new PasskeyException(PasskeyErrorCategory.PlatformFailure, "The authenticator returned no assertion.");
            }
            await PasskeySendBoundary.SendAsync(async sent => RequireSignIn(await _backend.CompleteAuthenticationAsync(challenge, response, sent).ConfigureAwait(false)), token).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
        return WithoutValue(result);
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
            IReadOnlyList<PasskeyCredential> credentials = await PasskeySendBoundary.FromBackendAsync(() => _backend.GetPasskeysAsync(token), token).ConfigureAwait(false);
            return credentials ?? throw new PasskeyException(PasskeyErrorCategory.InvalidServerResponse, "The backend returned no credential list.");
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<PasskeyResult<PasskeyList>> GetPasskeyListAsync(CancellationToken cancellationToken = default)
    {
        return RunAsync<PasskeyList>("passkey listing", _configuration.Features.EnableManagement, false, async token =>
        {
            PasskeyList list = await PasskeySendBoundary.FromBackendAsync(() => _backend.GetPasskeyListAsync(token), token).ConfigureAwait(false);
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
            return await PasskeySendBoundary.SendAsync(async sent => RequireSignOut(await _backend.DeletePasskeyAsync(credentialId, keySet, sent).ConfigureAwait(false)), token).ConfigureAwait(false);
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
            PasskeyHandoverChallenge challenge = await PasskeySendBoundary.FromBackendAsync(() => _backend.BeginKeySetHandoverAsync(credentialId, heir, token), token).ConfigureAwait(false);
            if (challenge?.Options is null || string.IsNullOrWhiteSpace(challenge.HandoverId))
            {
                throw new PasskeyException(PasskeyErrorCategory.InvalidServerResponse, "The backend returned no handover challenge.");
            }
            WebAuthnAssertionResponse? response = await _authenticator.AssertAsync(challenge.Options, token).ConfigureAwait(false);
            if (response is null)
            {
                throw new PasskeyException(PasskeyErrorCategory.PlatformFailure, "The authenticator returned no assertion.");
            }
            return await PasskeySendBoundary.SendAsync(async sent => RequireSignOut(await _backend.CompleteKeySetHandoverAsync(credentialId, challenge, response, sent).ConfigureAwait(false)), token).ConfigureAwait(false);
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
            PasskeyRecoveryChallenge challenge = await PasskeySendBoundary.FromBackendAsync(() => _backend.BeginKeySetRecoveryAsync(removed, heirCredentialId, token), token).ConfigureAwait(false);
            if (challenge?.Options is null || string.IsNullOrWhiteSpace(challenge.RecoveryId))
            {
                throw new PasskeyException(PasskeyErrorCategory.InvalidServerResponse, "The backend returned no recovery challenge.");
            }
            WebAuthnAssertionResponse? response = await _authenticator.AssertAsync(challenge.Options, token).ConfigureAwait(false);
            if (response is null)
            {
                throw new PasskeyException(PasskeyErrorCategory.PlatformFailure, "The authenticator returned no assertion.");
            }
            return await PasskeySendBoundary.SendAsync(async sent => RequireRecoveryStarted(await _backend.CompleteKeySetRecoveryAsync(challenge, response, sent).ConfigureAwait(false)), token).ConfigureAwait(false);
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
            await PasskeySendBoundary.SendAsync(sent => Completed(_backend.CancelKeySetRecoveryAsync(recoveryId, sent)), token).ConfigureAwait(false);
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
            await PasskeySendBoundary.SendAsync(sent => Completed(_backend.RenamePasskeyAsync(credentialId, passkeyName, sent)), token).ConfigureAwait(false);
            return true;
        }, cancellationToken).ConfigureAwait(false);
        return WithoutValue(result);
    }

    /// <inheritdoc />
    public Task<PasskeyResult<PasskeySignOut>> SignOutAsync(CancellationToken cancellationToken = default)
    {
        return RunAsync<PasskeySignOut>("sign-out", true, false, async token =>
        {
            return await PasskeySendBoundary.SendAsync(async sent => RequireSignOut(await _backend.SignOutAsync(sent).ConfigureAwait(false)), token).ConfigureAwait(false);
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
            await PasskeySendBoundary.SendAsync(sent => Completed(_backend.SaveProfileAsync(trimmed, sent)), token).ConfigureAwait(false);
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
        PasskeyAuthenticationChallenge challenge = await PasskeySendBoundary.FromBackendAsync(() => _backend.BeginAuthenticationAsync(handle, cancellationToken), cancellationToken).ConfigureAwait(false);
        if (challenge?.Options is null)
        {
            throw new PasskeyException(PasskeyErrorCategory.InvalidServerResponse, "The backend returned no request options.");
        }
        WebAuthnAssertionResponse? response = await _authenticator.AssertAsync(challenge.Options, cancellationToken).ConfigureAwait(false);
        if (response is null)
        {
            throw new PasskeyException(PasskeyErrorCategory.PlatformFailure, "The authenticator returned no assertion.");
        }
        return await PasskeySendBoundary.SendAsync(async sent => RequireSignIn(await _backend.CompleteAuthenticationAsync(challenge, response, sent).ConfigureAwait(false)), cancellationToken).ConfigureAwait(false);
    }

    private Task<PasskeyResult<TValue>> RunAsync<TValue>(string operation, bool enabled, bool needsAuthenticator, Func<CancellationToken, Task<TValue>> work, CancellationToken cancellationToken)
    {
        if (!enabled)
        {
            return Task.FromResult(PasskeyResult<TValue>.Failure(_normalizer.FromCategory(PasskeyErrorCategory.FeatureDisabled)));
        }
        return _runner.RunAsync(operation, async token =>
        {
            if (needsAuthenticator)
            {
                // Throws when the caller cancels during the probe, which the runner reports as UserCancelled.
                PasskeyCapabilities capabilities = await GetCapabilitiesAsync(token).ConfigureAwait(false);
                if (!capabilities.IsSupported)
                {
                    return PasskeyResult<TValue>.Failure(_normalizer.FromCategory(capabilities.ToErrorCategory()));
                }
            }
            TValue value = await work(token).ConfigureAwait(false);
            return PasskeyResult<TValue>.Success(value);
        }, cancellationToken);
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
}
