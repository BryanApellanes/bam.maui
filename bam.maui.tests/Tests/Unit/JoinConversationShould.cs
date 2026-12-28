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

    [UnitTest]
    public void BoundEveryWaitAndResendWhatWasLost()
    {
        When.A<JoinConversationShould>("says yes offline, loses its commitment twice, never gets it through, and waits for a chain that doesn't come", () => this, _ =>
        {
            using Devices offline = new Devices();
            Joiner sayingYes = offline.Joiner(null, TimeSpan.FromMilliseconds(400));
            Shown shown = new Shown();
            Task<JoinStep> join = sayingYes.Conversation.RunAsync(DeviceKind.Phone, null, shown);
            offline.ApproveAsync(shown, ApproveUntil.Chain).GetAwaiter().GetResult();
            join.GetAwaiter().GetResult();
            offline.Box.Stall = step => step == "confirm";
            JoinStep owed = sayingYes.Conversation.ConfirmAsync(true).GetAwaiter().GetResult();
            JoinStep cancelledWhileOwed = sayingYes.Conversation.CancelAsync().GetAwaiter().GetResult();
            offline.Box.Stall = null;
            JoinStep sentLater = sayingYes.Conversation.ConfirmAsync(true).GetAwaiter().GetResult();

            using Devices dropped = new Devices();
            dropped.Box.Fail = step => step == "commitment" && dropped.Box.CommitmentPosts <= 2;
            Joiner resending = dropped.Joiner();
            Shown droppedShown = new Shown();
            Task<JoinStep> droppedJoin = resending.Conversation.RunAsync(DeviceKind.Phone, null, droppedShown);
            dropped.ApproveAsync(droppedShown, ApproveUntil.Chain).GetAwaiter().GetResult();
            JoinStep readyAfterResends = droppedJoin.GetAwaiter().GetResult();

            using Devices lost = new Devices();
            lost.Box.Fail = step => step == "commitment";
            Joiner givingUp = lost.Joiner(null, TimeSpan.FromMilliseconds(300));
            Task<JoinStep> lostJoin = givingUp.Conversation.RunAsync(DeviceKind.Phone);
            lost.Box.Approver.SendInviteAsync(lost.Invite()).GetAwaiter().GetResult();
            JoinStep gaveUp = lostJoin.GetAwaiter().GetResult();

            using Devices silent = new Devices();
            silent.Box.Stall = step => step == "chain";
            Joiner waiting = silent.Joiner(null, TimeSpan.FromMilliseconds(400));
            Task<JoinStep> silentJoin = waiting.Conversation.RunAsync(DeviceKind.Phone);
            silent.ApproveAsync(new Shown(), ApproveUntil.Reveal).GetAwaiter().GetResult();
            JoinStep stopped = silentJoin.GetAwaiter().GetResult();
            return new BoundOutcome(owed, cancelledWhileOwed, offline.Box.EndReason, sentLater, offline.Box.Confirmed, readyAfterResends, dropped.Box.CommitmentPosts,
                gaveUp, lost.AnyKeys(givingUp), lost.Box.EndReason, stopped, silent.HasKeys(waiting), waiting.Joins.ListAsync().GetAwaiter().GetResult().Count);
        })
        .TheTest
        .ShouldPass<BoundOutcome>((because, outcome) =>
        {
            because.ItsTrue("a yes while the server can't be reached returns once the wait limit passes: " + outcome.Owed, outcome.Owed is JoinStep.ConfirmOwed);
            because.ItsTrue("a cancel then sends no end and still answers: " + outcome.CancelledWhileOwed, outcome.CancelledWhileOwed is JoinStep.ConfirmOwed && outcome.OfflineEnd is null);
            because.ItsTrue("and the confirmation goes once the server answers: " + outcome.SentLater, outcome.SentLater is JoinStep.Finished && outcome.OfflineConfirmed);
            because.ItsTrue("a commitment lost twice is sent again, unchanged, and the join goes on: " + outcome.ReadyAfterResends, outcome.ReadyAfterResends is JoinStep.Ready && outcome.CommitmentPosts == 3);
            because.ItsTrue("a commitment that never gets through stops the join, deletes the keys and tells the other device: " + outcome.GaveUp,
                outcome.GaveUp is JoinStep.Unavailable { KeysDeleted: true } && !outcome.LostKeysLeft && outcome.LostEnd == PairingEndReason.TimedOut);
            because.ItsTrue("a chain that doesn't come stops waiting, and keeps the keys and the stored join: " + outcome.Stopped,
                outcome.Stopped is JoinStep.Unavailable { KeysDeleted: false } && outcome.SilentKeysKept && outcome.SilentStored == 1);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void KeepAnAddedPairingOpenAndTakeTheChainAsText()
    {
        When.A<JoinConversationShould>("backs out of a no, cancels a resumed wait, and takes the chain as text over the relay", () => this, _ =>
        {
            using Devices backing = new Devices();
            Joiner joiner = backing.Joiner();
            Shown shown = new Shown();
            Task<JoinStep> join = joiner.Conversation.RunAsync(DeviceKind.Phone, null, shown);
            backing.ApproveAsync(shown, ApproveUntil.Chain).GetAwaiter().GetResult();
            join.GetAwaiter().GetResult();
            JoinStep askedAfterNo = joiner.Conversation.ConfirmAsync(false).GetAwaiter().GetResult();
            JoinStep backedOut = joiner.Conversation.CancelAsync().GetAwaiter().GetResult();
            PairingEndReason? endAfterBackOut = backing.Box.EndReason;
            backing.Box.Stall = step => step == "chain";
            Joiner restarted = backing.Joiner(joiner, TimeSpan.FromMilliseconds(300));
            JoinStep resumedWait = restarted.Conversation.ResumeAsync(joiner.Joins.ListAsync().GetAwaiter().GetResult().Single()).GetAwaiter().GetResult();
            JoinStep cancelledResume = restarted.Conversation.CancelAsync().GetAwaiter().GetResult();
            backing.Box.Stall = null;
            JoinStep yes = joiner.Conversation.ConfirmAsync(true).GetAwaiter().GetResult();

            using Devices text = new Devices();
            Joiner reading = text.Joiner();
            Shown textShown = new Shown();
            Task<JoinStep> textJoin = reading.Conversation.RunAsync(DeviceKind.Phone, null, textShown);
            Approved approved = text.ApproveAsync(textShown, ApproveUntil.Added).GetAwaiter().GetResult();
            WaitUntil(() => text.Box.RevealPosts == 1);
            JoinStep wrongText = reading.Conversation.UseChainTextAsync("not a chain").GetAwaiter().GetResult();
            JoinStep stoppedForText = textJoin.GetAwaiter().GetResult();
            JoinStep readyFromText = reading.Conversation.UseChainTextAsync(ChainMessage.ToText(approved.Chain!)).GetAwaiter().GetResult();
            JoinStep finishedOverRelay = reading.Conversation.ConfirmAsync(true).GetAwaiter().GetResult();
            return new OpenOutcome(askedAfterNo, backedOut, endAfterBackOut, resumedWait, cancelledResume, backing.Box.EndReason, yes, backing.Box.Confirmed,
                wrongText, stoppedForText, text.HasKeys(reading), readyFromText, finishedOverRelay, text.Box.Confirmed);
        })
        .TheTest
        .ShouldPass<OpenOutcome>((because, outcome) =>
        {
            because.ItsTrue("a cancel after a no goes back to the question and ends nothing: " + outcome.BackedOut,
                outcome.AskedAfterNo is JoinStep.AskDelete { AfterNo: true } && outcome.BackedOut is JoinStep.Ready && outcome.EndAfterBackOut is null);
            because.ItsTrue("a cancel of a resumed wait on an added device ends nothing: " + outcome.ResumedWait + " / " + outcome.CancelledResume,
                outcome.ResumedWait is JoinStep.Unavailable && outcome.CancelledResume is JoinStep.Unavailable { KeysDeleted: false } && outcome.EndAfterResume is null);
            because.ItsTrue("so yes still finishes: " + outcome.Yes, outcome.Yes is JoinStep.Finished && outcome.BackingConfirmed);
            because.ItsTrue("text that isn't the chain changes nothing: " + outcome.WrongText, outcome.WrongText is JoinStep.Failed { KeysDeleted: false } && outcome.TextKeysKept);
            because.ItsTrue("the chain as text stops the relay wait and leads to the question: " + outcome.ReadyFromText,
                outcome.StoppedForText is JoinStep.Unavailable && outcome.ReadyFromText is JoinStep.Ready);
            because.ItsTrue("and the confirmation still goes over the relay: " + outcome.FinishedOverRelay, outcome.FinishedOverRelay is JoinStep.Finished && outcome.TextConfirmed);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void PinEverySafetyRule()
    {
        When.A<JoinConversationShould>("gets a chain that doesn't list it, a bad invite, failed keys, a failed save and an unreadable vault", () => this, _ =>
        {
            using Devices swapped = new Devices();
            Joiner swappedJoiner = swapped.Joiner();
            Shown shown = new Shown();
            Task<JoinStep> swappedJoin = swappedJoiner.Conversation.RunAsync(DeviceKind.Phone, null, shown);
            swapped.ApproveAsync(shown, ApproveUntil.Added).GetAwaiter().GetResult();
            swapped.Box.Approver.SendChainAsync(ChainMessage.ToText(swapped.Origin.Chain)).GetAwaiter().GetResult();
            JoinStep askedForSwapped = swappedJoin.GetAwaiter().GetResult();

            using Devices badInvite = new Devices();
            Joiner badJoiner = badInvite.Joiner();
            Task<JoinStep> badJoin = badJoiner.Conversation.RunAsync(DeviceKind.Phone);
            badInvite.Box.Approver.SendInviteAsync("not an invite").GetAwaiter().GetResult();
            JoinStep refusedInvite = badJoin.GetAwaiter().GetResult();

            using Devices noKeys = new Devices();
            noKeys.Second.FailCreateNumber = 1;
            Joiner keyless = noKeys.Joiner();
            Task<JoinStep> keylessJoin = keyless.Conversation.RunAsync(DeviceKind.Phone);
            noKeys.Box.Approver.SendInviteAsync(noKeys.Invite()).GetAwaiter().GetResult();
            JoinStep keysFailed = keylessJoin.GetAwaiter().GetResult();

            using Devices failedSave = new Devices();
            Joiner saving = failedSave.Joiner();
            Shown saveShown = new Shown();
            Task<JoinStep> saveJoin = saving.Conversation.RunAsync(DeviceKind.Phone, null, saveShown);
            failedSave.ApproveAsync(saveShown, ApproveUntil.Chain).GetAwaiter().GetResult();
            saveJoin.GetAwaiter().GetResult();
            saving.Vault.FailSave = true;
            JoinStep notSaved = saving.Conversation.ConfirmAsync(true).GetAwaiter().GetResult();
            bool markedWithoutProfile = saving.Joins.ListAsync().GetAwaiter().GetResult().Single().SaidYesUtc is not null;
            saving.Vault.FailSave = false;
            JoinStep savedOnRetry = saving.Conversation.ConfirmAsync(true).GetAwaiter().GetResult();

            using Devices locked = new Devices();
            locked.Box.Fail = step => step == "chain";
            Joiner first = locked.Joiner();
            Shown lockedShown = new Shown();
            Task<JoinStep> lockedJoin = first.Conversation.RunAsync(DeviceKind.Phone, null, lockedShown);
            locked.ApproveAsync(lockedShown, ApproveUntil.Chain).GetAwaiter().GetResult();
            lockedJoin.GetAwaiter().GetResult();
            locked.Box.Fail = null;
            Joiner restarted = locked.Joiner(first);
            restarted.Vault.LoadUnavailable = true;
            int postsBefore = locked.Box.RevealPosts;
            JoinStep vaultUnavailable = restarted.Conversation.ResumeAsync(first.Joins.ListAsync().GetAwaiter().GetResult().Single()).GetAwaiter().GetResult();
            return new SafetyOutcome(askedForSwapped, swapped.HasKeys(swappedJoiner), refusedInvite, badInvite.Box.EndReason, keysFailed, noKeys.Box.EndReason,
                notSaved, markedWithoutProfile, savedOnRetry, vaultUnavailable, locked.Box.RevealPosts - postsBefore);
        })
        .TheTest
        .ShouldPass<SafetyOutcome>((because, outcome) =>
        {
            because.ItsTrue("a chain that doesn't list this device asks and keeps the keys: " + outcome.AskedForSwapped,
                outcome.AskedForSwapped is JoinStep.AskDelete { AfterNo: false } && outcome.SwappedKeysKept);
            because.ItsTrue("a bad invite fails and tells the other device: " + outcome.RefusedInvite, outcome.RefusedInvite is JoinStep.Failed && outcome.BadInviteEnd == PairingEndReason.Cancelled);
            because.ItsTrue("failed keys fail and tell the other device: " + outcome.KeysFailed, outcome.KeysFailed is JoinStep.Failed && outcome.KeysFailedEnd == PairingEndReason.KeysFailed);
            because.ItsTrue("a profile that can't be saved leaves the yes unmarked: " + outcome.NotSaved, outcome.NotSaved is JoinStep.Unavailable && !outcome.MarkedWithoutProfile);
            because.ItsTrue("and yes works once it can be saved: " + outcome.SavedOnRetry, outcome.SavedOnRetry is JoinStep.Finished);
            because.ItsTrue("a resume that can't read the vault stops before posting anything: " + outcome.VaultUnavailable, outcome.VaultUnavailable is JoinStep.Unavailable && outcome.PostsOnResume == 0);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void HoldEveryRuleFromTheSecondReview()
    {
        When.A<JoinConversationShould>("meets a lost profile, a cancelled yes after a no, a closed window, unreadable profiles, rate limits, a bad chain once added, a cancelled delete and early chain text", () => this, _ =>
        {
            using Devices lostProfile = new Devices();
            Joiner sayingYes = lostProfile.ReadyJoiner(TimeSpan.FromMilliseconds(300));
            lostProfile.Box.Stall = step => step == "confirm";
            JoinStep owed = sayingYes.Conversation.ConfirmAsync(true).GetAwaiter().GetResult();
            sayingYes.Vault.DeleteAsync(lostProfile.Origin.AccountId).GetAwaiter().GetResult();
            lostProfile.Box.Stall = null;
            JoinStep yesAgain = sayingYes.Conversation.ConfirmAsync(true).GetAwaiter().GetResult();
            ProfileLoad savedAgain = sayingYes.Vault.LoadAsync(lostProfile.Origin.AccountId).GetAwaiter().GetResult();

            using Devices guarded = new Devices();
            Joiner backAndForth = guarded.ReadyJoiner(TimeSpan.FromSeconds(10));
            backAndForth.Conversation.ConfirmAsync(false).GetAwaiter().GetResult();
            guarded.Box.Stall = step => step == "confirm";
            using (CancellationTokenSource leaving = new CancellationTokenSource(TimeSpan.FromMilliseconds(200)))
            {
                Attempt(() => backAndForth.Conversation.ConfirmAsync(true, leaving.Token).GetAwaiter().GetResult());
            }
            string deleteAfterYes = Attempt(() => backAndForth.Conversation.DeleteKeysAsync().GetAwaiter().GetResult());
            bool guardedKeysKept = guarded.HasKeys(backAndForth);

            using Devices closed = new Devices();
            Joiner late = closed.ReadyJoiner(TimeSpan.FromSeconds(10));
            closed.Box.RefusalCode = JoinConversation.WindowClosedCode;
            closed.Box.DenyAfterAdded();
            JoinStep closedConfirm = late.Conversation.ConfirmAsync(true).GetAwaiter().GetResult();

            using Devices unreadable = new Devices();
            Joiner denied = unreadable.Joiner();
            Task<JoinStep> deniedJoin = denied.Conversation.RunAsync(DeviceKind.Phone);
            unreadable.ApproveAsync(new Shown(), ApproveUntil.Reveal).GetAwaiter().GetResult();
            unreadable.Box.EndLink(PairingEndReason.Denied);
            deniedJoin.GetAwaiter().GetResult();
            denied.Vault.LoadUnavailable = true;
            JoinStep deleteUnchecked = denied.Conversation.DeleteKeysAsync().GetAwaiter().GetResult();
            bool uncheckedKeysKept = unreadable.HasKeys(denied);

            using Devices approverEnd = new Devices();
            Joiner ended = approverEnd.Joiner();
            ended.Vault.LoadUnavailable = true;
            Task<JoinStep> endedJoin = ended.Conversation.RunAsync(DeviceKind.Phone);
            approverEnd.ApproveAsync(new Shown(), ApproveUntil.Reveal).GetAwaiter().GetResult();
            approverEnd.Box.Approver.EndAsync(PairingEndReason.Refused).GetAwaiter().GetResult();
            JoinStep approverEndUnchecked = endedJoin.GetAwaiter().GetResult();
            bool approverEndKeysKept = approverEnd.HasKeys(ended);

            using Devices limited = new Devices();
            limited.Box.FailCode = "RateLimited";
            limited.Box.Fail = step => step == "commitment" && limited.Box.CommitmentPosts <= 2;
            Joiner patient = limited.Joiner();
            Shown limitedShown = new Shown();
            Task<JoinStep> limitedJoin = patient.Conversation.RunAsync(DeviceKind.Phone, null, limitedShown);
            limited.ApproveAsync(limitedShown, ApproveUntil.Chain).GetAwaiter().GetResult();
            JoinStep readyAfterLimits = limitedJoin.GetAwaiter().GetResult();

            using Devices badAfterAdded = new Devices();
            badAfterAdded.Box.Fail = step => step == "chain";
            Joiner firstRun = badAfterAdded.Joiner();
            Shown badShown = new Shown();
            Task<JoinStep> badJoin = firstRun.Conversation.RunAsync(DeviceKind.Phone, null, badShown);
            badAfterAdded.ApproveAsync(badShown, ApproveUntil.Added).GetAwaiter().GetResult();
            badJoin.GetAwaiter().GetResult();
            PendingJoinRecord marked = firstRun.Joins.ListAsync().GetAwaiter().GetResult().Single() with { SawAddedUtc = DateTimeOffset.UtcNow };
            firstRun.Joins.SaveAsync(marked).GetAwaiter().GetResult();
            badAfterAdded.Box.Fail = null;
            badAfterAdded.Box.Approver.SendChainAsync(ChainMessage.ToText(badAfterAdded.Origin.Chain)).GetAwaiter().GetResult();
            Joiner resumed = badAfterAdded.Joiner(firstRun);
            JoinStep badChainOnceAdded = resumed.Conversation.ResumeAsync(marked).GetAwaiter().GetResult();
            bool badChainKeysKept = badAfterAdded.HasKeys(resumed);

            using Devices stoppedDelete = new Devices();
            Joiner deleting = stoppedDelete.ReadyJoiner(TimeSpan.FromMilliseconds(300));
            deleting.Conversation.ConfirmAsync(false).GetAwaiter().GetResult();
            stoppedDelete.Box.Stall = step => step == "end";
            Task<JoinStep> deleteRunning = deleting.Conversation.DeleteKeysAsync();
            WaitUntil(() => !stoppedDelete.AnyKeys(deleting));
            JoinStep cancelledDuringDelete = deleting.Conversation.CancelAsync().GetAwaiter().GetResult();
            JoinStep stoppedDeleteStep = deleteRunning.GetAwaiter().GetResult();

            using Devices early = new Devices();
            Joiner waitingForInvite = early.Joiner();
            Shown earlyShown = new Shown();
            Task<JoinStep> earlyJoin = waitingForInvite.Conversation.RunAsync(DeviceKind.Phone, null, earlyShown);
            JoinStep earlyText = waitingForInvite.Conversation.UseChainTextAsync("anything").GetAwaiter().GetResult();
            early.ApproveAsync(earlyShown, ApproveUntil.Chain).GetAwaiter().GetResult();
            JoinStep earlyStillRuns = earlyJoin.GetAwaiter().GetResult();
            return new SecondReviewOutcome(owed, yesAgain, savedAgain, deleteAfterYes, guardedKeysKept, closedConfirm, deleteUnchecked, uncheckedKeysKept,
                approverEndUnchecked, approverEndKeysKept, readyAfterLimits, limited.Box.CommitmentPosts, badChainOnceAdded, badChainKeysKept,
                cancelledDuringDelete, stoppedDeleteStep, earlyText, earlyStillRuns);
        })
        .TheTest
        .ShouldPass<SecondReviewOutcome>((because, outcome) =>
        {
            because.ItsTrue("a second yes saves a profile the vault lost before it finishes: " + outcome.YesAgain,
                outcome.Owed is JoinStep.ConfirmOwed && outcome.YesAgain is JoinStep.Finished && outcome.SavedAgain is ProfileLoad.Found);
            because.ItsTrue("after a no and a yes stopped by the caller, the keys can't be deleted: " + outcome.DeleteAfterYes,
                outcome.DeleteAfterYes.StartsWith("refused", StringComparison.Ordinal) && outcome.GuardedKeysKept);
            because.ItsTrue("a closed window on the confirmation is final: " + outcome.ClosedConfirm,
                outcome.ClosedConfirm is JoinStep.FinishedWithoutPasskey { End.Reason: PairingEndReason.Expired });
            because.ItsTrue("a delete that can't read the saved profile keeps the keys: " + outcome.DeleteUnchecked,
                outcome.DeleteUnchecked is JoinStep.Failed { KeysDeleted: false } && outcome.UncheckedKeysKept);
            because.ItsTrue("and so does the other device's end: " + outcome.ApproverEndUnchecked,
                outcome.ApproverEndUnchecked is JoinStep.AskDelete && outcome.ApproverEndKeysKept);
            because.ItsTrue("a rate-limited commitment is sent again: " + outcome.ReadyAfterLimits, outcome.ReadyAfterLimits is JoinStep.Ready && outcome.LimitedPosts == 3);
            because.ItsTrue("an unusable chain once added fails and keeps the keys: " + outcome.BadChainOnceAdded,
                outcome.BadChainOnceAdded is JoinStep.Failed { KeysDeleted: false } && outcome.BadChainKeysKept);
            because.ItsTrue("a cancel during a delete says the keys are gone: " + outcome.CancelledDuringDelete + " / " + outcome.StoppedDeleteStep,
                outcome.CancelledDuringDelete is JoinStep.Ended { KeysDeleted: true } && outcome.StoppedDeleteStep is JoinStep.Unavailable { KeysDeleted: true });
            because.ItsTrue("chain text before the code changes nothing and leaves the join running: " + outcome.EarlyText,
                outcome.EarlyText is JoinStep.Failed { KeysDeleted: false } && outcome.EarlyStillRuns is JoinStep.Ready);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    private static string Attempt(Func<JoinStep> action)
    {
        try
        {
            return "done: " + action();
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
        {
            return "refused: " + ex.GetType().Name;
        }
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
        public Joiner Joiner(Joiner? restartOf = null, TimeSpan? waitLimit = null)
        {
            InMemorySecureValueStore secure = restartOf?.Secure ?? new InMemorySecureValueStore();
            InMemoryAppFileStore files = restartOf?.Files ?? new InMemoryAppFileStore();
            PendingJoinStore joins = new PendingJoinStore(secure, ProcessModes.Dev);
            FlakyVault vault = new FlakyVault(new ProfileVault(secure, files, Second, AccountKit.Verifier(ProcessModes.Dev), new AccountKeyServiceOptions { Level = ProcessModes.Dev }));
            JoinConversationOptions options = new JoinConversationOptions { WaitLimit = waitLimit ?? TimeSpan.FromSeconds(10), RetryInterval = TimeSpan.FromMilliseconds(10) };
            return new Joiner(new JoinConversation(Pairing(Second), Box.Requester, joins, vault, null, null, options), joins, vault, secure, files);
        }

        // Whether every key the joining device made is still there (it makes only this join's two).
        public bool HasKeys(Joiner joiner) => Second.Made.Count == 2 && Second.Made.All(id => Second.GetAsync(id).GetAwaiter().GetResult().Succeeded);

        // Whether any key the joining device made is still there.
        public bool AnyKeys(Joiner joiner) => Second.Made.Any(id => Second.GetAsync(id).GetAwaiter().GetResult().Succeeded);

        // A joiner that has reached the question, with a chain that lists it.
        public Joiner ReadyJoiner(TimeSpan waitLimit)
        {
            Joiner joiner = Joiner(null, waitLimit);
            Shown shown = new Shown();
            Task<JoinStep> join = joiner.Conversation.RunAsync(DeviceKind.Phone, null, shown);
            ApproveAsync(shown, ApproveUntil.Chain).GetAwaiter().GetResult();
            if (join.GetAwaiter().GetResult() is not JoinStep.Ready)
            {
                throw new InvalidOperationException("The join didn't reach the question.");
            }
            return joiner;
        }

        public string Invite() => Approving.CreateInvite(Origin).ToText();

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

    private sealed record Joiner(JoinConversation Conversation, PendingJoinStore Joins, FlakyVault Vault, InMemorySecureValueStore Secure, InMemoryAppFileStore Files);

    // A profile vault that can fail a save, or answer a load as unavailable, on request.
    private sealed class FlakyVault(IProfileVault inner) : IProfileVault
    {
        public bool FailSave { get; set; }

        public bool LoadUnavailable { get; set; }

        public Task SaveAsync(AccountProfile profile) => FailSave ? throw new IOException("disk full") : inner.SaveAsync(profile);

        public Task<ProfileLoad> LoadAsync(string accountId) => LoadUnavailable ? Task.FromResult<ProfileLoad>(new ProfileLoad.Unavailable("locked")) : inner.LoadAsync(accountId);

        public Task<ProfileList> ListAsync() => inner.ListAsync();

        public Task<bool> DeleteAsync(string accountId) => inner.DeleteAsync(accountId);
    }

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

    private sealed record BoundOutcome(JoinStep Owed, JoinStep CancelledWhileOwed, PairingEndReason? OfflineEnd, JoinStep SentLater, bool OfflineConfirmed, JoinStep ReadyAfterResends,
        int CommitmentPosts, JoinStep GaveUp, bool LostKeysLeft, PairingEndReason? LostEnd, JoinStep Stopped, bool SilentKeysKept, int SilentStored);

    private sealed record OpenOutcome(JoinStep AskedAfterNo, JoinStep BackedOut, PairingEndReason? EndAfterBackOut, JoinStep ResumedWait, JoinStep CancelledResume,
        PairingEndReason? EndAfterResume, JoinStep Yes, bool BackingConfirmed, JoinStep WrongText, JoinStep StoppedForText, bool TextKeysKept, JoinStep ReadyFromText,
        JoinStep FinishedOverRelay, bool TextConfirmed);

    private sealed record SafetyOutcome(JoinStep AskedForSwapped, bool SwappedKeysKept, JoinStep RefusedInvite, PairingEndReason? BadInviteEnd, JoinStep KeysFailed,
        PairingEndReason? KeysFailedEnd, JoinStep NotSaved, bool MarkedWithoutProfile, JoinStep SavedOnRetry, JoinStep VaultUnavailable, int PostsOnResume);

    private sealed record SecondReviewOutcome(JoinStep Owed, JoinStep YesAgain, ProfileLoad SavedAgain, string DeleteAfterYes, bool GuardedKeysKept, JoinStep ClosedConfirm,
        JoinStep DeleteUnchecked, bool UncheckedKeysKept, JoinStep ApproverEndUnchecked, bool ApproverEndKeysKept, JoinStep ReadyAfterLimits, int LimitedPosts,
        JoinStep BadChainOnceAdded, bool BadChainKeysKept, JoinStep CancelledDuringDelete, JoinStep StoppedDeleteStep, JoinStep EarlyText, JoinStep EarlyStillRuns);
}
