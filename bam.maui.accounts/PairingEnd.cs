namespace Bam.Maui.Accounts;

/// <summary>The slots of a pairing mailbox, in the order they are written (bam.maui#117).</summary>
public enum PairingSlot
{
    /// <summary>The invite, written by the existing device.</summary>
    Invite = 0,

    /// <summary>The commitment, written by the new device.</summary>
    Commitment,

    /// <summary>The challenge, written by the existing device.</summary>
    Challenge,

    /// <summary>The reveal, written by the new device.</summary>
    Reveal,

    /// <summary>The existing device's word that it added the new one, after signing.</summary>
    Added,

    /// <summary>The chain, written by the existing device. It may travel as text instead.</summary>
    Chain,
}

/// <summary>Who ended a pairing.</summary>
public enum PairingSide
{
    /// <summary>The existing, signed-in device.</summary>
    Approver = 0,

    /// <summary>The new device.</summary>
    Requester,

    /// <summary>The server, for the link itself: denied, locked or expired.</summary>
    Link,
}

/// <summary>Why a pairing ended.</summary>
public enum PairingEndReason
{
    /// <summary>The person cancelled (either side).</summary>
    Cancelled = 0,

    /// <summary>The new device's keys couldn't be made.</summary>
    KeysFailed,

    /// <summary>A side gave up waiting, or the existing device had too little time left to sign.</summary>
    TimedOut,

    /// <summary>The person said on the new device that their other device didn't add it.</summary>
    NotAdded,

    /// <summary>The code was typed wrong too many times on the existing device.</summary>
    WrongCodes,

    /// <summary>The existing device refused the new device's attestation.</summary>
    AttestationRefused,

    /// <summary>The existing device refused the join for another reason.</summary>
    Refused,

    /// <summary>The link was denied before the existing device wrote <see cref="PairingSlot.Added"/>.</summary>
    Denied,

    /// <summary>The link was locked by wrong secrets.</summary>
    Locked,

    /// <summary>The link expired.</summary>
    Expired,
}

/// <summary>Why a pairing ended, from which side, and whether that came before or after the existing device added the new one.</summary>
/// <param name="Reason">Why it ended.</param>
/// <param name="EndedBy">Which side ended it.</param>
/// <param name="BySelf">Whether this device ended it.</param>
/// <param name="AfterAdded">Whether this device knew the existing device had written <see cref="PairingSlot.Added"/> by then. Once it had, no end deletes the new device's keys. False means "not known to have been added", not "known not added": over text, the new device can't know until the chain arrives.</param>
public sealed record PairingEnd(PairingEndReason Reason, PairingSide EndedBy, bool BySelf, bool AfterAdded);

/// <summary>What a transport received: the other side's message text, or how the pairing ended.</summary>
/// <param name="Text">The message text, when one arrived. The transport doesn't parse it.</param>
/// <param name="End">How the pairing ended, when it ended instead.</param>
public sealed record PairingReceipt(string? Text, PairingEnd? End)
{
    /// <summary>A receipt carrying a message.</summary>
    /// <param name="text">The message text.</param>
    /// <returns>The receipt.</returns>
    public static PairingReceipt Message(string text) => new PairingReceipt(text, null);

    /// <summary>A receipt saying the pairing ended.</summary>
    /// <param name="end">How it ended.</param>
    /// <returns>The receipt.</returns>
    public static PairingReceipt Ending(PairingEnd end) => new PairingReceipt(null, end);
}

/// <summary>
/// A transport couldn't carry a message: the server refused it, couldn't be reached, or the text didn't fit. The
/// pairing hasn't necessarily ended; <see cref="Code"/> says why, and the caller decides (a chain that can't be posted is
/// offered as text). <c>Unreachable</c> on a send means the outcome is unknown: the text may have been written, and
/// re-sending the same text is safe.
/// </summary>
public sealed class PairingTransportException : Exception
{
    /// <summary>A failure.</summary>
    /// <param name="code">The server's error code, or the transport's own (<c>PairingTooLarge</c>, <c>Unreachable</c>, <c>InvalidResponse</c>).</param>
    /// <param name="message">A diagnostic message, for logs. It never holds the link secret or message text.</param>
    /// <param name="innerException">The cause, if any.</param>
    public PairingTransportException(string code, string message, Exception? innerException = null) : base(message, innerException)
    {
        Code = code;
    }

    /// <summary>The server's error code, or the transport's own.</summary>
    public string Code { get; }
}
