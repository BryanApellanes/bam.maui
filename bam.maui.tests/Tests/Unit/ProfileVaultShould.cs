using Bam.DependencyInjection;
using Bam.Maui.Accounts;
using Bam.Maui.Tests.TestClasses;
using Bam.Protocol.Accounts;
using Bam.Test;

namespace Bam.Maui.Tests.Unit;

/// <summary>
/// Keeping profiles between runs (bam.maui#36, <c>IProfileVault</c>): records round-trip, each level keeps its own,
/// and a damaged or swapped record loads as Unreadable instead of being trusted. Profiles come from the real
/// AccountKeyService over bam.protocol's appender and verifier.
/// </summary>
[UnitTestMenu("ProfileVault Should", Selector = "pvlt")]
public class ProfileVaultShould : UnitTestMenuContainer
{
    public ProfileVaultShould(ServiceRegistry serviceRegistry) : base(serviceRegistry) { }

    [UnitTest]
    public void SaveListAndLoadAProfile()
    {
        When.A<ProfileVaultShould>("saves a test-level profile, lists the level, and loads it back", () => this, _ =>
        {
            using HardwareLikeStore keys = new HardwareLikeStore();
            AccountProfile profile = Create(keys, ProcessModes.Test);
            InMemorySecureValueStore store = new InMemorySecureValueStore();
            ProfileVault vault = Vault(store, ProcessModes.Test);
            vault.SaveAsync(profile).GetAwaiter().GetResult();
            vault.SaveAsync(profile).GetAwaiter().GetResult();
            IReadOnlyList<string> listed = vault.ListAsync().GetAwaiter().GetResult();
            ProfileLoad loaded = vault.LoadAsync(profile.AccountId).GetAwaiter().GetResult();
            AccountProfile? back = (loaded as ProfileLoad.Found)?.Profile;
            return new RoundTripOutcome(listed.ToList(), profile.AccountId, loaded.GetType().Name,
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
            because.ItsTrue($"the level lists the account once, though saved twice ({string.Join(",", outcome.Listed)})", outcome.Listed.SequenceEqual(new[] { outcome.AccountId }));
            because.ItsTrue($"it loads ({outcome.Loaded})", outcome.Loaded == nameof(ProfileLoad.Found));
            because.ItsTrue("every field and the whole chain come back", outcome.SameProfile);
            because.ItsTrue($"the records sit under the level's prefix ({string.Join(",", outcome.Keys)})", outcome.Keys.SequenceEqual(new[] { "bam.accounts.test.index", "bam.accounts.test.profile." + outcome.AccountId }));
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
            ProfileVault devVault = Vault(store, ProcessModes.Dev);
            ProfileVault testVault = Vault(store, ProcessModes.Test);
            devVault.SaveAsync(dev).GetAwaiter().GetResult();
            testVault.SaveAsync(test).GetAwaiter().GetResult();
            bool refusedOtherLevel = Throws(() => devVault.SaveAsync(test).GetAwaiter().GetResult());
            return new LevelsOutcome(devVault.ListAsync().GetAwaiter().GetResult().ToList(), testVault.ListAsync().GetAwaiter().GetResult().ToList(), dev.AccountId, test.AccountId,
                devVault.LoadAsync(test.AccountId).GetAwaiter().GetResult().GetType().Name, refusedOtherLevel);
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
        When.A<ProfileVaultShould>("damages saved records in seven ways and loads each", () => this, _ =>
        {
            using HardwareLikeStore keys = new HardwareLikeStore();
            AccountProfile a = Create(keys, ProcessModes.Test);
            AccountProfile b = Create(keys, ProcessModes.Test);
            AccountProfile devProfile = Create(keys, ProcessModes.Dev);
            List<string> results = new List<string>();
            List<bool> leftInPlace = new List<bool>();
            foreach (Func<string, string, string> damage in Damages(a, b, devProfile))
            {
                InMemorySecureValueStore store = new InMemorySecureValueStore();
                ProfileVault vault = Vault(store, ProcessModes.Test);
                vault.SaveAsync(a).GetAwaiter().GetResult();
                vault.SaveAsync(b).GetAwaiter().GetResult();
                string key = "bam.accounts.test.profile." + a.AccountId;
                string damaged = damage(store.GetAsync(key).GetAwaiter().GetResult()!, store.GetAsync("bam.accounts.test.profile." + b.AccountId).GetAwaiter().GetResult()!);
                store.SetAsync(key, damaged).GetAwaiter().GetResult();
                ProfileLoad load = vault.LoadAsync(a.AccountId).GetAwaiter().GetResult();
                results.Add(load is ProfileLoad.Unreadable unreadable ? "Unreadable:" + unreadable.Reason : load.GetType().Name);
                leftInPlace.Add(store.GetAsync(key).GetAwaiter().GetResult() == damaged);
            }
            return new DamageOutcome(results, leftInPlace);
        })
        .TheTest
        .ShouldPass<DamageOutcome>((because, outcome) =>
        {
            string[] names = { "not JSON", "a missing field", "an unknown version", "a flipped chain byte", "another account's record", "bad base64", "a dev chain under a test record" };
            for (int i = 0; i < names.Length; i++)
            {
                because.ItsTrue($"{names[i]} is unreadable ({outcome.Results[i]})", outcome.Results[i].StartsWith("Unreadable:", StringComparison.Ordinal));
            }
            because.ItsTrue("each damaged record is left in place for the app to show or delete", outcome.LeftInPlace.All(left => left));
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void ForgetAProfileButNotItsKeys()
    {
        When.A<ProfileVaultShould>("deletes a saved profile twice, and checks the device keys", () => this, _ =>
        {
            using HardwareLikeStore keys = new HardwareLikeStore();
            AccountProfile profile = Create(keys, ProcessModes.Dev);
            InMemorySecureValueStore store = new InMemorySecureValueStore();
            ProfileVault vault = Vault(store, ProcessModes.Dev);
            vault.SaveAsync(profile).GetAwaiter().GetResult();
            bool first = vault.DeleteAsync(profile.AccountId).GetAwaiter().GetResult();
            bool second = vault.DeleteAsync(profile.AccountId).GetAwaiter().GetResult();
            return new DeleteOutcome(first, second, vault.ListAsync().GetAwaiter().GetResult().Count, vault.LoadAsync(profile.AccountId).GetAwaiter().GetResult().GetType().Name,
                store.Keys.Count(key => key.Contains(".profile.", StringComparison.Ordinal)), keys.Held("acct.dev"));
        })
        .TheTest
        .ShouldPass<DeleteOutcome>((because, outcome) =>
        {
            because.ItsTrue($"the first delete forgets it, the second finds nothing ({outcome.First}, {outcome.Second})", outcome.First && !outcome.Second);
            because.ItsTrue($"it's off the list and not found ({outcome.Listed}, {outcome.Loaded})", outcome.Listed == 0 && outcome.Loaded == nameof(ProfileLoad.NotFound));
            because.ItsTrue($"no record remains ({outcome.Records})", outcome.Records == 0);
            because.ItsTrue($"the device keys are untouched ({outcome.KeysHeld})", outcome.KeysHeld == 2);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void StayInsideItsOwnKeysAndSurviveADamagedIndex()
    {
        When.A<ProfileVaultShould>("tries ids that aren't fingerprints, damages the index, and saves from many threads", () => this, _ =>
        {
            using HardwareLikeStore keys = new HardwareLikeStore();
            InMemorySecureValueStore store = new InMemorySecureValueStore();
            ProfileVault vault = Vault(store, ProcessModes.Dev);
            store.SetAsync("bam.accounts.dev.secret", "x").GetAwaiter().GetResult();
            string traversal = vault.LoadAsync("../secret").GetAwaiter().GetResult().GetType().Name;
            bool deletedOutside = vault.DeleteAsync("../secret").GetAwaiter().GetResult();
            bool saveRefused = Throws(() => vault.SaveAsync(Create(keys, ProcessModes.Dev) with { AccountId = "a.b" }).GetAwaiter().GetResult());

            store.SetAsync("bam.accounts.dev.index", "{ not json").GetAwaiter().GetResult();
            int damagedListed = vault.ListAsync().GetAwaiter().GetResult().Count;

            List<AccountProfile> profiles = Enumerable.Range(0, 12).Select(_ => Create(keys, ProcessModes.Dev)).ToList();
            Task.WhenAll(profiles.Select(profile => Task.Run(() => vault.SaveAsync(profile)))).GetAwaiter().GetResult();
            IReadOnlyList<string> listed = vault.ListAsync().GetAwaiter().GetResult();
            return new BoundsOutcome(traversal, deletedOutside, store.GetAsync("bam.accounts.dev.secret").GetAwaiter().GetResult() == "x", saveRefused, damagedListed,
                listed.Count, profiles.All(profile => listed.Contains(profile.AccountId)));
        })
        .TheTest
        .ShouldPass<BoundsOutcome>((because, outcome) =>
        {
            because.ItsTrue($"an id that isn't a fingerprint finds nothing and deletes nothing ({outcome.Traversal}, {outcome.DeletedOutside})", outcome.Traversal == nameof(ProfileLoad.NotFound) && !outcome.DeletedOutside && outcome.OutsideKept);
            because.ItsTrue("and can't be saved", outcome.SaveRefused);
            because.ItsTrue($"a damaged index reads as empty ({outcome.DamagedListed})", outcome.DamagedListed == 0);
            because.ItsTrue($"saves from many threads all reach the index ({outcome.Listed})", outcome.Listed == 12 && outcome.AllListed);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    private static IEnumerable<Func<string, string, string>> Damages(AccountProfile a, AccountProfile b, AccountProfile devProfile)
    {
        yield return (record, _) => "{ not json";
        yield return (record, _) => Edit(record, node => node.Remove("DeviceLabel"));
        yield return (record, _) => Edit(record, node => node["Version"] = 2);
        yield return (record, _) =>
        {
            byte[] envelope = a.Chain.Envelopes[0].ToArray();
            envelope[^1] ^= 0x01;
            return Edit(record, node => node["Envelopes"]![0] = Convert.ToBase64String(envelope));
        };
        yield return (_, other) => other;
        yield return (record, _) => Edit(record, node => node["Envelopes"]![0] = "!!!");
        // A dev chain made to look like a's test record: same account id field and level, another level's chain.
        yield return (record, _) => Edit(record, node => node["Envelopes"]![0] = Convert.ToBase64String(devProfile.Chain.Envelopes[0]));
    }

    // Edits the parsed record, not its text: the serializer escapes characters such as '+' in base64, so a text
    // replace can silently match nothing and leave the record intact.
    private static string Edit(string record, Action<System.Text.Json.Nodes.JsonObject> edit)
    {
        System.Text.Json.Nodes.JsonObject node = System.Text.Json.Nodes.JsonNode.Parse(record)!.AsObject();
        edit(node);
        return node.ToJsonString();
    }

    private static AccountProfile Create(HardwareLikeStore keys, ProcessModes level)
        => ((AccountCreation.Created)AccountKit.Service(keys, level).CreateAsync(DeviceKind.Phone).GetAwaiter().GetResult()).Profile;

    private static ProfileVault Vault(InMemorySecureValueStore store, ProcessModes level) => new ProfileVault(store, AccountKit.Verifier(level), level);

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
    }

    private sealed record RoundTripOutcome(List<string> Listed, string AccountId, string Loaded, bool SameProfile, List<string> Keys, string Unknown);

    private sealed record LevelsOutcome(List<string> DevList, List<string> TestList, string DevId, string TestId, string DevLoadsTest, bool RefusedOtherLevel);

    private sealed record DamageOutcome(List<string> Results, List<bool> LeftInPlace);

    private sealed record DeleteOutcome(bool First, bool Second, int Listed, string Loaded, int Records, int KeysHeld);

    private sealed record BoundsOutcome(string Traversal, bool DeletedOutside, bool OutsideKept, bool SaveRefused, int DamagedListed, int Listed, bool AllListed);
}
