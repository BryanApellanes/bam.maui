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
            return new AppleOutcome(info.PublicKeySpki.SequenceEqual(expected), info.Protection, info.Id.Alias, attested.Error?.Category);
        })
        .TheTest
        .ShouldPass<AppleOutcome>((because, outcome) =>
        {
            because.ItsTrue("the point becomes the canonical SPKI", outcome.CanonicalFromPoint);
            because.ItsTrue("Secure Enclave keys are hardware keys", outcome.Protection == DeviceKeyProtection.Hardware);
            because.ItsTrue("the requested alias is kept", outcome.Alias == "profile");
            because.ItsTrue("an attestation it can't give is refused", outcome.AttestedCategory == DeviceKeyErrorCategory.NotSupported);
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
            because.ItsTrue("each failure maps to its category: " + outcome.Categories, outcome.Categories ==
                "Other=PlatformFailure,Cancelled=Cancelled,AuthenticationFailed=UserVerificationFailed,KeyInvalidated=KeyInvalidated,KeyNotFound=KeyNotFound,AlreadyExists=AlreadyExists,NotAvailable=NotSupported");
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

    private sealed record AppleOutcome(bool CanonicalFromPoint, DeviceKeyProtection Protection, string Alias, DeviceKeyErrorCategory? AttestedCategory);

    private sealed record FallbackOutcome(DeviceKeyProtection? FellBackTo, string Attempts, DeviceKeyErrorCategory? Required, string RequiredAttempts, DeviceKeyErrorCategory? Missing, int MissingGenerated,
        DeviceKeyErrorCategory? Weak, bool WeakKept, DeviceKeyErrorCategory? Broke, int BrokeGenerated);

    private sealed record AttestOutcome(string? Format, int Certificates, bool ChallengePassed, DeviceKeyErrorCategory? Duplicate, bool OnlyEmptyMade, bool EmptyNotAttested, bool ReadNotAttested);

    private sealed record FailureOutcome(string Categories, DeviceKeyErrorCategory? Malformed, DeviceKeyErrorCategory? Cancelled, DeviceKeyErrorCategory? Missing, DeviceKeyErrorCategory? Empty,
        bool DeleteGoneQuiet, bool ProbeSupported, string? ProbeReason);

    private sealed record ListOutcome(string Aliases, DeviceKeyErrorCategory? BadScope, DeviceKeyErrorCategory? UnsupportedAccess, DeviceKeyErrorCategory? NoHardware, string Unfiltered, bool PrefixSeparates);
}
