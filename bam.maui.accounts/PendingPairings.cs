using Bam.Encryption.DeviceKeys;
using Bam.Protocol.Accounts;

namespace Bam.Maui.Accounts;

/// <summary>
/// The new device's unfinished join (bam.maui#157, relay device pairing): enough to resume after a restart. It is saved
/// before the reveal is posted, and kept until the existing device's chain is saved and <c>Confirm</c> is accepted, or the
/// person decides about the keys.
/// </summary>
public sealed record PendingJoinRecord
{
    /// <summary>The record's own id, so a second join never overwrites an unresolved first one.</summary>
    public string Id { get; init; } = string.Empty;

    /// <summary>The record format; the store writes its own and won't read or overwrite a newer one.</summary>
    public int Version { get; init; }

    /// <summary>The account server's base address; null for a face-to-face pairing.</summary>
    public string? Endpoint { get; init; }

    /// <summary>The link id; null for a face-to-face pairing.</summary>
    public string? LinkId { get; init; }

    /// <summary>The link secret; null for a face-to-face pairing. It stays in the secure store.</summary>
    public string? LinkSecret { get; init; }

    /// <summary>The invite answered, as <see cref="DeviceInvite.ToText"/>.</summary>
    public string Invite { get; init; } = string.Empty;

    /// <summary>The existing device's challenge this device answered, as <see cref="JoinChallenge.ToText"/>.</summary>
    public string Challenge { get; init; } = string.Empty;

    /// <summary>What this device is.</summary>
    public DeviceKind Kind { get; init; }

    /// <summary>The new device key's scope.</summary>
    public string DeviceKeyScope { get; init; } = string.Empty;

    /// <summary>The new device key's alias.</summary>
    public string DeviceKeyAlias { get; init; } = string.Empty;

    /// <summary>The new request key's scope.</summary>
    public string RequestKeyScope { get; init; } = string.Empty;

    /// <summary>The new request key's alias.</summary>
    public string RequestKeyAlias { get; init; } = string.Empty;

    /// <summary>The device key's fingerprint, as the chain will list it.</summary>
    public string DeviceFingerprint { get; init; } = string.Empty;

    /// <summary>The request key's fingerprint, as the chain will list it.</summary>
    public string RequestFingerprint { get; init; } = string.Empty;

    /// <summary>The reveal this device posts, as <see cref="JoinReveal.ToText"/>: the signed request and the secret.</summary>
    public string Reveal { get; init; } = string.Empty;

    /// <summary>The code this device shows.</summary>
    public string Code { get; init; } = string.Empty;

    /// <summary>When the person said "yes". After it, no expiry, lock or refused confirmation leads to deleting the keys.</summary>
    public DateTimeOffset? SaidYesUtc { get; init; }

    /// <summary>
    /// When this device first saw that it was added (read <c>Added</c>, or a verified chain listing it). From then on its
    /// keys are never offered for deletion, even if the server can no longer say so after a restart.
    /// </summary>
    public DateTimeOffset? SawAddedUtc { get; init; }

    /// <summary>When the record was first saved.</summary>
    public DateTimeOffset CreatedUtc { get; init; }

    /// <summary>The link to resume on, or null for a face-to-face pairing or a record that can't make one.</summary>
    /// <returns>The new device's link.</returns>
    public RelayPairingLink? Link()
    {
        if (Endpoint is null || LinkId is null || LinkSecret is null || !Uri.TryCreate(Endpoint, UriKind.Absolute, out Uri? endpoint))
        {
            return null;
        }
        try
        {
            return RelayPairingLink.ForRequester(endpoint, LinkId, LinkSecret);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The join as <see cref="DevicePairing"/> takes it, or null when a stored part can't be read.</summary>
    /// <returns>The pending join.</returns>
    public PendingJoin? ToPendingJoin()
    {
        if (!DeviceInvite.TryParse(Invite, out DeviceInvite? invite) || invite is null || !JoinReveal.TryParse(Reveal, out JoinReveal? reveal) || reveal is null)
        {
            return null;
        }
        return new PendingJoin(invite, Kind, new DeviceKeyId(DeviceKeyScope, DeviceKeyAlias), new DeviceKeyId(RequestKeyScope, RequestKeyAlias),
            DeviceFingerprint, RequestFingerprint, reveal.Request, reveal.Secret);
    }

    /// <summary>Makes the record for a join about to post its reveal.</summary>
    /// <param name="id">A new random id.</param>
    /// <param name="pending">What <see cref="DevicePairing.JoinAsync"/> returned.</param>
    /// <param name="link">The new device's link, or null face to face.</param>
    /// <param name="challenge">The challenge answered.</param>
    /// <param name="code">The code this device shows.</param>
    /// <param name="now">The time.</param>
    /// <returns>The record.</returns>
    public static PendingJoinRecord For(string id, PendingJoin pending, RelayPairingLink? link, JoinChallenge challenge, string code, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(pending);
        ArgumentNullException.ThrowIfNull(challenge);
        return new PendingJoinRecord
        {
            Id = id,
            Endpoint = link?.Endpoint.AbsoluteUri,
            LinkId = link?.LinkId,
            LinkSecret = link is not null && link.HasSecret ? link.Secret : null,
            Invite = pending.Invite.ToText(),
            Challenge = challenge.ToText(),
            Kind = pending.Kind,
            DeviceKeyScope = pending.DeviceKey.Scope,
            DeviceKeyAlias = pending.DeviceKey.Alias,
            RequestKeyScope = pending.RequestKey.Scope,
            RequestKeyAlias = pending.RequestKey.Alias,
            DeviceFingerprint = pending.DeviceFingerprint,
            RequestFingerprint = pending.RequestFingerprint,
            Reveal = new JoinReveal(pending.Request, pending.Secret).ToText(),
            Code = code,
            CreatedUtc = now
        };
    }

    /// <summary>Never shows the secret, the reveal or the code.</summary>
    /// <returns>A description for logs.</returns>
    public override string ToString() => "pending join " + Id + (LinkId is null ? " (face to face)" : " on link " + LinkId) + (SaidYesUtc is null ? string.Empty : " (yes)");
}

/// <summary>
/// The existing device's unfinished add (bam.maui#157): saved before or with the profile, after signing, and updated as
/// <c>Added</c> and the chain go out. The signed chain itself is kept in the app file store, as the profile vault keeps a
/// profile's chain.
/// </summary>
public sealed record PendingAddRecord
{
    /// <summary>The record's own id, so a second add never overwrites an unresolved first one.</summary>
    public string Id { get; init; } = string.Empty;

    /// <summary>The record format; the store writes its own and won't read or overwrite a newer one.</summary>
    public int Version { get; init; }

    /// <summary>The account the device was added to.</summary>
    public string AccountId { get; init; } = string.Empty;

    /// <summary>The account server's base address; null for a face-to-face add, which has no link to deny.</summary>
    public string? Endpoint { get; init; }

    /// <summary>The link id; null face to face. Kept at least as long as the server would accept a claim.</summary>
    public string? LinkId { get; init; }

    /// <summary>The new device key's fingerprint.</summary>
    public string DeviceFingerprint { get; init; } = string.Empty;

    /// <summary>Whether <c>Added</c> got through.</summary>
    public bool AddedSent { get; init; }

    /// <summary>Whether the chain was posted, or taken as text.</summary>
    public bool ChainSent { get; init; }

    /// <summary>When this device first read <c>Paired</c>, on its own clock; the link id is kept for an hour from it.</summary>
    public DateTimeOffset? PairedReadUtc { get; init; }

    /// <summary>Whether the person said "It's working". It clears the mark, not the link id.</summary>
    public bool Working { get; init; }

    /// <summary>
    /// When the person tapped "Remove" for this device, while the deny or the removal is still owed. A resume with this set
    /// finishes the removal and never sends <c>Added</c> or the chain.
    /// </summary>
    public DateTimeOffset? RemoveRequestedUtc { get; init; }

    /// <summary>The stored chain's length, set by the store when it saves the chain; the chain file must match it.</summary>
    public long ChainLength { get; init; }

    /// <summary>The stored chain's head hash, set by the store when it saves the chain; the chain file must match it.</summary>
    public string ChainHead { get; init; } = string.Empty;

    /// <summary>When the record was first saved.</summary>
    public DateTimeOffset CreatedUtc { get; init; }

    /// <summary>The link to resume on, or null face to face.</summary>
    /// <returns>The existing device's link.</returns>
    public RelayPairingLink? Link()
    {
        if (Endpoint is null || LinkId is null || !Uri.TryCreate(Endpoint, UriKind.Absolute, out Uri? endpoint))
        {
            return null;
        }
        try
        {
            return RelayPairingLink.ForApprover(endpoint, LinkId);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>A description for logs.</summary>
    /// <returns>The id, the link and what was sent.</returns>
    public override string ToString() => "pending add " + Id + (LinkId is null ? " (face to face)" : " on link " + LinkId)
        + (AddedSent ? ", Added sent" : string.Empty) + (ChainSent ? ", chain sent" : string.Empty);
}

/// <summary>A stored add with its signed chain, as <see cref="IPendingAddStore"/> gives it back.</summary>
/// <param name="Record">The record.</param>
/// <param name="Chain">The signed chain, or null when its file is missing or can't be read.</param>
public sealed record PendingAdd(PendingAddRecord Record, AccountKeyChain? Chain);
