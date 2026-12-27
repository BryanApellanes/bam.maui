namespace Bam.Maui.Accounts;

/// <summary>
/// Both sides of a pairing as text the app shows and asks for (bam.maui#156): the face-to-face path, a QR code or a
/// paste, and the fallback for a chain the relay can't carry. There is no carrier between the devices, so the other
/// side's ends can't arrive: the person ends by cancelling, which <paramref name="ask"/> reports as null.
/// </summary>
/// <param name="show">Shows a message's text for the other device to read: the slot it is, the text.</param>
/// <param name="ask">Asks the person for the other device's text for a slot; null when they cancel.</param>
/// <param name="side">This device's side.</param>
public sealed class TextPairingTransport(Func<PairingSlot, string, CancellationToken, Task> show, Func<PairingSlot, CancellationToken, Task<string?>> ask, PairingSide side) : IInviteTransport, IJoinTransport
{
    private readonly Func<PairingSlot, string, CancellationToken, Task> _show = show ?? throw new ArgumentNullException(nameof(show));
    private readonly Func<PairingSlot, CancellationToken, Task<string?>> _ask = ask ?? throw new ArgumentNullException(nameof(ask));
    private readonly PairingSide _side = side == PairingSide.Link ? throw new ArgumentException("A device is the approver or the requester.", nameof(side)) : side;
    private bool _added;

    /// <inheritdoc cref="IInviteTransport.Ended" />
    public PairingEnd? Ended { get; private set; }

    /// <inheritdoc />
    public Task<PairingEnd?> SendInviteAsync(string text, CancellationToken cancellationToken = default) => ShowAsync(PairingSide.Approver, PairingSlot.Invite, text, cancellationToken);

    /// <inheritdoc />
    public Task<PairingReceipt> ReceiveCommitmentAsync(CancellationToken cancellationToken = default) => AskAsync(PairingSide.Approver, PairingSlot.Commitment, cancellationToken);

    /// <inheritdoc />
    public Task<PairingEnd?> SendChallengeAsync(string text, CancellationToken cancellationToken = default) => ShowAsync(PairingSide.Approver, PairingSlot.Challenge, text, cancellationToken);

    /// <inheritdoc />
    public Task<PairingReceipt> ReceiveRevealAsync(CancellationToken cancellationToken = default) => AskAsync(PairingSide.Approver, PairingSlot.Reveal, cancellationToken);

    /// <summary>Face to face the person sees the device was added, so nothing is shown; it counts for <see cref="PairingEnd.AfterAdded"/>.</summary>
    /// <param name="cancellationToken">Unused.</param>
    /// <returns>Null, or how the pairing had ended.</returns>
    public Task<PairingEnd?> SendAddedAsync(CancellationToken cancellationToken = default)
    {
        Require(PairingSide.Approver);
        if (Ended is null)
        {
            _added = true;
        }
        return Task.FromResult(Ended);
    }

    /// <inheritdoc />
    public Task<PairingEnd?> SendChainAsync(string text, CancellationToken cancellationToken = default) => ShowAsync(PairingSide.Approver, PairingSlot.Chain, text, cancellationToken);

    /// <summary>Face to face there's no message back: the person sees the other device finish.</summary>
    /// <param name="cancellationToken">Unused.</param>
    /// <returns>Null, or how the pairing had ended.</returns>
    public Task<PairingEnd?> WaitForConfirmAsync(CancellationToken cancellationToken = default)
    {
        Require(PairingSide.Approver);
        return Task.FromResult(Ended);
    }

    /// <inheritdoc />
    public Task<PairingReceipt> ReceiveInviteAsync(CancellationToken cancellationToken = default) => AskAsync(PairingSide.Requester, PairingSlot.Invite, cancellationToken);

    /// <inheritdoc />
    public Task<PairingEnd?> SendCommitmentAsync(string text, CancellationToken cancellationToken = default) => ShowAsync(PairingSide.Requester, PairingSlot.Commitment, text, cancellationToken);

    /// <inheritdoc />
    public Task<PairingReceipt> ReceiveChallengeAsync(CancellationToken cancellationToken = default) => AskAsync(PairingSide.Requester, PairingSlot.Challenge, cancellationToken);

    /// <inheritdoc />
    public Task<PairingEnd?> SendRevealAsync(string text, CancellationToken cancellationToken = default) => ShowAsync(PairingSide.Requester, PairingSlot.Reveal, text, cancellationToken);

    /// <inheritdoc />
    public async Task<PairingReceipt> ReceiveChainAsync(CancellationToken cancellationToken = default)
    {
        PairingReceipt receipt = await AskAsync(PairingSide.Requester, PairingSlot.Chain, cancellationToken).ConfigureAwait(false);
        if (receipt.Text is not null)
        {
            // The chain arrives only after the other device added this one.
            _added = true;
        }
        return receipt;
    }

    /// <summary>Face to face there's no one to tell: the person's "yes" is the confirmation.</summary>
    /// <param name="cancellationToken">Unused.</param>
    /// <returns>Null, or how the pairing had ended.</returns>
    public Task<PairingEnd?> ConfirmAsync(CancellationToken cancellationToken = default)
    {
        Require(PairingSide.Requester);
        return Task.FromResult(Ended);
    }

    /// <inheritdoc cref="IInviteTransport.EndAsync" />
    public Task<PairingEnd> EndAsync(PairingEndReason reason, CancellationToken cancellationToken = default)
    {
        Ended ??= new PairingEnd(reason, _side, true, _added);
        return Task.FromResult(Ended);
    }

    private async Task<PairingEnd?> ShowAsync(PairingSide side, PairingSlot slot, string text, CancellationToken cancellationToken)
    {
        Require(side);
        ArgumentNullException.ThrowIfNull(text);
        if (Ended is not null)
        {
            return Ended;
        }
        await _show(slot, text, cancellationToken).ConfigureAwait(false);
        return null;
    }

    private async Task<PairingReceipt> AskAsync(PairingSide side, PairingSlot slot, CancellationToken cancellationToken)
    {
        Require(side);
        if (Ended is not null)
        {
            return PairingReceipt.Ending(Ended);
        }
        string? text = await _ask(slot, cancellationToken).ConfigureAwait(false);
        if (text is null)
        {
            return PairingReceipt.Ending(await EndAsync(PairingEndReason.Cancelled, cancellationToken).ConfigureAwait(false));
        }
        return PairingReceipt.Message(text);
    }

    private void Require(PairingSide side)
    {
        if (side != _side)
        {
            throw new InvalidOperationException("This text transport is the " + _side + "'s; that call is the " + side + "'s.");
        }
    }
}
