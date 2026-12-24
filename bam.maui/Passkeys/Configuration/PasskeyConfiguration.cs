using System.Text.RegularExpressions;

namespace Bam.Maui.Passkeys;

/// <summary>
/// Everything a host app sets to use the passkey library: which relying party it signs in to,
/// which operations are switched on, how the surrounding UI is branded and what it says.  One
/// instance is registered per app by <see cref="PasskeyClientRegistration.AddPasskeyClient"/>,
/// which calls <see cref="Validate"/>.
/// </summary>
public sealed class PasskeyConfiguration
{
    // Dot-separated LDH labels, each 1-63 characters and not starting or ending with a hyphen; 253 characters overall.
    private static readonly Regex HostName = new Regex(@"\A(?=.{1,253}\z)[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?(\.[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?)*\z", RegexOptions.CultureInvariant);

    /// <summary>
    /// The relying-party id the app's passkeys belong to: a bare lowercase host name such as
    /// <c>example.com</c> (an internationalized name in its punycode form).  It must match the backend's RP id and the domain that serves the
    /// app's association files (Digital Asset Links, Apple App Site Association).
    /// </summary>
    public string RelyingPartyId { get; set; } = string.Empty;

    /// <summary>Which operations the app offers.</summary>
    public PasskeyFeatures Features { get; set; } = new PasskeyFeatures();

    /// <summary>The brand values the library's views read.</summary>
    public PasskeyBranding Branding { get; set; } = new PasskeyBranding();

    /// <summary>The user-facing text for each failure; replace members to localize or reword.</summary>
    public PasskeyMessages Messages { get; set; } = new PasskeyMessages();

    /// <summary>The rest of the on-screen text; replace members to localize or reword.</summary>
    public PasskeyText Text { get; set; } = new PasskeyText();

    /// <summary>How sign-in asks for an account, and which other paths the screens offer.</summary>
    public PasskeyExperience Experience { get; set; } = new PasskeyExperience();

    /// <summary>
    /// Checks the configuration is coherent, including its features, branding and messages.
    /// </summary>
    /// <exception cref="ArgumentException">A value is missing or malformed; the message names it.</exception>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(RelyingPartyId))
        {
            throw new ArgumentException("PasskeyConfiguration.RelyingPartyId is required.");
        }
        if (!HostName.IsMatch(RelyingPartyId) || PasskeyHostNames.LastLabelIsNumeric(RelyingPartyId))
        {
            // The value is not echoed: it may hold control characters, which is one of the things being refused.
            throw new ArgumentException("PasskeyConfiguration.RelyingPartyId must be a bare lowercase DNS host name (letters, digits and hyphens in dot-separated labels) with no scheme, port, path, whitespace or trailing dot, and not an IP address.");
        }
        if (Features is null)
        {
            throw new ArgumentException("PasskeyConfiguration.Features is required.");
        }
        if (Branding is null)
        {
            throw new ArgumentException("PasskeyConfiguration.Branding is required.");
        }
        if (Messages is null)
        {
            throw new ArgumentException("PasskeyConfiguration.Messages is required.");
        }
        if (Text is null)
        {
            throw new ArgumentException("PasskeyConfiguration.Text is required.");
        }
        if (Experience is null)
        {
            throw new ArgumentException("PasskeyConfiguration.Experience is required.");
        }
        Features.Validate();
        Branding.Validate();
        Messages.Validate();
        Text.Validate();
        Experience.Validate(Features);
    }
}

internal static class PasskeyHostNames
{
    /// <summary>True when <paramref name="host"/> is a plain DNS name: ASCII letters, digits, '-', '.' and '_' only.</summary>
    internal static bool IsPlainDnsName(string host)
    {
        return host.Length > 0 && host.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '.' or '_');
    }

    /// <summary>
    /// The host of <paramref name="uri"/> when it is a plain DNS name as written (<see cref="Uri.Host"/>), or null.  An IP
    /// address, an IPv6 zone id, a Unicode label and a character that normalizes to punctuation (U+037E becomes ';') all
    /// give null.  Read before <see cref="Uri.IdnHost"/>, which carries a zone id and returns a host it can't map unchanged, or throws.
    /// </summary>
    internal static string? PlainDnsHost(Uri uri)
    {
        return uri.HostNameType == UriHostNameType.Dns && IsPlainDnsName(uri.Host) ? uri.Host : null;
    }

    /// <summary>
    /// Like <see cref="PlainDnsHost"/>, but an internationalized DNS name is allowed in its punycode spelling: the host when
    /// <see cref="Uri.IdnHost"/> maps it to a plain DNS name, or null when it can't (a look-alike it returns unchanged, or one
    /// it throws on).  For a value the app's developer sets, where refusing a real internationalized domain would be wrong.
    /// </summary>
    internal static string? PlainOrPunycodeDnsHost(Uri uri)
    {
        if (uri.HostNameType != UriHostNameType.Dns)
        {
            return null;
        }
        if (IsPlainDnsName(uri.Host))
        {
            return uri.Host;
        }
        string mapped;
        try
        {
            mapped = uri.IdnHost;
        }
        catch (UriFormatException)
        {
            return null;
        }
        return IsPlainDnsName(mapped) ? mapped : null;
    }

    // A WebAuthn RP id is a domain, never an address: a name whose last label is all digits is an IPv4 address or a bare
    // number, and URL parsers read a last label of "0x" plus hex digits (or "0x" alone) as a number too.
    internal static bool LastLabelIsNumeric(string host)
    {
        string last = host.Substring(host.LastIndexOf('.') + 1);
        if (last.Length == 0)
        {
            return false;
        }
        if (last.All(char.IsAsciiDigit))
        {
            return true;
        }
        return last.StartsWith("0x", StringComparison.Ordinal) && last.Skip(2).All(char.IsAsciiHexDigit);
    }
}

/// <summary>
/// Switches for the operations an app offers.  A switched-off operation fails with
/// <see cref="PasskeyErrorCategory.FeatureDisabled"/> before the backend or the device is touched.
/// </summary>
public sealed class PasskeyFeatures
{
    /// <summary>Whether accounts can be created with a passkey. Default true.</summary>
    public bool EnableRegistration { get; set; } = true;

    /// <summary>Whether users can sign in with a passkey. Default true.</summary>
    public bool EnableAuthentication { get; set; } = true;

    /// <summary>Whether signed-in users can list, add and remove passkeys. Default true.</summary>
    public bool EnableManagement { get; set; } = true;

    /// <summary>Whether sign-in without a username (discoverable credentials) is offered. Default true.</summary>
    public bool EnableUsernameLessAuthentication { get; set; } = true;

    /// <summary>Checks the switches are coherent.</summary>
    /// <exception cref="ArgumentException">Nothing is enabled, or username-less sign-in is on while authentication is off.</exception>
    public void Validate()
    {
        if (!EnableRegistration && !EnableAuthentication && !EnableManagement)
        {
            throw new ArgumentException("PasskeyFeatures must enable at least one of registration, authentication or management.");
        }
        if (EnableUsernameLessAuthentication && !EnableAuthentication)
        {
            throw new ArgumentException("PasskeyFeatures.EnableUsernameLessAuthentication requires EnableAuthentication.");
        }
    }
}
