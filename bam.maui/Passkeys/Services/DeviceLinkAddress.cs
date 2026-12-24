namespace Bam.Maui.Passkeys;

/// <summary>
/// Decides whether a device-link ticket's <see cref="DeviceLinkTicket.VerificationUri"/> may be shown as where the person
/// approves the new device (bam.maui#51, #53, #76).  Only an https address on the app's own site is kept, with an
/// ASCII host, no user info and short enough to lay out; anything else is dropped, and the screen then shows the code alone.
/// </summary>
public static class DeviceLinkAddress
{
    /// <summary>The longest address kept, before and after it is normalized.</summary>
    public const int MaxLength = 2048;

    /// <summary>
    /// Keeps an address on the account endpoint's own host and port: the check <see cref="HttpDeviceLinkBackend"/> applies.
    /// </summary>
    /// <param name="value">The address the backend sent, or null.</param>
    /// <param name="site">The account endpoint.</param>
    /// <returns>The normalized address, or null when it can't be shown.</returns>
    public static string? OnSiteOrNull(string? value, Uri site)
    {
        ArgumentNullException.ThrowIfNull(site);
        Uri? uri = Usable(value);
        if (uri is null || !string.Equals(uri.IdnHost, site.IdnHost, StringComparison.OrdinalIgnoreCase) || uri.Port != site.Port)
        {
            return null;
        }
        return Normalized(uri);
    }

    /// <summary>
    /// Keeps an address on the relying party id or a subdomain of it, where <see cref="PasskeyHttpBackendOptions.AccountEndpoint"/>
    /// must also be: the check the link screen applies to whatever <see cref="IDeviceLinkBackend"/> is in use.
    /// </summary>
    /// <param name="value">The address the backend sent, or null.</param>
    /// <param name="relyingPartyId">The app's <see cref="PasskeyConfiguration.RelyingPartyId"/>.</param>
    /// <returns>The normalized address, or null when it can't be shown.</returns>
    public static string? OnRelyingPartyOrNull(string? value, string relyingPartyId)
    {
        Uri? uri = Usable(value);
        if (uri is null || string.IsNullOrEmpty(relyingPartyId))
        {
            return null;
        }
        string host = uri.IdnHost;
        bool onSite = string.Equals(host, relyingPartyId, StringComparison.OrdinalIgnoreCase)
            || host.EndsWith("." + relyingPartyId, StringComparison.OrdinalIgnoreCase);
        return onSite ? Normalized(uri) : null;
    }

    // User info ("https://other.example@account.example/") would make the line start with another site's name.  A host
    // that isn't all ASCII is dropped too, before anything reads IdnHost: the address is shown with the Unicode host, so a
    // look-alike or right-to-left label (a DIVISION SLASH in "evil.com/.example.com") could read as another site.
    // IdnHost can't decide this: for a host it can't map to punycode it returns the Unicode host unchanged, or throws.
    // The relying party id is ASCII by validation, so no address on its site is lost; an "xn--" host is ASCII and kept.
    private static Uri? Usable(string? value)
    {
        if (value is null || value.Length > MaxLength || !Uri.TryCreate(value, UriKind.Absolute, out Uri? uri)
            || uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length > 0
            || !System.Text.Ascii.IsValid(uri.Host))
        {
            return null;
        }
        return uri;
    }

    // Normalizing can grow the address (escaped spaces), so the limit is checked again on what is shown.
    private static string? Normalized(Uri uri)
    {
        string address = uri.AbsoluteUri;
        return address.Length > MaxLength ? null : address;
    }
}
