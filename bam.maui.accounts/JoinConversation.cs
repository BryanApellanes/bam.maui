using Bam.Encryption.DeviceKeys;
using Bam.Protocol.Accounts;

namespace Bam.Maui.Accounts;

/// <summary>What the new device's screen shows while it joins: the account's short name and, once there is one, the code.</summary>
/// <param name="AccountName">The account's short name (<see cref="AccountShortName"/>); the person checks it matches the other device's.</param>
/// <param name="Code">The code to compare with the one typed on the other device, once the reveal is ready; null before.</param>
public sealed record JoinShown(string AccountName, string? Code);

/// <summary>How long a <see cref="JoinConversation"/> waits, and how often it re-sends.</summary>
public sealed class JoinConversationOptions
{
    /// <summary>
    /// The longest any one wait or send may take, re-sends included: the pairing window by default (bam.maui#117). A wait
    /// that reaches it answers as an unreachable server would, so the screen gets a step instead of waiting for ever.
    /// </summary>
    public TimeSpan WaitLimit { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>How long to wait before sending the same text again after the server couldn't be reached or asked it to slow down.</summary>
    public TimeSpan RetryInterval { get; set; } = TimeSpan.FromSeconds(3);
}

/// <summary>Where a <see cref="JoinConversation"/> stopped, and what the screen asks next.</summary>
public abstract record JoinStep
{
    private JoinStep()
    {
    }

    /// <summary>
    /// The chain arrived and lists this device. Ask "Does your other device say it added this one, to the account named
    /// <see cref="AccountName"/>?" and pass the answer to <see cref="JoinConversation.ConfirmAsync"/>.
    /// </summary>
    /// <param name="AccountName">The account's short name.</param>
    /// <param name="Code">The code this device showed.</param>
    public sealed record Ready(string AccountName, string Code) : JoinStep;

    /// <summary>The person said "yes", the profile is saved and the other device was told. The device is set up.</summary>
    /// <param name="Profile">The saved profile.</param>
    public sealed record Finished(AccountProfile Profile) : JoinStep;

    /// <summary>
    /// The profile is saved, but the server can no longer take this device's confirmation (the link was denied or has
    /// ended). The device is on the account; the passkey that would have come with it won't, so add one with a new link.
    /// </summary>
    /// <param name="Profile">The saved profile.</param>
    /// <param name="End">What the server said.</param>
    public sealed record FinishedWithoutPasskey(AccountProfile Profile, PairingEnd End) : JoinStep;

    /// <summary>
    /// The profile is saved, but the confirmation couldn't be sent yet. <see cref="JoinConversation.ResumeAsync"/> (or
    /// <see cref="JoinConversation.ConfirmAsync"/> on the same conversation) sends it.
    /// </summary>
    /// <param name="Profile">The saved profile.</param>
    /// <param name="Reason">Why it couldn't be sent.</param>
    public sealed record ConfirmOwed(AccountProfile Profile, string Reason) : JoinStep;

    /// <summary>
    /// The keys are kept, and the person decides whether to delete them. Pass "delete" to
    /// <see cref="JoinConversation.DeleteKeysAsync"/>; backing out keeps the keys and the stored join.
    /// </summary>
    /// <param name="AccountName">The account's short name.</param>
    /// <param name="AfterNo">
    /// True after the person said "no": ask "Delete this device's keys? Do this only if your other device didn't add it."
    /// False after an end that may have come after the other device added this one: ask "Your other device may still
    /// have added this one. Delete this device's keys? Do this only if your other device says it didn't."
    /// </param>
    /// <param name="End">The end that led here, when there was one.</param>
    public sealed record AskDelete(string AccountName, bool AfterNo, PairingEnd? End) : JoinStep;

    /// <summary>The pairing ended.</summary>
    /// <param name="End">How it ended.</param>
    /// <param name="KeysDeleted">Whether this device's new keys were deleted.</param>
    public sealed record Ended(PairingEnd End, bool KeysDeleted) : JoinStep;

    /// <summary>The join can't go on: a message that isn't what it should be, an invite that can't be used, or keys that couldn't be made.</summary>
    /// <param name="Reason">Why, for the person.</param>
    /// <param name="KeysDeleted">Whether this device's new keys were deleted (none were made, or they were safe to delete).</param>
    public sealed record Failed(string Reason, bool KeysDeleted) : JoinStep;

    /// <summary>
    /// The other side couldn't be reached, or answered something that isn't a pairing state (signed out, rate limited,
    /// a link it doesn't know). Nothing was ended, and nothing kept was deleted; try <see cref="JoinConversation.ResumeAsync"/> later.
    /// </summary>
    /// <param name="Reason">Why.</param>
    /// <param name="KeysDeleted">
    /// True only before the reveal was stored, when the keys can't be on any chain yet: nothing is left to resume, so start
    /// a new join with a new conversation.
    /// </param>
    public sealed record Unavailable(string Reason, bool KeysDeleted) : JoinStep;
}

/// <summary>
/// The new device's side of a pairing (bam.maui#157), over an <see cref="IJoinTransport"/>: a relay mailbox or text
/// typed face to face. It drives <see cref="DevicePairing"/>'s steps, stores the join before it posts the reveal so a
/// restart can resume it, asks the person before it saves, and deletes the new keys only under the design's two rules:
/// <list type="number">
/// <item>Once the other device may have added this one (it said so, or a verified chain lists this device), no end from
/// any source deletes the keys; only the person's explicit "no" can.</item>
/// <item>Before that, only an end from the other device, or the person's confirmed "no", deletes them. A deny, a lock, an
/// expiry or a cancel after the reveal can land after the other device signed, so the person is asked instead.</item>
/// </list>
/// Before the reveal is stored, the keys can't be on any chain, and any end, cancel or failure deletes them.
/// One conversation runs one join; calls are serialized.
/// </summary>
public sealed class JoinConversation
{
    /// <summary>The account server's code for a confirmation on a link the existing device denied: final, never retried.</summary>
    public const string LinkDeniedCode = "DeviceLinkDenied";

    /// <summary>The account server's code for a confirmation after the pairing window and its grace: final, never retried.</summary>
    public const string WindowClosedCode = "PairingWindowClosed";

    private readonly DevicePairing _pairing;
    private readonly IJoinTransport _transport;
    private readonly IPendingJoinStore _joins;
    private readonly IProfileVault _vault;
    private readonly RelayPairingLink? _link;
    private readonly TimeProvider _time;
    private readonly JoinConversationOptions _options;
    private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);

    private PendingJoin? _pending;
    private PendingJoinRecord? _record;
    private AccountProfile? _joined;
    private JoinStep? _step;
    private bool _keysDeleted;
    private CancellationTokenSource? _running;

    /// <summary>Makes the conversation.</summary>
    /// <param name="pairing">The pairing steps.</param>
    /// <param name="transport">The carrier: a relay mailbox for <paramref name="link"/>, or text typed face to face.</param>
    /// <param name="joins">Where unfinished joins are kept across restarts.</param>
    /// <param name="vault">Where the profile is saved on "yes".</param>
    /// <param name="link">The relay link, kept in the stored join so a restart can reach the mailbox again; null face to face.</param>
    /// <param name="time">The clock; the system clock by default.</param>
    /// <param name="options">How long to wait and how often to re-send; the defaults when null.</param>
    public JoinConversation(DevicePairing pairing, IJoinTransport transport, IPendingJoinStore joins, IProfileVault vault, RelayPairingLink? link = null, TimeProvider? time = null,
        JoinConversationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(pairing);
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(joins);
        ArgumentNullException.ThrowIfNull(vault);
        _pairing = pairing;
        _transport = transport;
        _joins = joins;
        _vault = vault;
        _link = link;
        _time = time ?? TimeProvider.System;
        _options = options ?? new JoinConversationOptions();
        if (_options.WaitLimit <= TimeSpan.Zero || _options.RetryInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "The wait limit and the retry interval must be positive.");
        }
    }

    /// <summary>The stored join this conversation runs, once the reveal is ready; null before.</summary>
    public PendingJoinRecord? Record => _record;

    /// <summary>Joins from the start: waits for the invite, makes the keys, answers the challenge, stores the join, posts the reveal and waits for the chain.</summary>
    /// <param name="kind">What kind of device this is.</param>
    /// <param name="promptReason">The reason shown in the prompt for the new keys.</param>
    /// <param name="shown">Told the account's name as soon as the invite is read, and the code once the reveal is ready.</param>
    /// <param name="cancellationToken">
    /// Stops waiting. Before the code is shown the new keys can't be on any chain, so they are deleted and the other device
    /// is told; after it, nothing kept is deleted.
    /// </param>
    /// <returns>Where it stopped.</returns>
    public Task<JoinStep> RunAsync(DeviceKind kind, string? promptReason = null, IProgress<JoinShown>? shown = null, CancellationToken cancellationToken = default)
        => SerializedAsync(token => RunCoreAsync(kind, promptReason, shown, token), cancellationToken);

    /// <summary>
    /// Resumes a stored join after a restart: a profile already saved for it means the person said "yes", and only the
    /// confirmation is sent; otherwise it posts the same reveal again and waits for the chain.
    /// </summary>
    /// <param name="record">The stored join, from <see cref="IPendingJoinStore.ListAsync"/>. The transport must be for its link (<see cref="PendingJoinRecord.Link"/>), or text face to face.</param>
    /// <param name="shown">Told the account's name and the code again.</param>
    /// <param name="cancellationToken">Stops waiting. Nothing kept is deleted when it fires.</param>
    /// <returns>Where it stopped.</returns>
    public Task<JoinStep> ResumeAsync(PendingJoinRecord record, IProgress<JoinShown>? shown = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        return SerializedAsync(token => ResumeCoreAsync(record, shown, token), cancellationToken);
    }

    /// <summary>
    /// The person's answer to "Does your other device say it added this one?", once a chain listing this device arrived.
    /// "Yes" is final: it saves the profile, then marks the stored join, then sends the confirmation (after a "yes", this
    /// only sends the confirmation again). "No" asks once more before anything is deleted.
    /// </summary>
    /// <param name="yes">The answer.</param>
    /// <param name="cancellationToken">Stops waiting for the confirmation; the profile is already saved by then.</param>
    /// <returns>Where it stopped.</returns>
    public Task<JoinStep> ConfirmAsync(bool yes, CancellationToken cancellationToken = default) => SerializedAsync(token => ConfirmCoreAsync(yes, token), cancellationToken);

    /// <summary>
    /// The person's second answer, after <see cref="JoinStep.AskDelete"/>: deletes this device's new keys and the stored
    /// join. After a "no" it also tells the other device (<see cref="PairingEndReason.NotAdded"/>). Refused once the
    /// person said "yes".
    /// </summary>
    /// <param name="cancellationToken">Stops waiting for the end to be sent; the keys are deleted first.</param>
    /// <returns>Where it stopped.</returns>
    public Task<JoinStep> DeleteKeysAsync(CancellationToken cancellationToken = default) => SerializedAsync(DeleteKeysCoreAsync, cancellationToken);

    /// <summary>
    /// The person cancels. Before the reveal is stored it ends the pairing and deletes the new keys. After it, the other
    /// device may already have signed, so it ends the pairing, keeps the keys and asks (<see cref="JoinStep.AskDelete"/>).
    /// Once the chain listed this device, or the person said "yes", it changes nothing. A call still waiting (for the
    /// chain, say) stops first and answers <see cref="JoinStep.Unavailable"/>.
    /// </summary>
    /// <param name="cancellationToken">Stops waiting for the end to be sent.</param>
    /// <returns>Where it stopped.</returns>
    public Task<JoinStep> CancelAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            Volatile.Read(ref _running)?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The running call has just finished.
        }
        return SerializedAsync(CancelCoreAsync, cancellationToken);
    }

    /// <summary>
    /// The chain the other device showed as text, when the relay couldn't carry it (bam.maui#117). A wait still running
    /// stops first. A chain that lists this device leads to <see cref="JoinStep.Ready"/>, and the confirmation still goes
    /// over this conversation's transport; any other text changes nothing (<see cref="JoinStep.Failed"/>).
    /// </summary>
    /// <param name="text">The chain message text.</param>
    /// <param name="cancellationToken">Unused while reading; kept for the call's shape.</param>
    /// <returns>Where it stopped.</returns>
    public Task<JoinStep> UseChainTextAsync(string text, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (Volatile.Read(ref _record) is null || _keysDeleted)
        {
            // No code has been shown, so the other device can't have a chain for this join yet: leave the running call be.
            return Task.FromResult<JoinStep>(new JoinStep.Failed("There's no chain to take yet: wait for the code, then compare it on the other device.", false));
        }
        try
        {
            Volatile.Read(ref _running)?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The running call has just finished.
        }
        return SerializedAsync(_ => UseChainTextCoreAsync(text), cancellationToken);
    }

    private async Task<JoinStep> SerializedAsync(Func<CancellationToken, Task<JoinStep>> action, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        using CancellationTokenSource running = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Volatile.Write(ref _running, running);
        try
        {
            _step = await action(running.Token).ConfigureAwait(false);
            return _step;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Stopped by CancelAsync, which runs next.
            _step = new JoinStep.Unavailable("Stopped.", _keysDeleted);
            return _step;
        }
        finally
        {
            Volatile.Write(ref _running, null);
            _gate.Release();
        }
    }

    private async Task<JoinStep> RunCoreAsync(DeviceKind kind, string? promptReason, IProgress<JoinShown>? shown, CancellationToken cancellationToken)
    {
        if (_pending is not null || _record is not null)
        {
            throw new InvalidOperationException("This conversation has already started a join.");
        }
        PairingReceipt inviteReceipt;
        try
        {
            inviteReceipt = await WaitAsync(_transport.ReceiveInviteAsync, cancellationToken).ConfigureAwait(false);
        }
        catch (PairingTransportException ex)
        {
            return new JoinStep.Unavailable(ex.Message, false);
        }
        if (inviteReceipt.End is not null)
        {
            return new JoinStep.Ended(inviteReceipt.End, false);
        }
        if (!DeviceInvite.TryParse(inviteReceipt.Text, out DeviceInvite? invite) || invite is null)
        {
            return await RefuseAsync("That isn't an invite from the other device.", PairingEndReason.Cancelled, cancellationToken).ConfigureAwait(false);
        }
        string accountName = AccountShortName.Format(invite.AccountId);
        shown?.Report(new JoinShown(accountName, null));

        JoinStart start = await _pairing.JoinAsync(invite, kind, promptReason, cancellationToken).ConfigureAwait(false);
        if (start is not JoinStart.Started started)
        {
            (string reason, PairingEndReason end) = start switch
            {
                JoinStart.InviteRejected rejected => (rejected.Reason, PairingEndReason.Cancelled),
                JoinStart.Unsupported unsupported => (unsupported.Reason, PairingEndReason.KeysFailed),
                JoinStart.DeviceKeyFailed failed when failed.Error.Category == DeviceKeyErrorCategory.Cancelled => ("The prompt for the new keys was cancelled.", PairingEndReason.Cancelled),
                JoinStart.DeviceKeyFailed => ("This device's keys couldn't be made.", PairingEndReason.KeysFailed),
                _ => ("The join couldn't start.", PairingEndReason.KeysFailed)
            };
            return await RefuseAsync(reason, end, cancellationToken).ConfigureAwait(false);
        }
        _pending = started.Pending;

        // Until the reveal is stored, the other device can't have signed this device onto the chain: any end, cancel or
        // failure deletes the keys.
        try
        {
            PairingEnd? committed = await SendAsync(token => _transport.SendCommitmentAsync(started.Commitment.ToText(), token), cancellationToken).ConfigureAwait(false);
            if (committed is not null)
            {
                return new JoinStep.Ended(committed, await DeleteBeforeRevealAsync().ConfigureAwait(false));
            }
            PairingReceipt challengeReceipt = await WaitAsync(_transport.ReceiveChallengeAsync, cancellationToken).ConfigureAwait(false);
            if (challengeReceipt.End is not null)
            {
                return new JoinStep.Ended(challengeReceipt.End, await DeleteBeforeRevealAsync().ConfigureAwait(false));
            }
            if (!JoinChallenge.TryParse(challengeReceipt.Text, out JoinChallenge? challenge) || challenge is null)
            {
                return await RefuseBeforeRevealAsync("That isn't a challenge from the other device.", cancellationToken).ConfigureAwait(false);
            }
            JoinRevealing revealing = _pairing.Reveal(_pending, challenge);
            if (revealing is not JoinRevealing.Revealed revealed)
            {
                return await RefuseBeforeRevealAsync(((JoinRevealing.Rejected)revealing).Reason, cancellationToken).ConfigureAwait(false);
            }
            PendingJoinRecord record = PendingJoinRecord.For(PendingPairingIds.New(), _pending, _link, challenge, revealed.VerificationCode, _time.GetUtcNow());
            try
            {
                await _joins.SaveAsync(record).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                return await RefuseBeforeRevealAsync("This device couldn't store the join, so it stopped before sending its answer.", cancellationToken).ConfigureAwait(false);
            }
            _record = record;
        }
        catch (PairingTransportException ex)
        {
            // Re-sends and waits ran to the limit. Nothing was stored, so the keys go, and the other device is told if it
            // can be reached.
            bool deleted = await DeleteBeforeRevealAsync().ConfigureAwait(false);
            await EndQuietlyAsync(PairingEndReason.TimedOut, CancellationToken.None).ConfigureAwait(false);
            return new JoinStep.Unavailable(ex.Message + " The join stopped; start again.", deleted);
        }
        catch (OperationCanceledException)
        {
            // Stopped before the reveal was stored: no chain can hold the keys, so they go, and the other device is told.
            await DeleteBeforeRevealAsync().ConfigureAwait(false);
            await EndQuietlyAsync(PairingEndReason.Cancelled, CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        shown?.Report(new JoinShown(accountName, _record.Code));
        return await RevealAndWaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<JoinStep> ResumeCoreAsync(PendingJoinRecord record, IProgress<JoinShown>? shown, CancellationToken cancellationToken)
    {
        if (_record is not null && _record.Id != record.Id)
        {
            throw new InvalidOperationException("This conversation runs another join.");
        }
        PendingJoin? pending = record.ToPendingJoin();
        if (pending is null)
        {
            return new JoinStep.Failed("The stored join can't be read. It is kept; remove it from the list of unfinished joins.", false);
        }
        _pending = pending;
        if (_record is not null)
        {
            // The same join resumed on this conversation: never lose a mark it already holds.
            record = record with { SawAddedUtc = record.SawAddedUtc ?? _record.SawAddedUtc, SaidYesUtc = record.SaidYesUtc ?? _record.SaidYesUtc };
        }
        _record = record;
        string accountName = AccountShortName.Format(pending.Invite.AccountId);
        shown?.Report(new JoinShown(accountName, record.Code));

        // A saved profile that lists this device means the person said "yes" (the profile is saved before the mark).
        ProfileLoad load = await _vault.LoadAsync(pending.Invite.AccountId).ConfigureAwait(false);
        if (load is ProfileLoad.Found found && _pairing.CompleteJoin(pending, found.Profile.Chain) is JoinCompletion.Joined
            && found.Profile.DeviceKey == pending.DeviceKey)
        {
            _joined = found.Profile;
            if (_record.SaidYesUtc is null)
            {
                _record = _record with { SaidYesUtc = _time.GetUtcNow() };
                await SaveRecordQuietlyAsync().ConfigureAwait(false);
            }
            return await SendConfirmAsync(found.Profile, cancellationToken).ConfigureAwait(false);
        }
        if (load is ProfileLoad.Unavailable unavailable)
        {
            return new JoinStep.Unavailable(unavailable.Reason, false);
        }
        return await RevealAndWaitAsync(cancellationToken).ConfigureAwait(false);
    }

    // After the reveal is stored: post it (again, on a resume: the server takes the same text twice) and wait for the chain.
    private async Task<JoinStep> RevealAndWaitAsync(CancellationToken cancellationToken)
    {
        PendingJoin pending = _pending!;
        PendingJoinRecord record = _record!;
        try
        {
            PairingEnd? revealEnd = await SendAsync(token => _transport.SendRevealAsync(record.Reveal, token), cancellationToken).ConfigureAwait(false);
            if (revealEnd is not null)
            {
                return await EndedAfterRevealAsync(revealEnd).ConfigureAwait(false);
            }
            PairingReceipt chainReceipt = await WaitAsync(_transport.ReceiveChainAsync, cancellationToken).ConfigureAwait(false);
            if (chainReceipt.End is not null)
            {
                return await EndedAfterRevealAsync(chainReceipt.End).ConfigureAwait(false);
            }
            if (!ChainMessage.TryParse(chainReceipt.Text, out AccountKeyChain? chain) || chain is null || !await AcceptChainAsync(chain).ConfigureAwait(false))
            {
                return AskAfterBadChain();
            }
            return new JoinStep.Ready(AccountShortName.Format(pending.Invite.AccountId), record.Code);
        }
        catch (PairingTransportException ex)
        {
            return new JoinStep.Unavailable(ex.Message, false);
        }
    }

    // Keeps a chain that verifies, is this account's and lists this device, and marks the stored join as added.
    private async Task<bool> AcceptChainAsync(AccountKeyChain chain)
    {
        if (_pairing.CompleteJoin(_pending!, chain) is not JoinCompletion.Joined joined)
        {
            return false;
        }
        _joined = joined.Profile;
        await MarkSawAddedAsync().ConfigureAwait(false);
        return true;
    }

    private async Task<JoinStep> UseChainTextCoreAsync(string text)
    {
        if (_pending is null || _record is null || _keysDeleted)
        {
            throw new InvalidOperationException("There is no stored join to finish.");
        }
        if (_record.SaidYesUtc is not null && _joined is not null)
        {
            return new JoinStep.ConfirmOwed(_joined, "The confirmation hasn't been sent yet.");
        }
        if (!ChainMessage.TryParse(text, out AccountKeyChain? chain) || chain is null || !await AcceptChainAsync(chain).ConfigureAwait(false))
        {
            // Typed or scanned text that isn't the chain for this join changes nothing.
            return new JoinStep.Failed("That isn't the account's chain listing this device. Check the text on the other device.", false);
        }
        return new JoinStep.Ready(AccountShortName.Format(_pending.Invite.AccountId), _record.Code);
    }

    private async Task<JoinStep> ConfirmCoreAsync(bool yes, CancellationToken cancellationToken)
    {
        if (_joined is null || _record is null || _keysDeleted)
        {
            throw new InvalidOperationException("There is no added device to confirm; wait for the chain first.");
        }
        if (_record.SaidYesUtc is not null)
        {
            // Already "yes": the confirmation is owed. Save the profile again first if the vault no longer holds it whole
            // (a lost chain file, say), so "finished" always means a saved profile.
            if (!await HoldsProfileAsync().ConfigureAwait(false))
            {
                try
                {
                    await _vault.SaveAsync(_joined).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
                {
                    return new JoinStep.Unavailable("The profile couldn't be saved. Try again.", false);
                }
            }
            return await SendConfirmAsync(_joined, cancellationToken).ConfigureAwait(false);
        }
        if (!yes)
        {
            return new JoinStep.AskDelete(AccountShortName.Format(_joined.AccountId), true, null);
        }
        // The profile, then the mark: a stop between them leaves a saved profile, which a resume reads as "yes".
        try
        {
            await _vault.SaveAsync(_joined).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            // Nothing is marked, so the question stands; ask it again.
            return new JoinStep.Unavailable("The profile couldn't be saved, so nothing changed. Try again.", false);
        }
        _record = _record with { SaidYesUtc = _time.GetUtcNow() };
        await SaveRecordQuietlyAsync().ConfigureAwait(false);
        return await SendConfirmAsync(_joined, cancellationToken).ConfigureAwait(false);
    }

    private async Task<JoinStep> SendConfirmAsync(AccountProfile profile, CancellationToken cancellationToken)
    {
        PairingEnd? refused;
        try
        {
            refused = await WaitAsync(_transport.ConfirmAsync, cancellationToken).ConfigureAwait(false);
        }
        catch (PairingTransportException ex) when (ex.Code is LinkDeniedCode or WindowClosedCode)
        {
            // Refused for good: the existing device denied the link after adding this one, or the window and its grace
            // have passed. The device stays added; nothing is left to send.
            await RemoveRecordQuietlyAsync().ConfigureAwait(false);
            PairingEndReason reason = ex.Code == LinkDeniedCode ? PairingEndReason.Denied : PairingEndReason.Expired;
            return new JoinStep.FinishedWithoutPasskey(profile, new PairingEnd(reason, PairingSide.Link, false, true));
        }
        catch (PairingTransportException ex)
        {
            // Unreachable, rate limited or anything else: the record stays, marked "yes", so the confirmation is sent again.
            return new JoinStep.ConfirmOwed(profile, ex.Message);
        }
        // Accepted, or refused for good (denied, or the window and grace have passed): either way nothing is left to send.
        await RemoveRecordQuietlyAsync().ConfigureAwait(false);
        return refused is null ? new JoinStep.Finished(profile) : new JoinStep.FinishedWithoutPasskey(profile, refused);
    }

    private async Task<JoinStep> DeleteKeysCoreAsync(CancellationToken cancellationToken)
    {
        if (_step is not JoinStep.AskDelete ask || _pending is null)
        {
            throw new InvalidOperationException("Deleting the keys is only offered after the person was asked.");
        }
        if (_record?.SaidYesUtc is not null || (!ask.AfterNo && _record?.SawAddedUtc is not null))
        {
            throw new InvalidOperationException("This device is known to have been added; its keys are kept.");
        }
        // After an end that may have come after the other device signed, a saved profile that lists this device keeps
        // the keys. After the person's "no", their answer stands.
        AccountKeyChain? latest = null;
        if (!ask.AfterNo)
        {
            ChainCheck check = await LatestChainAsync().ConfigureAwait(false);
            if (!check.Checked)
            {
                return new JoinStep.Failed("This device couldn't check its saved profiles, so its keys are kept. Try again.", false);
            }
            latest = check.Chain;
        }
        bool deleted = await _pairing.CancelJoinAsync(_pending, latest).ConfigureAwait(false);
        _keysDeleted = deleted;
        if (!deleted)
        {
            return new JoinStep.Failed("A saved profile already lists this device, so its keys are kept.", false);
        }
        await RemoveRecordQuietlyAsync().ConfigureAwait(false);
        PairingEnd end = ask.End ?? new PairingEnd(PairingEndReason.NotAdded, PairingSide.Requester, true, false);
        if (ask.AfterNo)
        {
            try
            {
                end = await WaitAsync(token => _transport.EndAsync(PairingEndReason.NotAdded, token), cancellationToken).ConfigureAwait(false);
            }
            catch (PairingTransportException)
            {
                // The keys are gone, which is what the person asked for; the other device sees the link end later.
            }
        }
        return new JoinStep.Ended(end, true);
    }

    private async Task<JoinStep> CancelCoreAsync(CancellationToken cancellationToken)
    {
        if (_step is JoinStep.Finished or JoinStep.FinishedWithoutPasskey)
        {
            return _step;
        }
        if (_keysDeleted)
        {
            // The keys are gone (a delete may have been stopped while it told the other device): say so, and make sure an
            // end is sent.
            PairingEnd gone = await EndQuietlyAsync(_record?.SawAddedUtc is null ? PairingEndReason.Cancelled : PairingEndReason.NotAdded, cancellationToken).ConfigureAwait(false);
            return new JoinStep.Ended(gone, true);
        }
        if (_record?.SaidYesUtc is not null || _record?.SawAddedUtc is not null)
        {
            // This device knows it was added: a cancel sends no end and changes nothing. It goes back to where it was.
            if (_joined is not null && _record.SaidYesUtc is not null)
            {
                return new JoinStep.ConfirmOwed(_joined, "The confirmation hasn't been sent yet.");
            }
            if (_joined is not null)
            {
                return new JoinStep.Ready(AccountShortName.Format(_joined.AccountId), _record.Code);
            }
            return new JoinStep.Unavailable("This device was added, so nothing was ended. Resume to read the chain.", false);
        }
        if (_pending is null)
        {
            PairingEnd before = await EndQuietlyAsync(PairingEndReason.Cancelled, cancellationToken).ConfigureAwait(false);
            return new JoinStep.Ended(before, false);
        }
        PairingEnd end = await EndQuietlyAsync(PairingEndReason.Cancelled, cancellationToken).ConfigureAwait(false);
        if (_record is null)
        {
            return new JoinStep.Ended(end, await DeleteBeforeRevealAsync().ConfigureAwait(false));
        }
        if (end.AfterAdded || _record.SawAddedUtc is not null)
        {
            await MarkSawAddedAsync().ConfigureAwait(false);
            return new JoinStep.Ended(end, false);
        }
        if (end.EndedBy == PairingSide.Approver && !end.BySelf)
        {
            // The other device had already ended it, before it could sign.
            return await DeleteAfterApproverEndAsync(end).ConfigureAwait(false);
        }
        return new JoinStep.AskDelete(AccountShortName.Format(_pending.Invite.AccountId), false, end);
    }

    // An end after the reveal was stored. The other device's own end (it can't send one after signing) deletes the keys;
    // an end after it added this device never does; anything else is asked.
    private async Task<JoinStep> EndedAfterRevealAsync(PairingEnd end)
    {
        if (end.AfterAdded || _record!.SawAddedUtc is not null)
        {
            await MarkSawAddedAsync().ConfigureAwait(false);
            return new JoinStep.Ended(end, false);
        }
        if (end.EndedBy == PairingSide.Approver)
        {
            return await DeleteAfterApproverEndAsync(end).ConfigureAwait(false);
        }
        return new JoinStep.AskDelete(AccountShortName.Format(_pending!.Invite.AccountId), false, end);
    }

    private async Task<JoinStep> DeleteAfterApproverEndAsync(PairingEnd end)
    {
        ChainCheck check = await LatestChainAsync().ConfigureAwait(false);
        if (!check.Checked)
        {
            // The saved profile couldn't be read: keep the keys and ask instead.
            return new JoinStep.AskDelete(AccountShortName.Format(_pending!.Invite.AccountId), false, end);
        }
        bool deleted = await _pairing.CancelJoinAsync(_pending!, check.Chain).ConfigureAwait(false);
        _keysDeleted = deleted;
        if (deleted)
        {
            await RemoveRecordQuietlyAsync().ConfigureAwait(false);
        }
        return new JoinStep.Ended(end, deleted);
    }

    // A chain that doesn't verify, is another account's, or doesn't list this device: the real other device may still
    // have signed, so the keys are kept and the person is asked.
    private JoinStep AskAfterBadChain() => _record!.SawAddedUtc is not null
        ? new JoinStep.Failed("The chain that arrived can't be used. This device was added before, so its keys are kept; ask the other device to send the chain again.", false)
        : new JoinStep.AskDelete(AccountShortName.Format(_pending!.Invite.AccountId), false, null);

    private async Task<JoinStep> RefuseAsync(string reason, PairingEndReason end, CancellationToken cancellationToken)
    {
        await EndQuietlyAsync(end, cancellationToken).ConfigureAwait(false);
        return new JoinStep.Failed(reason, true);
    }

    private async Task<JoinStep> RefuseBeforeRevealAsync(string reason, CancellationToken cancellationToken)
    {
        await EndQuietlyAsync(PairingEndReason.Cancelled, cancellationToken).ConfigureAwait(false);
        return new JoinStep.Failed(reason, await DeleteBeforeRevealAsync().ConfigureAwait(false));
    }

    private async Task<bool> DeleteBeforeRevealAsync()
    {
        if (_keysDeleted || _pending is null || _record is not null)
        {
            return _keysDeleted || _pending is null;
        }
        _keysDeleted = await _pairing.CancelJoinAsync(_pending).ConfigureAwait(false);
        return _keysDeleted;
    }

    private async Task<PairingEnd> EndQuietlyAsync(PairingEndReason reason, CancellationToken cancellationToken)
    {
        try
        {
            return await WaitAsync(token => _transport.EndAsync(reason, token), cancellationToken).ConfigureAwait(false);
        }
        catch (PairingTransportException)
        {
            return _transport.Ended ?? new PairingEnd(reason, PairingSide.Requester, true, false);
        }
    }

    // The latest chain this device holds for the account: a saved profile's, else the one received. Not checked when the
    // saved profile exists but can't be read, since it may list this device.
    private async Task<ChainCheck> LatestChainAsync()
    {
        ProfileLoad load = await _vault.LoadAsync(_pending!.Invite.AccountId).ConfigureAwait(false);
        return load switch
        {
            ProfileLoad.Found found => new ChainCheck(true, found.Profile.Chain),
            ProfileLoad.NotFound => new ChainCheck(true, _joined?.Chain),
            _ => new ChainCheck(false, null),
        };
    }

    private sealed record ChainCheck(bool Checked, AccountKeyChain? Chain);

    // Whether the vault holds this join's profile, with a chain that lists this device under its own keys.
    private async Task<bool> HoldsProfileAsync()
    {
        ProfileLoad load = await _vault.LoadAsync(_pending!.Invite.AccountId).ConfigureAwait(false);
        return load is ProfileLoad.Found found && found.Profile.DeviceKey == _pending.DeviceKey
            && _pairing.CompleteJoin(_pending, found.Profile.Chain) is JoinCompletion.Joined;
    }

    // Runs one wait, bounded by the wait limit. Reaching the limit answers as an unreachable server would, so each caller
    // turns it into a step under the same rules.
    private async Task<T> WaitAsync<T>(Func<CancellationToken, Task<T>> wait, CancellationToken cancellationToken)
    {
        using CancellationTokenSource deadline = new CancellationTokenSource(_options.WaitLimit, _time);
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        try
        {
            return await wait(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new PairingTransportException(RelayPairingTransport.Unreachable, "The other side didn't answer in time.");
        }
    }

    // Sends one message, re-sending the same text after an unreachable or rate-limited answer (the server takes the same
    // text twice), until the wait limit.
    private Task<PairingEnd?> SendAsync(Func<CancellationToken, Task<PairingEnd?>> send, CancellationToken cancellationToken)
        => WaitAsync(async token =>
        {
            while (true)
            {
                try
                {
                    return await send(token).ConfigureAwait(false);
                }
                catch (PairingTransportException ex) when (ex.Code is RelayPairingTransport.Unreachable or RelayPairingTransport.RateLimited)
                {
                    await Task.Delay(_options.RetryInterval, _time, token).ConfigureAwait(false);
                }
            }
        }, cancellationToken);

    private async Task MarkSawAddedAsync()
    {
        if (_record is not null && _record.SawAddedUtc is null)
        {
            _record = _record with { SawAddedUtc = _time.GetUtcNow() };
            await SaveRecordQuietlyAsync().ConfigureAwait(false);
        }
    }

    private async Task SaveRecordQuietlyAsync()
    {
        try
        {
            await _joins.SaveAsync(_record!).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            // The marks only ever keep keys; a mark that wasn't stored is found again from the saved profile or the chain.
        }
    }

    private async Task RemoveRecordQuietlyAsync()
    {
        if (_record is null)
        {
            return;
        }
        try
        {
            await _joins.RemoveAsync(_record!.Id).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            // A record left behind resumes into the same answer.
        }
    }
}
