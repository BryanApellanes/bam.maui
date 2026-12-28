using Bam.DependencyInjection;
using Bam.Maui.Accounts;
using Bam.Maui.Tests.TestClasses;
using Bam.Protocol.Accounts;
using Bam.Test;

namespace Bam.Maui.Tests.Unit;

/// <summary>
/// The pieces relay pairing's conversations keep and sign with (bam.maui#157): the new device's stored joins, the
/// existing device's stored adds with their chains, and <c>remove-device</c> for a listed device. Runs over the real
/// pairing steps, appender and verifier.
/// </summary>
[UnitTestMenu("PendingPairing Should", Selector = "ppair")]
public class PendingPairingShould : UnitTestMenuContainer
{
    private static readonly Uri Server = new Uri("https://dev.whoiam.is/");

    public PendingPairingShould(ServiceRegistry serviceRegistry) : base(serviceRegistry) { }

    [UnitTest]
    public void KeepSeveralJoinsAndGiveEachBackAsItWasSaved()
    {
        When.A<PendingPairingShould>("saves two joins, says yes on one, reads them back, removes one and finds an unreadable one left alone", () => this, _ =>
        {
            using HardwareLikeStore first = new HardwareLikeStore();
            using HardwareLikeStore second = new HardwareLikeStore();
            ManualClock clock = new ManualClock();
            AccountProfile origin = Create(first);
            Paired paired = Pair(first, second, origin, clock);
            InMemorySecureValueStore secure = new InMemorySecureValueStore();
            PendingJoinStore store = new PendingJoinStore(secure);
            RelayPairingLink link = RelayPairingLink.ForRequester(Server, "link-1", "the-link-secret");
            PendingJoinRecord one = PendingJoinRecord.For(PendingPairingIds.New(), paired.Pending, link, paired.Challenge, paired.Code, clock.GetUtcNow());
            clock.Advance(TimeSpan.FromSeconds(5));
            PendingJoinRecord two = PendingJoinRecord.For(PendingPairingIds.New(), paired.Pending, null, paired.Challenge, paired.Code, clock.GetUtcNow());
            store.SaveAsync(two).GetAwaiter().GetResult();
            store.SaveAsync(one).GetAwaiter().GetResult();
            store.SaveAsync(one with { SaidYesUtc = clock.GetUtcNow() }).GetAwaiter().GetResult();
            IReadOnlyList<PendingJoinRecord> both = store.ListAsync().GetAwaiter().GetResult();

            PendingJoin? back = both[0].ToPendingJoin();
            RelayPairingLink? backLink = both[0].Link();
            string described = both[0].ToString();

            secure.SetAsync("bam.accounts.pairing.join." + two.Id, "{not json").GetAwaiter().GetResult();
            IReadOnlyList<PendingJoinRecord> withBroken = store.ListAsync().GetAwaiter().GetResult();
            bool brokenKept = secure.GetAsync("bam.accounts.pairing.join." + two.Id).GetAwaiter().GetResult() is not null;
            bool removed = store.RemoveAsync(one.Id).GetAwaiter().GetResult();
            bool removedAgain = store.RemoveAsync(one.Id).GetAwaiter().GetResult();
            int left = store.ListAsync().GetAwaiter().GetResult().Count;
            bool badId = Throws(() => store.SaveAsync(one with { Id = "../escape" }).GetAwaiter().GetResult());
            return new JoinStoreOutcome(both, back, paired.Pending, backLink, described, withBroken.Count, brokenKept, removed, removedAgain, left, badId);
        })
        .TheTest
        .ShouldPass<JoinStoreOutcome>((because, outcome) =>
        {
            because.ItsTrue("both joins are kept, oldest first: " + outcome.Both.Count, outcome.Both.Count == 2 && outcome.Both[0].CreatedUtc < outcome.Both[1].CreatedUtc);
            because.ItsTrue("saving one again replaced it, with its yes", outcome.Both[0].SaidYesUtc is not null && outcome.Both[1].SaidYesUtc is null);
            because.ItsTrue("the stored join is the one the pairing made", outcome.Back is not null && outcome.Back.DeviceKey == outcome.Original.DeviceKey
                && outcome.Back.RequestKey == outcome.Original.RequestKey && outcome.Back.DeviceFingerprint == outcome.Original.DeviceFingerprint
                && outcome.Back.Secret.SequenceEqual(outcome.Original.Secret) && outcome.Back.Request.ToText() == outcome.Original.Request.ToText()
                && outcome.Back.Invite == outcome.Original.Invite);
            because.ItsTrue("its link comes back with the secret, and a face-to-face join has none", outcome.BackLink is not null && outcome.BackLink.HasSecret
                && outcome.BackLink.LinkId == "link-1" && outcome.Both[1].Link() is null);
            because.ItsTrue("the description shows no secret, reveal or code: " + outcome.Described, !outcome.Described.Contains("the-link-secret", StringComparison.Ordinal)
                && !outcome.Described.Contains("bam-reveal", StringComparison.Ordinal) && !outcome.Described.Replace(outcome.Both[0].Id, string.Empty, StringComparison.Ordinal).Contains(outcome.Both[0].Code, StringComparison.Ordinal));
            because.ItsTrue("an unreadable record is left out and left in place", outcome.WithBroken == 1 && outcome.BrokenKept);
            because.ItsTrue("removing says whether it was there", outcome.Removed && !outcome.RemovedAgain && outcome.Left == 0);
            because.ItsTrue("an id that isn't one the store makes is refused", outcome.BadId);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void KeepEachAddWithItsChainAndChangeOnlyWhatWasSent()
    {
        When.A<PendingPairingShould>("saves two adds with their chains, marks one sent, loses one chain file, and removes one", () => this, _ =>
        {
            using HardwareLikeStore first = new HardwareLikeStore();
            using HardwareLikeStore second = new HardwareLikeStore();
            ManualClock clock = new ManualClock();
            AccountProfile origin = Create(first);
            Paired paired = Pair(first, second, origin, clock);
            InMemorySecureValueStore secure = new InMemorySecureValueStore();
            InMemoryAppFileStore files = new InMemoryAppFileStore();
            PendingAddStore store = new PendingAddStore(secure, files);
            PendingAddRecord one = new PendingAddRecord { Id = PendingPairingIds.New(), AccountId = origin.AccountId, Endpoint = Server.AbsoluteUri, LinkId = "link-2",
                DeviceFingerprint = paired.Pending.DeviceFingerprint, CreatedUtc = clock.GetUtcNow() };
            clock.Advance(TimeSpan.FromSeconds(5));
            PendingAddRecord two = one with { Id = PendingPairingIds.New(), Endpoint = null, LinkId = null, CreatedUtc = clock.GetUtcNow() };
            store.SaveAsync(one, paired.Added.Profile.Chain).GetAwaiter().GetResult();
            store.SaveAsync(two, origin.Chain).GetAwaiter().GetResult();
            store.UpdateAsync(one with { AddedSent = true, PairedReadUtc = clock.GetUtcNow() }).GetAwaiter().GetResult();
            IReadOnlyList<PendingAdd> both = store.ListAsync().GetAwaiter().GetResult();

            bool unknown = Throws(() => store.UpdateAsync(one with { Id = PendingPairingIds.New() }).GetAwaiter().GetResult());
            files.DeleteAsync("pairing-add-" + two.Id + ".chain").GetAwaiter().GetResult();
            IReadOnlyList<PendingAdd> lostChain = store.ListAsync().GetAwaiter().GetResult();
            bool removed = store.RemoveAsync(one.Id).GetAwaiter().GetResult();
            IReadOnlyList<string> chainFiles = files.ListAsync("pairing-add-").GetAwaiter().GetResult();
            return new AddStoreOutcome(both, paired.Added.Profile.Chain, origin.Chain, unknown, lostChain, removed, chainFiles, store.ListAsync().GetAwaiter().GetResult().Count);
        })
        .TheTest
        .ShouldPass<AddStoreOutcome>((because, outcome) =>
        {
            because.ItsTrue("both adds are kept, oldest first: " + outcome.Both.Count, outcome.Both.Count == 2 && outcome.Both[0].Record.CreatedUtc < outcome.Both[1].Record.CreatedUtc);
            because.ItsTrue("each comes back with its own chain", outcome.Both[0].Chain?.NextPrev == outcome.SignedChain.NextPrev
                && outcome.Both[1].Chain?.NextPrev == outcome.OriginChain.NextPrev);
            because.ItsTrue("the update changed what was sent and kept the chain", outcome.Both[0].Record.AddedSent && outcome.Both[0].Record.PairedReadUtc is not null
                && outcome.Both[0].Chain is not null && !outcome.Both[1].Record.AddedSent);
            because.ItsTrue("an update with no saved add is refused", outcome.UnknownRefused);
            because.ItsTrue("a lost chain file leaves the record, with no chain", outcome.LostChain.Count == 2 && outcome.LostChain[1].Chain is null);
            because.ItsTrue("removing takes the record and its chain file", outcome.Removed && outcome.ChainFiles.Count == 0 && outcome.Left == 1);
            because.ItsTrue("the face-to-face add has no link, the other has its link", outcome.Both[1].Record.Link() is null && outcome.Both[0].Record.Link()?.LinkId == "link-2"
                && outcome.Both[0].Record.Link()?.HasSecret == false);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void SignRemoveDeviceForAListedDeviceAndSettleOneThatIsGone()
    {
        When.A<PendingPairingShould>("adds a second phone, cancels a removal, removes it, then asks again on the new chain", () => this, _ =>
        {
            using HardwareLikeStore first = new HardwareLikeStore();
            using HardwareLikeStore second = new HardwareLikeStore();
            ManualClock clock = new ManualClock();
            AccountProfile origin = Create(first);
            Paired paired = Pair(first, second, origin, clock);
            AccountDeviceRemoval removal = new AccountDeviceRemoval(new AccountKeyChainAppender(AccountKit.Verifier(ProcessModes.Dev), first), AccountKit.Verifier(ProcessModes.Dev));

            using CancellationTokenSource cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            DeviceRemoval cancel = removal.RemoveAsync(paired.Added.Profile, paired.Pending.DeviceFingerprint, null, cancelled.Token).GetAwaiter().GetResult();
            DeviceRemoval removed = removal.RemoveAsync(paired.Added.Profile, paired.Pending.DeviceFingerprint).GetAwaiter().GetResult();
            AccountProfile after = ((DeviceRemoval.Removed)removed).Profile;
            AccountKeyVerification.Verified state = (AccountKeyVerification.Verified)AccountKit.Verifier(ProcessModes.Dev).Verify(after.Chain);
            DeviceRemoval again = removal.RemoveAsync(after, paired.Pending.DeviceFingerprint).GetAwaiter().GetResult();
            DeviceRemoval stale = removal.RemoveAsync(origin with { Chain = new AccountKeyChain(new[] { new byte[] { 1, 2, 3 } }) }, paired.Pending.DeviceFingerprint).GetAwaiter().GetResult();
            JoinCompletion onSecond = Pairing(second, clock).CompleteJoin(paired.Pending, after.Chain);
            return new RemovalOutcome(cancel, removed, state.State.Devices.ContainsKey(paired.Pending.DeviceFingerprint), state.State.Devices.Count, again, stale, onSecond);
        })
        .TheTest
        .ShouldPass<RemovalOutcome>((because, outcome) =>
        {
            because.ItsTrue("a cancelled removal signs nothing and can be tried again: " + outcome.Cancel, outcome.Cancel is DeviceRemoval.DeviceKeyFailed failed
                && failed.Error.Category == Bam.Encryption.DeviceKeys.DeviceKeyErrorCategory.Cancelled);
            because.ItsTrue("the removal signs remove-device, and the chain no longer lists the device", outcome.Removed is DeviceRemoval.Removed && !outcome.StillListed && outcome.DevicesLeft == 1);
            because.ItsTrue("asking again on the new chain settles it without signing: " + outcome.Again, outcome.Again is DeviceRemoval.NotListed);
            because.ItsTrue("a chain that can't be read is refused: " + outcome.Stale, outcome.Stale is DeviceRemoval.Rejected);
            because.ItsTrue("the removed device doesn't find itself on the chain: " + outcome.OnSecond, outcome.OnSecond is JoinCompletion.NotYet);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    private static AccountProfile Create(HardwareLikeStore keys)
        => ((AccountCreation.Created)AccountKit.Service(keys, ProcessModes.Dev).CreateAsync(DeviceKind.Phone).GetAwaiter().GetResult()).Profile;

    private static DevicePairing Pairing(HardwareLikeStore keys, TimeProvider clock)
        => new DevicePairing(keys, new AccountKeyChainAppender(AccountKit.Verifier(ProcessModes.Dev), keys), AccountKit.Verifier(ProcessModes.Dev), new AccountKeyServiceOptions { Level = ProcessModes.Dev }, clock);

    // The four messages, face to face: the second device's join and the first device's add.
    private static Paired Pair(HardwareLikeStore first, HardwareLikeStore second, AccountProfile origin, ManualClock clock)
    {
        DevicePairing onFirst = Pairing(first, clock);
        DevicePairing onSecond = Pairing(second, clock);
        DeviceInvite invite = onFirst.CreateInvite(origin);
        JoinStart.Started started = (JoinStart.Started)onSecond.JoinAsync(invite, DeviceKind.Phone, "Join the account").GetAwaiter().GetResult();
        CommitmentAcceptance.Challenged challenged = (CommitmentAcceptance.Challenged)onFirst.AcceptCommitment(origin, started.Commitment);
        JoinRevealing.Revealed revealed = (JoinRevealing.Revealed)onSecond.Reveal(started.Pending, challenged.Challenge);
        DeviceAddition.Added added = (DeviceAddition.Added)onFirst.AddDeviceAsync(origin, revealed.Reveal, revealed.VerificationCode, "Add a device").GetAwaiter().GetResult();
        return new Paired(started.Pending, challenged.Challenge, revealed.VerificationCode, added);
    }

    private static bool Throws(Action action)
    {
        try
        {
            action();
            return false;
        }
        catch (ArgumentException)
        {
            return true;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed record Paired(PendingJoin Pending, JoinChallenge Challenge, string Code, DeviceAddition.Added Added);

    private sealed record JoinStoreOutcome(IReadOnlyList<PendingJoinRecord> Both, PendingJoin? Back, PendingJoin Original, RelayPairingLink? BackLink, string Described,
        int WithBroken, bool BrokenKept, bool Removed, bool RemovedAgain, int Left, bool BadId);

    private sealed record AddStoreOutcome(IReadOnlyList<PendingAdd> Both, AccountKeyChain SignedChain, AccountKeyChain OriginChain, bool UnknownRefused,
        IReadOnlyList<PendingAdd> LostChain, bool Removed, IReadOnlyList<string> ChainFiles, int Left);

    private sealed record RemovalOutcome(DeviceRemoval Cancel, DeviceRemoval Removed, bool StillListed, int DevicesLeft, DeviceRemoval Again, DeviceRemoval Stale, JoinCompletion OnSecond);
}
