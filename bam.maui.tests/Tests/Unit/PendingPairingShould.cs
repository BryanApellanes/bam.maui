using Bam.DependencyInjection;
using Bam.Encryption.DeviceKeys;
using Bam.Maui.Accounts;
using Bam.Maui.Tests.TestClasses;
using Bam.Protocol.Accounts;
using Bam.Test;

namespace Bam.Maui.Tests.Unit;

/// <summary>
/// The pieces relay pairing's conversations keep and sign with (bam.maui#157): the new device's stored joins, the
/// existing device's stored adds with their chains, and <c>remove-device</c> for another listed device. Runs over the
/// real pairing steps, appender and verifier, and over secure stores that are slow or stop between writes.
/// </summary>
[UnitTestMenu("PendingPairing Should", Selector = "ppair")]
public class PendingPairingShould : UnitTestMenuContainer
{
    private static readonly Uri Server = new Uri("https://dev.whoiam.is/");

    public PendingPairingShould(ServiceRegistry serviceRegistry) : base(serviceRegistry) { }

    [UnitTest]
    public void KeepSeveralJoinsAndGiveEachBackAsItWasSaved()
    {
        When.A<PendingPairingShould>("saves two joins, says yes on one, reads them back and removes one", () => this, _ =>
        {
            using HardwareLikeStore first = new HardwareLikeStore();
            using HardwareLikeStore second = new HardwareLikeStore();
            ManualClock clock = new ManualClock();
            Paired paired = Pair(first, second, Create(first), clock);
            PendingJoinStore store = new PendingJoinStore(new InMemorySecureValueStore(), ProcessModes.Dev);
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
            bool removed = store.RemoveAsync(one.Id).GetAwaiter().GetResult();
            bool removedAgain = store.RemoveAsync(one.Id).GetAwaiter().GetResult();
            int left = store.ListAsync().GetAwaiter().GetResult().Count;
            bool badId = Throws(() => store.SaveAsync(one with { Id = "../escape" }).GetAwaiter().GetResult());
            return new JoinStoreOutcome(both, back, paired.Pending, backLink, described, removed, removedAgain, left, badId);
        })
        .TheTest
        .ShouldPass<JoinStoreOutcome>((because, outcome) =>
        {
            because.ItsTrue("both joins are kept, oldest first: " + outcome.Both.Count, outcome.Both.Count == 2 && outcome.Both[0].CreatedUtc < outcome.Both[1].CreatedUtc);
            because.ItsTrue("saving one again replaced it, with its yes and this app's version", outcome.Both[0].SaidYesUtc is not null && outcome.Both[1].SaidYesUtc is null
                && outcome.Both[0].Version == PendingPairingStore<PendingJoinRecord>.CurrentVersion);
            because.ItsTrue("the stored join is the one the pairing made", outcome.Back is not null && outcome.Back.DeviceKey == outcome.Original.DeviceKey
                && outcome.Back.RequestKey == outcome.Original.RequestKey && outcome.Back.DeviceFingerprint == outcome.Original.DeviceFingerprint
                && outcome.Back.Secret.SequenceEqual(outcome.Original.Secret) && outcome.Back.Request.ToText() == outcome.Original.Request.ToText()
                && outcome.Back.Invite == outcome.Original.Invite);
            because.ItsTrue("its link comes back with the secret, and a face-to-face join has none", outcome.BackLink is not null && outcome.BackLink.HasSecret
                && outcome.BackLink.LinkId == "link-1" && outcome.Both[1].Link() is null);
            because.ItsTrue("the description shows no secret, reveal or code: " + outcome.Described, !outcome.Described.Contains("the-link-secret", StringComparison.Ordinal)
                && !outcome.Described.Contains("bam-reveal", StringComparison.Ordinal)
                && !outcome.Described.Replace(outcome.Both[0].Id, string.Empty, StringComparison.Ordinal).Contains(outcome.Both[0].Code, StringComparison.Ordinal));
            because.ItsTrue("removing says whether it was there", outcome.Removed && !outcome.RemovedAgain && outcome.Left == 1);
            because.ItsTrue("an id that isn't one the store makes is refused", outcome.BadId);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void KeepEveryRecordWhenInstancesOverlapOrAWriteStops()
    {
        When.A<PendingPairingShould>("saves from two instances at once over a slow store, stops between writes, and saves a newer app's record", () => this, _ =>
        {
            PausingSecureStore slow = new PausingSecureStore();
            PendingJoinRecord a = Join();
            PendingJoinRecord b = Join();
            Task first = new PendingJoinStore(slow, ProcessModes.Dev).SaveAsync(a);
            Task second = new PendingJoinStore(slow, ProcessModes.Dev).SaveAsync(b);
            Task.WaitAll(first, second);
            int together = new PendingJoinStore(slow, ProcessModes.Dev).ListAsync().GetAwaiter().GetResult().Count;

            PausingSecureStore stopping = new PausingSecureStore();
            PendingJoinStore store = new PendingJoinStore(stopping, ProcessModes.Dev);
            PendingJoinRecord kept = Join() with { LinkSecret = "secret-of-kept" };
            store.SaveAsync(kept).GetAwaiter().GetResult();
            PendingJoinRecord stopped = Join() with { LinkSecret = "secret-of-stopped" };
            stopping.FailSetWhen = key => key.EndsWith("." + stopped.Id, StringComparison.Ordinal);
            bool saveStopped = Throws(() => store.SaveAsync(stopped).GetAwaiter().GetResult());
            stopping.FailSetWhen = null;
            int afterStoppedSave = store.ListAsync().GetAwaiter().GetResult().Count;
            store.SaveAsync(stopped).GetAwaiter().GetResult();
            int afterRetry = store.ListAsync().GetAwaiter().GetResult().Count;
            stopping.FailSetWhen = key => key.EndsWith("joins", StringComparison.Ordinal) || key.EndsWith("joins.backup", StringComparison.Ordinal);
            bool removeStopped = Throws(() => store.RemoveAsync(stopped.Id).GetAwaiter().GetResult());
            stopping.FailSetWhen = null;
            bool secretGone = !stopping.Values().Any(value => value.Contains("secret-of-stopped", StringComparison.Ordinal));
            int afterStoppedRemove = store.ListAsync().GetAwaiter().GetResult().Count;

            PendingJoinRecord newer = Join();
            store.SaveAsync(newer).GetAwaiter().GetResult();
            string key = "bam.accounts.dev.pairing.join." + newer.Id;
            stopping.SetAsync(key, "{\"Version\":99,\"Id\":\"" + newer.Id + "\"}").GetAwaiter().GetResult();
            IReadOnlyList<string> unreadable = store.ListUnreadableAsync().GetAwaiter().GetResult();
            bool overwriteRefused = Throws(() => store.SaveAsync(newer).GetAwaiter().GetResult());
            bool newerKept = stopping.GetAsync(key).GetAwaiter().GetResult()!.Contains("99", StringComparison.Ordinal);
            bool cleared = store.RemoveAsync(newer.Id).GetAwaiter().GetResult() && store.ListUnreadableAsync().GetAwaiter().GetResult().Count == 0;
            return new OverlapOutcome(together, saveStopped, afterStoppedSave, afterRetry, removeStopped, secretGone, afterStoppedRemove, unreadable, newer.Id, overwriteRefused, newerKept, cleared);
        })
        .TheTest
        .ShouldPass<OverlapOutcome>((because, outcome) =>
        {
            because.ItsTrue("two instances saving at once both keep their record: " + outcome.Together, outcome.Together == 2);
            because.ItsTrue("a save that stops before its record leaves nothing listed, and saving again works", outcome.SaveStopped && outcome.AfterStoppedSave == 1 && outcome.AfterRetry == 2);
            because.ItsTrue("a removal that stops before unlisting has already removed the record and its secret", outcome.RemoveStopped && outcome.SecretGone && outcome.AfterStoppedRemove == 1);
            because.ItsTrue("a newer app's record is listed as unreadable, not overwritten, and can be removed", outcome.Unreadable.SequenceEqual(new[] { outcome.NewerId })
                && outcome.OverwriteRefused && outcome.NewerKept && outcome.Cleared);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void RecoverADamagedIndexAndKeepLevelsApart()
    {
        When.A<PendingPairingShould>("damages one index copy, then both, writes null, and saves at two levels over one store", () => this, _ =>
        {
            InMemorySecureValueStore secure = new InMemorySecureValueStore();
            PendingJoinStore store = new PendingJoinStore(secure, ProcessModes.Dev);
            PendingJoinRecord a = Join();
            PendingJoinRecord b = Join();
            store.SaveAsync(a).GetAwaiter().GetResult();
            store.SaveAsync(b).GetAwaiter().GetResult();
            secure.SetAsync("bam.accounts.dev.pairing.joins", "{not json").GetAwaiter().GetResult();
            int fromBackup = store.ListAsync().GetAwaiter().GetResult().Count;
            bool readBackupNotText = secure.GetAsync("bam.accounts.dev.pairing.joins.damaged").GetAwaiter().GetResult() is null;
            secure.SetAsync("bam.accounts.dev.pairing.joins", "[\"" + a.Id + "\",").GetAwaiter().GetResult();
            secure.SetAsync("bam.accounts.dev.pairing.joins.backup", "garbage " + b.Id).GetAwaiter().GetResult();
            int recovered = store.ListAsync().GetAwaiter().GetResult().Count;
            secure.SetAsync("bam.accounts.dev.pairing.joins", "null").GetAwaiter().GetResult();
            PendingJoinRecord c = Join();
            store.SaveAsync(c).GetAwaiter().GetResult();
            int afterNull = store.ListAsync().GetAwaiter().GetResult().Count;

            PendingJoinStore prod = new PendingJoinStore(secure, ProcessModes.Prod);
            prod.SaveAsync(Join()).GetAwaiter().GetResult();
            int devSees = store.ListAsync().GetAwaiter().GetResult().Count;
            int prodSees = prod.ListAsync().GetAwaiter().GetResult().Count;
            return new IndexOutcome(fromBackup, readBackupNotText, recovered, afterNull, devSees, prodSees);
        })
        .TheTest
        .ShouldPass<IndexOutcome>((because, outcome) =>
        {
            because.ItsTrue("a damaged primary index reads from its backup: " + outcome.FromBackup, outcome.FromBackup == 2
                && outcome.ReadBackupNotText);
            because.ItsTrue("with both copies damaged, the ids in them that still have a record come back: " + outcome.Recovered, outcome.Recovered == 2);
            because.ItsTrue("an index holding null is damaged, not empty: its backup is used, so a later save hides nothing: " + outcome.AfterNull, outcome.AfterNull == 3);
            because.ItsTrue("a prod build doesn't see dev joins, nor dev prod ones: " + outcome.DevSees + "/" + outcome.ProdSees, outcome.DevSees == 3 && outcome.ProdSees == 1);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void KeepEachAddWithTheChainItsRecordNames()
    {
        When.A<PendingPairingShould>("saves adds, marks one sent, swaps and rolls back chain files, and stops a save before its record", () => this, _ =>
        {
            using HardwareLikeStore first = new HardwareLikeStore();
            using HardwareLikeStore second = new HardwareLikeStore();
            ManualClock clock = new ManualClock();
            AccountProfile origin = Create(first);
            Paired paired = Pair(first, second, origin, clock);
            AccountKeyChain signed = paired.Added.Profile.Chain;
            PausingSecureStore secure = new PausingSecureStore();
            InMemoryAppFileStore files = new InMemoryAppFileStore();
            PendingAddStore store = new PendingAddStore(secure, files, ProcessModes.Dev);
            PendingAddRecord one = new PendingAddRecord { Id = PendingPairingIds.New(), AccountId = origin.AccountId, Endpoint = Server.AbsoluteUri, LinkId = "link-2",
                DeviceFingerprint = paired.Pending.DeviceFingerprint, CreatedUtc = clock.GetUtcNow() };
            clock.Advance(TimeSpan.FromSeconds(5));
            PendingAddRecord two = one with { Id = PendingPairingIds.New(), Endpoint = null, LinkId = null, CreatedUtc = clock.GetUtcNow() };
            store.SaveAsync(one, signed).GetAwaiter().GetResult();
            store.SaveAsync(two, signed).GetAwaiter().GetResult();
            store.UpdateAsync(one with { AddedSent = true, PairedReadUtc = clock.GetUtcNow(), ChainLength = 1, ChainHead = "forged", AccountId = "other" }).GetAwaiter().GetResult();
            IReadOnlyList<PendingAdd> both = store.ListAsync().GetAwaiter().GetResult();
            bool unknown = Throws(() => store.UpdateAsync(one with { Id = PendingPairingIds.New() }).GetAwaiter().GetResult());

            // Replace two's file with the older chain of the same account, under two's name.
            string twoFile = files.ListAsync("pairing-add-dev-" + two.Id + "-").GetAwaiter().GetResult().Single();
            byte[] older = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(origin.Chain.Envelopes.Select(Convert.ToBase64String).ToList());
            files.WriteAsync(twoFile, older).GetAwaiter().GetResult();
            AccountKeyChain? swapped = store.ListAsync().GetAwaiter().GetResult().Single(add => add.Record.Id == two.Id).Chain;

            // A first save that stops before its record leaves no chain file; a replacing save that stops keeps the old chain.
            PendingAddRecord three = one with { Id = PendingPairingIds.New() };
            secure.FailSetWhen = key => key.EndsWith("." + three.Id, StringComparison.Ordinal) || key.EndsWith("." + one.Id, StringComparison.Ordinal);
            bool firstStopped = Throws(() => store.SaveAsync(three, signed).GetAwaiter().GetResult());
            bool replaceStopped = Throws(() => store.SaveAsync(one, origin.Chain).GetAwaiter().GetResult());
            secure.FailSetWhen = null;
            int threeFiles = files.ListAsync("pairing-add-dev-" + three.Id + "-").GetAwaiter().GetResult().Count;
            AccountKeyChain? oneAfter = store.ListAsync().GetAwaiter().GetResult().Single(add => add.Record.Id == one.Id).Chain;
            bool removed = store.RemoveAsync(one.Id).GetAwaiter().GetResult();
            int oneFiles = files.ListAsync("pairing-add-dev-" + one.Id + "-").GetAwaiter().GetResult().Count;
            return new AddStoreOutcome(both, signed, origin.AccountId, unknown, swapped, firstStopped, replaceStopped, threeFiles, oneAfter, removed, oneFiles);
        })
        .TheTest
        .ShouldPass<AddStoreOutcome>((because, outcome) =>
        {
            because.ItsTrue("both adds are kept, oldest first, each with its chain", outcome.Both.Count == 2 && outcome.Both[0].Record.CreatedUtc < outcome.Both[1].Record.CreatedUtc
                && outcome.Both.All(add => add.Chain?.NextPrev == outcome.Signed.NextPrev));
            because.ItsTrue("the record names its chain by length and head", outcome.Both.All(add => add.Record.ChainLength == outcome.Signed.NextSeq && add.Record.ChainHead == outcome.Signed.NextPrev));
            because.ItsTrue("an update changes what was sent, and keeps the chain, its anchor and the account", outcome.Both[0].Record.AddedSent && outcome.Both[0].Record.PairedReadUtc is not null
                && outcome.Both[0].Record.ChainHead == outcome.Signed.NextPrev && outcome.Both[0].Record.AccountId == outcome.AccountId && outcome.Both[0].Chain is not null);
            because.ItsTrue("an update with no saved add is refused", outcome.UnknownRefused);
            because.ItsTrue("a chain file that isn't the one the record names isn't returned", outcome.Swapped is null);
            because.ItsTrue("a first save that stops before its record leaves no chain file", outcome.FirstStopped && outcome.ThreeFiles == 0);
            because.ItsTrue("a replacing save that stops keeps the chain the old record names", outcome.ReplaceStopped && outcome.OneAfter?.NextPrev == outcome.Signed.NextPrev);
            because.ItsTrue("removing takes the record and its chain files", outcome.Removed && outcome.OneFiles == 0);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void PinEveryWriteOrderAndRefusal()
    {
        When.A<PendingPairingShould>("fails index writes during saves and removals, saves over a newer add, swaps in a same-length chain and leaves a stray chain file", () => this, _ =>
        {
            PausingSecureStore joinSecure = new PausingSecureStore();
            PendingJoinStore joins = new PendingJoinStore(joinSecure, ProcessModes.Dev);
            PendingJoinRecord secretJoin = Join() with { LinkSecret = "secret-of-unlisted" };
            joinSecure.FailSetWhen = key => key.EndsWith(".pairing.joins", StringComparison.Ordinal) || key.EndsWith(".pairing.joins.backup", StringComparison.Ordinal);
            bool joinSaveStopped = Throws(() => joins.SaveAsync(secretJoin).GetAwaiter().GetResult());
            joinSecure.FailSetWhen = null;
            bool joinSecretNowhere = !joinSecure.Values().Any(value => value.Contains("secret-of-unlisted", StringComparison.Ordinal));

            using HardwareLikeStore first = new HardwareLikeStore();
            using HardwareLikeStore second = new HardwareLikeStore();
            using HardwareLikeStore third = new HardwareLikeStore();
            using HardwareLikeStore fourth = new HardwareLikeStore();
            ManualClock clock = new ManualClock();
            AccountProfile origin = Create(first);
            Paired paired = Pair(first, second, origin, clock);
            AccountKeyChain signed = paired.Added.Profile.Chain;
            AccountKeyChain sameLength = Pair(third, fourth, Create(third), clock).Added.Profile.Chain;
            PausingSecureStore secure = new PausingSecureStore();
            InMemoryAppFileStore files = new InMemoryAppFileStore();
            PendingAddStore adds = new PendingAddStore(secure, files, ProcessModes.Dev);
            PendingAddRecord add = new PendingAddRecord { Id = PendingPairingIds.New(), AccountId = origin.AccountId, DeviceFingerprint = paired.Pending.DeviceFingerprint, CreatedUtc = clock.GetUtcNow() };
            Func<string, bool> addIndex = key => key.EndsWith(".pairing.adds", StringComparison.Ordinal) || key.EndsWith(".pairing.adds.backup", StringComparison.Ordinal);

            secure.FailSetWhen = addIndex;
            bool addSaveStopped = Throws(() => adds.SaveAsync(add, signed).GetAwaiter().GetResult());
            secure.FailSetWhen = null;
            bool addSaveLeftNothing = secure.GetAsync("bam.accounts.dev.pairing.add." + add.Id).GetAwaiter().GetResult() is null
                && files.ListAsync("pairing-add-dev-" + add.Id).GetAwaiter().GetResult().Count == 0;

            adds.SaveAsync(add, signed).GetAwaiter().GetResult();
            string addFile = files.ListAsync("pairing-add-dev-" + add.Id + "-").GetAwaiter().GetResult().Single();
            files.WriteAsync(addFile, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(sameLength.Envelopes.Select(Convert.ToBase64String).ToList())).GetAwaiter().GetResult();
            AccountKeyChain? sameLengthRead = adds.ListAsync().GetAwaiter().GetResult().Single().Chain;

            secure.FailSetWhen = addIndex;
            bool addRemoveStopped = Throws(() => adds.RemoveAsync(add.Id).GetAwaiter().GetResult());
            secure.FailSetWhen = null;
            bool addRemoveTookRecordAndFiles = secure.GetAsync("bam.accounts.dev.pairing.add." + add.Id).GetAwaiter().GetResult() is null
                && files.ListAsync("pairing-add-dev-" + add.Id).GetAwaiter().GetResult().Count == 0;

            PendingAddRecord newer = add with { Id = PendingPairingIds.New() };
            adds.SaveAsync(newer, signed).GetAwaiter().GetResult();
            string newerKey = "bam.accounts.dev.pairing.add." + newer.Id;
            secure.SetAsync(newerKey, "{\"Version\":99,\"Id\":\"" + newer.Id + "\"}").GetAwaiter().GetResult();
            bool newerRefused = Throws(() => adds.SaveAsync(newer, signed).GetAwaiter().GetResult());
            bool newerKept = secure.GetAsync(newerKey).GetAwaiter().GetResult()!.Contains("99", StringComparison.Ordinal);

            string stray = "pairing-add-dev-" + PendingPairingIds.New() + "-2-0123456789abcdef.chain";
            files.WriteAsync(stray, new byte[] { 1 }).GetAwaiter().GetResult();
            adds.ListAsync().GetAwaiter().GetResult();
            bool straySwept = files.ReadAsync(stray).GetAwaiter().GetResult() is null;
            bool newerFilesKept = files.ListAsync("pairing-add-dev-" + newer.Id).GetAwaiter().GetResult().Count == 1;
            return new OrderOutcome(joinSaveStopped, joinSecretNowhere, addSaveStopped, addSaveLeftNothing, signed.NextSeq == sameLength.NextSeq, sameLengthRead,
                addRemoveStopped, addRemoveTookRecordAndFiles, newerRefused, newerKept, straySwept, newerFilesKept);
        })
        .TheTest
        .ShouldPass<OrderOutcome>((because, outcome) =>
        {
            because.ItsTrue("a join save whose index write fails throws and leaves its secret nowhere", outcome.JoinSaveStopped && outcome.JoinSecretNowhere);
            because.ItsTrue("an add save whose index write fails throws and leaves no record or chain file", outcome.AddSaveStopped && outcome.AddSaveLeftNothing);
            because.ItsTrue("another chain of the same length in the file isn't returned", outcome.SameLengthUsed && outcome.SameLengthRead is null);
            because.ItsTrue("an add removal stopped at the index write has already taken the record and its chain files", outcome.AddRemoveStopped && outcome.AddRemoveTookRecordAndFiles);
            because.ItsTrue("an add save over a newer app's record is refused and leaves it in place", outcome.NewerRefused && outcome.NewerKept);
            because.ItsTrue("listing clears a chain file whose id has no record, and keeps an unreadable record's files", outcome.StraySwept && outcome.NewerFilesKept);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void SignRemoveDeviceOnlyForAnotherListedDevice()
    {
        When.A<PendingPairingShould>("refuses this device, a chain for another account or level and a key it can't read, then removes the other device", () => this, _ =>
        {
            using HardwareLikeStore first = new HardwareLikeStore();
            using HardwareLikeStore second = new HardwareLikeStore();
            using HardwareLikeStore other = new HardwareLikeStore();
            ManualClock clock = new ManualClock();
            AccountProfile alone = Create(first);
            AccountDeviceRemoval removal = Removal(first);
            string selfPrint = first.GetAsync(alone.DeviceKey).GetAwaiter().GetResult().Value!.Fingerprint;
            int signsAtStart = first.Signs;
            DeviceRemoval selfAlone = removal.RemoveAsync(alone, selfPrint).GetAwaiter().GetResult();
            int refusedSigns = first.Signs - signsAtStart;

            Paired paired = Pair(first, second, alone, clock);
            int signsAfterPair = first.Signs;
            DeviceRemoval selfOfTwo = removal.RemoveAsync(paired.Added.Profile, selfPrint).GetAwaiter().GetResult();
            AccountProfile othersAccount = Create(other);
            DeviceRemoval wrongAccount = removal.RemoveAsync(paired.Added.Profile with { Chain = othersAccount.Chain }, paired.Pending.DeviceFingerprint).GetAwaiter().GetResult();
            DeviceRemoval wrongLevel = removal.RemoveAsync(paired.Added.Profile with { Level = ProcessModes.Prod }, paired.Pending.DeviceFingerprint).GetAwaiter().GetResult();
            first.ThrowAt = "get";
            DeviceRemoval keyUnread = removal.RemoveAsync(paired.Added.Profile, paired.Pending.DeviceFingerprint).GetAwaiter().GetResult();
            first.ThrowAt = null;
            refusedSigns += first.Signs - signsAfterPair;

            using CancellationTokenSource cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            DeviceRemoval cancel = removal.RemoveAsync(paired.Added.Profile, paired.Pending.DeviceFingerprint, null, cancelled.Token).GetAwaiter().GetResult();
            DeviceRemoval removed = removal.RemoveAsync(paired.Added.Profile, paired.Pending.DeviceFingerprint).GetAwaiter().GetResult();
            AccountProfile after = ((DeviceRemoval.Removed)removed).Profile;
            AccountKeyVerification.Verified state = (AccountKeyVerification.Verified)AccountKit.Verifier(ProcessModes.Dev).Verify(after.Chain);
            DeviceRemoval again = removal.RemoveAsync(after, paired.Pending.DeviceFingerprint).GetAwaiter().GetResult();
            DeviceRemoval broken = removal.RemoveAsync(alone with { Chain = new AccountKeyChain(new[] { new byte[] { 1, 2, 3 } }) }, paired.Pending.DeviceFingerprint).GetAwaiter().GetResult();
            JoinCompletion onSecond = Pairing(second, clock).CompleteJoin(paired.Pending, after.Chain);
            return new RemovalOutcome(selfAlone, selfOfTwo, wrongAccount, wrongLevel, keyUnread, refusedSigns, cancel, removed,
                state.State.Devices.ContainsKey(paired.Pending.DeviceFingerprint), state.State.Devices.ContainsKey(selfPrint), again, broken, onSecond);
        })
        .TheTest
        .ShouldPass<RemovalOutcome>((because, outcome) =>
        {
            because.ItsTrue("this device can't remove itself, alone: " + outcome.SelfAlone, outcome.SelfAlone is DeviceRemoval.Rejected);
            because.ItsTrue("nor with another device on the account: " + outcome.SelfOfTwo, outcome.SelfOfTwo is DeviceRemoval.Rejected);
            because.ItsTrue("another account's chain is refused: " + outcome.WrongAccount, outcome.WrongAccount is DeviceRemoval.Rejected);
            because.ItsTrue("a profile for another level is refused: " + outcome.WrongLevel, outcome.WrongLevel is DeviceRemoval.Rejected);
            because.ItsTrue("a key that can't be read is refused rather than guessed: " + outcome.KeyUnread, outcome.KeyUnread is DeviceRemoval.Rejected);
            because.ItsTrue("and none of those signed anything", outcome.RefusedSigns == 0);
            because.ItsTrue("a cancelled removal signs nothing and can be tried again: " + outcome.Cancel, outcome.Cancel is DeviceRemoval.DeviceKeyFailed failed
                && failed.Error.Category == DeviceKeyErrorCategory.Cancelled);
            because.ItsTrue("the removal takes the other device off the chain and keeps this one", outcome.Removed is DeviceRemoval.Removed && !outcome.OtherListed && outcome.SelfListed);
            because.ItsTrue("asking again on the new chain settles it without signing: " + outcome.Again, outcome.Again is DeviceRemoval.NotListed);
            because.ItsTrue("a chain that can't be read is refused: " + outcome.Broken, outcome.Broken is DeviceRemoval.Rejected);
            because.ItsTrue("the removed device doesn't find itself on the chain: " + outcome.OnSecond, outcome.OnSecond is JoinCompletion.NotYet);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    private static AccountProfile Create(HardwareLikeStore keys)
        => ((AccountCreation.Created)AccountKit.Service(keys, ProcessModes.Dev).CreateAsync(DeviceKind.Phone).GetAwaiter().GetResult()).Profile;

    private static DevicePairing Pairing(HardwareLikeStore keys, TimeProvider clock)
        => new DevicePairing(keys, new AccountKeyChainAppender(AccountKit.Verifier(ProcessModes.Dev), keys), AccountKit.Verifier(ProcessModes.Dev), new AccountKeyServiceOptions { Level = ProcessModes.Dev }, clock);

    private static AccountDeviceRemoval Removal(HardwareLikeStore keys)
        => new AccountDeviceRemoval(keys, new AccountKeyChainAppender(AccountKit.Verifier(ProcessModes.Dev), keys), AccountKit.Verifier(ProcessModes.Dev));

    // A join record with made-up values, for the store tests that don't need a real pairing.
    private static PendingJoinRecord Join()
        => new PendingJoinRecord { Id = PendingPairingIds.New(), Invite = "bam-invite.1.x", Reveal = "bam-reveal.1.x", Code = "123456", CreatedUtc = DateTimeOffset.UtcNow };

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
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException)
        {
            return true;
        }
    }

    // A secure store that yields on every call, so overlapping callers interleave, and can fail chosen writes.
    private sealed class PausingSecureStore : ISecureValueStore
    {
        private readonly Dictionary<string, string> _values = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly object _gate = new object();

        public Func<string, bool>? FailSetWhen { get; set; }

        public async Task<string?> GetAsync(string key)
        {
            await Task.Delay(1).ConfigureAwait(false);
            lock (_gate)
            {
                return _values.TryGetValue(key, out string? value) ? value : null;
            }
        }

        public async Task SetAsync(string key, string value)
        {
            await Task.Delay(1).ConfigureAwait(false);
            if (FailSetWhen?.Invoke(key) == true)
            {
                throw new IOException("The secure store stopped.");
            }
            lock (_gate)
            {
                _values[key] = value;
            }
        }

        public async Task<bool> RemoveAsync(string key)
        {
            await Task.Delay(1).ConfigureAwait(false);
            lock (_gate)
            {
                return _values.Remove(key);
            }
        }

        public IReadOnlyList<string> Values()
        {
            lock (_gate)
            {
                return _values.Values.ToList();
            }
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
        bool Removed, bool RemovedAgain, int Left, bool BadId);

    private sealed record OverlapOutcome(int Together, bool SaveStopped, int AfterStoppedSave, int AfterRetry, bool RemoveStopped, bool SecretGone, int AfterStoppedRemove,
        IReadOnlyList<string> Unreadable, string NewerId, bool OverwriteRefused, bool NewerKept, bool Cleared);

    private sealed record IndexOutcome(int FromBackup, bool ReadBackupNotText, int Recovered, int AfterNull, int DevSees, int ProdSees);

    private sealed record AddStoreOutcome(IReadOnlyList<PendingAdd> Both, AccountKeyChain Signed, string AccountId, bool UnknownRefused, AccountKeyChain? Swapped,
        bool FirstStopped, bool ReplaceStopped, int ThreeFiles, AccountKeyChain? OneAfter, bool Removed, int OneFiles);

    private sealed record OrderOutcome(bool JoinSaveStopped, bool JoinSecretNowhere, bool AddSaveStopped, bool AddSaveLeftNothing, bool SameLengthUsed,
        AccountKeyChain? SameLengthRead, bool AddRemoveStopped, bool AddRemoveTookRecordAndFiles, bool NewerRefused, bool NewerKept, bool StraySwept, bool NewerFilesKept);

    private sealed record RemovalOutcome(DeviceRemoval SelfAlone, DeviceRemoval SelfOfTwo, DeviceRemoval WrongAccount, DeviceRemoval WrongLevel, DeviceRemoval KeyUnread,
        int RefusedSigns, DeviceRemoval Cancel, DeviceRemoval Removed, bool OtherListed, bool SelfListed, DeviceRemoval Again, DeviceRemoval Broken, JoinCompletion OnSecond);
}
