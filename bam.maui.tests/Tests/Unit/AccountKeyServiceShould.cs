using System.Text;
using Bam.DependencyInjection;
using Bam.Encryption.DeviceKeys;
using Bam.Maui.Accounts;
using Bam.Maui.Tests.TestClasses;
using Bam.Protocol.Accounts;
using Bam.Test;

namespace Bam.Maui.Tests.Unit;

/// <summary>
/// Creating a profile on the app (bam.maui#36): a hardware device key signs a genesis entry that carries the level and a
/// neutral device label, with one prompt, and the genesis envelope goes to every push target. Runs on bam.protocol's real
/// appender and verifier (bam.protocol#276), over an in-memory store that answers as a hardware store does.
/// </summary>
[UnitTestMenu("AccountKeyService Should", Selector = "aksv")]
public class AccountKeyServiceShould : UnitTestMenuContainer
{
    public AccountKeyServiceShould(ServiceRegistry serviceRegistry) : base(serviceRegistry) { }

    [UnitTest]
    public void CreateAProfileWhoseGenesisCarriesTheLevelAndANeutralLabel()
    {
        When.A<AccountKeyServiceShould>("creates a test-level profile on a phone with a prompt that names a person, and pushes it to one target", () => this, _ =>
        {
            using HardwareLikeStore store = new HardwareLikeStore();
            RecordingPushTarget repository = RecordingPushTarget.Verifying("repository", ProcessModes.Test);
            AccountCreation created = AccountKit.Service(store, ProcessModes.Test, repository).CreateAsync(DeviceKind.Phone, "Alice's phone: confirm your new profile").GetAwaiter().GetResult();
            AccountCreation.Created? made = created as AccountCreation.Created;
            GenesisOperation? genesis = made?.Genesis.Entry.Operation as GenesisOperation;
            byte[] envelope = made?.Genesis.Envelope ?? Array.Empty<byte>();
            bool verifies = made is not null && AccountKit.Verifier(ProcessModes.Test).Verify(new AccountKeyChain(made.Profile.Chain.Envelopes)) is AccountKeyVerification.Verified;
            return new CreatedOutcome(
                created.GetType().Name,
                made?.Profile.Level,
                genesis?.Level,
                genesis?.Device.Name,
                genesis?.Device.Protection,
                made?.Profile.DeviceLabel,
                made is not null && made.Profile.AccountId == store.GetAsync(made.Profile.DeviceKey).GetAwaiter().GetResult().Value?.Fingerprint,
                made is null ? DeviceKeyAccess.None : store.AccessOf(made.Profile.DeviceKey),
                made is null ? DeviceKeyAccess.BiometryOrDevicePasscode : store.AccessOf(made.Profile.RequestKey),
                store.Requests.All(request => request.MinimumProtection == DeviceKeyProtection.Hardware && request.Scope == AccountKeyServiceOptions.DefaultScope),
                store.Signs,
                store.Reasons.ToList(),
                Encoding.UTF8.GetString(envelope).Contains("Alice", StringComparison.Ordinal),
                verifies,
                repository.Calls.Count,
                repository.Calls.Count == 1 && repository.Calls[0].AccountId == made?.Profile.AccountId && repository.Calls[0].Envelopes.Count == 1 && repository.Calls[0].Envelopes[0].AsSpan().SequenceEqual(envelope),
                made?.Pushes.Count == 1 && made.Pushes[0].Holds && made.Pushes[0].Target == "repository");
        })
        .TheTest
        .ShouldPass<CreatedOutcome>((because, outcome) =>
        {
            because.ItsTrue($"the profile is created ({outcome.Result})", outcome.Result == nameof(AccountCreation.Created));
            because.ItsTrue($"the genesis entry carries the level, and so does the profile ({outcome.GenesisLevel}, {outcome.ProfileLevel})", outcome.GenesisLevel == ProcessModes.Test && outcome.ProfileLevel == ProcessModes.Test);
            because.ItsTrue($"the device is named neutrally on the chain ({outcome.ChainName}, {outcome.ProfileLabel})", outcome.ChainName == "Phone 1" && outcome.ProfileLabel == "Phone 1");
            because.ItsTrue($"the chain lists it as hardware-backed ({outcome.ChainProtection})", outcome.ChainProtection == DeviceKeyProtection.Hardware);
            because.ItsTrue("the account id is the device key's fingerprint", outcome.AccountIdIsDeviceKey);
            because.ItsTrue($"the device key asks for a biometric or the passcode, and the request key doesn't prompt ({outcome.DeviceAccess}, {outcome.RequestAccess})", outcome.DeviceAccess == DeviceKeyAccess.BiometryOrDevicePasscode && outcome.RequestAccess == DeviceKeyAccess.None);
            because.ItsTrue("both keys were asked for hardware protection, in the account scope", outcome.KeysAskedForHardware);
            because.ItsTrue($"creating it prompts once, with the app's text ({outcome.Signs}: {string.Join(" | ", outcome.Reasons)})", outcome.Signs == 1 && outcome.Reasons.SequenceEqual(new string?[] { "Alice's phone: confirm your new profile" }));
            because.ItsTrue("nothing from the prompt text reaches the signed entry", !outcome.PromptTextInEnvelope);
            because.ItsTrue("another verifier accepts the chain", outcome.Verifies);
            because.ItsTrue($"the genesis envelope is pushed once, for this account ({outcome.PushCalls})", outcome.PushCalls == 1 && outcome.PushedGenesis);
            because.ItsTrue("and the push outcome says the target holds it", outcome.PushHeld);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void LabelDevicesByKindAndNumberOnly()
    {
        When.A<AccountKeyServiceShould>("labels new devices against the names already on a chain", () => this, _ =>
        {
            return new LabelOutcome(new[]
            {
                NeutralDeviceLabel.For(DeviceKind.Phone),
                NeutralDeviceLabel.For(DeviceKind.Phone, new[] { "Phone 1", "Phone 3" }),
                NeutralDeviceLabel.For(DeviceKind.Tablet, new[] { "Phone 1", "Phone 2" }),
                NeutralDeviceLabel.For(DeviceKind.Computer, new[] { "Computer 1", "Computer x", "Computer -2", "Computer  2", "Alice's laptop" }),
                NeutralDeviceLabel.For(DeviceKind.Device, null),
                NeutralDeviceLabel.For((DeviceKind)42, new[] { "Device 1" }),
            });
        })
        .TheTest
        .ShouldPass<LabelOutcome>((because, outcome) =>
        {
            string[] expected = { "Phone 1", "Phone 2", "Tablet 1", "Computer 2", "Device 1", "Device 2" };
            for (int i = 0; i < expected.Length; i++)
            {
                because.ItsTrue($"case {i} is {expected[i]} ({outcome.Labels[i]})", outcome.Labels[i] == expected[i]);
            }
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void PushToEveryTargetWhenOneFails()
    {
        When.A<AccountKeyServiceShould>("creates a profile with four targets: one that verifies, one that throws, one that answers nothing, and another that verifies", () => this, _ =>
        {
            using HardwareLikeStore store = new HardwareLikeStore();
            RecordingPushTarget first = RecordingPushTarget.Verifying("home", ProcessModes.Dev);
            RecordingPushTarget broken = new RecordingPushTarget("broken", _ => throw new HttpRequestException("https://example.test/?token=secret refused"));
            RecordingPushTarget silent = new RecordingPushTarget("silent", _ => null);
            RecordingPushTarget last = RecordingPushTarget.Verifying("repository", ProcessModes.Dev);
            AccountCreation created = AccountKit.Service(store, ProcessModes.Dev, first, broken, silent, last).CreateAsync(DeviceKind.Tablet).GetAwaiter().GetResult();
            IReadOnlyList<ChainPushOutcome> pushes = (created as AccountCreation.Created)?.Pushes ?? Array.Empty<ChainPushOutcome>();
            return new PushOutcome(created.GetType().Name, pushes.Select(push => push.Target).ToList(), pushes.Select(push => push.Holds).ToList(),
                pushes.Select(push => push.Failure).ToList(), new[] { first, broken, silent, last }.Select(target => target.Calls.Count).ToList());
        })
        .TheTest
        .ShouldPass<PushOutcome>((because, outcome) =>
        {
            because.ItsTrue($"the profile is still created ({outcome.Result})", outcome.Result == nameof(AccountCreation.Created));
            because.ItsTrue($"every target was pushed to once ({string.Join(",", outcome.Calls)})", outcome.Calls.All(count => count == 1));
            because.ItsTrue($"outcomes come back in the targets' order ({string.Join(",", outcome.Targets)})", outcome.Targets.SequenceEqual(new[] { "home", "broken", "silent", "repository" }));
            because.ItsTrue($"the two working targets hold it ({string.Join(",", outcome.Holds)})", outcome.Holds.SequenceEqual(new[] { true, false, false, true }));
            because.ItsTrue($"the broken target's failure names the exception type, not its text ({outcome.Failures[1]})", outcome.Failures[1] == "The push failed: HttpRequestException." && outcome.Failures[0] is null && outcome.Failures[3] is null);
            because.ItsTrue($"a target that answers nothing is a failure too ({outcome.Failures[2]})", outcome.Failures[2] == "The target gave no result.");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void LeaveNoKeyBehindWhenCreationFails()
    {
        When.A<AccountKeyServiceShould>("tries creations that are cancelled at the prompt, fail at the second key, run on a software store, and are refused for the wrong level", () => this, _ =>
        {
            RecordingPushTarget target = RecordingPushTarget.Verifying("repository", ProcessModes.Dev);

            using HardwareLikeStore cancelledStore = new HardwareLikeStore { FailSign = new DeviceKeyError(DeviceKeyErrorCategory.Cancelled, "dismissed") };
            AccountCreation cancelled = AccountKit.Service(cancelledStore, ProcessModes.Dev, target).CreateAsync(DeviceKind.Phone).GetAwaiter().GetResult();

            using HardwareLikeStore secondKeyStore = new HardwareLikeStore { FailCreateNumber = 2 };
            AccountCreation secondKey = AccountKit.Service(secondKeyStore, ProcessModes.Dev, target).CreateAsync(DeviceKind.Phone).GetAwaiter().GetResult();

            using HardwareLikeStore softwareStore = new HardwareLikeStore { Protection = DeviceKeyProtection.Software };
            AccountCreation software = AccountKit.Service(softwareStore, ProcessModes.Dev, target).CreateAsync(DeviceKind.Phone).GetAwaiter().GetResult();

            using HardwareLikeStore noPromptStore = new HardwareLikeStore { SupportedAccess = new[] { DeviceKeyAccess.None } };
            AccountCreation noPrompt = AccountKit.Service(noPromptStore, ProcessModes.Dev, target).CreateAsync(DeviceKind.Phone).GetAwaiter().GetResult();

            // The service writes prod entries, the appender's verifier only accepts dev chains.
            using HardwareLikeStore levelStore = new HardwareLikeStore();
            AccountKeyService mismatched = new AccountKeyService(levelStore, new AccountKeyChainAppender(AccountKit.Verifier(ProcessModes.Dev), levelStore), new IChainPushTarget[] { target }, new AccountKeyServiceOptions { Level = ProcessModes.Prod });
            AccountCreation wrongLevel = mismatched.CreateAsync(DeviceKind.Phone).GetAwaiter().GetResult();

            return new FailureOutcome(
                Describe(cancelled), cancelledStore.Creates, cancelledStore.Held(),
                Describe(secondKey), secondKeyStore.Creates, secondKeyStore.Held(),
                Describe(software), softwareStore.Creates,
                Describe(noPrompt), noPromptStore.Creates,
                Describe(wrongLevel), levelStore.Held(),
                target.Calls.Count);
        })
        .TheTest
        .ShouldPass<FailureOutcome>((because, outcome) =>
        {
            because.ItsTrue($"a dismissed prompt passes the store's error through ({outcome.Cancelled})", outcome.Cancelled == "DeviceKeyFailed:Cancelled");
            because.ItsTrue($"and both keys it made are gone ({outcome.CancelledCreates} made, {outcome.CancelledHeld} held)", outcome.CancelledCreates == 2 && outcome.CancelledHeld == 0);
            because.ItsTrue($"a failed second key passes its error through ({outcome.SecondKey})", outcome.SecondKey == "DeviceKeyFailed:NotSupported");
            because.ItsTrue($"and the first key is gone ({outcome.SecondKeyCreates} asked, {outcome.SecondKeyHeld} held)", outcome.SecondKeyCreates == 2 && outcome.SecondKeyHeld == 0);
            because.ItsTrue($"a software store is unsupported before any key is made ({outcome.Software}, {outcome.SoftwareCreates})", outcome.Software == "Unsupported" && outcome.SoftwareCreates == 0);
            because.ItsTrue($"so is a store that can't prompt ({outcome.NoPrompt}, {outcome.NoPromptCreates})", outcome.NoPrompt == "Unsupported" && outcome.NoPromptCreates == 0);
            because.ItsTrue($"a genesis for the wrong level is refused ({outcome.WrongLevel})", outcome.WrongLevel.StartsWith("Refused:", StringComparison.Ordinal));
            because.ItsTrue($"and leaves no key ({outcome.WrongLevelHeld})", outcome.WrongLevelHeld == 0);
            because.ItsTrue($"none of them pushed anything ({outcome.Pushes})", outcome.Pushes == 0);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    private static string Describe(AccountCreation creation) => creation switch
    {
        AccountCreation.Created => "Created",
        AccountCreation.Unsupported => "Unsupported",
        AccountCreation.DeviceKeyFailed failed => "DeviceKeyFailed:" + failed.Error.Category,
        AccountCreation.Refused refused => "Refused:" + refused.Refusal.Code,
        _ => creation.GetType().Name
    };

    private sealed record CreatedOutcome(string Result, ProcessModes? ProfileLevel, ProcessModes? GenesisLevel, string? ChainName, DeviceKeyProtection? ChainProtection, string? ProfileLabel,
        bool AccountIdIsDeviceKey, DeviceKeyAccess DeviceAccess, DeviceKeyAccess RequestAccess, bool KeysAskedForHardware, int Signs, List<string?> Reasons, bool PromptTextInEnvelope,
        bool Verifies, int PushCalls, bool PushedGenesis, bool PushHeld);

    private sealed record LabelOutcome(string[] Labels);

    private sealed record PushOutcome(string Result, List<string> Targets, List<bool> Holds, List<string?> Failures, List<int> Calls);

    private sealed record FailureOutcome(string Cancelled, int CancelledCreates, int CancelledHeld, string SecondKey, int SecondKeyCreates, int SecondKeyHeld,
        string Software, int SoftwareCreates, string NoPrompt, int NoPromptCreates, string WrongLevel, int WrongLevelHeld, int Pushes);
}
