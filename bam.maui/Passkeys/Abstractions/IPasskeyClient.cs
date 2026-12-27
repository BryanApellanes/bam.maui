namespace Bam.Maui.Passkeys;

/// <summary>
/// What an app calls to register, sign in with and manage passkeys.  Each ceremony runs the same
/// way: the <see cref="IPasskeyBackend"/> issues a challenge, the <see cref="IPasskeyAuthenticator"/>
/// runs the operating system's prompt, the backend verifies the result.
/// <para>
/// No ceremony or management method throws for an expected failure; the three probes
/// (<see cref="IsSupportedAsync"/>, <see cref="GetCapabilitiesAsync"/>, <see cref="GetPasskeyStatusAsync"/>)
/// throw only <see cref="OperationCanceledException"/>, and only when the caller cancels.  Unsupported devices, dismissed prompts, network
/// faults and server refusals all come back as a failed <see cref="PasskeyResult"/> whose
/// <see cref="PasskeyError"/> carries a category and a message that is safe to show.
/// </para>
/// <para>
/// The caller's token cancels an operation only until its state-changing request is sent (a ceremony's completion, a
/// removal, a rename, a sign-out, a profile write, a recovery cancel).  After that the result is what the server did,
/// success included, so a late cancel never reports "cancelled" for an account that was created or a passkey that was
/// added or removed.
/// </para>
/// <para>
/// The library's screens show <see cref="PasskeyError.Message"/> to the user as it is.  An implementation other than
/// <see cref="PasskeyClient"/> must take that message from <see cref="PasskeyMessages"/> (or other text the app wrote),
/// never from a server response, an exception or a WebAuthn payload.
/// </para>
/// </summary>
public interface IPasskeyClient
{
    /// <summary>Whether a passkey ceremony can run on this device right now.  Never prompts.</summary>
    /// <param name="cancellationToken">Cancels the probe.</param>
    /// <returns>True only when the platform authenticator reports <see cref="PasskeyAvailability.Available"/>.</returns>
    /// <exception cref="OperationCanceledException">The token was cancelled; a cancelled probe says nothing about the device.</exception>
    Task<bool> IsSupportedAsync(CancellationToken cancellationToken = default);

    /// <summary>What this device can do, and why not when it cannot.  Never prompts.</summary>
    /// <param name="cancellationToken">Cancels the probe.</param>
    /// <returns>The capabilities; a probe that fails reports not supported.</returns>
    /// <exception cref="OperationCanceledException">The token was cancelled; a cancelled probe says nothing about the device.</exception>
    Task<PasskeyCapabilities> GetCapabilitiesAsync(CancellationToken cancellationToken = default);

    /// <summary>Creates an account with its first passkey and signs it in.</summary>
    /// <param name="request">The sign-up form.</param>
    /// <param name="cancellationToken">Cancels the ceremony.</param>
    /// <returns>The signed-in account on success.</returns>
    Task<PasskeyResult<PasskeySignIn>> RegisterPasskeyAsync(PasskeyRegistrationRequest request, CancellationToken cancellationToken = default);

    /// <summary>Adds another passkey to the signed-in account.</summary>
    /// <param name="name">A name for the new passkey, or null.</param>
    /// <param name="cancellationToken">Cancels the ceremony.</param>
    /// <returns>The new passkey's credential id, once the backend has stored it.</returns>
    Task<PasskeyResult<string>> AddPasskeyAsync(string? name = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Confirms the signed-in person with one of the account's passkeys and renews the session, after adding or removing
    /// a passkey failed with <see cref="PasskeyErrorCategory.RecentSignInRequired"/>.  Make the refused call again once
    /// it succeeds; a second refusal is shown, not asked again.  The passkey screens do this themselves.  The default
    /// fails with <see cref="PasskeyErrorCategory.FeatureDisabled"/>, for a client that can't.
    /// </summary>
    /// <param name="cancellationToken">Cancels the ceremony.</param>
    /// <returns>Success once the backend has renewed the session.</returns>
    Task<PasskeyResult> ConfirmRecentSignInAsync(CancellationToken cancellationToken = default)
    {
        return Task.FromResult(PasskeyResult.Failure(new PasskeyError(PasskeyErrorCategory.FeatureDisabled, new PasskeyMessages().FeatureDisabled)));
    }

    /// <summary>
    /// As <see cref="ConfirmRecentSignInAsync(CancellationToken)"/>, before removing a passkey: the confirmation doesn't
    /// accept <paramref name="removingCredentialId"/> (see <see cref="IPasskeyBackend.BeginReauthenticationAsync(string?, CancellationToken)"/>).
    /// The default ignores the id.
    /// </summary>
    /// <param name="removingCredentialId">The passkey being removed, or null.</param>
    /// <param name="cancellationToken">Cancels the ceremony.</param>
    /// <returns>Success once the backend has renewed the session.</returns>
    Task<PasskeyResult> ConfirmRecentSignInAsync(string? removingCredentialId, CancellationToken cancellationToken = default)
    {
        return ConfirmRecentSignInAsync(cancellationToken);
    }

    /// <summary>Signs in without a username: the operating system offers the passkeys it holds for the relying party.</summary>
    /// <param name="cancellationToken">Cancels the ceremony.</param>
    /// <returns>The signed-in account on success.</returns>
    Task<PasskeyResult<PasskeySignIn>> AuthenticateAsync(CancellationToken cancellationToken = default);

    /// <summary>Signs in a named account with one of its passkeys.</summary>
    /// <param name="handle">The account identifier the user entered.</param>
    /// <param name="cancellationToken">Cancels the ceremony.</param>
    /// <returns>The signed-in account on success.</returns>
    Task<PasskeyResult<PasskeySignIn>> AuthenticateWithUsernameAsync(string handle, CancellationToken cancellationToken = default);

    /// <summary>Lists the signed-in account's passkeys.</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The registered passkeys on success.</returns>
    Task<PasskeyResult<IReadOnlyList<PasskeyCredential>>> GetRegisteredPasskeysAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists the signed-in account's passkeys with the state of its key set: a lost-device recovery that is waiting, and
    /// whether one can start.  The default lists the passkeys and reports neither.
    /// </summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The passkeys and the key set's state on success.</returns>
    async Task<PasskeyResult<PasskeyList>> GetPasskeyListAsync(CancellationToken cancellationToken = default)
    {
        PasskeyResult<IReadOnlyList<PasskeyCredential>> listed = await GetRegisteredPasskeysAsync(cancellationToken).ConfigureAwait(false);
        if (listed.Succeeded)
        {
            // A client that reports success with no list is answering wrongly, not failing to reach the backend.
            return listed.Value is null
                ? PasskeyResult<PasskeyList>.Failure(new PasskeyError(PasskeyErrorCategory.InvalidServerResponse, new PasskeyMessages().For(PasskeyErrorCategory.InvalidServerResponse)))
                : PasskeyResult<PasskeyList>.Success(new PasskeyList { Passkeys = listed.Value });
        }
        return PasskeyResult<PasskeyList>.Failure(listed.Error ?? new PasskeyError(PasskeyErrorCategory.Unknown, new PasskeyMessages().For(PasskeyErrorCategory.Unknown)));
    }

    /// <summary>Revokes one of the signed-in account's passkeys on the backend.</summary>
    /// <param name="credentialId">The credential to revoke.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Once the backend has removed the credential: whether that ended this session (it does when the session was opened with it).</returns>
    Task<PasskeyResult<PasskeySignOut>> DeletePasskeyAsync(string credentialId, CancellationToken cancellationToken = default)
    {
        return DeletePasskeyAsync(credentialId, PasskeyKeySetRemoval.Default, cancellationToken);
    }

    /// <summary>
    /// Revokes one of the signed-in account's passkeys on the backend, saying what happens to the key set when the
    /// passkey holds it.  When the backend asks for a handover instead, the failure carries its code in
    /// <see cref="PasskeyError.BackendCode"/> (<c>KeySetHandoverRequired</c> for the bam account endpoints): call
    /// <see cref="HandOverKeySetAsync"/>, or remove it with <see cref="PasskeyKeySetRemoval.KeepKeySet"/>.
    /// </summary>
    /// <param name="credentialId">The credential to revoke.</param>
    /// <param name="keySet">What happens to the key set.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Once the backend has removed the credential: whether that ended this session.</returns>
    Task<PasskeyResult<PasskeySignOut>> DeletePasskeyAsync(string credentialId, PasskeyKeySetRemoval keySet, CancellationToken cancellationToken = default);

    /// <summary>
    /// Moves the account's key set off the passkey that holds it and removes that passkey.  The system prompt asks for
    /// the passkey being removed (its device must be at hand, or reachable through the system's nearby-device option),
    /// and the backend verifies it before anything changes.
    /// </summary>
    /// <param name="credentialId">The passkey that holds the key set.</param>
    /// <param name="heirCredentialId">Another of the account's passkeys to hold the key set, or null for the one this session signed in with.</param>
    /// <param name="cancellationToken">Cancels the ceremony.</param>
    /// <returns>Once the key set has moved and the passkey is removed: whether that ended this session.</returns>
    Task<PasskeyResult<PasskeySignOut>> HandOverKeySetAsync(string credentialId, string? heirCredentialId = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Starts a lost-device recovery: the key set moves to <paramref name="heirCredentialId"/> after the backend's waiting
    /// period (72 hours by default for the bam account endpoints), unless one of the person's sessions cancels it first.
    /// The system prompt asks for the heir, which must be on this device, and the backend verifies it.  The lost passkey,
    /// when named, is taken out of sign-in at once.
    /// </summary>
    /// <param name="heirCredentialId">Another of the account's passkeys to take over the key set.</param>
    /// <param name="removedCredentialId">The lost passkey that holds the key set, or null when its passkey was already removed.</param>
    /// <param name="cancellationToken">Cancels the ceremony.</param>
    /// <returns>Once the recovery is waiting: whether that ended this session, and when the key set moves.</returns>
    Task<PasskeyResult<PasskeyRecoveryStarted>> RecoverKeySetAsync(string heirCredentialId, string? removedCredentialId = null, CancellationToken cancellationToken = default);

    /// <summary>Cancels a waiting lost-device recovery (<see cref="PasskeyList.PendingRecovery"/>).</summary>
    /// <param name="recoveryId">The recovery's id.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Success once the backend has cancelled it.</returns>
    Task<PasskeyResult> CancelKeySetRecoveryAsync(string recoveryId, CancellationToken cancellationToken = default);

    /// <summary>Renames one of the signed-in account's passkeys.</summary>
    /// <param name="credentialId">The credential to rename.</param>
    /// <param name="name">The new name, or null (or blank) to clear it.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Success once the backend has renamed it.</returns>
    Task<PasskeyResult> RenamePasskeyAsync(string credentialId, string? name, CancellationToken cancellationToken = default);

    /// <summary>
    /// Ends the session.  Not gated on a feature: a signed-in person can always leave.  The session ends on this device
    /// however the call ends: a failure says the server may not have heard (its session then lasts until it expires), not
    /// that the person is still signed in here.  Callers treat a failed sign-out as signed out.
    /// </summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Whether a session ended, and where the backend suggests going.</returns>
    Task<PasskeyResult<PasskeySignOut>> SignOutAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves the signed-in account's profile, for a sign-up whose profile wasn't written
    /// (<see cref="PasskeySignIn.ProfileCreated"/> false).
    /// </summary>
    /// <param name="profile">The name and email.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Success once the backend has the profile.</returns>
    Task<PasskeyResult> SaveProfileAsync(PasskeyProfile profile, CancellationToken cancellationToken = default);

    /// <summary>
    /// A summary for deciding what to show: device capabilities, and how many passkeys the
    /// signed-in account has when the backend can be asked.  Never prompts; what could not be
    /// determined is left null.
    /// </summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The status.</returns>
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    Task<PasskeyStatus> GetPasskeyStatusAsync(CancellationToken cancellationToken = default);
}
