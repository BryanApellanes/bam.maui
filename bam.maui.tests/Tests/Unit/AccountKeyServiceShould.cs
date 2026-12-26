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
/// neutral device label, with one prompt, in the level's own key scope; the genesis envelope then goes to every push target. Runs on bam.protocol's real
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
            AccountKeyService service = AccountKit.Service(store, ProcessModes.Test, repository);
            AccountCreation created = service.CreateAsync(DeviceKind.Phone, "Alice's phone: confirm your new profile").GetAwaiter().GetResult();
            AccountCreation.Created? made = created as AccountCreation.Created;
            int pushesDuringCreate = repository.Calls.Count;
            IReadOnlyList<ChainPushOutcome> pushes = made is null ? Array.Empty<ChainPushOutcome>() : service.PushAsync(made.Profile.AccountId, new[] { made.Genesis.Envelope }).GetAwaiter().GetResult();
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
                store.Requests.All(request => request.MinimumProtection == DeviceKeyProtection.Hardware && request.Scope == "acct.test"),
                store.Signs,
                store.Reasons.ToList(),
                Encoding.UTF8.GetString(envelope).Contains("Alice", StringComparison.Ordinal),
                verifies,
                pushesDuringCreate,
                repository.Calls.Count,
                repository.Calls.Count == 1 && repository.Calls[0].AccountId == made?.Profile.AccountId && repository.Calls[0].Envelopes.Count == 1 && repository.Calls[0].Envelopes[0].AsSpan().SequenceEqual(envelope),
                pushes.Count == 1 && pushes[0].Holds && pushes[0].Target == "repository");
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
            because.ItsTrue("both keys were asked for hardware protection, in the test level's scope", outcome.KeysAskedForHardware);
            because.ItsTrue($"creating it prompts once, with the app's text ({outcome.Signs}: {string.Join(" | ", outcome.Reasons)})", outcome.Signs == 1 && outcome.Reasons.SequenceEqual(new string?[] { "Alice's phone: confirm your new profile" }));
            because.ItsTrue("nothing from the prompt text reaches the signed entry", !outcome.PromptTextInEnvelope);
            because.ItsTrue("another verifier accepts the chain", outcome.Verifies);
            because.ItsTrue($"creating pushes nothing, so the app can save the profile first ({outcome.PushesDuringCreate})", outcome.PushesDuringCreate == 0);
            because.ItsTrue($"pushing sends the genesis envelope once, for this account ({outcome.PushCalls})", outcome.PushCalls == 1 && outcome.PushedGenesis);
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
        When.A<AccountKeyServiceShould>("pushes a new genesis to six targets: two that verify, one that throws, one that answers nothing, one that never answers, one whose name throws", () => this, _ =>
        {
            using HardwareLikeStore store = new HardwareLikeStore();
            RecordingPushTarget first = RecordingPushTarget.Verifying("home", ProcessModes.Dev);
            RecordingPushTarget broken = new RecordingPushTarget("broken", _ => throw new HttpRequestException("https://example.test/?token=secret refused"));
            RecordingPushTarget silent = new RecordingPushTarget("silent", _ => null);
            HangingPushTarget hanging = RecordingPushTarget.Hanging("hanging");
            RecordingPushTarget last = RecordingPushTarget.Verifying("repository", ProcessModes.Dev);
            AccountKeyService service = AccountKit.Service(store, ProcessModes.Dev, TimeSpan.FromMilliseconds(300), first, broken, silent, hanging, new BadNameTarget(), last);
            AccountCreation.Created made = (AccountCreation.Created)service.CreateAsync(DeviceKind.Tablet).GetAwaiter().GetResult();
            System.Diagnostics.Stopwatch timer = System.Diagnostics.Stopwatch.StartNew();
            IReadOnlyList<ChainPushOutcome> pushes = service.PushAsync(made.Profile.AccountId, new[] { made.Genesis.Envelope }).GetAwaiter().GetResult();
            long timedMs = timer.ElapsedMilliseconds;

            // A long timeout, cancelled by the caller: the hanging target ignores the token, the push still returns.
            AccountKeyService patient = AccountKit.Service(store, ProcessModes.Dev, TimeSpan.FromMinutes(5), hanging);
            using CancellationTokenSource cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
            timer.Restart();
            IReadOnlyList<ChainPushOutcome> cancelled = patient.PushAsync(made.Profile.AccountId, new[] { made.Genesis.Envelope }, cancel.Token).GetAwaiter().GetResult();
            long cancelledMs = timer.ElapsedMilliseconds;

            // Already cancelled: the target isn't called at all.
            RecordingPushTarget untouched = RecordingPushTarget.Verifying("untouched", ProcessModes.Dev);
            using CancellationTokenSource before = new CancellationTokenSource();
            before.Cancel();
            ChainPushOutcome early = AccountKit.Service(store, ProcessModes.Dev, untouched).PushAsync(made.Profile.AccountId, new[] { made.Genesis.Envelope }, before.Token).GetAwaiter().GetResult().Single();

            return new PushOutcome(pushes.Select(push => push.Target).ToList(), pushes.Select(push => push.Holds).ToList(),
                pushes.Select(push => push.Failure).ToList(), new[] { first.Calls.Count, broken.Calls.Count, silent.Calls.Count, last.Calls.Count }.ToList(), timedMs,
                cancelled.Single().Failure, cancelledMs, early.Failure, untouched.Calls.Count);
        })
        .TheTest
        .ShouldPass<PushOutcome>((because, outcome) =>
        {
            because.ItsTrue($"every recording target was pushed to once ({string.Join(",", outcome.Calls)})", outcome.Calls.All(count => count == 1));
            because.ItsTrue($"outcomes come back in the targets' order ({string.Join(",", outcome.Targets)})", outcome.Targets.SequenceEqual(new[] { "home", "broken", "silent", "hanging", nameof(BadNameTarget), "repository" }));
            because.ItsTrue($"the working targets hold it, including the one with a bad name ({string.Join(",", outcome.Holds)})", outcome.Holds.SequenceEqual(new[] { true, false, false, false, true, true }));
            because.ItsTrue($"the broken target's failure names the exception type, not its text ({outcome.Failures[1]})", outcome.Failures[1] == "The push failed: HttpRequestException." && outcome.Failures[0] is null && outcome.Failures[5] is null);
            because.ItsTrue($"a target that answers nothing is a failure too ({outcome.Failures[2]})", outcome.Failures[2] == "The target gave no result.");
            because.ItsTrue($"a target that never answers times out ({outcome.Failures[3]})", outcome.Failures[3] == "The target didn't answer in time.");
            because.ItsTrue($"and doesn't hold up the rest past the timeout ({outcome.TimedMs} ms)", outcome.TimedMs < 5000);
            because.ItsTrue($"cancelling stops the wait on a target that ignores the token ({outcome.CancelledFailure}, {outcome.CancelledMs} ms)", outcome.CancelledFailure == "The push was cancelled." && outcome.CancelledMs < 5000);
            because.ItsTrue($"a push already cancelled doesn't reach the target ({outcome.EarlyFailure}, {outcome.EarlyCalls} calls)", outcome.EarlyFailure == "The push was cancelled." && outcome.EarlyCalls == 0);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void BoundTargetsThatBlockOrRunOn()
    {
        When.A<AccountKeyServiceShould>("pushes to a target that blocks before returning and one that waits on its token, with a 300 ms timeout", () => this, _ =>
        {
            using HardwareLikeStore store = new HardwareLikeStore();
            BlockingPushTarget blocking = new BlockingPushTarget();
            TokenHonouringTarget honouring = new TokenHonouringTarget();
            RecordingPushTarget after = RecordingPushTarget.Verifying("after", ProcessModes.Dev);
            AccountKeyService service = AccountKit.Service(store, ProcessModes.Dev, TimeSpan.FromMilliseconds(300), blocking, honouring, after);
            AccountCreation.Created made = (AccountCreation.Created)service.CreateAsync(DeviceKind.Phone).GetAwaiter().GetResult();
            System.Diagnostics.Stopwatch timer = System.Diagnostics.Stopwatch.StartNew();
            IReadOnlyList<ChainPushOutcome> pushes = service.PushAsync(made.Profile.AccountId, new[] { made.Genesis.Envelope }).GetAwaiter().GetResult();
            long elapsedMs = timer.ElapsedMilliseconds;
            bool tokenCancelled = honouring.SawCancel.Task.Wait(TimeSpan.FromSeconds(2));

            bool tooLong = false;
            try
            {
                AccountKeyService unused = new AccountKeyService(store, new AccountKeyChainAppender(AccountKit.Verifier(ProcessModes.Dev), store), Array.Empty<IChainPushTarget>(),
                    new AccountKeyServiceOptions { Level = ProcessModes.Dev, PushTimeout = TimeSpan.MaxValue });
            }
            catch (ArgumentException)
            {
                tooLong = true;
            }
            return new BoundOutcome(elapsedMs, pushes.Select(push => push.Failure).ToList(), pushes[2].Holds, tokenCancelled, tooLong);
        })
        .TheTest
        .ShouldPass<BoundOutcome>((because, outcome) =>
        {
            because.ItsTrue($"a target that blocks for 3 s doesn't hold the push past its timeout ({outcome.ElapsedMs} ms)", outcome.ElapsedMs < 2000);
            because.ItsTrue($"both slow targets time out ({outcome.Failures[0]}; {outcome.Failures[1]})", outcome.Failures[0] == "The target didn't answer in time." && outcome.Failures[1] == "The target didn't answer in time.");
            because.ItsTrue("the target after the blocking one still holds the chain", outcome.AfterHolds);
            because.ItsTrue("a target that honours its token sees it cancelled at the timeout", outcome.TokenCancelled);
            because.ItsTrue("a timeout too long for the timer is refused", outcome.TooLongRefused);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void SurviveTargetsWhoseCancelCallbacksThrowOrBlock()
    {
        When.A<AccountKeyServiceShould>("pushes to targets whose cancellation callbacks throw or block, ended by the timeout and then by the caller", () => this, _ =>
        {
            using HardwareLikeStore store = new HardwareLikeStore();
            AccountKeyService probe = AccountKit.Service(store, ProcessModes.Dev);
            AccountCreation.Created made = (AccountCreation.Created)probe.CreateAsync(DeviceKind.Phone).GetAwaiter().GetResult();
            byte[][] envelopes = { made.Genesis.Envelope };

            BadCallbackTarget throwsOnTimeout = new BadCallbackTarget(throws: true);
            BadCallbackTarget blocksOnTimeout = new BadCallbackTarget(throws: false);
            RecordingPushTarget good = RecordingPushTarget.Verifying("good", ProcessModes.Dev);
            AccountKeyService timed = AccountKit.Service(store, ProcessModes.Dev, TimeSpan.FromMilliseconds(300), throwsOnTimeout, blocksOnTimeout, good);
            System.Diagnostics.Stopwatch timer = System.Diagnostics.Stopwatch.StartNew();
            IReadOnlyList<ChainPushOutcome> byTimeout = timed.PushAsync(made.Profile.AccountId, envelopes).GetAwaiter().GetResult();
            long timeoutMs = timer.ElapsedMilliseconds;

            BadCallbackTarget throwsOnCancel = new BadCallbackTarget(throws: true);
            BadCallbackTarget blocksOnCancel = new BadCallbackTarget(throws: false);
            AccountKeyService patient = AccountKit.Service(store, ProcessModes.Dev, TimeSpan.FromMinutes(5), throwsOnCancel, blocksOnCancel);
            using CancellationTokenSource cancel = new CancellationTokenSource();
            Task<IReadOnlyList<ChainPushOutcome>> pending = patient.PushAsync(made.Profile.AccountId, envelopes, cancel.Token);
            Thread.Sleep(200);
            timer.Restart();
            cancel.Cancel();
            long cancelReturnedMs = timer.ElapsedMilliseconds;
            IReadOnlyList<ChainPushOutcome> byCancel = pending.GetAwaiter().GetResult();
            long cancelMs = timer.ElapsedMilliseconds;

            // The callbacks did run, off the push; give the throwing ones time to throw where nothing observes them.
            bool callbacksRan = new[] { throwsOnTimeout, blocksOnTimeout, throwsOnCancel, blocksOnCancel }.All(target => target.CallbackRan.Task.Wait(TimeSpan.FromSeconds(2)));
            Thread.Sleep(500);
            return new CallbackOutcome(timeoutMs, byTimeout.Select(push => push.Failure).ToList(), byTimeout[2].Holds, cancelReturnedMs, cancelMs,
                byCancel.Select(push => push.Failure).ToList(), callbacksRan);
        })
        .TheTest
        .ShouldPass<CallbackOutcome>((because, outcome) =>
        {
            because.ItsTrue($"the timeout ends the push on time though a callback blocks for 3 s ({outcome.TimeoutMs} ms)", outcome.TimeoutMs < 2000);
            because.ItsTrue($"both bad targets time out and the good one holds ({string.Join("; ", outcome.TimeoutFailures)})", outcome.TimeoutFailures.Take(2).All(failure => failure == "The target didn't answer in time.") && outcome.GoodHolds);
            because.ItsTrue($"the caller's Cancel returns at once: no target callback runs on its thread ({outcome.CancelReturnedMs} ms)", outcome.CancelReturnedMs < 1000);
            because.ItsTrue($"and the push ends promptly, both cancelled ({outcome.CancelMs} ms; {string.Join("; ", outcome.CancelFailures)})", outcome.CancelMs < 2000 && outcome.CancelFailures.All(failure => failure == "The push was cancelled."));
            because.ItsTrue("every target's token was cancelled, and a callback that threw didn't end the process", outcome.CallbacksRan);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void CreateKeysOffTheCallersThread()
    {
        When.A<AccountKeyServiceShould>("creates a profile and records which thread the store's creates ran on", () => this, _ =>
        {
            using HardwareLikeStore store = new HardwareLikeStore();
            int caller = Environment.CurrentManagedThreadId;
            bool created = AccountKit.Service(store, ProcessModes.Dev).CreateAsync(DeviceKind.Phone).GetAwaiter().GetResult().IsCreated;
            return new ThreadOutcome(created, caller, store.CreateThreads.ToList());
        })
        .TheTest
        .ShouldPass<ThreadOutcome>((because, outcome) =>
        {
            because.ItsTrue("the profile is created", outcome.Created);
            because.ItsTrue($"neither key was created on the caller's thread ({outcome.Caller}: {string.Join(",", outcome.CreateThreads)})", outcome.CreateThreads.Count == 2 && outcome.CreateThreads.All(thread => thread != outcome.Caller));
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void SayWhichPushResultsMeanTheTargetHoldsTheChain()
    {
        When.A<AccountKeyServiceShould>("asks Holds of every push result case", () => this, _ =>
        {
            using HardwareLikeStore store = new HardwareLikeStore();
            AccountCreation.Created made = (AccountCreation.Created)AccountKit.Service(store, ProcessModes.Dev).CreateAsync(DeviceKind.Phone).GetAwaiter().GetResult();
            AccountKeyPushResult[] results =
            {
                new AccountKeyPushResult.Extended(made.Genesis.State, 0),
                new AccountKeyPushResult.AlreadyHeld(),
                new AccountKeyPushResult.Behind(),
                new AccountKeyPushResult.Settled(made.Genesis.State, 1, new[] { "h" }),
                new AccountKeyPushResult.Refused(AccountKeyRefusal.MalformedEntry, 0, "no"),
                new AccountKeyPushResult.ConflictBelowHead(1, "h", "s"),
                new AccountKeyPushResult.Fork(1, new[] { "a" }, new[] { "b" }),
            };
            return new HoldsOutcome(results.Select(result => new ChainPushOutcome("t", result, null).Holds).ToList(), new ChainPushOutcome("t", null, "failed").Holds);
        })
        .TheTest
        .ShouldPass<HoldsOutcome>((because, outcome) =>
        {
            because.ItsTrue($"extended, already held, behind and settled hold; refused, conflict and fork don't ({string.Join(",", outcome.Holds)})", outcome.Holds.SequenceEqual(new[] { true, true, true, true, false, false, false }));
            because.ItsTrue("a failure doesn't hold", !outcome.FailureHolds);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void KeepEachLevelsKeysInItsOwnScope()
    {
        When.A<AccountKeyServiceShould>("creates a dev profile and a test profile in one store, and one with an explicit scope", () => this, _ =>
        {
            using HardwareLikeStore store = new HardwareLikeStore();
            bool dev = AccountKit.Service(store, ProcessModes.Dev).CreateAsync(DeviceKind.Phone).GetAwaiter().GetResult().IsCreated;
            bool test = AccountKit.Service(store, ProcessModes.Test).CreateAsync(DeviceKind.Phone).GetAwaiter().GetResult().IsCreated;
            AccountKeyService custom = new AccountKeyService(store, new AccountKeyChainAppender(AccountKit.Verifier(ProcessModes.Prod), store), Array.Empty<IChainPushTarget>(),
                new AccountKeyServiceOptions { Level = ProcessModes.Prod, Scope = "acct.prod.custom" });
            bool prod = custom.CreateAsync(DeviceKind.Phone).GetAwaiter().GetResult().IsCreated;
            return new ScopeOutcome(dev && test && prod, store.Held("acct.dev"), store.Held("acct.test"), store.Held("acct.prod"), store.Held("acct.prod.custom"),
                AccountKeyServiceOptions.ScopeFor(ProcessModes.Prod));
        })
        .TheTest
        .ShouldPass<ScopeOutcome>((because, outcome) =>
        {
            because.ItsTrue("all three profiles are created", outcome.AllCreated);
            because.ItsTrue($"dev and test keys are listed apart ({outcome.Dev}, {outcome.Test})", outcome.Dev == 2 && outcome.Test == 2);
            because.ItsTrue($"an explicit scope is used as given ({outcome.ProdDefault}, {outcome.ProdCustom})", outcome.ProdDefault == 0 && outcome.ProdCustom == 2);
            because.ItsTrue($"the prod default is acct.prod ({outcome.ProdScope})", outcome.ProdScope == "acct.prod");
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

            List<string> thrown = new List<string>();
            List<int> thrownHeld = new List<int>();
            foreach (string step in new[] { "capabilities", "create1", "create2", "get", "sign" })
            {
                using HardwareLikeStore throwing = new HardwareLikeStore { ThrowAt = step };
                thrown.Add(Describe(AccountKit.Service(throwing, ProcessModes.Dev, target).CreateAsync(DeviceKind.Phone).GetAwaiter().GetResult()));
                thrownHeld.Add(throwing.Held());
            }
            using CancellationTokenSource cancelSource = new CancellationTokenSource();
            using HardwareLikeStore cancelThrowing = new HardwareLikeStore { ThrowAt = "create2", CancelOnThrow = cancelSource };
            string cancelThrown = Describe(AccountKit.Service(cancelThrowing, ProcessModes.Dev, target).CreateAsync(DeviceKind.Phone, null, cancelSource.Token).GetAwaiter().GetResult());
            int cancelThrownHeld = cancelThrowing.Held();

            // The service writes prod entries, the appender's verifier only accepts dev chains.
            using HardwareLikeStore levelStore = new HardwareLikeStore();
            AccountKeyService mismatched = new AccountKeyService(levelStore, new AccountKeyChainAppender(AccountKit.Verifier(ProcessModes.Dev), levelStore), new IChainPushTarget[] { target }, new AccountKeyServiceOptions { Level = ProcessModes.Prod });
            AccountCreation wrongLevel = mismatched.CreateAsync(DeviceKind.Phone).GetAwaiter().GetResult();

            return new FailureOutcome(
                Describe(cancelled), cancelledStore.Creates, cancelledStore.Held(),
                Describe(secondKey), secondKeyStore.Creates, secondKeyStore.Held(),
                Describe(software), softwareStore.Creates,
                Describe(noPrompt), noPromptStore.Creates,
                Describe(wrongLevel), levelStore.Held("acct.prod"), levelStore.Signs,
                thrown, thrownHeld, cancelThrown, cancelThrownHeld,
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
            because.ItsTrue($"without prompting the person first ({outcome.WrongLevelSigns})", outcome.WrongLevelSigns == 0);
            because.ItsTrue($"a store that throws gives a platform failure at every step ({string.Join(",", outcome.Thrown)})", outcome.Thrown.All(result => result == "DeviceKeyFailed:PlatformFailure"));
            because.ItsTrue($"and leaves no key at any step ({string.Join(",", outcome.ThrownHeld)})", outcome.ThrownHeld.All(held => held == 0));
            because.ItsTrue($"a store that throws on a cancelled token gives Cancelled and leaves no key ({outcome.CancelThrown}, {outcome.CancelThrownHeld})", outcome.CancelThrown == "DeviceKeyFailed:Cancelled" && outcome.CancelThrownHeld == 0);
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
        bool Verifies, int PushesDuringCreate, int PushCalls, bool PushedGenesis, bool PushHeld);

    private sealed record LabelOutcome(string[] Labels);

    private sealed record PushOutcome(List<string> Targets, List<bool> Holds, List<string?> Failures, List<int> Calls, long TimedMs, string? CancelledFailure, long CancelledMs, string? EarlyFailure, int EarlyCalls);

    private sealed record FailureOutcome(string Cancelled, int CancelledCreates, int CancelledHeld, string SecondKey, int SecondKeyCreates, int SecondKeyHeld,
        string Software, int SoftwareCreates, string NoPrompt, int NoPromptCreates, string WrongLevel, int WrongLevelHeld, int WrongLevelSigns,
        List<string> Thrown, List<int> ThrownHeld, string CancelThrown, int CancelThrownHeld, int Pushes);

    private sealed record BoundOutcome(long ElapsedMs, List<string?> Failures, bool AfterHolds, bool TokenCancelled, bool TooLongRefused);

    private sealed record CallbackOutcome(long TimeoutMs, List<string?> TimeoutFailures, bool GoodHolds, long CancelReturnedMs, long CancelMs, List<string?> CancelFailures, bool CallbacksRan);

    private sealed record ThreadOutcome(bool Created, int Caller, List<int> CreateThreads);

    private sealed record HoldsOutcome(List<bool> Holds, bool FailureHolds);

    private sealed record ScopeOutcome(bool AllCreated, int Dev, int Test, int ProdDefault, int ProdCustom, string ProdScope);
}
