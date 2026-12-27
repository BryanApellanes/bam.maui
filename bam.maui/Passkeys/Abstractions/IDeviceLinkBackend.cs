namespace Bam.Maui.Passkeys;

/// <summary>
/// The server side of device linking (bam.maui#40): a new device asks, a signed-in device approves with a passkey, and
/// the new device makes its own passkey.  Narrow and apart from <see cref="IPasskeyBackend"/>, so a custom passkey
/// backend doesn't have to grow these calls.
/// <para>
/// <see cref="FinishAsync"/>, <see cref="CompleteApprovalAsync"/> and <see cref="DenyAsync"/> change state on the server, and
/// <see cref="IDeviceLinkClient"/> sends them with a token that is never cancelled once the request is sent.  An
/// implementation must bound them itself, as <see cref="HttpDeviceLinkBackend"/> does with
/// <see cref="PasskeyHttpBackendOptions.Timeout"/>.  The other calls get the caller's token.
/// </para>
/// <para>
/// A refusal is a <see cref="PasskeyException"/> whose <see cref="PasskeyException.BackendCode"/> names it
/// (<c>DeviceLinkCodeInvalid</c>, <c>DeviceLinkExpired</c>, <c>DeviceLinkDenied</c>, <c>DeviceLinkLocked</c>,
/// <c>DeviceLinkUsed</c>, <c>DeviceLinkApprovalRefused</c>), and <c>DeviceLinkDisabled</c> when the server doesn't link
/// devices at all.  A request still waiting for approval is not a refusal: <see cref="ClaimAsync"/> returns it.
/// </para>
/// </summary>
public interface IDeviceLinkBackend
{
    /// <summary>Opens a link request for this device.</summary>
    /// <param name="request">What this device says about itself.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The ticket; keep it on this device.</returns>
    Task<DeviceLinkTicket> RequestAsync(DeviceLinkRequest request, CancellationToken cancellationToken = default);

    /// <summary>Asks whether the request was approved.</summary>
    /// <param name="ticket">The ticket from <see cref="RequestAsync"/>.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Pending, or approved with creation options.</returns>
    Task<DeviceLinkClaim> ClaimAsync(DeviceLinkTicket ticket, CancellationToken cancellationToken = default);

    /// <summary>Sends this device's new passkey; the backend adds it to the account and signs this device in.</summary>
    /// <param name="ticket">The ticket from <see cref="RequestAsync"/>.</param>
    /// <param name="response">The authenticator's registration response.</param>
    /// <param name="name">A name for the passkey, or null.</param>
    /// <param name="cancellationToken">Never cancelled by <see cref="IDeviceLinkClient"/> once sent; bound the call yourself.</param>
    /// <returns>The signed-in account.</returns>
    Task<PasskeySignIn> FinishAsync(DeviceLinkTicket ticket, WebAuthnRegistrationResponse response, string? name, CancellationToken cancellationToken = default);

    /// <summary>On a signed-in device: looks up the request a code belongs to.</summary>
    /// <param name="code">The code the person typed.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Which device is asking.</returns>
    Task<DeviceLinkPreview> PreviewAsync(string code, CancellationToken cancellationToken = default);

    /// <summary>On a signed-in device: starts approving, returning assertion options for the signed-in account.</summary>
    /// <param name="code">The code the person typed.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The approval challenge.</returns>
    Task<DeviceLinkApproval> BeginApprovalAsync(string code, CancellationToken cancellationToken = default);

    /// <summary>
    /// On a signed-in device: starts approving, saying whether the link is a pairing (bam.maui#155).  The returned
    /// <see cref="DeviceLinkApproval.Pairing"/> carries the flag to
    /// <see cref="CompleteApprovalAsync(DeviceLinkApproval, WebAuthnAssertionResponse, CancellationToken)"/>.  The default
    /// sends today's approval when <paramref name="pairing"/> is false and refuses with <c>PairingDisabled</c> when it is
    /// true, so a backend written before pairing never approves a pairing as an ordinary link.
    /// </summary>
    /// <param name="code">The code the person typed.</param>
    /// <param name="pairing">True to approve a pairing link.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The approval challenge.</returns>
    Task<DeviceLinkApproval> BeginApprovalAsync(string code, bool pairing, CancellationToken cancellationToken = default)
    {
        if (pairing)
        {
            throw new PasskeyException(PasskeyErrorCategory.FeatureDisabled, "This link backend can't approve pairings.", null, HttpPasskeyBackend.BackendCodes.PairingDisabled);
        }
        return BeginApprovalAsync(code, cancellationToken);
    }

    /// <summary>On a signed-in device: approves with the assertion.</summary>
    /// <param name="approval">The challenge from <see cref="BeginApprovalAsync(string, bool, CancellationToken)"/>.</param>
    /// <param name="response">The authenticator's assertion.</param>
    /// <param name="cancellationToken">Never cancelled by <see cref="IDeviceLinkClient"/> once sent; bound the call yourself.</param>
    /// <returns>A task that completes when the request is approved.</returns>
    Task CompleteApprovalAsync(DeviceLinkApproval approval, WebAuthnAssertionResponse response, CancellationToken cancellationToken = default);

    /// <summary>On a signed-in device: refuses the request.</summary>
    /// <param name="linkId">The request's id, from <see cref="PreviewAsync"/>.</param>
    /// <param name="cancellationToken">Never cancelled by <see cref="IDeviceLinkClient"/> once sent; bound the call yourself.</param>
    /// <returns>A task that completes when the request is ended.</returns>
    Task DenyAsync(string linkId, CancellationToken cancellationToken = default);
}
