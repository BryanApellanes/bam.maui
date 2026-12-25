using System.Security.Cryptography;
using Bam.DependencyInjection;
using Bam.Encryption.DeviceKeys;
using Bam.Maui.DeviceKeys;
using Bam.Maui.Tests.TestClasses;
using Bam.Test;

namespace Bam.Maui.Tests.Unit;

/// <summary>The native device-key store's rules over a fake platform (bam.maui#27).</summary>
[UnitTestMenu("NativeDeviceKeyStore Should", Selector = "ndks")]
public class NativeDeviceKeyStoreShould : UnitTestMenuContainer
{
    private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    public NativeDeviceKeyStoreShould(ServiceRegistry serviceRegistry) : base(serviceRegistry) { }

    [UnitTest]
    public void CreateSignReadListAndDeleteAKey()
    {
        After.Setup(reg => reg.Set(new FakeNativeKeyPlatform()))
        .When<FakeNativeKeyPlatform>("creates a key, signs, reads it back, lists, and deletes it twice", (platform, reg) =>
        {
            NativeDeviceKeyStore store = Store(platform);
            DeviceKeyCapabilities capabilities = Wait(store.GetCapabilitiesAsync());
            DeviceKeyResult<DeviceKeyInfo> created = Wait(store.CreateAsync(new DeviceKeyCreateRequest { Scope = "radix", Access = DeviceKeyAccess.BiometryCurrentSet }));
            DeviceKeyInfo info = created.Value!;
            byte[] data = new byte[] { 1, 2, 3 };
            DeviceKeyResult<DeviceKeySignature> signed = Wait(store.SignAsync(info.Id, data, "Sign the admin challenge"));
            bool verifies = platform.Verifies(NativeKeyAlias.For(info.Id), data, signed.Value!.Der);
            DeviceKeyInfo read = Wait(store.GetAsync(info.Id)).Value!;
            IReadOnlyList<DeviceKeyInfo> listed = Wait(store.ListAsync("radix")).Value!;
            bool first = Wait(store.DeleteAsync(info.Id)).Value;
            DeviceKeyResult<bool> second = Wait(store.DeleteAsync(info.Id));
            DeviceKeyErrorCategory? afterDelete = Wait(store.GetAsync(info.Id)).Error?.Category;
            return new LifecycleOutcome(capabilities.IsSupported, capabilities.Protection, created.Succeeded, DeviceKeyId.IsValidName(info.Id.Alias), info.Protection, info.Access, info.CreatedUtc,
                info.Fingerprint == CanonicalSpki.FingerprintOf(info.PublicKeySpki).Value, info.Attestation is null, verifies, signed.Value.Algorithm, platform.LastPrompt,
                read.Fingerprint == info.Fingerprint, listed.Count, first, second.Succeeded && !second.Value, afterDelete, platform.Generated[0].Policy.BoundToBiometricSet);
        })
        .TheTest
        .ShouldPass<LifecycleOutcome>((because, outcome) =>
        {
            because.ItsTrue("the store reports StrongBox hardware", outcome.Supported && outcome.BestProtection == DeviceKeyProtection.StrongBox);
            because.ItsTrue("a key is made under a fresh valid alias", outcome.Created && outcome.AliasValid);
            because.ItsTrue("it lives in StrongBox, bound to the biometric set", outcome.Protection == DeviceKeyProtection.StrongBox && outcome.Access == DeviceKeyAccess.BiometryCurrentSet && outcome.BoundToSet);
            because.ItsTrue("created now", outcome.CreatedUtc == Now);
            because.ItsTrue("its fingerprint is the canonical SPKI's", outcome.FingerprintCanonical);
            because.ItsTrue("no attestation without a challenge", outcome.NoAttestation);
            because.ItsTrue("the signature verifies with the key", outcome.Verifies && outcome.Algorithm == DeviceKeyAlgorithm.SignatureAlgorithm);
            because.ItsTrue("the caller's prompt reaches the platform", outcome.Prompt == "Sign the admin challenge");
            because.ItsTrue("reading it back gives the same key", outcome.ReadSame);
            because.ItsTrue("the scope lists it", outcome.Listed == 1);
            because.ItsTrue("delete is idempotent", outcome.FirstDelete && outcome.SecondDeleteQuiet);
            because.ItsTrue("a deleted key is not found", outcome.AfterDelete == DeviceKeyErrorCategory.KeyNotFound);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void DescribeAnAppleKeyFromItsRawPoint()
    {
        After.Setup(reg => reg.Set(new FakeNativeKeyPlatform { Format = NativePublicKeyFormat.UncompressedPoint, HasStrongBox = false, SupportsAttestation = false }))
        .When<FakeNativeKeyPlatform>("creates a Secure Enclave key, which reports a 65-byte point", (platform, reg) =>
        {
            NativeDeviceKeyStore store = Store(platform);
            DeviceKeyInfo info = Wait(store.CreateAsync(new DeviceKeyCreateRequest { Scope = "radix", Alias = "profile" })).Value!;
            byte[] point = platform.Find(NativeKeyAlias.For(info.Id))!.PublicKey;
            byte[] expected = CanonicalSpki.FromUncompressedPoint(point).Value!;
            DeviceKeyResult<DeviceKeyInfo> attested = Wait(store.CreateAsync(new DeviceKeyCreateRequest { Scope = "radix", Alias = "attested", AttestationChallenge = new byte[] { 9 } }));
            bool challengeWithheld = platform.Generated[^1].Challenge is null;
            return new AppleOutcome(info.PublicKeySpki.SequenceEqual(expected), info.Protection, info.Id.Alias, attested.Succeeded && attested.Value!.Attestation is null && challengeWithheld);
        })
        .TheTest
        .ShouldPass<AppleOutcome>((because, outcome) =>
        {
            because.ItsTrue("the point becomes the canonical SPKI", outcome.CanonicalFromPoint);
            because.ItsTrue("Secure Enclave keys are hardware keys", outcome.Protection == DeviceKeyProtection.Hardware);
            because.ItsTrue("the requested alias is kept", outcome.Alias == "profile");
            because.ItsTrue("a challenge it can't attest is ignored: the key is made with no attestation (the contract)", outcome.ChallengeIgnored);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void FallBackFromStrongBoxButNeverBelowTheMinimum()
    {
        After.Setup(reg => reg.Set(new FakeNativeKeyPlatform()))
        .When<FakeNativeKeyPlatform>("StrongBox unavailable, StrongBox required, and a platform that reports weaker than asked", (platform, reg) =>
        {
            platform.StrongBoxFailure = new NativeKeyException(NativeKeyFailure.NotAvailable, "strongbox busy");
            DeviceKeyResult<DeviceKeyInfo> fellBack = Wait(Store(platform).CreateAsync(new DeviceKeyCreateRequest { Scope = "radix", Alias = "a" }));
            string attempts = string.Join(",", platform.Generated.Select(g => g.StrongBox ? "strongbox" : "tee"));

            FakeNativeKeyPlatform required = new FakeNativeKeyPlatform { StrongBoxFailure = new NativeKeyException(NativeKeyFailure.NotAvailable, "strongbox busy") };
            DeviceKeyResult<DeviceKeyInfo> refused = Wait(Store(required).CreateAsync(new DeviceKeyCreateRequest { Scope = "radix", Alias = "b", MinimumProtection = DeviceKeyProtection.StrongBox }));
            string requiredAttempts = string.Join(",", required.Generated.Select(g => g.StrongBox ? "strongbox" : "tee"));

            FakeNativeKeyPlatform noStrongBox = new FakeNativeKeyPlatform { HasStrongBox = false };
            DeviceKeyResult<DeviceKeyInfo> missing = Wait(Store(noStrongBox).CreateAsync(new DeviceKeyCreateRequest { Scope = "radix", Alias = "c", MinimumProtection = DeviceKeyProtection.StrongBox }));

            FakeNativeKeyPlatform liar = new FakeNativeKeyPlatform { HasStrongBox = false, TeeReports = DeviceKeyProtection.Software };
            DeviceKeyResult<DeviceKeyInfo> weak = Wait(Store(liar).CreateAsync(new DeviceKeyCreateRequest { Scope = "radix", Alias = "d" }));
            bool weakKept = liar.Find(NativeKeyAlias.For(new DeviceKeyId("radix", "d"))) is not null;

            FakeNativeKeyPlatform otherFailure = new FakeNativeKeyPlatform { StrongBoxFailure = new NativeKeyException(NativeKeyFailure.Other, "keystore broke") };
            DeviceKeyResult<DeviceKeyInfo> broke = Wait(Store(otherFailure).CreateAsync(new DeviceKeyCreateRequest { Scope = "radix", Alias = "e" }));
            return new FallbackOutcome(fellBack.Value?.Protection, attempts, refused.Error?.Category, requiredAttempts, missing.Error?.Category, noStrongBox.Generated.Count,
                weak.Error?.Category, weakKept, broke.Error?.Category, otherFailure.Generated.Count);
        })
        .TheTest
        .ShouldPass<FallbackOutcome>((because, outcome) =>
        {
            because.ItsTrue("StrongBox, then the TEE: " + outcome.Attempts, outcome.Attempts == "strongbox,tee" && outcome.FellBackTo == DeviceKeyProtection.Hardware);
            because.ItsTrue("a StrongBox minimum doesn't fall back: " + outcome.RequiredAttempts, outcome.RequiredAttempts == "strongbox" && outcome.Required == DeviceKeyErrorCategory.NotSupported);
            because.ItsTrue("no StrongBox at all is refused before any key is made", outcome.Missing == DeviceKeyErrorCategory.NotSupported && outcome.MissingGenerated == 0);
            because.ItsTrue("a key weaker than asked is refused and removed", outcome.Weak == DeviceKeyErrorCategory.NotSupported && !outcome.WeakKept);
            because.ItsTrue("only an unavailable StrongBox falls back; other failures stop", outcome.Broke == DeviceKeyErrorCategory.PlatformFailure && outcome.BrokeGenerated == 1);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void AttestWhenAskedAndRefuseDuplicates()
    {
        After.Setup(reg => reg.Set(new FakeNativeKeyPlatform()))
        .When<FakeNativeKeyPlatform>("creates an attested key, then the same alias again", (platform, reg) =>
        {
            NativeDeviceKeyStore store = Store(platform);
            byte[] challenge = new byte[] { 7, 7, 7 };
            DeviceKeyInfo attested = Wait(store.CreateAsync(new DeviceKeyCreateRequest { Scope = "radix", Alias = "phone", AttestationChallenge = challenge })).Value!;
            int generated = platform.Generated.Count;
            DeviceKeyResult<DeviceKeyInfo> duplicate = Wait(store.CreateAsync(new DeviceKeyCreateRequest { Scope = "radix", Alias = "phone" }));
            DeviceKeyResult<DeviceKeyInfo> emptyChallenge = Wait(store.CreateAsync(new DeviceKeyCreateRequest { Scope = "radix", Alias = "empty", AttestationChallenge = Array.Empty<byte>() }));
            DeviceKeyInfo read = Wait(store.GetAsync(attested.Id)).Value!;
            return new AttestOutcome(attested.Attestation?.Format, attested.Attestation?.Certificates.Count ?? 0, platform.Generated[0].Challenge?.SequenceEqual(challenge) == true,
                duplicate.Error?.Category, platform.Generated.Count - generated == 1, emptyChallenge.Value?.Attestation is null && platform.Generated[^1].Challenge is null, read.Attestation is null);
        })
        .TheTest
        .ShouldPass<AttestOutcome>((because, outcome) =>
        {
            because.ItsTrue("an android-key attestation with the chain", outcome.Format == DeviceKeyAttestation.AndroidKey && outcome.Certificates == 2);
            because.ItsTrue("over the caller's challenge", outcome.ChallengePassed);
            because.ItsTrue("a taken alias is refused without making a key", outcome.Duplicate == DeviceKeyErrorCategory.AlreadyExists && outcome.OnlyEmptyMade);
            because.ItsTrue("an empty challenge asks for no attestation", outcome.EmptyNotAttested);
            because.ItsTrue("attestation is reported at creation only", outcome.ReadNotAttested);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void ReportEveryPlatformFailureInTheContractsCategories()
    {
        After.Setup(reg => reg.Set(new FakeNativeKeyPlatform()))
        .When<FakeNativeKeyPlatform>("signs through each failure, a malformed signature, a cancel, and a missing key", (platform, reg) =>
        {
            NativeDeviceKeyStore store = Store(platform);
            DeviceKeyId id = Wait(store.CreateAsync(new DeviceKeyCreateRequest { Scope = "radix", Alias = "k" })).Value!.Id;
            List<string> categories = new List<string>();
            foreach (NativeKeyFailure failure in Enum.GetValues<NativeKeyFailure>())
            {
                platform.Failures["sign"] = new NativeKeyException(failure, failure.ToString());
                categories.Add(failure + "=" + Wait(store.SignAsync(id, new byte[] { 1 })).Error?.Category);
            }
            platform.Failures.Remove("sign");
            platform.SignatureOverride = new byte[] { 0x30, 0x00 };
            DeviceKeyErrorCategory? malformed = Wait(store.SignAsync(id, new byte[] { 1 })).Error?.Category;
            platform.SignatureOverride = null;
            using CancellationTokenSource source = new CancellationTokenSource();
            source.Cancel();
            DeviceKeyErrorCategory? cancelled = Wait(store.SignAsync(id, new byte[] { 1 }, null, source.Token)).Error?.Category;
            DeviceKeyErrorCategory? missing = Wait(store.SignAsync(new DeviceKeyId("radix", "gone"), new byte[] { 1 })).Error?.Category;
            DeviceKeyErrorCategory? empty = Wait(store.SignAsync(id, Array.Empty<byte>())).Error?.Category;
            platform.Failures["delete"] = new NativeKeyException(NativeKeyFailure.KeyNotFound, "gone");
            DeviceKeyResult<bool> deleteGone = Wait(store.DeleteAsync(id));
            platform.Failures["probe"] = new NativeKeyException(NativeKeyFailure.NotAvailable, "keystore unavailable");
            DeviceKeyCapabilities probeFailed = Wait(store.GetCapabilitiesAsync());
            return new FailureOutcome(string.Join(",", categories), malformed, cancelled, missing, empty, deleteGone.Succeeded && !deleteGone.Value, probeFailed.IsSupported, probeFailed.Reason);
        })
        .TheTest
        .ShouldPass<FailureOutcome>((because, outcome) =>
        {
            // KeyNotFound from the platform for a key this store made means the OS removed it.
            because.ItsTrue("each failure maps to its category: " + outcome.Categories, outcome.Categories ==
                "Other=PlatformFailure,Cancelled=Cancelled,AuthenticationFailed=UserVerificationFailed,KeyInvalidated=KeyInvalidated,KeyNotFound=KeyInvalidated,AlreadyExists=AlreadyExists,NotAvailable=NotSupported");
            because.ItsTrue("a signature that isn't DER P-256 is a platform failure", outcome.Malformed == DeviceKeyErrorCategory.PlatformFailure);
            because.ItsTrue("a cancelled caller is cancelled", outcome.Cancelled == DeviceKeyErrorCategory.Cancelled);
            because.ItsTrue("a missing key is not found", outcome.Missing == DeviceKeyErrorCategory.KeyNotFound);
            because.ItsTrue("nothing to sign is an invalid request", outcome.Empty == DeviceKeyErrorCategory.InvalidRequest);
            because.ItsTrue("deleting a key the OS already removed is quiet", outcome.DeleteGoneQuiet);
            because.ItsTrue("a keystore that can't be probed is unsupported, with why", !outcome.ProbeSupported && outcome.ProbeReason == "keystore unavailable");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void ListOnlyItsOwnKeysInTheScope()
    {
        After.Setup(reg => reg.Set(new FakeNativeKeyPlatform()))
        .When<FakeNativeKeyPlatform>("holds keys in two scopes, one a prefix of the other, plus names it didn't make", (platform, reg) =>
        {
            ManualClock clock = new ManualClock(Now);
            NativeDeviceKeyStore store = new NativeDeviceKeyStore(platform, clock);
            Wait(store.CreateAsync(new DeviceKeyCreateRequest { Scope = "radix", Alias = "second" }));
            clock.Now = Now.AddMinutes(-5);
            Wait(store.CreateAsync(new DeviceKeyCreateRequest { Scope = "radix", Alias = "first" }));
            Wait(store.CreateAsync(new DeviceKeyCreateRequest { Scope = "radix2", Alias = "other" }));
            platform.ForeignNames.Add("bam.devicekey/radix/Not-Valid");
            platform.ForeignNames.Add("bam.devicekey/radix/a/b");
            IReadOnlyList<DeviceKeyInfo> listed = Wait(store.ListAsync("radix")).Value!;
            platform.NamesIgnorePrefix = true;
            string unfiltered = string.Join(",", Wait(store.ListAsync("radix")).Value!.Select(info => info.Id.Alias));
            string prefix = NativeKeyAlias.ScopePrefix("radix");
            bool prefixSeparates = !NativeKeyAlias.For(new DeviceKeyId("radix2", "other")).StartsWith(prefix, StringComparison.Ordinal);
            DeviceKeyErrorCategory? badScope = Wait(store.ListAsync("Bad Scope")).Error?.Category;
            DeviceKeyErrorCategory? unsupportedAccess = Wait(Store(new FakeNativeKeyPlatform { SupportedAccess = new[] { DeviceKeyAccess.None } })
                .CreateAsync(new DeviceKeyCreateRequest { Scope = "radix", Access = DeviceKeyAccess.Biometry })).Error?.Category;
            DeviceKeyErrorCategory? noHardware = Wait(Store(new FakeNativeKeyPlatform { HasHardware = false })
                .CreateAsync(new DeviceKeyCreateRequest { Scope = "radix" })).Error?.Category;
            return new ListOutcome(string.Join(",", listed.Select(info => info.Id.Alias)), badScope, unsupportedAccess, noHardware, unfiltered, prefixSeparates);
        })
        .TheTest
        .ShouldPass<ListOutcome>((because, outcome) =>
        {
            because.ItsTrue("only this scope's keys, oldest first: " + outcome.Aliases, outcome.Aliases == "first,second");
            because.ItsTrue("a platform that lists every name still yields only this scope: " + outcome.Unfiltered, outcome.Unfiltered == "first,second");
            because.ItsTrue("one scope's prefix never matches a scope that starts with it", outcome.PrefixSeparates);
            because.ItsTrue("an invalid scope is refused", outcome.BadScope == DeviceKeyErrorCategory.InvalidRequest);
            because.ItsTrue("an access the platform can't enforce is refused", outcome.UnsupportedAccess == DeviceKeyErrorCategory.NotSupported);
            because.ItsTrue("no key hardware means no keys", outcome.NoHardware == DeviceKeyErrorCategory.NotSupported);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void ReportAKeyTheOsRemovedAsInvalidatedUntilItIsDeleted()
    {
        After.Setup(reg => reg.Set(new FakeNativeKeyPlatform()))
        .When<FakeNativeKeyPlatform>("makes a key, lets the OS drop it, then uses, lists, deletes and remakes it", (platform, reg) =>
        {
            NativeDeviceKeyStore store = Store(platform);
            DeviceKeyId id = Wait(store.CreateAsync(new DeviceKeyCreateRequest { Scope = "radix", Alias = "phone" })).Value!.Id;
            string name = NativeKeyAlias.For(id);
            bool notedOnCreate = platform.Notes.Contains(name);
            platform.Drop(name);
            DeviceKeyErrorCategory? sign = Wait(store.SignAsync(id, new byte[] { 1 })).Error?.Category;
            DeviceKeyErrorCategory? get = Wait(store.GetAsync(id)).Error?.Category;
            DeviceKeyErrorCategory? never = Wait(store.SignAsync(new DeviceKeyId("radix", "never"), new byte[] { 1 })).Error?.Category;
            DeviceKeyResult<bool> deleted = Wait(store.DeleteAsync(id));
            bool noteCleared = !platform.Notes.Contains(name);
            DeviceKeyErrorCategory? afterDelete = Wait(store.SignAsync(id, new byte[] { 1 })).Error?.Category;
            bool remade = Wait(store.CreateAsync(new DeviceKeyCreateRequest { Scope = "radix", Alias = "phone" })).Succeeded && platform.Notes.Contains(name);

            platform.InvalidatedOnRead.Add(name);
            Wait(store.CreateAsync(new DeviceKeyCreateRequest { Scope = "radix", Alias = "other" }));
            DeviceKeyResult<IReadOnlyList<DeviceKeyInfo>> listed = Wait(store.ListAsync("radix"));
            DeviceKeyErrorCategory? readInvalidated = Wait(store.GetAsync(id)).Error?.Category;
            return new InvalidatedOutcome(notedOnCreate, sign, get, never, deleted.Succeeded && !deleted.Value, noteCleared, afterDelete, remade,
                listed.Succeeded ? string.Join(",", listed.Value!.Select(info => info.Id.Alias)) : "failed", readInvalidated);
        })
        .TheTest
        .ShouldPass<InvalidatedOutcome>((because, outcome) =>
        {
            because.ItsTrue("a made key is noted", outcome.NotedOnCreate);
            because.ItsTrue("signing a removed key says invalidated", outcome.Sign == DeviceKeyErrorCategory.KeyInvalidated);
            because.ItsTrue("reading it says invalidated", outcome.Get == DeviceKeyErrorCategory.KeyInvalidated);
            because.ItsTrue("a key never made is still not found", outcome.Never == DeviceKeyErrorCategory.KeyNotFound);
            because.ItsTrue("delete clears it quietly", outcome.DeletedQuietly && outcome.NoteCleared);
            because.ItsTrue("after delete it is simply not found", outcome.AfterDelete == DeviceKeyErrorCategory.KeyNotFound);
            because.ItsTrue("it can be made again, and is noted again", outcome.Remade);
            because.ItsTrue("a list skips a key the OS disabled rather than failing: " + outcome.Listed, outcome.Listed == "other");
            because.ItsTrue("reading the disabled key says invalidated", outcome.ReadInvalidated == DeviceKeyErrorCategory.KeyInvalidated);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void NeverReturnASignatureForACancelledRequestOrThrow()
    {
        After.Setup(reg => reg.Set(new FakeNativeKeyPlatform()))
        .When<FakeNativeKeyPlatform>("cancels while the prompt is up, and meets raw platform exceptions", (platform, reg) =>
        {
            NativeDeviceKeyStore store = Store(platform);
            DeviceKeyId id = Wait(store.CreateAsync(new DeviceKeyCreateRequest { Scope = "radix", Alias = "k" })).Value!.Id;
            using CancellationTokenSource source = new CancellationTokenSource();
            platform.DuringSign = source.Cancel;
            DeviceKeyResult<DeviceKeySignature> midPrompt = Wait(store.SignAsync(id, new byte[] { 1 }, null, source.Token));
            platform.DuringSign = null;

            using CancellationTokenSource cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            bool capabilitiesQuiet = Wait(store.GetCapabilitiesAsync(cancelled.Token)).IsSupported;
            DeviceKeyErrorCategory? createCancelled = Wait(Store(new FakeNativeKeyPlatform { HasHardware = false })
                .CreateAsync(new DeviceKeyCreateRequest { Scope = "radix" }, cancelled.Token)).Error?.Category;

            List<string> raw = new List<string>();
            foreach (string call in new[] { "find", "sign", "delete", "names" })
            {
                platform.RawFailures[call] = new InvalidOperationException("java says no");
                DeviceKeyErrorCategory? category = call switch
                {
                    "find" => Wait(store.GetAsync(id)).Error?.Category,
                    "sign" => Wait(store.SignAsync(id, new byte[] { 1 })).Error?.Category,
                    "delete" => Wait(store.DeleteAsync(id)).Error?.Category,
                    _ => Wait(store.ListAsync("radix")).Error?.Category
                };
                raw.Add(call + "=" + category);
                platform.RawFailures.Remove(call);
            }
            platform.RawFailures["probe"] = new InvalidOperationException("java says no");
            DeviceKeyCapabilities probe = Wait(store.GetCapabilitiesAsync());
            DeviceKeyErrorCategory? createRaw = Wait(store.CreateAsync(new DeviceKeyCreateRequest { Scope = "radix" })).Error?.Category;
            return new CancelOutcome(midPrompt.Error?.Category, midPrompt.Value is null, capabilitiesQuiet, createCancelled, string.Join(",", raw), probe.IsSupported, createRaw);
        })
        .TheTest
        .ShouldPass<CancelOutcome>((because, outcome) =>
        {
            because.ItsTrue("a signature finished after the caller cancelled is not returned", outcome.MidPrompt == DeviceKeyErrorCategory.Cancelled && outcome.NoSignature);
            because.ItsTrue("capabilities answer a cancelled token without throwing", outcome.CapabilitiesQuiet);
            because.ItsTrue("a cancelled create says cancelled even on a device with no hardware", outcome.CreateCancelled == DeviceKeyErrorCategory.Cancelled);
            because.ItsTrue("raw exceptions become platform failures: " + outcome.Raw, outcome.Raw == "find=PlatformFailure,sign=PlatformFailure,delete=PlatformFailure,names=PlatformFailure");
            because.ItsTrue("a probe that throws is unsupported, and create fails as a result", !outcome.ProbeSupported && outcome.CreateRaw == DeviceKeyErrorCategory.PlatformFailure);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void MakeOneKeyPerAliasAndLeaveNothingBehindAFailedCreate()
    {
        After.Setup(reg => reg.Set(new FakeNativeKeyPlatform { GenerateDelayMilliseconds = 100 }))
        .When<FakeNativeKeyPlatform>("races two creates of one alias, fails a read-back, and asks for presence", (platform, reg) =>
        {
            DeviceKeyCreateRequest request = new DeviceKeyCreateRequest { Scope = "radix", Alias = "race" };
            Task<DeviceKeyResult<DeviceKeyInfo>> first = Task.Run(() => Store(platform).CreateAsync(request));
            Task<DeviceKeyResult<DeviceKeyInfo>> second = Task.Run(() => Store(platform).CreateAsync(request));
            DeviceKeyResult<DeviceKeyInfo>[] both = Task.WhenAll(first, second).GetAwaiter().GetResult();
            int successes = both.Count(result => result.Succeeded);
            DeviceKeyErrorCategory? loser = both.FirstOrDefault(result => !result.Succeeded)?.Error?.Category;
            string? winner = both.FirstOrDefault(result => result.Succeeded)?.Value?.Fingerprint;
            bool winnerLive = winner == Wait(Store(platform).GetAsync(new DeviceKeyId("radix", "race"))).Value?.Fingerprint;

            FakeNativeKeyPlatform broken = new FakeNativeKeyPlatform { FailAfterGenerate = new NativeKeyException(NativeKeyFailure.Other, "read-back failed") };
            DeviceKeyErrorCategory? failed = Wait(Store(broken).CreateAsync(new DeviceKeyCreateRequest { Scope = "radix", Alias = "half" })).Error?.Category;
            string halfName = NativeKeyAlias.For(new DeviceKeyId("radix", "half"));
            bool leftBehind = broken.Find(halfName) is not null || broken.Notes.Contains(halfName);

            DeviceKeyErrorCategory? presence = Wait(Store(new FakeNativeKeyPlatform()).CreateAsync(new DeviceKeyCreateRequest { Scope = "radix", Access = DeviceKeyAccess.UserPresence })).Error?.Category;
            return new RaceOutcome(successes, loser, winnerLive, failed, leftBehind, presence);
        })
        .TheTest
        .ShouldPass<RaceOutcome>((because, outcome) =>
        {
            because.ItsTrue("two creates of one alias give one key and one AlreadyExists", outcome.Successes == 1 && outcome.Loser == DeviceKeyErrorCategory.AlreadyExists);
            because.ItsTrue("the winner holds the live key", outcome.WinnerLive);
            because.ItsTrue("a create that failed after making the key fails", outcome.Failed == DeviceKeyErrorCategory.PlatformFailure);
            because.ItsTrue("and leaves no key or note behind", !outcome.LeftBehind);
            because.ItsTrue("presence is refused, as the contract says of the mobile stores", outcome.Presence == DeviceKeyErrorCategory.NotSupported);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void KeepTheTruthAboutAKeyWhenItsNoteOrLookupFails()
    {
        After.Setup(reg => reg.Set(new FakeNativeKeyPlatform()))
        .When<FakeNativeKeyPlatform>("fails a remake, a note write, a note read and a lookup", (platform, reg) =>
        {
            NativeDeviceKeyStore store = Store(platform);
            DeviceKeyId id = new DeviceKeyId("radix", "k");
            string name = NativeKeyAlias.For(id);
            Wait(store.CreateAsync(new DeviceKeyCreateRequest { Scope = "radix", Alias = "k" }));
            platform.Drop(name);
            platform.FailAfterGenerate = new NativeKeyException(NativeKeyFailure.NotAvailable, "no lock screen");
            DeviceKeyErrorCategory? remake = Wait(store.CreateAsync(new DeviceKeyCreateRequest { Scope = "radix", Alias = "k" })).Error?.Category;
            platform.FailAfterGenerate = null;
            DeviceKeyErrorCategory? afterFailedRemake = Wait(store.SignAsync(id, new byte[] { 1 })).Error?.Category;
            bool remakeLeftKey = platform.Find(name) is not null;

            DeviceKeyId fresh = new DeviceKeyId("radix", "fresh");
            string freshName = NativeKeyAlias.For(fresh);
            platform.Failures["remember"] = new NativeKeyException(NativeKeyFailure.Other, "disk full");
            DeviceKeyErrorCategory? unnoted = Wait(store.CreateAsync(new DeviceKeyCreateRequest { Scope = "radix", Alias = "fresh" })).Error?.Category;
            platform.Failures.Remove("remember");
            bool orphan = platform.Find(freshName) is not null;
            bool retried = Wait(store.CreateAsync(new DeviceKeyCreateRequest { Scope = "radix", Alias = "fresh" })).Succeeded;

            platform.Failures["remembers"] = new NativeKeyException(NativeKeyFailure.Other, "can't read");
            DeviceKeyResult<DeviceKeySignature> unreadable = Wait(store.SignAsync(new DeviceKeyId("radix", "gone"), new byte[] { 1 }));
            platform.Failures.Remove("remembers");

            platform.Failures["find"] = new NativeKeyException(NativeKeyFailure.Other, "keystore down");
            DeviceKeyErrorCategory? lookupFailed = Wait(store.GetAsync(fresh)).Error?.Category;
            DeviceKeyErrorCategory? createLookupFailed = Wait(store.CreateAsync(new DeviceKeyCreateRequest { Scope = "radix", Alias = "fresh" })).Error?.Category;
            platform.Failures.Remove("find");
            bool freshSurvives = platform.Find(freshName) is not null;
            return new NoteOutcome(remake, afterFailedRemake, remakeLeftKey, unnoted, orphan, retried, unreadable.Error?.Category, lookupFailed, createLookupFailed, freshSurvives);
        })
        .TheTest
        .ShouldPass<NoteOutcome>((because, outcome) =>
        {
            because.ItsTrue("a remake that fails says why", outcome.Remake == DeviceKeyErrorCategory.NotSupported);
            because.ItsTrue("and the earlier key still reads as invalidated: " + outcome.AfterFailedRemake, outcome.AfterFailedRemake == DeviceKeyErrorCategory.KeyInvalidated);
            because.ItsTrue("and the failed remake leaves no key", !outcome.RemakeLeftKey);
            because.ItsTrue("a key that can't be noted is a failure", outcome.Unnoted == DeviceKeyErrorCategory.PlatformFailure);
            because.ItsTrue("and is removed, not orphaned", !outcome.Orphan && outcome.Retried);
            because.ItsTrue("an unreadable note is a platform failure, not a throw or a guess", outcome.Unreadable == DeviceKeyErrorCategory.PlatformFailure);
            because.ItsTrue("a failed lookup of a noted key is a platform failure, never invalidated", outcome.LookupFailed == DeviceKeyErrorCategory.PlatformFailure);
            because.ItsTrue("a create whose lookup fails stops there", outcome.CreateLookupFailed == DeviceKeyErrorCategory.PlatformFailure);
            because.ItsTrue("and doesn't delete the live key", outcome.FreshSurvives);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void NameTheAliasButNeverTheScopeInFailures()
    {
        After.Setup(reg => reg.Set(new FakeNativeKeyPlatform()))
        .When<FakeNativeKeyPlatform>("takes an alias twice, then signs with a key the OS dropped, in a scope that looks like an account handle", (platform, reg) =>
        {
            // A scope can be an account or derived handle (bam.encryption#79), so no failure message may name it.
            NativeDeviceKeyStore store = Store(platform);
            DeviceKeyId id = Wait(store.CreateAsync(new DeviceKeyCreateRequest { Scope = "ada-handle-marker", Alias = "phone" })).Value!.Id;
            string duplicate = Wait(store.CreateAsync(new DeviceKeyCreateRequest { Scope = "ada-handle-marker", Alias = "phone" })).Error?.Message ?? string.Empty;
            platform.Drop(NativeKeyAlias.For(id));
            string invalidated = Wait(store.SignAsync(id, new byte[] { 1 })).Error?.Message ?? string.Empty;
            return new ScopeOutcome(duplicate, invalidated);
        })
        .TheTest
        .ShouldPass<ScopeOutcome>((because, outcome) =>
        {
            because.ItsTrue("a taken alias is named without its scope: " + outcome.Duplicate, outcome.Duplicate.Contains("'phone'") && !outcome.Duplicate.Contains("ada-handle-marker"));
            because.ItsTrue("a dropped key is named without its scope: " + outcome.Invalidated, outcome.Invalidated.Contains("'phone'") && !outcome.Invalidated.Contains("ada-handle-marker"));
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    private static NativeDeviceKeyStore Store(FakeNativeKeyPlatform platform)
    {
        return new NativeDeviceKeyStore(platform, new ManualClock(Now));
    }

    private static TResult Wait<TResult>(Task<TResult> task)
    {
        return task.GetAwaiter().GetResult();
    }

    private sealed class ManualClock : TimeProvider
    {
        public ManualClock(DateTimeOffset now)
        {
            Now = now;
        }

        public DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed record LifecycleOutcome(bool Supported, DeviceKeyProtection BestProtection, bool Created, bool AliasValid, DeviceKeyProtection Protection, DeviceKeyAccess Access, DateTimeOffset CreatedUtc,
        bool FingerprintCanonical, bool NoAttestation, bool Verifies, string Algorithm, string? Prompt, bool ReadSame, int Listed, bool FirstDelete, bool SecondDeleteQuiet, DeviceKeyErrorCategory? AfterDelete, bool BoundToSet);

    private sealed record AppleOutcome(bool CanonicalFromPoint, DeviceKeyProtection Protection, string Alias, bool ChallengeIgnored);

    private sealed record FallbackOutcome(DeviceKeyProtection? FellBackTo, string Attempts, DeviceKeyErrorCategory? Required, string RequiredAttempts, DeviceKeyErrorCategory? Missing, int MissingGenerated,
        DeviceKeyErrorCategory? Weak, bool WeakKept, DeviceKeyErrorCategory? Broke, int BrokeGenerated);

    private sealed record AttestOutcome(string? Format, int Certificates, bool ChallengePassed, DeviceKeyErrorCategory? Duplicate, bool OnlyEmptyMade, bool EmptyNotAttested, bool ReadNotAttested);

    private sealed record FailureOutcome(string Categories, DeviceKeyErrorCategory? Malformed, DeviceKeyErrorCategory? Cancelled, DeviceKeyErrorCategory? Missing, DeviceKeyErrorCategory? Empty,
        bool DeleteGoneQuiet, bool ProbeSupported, string? ProbeReason);

    private sealed record NoteOutcome(DeviceKeyErrorCategory? Remake, DeviceKeyErrorCategory? AfterFailedRemake, bool RemakeLeftKey, DeviceKeyErrorCategory? Unnoted, bool Orphan, bool Retried,
        DeviceKeyErrorCategory? Unreadable, DeviceKeyErrorCategory? LookupFailed, DeviceKeyErrorCategory? CreateLookupFailed, bool FreshSurvives);

    private sealed record InvalidatedOutcome(bool NotedOnCreate, DeviceKeyErrorCategory? Sign, DeviceKeyErrorCategory? Get, DeviceKeyErrorCategory? Never, bool DeletedQuietly, bool NoteCleared,
        DeviceKeyErrorCategory? AfterDelete, bool Remade, string Listed, DeviceKeyErrorCategory? ReadInvalidated);

    private sealed record CancelOutcome(DeviceKeyErrorCategory? MidPrompt, bool NoSignature, bool CapabilitiesQuiet, DeviceKeyErrorCategory? CreateCancelled, string Raw, bool ProbeSupported,
        DeviceKeyErrorCategory? CreateRaw);

    private sealed record ScopeOutcome(string Duplicate, string Invalidated);

    private sealed record RaceOutcome(int Successes, DeviceKeyErrorCategory? Loser, bool WinnerLive, DeviceKeyErrorCategory? Failed, bool LeftBehind, DeviceKeyErrorCategory? Presence);

    private sealed record ListOutcome(string Aliases, DeviceKeyErrorCategory? BadScope, DeviceKeyErrorCategory? UnsupportedAccess, DeviceKeyErrorCategory? NoHardware, string Unfiltered, bool PrefixSeparates);
}
