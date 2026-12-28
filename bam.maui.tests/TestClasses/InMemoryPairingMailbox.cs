using Bam.Maui.Accounts;

namespace Bam.Maui.Tests.TestClasses;

/// <summary>
/// A pairing mailbox in memory, with both sides' transports over it, as the relay behaves (bam.maui#117): each slot is
/// written once, a receive waits for its slot or an end, every end says whether it came after <c>Added</c>, the new
/// device's confirm waits for <c>Added</c>, and no approver end is accepted after <c>Added</c>. A test can end the link
/// itself, deny it after <c>Added</c>, and make a chosen step throw as an unreachable server does.
/// </summary>
internal sealed class InMemoryPairingMailbox
{
    private readonly object _gate = new object();
    private readonly Dictionary<PairingSlot, TaskCompletionSource<string>> _slots = Enum.GetValues<PairingSlot>().ToDictionary(slot => slot, _ => new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously));
    private readonly TaskCompletionSource<bool> _ended = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    private (PairingEndReason Reason, PairingSide Side, bool AfterAdded)? _end;
    private bool _denied;

    public InMemoryPairingMailbox()
    {
        Approver = new ApproverSide(this);
        Requester = new RequesterSide(this);
    }

    /// <summary>The existing device's transport.</summary>
    public IInviteTransport Approver { get; }

    /// <summary>The new device's transport.</summary>
    public IJoinTransport Requester { get; }

    /// <summary>Whether the new device's confirmation was accepted.</summary>
    public bool Confirmed { get; private set; }

    /// <summary>The recorded end, if any.</summary>
    public PairingEndReason? EndReason { get { lock (_gate) { return _end?.Reason; } } }

    /// <summary>A step name ("invite", "commitment", "challenge", "reveal", "chain", "confirm", "end") to throw at, as an unreachable server; checked on the new device's side.</summary>
    public Func<string, bool>? Fail { get; set; }

    /// <summary>How many times the new device posted its reveal.</summary>
    public int RevealPosts { get; private set; }

    /// <summary>The server ends the link itself (denied before Added, locked, expired).</summary>
    public void EndLink(PairingEndReason reason) => RecordEnd(reason, PairingSide.Link);

    /// <summary>The existing device's "Remove" after Added: the link is denied, and the new device's confirm is refused for good.</summary>
    public void DenyAfterAdded()
    {
        lock (_gate)
        {
            _denied = true;
        }
    }

    private bool Added => _slots[PairingSlot.Added].Task.IsCompleted;

    private PairingEnd? EndFor(PairingSide self)
    {
        lock (_gate)
        {
            return _end is { } end ? new PairingEnd(end.Reason, end.Side, end.Side == self, end.AfterAdded) : null;
        }
    }

    private PairingEnd RecordEnd(PairingEndReason reason, PairingSide side)
    {
        lock (_gate)
        {
            if (_end is null)
            {
                _end = (reason, side, Added);
                _ended.TrySetResult(true);
            }
        }
        return EndFor(side)!;
    }

    private void Check(string step)
    {
        if (Fail?.Invoke(step) == true)
        {
            throw new PairingTransportException("Unreachable", "The server can't be reached (" + step + ").");
        }
    }

    private Task<PairingEnd?> SendAsync(PairingSide self, PairingSlot slot, string text)
    {
        PairingEnd? end = EndFor(self);
        if (end is not null)
        {
            return Task.FromResult<PairingEnd?>(end);
        }
        TaskCompletionSource<string> written = _slots[slot];
        if (!written.TrySetResult(text) && written.Task.Result != text)
        {
            throw new PairingTransportException("PairingSlotTaken", "The slot holds other text.");
        }
        return Task.FromResult<PairingEnd?>(null);
    }

    private async Task<PairingReceipt> ReceiveAsync(PairingSide self, PairingSlot slot, CancellationToken cancellationToken)
    {
        Task<string> written = _slots[slot].Task;
        await Task.WhenAny(written, _ended.Task, Task.Delay(Timeout.Infinite, cancellationToken)).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (written.IsCompleted)
        {
            return PairingReceipt.Message(written.Result);
        }
        return PairingReceipt.Ending(EndFor(self)!);
    }

    private sealed class ApproverSide(InMemoryPairingMailbox box) : IInviteTransport
    {
        public PairingEnd? Ended => box.EndFor(PairingSide.Approver);

        public Task<PairingEnd?> SendInviteAsync(string text, CancellationToken cancellationToken = default) => box.SendAsync(PairingSide.Approver, PairingSlot.Invite, text);

        public Task<PairingReceipt> ReceiveCommitmentAsync(CancellationToken cancellationToken = default) => box.ReceiveAsync(PairingSide.Approver, PairingSlot.Commitment, cancellationToken);

        public Task<PairingEnd?> SendChallengeAsync(string text, CancellationToken cancellationToken = default) => box.SendAsync(PairingSide.Approver, PairingSlot.Challenge, text);

        public Task<PairingReceipt> ReceiveRevealAsync(CancellationToken cancellationToken = default) => box.ReceiveAsync(PairingSide.Approver, PairingSlot.Reveal, cancellationToken);

        public Task<PairingEnd?> SendAddedAsync(CancellationToken cancellationToken = default) => box.SendAsync(PairingSide.Approver, PairingSlot.Added, "added");

        public Task<PairingEnd?> SendChainAsync(string text, CancellationToken cancellationToken = default) => box.SendAsync(PairingSide.Approver, PairingSlot.Chain, text);

        public async Task<PairingEnd?> WaitForConfirmAsync(CancellationToken cancellationToken = default)
        {
            while (!box.Confirmed && box.EndFor(PairingSide.Approver) is null)
            {
                await Task.Delay(5, cancellationToken).ConfigureAwait(false);
            }
            return box.Confirmed ? null : box.EndFor(PairingSide.Approver);
        }

        public Task<PairingEnd> EndAsync(PairingEndReason reason, CancellationToken cancellationToken = default)
        {
            if (box.Added && box.EndFor(PairingSide.Approver) is null)
            {
                throw new PairingTransportException("PairingAlreadyAdded", "No approver end after Added.");
            }
            return Task.FromResult(box.RecordEnd(reason, PairingSide.Approver));
        }
    }

    private sealed class RequesterSide(InMemoryPairingMailbox box) : IJoinTransport
    {
        public PairingEnd? Ended => box.EndFor(PairingSide.Requester);

        public Task<PairingReceipt> ReceiveInviteAsync(CancellationToken cancellationToken = default)
        {
            box.Check("invite");
            return box.ReceiveAsync(PairingSide.Requester, PairingSlot.Invite, cancellationToken);
        }

        public Task<PairingEnd?> SendCommitmentAsync(string text, CancellationToken cancellationToken = default)
        {
            box.Check("commitment");
            return box.SendAsync(PairingSide.Requester, PairingSlot.Commitment, text);
        }

        public Task<PairingReceipt> ReceiveChallengeAsync(CancellationToken cancellationToken = default)
        {
            box.Check("challenge");
            return box.ReceiveAsync(PairingSide.Requester, PairingSlot.Challenge, cancellationToken);
        }

        public Task<PairingEnd?> SendRevealAsync(string text, CancellationToken cancellationToken = default)
        {
            box.Check("reveal");
            box.RevealPosts++;
            return box.SendAsync(PairingSide.Requester, PairingSlot.Reveal, text);
        }

        public Task<PairingReceipt> ReceiveChainAsync(CancellationToken cancellationToken = default)
        {
            box.Check("chain");
            return box.ReceiveAsync(PairingSide.Requester, PairingSlot.Chain, cancellationToken);
        }

        public async Task<PairingEnd?> ConfirmAsync(CancellationToken cancellationToken = default)
        {
            box.Check("confirm");
            PairingReceipt added = await box.ReceiveAsync(PairingSide.Requester, PairingSlot.Added, cancellationToken).ConfigureAwait(false);
            if (added.End is not null)
            {
                return added.End;
            }
            lock (box._gate)
            {
                if (box._denied)
                {
                    return new PairingEnd(PairingEndReason.Denied, PairingSide.Link, false, true);
                }
            }
            PairingEnd? end = box.EndFor(PairingSide.Requester);
            if (end is not null)
            {
                return end;
            }
            box.Confirmed = true;
            return null;
        }

        public Task<PairingEnd> EndAsync(PairingEndReason reason, CancellationToken cancellationToken = default)
        {
            box.Check("end");
            return Task.FromResult(box.RecordEnd(reason, PairingSide.Requester));
        }
    }
}
