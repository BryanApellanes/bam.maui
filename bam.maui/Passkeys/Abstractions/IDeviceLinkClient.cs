namespace Bam.Maui.Passkeys;

/// <summary>
/// Device linking for the app (bam.maui#40), both sides.  On a new device: <see cref="RequestLinkAsync"/>, show the code,
/// <see cref="WaitForApprovalAsync"/>, then <see cref="FinishLinkAsync"/> makes this device's own passkey and signs in.
/// On a signed-in device: <see cref="PreviewAsync"/> shows who is asking, then
/// <see cref="ApproveAsync(string, DeviceLinkPreview, bool, CancellationToken)"/> (with a passkey)
/// or <see cref="DenyAsync"/>.
/// <para>
/// Every call returns a <see cref="PasskeyResult"/> and never throws.  A refusal carries its code in
/// <see cref="PasskeyError.BackendCode"/> (<c>DeviceLinkCodeInvalid</c>, <c>DeviceLinkExpired</c>, <c>DeviceLinkDenied</c>,
/// <c>DeviceLinkLocked</c>, <c>DeviceLinkUsed</c>, <c>DeviceLinkApprovalRefused</c>, or <c>DeviceLinkDisabled</c> when the
/// server or the app doesn't link devices).  The caller's token cancels a call only until its state-changing request is
/// sent; after that the result is what the server did.
/// </para>
/// </summary>
public interface IDeviceLinkClient
{
    /// <summary>
    /// False when this app can't link devices: no link backend is bound, or a link call has ended in
    /// <c>DeviceLinkDisabled</c> (the server doesn't link devices).  The screens hide their entry points then.  The
    /// default is true, so an implementation written before it still compiles.
    /// </summary>
    bool IsAvailable => true;

    /// <summary>
    /// New device: asks to be linked.  An implementation must refuse a ticket whose <see cref="DeviceLinkTicket.Purpose"/>
    /// differs from <paramref name="request"/>'s, as <see cref="DeviceLinkClient"/> does (<c>PairingDisabled</c> for a
    /// pairing answered without the <c>Pair</c> echo): a server that can't pair must never hand back an ordinary link for
    /// a pairing.  A caller using a custom client written before pairing should check <c>ticket.Purpose</c> itself.
    /// </summary>
    /// <param name="request">What this device says about itself.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The ticket holding the code to show.</returns>
    Task<PasskeyResult<DeviceLinkTicket>> RequestLinkAsync(DeviceLinkRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// New device: waits, claiming every <see cref="DeviceLinkTicket.Interval"/>, until a signed-in device approves, the
    /// request ends (denied, expired, locked, used), or the caller cancels.  A dropped connection, a 502–504 or a rate
    /// limit doesn't end the wait; a refusal, an answer that isn't the contract, or the expiry does.  At the expiry one
    /// final claim decides, because the server keeps an approved request claimable a while longer.
    /// </summary>
    /// <param name="ticket">The ticket from <see cref="RequestLinkAsync"/>.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    /// <returns>The creation options for this device's passkey.</returns>
    Task<PasskeyResult<WebAuthnCreationOptions>> WaitForApprovalAsync(DeviceLinkTicket ticket, CancellationToken cancellationToken = default);

    /// <summary>New device: makes this device's passkey with the approved options and finishes the link, signing in.</summary>
    /// <param name="ticket">The ticket from <see cref="RequestLinkAsync"/>.</param>
    /// <param name="options">The options from <see cref="WaitForApprovalAsync"/>.</param>
    /// <param name="name">A name for the new passkey, or null.</param>
    /// <param name="cancellationToken">Cancels until the finish request is sent.</param>
    /// <returns>The signed-in account.</returns>
    Task<PasskeyResult<PasskeySignIn>> FinishLinkAsync(DeviceLinkTicket ticket, WebAuthnCreationOptions options, string? name = null, CancellationToken cancellationToken = default);

    /// <summary>Signed-in device: shows which device a code belongs to.</summary>
    /// <param name="code">The code the person typed.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>Which device is asking.</returns>
    Task<PasskeyResult<DeviceLinkPreview>> PreviewAsync(string code, CancellationToken cancellationToken = default);

    /// <summary>
    /// Signed-in device: approves the request the person previewed, with a passkey of the signed-in account.  The
    /// approval fails closed, before the passkey prompt, unless the server's approval is for <paramref name="linkId"/>:
    /// the person approves the device they saw, never whatever the code points at by then.
    /// </summary>
    /// <param name="code">The code the person typed.</param>
    /// <param name="linkId">The previewed request's id (<see cref="DeviceLinkPreview.LinkId"/>).</param>
    /// <param name="cancellationToken">Cancels until the approval is sent.</param>
    /// <returns>Success once the request is approved.</returns>
    Task<PasskeyResult> ApproveAsync(string code, string linkId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Signed-in device: approves the request the person previewed, saying whether it is a pairing (bam.maui#155).  It
    /// fails closed, before the passkey prompt, with <c>DeviceLinkPurposeMismatch</c> unless
    /// <paramref name="pairing"/> matches the preview's <see cref="DeviceLinkPreview.Purpose"/>: a pairing screen never
    /// approves an ordinary link, and an ordinary approval never approves a pairing.  Otherwise it behaves as
    /// <see cref="ApproveAsync(string, string, CancellationToken)"/> for <see cref="DeviceLinkPreview.LinkId"/>.  The
    /// default refuses a pairing with <c>PairingDisabled</c>, so a client written before pairing never sends one.
    /// </summary>
    /// <param name="code">The code the person typed.</param>
    /// <param name="preview">What the person saw (<see cref="PreviewAsync"/>).</param>
    /// <param name="pairing">True to approve a pairing link.</param>
    /// <param name="cancellationToken">Cancels until the approval is sent.</param>
    /// <returns>Success once the request is approved.</returns>
    async Task<PasskeyResult> ApproveAsync(string code, DeviceLinkPreview preview, bool pairing, CancellationToken cancellationToken = default)
    {
        PasskeyException? refusal = DeviceLinkPurposeCheck.Refusal(preview, pairing)
            ?? (pairing ? new PasskeyException(PasskeyErrorCategory.FeatureDisabled, "This link client can't approve pairings.", null, HttpPasskeyBackend.BackendCodes.PairingDisabled) : null);
        if (refusal is not null)
        {
            // The message comes from the default PasskeyMessages, as every PasskeyError's does.
            return PasskeyResult.Failure(DeviceLinkPurposeCheck.ToError(refusal));
        }
        return await ApproveAsync(code, preview.LinkId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Signed-in device: refuses the request.</summary>
    /// <param name="linkId">The request's id, from <see cref="PreviewAsync"/>.</param>
    /// <param name="cancellationToken">Cancels until the refusal is sent.</param>
    /// <returns>Success once the request is ended.</returns>
    Task<PasskeyResult> DenyAsync(string linkId, CancellationToken cancellationToken = default);
}
