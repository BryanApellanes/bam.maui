namespace Bam.Maui.Accounts;

/// <summary>
/// Where one link's pairing mailbox is (bam.maui#156): the account server, the link id, and on the new device the link
/// secret. The app takes them from the device link it opened or approved; bam.maui.accounts doesn't reference bam.maui.
/// <see cref="ToString"/> never shows the secret.
/// </summary>
public sealed class RelayPairingLink
{
    private readonly string? _secret;

    private RelayPairingLink(Uri endpoint, string linkId, string? secret)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        // https, or http to this machine for local development; never another scheme (file:// is "loopback" too).
        if (!endpoint.IsAbsoluteUri || !(endpoint.Scheme == Uri.UriSchemeHttps || (endpoint.Scheme == Uri.UriSchemeHttp && endpoint.IsLoopback)))
        {
            throw new ArgumentException("The account server's address is an absolute https address.", nameof(endpoint));
        }
        if (string.IsNullOrWhiteSpace(linkId))
        {
            throw new ArgumentException("A link id is required.", nameof(linkId));
        }
        Endpoint = endpoint;
        LinkId = linkId;
        _secret = secret;
    }

    /// <summary>The account server's base address; the routes are under <c>account/devices/link/pair/</c>.</summary>
    public Uri Endpoint { get; }

    /// <summary>The link id.</summary>
    public string LinkId { get; }

    /// <summary>Whether this is the new device's link, which holds the secret.</summary>
    public bool HasSecret => _secret is not null;

    /// <summary>The existing device's link: signed in, so no secret.</summary>
    /// <param name="endpoint">The account server's base address.</param>
    /// <param name="linkId">The approved link's id.</param>
    /// <returns>The link.</returns>
    public static RelayPairingLink ForApprover(Uri endpoint, string linkId) => new RelayPairingLink(endpoint, linkId, null);

    /// <summary>The new device's link, with the secret from the ticket.</summary>
    /// <param name="endpoint">The account server's base address.</param>
    /// <param name="linkId">The link id from the ticket.</param>
    /// <param name="secret">The link secret from the ticket.</param>
    /// <returns>The link.</returns>
    public static RelayPairingLink ForRequester(Uri endpoint, string linkId, string secret)
    {
        if (string.IsNullOrWhiteSpace(secret))
        {
            throw new ArgumentException("The new device's link needs its secret.", nameof(secret));
        }
        return new RelayPairingLink(endpoint, linkId, secret);
    }

    /// <summary>The secret, for the transport's requester calls only.</summary>
    internal string Secret => _secret ?? throw new InvalidOperationException("The existing device's link has no secret.");

    /// <summary>The server and link id; never the secret.</summary>
    /// <returns>A description for logs.</returns>
    public override string ToString() => "pairing link " + LinkId + " at " + Endpoint.GetLeftPart(UriPartial.Authority) + (HasSecret ? " (new device)" : " (existing device)");
}
