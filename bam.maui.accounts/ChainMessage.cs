using Bam.Protocol.Accounts;

namespace Bam.Maui.Accounts;

/// <summary>
/// The account key chain as pairing text, existing device to new device (bam.maui#156), prefix <c>bam-chain.1.</c>, like
/// <see cref="DeviceInvite"/> and the other pairing messages. Well formed isn't trusted: the new device verifies the chain
/// when it completes the join.
/// <para>
/// The relay's <c>Chain</c> slot holds at most <see cref="MaxLength"/> characters. A longer chain is handed over as text (a
/// QR code or a copy), which <see cref="TryParse"/> accepts up to <see cref="MaxTextLength"/>.
/// </para>
/// </summary>
public static class ChainMessage
{
    /// <summary>The prefix every chain message starts with.</summary>
    public const string Prefix = "bam-chain.1.";

    /// <summary>The relay's <c>Chain</c> slot cap: 48 KB of ASCII text.</summary>
    public const int MaxLength = 48 * 1024;

    /// <summary>The longest chain text accepted at all, from the relay or as text.</summary>
    public const int MaxTextLength = 1024 * 1024;

    /// <summary>The chain as text.</summary>
    /// <param name="chain">The chain.</param>
    /// <returns>The text. Check <see cref="FitsSlot"/> before posting it to the relay.</returns>
    public static string ToText(AccountKeyChain chain)
    {
        ArgumentNullException.ThrowIfNull(chain);
        List<string?> envelopes = chain.Envelopes.Select(envelope => (string?)DeviceInvite.Base64Url(envelope)).ToList();
        return Prefix + PairingText.Encode(new ChainRecord(envelopes));
    }

    /// <summary>Whether the text fits the relay's <c>Chain</c> slot.</summary>
    /// <param name="text">The chain text.</param>
    /// <returns>True when it is no longer than <see cref="MaxLength"/>.</returns>
    public static bool FitsSlot(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Length <= MaxLength;
    }

    /// <summary>Reads a chain from its text.</summary>
    /// <param name="text">The text.</param>
    /// <param name="chain">The chain, when the text is well formed.</param>
    /// <returns>True when the text has the prefix, is no longer than <see cref="MaxTextLength"/>, and holds at least one envelope.</returns>
    public static bool TryParse(string? text, out AccountKeyChain? chain)
    {
        chain = null;
        ChainRecord? record = PairingText.Decode<ChainRecord>(text, Prefix, MaxTextLength);
        if (record?.Envelopes is null || record.Envelopes.Count == 0)
        {
            return false;
        }
        List<byte[]> envelopes = new List<byte[]>(record.Envelopes.Count);
        foreach (string? envelope in record.Envelopes)
        {
            if (string.IsNullOrEmpty(envelope))
            {
                return false;
            }
            try
            {
                envelopes.Add(DeviceInvite.FromBase64Url(envelope));
            }
            catch (FormatException)
            {
                return false;
            }
        }
        chain = new AccountKeyChain(envelopes);
        return true;
    }

    private sealed record ChainRecord(List<string?>? Envelopes);
}
