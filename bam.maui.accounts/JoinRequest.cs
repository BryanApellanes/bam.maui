using System.Text;
using System.Text.Json;
using Bam.Encryption.DeviceKeys;

namespace Bam.Maui.Accounts;

/// <summary>
/// A new device's answer to a <see cref="DeviceInvite"/>: its device and request public keys, the kind of device, and a
/// signature by its new device key over all of that and the invite (<see cref="SignedPayload"/>), so the existing
/// device knows the key it adds is held by whoever answered this invite. Pass it back as <see cref="ToText"/>.
/// </summary>
/// <param name="AccountId">The invite's account.</param>
/// <param name="Level">The invite's level.</param>
/// <param name="Nonce">The invite's nonce.</param>
/// <param name="DeviceSpki">The new device key, DER SubjectPublicKeyInfo.</param>
/// <param name="RequestSpki">The new request key, DER SubjectPublicKeyInfo.</param>
/// <param name="Protection">How the new device says its keys are held. It is the device's own claim; nothing attests it yet.</param>
/// <param name="Kind">What the new device is, for its neutral label.</param>
/// <param name="Signature">The new device key's DER ECDSA signature over <see cref="SignedPayload"/>. Only the device key
/// signs: a joiner could list a request key it doesn't hold, which would only break its own requests.</param>
public sealed record JoinRequest(string AccountId, ProcessModes Level, string Nonce, byte[] DeviceSpki, byte[] RequestSpki,
    DeviceKeyProtection Protection, DeviceKind Kind, byte[] Signature)
{
    private const string Prefix = "bam-join.1.";

    /// <summary>
    /// A six-digit code derived from <see cref="SignedPayload"/> (SHA-256). The new device shows it, and the owner types
    /// it into the existing device, which refuses a request whose code doesn't match before its prompt. That ties the
    /// request being approved to the device in the owner's hand: someone who saw the invite answers it with other keys,
    /// so their request has another code.
    /// </summary>
    public string VerificationCode => CodeFor(SignedPayload());

    internal static string CodeFor(byte[] payload)
    {
        byte[] hash = System.Security.Cryptography.SHA256.HashData(payload);
        uint value = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(hash);
        return (value % 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>The bytes the new device key signs.</summary>
    /// <returns>The payload.</returns>
    public byte[] SignedPayload() => Payload(AccountId, Level, Nonce, DeviceSpki, RequestSpki, Protection, Kind);

    internal static byte[] Payload(string accountId, ProcessModes level, string nonce, byte[] deviceSpki, byte[] requestSpki, DeviceKeyProtection protection, DeviceKind kind)
        => Encoding.UTF8.GetBytes(string.Join('\n', "bam.maui.join.v1", accountId, level.ToString(), nonce,
            Convert.ToBase64String(deviceSpki), Convert.ToBase64String(requestSpki), protection.ToString(), kind.ToString()));

    /// <summary>The join request as text to carry back to the existing device.</summary>
    /// <returns>The text.</returns>
    public string ToText() => Prefix + DeviceInvite.Base64Url(JsonSerializer.SerializeToUtf8Bytes(
        new JoinRecord(AccountId, Level.ToString(), Nonce, DeviceSpki, RequestSpki, Protection.ToString(), Kind.ToString(), Signature)));

    /// <summary>Reads a join request from <see cref="ToText"/>'s text. Well-formed isn't trusted: the existing device checks it.</summary>
    /// <param name="text">The text.</param>
    /// <param name="request">The join request, when the text is one.</param>
    /// <returns>True when the text is a well-formed join request.</returns>
    public static bool TryParse(string? text, out JoinRequest? request)
    {
        request = null;
        if (text is null || text.Length > 4096 || !text.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }
        try
        {
            JoinRecord? record = JsonSerializer.Deserialize<JoinRecord>(DeviceInvite.FromBase64Url(text[Prefix.Length..]));
            if (record is null || record.AccountId is null || record.Nonce is null || record.DeviceSpki is null || record.RequestSpki is null || record.Signature is null
                || !TryEnum(record.Level, out ProcessModes level) || !TryEnum(record.Protection, out DeviceKeyProtection protection) || !TryEnum(record.Kind, out DeviceKind kind))
            {
                return false;
            }
            request = new JoinRequest(record.AccountId, level, record.Nonce, record.DeviceSpki, record.RequestSpki, protection, kind, record.Signature);
            return true;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static bool TryEnum<TEnum>(string? text, out TEnum value) where TEnum : struct, Enum
        => Enum.TryParse(text, false, out value) && Enum.IsDefined(value) && text == value.ToString();

    private sealed record JoinRecord(string? AccountId, string? Level, string? Nonce, byte[]? DeviceSpki, byte[]? RequestSpki, string? Protection, string? Kind, byte[]? Signature);
}
