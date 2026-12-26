using System.Text.Json.Nodes;
using Bam.DependencyInjection;
using Bam.Encryption.DeviceKeys;
using Bam.Maui.Accounts;
using Bam.Maui.Tests.TestClasses;
using Bam.Protocol.Accounts;
using Bam.Test;

namespace Bam.Maui.Tests.Unit;

/// <summary>
/// Keeping profiles between runs (bam.maui#36, <c>IProfileVault</c>): records round-trip, each level keeps its own,
/// a damaged or swapped record or key isn't trusted, a store failure isn't mistaken for bad data, a lost index is
/// rebuilt from the level's device keys, and a save never replaces a good record with one that won't load. Profiles
/// come from the real AccountKeyService over bam.protocol's appender and verifier.
/// </summary>
[UnitTestMenu("ProfileVault Should", Selector = "pvlt")]
public class ProfileVaultShould : UnitTestMenuContainer
{
    public ProfileVaultShould(ServiceRegistry serviceRegistry) : base(serviceRegistry) { }

    [UnitTest]
    public void SaveListAndLoadAProfile()
    {
        When.A<ProfileVaultShould>("saves a test-level profile twice, lists the level, and loads it back", () => this, _ =>
        {
            using HardwareLikeStore keys = new HardwareLikeStore();
            AccountProfile profile = Create(keys, ProcessModes.Test);
            InMemorySecureValueStore store = new InMemorySecureValueStore();
            ProfileVault vault = Vault(store, keys, ProcessModes.Test);
            vault.SaveAsync(profile).GetAwaiter().GetResult();
            vault.SaveAsync(profile).GetAwaiter().GetResult();
            ProfileList listed = vault.ListAsync().GetAwaiter().GetResult();
            ProfileLoad loaded = vault.LoadAsync(profile.AccountId).GetAwaiter().GetResult();
            AccountProfile? back = (loaded as ProfileLoad.Found)?.Profile;
            return new RoundTripOutcome(listed.AccountIds.ToList(), listed.State, profile.AccountId, loaded.GetType().Name,
                back is not null && back.AccountId == profile.AccountId && back.Level == profile.Level && back.DeviceKey == profile.DeviceKey
                    && back.RequestKey == profile.RequestKey && back.DeviceLabel == profile.DeviceLabel
                    && back.Chain.Envelopes.Count == profile.Chain.Envelopes.Count
                    && back.Chain.Envelopes.Zip(profile.Chain.Envelopes).All(pair => pair.First.AsSpan().SequenceEqual(pair.Second)),
                store.Keys.OrderBy(key => key, StringComparer.Ordinal).ToList(),
                vault.LoadAsync("0000").GetAwaiter().GetResult().GetType().Name);
        })
        .TheTest
        .ShouldPass<RoundTripOutcome>((because, outcome) =>
        {
            because.ItsTrue($"the level lists the account once, though saved twice ({string.Join(",", outcome.Listed)}, {outcome.State})", outcome.Listed.SequenceEqual(new[] { outcome.AccountId }) && outcome.State == ProfileListState.Listed);
            because.ItsTrue($"it loads ({outcome.Loaded})", outcome.Loaded == nameof(ProfileLoad.Found));
            because.ItsTrue("every field and the whole chain come back", outcome.SameProfile);
            because.ItsTrue($"the records sit under the level's prefix ({string.Join(",", outcome.Keys)})", outcome.Keys.SequenceEqual(new[] { "bam.accounts.test.index", "bam.accounts.test.index.backup", "bam.accounts.test.profile." + outcome.AccountId }));
            because.ItsTrue($"an unknown account isn't found ({outcome.Unknown})", outcome.Unknown == nameof(ProfileLoad.NotFound));
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void KeepEachLevelsProfilesApart()
    {
        When.A<ProfileVaultShould>("saves a dev profile and a test profile in one secure store", () => this, _ =>
        {
            using HardwareLikeStore keys = new HardwareLikeStore();
            AccountProfile dev = Create(keys, ProcessModes.Dev);
            AccountProfile test = Create(keys, ProcessModes.Test);
            InMemorySecureValueStore store = new InMemorySecureValueStore();
            ProfileVault devVault = Vault(store, keys, ProcessModes.Dev);
            ProfileVault testVault = Vault(store, keys, ProcessModes.Test);
            devVault.SaveAsync(dev).GetAwaiter().GetResult();
            testVault.SaveAsync(test).GetAwaiter().GetResult();
            bool refusedOtherLevel = Throws<ArgumentException>(() => devVault.SaveAsync(test).GetAwaiter().GetResult());
            return new LevelsOutcome(devVault.ListAsync().GetAwaiter().GetResult().AccountIds.ToList(), testVault.ListAsync().GetAwaiter().GetResult().AccountIds.ToList(),
                dev.AccountId, test.AccountId, devVault.LoadAsync(test.AccountId).GetAwaiter().GetResult().GetType().Name, refusedOtherLevel);
        })
        .TheTest
        .ShouldPass<LevelsOutcome>((because, outcome) =>
        {
            because.ItsTrue("each level lists only its own profile", outcome.DevList.SequenceEqual(new[] { outcome.DevId }) && outcome.TestList.SequenceEqual(new[] { outcome.TestId }));
            because.ItsTrue($"the dev vault can't see the test profile ({outcome.DevLoadsTest})", outcome.DevLoadsTest == nameof(ProfileLoad.NotFound));
            because.ItsTrue("and won't save one", outcome.RefusedOtherLevel);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void RefuseToTrustADamagedOrSwappedRecord()
    {
        When.A<ProfileVaultShould>("damages saved records and chain files in fifteen ways and loads each", () => this, _ =>
        {
            using HardwareLikeStore keys = new HardwareLikeStore();
            AccountProfile a = Create(keys, ProcessModes.Test);
            AccountProfile b = Create(keys, ProcessModes.Test);
            AccountProfile prod = Create(keys, ProcessModes.Prod);
            AccountProfile devProfile = Create(keys, ProcessModes.Dev);
            List<string> results = new List<string>();
            List<bool> leftInPlace = new List<bool>();
            foreach (Func<Saved, Saved, Saved> damage in Damages(a, b, prod, devProfile))
            {
                InMemorySecureValueStore store = new InMemorySecureValueStore();
                InMemoryAppFileStore files = FilesOf(store);
                ProfileVault vault = Vault(store, keys, ProcessModes.Test);
                vault.SaveAsync(a).GetAwaiter().GetResult();
                vault.SaveAsync(b).GetAwaiter().GetResult();
                Saved Read(AccountProfile profile)
                {
                    string record = store.GetAsync("bam.accounts.test.profile." + profile.AccountId).GetAwaiter().GetResult()!;
                    return new Saved(record, System.Text.Encoding.UTF8.GetString(files.ReadAsync(ChainFileName(ProcessModes.Test, profile.AccountId, record)).GetAwaiter().GetResult()!));
                }
                Saved damaged = damage(Read(a), Read(b));
                store.SetAsync("bam.accounts.test.profile." + a.AccountId, damaged.Record).GetAwaiter().GetResult();
                // The damaged chain goes in the file the damaged record names, if it names one.
                string? named = null;
                try
                {
                    named = ChainFileName(ProcessModes.Test, a.AccountId, damaged.Record);
                }
                catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or NullReferenceException or ArgumentException)
                {
                }
                if (named is not null)
                {
                    files.WriteAsync(named, System.Text.Encoding.UTF8.GetBytes(damaged.Chain)).GetAwaiter().GetResult();
                }
                ProfileLoad load = vault.LoadAsync(a.AccountId).GetAwaiter().GetResult();
                results.Add(load switch
                {
                    ProfileLoad.Unreadable unreadable => "Unreadable:" + unreadable.Reason,
                    ProfileLoad.ChainNeeded needed => "ChainNeeded:" + needed.Reason,
                    _ => load.GetType().Name
                });
                leftInPlace.Add(store.GetAsync("bam.accounts.test.profile." + a.AccountId).GetAwaiter().GetResult() == damaged.Record);
            }
            return new DamageOutcome(results, leftInPlace);
        })
        .TheTest
        .ShouldPass<DamageOutcome>((because, outcome) =>
        {
            string[] names =
            {
                "not JSON", "a missing field", "a flipped chain byte", "another account's record and chain", "bad base64", "a dev chain under a test record",
                "a prod-scope device key", "an invalid key name", "the same key twice", "another account's request key", "another account's device key",
                "another account's chain file", "a chain file that isn't JSON", "a missing chain length", "a chain head that doesn't match"
            };
            // A bad chain in the file the record names asks for the chain again; a fault in the record, including a head that
            // names another level's chain (#5), is unreadable, since no pulled chain could repair it.
            HashSet<int> chainNeeded = new HashSet<int> { 2, 4, 11, 12, 14 };
            for (int i = 0; i < names.Length; i++)
            {
                string expected = chainNeeded.Contains(i) ? "ChainNeeded:" : "Unreadable:";
                because.ItsTrue($"{names[i]} is {expected.TrimEnd(':')} ({outcome.Results[i]})", outcome.Results[i].StartsWith(expected, StringComparison.Ordinal));
            }
            because.ItsTrue("each damaged record is left in place for the app to show, repair or delete", outcome.LeftInPlace.All(left => left));
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void TellAFailingStoreOrANewerRecordFromABadOne()
    {
        When.A<ProfileVaultShould>("loads through a secure store that throws, a key store that fails, after a key is gone, and a newer version's record", () => this, _ =>
        {
            using HardwareLikeStore keys = new HardwareLikeStore();
            AccountProfile profile = Create(keys, ProcessModes.Dev);
            AwkwardSecureStore store = new AwkwardSecureStore();
            ProfileVault vault = Vault(store, keys, ProcessModes.Dev);
            vault.SaveAsync(profile).GetAwaiter().GetResult();
            string key = "bam.accounts.dev.profile." + profile.AccountId;
            string good = store.GetAsync(key).GetAwaiter().GetResult()!;

            store.ThrowOnGet = true;
            string throwing = Describe(vault.LoadAsync(profile.AccountId).GetAwaiter().GetResult());
            store.ThrowOnGet = false;

            keys.FailGet = true;
            string keyStoreDown = Describe(vault.LoadAsync(profile.AccountId).GetAwaiter().GetResult());
            bool saveWhileDown = Throws<InvalidOperationException>(() => vault.SaveAsync(profile).GetAwaiter().GetResult());
            keys.FailGet = false;

            store.SetAsync(key, Edit(good, node => { node["Version"] = 3; node["DeviceLabel"] = 7; })).GetAwaiter().GetResult();
            string newer = Describe(vault.LoadAsync(profile.AccountId).GetAwaiter().GetResult());
            bool newerNotOverwritten = Throws<InvalidOperationException>(() => vault.SaveAsync(profile).GetAwaiter().GetResult());
            store.SetAsync(key, Edit(good, node => node["Version"] = 3.5)).GetAwaiter().GetResult();
            string fractional = Describe(vault.LoadAsync(profile.AccountId).GetAwaiter().GetResult());
            List<string> oddVersions = new List<string>();
            foreach (string odd in new[] { "\"1\"", "\"2\"", "null", "true", "{}", "[2]" })
            {
                JsonNode edited = JsonNode.Parse(good)!;
                edited["Version"] = JsonNode.Parse(odd);
                store.SetAsync(key, edited.ToJsonString()).GetAwaiter().GetResult();
                oddVersions.Add(Describe(vault.LoadAsync(profile.AccountId).GetAwaiter().GetResult()));
            }
            store.SetAsync(key, "{\"Ver\\ud800\":1}").GetAwaiter().GetResult();
            oddVersions.Add(Describe(vault.LoadAsync(profile.AccountId).GetAwaiter().GetResult()));
            vault.SaveAsync(profile).GetAwaiter().GetResult();
            bool savedOverOdd = Describe(vault.LoadAsync(profile.AccountId).GetAwaiter().GetResult()) == "Found";
            store.SetAsync(key, good).GetAwaiter().GetResult();

            keys.DeleteAsync(profile.RequestKey).GetAwaiter().GetResult();
            string keyGone = Describe(vault.LoadAsync(profile.AccountId).GetAwaiter().GetResult());

            store.SetAsync(key, "{\"Version\":1,\"DeviceLabel\":\"\ud800\"}").GetAwaiter().GetResult();
            string loneSurrogate = Describe(vault.LoadAsync(profile.AccountId).GetAwaiter().GetResult());
            return new StoreFailureOutcome(throwing, keyStoreDown, saveWhileDown, newer, newerNotOverwritten, fractional, oddVersions, savedOverOdd, keyGone, loneSurrogate);
        })
        .TheTest
        .ShouldPass<StoreFailureOutcome>((because, outcome) =>
        {
            because.ItsTrue($"a secure store that throws is unavailable, not unreadable ({outcome.Throwing})", outcome.Throwing == "Unavailable");
            because.ItsTrue($"so is a key store that fails ({outcome.KeyStoreDown})", outcome.KeyStoreDown == "Unavailable");
            because.ItsTrue("and a save can't check the keys then, so it throws InvalidOperationException", outcome.SaveWhileDown);
            because.ItsTrue($"a newer version's record, with a field of another type, is kept, not called bad ({outcome.Newer})", outcome.Newer == "SavedByNewerVersion:3");
            because.ItsTrue("and a save won't overwrite it", outcome.NewerNotOverwritten);
            because.ItsTrue($"a fractional newer version is newer too ({outcome.Fractional})", outcome.Fractional == "SavedByNewerVersion:4");
            because.ItsTrue($"a version that isn't a number, or an unreadable name, is Unreadable, never thrown ({string.Join(",", outcome.OddVersions)})", outcome.OddVersions.Count == 7 && outcome.OddVersions.All(result => result == "Unreadable"));
            because.ItsTrue("and a good profile saves over it", outcome.SavedOverOdd);
            because.ItsTrue($"a key gone from the device is KeysUnusable with the chain to recover from, not bad data ({outcome.KeyGone})", outcome.KeyGone == "KeysUnusable:1");
            because.ItsTrue($"a stored string the JSON reader rejects doesn't throw ({outcome.LoneSurrogate})", outcome.LoneSurrogate == "Unreadable");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void RefuseToSaveAProfileThatWouldNotLoad()
    {
        When.A<ProfileVaultShould>("saves a good profile, then tries to replace it with five that wouldn't load", () => this, _ =>
        {
            using HardwareLikeStore keys = new HardwareLikeStore();
            AccountProfile a = Create(keys, ProcessModes.Dev);
            AccountProfile b = Create(keys, ProcessModes.Dev);
            InMemorySecureValueStore store = new InMemorySecureValueStore();
            ProfileVault vault = Vault(store, keys, ProcessModes.Dev);
            vault.SaveAsync(a).GetAwaiter().GetResult();
            string key = "bam.accounts.dev.profile." + a.AccountId;
            string before = store.GetAsync(key).GetAwaiter().GetResult()!;
            AccountProfile[] bad =
            {
                a with { Chain = b.Chain },
                a with { DeviceLabel = "" },
                a with { RequestKey = a.DeviceKey },
                a with { RequestKey = b.RequestKey },
                a with { DeviceKey = new DeviceKeyId("acct.prod", a.DeviceKey.Alias) },
            };
            List<bool> refused = bad.Select(profile => Throws<ArgumentException>(() => vault.SaveAsync(profile).GetAwaiter().GetResult())).ToList();
            return new SaveRefusalOutcome(refused, store.GetAsync(key).GetAwaiter().GetResult() == before, Describe(vault.LoadAsync(a.AccountId).GetAwaiter().GetResult()));
        })
        .TheTest
        .ShouldPass<SaveRefusalOutcome>((because, outcome) =>
        {
            because.ItsTrue($"another account's chain, no label, one key twice, another's request key and another scope are all refused ({string.Join(",", outcome.Refused)})", outcome.Refused.All(refused => refused));
            because.ItsTrue("the good record is untouched", outcome.Unchanged);
            because.ItsTrue($"and still loads ({outcome.Load})", outcome.Load == "Found");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void ForgetAProfileButNotItsKeys()
    {
        When.A<ProfileVaultShould>("deletes a saved profile twice, drops the index, and checks the device keys", () => this, _ =>
        {
            using HardwareLikeStore keys = new HardwareLikeStore();
            AccountProfile profile = Create(keys, ProcessModes.Dev);
            InMemorySecureValueStore store = new InMemorySecureValueStore();
            ProfileVault vault = Vault(store, keys, ProcessModes.Dev);
            vault.SaveAsync(profile).GetAwaiter().GetResult();
            store.SetAsync("bam.accounts.dev.index", "[\"" + profile.AccountId + "\" oops").GetAwaiter().GetResult();
            vault.ListAsync().GetAwaiter().GetResult();
            bool first = vault.DeleteAsync(profile.AccountId).GetAwaiter().GetResult();
            bool second = vault.DeleteAsync(profile.AccountId).GetAwaiter().GetResult();
            store.RemoveAsync("bam.accounts.dev.index").GetAwaiter().GetResult();
            ProfileList afterRebuild = vault.ListAsync().GetAwaiter().GetResult();
            return new DeleteOutcome(first, second, afterRebuild.AccountIds.Count, vault.LoadAsync(profile.AccountId).GetAwaiter().GetResult().GetType().Name,
                store.Keys.Count(key => key.Contains(".profile.", StringComparison.Ordinal)), keys.Held("acct.dev"),
                (store.GetAsync("bam.accounts.dev.index.damaged").GetAwaiter().GetResult() ?? "").Contains(profile.AccountId, StringComparison.Ordinal));
        })
        .TheTest
        .ShouldPass<DeleteOutcome>((because, outcome) =>
        {
            because.ItsTrue($"the first delete forgets it, the second finds nothing ({outcome.First}, {outcome.Second})", outcome.First && !outcome.Second);
            because.ItsTrue($"a rebuilt list doesn't bring it back, and it isn't found ({outcome.Listed}, {outcome.Loaded})", outcome.Listed == 0 && outcome.Loaded == nameof(ProfileLoad.NotFound));
            because.ItsTrue($"no record remains ({outcome.Records})", outcome.Records == 0);
            because.ItsTrue($"the device keys are untouched ({outcome.KeysHeld})", outcome.KeysHeld == 2);
            because.ItsTrue("and its id is scrubbed from the kept damaged copies", !outcome.IdInDamagedCopies);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void RebuildALostOrDamagedIndex()
    {
        When.A<ProfileVaultShould>("damages the index around a created and a joined account, twice, then with every source down", () => this, _ =>
        {
            using HardwareLikeStore keys = new HardwareLikeStore();
            using HardwareLikeStore elsewhere = new HardwareLikeStore();
            AccountProfile created = Create(keys, ProcessModes.Dev);
            AccountProfile joined = Joined(keys, elsewhere);
            AccountProfile third = Create(keys, ProcessModes.Dev);
            InMemorySecureValueStore store = new InMemorySecureValueStore();
            ProfileVault vault = Vault(store, keys, ProcessModes.Dev);
            vault.SaveAsync(created).GetAwaiter().GetResult();
            vault.SaveAsync(joined).GetAwaiter().GetResult();
            string[] both = { created.AccountId, joined.AccountId };

            // The primary damaged: the backup brings back both, the joined one included.
            store.SetAsync("bam.accounts.dev.index", "{ not json").GetAwaiter().GetResult();
            ProfileList fromBackup = vault.ListAsync().GetAwaiter().GetResult();

            // Both copies damaged, the joined id still readable in the damaged primary: recovered from the text.
            store.SetAsync("bam.accounts.dev.index", "[\"" + joined.AccountId + "\", trunc").GetAwaiter().GetResult();
            store.SetAsync("bam.accounts.dev.index.backup", "garbage").GetAwaiter().GetResult();
            ProfileList fromText = vault.ListAsync().GetAwaiter().GetResult();
            string damagedCopies = store.GetAsync("bam.accounts.dev.index.damaged").GetAwaiter().GetResult() ?? "";

            // A quote changed to a letter in both copies: the hex id ran into it, and is still found.
            string glued = "[\"" + created.AccountId + "\",\"" + joined.AccountId + "x]";
            store.RemoveAsync("bam.accounts.dev.index.damaged").GetAwaiter().GetResult();
            store.SetAsync("bam.accounts.dev.index", glued).GetAwaiter().GetResult();
            store.SetAsync("bam.accounts.dev.index.backup", glued).GetAwaiter().GetResult();
            ProfileList fromGlued = vault.ListAsync().GetAwaiter().GetResult();

            vault.SaveAsync(third).GetAwaiter().GetResult();
            ProfileList afterThird = vault.ListAsync().GetAwaiter().GetResult();

            // Both copies gone and the key listing down: incomplete, and a save writes nothing.
            store.RemoveAsync("bam.accounts.dev.index").GetAwaiter().GetResult();
            store.RemoveAsync("bam.accounts.dev.index.backup").GetAwaiter().GetResult();
            keys.FailList = true;
            ProfileList incomplete = vault.ListAsync().GetAwaiter().GetResult();
            bool saveRefused = Throws<InvalidOperationException>(() => vault.SaveAsync(created).GetAwaiter().GetResult());
            bool nothingWritten = store.GetAsync("bam.accounts.dev.index").GetAwaiter().GetResult() is null;
            keys.FailList = false;
            ProfileList recovered = vault.ListAsync().GetAwaiter().GetResult();
            return new RebuildOutcome(fromBackup.State, Same(fromBackup, both), fromText.State, Same(fromText, both),
                damagedCopies.Contains("not json", StringComparison.Ordinal) && damagedCopies.Contains("trunc", StringComparison.Ordinal) && damagedCopies.Contains("garbage", StringComparison.Ordinal),
                Same(fromGlued, both), afterThird.AccountIds.Count, afterThird.State, incomplete.State, Same(incomplete, both), saveRefused && nothingWritten, recovered.State, recovered.AccountIds.Count);
        })
        .TheTest
        .ShouldPass<RebuildOutcome>((because, outcome) =>
        {
            because.ItsTrue($"a damaged index comes back from its backup with the joined account ({outcome.BackupState})", outcome.BackupState == ProfileListState.Rebuilt && outcome.BackupBoth);
            because.ItsTrue($"with both copies damaged, the joined id is read from the damaged text and the created one from its key ({outcome.TextState})", outcome.TextState == ProfileListState.Rebuilt && outcome.TextBoth);
            because.ItsTrue("every damaged copy is kept, not only the first", outcome.EveryCopyKept);
            because.ItsTrue("an id with a neighbouring character run into it is still found", outcome.GluedBoth);
            because.ItsTrue($"a third save then lists all three ({outcome.AfterThirdCount}, {outcome.AfterThirdState})", outcome.AfterThirdCount == 3 && outcome.AfterThirdState == ProfileListState.Listed);
            because.ItsTrue($"with both copies gone and the listing down, it says incomplete ({outcome.IncompleteState})", outcome.IncompleteState == ProfileListState.Incomplete);
            because.ItsTrue("and it still lists the ids it found in damaged copies", outcome.IncompleteBoth);
            because.ItsTrue("and a save throws without writing a shorter index", outcome.SaveRefusedNothingWritten);
            because.ItsTrue($"once the listing works, the created accounts come back from their keys ({outcome.RecoveredState}, {outcome.RecoveredCount})", outcome.RecoveredState == ProfileListState.Rebuilt && outcome.RecoveredCount >= 2);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void StayInsideItsOwnKeysAndKeepEveryConcurrentSave()
    {
        When.A<ProfileVaultShould>("tries ids that aren't fingerprints, and saves from two vaults over one slow store", () => this, _ =>
        {
            using HardwareLikeStore keys = new HardwareLikeStore();
            InMemorySecureValueStore store = new InMemorySecureValueStore();
            ProfileVault vault = Vault(store, keys, ProcessModes.Dev);
            store.SetAsync("bam.accounts.dev.secret", "x").GetAwaiter().GetResult();
            string traversal = vault.LoadAsync("../secret").GetAwaiter().GetResult().GetType().Name;
            bool deletedOutside = vault.DeleteAsync("../secret").GetAwaiter().GetResult();
            bool saveRefused = Throws<ArgumentException>(() => vault.SaveAsync(Create(keys, ProcessModes.Dev) with { AccountId = "a.b" }).GetAwaiter().GetResult());

            AwkwardSecureStore slow = new AwkwardSecureStore { DelayMs = 5 };
            ProfileVault first = Vault(slow, keys, ProcessModes.Dev);
            ProfileVault second = Vault(slow, keys, ProcessModes.Dev);
            List<AccountProfile> profiles = Enumerable.Range(0, 10).Select(_ => Create(keys, ProcessModes.Dev)).ToList();
            Task.WhenAll(profiles.Select((profile, i) => Task.Run(() => (i % 2 == 0 ? first : second).SaveAsync(profile)))).GetAwaiter().GetResult();
            // Read the index as saved: the key store alone could rebuild a lost entry, which would hide a lost write.
            string index = slow.GetAsync("bam.accounts.dev.index").GetAwaiter().GetResult() ?? "[]";
            return new BoundsOutcome(traversal, deletedOutside, store.GetAsync("bam.accounts.dev.secret").GetAwaiter().GetResult() == "x", saveRefused,
                profiles.Count(profile => index.Contains(profile.AccountId, StringComparison.Ordinal)));
        })
        .TheTest
        .ShouldPass<BoundsOutcome>((because, outcome) =>
        {
            because.ItsTrue($"an id that isn't a fingerprint finds nothing and deletes nothing ({outcome.Traversal}, {outcome.DeletedOutside})", outcome.Traversal == nameof(ProfileLoad.NotFound) && !outcome.DeletedOutside && outcome.OutsideKept);
            because.ItsTrue("and can't be saved", outcome.SaveRefused);
            because.ItsTrue($"two vaults saving at once over one store keep every entry ({outcome.Indexed} of 10)", outcome.Indexed == 10);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void CommitASaveOnlyWhenItsRecordIsWritten()
    {
        When.A<ProfileVaultShould>("saves forks and a shorter chain, stopping at every step of a save and a delete", () => this, _ =>
        {
            using HardwareLikeStore keys = new HardwareLikeStore();
            AccountProfile one = Create(keys, ProcessModes.Dev);
            AccountProfile forkA = Grow(keys, one);
            AccountProfile forkB = Grow(keys, one);
            string prefix = ChainPrefix(ProcessModes.Dev, one.AccountId);
            (FlakySecure Secure, FlakyFiles Files, ProfileVault Vault) Fresh()
            {
                FlakySecure secure = new FlakySecure(new InMemorySecureValueStore());
                FlakyFiles files = new FlakyFiles(new InMemoryAppFileStore());
                ProfileVault vault = new ProfileVault(secure, files, keys, AccountKit.Verifier(ProcessModes.Dev), new AccountKeyServiceOptions { Level = ProcessModes.Dev });
                vault.SaveAsync(forkA).GetAwaiter().GetResult();
                return (secure, files, vault);
            }
            string Head(ProfileVault vault) => vault.LoadAsync(one.AccountId).GetAwaiter().GetResult() is ProfileLoad.Found found
                ? (found.Profile.Chain.NextPrev == forkA.Chain.NextPrev ? "A" : found.Profile.Chain.NextPrev == forkB.Chain.NextPrev ? "B" : "length " + found.Profile.Chain.NextSeq)
                : vault.LoadAsync(one.AccountId).GetAwaiter().GetResult().GetType().Name;
            int Count(FlakyFiles files) => files.ListAsync(prefix).GetAwaiter().GetResult().Count;

            (FlakySecure s1, FlakyFiles f1, ProfileVault v1) = Fresh();
            f1.FailWrite = true;
            bool fileStopThrew = Throws<IOException>(() => v1.SaveAsync(forkB).GetAwaiter().GetResult());
            string afterFileStop = Head(v1);

            (FlakySecure s2, FlakyFiles f2, ProfileVault v2) = Fresh();
            s2.FailProfileSet = true;
            bool recordStopThrew = Throws<IOException>(() => v2.SaveAsync(forkB).GetAwaiter().GetResult());
            string afterRecordStop = Head(v2);
            int filesAfterRecordStop = Count(f2);
            s2.FailProfileSet = false;
            v2.SaveAsync(forkB).GetAwaiter().GetResult();
            string afterRetry = Head(v2);
            int filesAfterRetry = Count(f2);

            (FlakySecure s3, FlakyFiles f3, ProfileVault v3) = Fresh();
            f3.FailDelete = true;
            v3.SaveAsync(forkB).GetAwaiter().GetResult();
            string afterCleanupStop = Head(v3);
            int filesAfterCleanupStop = Count(f3);
            f3.FailDelete = false;
            v3.SaveAsync(forkB).GetAwaiter().GetResult();
            int filesAfterNextSave = Count(f3);
            v3.SaveAsync(one).GetAwaiter().GetResult();
            string afterShorter = Head(v3);

            (FlakySecure s4, FlakyFiles f4, ProfileVault v4) = Fresh();
            f4.FailDelete = true;
            bool deleted = v4.DeleteAsync(one.AccountId).GetAwaiter().GetResult();
            string afterDeleteStop = Head(v4);
            int filesAfterDeleteStop = Count(f4);
            f4.FailDelete = false;
            v4.DeleteAsync(one.AccountId).GetAwaiter().GetResult();
            int filesAfterSecondDelete = Count(f4);

            // A delete that stops removing the record leaves the profile whole: the chain files go only after it.
            (FlakySecure s5, FlakyFiles f5, ProfileVault v5) = Fresh();
            s5.FailProfileRemove = true;
            bool deleteStopThrew = Throws<IOException>(() => v5.DeleteAsync(one.AccountId).GetAwaiter().GetResult());
            string afterRecordRemoveStop = Head(v5);

            // A save started while a load has read the record waits for the load, which then reads the chain file that
            // record names. The save is given time to finish first if nothing holds it back.
            (FlakySecure s6, FlakyFiles f6, ProfileVault v6) = Fresh();
            Task? saving = null;
            s6.OnProfileGet = () =>
            {
                s6.OnProfileGet = null;
                saving = Task.Run(() => v6.SaveAsync(forkB));
                saving.Wait(TimeSpan.FromMilliseconds(500));
            };
            ProfileLoad duringSave = v6.LoadAsync(one.AccountId).GetAwaiter().GetResult();
            bool saveFinished = saving is not null && saving.Wait(TimeSpan.FromSeconds(10));
            string afterSave = Head(v6);

            return new CommitOutcome(deleteStopThrew, afterRecordRemoveStop, duringSave.GetType().Name, saveFinished, afterSave, fileStopThrew, afterFileStop, recordStopThrew, afterRecordStop, filesAfterRecordStop, afterRetry, filesAfterRetry, afterCleanupStop,
                filesAfterCleanupStop, filesAfterNextSave, afterShorter, deleted, afterDeleteStop, filesAfterDeleteStop, filesAfterSecondDelete);
        })
        .TheTest
        .ShouldPass<CommitOutcome>((because, outcome) =>
        {
            because.ItsTrue($"a save of a fork that stops writing the chain file throws and leaves the old fork ({outcome.AfterFileStop})", outcome.FileStopThrew && outcome.AfterFileStop == "A");
            because.ItsTrue($"a save that stops writing the record throws and leaves the old fork ({outcome.AfterRecordStop})", outcome.RecordStopThrew && outcome.AfterRecordStop == "A");
            because.ItsTrue($"with the new chain's file beside the old one ({outcome.FilesAfterRecordStop})", outcome.FilesAfterRecordStop == 2);
            because.ItsTrue($"and the next save commits and removes the leftover ({outcome.AfterRetry}, {outcome.FilesAfterRetry} file)", outcome.AfterRetry == "B" && outcome.FilesAfterRetry == 1);
            because.ItsTrue($"a save whose clean-up fails still commits ({outcome.AfterCleanupStop}, {outcome.FilesAfterCleanupStop} files)", outcome.AfterCleanupStop == "B" && outcome.FilesAfterCleanupStop == 2);
            because.ItsTrue($"and the next save removes the old file ({outcome.FilesAfterNextSave})", outcome.FilesAfterNextSave == 1);
            because.ItsTrue($"a save of a shorter chain loads the shorter chain ({outcome.AfterShorter})", outcome.AfterShorter == "length 1");
            because.ItsTrue($"a delete whose file removal fails still forgets the profile ({outcome.Deleted}, {outcome.AfterDeleteStop}, {outcome.FilesAfterDeleteStop} file)",
                outcome.Deleted && outcome.AfterDeleteStop == nameof(ProfileLoad.NotFound) && outcome.FilesAfterDeleteStop == 1);
            because.ItsTrue($"and a second delete removes the file ({outcome.FilesAfterSecondDelete})", outcome.FilesAfterSecondDelete == 0);
            because.ItsTrue($"a delete that stops removing the record throws and leaves the profile whole ({outcome.AfterRecordRemoveStop})", outcome.DeleteStopThrew && outcome.AfterRecordRemoveStop == "A");
            because.ItsTrue($"a load that has read the record isn't overtaken by a save ({outcome.DuringSave})", outcome.DuringSave == nameof(ProfileLoad.Found));
            because.ItsTrue($"and the save then finishes ({outcome.SaveFinished}, {outcome.AfterSave})", outcome.SaveFinished && outcome.AfterSave == "B");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void AskForTheChainAgainWhenItsFileIsLostOrWrong()
    {
        When.A<ProfileVaultShould>("loses and rolls back a chain file, pulls the chain again, and loads a version 1 record", () => this, _ =>
        {
            using HardwareLikeStore keys = new HardwareLikeStore();
            InMemorySecureValueStore store = new InMemorySecureValueStore();
            InMemoryAppFileStore files = FilesOf(store);
            ProfileVault vault = Vault(store, keys, ProcessModes.Dev);
            AccountProfile one = Create(keys, ProcessModes.Dev);
            AccountProfile two = Grow(keys, one);
            string key = "bam.accounts.dev.profile." + one.AccountId;
            vault.SaveAsync(two).GetAwaiter().GetResult();
            string record = store.GetAsync(key).GetAwaiter().GetResult()!;
            string name = ChainFileName(ProcessModes.Dev, one.AccountId, record);

            files.WriteAsync(name, System.Text.Encoding.UTF8.GetBytes(ChainText(one.Chain))).GetAwaiter().GetResult();
            string rolledBack = Describe(vault.LoadAsync(one.AccountId).GetAwaiter().GetResult());
            files.DeleteAsync(name).GetAwaiter().GetResult();
            ProfileLoad lost = vault.LoadAsync(one.AccountId).GetAwaiter().GetResult();
            ProfileLoad.ChainNeeded? needed = lost as ProfileLoad.ChainNeeded;
            bool carriesWhatsNeeded = needed is not null && needed.AccountId == one.AccountId && needed.DeviceKey == two.DeviceKey && needed.RequestKey == two.RequestKey
                && needed.DeviceLabel == two.DeviceLabel && needed.ChainLength == 2 && needed.ChainHead == two.Chain.NextPrev;
            // A pulled chain older than the anchor is refused, and the record is untouched.
            bool olderRefused = !needed!.Admits(one.Chain) && Throws<ArgumentException>(() => vault.SaveRecoveredAsync(needed, one.Chain).GetAwaiter().GetResult());
            bool recordUntouched = store.GetAsync(key).GetAwaiter().GetResult() == record;
            AccountProfile three = Grow(keys, two);
            bool longerAdmitted = needed.Admits(three.Chain) && needed.Admits(two.Chain);
            // The app pulls the chain (here, the one it had) and saves it through the anchor check.
            vault.SaveRecoveredAsync(needed, two.Chain).GetAwaiter().GetResult();
            string recovered = Describe(vault.LoadAsync(one.AccountId).GetAwaiter().GetResult());
            // A ChainNeeded from before a later save no longer applies.
            vault.SaveAsync(three).GetAwaiter().GetResult();
            bool staleRefused = Throws<InvalidOperationException>(() => vault.SaveRecoveredAsync(needed, three.Chain).GetAwaiter().GetResult());
            // The same chain re-saved under a new label also makes an older ChainNeeded stale.
            vault.SaveAsync(two).GetAwaiter().GetResult();
            files.DeleteAsync(name).GetAwaiter().GetResult();
            ProfileLoad.ChainNeeded again = (ProfileLoad.ChainNeeded)vault.LoadAsync(one.AccountId).GetAwaiter().GetResult();
            vault.SaveRecoveredAsync(again, two.Chain).GetAwaiter().GetResult();
            vault.SaveAsync(two with { DeviceLabel = "Phone renamed" }).GetAwaiter().GetResult();
            staleRefused &= Throws<InvalidOperationException>(() => vault.SaveRecoveredAsync(again, two.Chain).GetAwaiter().GetResult());
            vault.SaveAsync(two).GetAwaiter().GetResult();
            // An entry changed below the head keeps the length and head: the file is still at fault.
            byte[] firstFlipped = two.Chain.Envelopes[0].ToArray();
            firstFlipped[^1] ^= 0x01;
            files.WriteAsync(name, System.Text.Encoding.UTF8.GetBytes(ChainText(new AccountKeyChain(new[] { firstFlipped, two.Chain.Envelopes[1] })))).GetAwaiter().GetResult();
            string belowHead = Describe(vault.LoadAsync(one.AccountId).GetAwaiter().GetResult());
            vault.SaveAsync(two).GetAwaiter().GetResult();
            // Genesis rewritten in the file only, keeping its signature: to another level, and to another account. The
            // verifier stops at the genesis with WrongLevel or WrongAccount, but the broken link shows the file is at fault.
            AccountProfile stranger = Create(keys, ProcessModes.Dev);
            List<string> genesisEdits = new List<string>();
            foreach (Func<AccountKeyEntry, AccountKeyEntry> edit in new Func<AccountKeyEntry, AccountKeyEntry>[]
            {
                entry => entry with { Operation = ((GenesisOperation)entry.Operation) with { Level = ProcessModes.Test } },
                entry => entry with { AccountId = stranger.AccountId }
            })
            {
                files.WriteAsync(name, System.Text.Encoding.UTF8.GetBytes(ChainText(new AccountKeyChain(new[] { Reenvelope(two.Chain.Envelopes[0], edit), two.Chain.Envelopes[1] })))).GetAwaiter().GetResult();
                ProfileLoad edited = vault.LoadAsync(one.AccountId).GetAwaiter().GetResult();
                string result = Describe(edited);
                if (edited is ProfileLoad.ChainNeeded editedNeeded)
                {
                    vault.SaveRecoveredAsync(editedNeeded, two.Chain).GetAwaiter().GetResult();
                    result += "," + Describe(vault.LoadAsync(one.AccountId).GetAwaiter().GetResult());
                }
                genesisEdits.Add(result);
                vault.SaveAsync(two).GetAwaiter().GetResult();
            }
            string unavailable = Describe(new ProfileVault(store, new FlakyFiles(files) { FailRead = true }, keys, AccountKit.Verifier(ProcessModes.Dev), new AccountKeyServiceOptions { Level = ProcessModes.Dev })
                .LoadAsync(one.AccountId).GetAwaiter().GetResult());

            // A record from before the chain moved out: the chain inside, no file.
            files.DeleteAsync(name).GetAwaiter().GetResult();
            store.SetAsync(key, Edit(record, node =>
            {
                node["Version"] = 1;
                node["Envelopes"] = JsonNode.Parse(ChainText(two.Chain));
                node.Remove("ChainLength");
                node.Remove("ChainHead");
            })).GetAwaiter().GetResult();
            string versionOne = Describe(vault.LoadAsync(one.AccountId).GetAwaiter().GetResult());
            vault.SaveAsync(two).GetAwaiter().GetResult();
            JsonNode rewritten = JsonNode.Parse(store.GetAsync(key).GetAwaiter().GetResult()!)!;
            bool movedOut = (int)rewritten["Version"]! == 2 && rewritten["Envelopes"] is null && files.Names.Count == 1;
            return new ChainFileOutcome(record.Length, rolledBack, lost.GetType().Name, carriesWhatsNeeded, recovered, unavailable, versionOne, movedOut,
                olderRefused, recordUntouched, longerAdmitted, staleRefused, belowHead, genesisEdits);
        })
        .TheTest
        .ShouldPass<ChainFileOutcome>((because, outcome) =>
        {
            because.ItsTrue($"the secure record stays small, the chain being in the file ({outcome.RecordLength} characters)", outcome.RecordLength < 600);
            because.ItsTrue($"a chain file rolled back to an older chain asks for the chain again ({outcome.RolledBack})", outcome.RolledBack == nameof(ProfileLoad.ChainNeeded));
            because.ItsTrue($"so does a missing chain file ({outcome.Lost})", outcome.Lost == nameof(ProfileLoad.ChainNeeded));
            because.ItsTrue("carrying the account, both key ids, the label, and the length and head to check a pulled chain against", outcome.CarriesWhatsNeeded);
            because.ItsTrue("a pulled chain older than the saved one is refused, not admitted", outcome.OlderRefused);
            because.ItsTrue("and the record is left as it was", outcome.RecordUntouched);
            because.ItsTrue("the same chain or a longer one that extends it is admitted", outcome.LongerAdmitted);
            because.ItsTrue($"and saving the pulled chain through the anchor check loads ({outcome.Recovered})", outcome.Recovered == "Found:2");
            because.ItsTrue("a ChainNeeded from before a later save is refused", outcome.StaleRefused);
            because.ItsTrue($"an entry changed below the head asks for the chain again, not a delete ({outcome.BelowHead})", outcome.BelowHead == nameof(ProfileLoad.ChainNeeded));
            because.ItsTrue($"so does a genesis rewritten in the file to another level or account, and recovery loads ({string.Join("; ", outcome.GenesisEdits)})",
                outcome.GenesisEdits.Count == 2 && outcome.GenesisEdits.All(result => result == nameof(ProfileLoad.ChainNeeded) + ",Found:2"));
            because.ItsTrue($"a file store that throws is unavailable ({outcome.Unavailable})", outcome.Unavailable == "Unavailable");
            because.ItsTrue($"a version 1 record with the chain inside still loads ({outcome.VersionOne})", outcome.VersionOne == "Found:2");
            because.ItsTrue("and its next save moves the chain out to one file", outcome.MovedOut);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void LoadWhileSavingInAFolder()
    {
        When.A<ProfileVaultShould>("saves two forks in turn while two loops load, over a folder", () => this, _ =>
        {
            string folder = Path.Combine(Path.GetTempPath(), "bam-maui-race-" + Guid.NewGuid().ToString("N"));
            try
            {
                using HardwareLikeStore keys = new HardwareLikeStore();
                InMemorySecureValueStore store = new InMemorySecureValueStore();
                ProfileVault vault = new ProfileVault(store, new DirectoryAppFileStore(folder), keys, AccountKit.Verifier(ProcessModes.Dev), new AccountKeyServiceOptions { Level = ProcessModes.Dev });
                AccountProfile one = Create(keys, ProcessModes.Dev);
                AccountProfile forkA = Grow(keys, one);
                AccountProfile forkB = Grow(keys, one);
                vault.SaveAsync(forkA).GetAwaiter().GetResult();
                DateTime until = DateTime.UtcNow.AddSeconds(1.5);
                int saveErrors = 0;
                int saves = 0;
                int loadErrors = 0;
                int loads = 0;
                Task saver = Task.Run(() =>
                {
                    while (DateTime.UtcNow < until)
                    {
                        try
                        {
                            vault.SaveAsync(saves % 2 == 0 ? forkB : forkA).GetAwaiter().GetResult();
                        }
                        catch (Exception)
                        {
                            Interlocked.Increment(ref saveErrors);
                        }
                        Interlocked.Increment(ref saves);
                    }
                });
                Task[] loaders = Enumerable.Range(0, 2).Select(_ => Task.Run(() =>
                {
                    while (DateTime.UtcNow < until)
                    {
                        if (vault.LoadAsync(one.AccountId).GetAwaiter().GetResult() is not ProfileLoad.Found)
                        {
                            Interlocked.Increment(ref loadErrors);
                        }
                        Interlocked.Increment(ref loads);
                    }
                })).ToArray();
                Task.WaitAll(loaders.Append(saver).ToArray(), TimeSpan.FromSeconds(30));
                return new RaceOutcome(saves, saveErrors, loads, loadErrors, Directory.GetFiles(folder).Length);
            }
            finally
            {
                if (Directory.Exists(folder))
                {
                    Directory.Delete(folder, true);
                }
            }
        })
        .TheTest
        .ShouldPass<RaceOutcome>((because, outcome) =>
        {
            because.ItsTrue($"every save succeeds ({outcome.SaveErrors} of {outcome.Saves} failed)", outcome.Saves > 10 && outcome.SaveErrors == 0);
            because.ItsTrue($"every load finds the profile ({outcome.LoadErrors} of {outcome.Loads} didn't)", outcome.Loads > 10 && outcome.LoadErrors == 0);
            because.ItsTrue($"and one chain file is left, with no temporary files ({outcome.Files})", outcome.Files == 1);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void KeepFilesInsideTheirFolderAndReplaceThemWhole()
    {
        When.A<ProfileVaultShould>("writes, replaces, reads and deletes files in a folder, and tries names that leave it", () => this, _ =>
        {
            string folder = Path.Combine(Path.GetTempPath(), "bam-maui-files-" + Guid.NewGuid().ToString("N"));
            try
            {
                DirectoryAppFileStore files = new DirectoryAppFileStore(folder);
                byte[]? seenBeforeReplace = null;
                bool missingBeforeFolder = files.ReadAsync("bam.accounts.dev.chain.a").GetAwaiter().GetResult() is null;
                files.WriteAsync("bam.accounts.dev.chain.a", new byte[] { 1, 2, 3 }).GetAwaiter().GetResult();
                files.BeforeReplace = path => seenBeforeReplace = File.ReadAllBytes(path);
                files.WriteAsync("bam.accounts.dev.chain.a", new byte[] { 4, 5 }).GetAwaiter().GetResult();
                files.BeforeReplace = null;
                File.WriteAllBytes(Path.Combine(folder, ".bam.accounts.dev.chain.a." + new string('c', 32) + ".writing"), new byte[] { 9 });
                // A stored file whose name looks like a temporary one, and another name's write in flight during a delete.
                files.WriteAsync("bam.accounts.dev.chain.a.draft.writing", new byte[] { 7 }).GetAwaiter().GetResult();
                bool otherWriteSurvived = false;
                IReadOnlyList<string> listedDuringWrite = Array.Empty<string>();
                files.BeforeReplace = path =>
                {
                    files.BeforeReplace = null;
                    listedDuringWrite = files.ListAsync("bam.accounts.dev.chain.").GetAwaiter().GetResult();
                    files.DeleteAsync("bam.accounts.dev.chain.a").GetAwaiter().GetResult();
                };
                files.WriteAsync("bam.accounts.dev.chain.a.b", new byte[] { 8 }).GetAwaiter().GetResult();
                otherWriteSurvived = files.ReadAsync("bam.accounts.dev.chain.a.b").GetAwaiter().GetResult() is { Length: 1 };
                bool lookalikeKept = files.ReadAsync("bam.accounts.dev.chain.a.draft.writing").GetAwaiter().GetResult() is { Length: 1 };
                files.WriteAsync("bam.accounts.dev.chain.a", new byte[] { 4, 5 }).GetAwaiter().GetResult();
                File.WriteAllBytes(Path.Combine(folder, ".bam.accounts.dev.chain.a." + new string('c', 32) + ".writing"), new byte[] { 9 });
                IReadOnlyList<string> listed = files.ListAsync("bam.accounts.dev.chain.").GetAwaiter().GetResult();
                byte[]? replaced = files.ReadAsync("bam.accounts.dev.chain.a").GetAwaiter().GetResult();
                int leftovers = Directory.GetFiles(folder).Length - 1 - 2;
                files.DeleteAsync("bam.accounts.dev.chain.a.draft.writing").GetAwaiter().GetResult();
                files.DeleteAsync("bam.accounts.dev.chain.a.b").GetAwaiter().GetResult();
                bool deleted = files.DeleteAsync("bam.accounts.dev.chain.a").GetAwaiter().GetResult();
                bool deletedAgain = files.DeleteAsync("bam.accounts.dev.chain.a").GetAwaiter().GetResult();
                int refused = 0;
                foreach (string bad in new[] { "../x", "..", ".hidden", "a/b", "a\\b", "c:x", "", "a b", new string('a', 161), "\u00e9", "Upper", "x.", "nul", "com1.txt", "lpt9" })
                {
                    refused += Throws<ArgumentException>(() => files.WriteAsync(bad, new byte[] { 1 }).GetAwaiter().GetResult()) ? 1 : 0;
                }
                bool relativeRefused = Throws<ArgumentException>(() => new DirectoryAppFileStore("relative/folder"));
                return new FolderOutcome(missingBeforeFolder, replaced is not null && replaced.SequenceEqual(new byte[] { 4, 5 }), leftovers, deleted, deletedAgain, refused,
                    Directory.GetFiles(folder).Length, relativeRefused, seenBeforeReplace is not null && seenBeforeReplace.SequenceEqual(new byte[] { 1, 2, 3 }),
                    listed.OrderBy(n => n, StringComparer.Ordinal).SequenceEqual(new[] { "bam.accounts.dev.chain.a", "bam.accounts.dev.chain.a.b", "bam.accounts.dev.chain.a.draft.writing" }), otherWriteSurvived, lookalikeKept,
                    listedDuringWrite.OrderBy(n => n, StringComparer.Ordinal).SequenceEqual(new[] { "bam.accounts.dev.chain.a", "bam.accounts.dev.chain.a.draft.writing" }));
            }
            finally
            {
                if (Directory.Exists(folder))
                {
                    Directory.Delete(folder, true);
                }
            }
        })
        .TheTest
        .ShouldPass<FolderOutcome>((because, outcome) =>
        {
            because.ItsTrue("a file in a folder not yet made reads as none", outcome.MissingBeforeFolder);
            because.ItsTrue("a second write replaces the first whole", outcome.Replaced);
            because.ItsTrue($"no temporary file is left behind ({outcome.Leftovers} files)", outcome.Leftovers == 1);
            because.ItsTrue("a delete says whether there was a file, and removes a stopped write's temporary file", outcome.Deleted && !outcome.DeletedAgain);
            because.ItsTrue($"every name that could leave the folder, hide, meet another name, or be a Windows device is refused ({outcome.Refused} of 15)", outcome.Refused == 15);
            because.ItsTrue("until the new content is complete, the file still holds the old", outcome.OldUntilReplaced);
            because.ItsTrue("a listing shows every stored file, including one ending in .writing, and leaves out temporary files", outcome.ListedOnlyTheFile);
            because.ItsTrue("a delete doesn't take another name's write in flight", outcome.OtherWriteSurvived);
            because.ItsTrue("nor a stored file whose name ends in .writing", outcome.LookalikeKept);
            because.ItsTrue("a write in flight never shows in a listing", outcome.TemporaryHiddenDuringWrite);
            because.ItsTrue($"and nothing was written for them ({outcome.FilesAfter})", outcome.FilesAfter == 0);
            because.ItsTrue("a folder that isn't a full path is refused", outcome.RelativeRefused);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    // The same account with a second device added, signed by the profile's own device key.
    private static AccountProfile Grow(HardwareLikeStore keys, AccountProfile profile)
    {
        string scope = "acct." + profile.Level.ToString().ToLowerInvariant();
        DeviceKeyInfo device = keys.CreateAsync(new DeviceKeyCreateRequest { Scope = scope, Access = DeviceKeyAccess.BiometryOrDevicePasscode, MinimumProtection = DeviceKeyProtection.Hardware }).GetAwaiter().GetResult().Value!;
        DeviceKeyInfo request = keys.CreateAsync(new DeviceKeyCreateRequest { Scope = scope, Access = DeviceKeyAccess.None, MinimumProtection = DeviceKeyProtection.Hardware }).GetAwaiter().GetResult().Value!;
        AccountKeyAppendResult.Appended added = (AccountKeyAppendResult.Appended)new AccountKeyChainAppender(AccountKit.Verifier(profile.Level), keys).AppendAsync(profile.Chain,
            new AddDeviceOperation(new AccountDeviceKey(device.PublicKeySpki, request.PublicKeySpki, "Phone 2", DeviceKeyProtection.Hardware)), profile.DeviceKey, null).GetAwaiter().GetResult();
        return profile with { Chain = added.Chain };
    }

    // Re-encodes an envelope's entry after an edit, keeping the original signature.
    private static byte[] Reenvelope(byte[] encoded, Func<AccountKeyEntry, AccountKeyEntry> edit)
    {
        AccountKeyEnvelope envelope = AccountKeyEnvelopeCodec.Decode(encoded).Value!;
        AccountKeyEntry entry = AccountKeyEntryCodec.Decode(envelope.Payload).Value!;
        byte[] payload = AccountKeyEntryCodec.Encode(edit(entry)).Value!;
        return AccountKeyEnvelopeCodec.Encode(AccountKeyEnvelope.Der(payload, envelope.Signature)).Value!;
    }

    private static string Reason(ProfileLoad load) => load is ProfileLoad.Unreadable unreadable ? "Unreadable:" + unreadable.Reason : load.GetType().Name;

    private sealed class FlakyFiles : IAppFileStore
    {
        private readonly IAppFileStore _inner;

        public FlakyFiles(IAppFileStore inner) => _inner = inner;

        public bool FailRead { get; set; }

        public bool FailWrite { get; set; }

        public bool FailDelete { get; set; }

        public Task<byte[]?> ReadAsync(string name) => FailRead ? throw new IOException("read") : _inner.ReadAsync(name);

        public Task WriteAsync(string name, byte[] content) => FailWrite ? throw new IOException("write") : _inner.WriteAsync(name, content);

        public Task<bool> DeleteAsync(string name) => FailDelete ? throw new IOException("delete") : _inner.DeleteAsync(name);

        public Task<IReadOnlyList<string>> ListAsync(string prefix) => _inner.ListAsync(prefix);
    }

    private sealed class FlakySecure : ISecureValueStore
    {
        private readonly ISecureValueStore _inner;

        public FlakySecure(ISecureValueStore inner) => _inner = inner;

        public bool FailProfileSet { get; set; }

        public bool FailProfileRemove { get; set; }

        public Action? OnProfileGet { get; set; }

        // The hook runs after the value is read, as if the caller were paused between reading the record and its file.
        public async Task<string?> GetAsync(string key)
        {
            string? value = await _inner.GetAsync(key).ConfigureAwait(false);
            if (key.Contains(".profile.", StringComparison.Ordinal))
            {
                OnProfileGet?.Invoke();
            }
            return value;
        }

        public Task SetAsync(string key, string value)
            => FailProfileSet && key.Contains(".profile.", StringComparison.Ordinal) ? throw new IOException("record") : _inner.SetAsync(key, value);

        public Task<bool> RemoveAsync(string key)
            => FailProfileRemove && key.Contains(".profile.", StringComparison.Ordinal) ? throw new IOException("remove") : _inner.RemoveAsync(key);
    }

    private static IEnumerable<Func<Saved, Saved, Saved>> Damages(AccountProfile a, AccountProfile b, AccountProfile prod, AccountProfile devProfile)
    {
        yield return (saved, _) => saved with { Record = "{ not json" };
        yield return (saved, _) => saved with { Record = Edit(saved.Record, node => node.Remove("DeviceLabel")) };
        yield return (saved, _) =>
        {
            byte[] envelope = a.Chain.Envelopes[0].ToArray();
            envelope[^1] ^= 0x01;
            return saved with { Chain = ChainText(new AccountKeyChain(new[] { envelope })) };
        };
        yield return (_, other) => other;
        yield return (saved, _) => saved with { Chain = "[\"!!!\"]" };
        // A dev chain made to look like a's: the record's length and head match it, but it's another level's chain.
        yield return (saved, _) => new Saved(Edit(saved.Record, node => node["ChainHead"] = devProfile.Chain.NextPrev), ChainText(devProfile.Chain));
        yield return (saved, _) => saved with { Record = Edit(saved.Record, node => node["DeviceKey"] = Key(prod.DeviceKey)) };
        yield return (saved, _) => saved with { Record = Edit(saved.Record, node => node["DeviceKey"]!["Alias"] = "../X") };
        yield return (saved, _) => saved with { Record = Edit(saved.Record, node => node["RequestKey"] = Key(a.DeviceKey)) };
        yield return (saved, _) => saved with { Record = Edit(saved.Record, node => node["RequestKey"] = Key(b.RequestKey)) };
        yield return (saved, _) => saved with { Record = Edit(saved.Record, node => node["DeviceKey"] = Key(b.DeviceKey)) };
        yield return (saved, other) => saved with { Chain = other.Chain };
        yield return (saved, _) => saved with { Chain = "{ not json" };
        yield return (saved, _) => saved with { Record = Edit(saved.Record, node => node.Remove("ChainLength")) };
        yield return (saved, _) => saved with { Record = Edit(saved.Record, node => node["ChainHead"] = new string('0', 64)) };
    }

    private static JsonObject Key(DeviceKeyId id) => new JsonObject { ["Scope"] = id.Scope, ["Alias"] = id.Alias };

    // Edits the parsed record, not its text: the serializer escapes characters such as '+' in base64, so a text
    // replace can silently match nothing and leave the record intact.
    private static string Edit(string record, Action<JsonObject> edit)
    {
        JsonObject node = JsonNode.Parse(record)!.AsObject();
        edit(node);
        return node.ToJsonString();
    }

    private static string Describe(ProfileLoad load) => load switch
    {
        ProfileLoad.SavedByNewerVersion newer => "SavedByNewerVersion:" + newer.Version,
        ProfileLoad.KeysUnusable unusable => "KeysUnusable:" + unusable.Chain.Envelopes.Count,
        ProfileLoad.Found found when found.Profile.Chain.Envelopes.Count > 1 => "Found:" + found.Profile.Chain.Envelopes.Count,
        _ => load.GetType().Name
    };

    private static AccountProfile Create(HardwareLikeStore keys, ProcessModes level)
        => ((AccountCreation.Created)AccountKit.Service(keys, level).CreateAsync(DeviceKind.Phone).GetAwaiter().GetResult()).Profile;

    // A profile for an account created on another device, which this device joined by add-device: its keys are here,
    // but the account id is the other device's genesis fingerprint, so no key here names it.
    private static AccountProfile Joined(HardwareLikeStore keys, HardwareLikeStore elsewhere)
    {
        AccountProfile origin = Create(elsewhere, ProcessModes.Dev);
        DeviceKeyInfo device = keys.CreateAsync(new DeviceKeyCreateRequest { Scope = "acct.dev", Access = DeviceKeyAccess.BiometryOrDevicePasscode, MinimumProtection = DeviceKeyProtection.Hardware }).GetAwaiter().GetResult().Value!;
        DeviceKeyInfo request = keys.CreateAsync(new DeviceKeyCreateRequest { Scope = "acct.dev", Access = DeviceKeyAccess.None, MinimumProtection = DeviceKeyProtection.Hardware }).GetAwaiter().GetResult().Value!;
        AccountKeyChainAppender appender = new AccountKeyChainAppender(AccountKit.Verifier(ProcessModes.Dev), elsewhere);
        AccountKeyAppendResult.Appended added = (AccountKeyAppendResult.Appended)appender.AppendAsync(origin.Chain,
            new AddDeviceOperation(new AccountDeviceKey(device.PublicKeySpki, request.PublicKeySpki, "Phone 2", DeviceKeyProtection.Hardware)), origin.DeviceKey, null).GetAwaiter().GetResult();
        return new AccountProfile(origin.AccountId, ProcessModes.Dev, device.Id, request.Id, "Phone 2", added.Chain);
    }

    private static bool Same(ProfileList list, IEnumerable<string> ids) => list.AccountIds.OrderBy(id => id, StringComparer.Ordinal).SequenceEqual(ids.OrderBy(id => id, StringComparer.Ordinal));

    // One file store per secure store, as on a device, so vaults made over the same secure store share chain files.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ISecureValueStore, InMemoryAppFileStore> FileStores = new System.Runtime.CompilerServices.ConditionalWeakTable<ISecureValueStore, InMemoryAppFileStore>();

    private static InMemoryAppFileStore FilesOf(ISecureValueStore store) => FileStores.GetValue(store, _ => new InMemoryAppFileStore());

    private static ProfileVault Vault(ISecureValueStore store, HardwareLikeStore keys, ProcessModes level)
        => new ProfileVault(store, FilesOf(store), keys, AccountKit.Verifier(level), new AccountKeyServiceOptions { Level = level });

    private static string Hash32(string text) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)))[..32];

    private static string ChainPrefix(ProcessModes level, string accountId) => "bam.accounts." + level.ToString().ToLowerInvariant() + ".chain." + Hash32(accountId) + ".";

    // The chain file a record names.
    private static string ChainFileName(ProcessModes level, string accountId, string record)
    {
        JsonNode node = JsonNode.Parse(record)!;
        return ChainPrefix(level, accountId) + (long)node["ChainLength"]! + "." + Hash32((string)node["ChainHead"]!);
    }

    private static string ChainText(AccountKeyChain chain) => System.Text.Json.JsonSerializer.Serialize(chain.Envelopes.Select(envelope => Convert.ToBase64String(envelope)).ToList());

    private static bool Throws<TException>(Action action) where TException : Exception
    {
        try
        {
            action();
            return false;
        }
        catch (TException)
        {
            return true;
        }
    }

    private sealed record Saved(string Record, string Chain);

    private sealed record ChainFileOutcome(int RecordLength, string RolledBack, string Lost, bool CarriesWhatsNeeded, string Recovered, string Unavailable, string VersionOne, bool MovedOut,
        bool OlderRefused, bool RecordUntouched, bool LongerAdmitted, bool StaleRefused, string BelowHead, List<string> GenesisEdits);

    private sealed record CommitOutcome(bool DeleteStopThrew, string AfterRecordRemoveStop, string DuringSave, bool SaveFinished, string AfterSave, bool FileStopThrew, string AfterFileStop, bool RecordStopThrew, string AfterRecordStop, int FilesAfterRecordStop, string AfterRetry, int FilesAfterRetry,
        string AfterCleanupStop, int FilesAfterCleanupStop, int FilesAfterNextSave, string AfterShorter, bool Deleted, string AfterDeleteStop, int FilesAfterDeleteStop, int FilesAfterSecondDelete);

    private sealed record RaceOutcome(int Saves, int SaveErrors, int Loads, int LoadErrors, int Files);

    private sealed record FolderOutcome(bool MissingBeforeFolder, bool Replaced, int Leftovers, bool Deleted, bool DeletedAgain, int Refused, int FilesAfter, bool RelativeRefused,
        bool OldUntilReplaced, bool ListedOnlyTheFile, bool OtherWriteSurvived, bool LookalikeKept, bool TemporaryHiddenDuringWrite);

    private sealed record RoundTripOutcome(List<string> Listed, ProfileListState State, string AccountId, string Loaded, bool SameProfile, List<string> Keys, string Unknown);

    private sealed record LevelsOutcome(List<string> DevList, List<string> TestList, string DevId, string TestId, string DevLoadsTest, bool RefusedOtherLevel);

    private sealed record DamageOutcome(List<string> Results, List<bool> LeftInPlace);

    private sealed record StoreFailureOutcome(string Throwing, string KeyStoreDown, bool SaveWhileDown, string Newer, bool NewerNotOverwritten, string Fractional, List<string> OddVersions, bool SavedOverOdd, string KeyGone, string LoneSurrogate);

    private sealed record SaveRefusalOutcome(List<bool> Refused, bool Unchanged, string Load);

    private sealed record DeleteOutcome(bool First, bool Second, int Listed, string Loaded, int Records, int KeysHeld, bool IdInDamagedCopies);

    private sealed record RebuildOutcome(ProfileListState BackupState, bool BackupBoth, ProfileListState TextState, bool TextBoth, bool EveryCopyKept,
        bool GluedBoth, int AfterThirdCount, ProfileListState AfterThirdState, ProfileListState IncompleteState, bool IncompleteBoth, bool SaveRefusedNothingWritten, ProfileListState RecoveredState, int RecoveredCount);

    private sealed record BoundsOutcome(string Traversal, bool DeletedOutside, bool OutsideKept, bool SaveRefused, int Indexed);
}
