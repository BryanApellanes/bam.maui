namespace Bam.Maui.Passkeys;

/// <summary>
/// What a device link is for (bam.maui#155, relay device pairing bam.maui#117).  Fixed when the link opens.  Anything a
/// server sends that isn't <c>Pair</c>, including no value at all, reads as <see cref="Passkey"/>, so a server that
/// doesn't know the field never turns an ordinary link into a pairing.
/// </summary>
public enum DeviceLinkPurpose
{
    /// <summary>Today's links: the new device makes its own passkey for the account.</summary>
    Passkey = 0,

    /// <summary>The link carries a device pairing first; a passkey may follow only once the pairing succeeds.</summary>
    Pair = 1
}

/// <summary>What a new device says about itself when it asks to be linked; shown to the person approving.</summary>
public sealed record DeviceLinkRequest
{
    /// <summary>A name the person will recognize, such as "Pixel 8".</summary>
    public required string DeviceName { get; init; }

    /// <summary>A coarse platform label, such as "Android phone".</summary>
    public required string Platform { get; init; }

    /// <summary>What the link is for; <see cref="DeviceLinkPurpose.Passkey"/> unless the device asks to pair.</summary>
    public DeviceLinkPurpose Purpose { get; init; } = DeviceLinkPurpose.Passkey;

    /// <summary>
    /// Names the type only: the device name is often the device's own, such as "Ada's Pixel", and must not reach a log through
    /// string formatting.
    /// </summary>
    /// <returns>The type name.</returns>
    public override string ToString() => nameof(DeviceLinkRequest);
}

/// <summary>
/// An open link request, held by the new device only.  <see cref="UserCode"/> is the code the person types on a signed-in
/// device; <see cref="LinkSecret"/> proves this device opened the request and never leaves it except in the claim and
/// finish calls.
/// </summary>
public sealed record DeviceLinkTicket
{
    /// <summary>The request's id.</summary>
    public required string LinkId { get; init; }

    /// <summary>The secret only this device has; the server keeps its hash.</summary>
    public required string LinkSecret { get; init; }

    /// <summary>
    /// The code to show, such as <c>ABCD-EFGH</c>: ASCII letters, digits and '-', at most <see cref="DeviceLinkCode.MaxLength"/>
    /// characters (<see cref="DeviceLinkCode.IsShowable"/>).  The link screen refuses any other code.
    /// </summary>
    public required string UserCode { get; init; }

    /// <summary>
    /// Where the person approves, when the backend said.  The link screen shows it only when it is an https address on
    /// the relying party id or a subdomain of it, with a plain DNS host (letters, digits, '-', '.', '_'), no user info and at most <see cref="DeviceLinkAddress.MaxLength"/>
    /// characters (<see cref="DeviceLinkAddress.OnRelyingPartyOrNull"/>); otherwise the screen shows the code alone.
    /// </summary>
    public string? VerificationUri { get; init; }

    /// <summary>When the request expires, by this device's clock.</summary>
    public required DateTimeOffset ExpiresUtc { get; init; }

    /// <summary>How long to wait between claims.</summary>
    public required TimeSpan Interval { get; init; }

    /// <summary>
    /// The purpose the server echoed when it opened the link.  <see cref="IDeviceLinkClient.RequestLinkAsync"/> stops
    /// when it differs from the request's, so a server that can't pair never hands back an ordinary link.
    /// </summary>
    public DeviceLinkPurpose Purpose { get; init; } = DeviceLinkPurpose.Passkey;

    /// <summary>Names the type only, so the secret and the code never land in a log through string formatting.</summary>
    /// <returns>The type name.</returns>
    public override string ToString() => nameof(DeviceLinkTicket);
}

/// <summary>A claim's answer: not approved yet, or approved with the options to create this device's passkey.</summary>
public sealed record DeviceLinkClaim
{
    /// <summary>True once a signed-in device approved the request.</summary>
    public required bool Approved { get; init; }

    /// <summary>The creation options for this device's passkey, when <see cref="Approved"/>.</summary>
    public WebAuthnCreationOptions? Options { get; init; }
}

/// <summary>What the approving device sees before it approves: which device is asking, and a warning.</summary>
public sealed record DeviceLinkPreview
{
    /// <summary>The request's id, for <see cref="IDeviceLinkClient.DenyAsync"/>.</summary>
    public required string LinkId { get; init; }

    /// <summary>The name the new device gave.</summary>
    public required string DeviceName { get; init; }

    /// <summary>The platform label the new device gave.</summary>
    public required string Platform { get; init; }

    /// <summary>When the new device asked.</summary>
    public required DateTime RequestedUtc { get; init; }

    /// <summary>The site's warning to show before approving (only approve a device you are holding), or null.</summary>
    public string? Warning { get; init; }

    /// <summary>What the link is for, as the server says; a missing value means <see cref="DeviceLinkPurpose.Passkey"/>.</summary>
    public DeviceLinkPurpose Purpose { get; init; } = DeviceLinkPurpose.Passkey;

    /// <summary>
    /// Names the type only: the device name is often the person's own device name, and the link id can end a pending
    /// request, so neither should reach a log through string formatting.
    /// </summary>
    /// <returns>The type name.</returns>
    public override string ToString() => nameof(DeviceLinkPreview);
}

/// <summary>What the backend returns when an approval begins: assertion options for the signed-in account.</summary>
public sealed record DeviceLinkApproval
{
    /// <summary>The request's id.</summary>
    public required string LinkId { get; init; }

    /// <summary>The request options to hand to the authenticator; user verification is required.</summary>
    public required WebAuthnRequestOptions Options { get; init; }

    /// <summary>
    /// True when this approval is for a pairing link.  It is sent again when the approval completes, and the server
    /// refuses it unless it matches the link's purpose both ways.
    /// </summary>
    public bool Pairing { get; init; }

    /// <summary>Names the type only.</summary>
    /// <returns>The type name.</returns>
    public override string ToString() => nameof(DeviceLinkApproval);
}
