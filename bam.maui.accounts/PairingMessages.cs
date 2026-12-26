using System.Text.Json;

namespace Bam.Maui.Accounts;

/// <summary>Message 1, new device to existing device: a commitment to the join request, before the request itself.</summary>
/// <param name="Nonce">The invite's nonce.</param>
/// <param name="Commitment">The <see cref="JoinCode.Commit"/> value.</param>
public sealed record JoinCommitment(string Nonce, byte[] Commitment)
{
    private const string Prefix = "bam-commit.1.";

    /// <summary>The message as text.</summary>
    /// <returns>The text.</returns>
    public string ToText() => Prefix + PairingText.Encode(new CommitRecord(Nonce, Commitment));

    /// <summary>Reads the message from its text.</summary>
    /// <param name="text">The text.</param>
    /// <param name="commitment">The message, when well formed.</param>
    /// <returns>True when well formed.</returns>
    public static bool TryParse(string? text, out JoinCommitment? commitment)
    {
        commitment = null;
        CommitRecord? record = PairingText.Decode<CommitRecord>(text, Prefix, 512);
        if (record is null || !DeviceInvite.IsNonce(record.Nonce) || record.Commitment is null || record.Commitment.Length != 32)
        {
            return false;
        }
        commitment = new JoinCommitment(record.Nonce!, record.Commitment);
        return true;
    }

    private sealed record CommitRecord(string? Nonce, byte[]? Commitment);
}

/// <summary>Message 2, existing device to new device: a random challenge, sent only after the commitment arrived.</summary>
/// <param name="Nonce">The invite's nonce.</param>
/// <param name="Challenge"><see cref="JoinCode.RandomBytes"/> random bytes.</param>
public sealed record JoinChallenge(string Nonce, byte[] Challenge)
{
    private const string Prefix = "bam-challenge.1.";

    /// <summary>The message as text.</summary>
    /// <returns>The text.</returns>
    public string ToText() => Prefix + PairingText.Encode(new ChallengeRecord(Nonce, Challenge));

    /// <summary>Reads the message from its text.</summary>
    /// <param name="text">The text.</param>
    /// <param name="challenge">The message, when well formed.</param>
    /// <returns>True when well formed.</returns>
    public static bool TryParse(string? text, out JoinChallenge? challenge)
    {
        challenge = null;
        ChallengeRecord? record = PairingText.Decode<ChallengeRecord>(text, Prefix, 512);
        if (record is null || !DeviceInvite.IsNonce(record.Nonce) || record.Challenge is null || record.Challenge.Length != JoinCode.RandomBytes)
        {
            return false;
        }
        challenge = new JoinChallenge(record.Nonce!, record.Challenge);
        return true;
    }

    private sealed record ChallengeRecord(string? Nonce, byte[]? Challenge);
}

/// <summary>Message 3, new device to existing device: the join request and the secret it committed to.</summary>
/// <param name="Request">The signed join request.</param>
/// <param name="Secret">The secret in the commitment.</param>
public sealed record JoinReveal(JoinRequest Request, byte[] Secret)
{
    private const string Prefix = "bam-reveal.1.";

    /// <summary>The message as text.</summary>
    /// <returns>The text.</returns>
    public string ToText() => Prefix + PairingText.Encode(new RevealRecord(Request.ToText(), Secret));

    /// <summary>Reads the message from its text. Well formed isn't trusted: the existing device checks it.</summary>
    /// <param name="text">The text.</param>
    /// <param name="reveal">The message, when well formed.</param>
    /// <returns>True when well formed.</returns>
    public static bool TryParse(string? text, out JoinReveal? reveal)
    {
        reveal = null;
        RevealRecord? record = PairingText.Decode<RevealRecord>(text, Prefix, JoinRequest.MaxTextLength * 4 / 3 + 1024);
        if (record is null || record.Secret is null || record.Secret.Length != JoinCode.RandomBytes || !JoinRequest.TryParse(record.Request, out JoinRequest? request))
        {
            return false;
        }
        reveal = new JoinReveal(request!, record.Secret);
        return true;
    }

    private sealed record RevealRecord(string? Request, byte[]? Secret);
}

internal static class PairingText
{
    public static string Encode<TRecord>(TRecord record) => DeviceInvite.Base64Url(JsonSerializer.SerializeToUtf8Bytes(record));

    public static TRecord? Decode<TRecord>(string? text, string prefix, int maxLength) where TRecord : class
    {
        if (text is null || text.Length > maxLength || !text.StartsWith(prefix, StringComparison.Ordinal))
        {
            return null;
        }
        try
        {
            return JsonSerializer.Deserialize<TRecord>(DeviceInvite.FromBase64Url(text[prefix.Length..]));
        }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
