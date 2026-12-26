using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Bam.Maui.Accounts;

/// <summary>
/// What an account's existing device shows a new device so it can join as a second authority (bam.maui#36, Q5 a):
/// the account, its level, a one-time nonce and when the invite expires. It carries no key and no secret beyond the
/// nonce, which only ties a <see cref="JoinRequest"/> to this invite; the existing device still checks the join
/// request's signature and asks its owner (a biometric or the passcode) before adding anything. Pass it between the
/// devices as <see cref="ToText"/>, for example in a QR code.
/// </summary>
/// <param name="AccountId">The account the new device joins.</param>
/// <param name="Level">The account's level; a dev invite never joins a prod account.</param>
/// <param name="Nonce">A one-time value, 16 random bytes as base64url.</param>
/// <param name="ExpiresAt">After this, neither device acts on the invite.</param>
public sealed record DeviceInvite(string AccountId, ProcessModes Level, string Nonce, DateTimeOffset ExpiresAt)
{
    private const string Prefix = "bam-invite.1.";

    /// <summary>How long an invite lasts unless the caller says otherwise.</summary>
    public static readonly TimeSpan DefaultLifetime = TimeSpan.FromMinutes(5);

    /// <summary>The most an invite may last.</summary>
    public static readonly TimeSpan MaxLifetime = TimeSpan.FromMinutes(30);

    /// <summary>A new invite for <paramref name="profile"/>'s account.</summary>
    /// <param name="profile">The existing device's profile.</param>
    /// <param name="now">The current time.</param>
    /// <param name="lifetime">How long it lasts; <see cref="DefaultLifetime"/> when null, and at most <see cref="MaxLifetime"/>.</param>
    /// <returns>The invite.</returns>
    public static DeviceInvite Create(AccountProfile profile, DateTimeOffset now, TimeSpan? lifetime = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        TimeSpan span = lifetime ?? DefaultLifetime;
        if (span <= TimeSpan.Zero || span > MaxLifetime)
        {
            throw new ArgumentOutOfRangeException(nameof(lifetime), "An invite lasts more than zero and at most " + MaxLifetime + ".");
        }
        return new DeviceInvite(profile.AccountId, profile.Level, Base64Url(RandomNumberGenerator.GetBytes(16)), now + span);
    }

    /// <summary>Whether the invite has expired at <paramref name="now"/>.</summary>
    /// <param name="now">The current time.</param>
    /// <returns>True when expired.</returns>
    public bool IsExpired(DateTimeOffset now) => now > ExpiresAt;

    /// <summary>The invite as text to carry between devices.</summary>
    /// <returns>The text.</returns>
    public string ToText() => Prefix + Base64Url(JsonSerializer.SerializeToUtf8Bytes(new InviteRecord(AccountId, Level.ToString(), Nonce, ExpiresAt.ToUnixTimeSeconds())));

    /// <summary>Reads an invite from <see cref="ToText"/>'s text.</summary>
    /// <param name="text">The text.</param>
    /// <param name="invite">The invite, when the text is one.</param>
    /// <returns>True when the text is a well-formed invite.</returns>
    public static bool TryParse(string? text, out DeviceInvite? invite)
    {
        invite = null;
        if (text is null || text.Length > 1024 || !text.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }
        try
        {
            InviteRecord? record = JsonSerializer.Deserialize<InviteRecord>(FromBase64Url(text[Prefix.Length..]));
            if (record is null || !ProfileVault.IsAccountId(record.AccountId) || record.Nonce is null || FromBase64Url(record.Nonce).Length != 16
                || !Enum.TryParse(record.Level, false, out ProcessModes level) || !Enum.IsDefined(level) || record.Level != level.ToString())
            {
                return false;
            }
            invite = new DeviceInvite(record.AccountId!, level, record.Nonce, DateTimeOffset.FromUnixTimeSeconds(record.ExpiresAt));
            return true;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    internal static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    internal static byte[] FromBase64Url(string text)
    {
        string padded = text.Replace('-', '+').Replace('_', '/');
        padded += (padded.Length % 4) switch { 2 => "==", 3 => "=", 0 => string.Empty, _ => throw new FormatException("Not base64url.") };
        return Convert.FromBase64String(padded);
    }

    private sealed record InviteRecord(string? AccountId, string? Level, string? Nonce, long ExpiresAt);
}
