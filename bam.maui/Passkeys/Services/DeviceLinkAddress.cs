namespace Bam.Maui.Passkeys;

/// <summary>
/// Decides whether a device-link ticket's <see cref="DeviceLinkTicket.VerificationUri"/> may be shown as where the person
/// approves the new device (bam.maui#51, #53, #76).  Only an https address on the app's own site is kept, with a
/// plain DNS host, no user info and short enough to lay out; anything else is dropped, and the screen then shows the code alone.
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
        if (uri is null || !string.Equals(uri.Host, site.IdnHost, StringComparison.OrdinalIgnoreCase) || uri.Port != site.Port)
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
        string host = uri.Host;
        bool onSite = string.Equals(host, relyingPartyId, StringComparison.OrdinalIgnoreCase)
            || host.EndsWith("." + relyingPartyId, StringComparison.OrdinalIgnoreCase);
        return onSite ? Normalized(uri) : null;
    }

    // User info ("https://other.example@account.example/") would make the line start with another site's name.  The host
    // that is compared must be the host that is shown, so only a plain DNS name is kept: letters, digits, '-', '.' and
    // '_', checked on Host before anything reads IdnHost.
    // - A look-alike or right-to-left label (a DIVISION SLASH in "evil.com/.example.com") is shown in Unicode, and
    //   IdnHost can't vet it: a host it can't map comes back unchanged, or it throws.
    // - Some characters normalize to ASCII punctuation (U+037E GREEK QUESTION MARK becomes ';').
    // - An IPv6 address carries its zone id ("[2001:db8::1%.example.com]") in IdnHost, which can hold any text.
    // The relying party id is plain ASCII by validation.  An "xn--" spelling of a site is kept; the same name spelled in
    // Unicode is dropped, and the screen shows the code alone.
    private static Uri? Usable(string? value)
    {
        if (value is null || value.Length > MaxLength || !Uri.TryCreate(value, UriKind.Absolute, out Uri? uri)
            || uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length > 0 || !IsPlainDnsHost(uri))
        {
            return null;
        }
        return uri;
    }

    private static bool IsPlainDnsHost(Uri uri)
    {
        string host = uri.Host;
        return uri.HostNameType == UriHostNameType.Dns && host.Length > 0
            && host.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '.' or '_');
    }

    // Normalizing can grow the address (escaped spaces), so the limit is checked again on what is shown.
    private static string? Normalized(Uri uri)
    {
        string address = uri.AbsoluteUri;
        return address.Length > MaxLength ? null : address;
    }
}
