using Bam.DependencyInjection;
using Bam.Encryption.DeviceKeys;
using Bam.Maui.Accounts;
using Bam.Maui.Tests.TestClasses;
using Bam.Protocol.Accounts;
using Bam.Test;

namespace Bam.Maui.Tests.Unit;

/// <summary>
/// The new device's side of a pairing (bam.maui#157 part 2): <see cref="JoinConversation"/> over an in-memory mailbox
/// that behaves as the relay does, with the existing device's steps run through the real <see cref="DevicePairing"/>.
/// Covers the design's rules for who may delete the new keys, the final "yes", and resuming after a restart.
/// </summary>
[UnitTestMenu("JoinConversation Should", Selector = "jconv")]
public class JoinConversationShould : UnitTestMenuContainer
{
    public JoinConversationShould(ServiceRegistry serviceRegistry) : base(serviceRegistry) { }

    [UnitTest]
    public void FinishAJoinOverTheRelay()
    {
        When.A<JoinConversationShould>("joins, compares the code, says yes and confirms", () => this, _ =>
        {
            using Devices devices = new Devices();
            Joiner joiner = devices.Joiner();
            Shown shown = new Shown();
            Task<JoinStep> join = joiner.Conversation.RunAsync(DeviceKind.Phone, "Join the account", shown);
            Approved approved = devices.ApproveAsync(shown, ApproveUntil.Chain).GetAwaiter().GetResult();
            JoinStep ready = join.GetAwaiter().GetResult();
            int storedWhileReady = joiner.Joins.ListAsync().GetAwaiter().GetResult().Count;
            JoinStep finished = joiner.Conversation.ConfirmAsync(true).GetAwaiter().GetResult();
            ProfileLoad saved = joiner.Vault.LoadAsync(devices.Origin.AccountId).GetAwaiter().GetResult();
            return new FinishOutcome(shown.All, approved.Added, ready, storedWhileReady, finished, saved, joiner.Joins.ListAsync().GetAwaiter().GetResult().Count,
                devices.Box.Confirmed, AccountShortName.Format(devices.Origin.AccountId));
        })
        .TheTest
        .ShouldPass<FinishOutcome>((because, outcome) =>
        {
            because.ItsTrue("the account's name is shown before the code, then with it", outcome.Shown.Count == 2 && outcome.Shown[0].Code is null
                && outcome.Shown.All(shown => shown.AccountName == outcome.AccountName) && outcome.Shown[1].Code is not null);
            because.ItsTrue("the other device accepted the code this device showed", outcome.Added);
            because.ItsTrue("the chain listing this device makes it ask: " + outcome.Ready, outcome.Ready is JoinStep.Ready ready && ready.AccountName == outcome.AccountName);
            because.ItsTrue("the join is stored while it waits for the answer", outcome.StoredWhileReady == 1);
            because.ItsTrue("yes saves the profile and confirms: " + outcome.Finished, outcome.Finished is JoinStep.Finished && outcome.Saved is ProfileLoad.Found && outcome.Confirmed);
            because.ItsTrue("and the stored join is cleared", outcome.StoredAfter == 0);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void DeleteTheKeysOnlyWhenNoChainCanHoldThem()
    {
        When.A<JoinConversationShould>("ends before the reveal, fails to reach the server, and is ended by the other device after the reveal", () => this, _ =>
        {
            using Devices beforeReveal = new Devices();
            Joiner early = beforeReveal.Joiner();
            Task<JoinStep> earlyJoin = early.Conversation.RunAsync(DeviceKind.Phone);
            beforeReveal.ApproveAsync(new Shown(), ApproveUntil.Commitment).GetAwaiter().GetResult();
            beforeReveal.Box.Approver.EndAsync(PairingEndReason.Refused).GetAwaiter().GetResult();
            JoinStep endedEarly = earlyJoin.GetAwaiter().GetResult();
            bool earlyKeysLeft = beforeReveal.AnyKeys(early);

            using Devices unreachable = new Devices();
            unreachable.Box.Fail = step => step == "challenge";
            Joiner offline = unreachable.Joiner();
            Task<JoinStep> offlineJoin = offline.Conversation.RunAsync(DeviceKind.Phone);
            unreachable.ApproveAsync(new Shown(), ApproveUntil.Commitment).GetAwaiter().GetResult();
            JoinStep unavailable = offlineJoin.GetAwaiter().GetResult();

            using Devices wrongCodes = new Devices();
            Joiner refused = wrongCodes.Joiner();
            Task<JoinStep> refusedJoin = refused.Conversation.RunAsync(DeviceKind.Phone);
            wrongCodes.ApproveAsync(new Shown(), ApproveUntil.Reveal).GetAwaiter().GetResult();
            wrongCodes.Box.Approver.EndAsync(PairingEndReason.WrongCodes).GetAwaiter().GetResult();
            JoinStep endedByApprover = refusedJoin.GetAwaiter().GetResult();
            return new DeleteOutcome(endedEarly, earlyKeysLeft, early.Joins.ListAsync().GetAwaiter().GetResult().Count, unavailable, unreachable.AnyKeys(offline),
                endedByApprover, wrongCodes.AnyKeys(refused), refused.Joins.ListAsync().GetAwaiter().GetResult().Count);
        })
        .TheTest
        .ShouldPass<DeleteOutcome>((because, outcome) =>
        {
            because.ItsTrue("an end before the reveal deletes the keys: " + outcome.EndedEarly, outcome.EndedEarly is JoinStep.Ended { KeysDeleted: true } && !outcome.EarlyKeysLeft && outcome.EarlyStored == 0);
            because.ItsTrue("an unreachable server before the reveal deletes them too, since no chain can hold them: " + outcome.Unavailable,
                outcome.Unavailable is JoinStep.Unavailable { KeysDeleted: true } && !outcome.OfflineKeysLeft);
            because.ItsTrue("the other device's end after the reveal deletes them, since it can't end after signing: " + outcome.EndedByApprover,
                outcome.EndedByApprover is JoinStep.Ended { KeysDeleted: true } && !outcome.RefusedKeysLeft && outcome.RefusedStored == 0);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void AskBeforeDeletingWhenTheOtherDeviceMayHaveSigned()
    {
        When.A<JoinConversationShould>("is denied after the reveal, and cancelled after the reveal, then deletes on the second answer", () => this, _ =>
        {
            using Devices denied = new Devices();
            Joiner joiner = denied.Joiner();
            Task<JoinStep> join = joiner.Conversation.RunAsync(DeviceKind.Phone);
            denied.ApproveAsync(new Shown(), ApproveUntil.Reveal).GetAwaiter().GetResult();
            denied.Box.EndLink(PairingEndReason.Denied);
            JoinStep asked = join.GetAwaiter().GetResult();
            bool keptWhileAsking = denied.HasKeys(joiner);
            int storedWhileAsking = joiner.Joins.ListAsync().GetAwaiter().GetResult().Count;
            JoinStep deleted = joiner.Conversation.DeleteKeysAsync().GetAwaiter().GetResult();
            bool keysAfterDelete = denied.AnyKeys(joiner);

            using Devices cancelling = new Devices();
            Joiner canceller = cancelling.Joiner();
            Task<JoinStep> waiting = canceller.Conversation.RunAsync(DeviceKind.Phone);
            cancelling.ApproveAsync(new Shown(), ApproveUntil.Reveal).GetAwaiter().GetResult();
            WaitUntil(() => canceller.Conversation.Record is not null);
            JoinStep cancelled = canceller.Conversation.CancelAsync().GetAwaiter().GetResult();
            JoinStep stopped = waiting.GetAwaiter().GetResult();
            return new AskOutcome(asked, keptWhileAsking, storedWhileAsking, deleted, keysAfterDelete, joiner.Joins.ListAsync().GetAwaiter().GetResult().Count,
                cancelled, stopped, cancelling.HasKeys(canceller), cancelling.Box.EndReason);
        })
        .TheTest
        .ShouldPass<AskOutcome>((because, outcome) =>
        {
            because.ItsTrue("a deny after the reveal asks, rather than deleting: " + outcome.Asked, outcome.Asked is JoinStep.AskDelete { AfterNo: false });
            because.ItsTrue("and keeps the keys and the stored join meanwhile", outcome.KeptWhileAsking && outcome.StoredWhileAsking == 1);
            because.ItsTrue("the second answer deletes both: " + outcome.Deleted, outcome.Deleted is JoinStep.Ended { KeysDeleted: true } && !outcome.KeysAfterDelete && outcome.StoredAfter == 0);
            because.ItsTrue("a cancel after the reveal stops the wait, ends the pairing and asks: " + outcome.Cancelled + " / " + outcome.Stopped,
                outcome.Cancelled is JoinStep.AskDelete { AfterNo: false } && outcome.Stopped is JoinStep.Unavailable && outcome.CancelEnd == PairingEndReason.Cancelled);
            because.ItsTrue("and keeps the keys", outcome.CancelKeysKept);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void KeepTheKeysOnceAddedUnlessThePersonSaysNo()
    {
        When.A<JoinConversationShould>("expires after Added, cancels and is denied after the chain, and says no", () => this, _ =>
        {
            using Devices expired = new Devices();
            Joiner afterAdded = expired.Joiner();
            Shown shown = new Shown();
            Task<JoinStep> join = afterAdded.Conversation.RunAsync(DeviceKind.Phone, null, shown);
            expired.ApproveAsync(shown, ApproveUntil.Added).GetAwaiter().GetResult();
            expired.Box.EndLink(PairingEndReason.Expired);
            JoinStep endedAfterAdded = join.GetAwaiter().GetResult();
            bool keysAfterExpiry = expired.HasKeys(afterAdded);
            bool sawAdded = afterAdded.Joins.ListAsync().GetAwaiter().GetResult().Single().SawAddedUtc is not null;

            using Devices denied = new Devices();
            Joiner withChain = denied.Joiner();
            Shown deniedShown = new Shown();
            Task<JoinStep> chainJoin = withChain.Conversation.RunAsync(DeviceKind.Phone, null, deniedShown);
            denied.ApproveAsync(deniedShown, ApproveUntil.Chain).GetAwaiter().GetResult();
            chainJoin.GetAwaiter().GetResult();
            JoinStep cancelAfterChain = withChain.Conversation.CancelAsync().GetAwaiter().GetResult();
            denied.Box.DenyAfterAdded();
            JoinStep withoutPasskey = withChain.Conversation.ConfirmAsync(true).GetAwaiter().GetResult();
            bool deniedKeysKept = denied.HasKeys(withChain);
            ProfileLoad deniedProfile = withChain.Vault.LoadAsync(denied.Origin.AccountId).GetAwaiter().GetResult();

            using Devices no = new Devices();
            Joiner sayingNo = no.Joiner();
            Shown noShown = new Shown();
            Task<JoinStep> noJoin = sayingNo.Conversation.RunAsync(DeviceKind.Phone, null, noShown);
            no.ApproveAsync(noShown, ApproveUntil.Chain).GetAwaiter().GetResult();
            noJoin.GetAwaiter().GetResult();
            JoinStep askedAfterNo = sayingNo.Conversation.ConfirmAsync(false).GetAwaiter().GetResult();
            JoinStep deletedAfterNo = sayingNo.Conversation.DeleteKeysAsync().GetAwaiter().GetResult();
            return new AddedOutcome(endedAfterAdded, keysAfterExpiry, sawAdded, cancelAfterChain, withoutPasskey, deniedKeysKept, deniedProfile,
                withChain.Joins.ListAsync().GetAwaiter().GetResult().Count, askedAfterNo, deletedAfterNo, no.AnyKeys(sayingNo), no.Box.EndReason,
                sayingNo.Vault.LoadAsync(no.Origin.AccountId).GetAwaiter().GetResult());
        })
        .TheTest
        .ShouldPass<AddedOutcome>((because, outcome) =>
        {
            because.ItsTrue("an expiry after Added ends without deleting: " + outcome.EndedAfterAdded, outcome.EndedAfterAdded is JoinStep.Ended { KeysDeleted: false } && outcome.KeysAfterExpiry);
            because.ItsTrue("and the stored join is marked as added", outcome.SawAdded);
            because.ItsTrue("a cancel once the chain lists this device changes nothing: " + outcome.CancelAfterChain, outcome.CancelAfterChain is JoinStep.Ready);
            because.ItsTrue("a deny after Added refuses the confirmation, and keeps the profile and the keys: " + outcome.WithoutPasskey,
                outcome.WithoutPasskey is JoinStep.FinishedWithoutPasskey { End.Reason: PairingEndReason.Denied } && outcome.DeniedKeysKept && outcome.DeniedProfile is ProfileLoad.Found
                && outcome.DeniedStored == 0);
            because.ItsTrue("no asks once more: " + outcome.AskedAfterNo, outcome.AskedAfterNo is JoinStep.AskDelete { AfterNo: true });
            because.ItsTrue("and the second answer deletes the keys, ends with NotAdded and saves nothing: " + outcome.DeletedAfterNo,
                outcome.DeletedAfterNo is JoinStep.Ended { KeysDeleted: true } && !outcome.NoKeysLeft && outcome.NoEnd == PairingEndReason.NotAdded && outcome.NoProfile is ProfileLoad.NotFound);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void ResumeAfterARestartWithoutLosingAnything()
    {
        When.A<JoinConversationShould>("loses the chain, the confirmation and the reveal to an unreachable server, and stops between the profile and the yes", () => this, _ =>
        {
            using Devices lostChain = new Devices();
            lostChain.Box.Fail = step => step == "chain";
            Joiner first = lostChain.Joiner();
            Shown shown = new Shown();
            Task<JoinStep> join = first.Conversation.RunAsync(DeviceKind.Phone, null, shown);
            Task<Approved> approving = lostChain.ApproveAsync(shown, ApproveUntil.Chain);
            JoinStep unavailable = join.GetAwaiter().GetResult();
            approving.GetAwaiter().GetResult();
            bool keysKept = lostChain.HasKeys(first);
            PendingJoinRecord stored = first.Joins.ListAsync().GetAwaiter().GetResult().Single();
            lostChain.Box.Fail = step => step == "confirm";
            Joiner restarted = lostChain.Joiner(first);
            JoinStep resumedReady = restarted.Conversation.ResumeAsync(stored).GetAwaiter().GetResult();
            JoinStep owed = restarted.Conversation.ConfirmAsync(true).GetAwaiter().GetResult();
            bool yesStored = first.Joins.ListAsync().GetAwaiter().GetResult().Single().SaidYesUtc is not null;
            lostChain.Box.Fail = null;
            Joiner again = lostChain.Joiner(first);
            JoinStep confirmedOnResume = again.Conversation.ResumeAsync(first.Joins.ListAsync().GetAwaiter().GetResult().Single()).GetAwaiter().GetResult();

            using Devices stop = new Devices();
            Joiner stopping = stop.Joiner();
            Shown stopShown = new Shown();
            Task<JoinStep> stopJoin = stopping.Conversation.RunAsync(DeviceKind.Phone, null, stopShown);
            Approved approved = stop.ApproveAsync(stopShown, ApproveUntil.Chain).GetAwaiter().GetResult();
            stopJoin.GetAwaiter().GetResult();
            PendingJoinRecord beforeYes = stopping.Joins.ListAsync().GetAwaiter().GetResult().Single();
            AccountProfile joinedProfile = ((JoinCompletion.Joined)stop.Pairing(stop.Second).CompleteJoin(beforeYes.ToPendingJoin()!, approved.Chain!)).Profile;
            stopping.Vault.SaveAsync(joinedProfile).GetAwaiter().GetResult();
            JoinStep yesFromProfile = stop.Joiner(stopping).Conversation.ResumeAsync(beforeYes).GetAwaiter().GetResult();

            using Devices noReveal = new Devices();
            Joiner revealing = noReveal.Joiner();
            Task<JoinStep> revealJoin = revealing.Conversation.RunAsync(DeviceKind.Phone);
            noReveal.ApproveAsync(new Shown(), ApproveUntil.Challenge).GetAwaiter().GetResult();
            WaitUntil(() => revealing.Joins.ListAsync().GetAwaiter().GetResult().Count == 1);
            noReveal.Box.Fail = step => step == "reveal";
            revealing.Conversation.CancelAsync().GetAwaiter().GetResult();
            revealJoin.GetAwaiter().GetResult();
            JoinStep resumedOffline = noReveal.Joiner(revealing).Conversation.ResumeAsync(revealing.Joins.ListAsync().GetAwaiter().GetResult().Single()).GetAwaiter().GetResult();
            return new ResumeOutcome(unavailable, keysKept, resumedReady, lostChain.Box.RevealPosts, owed, yesStored, confirmedOnResume, lostChain.Box.Confirmed,
                first.Joins.ListAsync().GetAwaiter().GetResult().Count, yesFromProfile, stop.Box.Confirmed, resumedOffline, noReveal.HasKeys(revealing),
                revealing.Joins.ListAsync().GetAwaiter().GetResult().Count);
        })
        .TheTest
        .ShouldPass<ResumeOutcome>((because, outcome) =>
        {
            because.ItsTrue("an unreachable server after the reveal keeps the keys and the stored join: " + outcome.Unavailable,
                outcome.Unavailable is JoinStep.Unavailable { KeysDeleted: false } && outcome.KeysKept);
            because.ItsTrue("a resume posts the same reveal again and reaches the chain: " + outcome.ResumedReady, outcome.ResumedReady is JoinStep.Ready && outcome.RevealPosts == 2);
            because.ItsTrue("a lost confirmation leaves the profile saved and the yes stored: " + outcome.Owed, outcome.Owed is JoinStep.ConfirmOwed && outcome.YesStored);
            because.ItsTrue("and a resume sends it: " + outcome.ConfirmedOnResume, outcome.ConfirmedOnResume is JoinStep.Finished && outcome.LostChainConfirmed && outcome.LostChainStored == 0);
            because.ItsTrue("a stop between saving the profile and storing the yes resumes as a yes: " + outcome.YesFromProfile, outcome.YesFromProfile is JoinStep.Finished && outcome.StopConfirmed);
            because.ItsTrue("a resume that can't reach the server keeps everything: " + outcome.ResumedOffline,
                outcome.ResumedOffline is JoinStep.Unavailable { KeysDeleted: false } && outcome.OfflineKeysKept && outcome.OfflineStored == 1);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    private static void WaitUntil(Func<bool> condition)
    {
        DateTime until = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > until)
            {
                throw new TimeoutException("The condition wasn't met in time.");
            }
            Thread.Sleep(5);
        }
    }

    private enum ApproveUntil
    {
        Commitment,
        Challenge,
        Reveal,
        Added,
        Chain,
    }

    // The two phones over one mailbox: the first holds the account and approves with the real pairing steps; the second joins.
    private sealed class Devices : IDisposable
    {
        public Devices()
        {
            Origin = ((AccountCreation.Created)AccountKit.Service(First, ProcessModes.Dev).CreateAsync(DeviceKind.Phone).GetAwaiter().GetResult()).Profile;
            Approving = Pairing(First);
        }

        public HardwareLikeStore First { get; } = new HardwareLikeStore();

        public HardwareLikeStore Second { get; } = new HardwareLikeStore();

        public InMemoryPairingMailbox Box { get; } = new InMemoryPairingMailbox();

        public AccountProfile Origin { get; }

        private DevicePairing Approving { get; }

        public DevicePairing Pairing(HardwareLikeStore keys)
            => new DevicePairing(keys, new AccountKeyChainAppender(AccountKit.Verifier(ProcessModes.Dev), keys), AccountKit.Verifier(ProcessModes.Dev), new AccountKeyServiceOptions { Level = ProcessModes.Dev });

        // A new joiner, or one restarted over another's stores and keys: a fresh conversation and pairing steps.
        public Joiner Joiner(Joiner? restartOf = null)
        {
            InMemorySecureValueStore secure = restartOf?.Secure ?? new InMemorySecureValueStore();
            InMemoryAppFileStore files = restartOf?.Files ?? new InMemoryAppFileStore();
            PendingJoinStore joins = new PendingJoinStore(secure, ProcessModes.Dev);
            ProfileVault vault = new ProfileVault(secure, files, Second, AccountKit.Verifier(ProcessModes.Dev), new AccountKeyServiceOptions { Level = ProcessModes.Dev });
            return new Joiner(new JoinConversation(Pairing(Second), Box.Requester, joins, vault), joins, vault, secure, files);
        }

        // Whether every key the joining device made is still there (it makes only this join's two).
        public bool HasKeys(Joiner joiner) => Second.Made.Count == 2 && Second.Made.All(id => Second.GetAsync(id).GetAwaiter().GetResult().Succeeded);

        // Whether any key the joining device made is still there.
        public bool AnyKeys(Joiner joiner) => Second.Made.Any(id => Second.GetAsync(id).GetAwaiter().GetResult().Succeeded);

        public async Task<Approved> ApproveAsync(Shown shown, ApproveUntil until)
        {
            DeviceInvite invite = Approving.CreateInvite(Origin);
            await Box.Approver.SendInviteAsync(invite.ToText());
            PairingReceipt commitment = await Box.Approver.ReceiveCommitmentAsync();
            if (until == ApproveUntil.Commitment || commitment.Text is null)
            {
                return new Approved(false, null);
            }
            JoinCommitment.TryParse(commitment.Text, out JoinCommitment? parsed);
            CommitmentAcceptance.Challenged challenged = (CommitmentAcceptance.Challenged)Approving.AcceptCommitment(Origin, parsed!);
            await Box.Approver.SendChallengeAsync(challenged.Challenge.ToText());
            if (until == ApproveUntil.Challenge)
            {
                return new Approved(false, null);
            }
            PairingReceipt reveal = await Box.Approver.ReceiveRevealAsync();
            if (until == ApproveUntil.Reveal || reveal.Text is null)
            {
                return new Approved(false, null);
            }
            JoinReveal.TryParse(reveal.Text, out JoinReveal? revealed);
            string code = await shown.Code.Task.WaitAsync(TimeSpan.FromSeconds(10));
            DeviceAddition addition = await Approving.AddDeviceAsync(Origin, revealed!, code, "Add a device");
            if (addition is not DeviceAddition.Added added)
            {
                return new Approved(false, null);
            }
            await Box.Approver.SendAddedAsync();
            if (until == ApproveUntil.Added)
            {
                return new Approved(true, added.Profile.Chain);
            }
            await Box.Approver.SendChainAsync(ChainMessage.ToText(added.Profile.Chain));
            return new Approved(true, added.Profile.Chain);
        }

        public void Dispose()
        {
            First.Dispose();
            Second.Dispose();
        }
    }

    private sealed record Joiner(JoinConversation Conversation, PendingJoinStore Joins, ProfileVault Vault, InMemorySecureValueStore Secure, InMemoryAppFileStore Files);

    private sealed record Approved(bool Added, AccountKeyChain? Chain);

    // Records what the screen was told, and hands the code to the other device as the person would type it.
    private sealed class Shown : IProgress<JoinShown>
    {
        public List<JoinShown> All { get; } = new List<JoinShown>();

        public TaskCompletionSource<string> Code { get; } = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Report(JoinShown value)
        {
            lock (All)
            {
                All.Add(value);
            }
            if (value.Code is not null)
            {
                Code.TrySetResult(value.Code);
            }
        }
    }

    private sealed record FinishOutcome(List<JoinShown> Shown, bool Added, JoinStep Ready, int StoredWhileReady, JoinStep Finished, ProfileLoad Saved, int StoredAfter, bool Confirmed, string AccountName);

    private sealed record DeleteOutcome(JoinStep EndedEarly, bool EarlyKeysLeft, int EarlyStored, JoinStep Unavailable, bool OfflineKeysLeft, JoinStep EndedByApprover, bool RefusedKeysLeft, int RefusedStored);

    private sealed record AskOutcome(JoinStep Asked, bool KeptWhileAsking, int StoredWhileAsking, JoinStep Deleted, bool KeysAfterDelete, int StoredAfter, JoinStep Cancelled, JoinStep Stopped,
        bool CancelKeysKept, PairingEndReason? CancelEnd);

    private sealed record AddedOutcome(JoinStep EndedAfterAdded, bool KeysAfterExpiry, bool SawAdded, JoinStep CancelAfterChain, JoinStep WithoutPasskey, bool DeniedKeysKept,
        ProfileLoad DeniedProfile, int DeniedStored, JoinStep AskedAfterNo, JoinStep DeletedAfterNo, bool NoKeysLeft, PairingEndReason? NoEnd, ProfileLoad NoProfile);

    private sealed record ResumeOutcome(JoinStep Unavailable, bool KeysKept, JoinStep ResumedReady, int RevealPosts, JoinStep Owed, bool YesStored, JoinStep ConfirmedOnResume,
        bool LostChainConfirmed, int LostChainStored, JoinStep YesFromProfile, bool StopConfirmed, JoinStep ResumedOffline, bool OfflineKeysKept, int OfflineStored);
}
