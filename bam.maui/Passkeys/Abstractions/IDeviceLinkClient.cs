namespace Bam.Maui.Passkeys;

/// <summary>
/// Device linking for the app (bam.maui#40), both sides.  On a new device: <see cref="RequestLinkAsync"/>, show the code,
/// <see cref="WaitForApprovalAsync"/>, then <see cref="FinishLinkAsync"/> makes this device's own passkey and signs in.
/// On a signed-in device: <see cref="PreviewAsync"/> shows who is asking, then <see cref="ApproveAsync"/> (with a passkey)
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
    /// <summary>New device: asks to be linked.</summary>
    /// <param name="request">What this device says about itself.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The ticket holding the code to show.</returns>
    Task<PasskeyResult<DeviceLinkTicket>> RequestLinkAsync(DeviceLinkRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// New device: waits, claiming every <see cref="DeviceLinkTicket.Interval"/>, until a signed-in device approves, the
    /// request ends (denied, expired, locked, used), or the caller cancels.  A dropped connection or a rate limit doesn't
    /// end the wait; the request's expiry does.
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

    /// <summary>Signed-in device: approves the request with a passkey of the signed-in account.</summary>
    /// <param name="code">The code the person typed.</param>
    /// <param name="cancellationToken">Cancels until the approval is sent.</param>
    /// <returns>Success once the request is approved.</returns>
    Task<PasskeyResult> ApproveAsync(string code, CancellationToken cancellationToken = default);

    /// <summary>Signed-in device: refuses the request.</summary>
    /// <param name="linkId">The request's id, from <see cref="PreviewAsync"/>.</param>
    /// <param name="cancellationToken">Cancels until the refusal is sent.</param>
    /// <returns>Success once the request is ended.</returns>
    Task<PasskeyResult> DenyAsync(string linkId, CancellationToken cancellationToken = default);
}
