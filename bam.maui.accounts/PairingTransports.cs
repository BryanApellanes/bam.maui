namespace Bam.Maui.Accounts;

/// <summary>
/// The existing device's side of a pairing carrier (bam.maui#156): a relay mailbox (<see cref="RelayPairingTransport"/>)
/// or text shown and typed face to face (<see cref="TextPairingTransport"/>). It carries message text and ends; it
/// doesn't parse or check messages, which the conversation does. A send throws <see cref="PairingTransportException"/>
/// when the message couldn't be carried, and answers how the pairing ended when the other side ended it first.
/// <para>
/// A send that throws <c>Unreachable</c> may still have been written: a timeout or a gateway error can arrive after the
/// server stored the text. Send the same text again. The account server answers a re-post of identical text to one's own
/// slot as sent (bam.useraccounts#213), so the caller keeps each message it sent and re-sends it unchanged, never a new
/// one. <c>PairingSlotTaken</c> means the slot holds different text, a real refusal.
/// </para>
/// </summary>
public interface IInviteTransport
{
    /// <summary>How the pairing ended, once it has; null while it is open.</summary>
    PairingEnd? Ended { get; }

    /// <summary>Sends the invite.</summary>
    /// <param name="text">The invite's text.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    /// <returns>Null when sent, or how the pairing had ended.</returns>
    Task<PairingEnd?> SendInviteAsync(string text, CancellationToken cancellationToken = default);

    /// <summary>Waits for the new device's commitment.</summary>
    /// <param name="cancellationToken">Stops waiting.</param>
    /// <returns>The commitment's text, or how the pairing ended.</returns>
    Task<PairingReceipt> ReceiveCommitmentAsync(CancellationToken cancellationToken = default);

    /// <summary>Sends the challenge.</summary>
    /// <param name="text">The challenge's text.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    /// <returns>Null when sent, or how the pairing had ended.</returns>
    Task<PairingEnd?> SendChallengeAsync(string text, CancellationToken cancellationToken = default);

    /// <summary>Waits for the new device's reveal.</summary>
    /// <param name="cancellationToken">Stops waiting.</param>
    /// <returns>The reveal's text, or how the pairing ended.</returns>
    Task<PairingReceipt> ReceiveRevealAsync(CancellationToken cancellationToken = default);

    /// <summary>Says the new device was added, after <c>add-device</c> was signed.</summary>
    /// <param name="cancellationToken">Stops waiting.</param>
    /// <returns>Null when sent, or how the pairing had ended.</returns>
    Task<PairingEnd?> SendAddedAsync(CancellationToken cancellationToken = default);

    /// <summary>Sends the chain. A chain over the relay's cap, or one the relay refuses, throws; the caller then offers it as text.</summary>
    /// <param name="text">The chain's text (<see cref="ChainMessage"/>).</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    /// <returns>Null when sent, or how the pairing had ended.</returns>
    Task<PairingEnd?> SendChainAsync(string text, CancellationToken cancellationToken = default);

    /// <summary>Waits for the new device to confirm it finished.</summary>
    /// <param name="cancellationToken">Stops waiting.</param>
    /// <returns>Null once it confirmed, or how the pairing ended.</returns>
    Task<PairingEnd?> WaitForConfirmAsync(CancellationToken cancellationToken = default);

    /// <summary>Ends the pairing from this side. Only before <c>add-device</c> is signed: after that the relay refuses it.</summary>
    /// <param name="reason">Why.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    /// <returns>How the pairing ended: this end, or one the other side had already recorded.</returns>
    Task<PairingEnd> EndAsync(PairingEndReason reason, CancellationToken cancellationToken = default);
}

/// <summary>The new device's side of a pairing carrier (bam.maui#156). See <see cref="IInviteTransport"/>.</summary>
public interface IJoinTransport
{
    /// <summary>How the pairing ended, once it has; null while it is open.</summary>
    PairingEnd? Ended { get; }

    /// <summary>Waits for the invite.</summary>
    /// <param name="cancellationToken">Stops waiting.</param>
    /// <returns>The invite's text, or how the pairing ended.</returns>
    Task<PairingReceipt> ReceiveInviteAsync(CancellationToken cancellationToken = default);

    /// <summary>Sends the commitment.</summary>
    /// <param name="text">The commitment's text.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    /// <returns>Null when sent, or how the pairing had ended.</returns>
    Task<PairingEnd?> SendCommitmentAsync(string text, CancellationToken cancellationToken = default);

    /// <summary>Waits for the challenge.</summary>
    /// <param name="cancellationToken">Stops waiting.</param>
    /// <returns>The challenge's text, or how the pairing ended.</returns>
    Task<PairingReceipt> ReceiveChallengeAsync(CancellationToken cancellationToken = default);

    /// <summary>Sends the reveal.</summary>
    /// <param name="text">The reveal's text.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    /// <returns>Null when sent, or how the pairing had ended.</returns>
    Task<PairingEnd?> SendRevealAsync(string text, CancellationToken cancellationToken = default);

    /// <summary>Waits for the chain.</summary>
    /// <param name="cancellationToken">Stops waiting.</param>
    /// <returns>The chain's text, or how the pairing ended.</returns>
    Task<PairingReceipt> ReceiveChainAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Confirms this device finished, after the person said "yes". Over the relay it waits for the existing device's
    /// <see cref="PairingSlot.Added"/> first, so it also works when the chain came as text.
    /// </summary>
    /// <param name="cancellationToken">Stops waiting.</param>
    /// <returns>Null once confirmed, or how the pairing ended.</returns>
    Task<PairingEnd?> ConfirmAsync(CancellationToken cancellationToken = default);

    /// <summary>Ends the pairing from this side.</summary>
    /// <param name="reason">Why.</param>
    /// <param name="cancellationToken">Stops waiting.</param>
    /// <returns>How the pairing ended: this end, or one the other side had already recorded.</returns>
    Task<PairingEnd> EndAsync(PairingEndReason reason, CancellationToken cancellationToken = default);
}
