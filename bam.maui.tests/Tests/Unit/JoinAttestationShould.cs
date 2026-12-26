using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Bam.DependencyInjection;
using Bam.Encryption.DeviceKeys;
using Bam.Maui.Accounts;
using Bam.Maui.Tests.TestClasses;
using Bam.Protocol.Accounts;
using Bam.Test;

namespace Bam.Maui.Tests.Unit;

/// <summary>
/// The existing device checks a joining device's key attestation before its owner approves (bam.maui#116): the
/// attestation is made with the invite's challenge, carried inside the signed join request, verified before the
/// prompt, and the chain records the protection proved. A device with no attestation joins as unverified, and the
/// prompt says so.
/// </summary>
[UnitTestMenu("JoinAttestation Should", Selector = "jatt")]
public class JoinAttestationShould : UnitTestMenuContainer
{
    public JoinAttestationShould(ServiceRegistry serviceRegistry) : base(serviceRegistry) { }

    [UnitTest]
    public void CheckAnAttestationMadeForTheInviteBeforeThePrompt()
    {
        When.A<JoinAttestationShould>("pairs a phone whose store attests, with a verifier that proves StrongBox", () => this, _ =>
        {
            using HardwareLikeStore first = new HardwareLikeStore();
            using HardwareLikeStore second = new HardwareLikeStore { Attest = AttestWithChallenge };
            RecordingVerifier verifier = new RecordingVerifier(new JoinAttestationVerdict(true, DeviceKeyProtection.StrongBox, string.Empty)) { Watched = first };
            AccountProfile origin = Create(first);
            DevicePairing onFirst = Pairing(first, verifier);
            DevicePairing onSecond = Pairing(second, verifier);
            DeviceInvite invite = onFirst.CreateInvite(origin);
            JoinStart.Started started = (JoinStart.Started)onSecond.JoinAsync(invite, DeviceKind.Phone).GetAwaiter().GetResult();
            JoinRevealing.Revealed revealed = (JoinRevealing.Revealed)onSecond.Reveal(started.Pending, ((CommitmentAcceptance.Challenged)onFirst.AcceptCommitment(origin, started.Commitment)).Challenge);
            bool carried = JoinReveal.TryParse(revealed.Reveal.ToText(), out JoinReveal? reveal);
            int signsBefore = first.Signs;
            DeviceAddition addition = onFirst.AddDeviceAsync(origin, reveal!, revealed.VerificationCode).GetAwaiter().GetResult();
            DeviceAddition.Added added = (DeviceAddition.Added)addition;
            byte[] expected = IJoinAttestationVerifier.JoinChallengeFor(origin.AccountId, ProcessModes.Dev, invite.Nonce);
            AccountDeviceKey listed = added.Appended.State.Devices.Values.Single(record => record.Key.DeviceSpki.AsSpan().SequenceEqual(started.Pending.Request.DeviceSpki)).Key;
            return new CheckedOutcome(
                second.Requests[0].AttestationChallenge is byte[] made && made.AsSpan().SequenceEqual(expected),
                second.Requests[1].AttestationChallenge is null,
                carried && reveal!.Request.Attestation is { Certificates.Count: 2 } && reveal.Request.Attestation.Certificates[1].AsSpan().SequenceEqual(started.Pending.Request.DeviceSpki),
                verifier.Calls.Count == 1 && verifier.Calls[0].Spki.AsSpan().SequenceEqual(started.Pending.Request.DeviceSpki) && verifier.Calls[0].Challenge.AsSpan().SequenceEqual(expected),
                verifier.SignsWhenCalled == signsBefore,
                added.Hardware,
                listed.Protection,
                first.Reasons.Last());
        })
        .TheTest
        .ShouldPass<CheckedOutcome>((because, _, outcome) =>
        {
            because.ItsTrue("the joining device key is created with the invite's challenge", outcome.DeviceKeyChallenged);
            because.ItsTrue("the request key carries no challenge", outcome.RequestKeyUnchallenged);
            because.ItsTrue("the attestation survives the reveal's text", outcome.AttestationCarried);
            because.ItsTrue("the verifier sees the joining device key and the same challenge", outcome.VerifierSawTheJoin);
            because.ItsTrue("it's checked before this device's prompt", outcome.CheckedBeforePrompt);
            because.ItsTrue($"the result says verified ({outcome.Hardware})", outcome.Hardware == JoinHardware.Verified);
            because.ItsTrue($"the chain records the proved protection, not the claim ({outcome.Listed})", outcome.Listed == DeviceKeyProtection.StrongBox);
            because.ItsTrue($"the prompt makes no hardware caveat ({outcome.Prompt})", outcome.Prompt is not null && !outcome.Prompt.Contains("can't be checked", StringComparison.Ordinal));
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void RefuseADeviceWhoseAttestationDoesNotVerify()
    {
        When.A<JoinAttestationShould>("pairs an attesting phone against a verifier that refuses, one that throws, and one that verifies with no protection", () => this, _ =>
        {
            List<string> results = new List<string>();
            List<int> signs = new List<int>();
            foreach (IJoinAttestationVerifier verifier in new IJoinAttestationVerifier[]
            {
                new RecordingVerifier(new JoinAttestationVerdict(false, null, "its attestation key has been revoked")),
                new RecordingVerifier((JoinAttestationVerdict?)null),
                new RecordingVerifier(new JoinAttestationVerdict(true, null, string.Empty)),
                new RecordingVerifier(new JoinAttestationVerdict(true, DeviceKeyProtection.Software, string.Empty)),
            })
            {
                using HardwareLikeStore first = new HardwareLikeStore();
                using HardwareLikeStore second = new HardwareLikeStore { Attest = AttestWithChallenge };
                AccountProfile origin = Create(first);
                int before = first.Signs;
                results.Add(Describe(Join(Pairing(first, verifier), Pairing(second, verifier), origin)));
                signs.Add(first.Signs - before);
            }
            return new RefusedOutcome(results, signs);
        })
        .TheTest
        .ShouldPass<RefusedOutcome>((because, _, outcome) =>
        {
            because.ItsTrue($"a refused attestation ends the join with its reason ({outcome.Results[0]})", outcome.Results[0] == "Rejected: This device couldn't prove its keys are in secure hardware: its attestation key has been revoked.");
            because.ItsTrue($"a verifier that throws is a refusal ({outcome.Results[1]})", outcome.Results[1].StartsWith("Rejected: This device couldn't prove its keys are in secure hardware: checking its attestation failed", StringComparison.Ordinal));
            because.ItsTrue($"a verdict with no protection is a refusal ({outcome.Results[2]})", outcome.Results[2] == "Rejected: This device couldn't prove its keys are in secure hardware: it proved no hardware protection.");
            because.ItsTrue($"so is a verdict of software protection ({outcome.Results[3]})", outcome.Results[3] == "Rejected: This device couldn't prove its keys are in secure hardware: it proved no hardware protection.");
            because.ItsTrue($"none reaches this device's prompt ({string.Join(",", outcome.Signs)})", outcome.Signs.All(count => count == 0));
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void LetADeviceWithoutAnAttestationJoinUnverified()
    {
        When.A<JoinAttestationShould>("pairs a phone whose store can't attest, with and without a policy requiring attestation", () => this, _ =>
        {
            using HardwareLikeStore first = new HardwareLikeStore();
            using HardwareLikeStore second = new HardwareLikeStore();
            RecordingVerifier verifier = new RecordingVerifier(new JoinAttestationVerdict(true, DeviceKeyProtection.StrongBox, string.Empty));
            AccountProfile origin = Create(first);
            DeviceAddition.Added added = (DeviceAddition.Added)Join(Pairing(first, verifier), Pairing(second, verifier), origin);
            string? prompt = first.Reasons.Last();
            AccountDeviceKey listed = added.Appended.State.Devices.Values.Last().Key;

            using HardwareLikeStore strictFirst = new HardwareLikeStore();
            using HardwareLikeStore strictSecond = new HardwareLikeStore();
            AccountProfile strictOrigin = Create(strictFirst);
            int before = strictFirst.Signs;
            string strict = Describe(Join(Pairing(strictFirst, verifier, requireAttestation: true), Pairing(strictSecond, verifier), strictOrigin));
            return new UnverifiedOutcome(added.Hardware, prompt, listed.Protection, verifier.Calls.Count, strict, strictFirst.Signs - before);
        })
        .TheTest
        .ShouldPass<UnverifiedOutcome>((because, _, outcome) =>
        {
            because.ItsTrue($"it joins as unverified ({outcome.Hardware})", outcome.Hardware == JoinHardware.Unverified);
            because.ItsTrue($"the prompt says its hardware can't be checked ({outcome.Prompt})", outcome.Prompt is not null && outcome.Prompt.EndsWith(" Its hardware can't be checked.", StringComparison.Ordinal));
            because.ItsTrue($"the chain keeps its claim ({outcome.Listed})", outcome.Listed == DeviceKeyProtection.Hardware);
            because.ItsTrue("no verifier is asked", outcome.VerifierCalls == 0);
            because.ItsTrue($"a policy requiring attestation refuses it before the prompt ({outcome.Strict}, {outcome.StrictSigns} signs)",
                outcome.Strict == "Rejected: This device couldn't prove its keys are in secure hardware: it sent no attestation." && outcome.StrictSigns == 0);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void RefuseARealAttestationThatWasNotMadeForThisJoin()
    {
        When.A<JoinAttestationShould>("pairs a phone that attests with junk, and one that attests in another format, against the default verifier", () => this, _ =>
        {
            List<string> results = new List<string>();
            foreach (Func<DeviceKeyCreateRequest, byte[], DeviceKeyAttestation?> attest in new Func<DeviceKeyCreateRequest, byte[], DeviceKeyAttestation?>[]
            {
                AttestWithChallenge,
                (request, spki) => request.AttestationChallenge is null ? null : new DeviceKeyAttestation { Format = "apple-appattest", Certificates = new[] { spki } },
            })
            {
                using HardwareLikeStore first = new HardwareLikeStore();
                using HardwareLikeStore second = new HardwareLikeStore { Attest = attest };
                AccountProfile origin = Create(first);
                results.Add(Describe(Join(Pairing(first, null), Pairing(second, null), origin)));
            }
            return results;
        })
        .TheTest
        .ShouldPass<List<string>>((because, _, results) =>
        {
            because.ItsTrue($"an Android attestation that doesn't parse is refused, not thrown ({results[0]})", results[0].StartsWith("Rejected: This device couldn't prove its keys are in secure hardware: its attestation doesn't verify", StringComparison.Ordinal));
            because.ItsTrue($"a format this device can't check is refused ({results[1]})", results[1] == "Rejected: This device couldn't prove its keys are in secure hardware: its attestation is in a format this device can't check.");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void PassWhatItIsGivenToTheAndroidVerifier()
    {
        When.A<JoinAttestationShould>("checks a real Android chain (challenge abc) through AndroidJoinAttestationVerifier with each input changed", () => this, _ =>
        {
            DeviceKeyAttestation real = new DeviceKeyAttestation { Format = DeviceKeyAttestation.AndroidKey, Certificates = RealChain() };
            byte[] spki = RealLeafSpki();
            byte[] abc = System.Text.Encoding.ASCII.GetBytes("abc");
            using ECDsa other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            AndroidAttestationStatusList clean = new AndroidAttestationStatusList(new Dictionary<string, string> { ["123456"] = "REVOKED" });
            AndroidAttestationStatusList revoking = new AndroidAttestationStatusList(new Dictionary<string, string> { [RealLeafSerial()] = "REVOKED" });
            JoinAttestationVerdict Check(IAttestationStatusSource? source, AndroidKeyAttestationPolicy? policy, byte[] key, byte[] challenge)
                => new AndroidJoinAttestationVerifier(source, policy, new FixedClock()).VerifyAsync(real, key, challenge).GetAwaiter().GetResult();
            return new Dictionary<string, JoinAttestationVerdict>
            {
                ["clean"] = Check(new StaticSource(clean), DevicePolicy, spki, abc),
                ["other key"] = Check(new StaticSource(clean), DevicePolicy, other.ExportSubjectPublicKeyInfo(), abc),
                ["other challenge"] = Check(new StaticSource(clean), DevicePolicy, spki, System.Text.Encoding.ASCII.GetBytes("abd")),
                ["revoked"] = Check(new StaticSource(revoking), DevicePolicy, spki, abc),
                ["no source"] = Check(null, DevicePolicy, spki, abc),
                ["no list"] = Check(new StaticSource(null), DevicePolicy, spki, abc),
                ["source throws"] = Check(new StaticSource(null) { Throws = true }, DevicePolicy, spki, abc),
                ["default policy"] = Check(new StaticSource(clean), null, spki, abc),
                ["default policy, no source"] = Check(null, null, spki, abc),
                ["default policy, no list"] = Check(new StaticSource(null), null, spki, abc),
            };
        })
        .TheTest
        .ShouldPass<Dictionary<string, JoinAttestationVerdict>>((because, _, verdicts) =>
        {
            because.ItsTrue($"the real chain verifies with a clean list ({verdicts["clean"]})", verdicts["clean"].Verified && verdicts["clean"].Protection == DeviceKeyProtection.Hardware);
            because.ItsTrue($"another key is refused ({verdicts["other key"].Reason})", !verdicts["other key"].Verified && verdicts["other key"].Reason == "its attestation was made for another key or invite");
            because.ItsTrue($"another challenge is refused ({verdicts["other challenge"].Reason})", !verdicts["other challenge"].Verified && verdicts["other challenge"].Reason == "its attestation was made for another key or invite");
            because.ItsTrue($"a revoked serial is refused ({verdicts["revoked"].Reason})", !verdicts["revoked"].Verified && verdicts["revoked"].Reason == "its attestation key has been revoked");
            because.ItsTrue($"no source is this host's setup, not retryable ({verdicts["no source"]})", !verdicts["no source"].Verified && !verdicts["no source"].Retryable && verdicts["no source"].Reason.Contains("isn't set up", StringComparison.Ordinal));
            because.ItsTrue($"a source with no list is retryable ({verdicts["no list"]})", !verdicts["no list"].Verified && verdicts["no list"].Retryable);
            because.ItsTrue($"so is a source that throws ({verdicts["source throws"]})", !verdicts["source throws"].Verified && verdicts["source throws"].Retryable);
            because.ItsTrue($"the default policy refuses this development device ({verdicts["default policy"].Reason})", !verdicts["default policy"].Verified && !verdicts["default policy"].Retryable);
            because.ItsTrue($"the default policy needs a status source ({verdicts["default policy, no source"]})", !verdicts["default policy, no source"].Verified && verdicts["default policy, no source"].Reason.Contains("isn't set up", StringComparison.Ordinal));
            because.ItsTrue($"and needs the list itself, so a missing one is retryable ({verdicts["default policy, no list"]})", !verdicts["default policy, no list"].Verified && verdicts["default policy, no list"].Retryable);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void KeepTheInviteOpenWhenTheCheckCannotBeMade()
    {
        When.A<JoinAttestationShould>("adds an attesting phone whose first check can't fetch the status list, then tries the same reveal and code again", () => this, _ =>
        {
            using HardwareLikeStore first = new HardwareLikeStore();
            using HardwareLikeStore second = new HardwareLikeStore { Attest = AttestWithChallenge };
            RecordingVerifier verifier = new RecordingVerifier(new JoinAttestationVerdict(false, null, "Google's list couldn't be fetched", Retryable: true),
                new JoinAttestationVerdict(true, DeviceKeyProtection.Hardware, string.Empty));
            AccountProfile origin = Create(first);
            DevicePairing onFirst = Pairing(first, verifier);
            DevicePairing onSecond = Pairing(second, verifier);
            DeviceInvite invite = onFirst.CreateInvite(origin);
            JoinStart.Started started = (JoinStart.Started)onSecond.JoinAsync(invite, DeviceKind.Phone).GetAwaiter().GetResult();
            JoinRevealing.Revealed revealed = (JoinRevealing.Revealed)onSecond.Reveal(started.Pending, ((CommitmentAcceptance.Challenged)onFirst.AcceptCommitment(origin, started.Commitment)).Challenge);
            int before = first.Signs;
            DeviceAddition firstTry = onFirst.AddDeviceAsync(origin, revealed.Reveal, revealed.VerificationCode).GetAwaiter().GetResult();
            int signsAfterFirst = first.Signs - before;
            DeviceAddition secondTry = onFirst.AddDeviceAsync(origin, revealed.Reveal, revealed.VerificationCode).GetAwaiter().GetResult();
            return new RetryOutcome(firstTry is DeviceAddition.CheckUnavailable unavailable ? "CheckUnavailable: " + unavailable.Reason : Describe(firstTry), signsAfterFirst, Describe(secondTry));
        })
        .TheTest
        .ShouldPass<RetryOutcome>((because, _, outcome) =>
        {
            because.ItsTrue($"a failed fetch says so and asks for nothing ({outcome.First})", outcome.First == "CheckUnavailable: This device couldn't check the new device's hardware: Google's list couldn't be fetched.");
            because.ItsTrue("nothing was signed", outcome.SignsAfterFirst == 0);
            because.ItsTrue($"the same reveal and code then add the device ({outcome.Second})", outcome.Second == "Added");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void RecordAnUnattestedStrongBoxClaimAsHardware()
    {
        When.A<JoinAttestationShould>("pairs a phone that claims StrongBox and sends no attestation", () => this, _ =>
        {
            using HardwareLikeStore first = new HardwareLikeStore();
            using HardwareLikeStore second = new HardwareLikeStore { Protection = DeviceKeyProtection.StrongBox };
            AccountProfile origin = Create(first);
            DeviceAddition.Added added = (DeviceAddition.Added)Join(Pairing(first, null), Pairing(second, null), origin);
            return new ClaimOutcome(added.Hardware, added.Appended.State.Devices.Values.Last().Key.Protection);
        })
        .TheTest
        .ShouldPass<ClaimOutcome>((because, _, outcome) =>
        {
            because.ItsTrue($"it joins unverified ({outcome.Hardware})", outcome.Hardware == JoinHardware.Unverified);
            because.ItsTrue($"and the chain says hardware, never an unproved StrongBox ({outcome.Listed})", outcome.Listed == DeviceKeyProtection.Hardware);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void CarryAndBoundTheAttestationInTheJoinRequest()
    {
        When.A<JoinAttestationShould>("writes join requests with and without attestations, and reads back bad ones", () => this, _ =>
        {
            byte[] spki = new byte[] { 1, 2, 3 };
            JoinRequest plain = new JoinRequest("acct", ProcessModes.Dev, "nonce", spki, new byte[] { 4 }, DeviceKeyProtection.Hardware, DeviceKind.Phone, new byte[] { 9 });
            JoinRequest attested = plain with { Attestation = new DeviceKeyAttestation { Format = DeviceKeyAttestation.AndroidKey, Certificates = new[] { new byte[] { 7, 7 }, new byte[] { 8 } } } };
            JoinRequest other = plain with { Attestation = new DeviceKeyAttestation { Format = DeviceKeyAttestation.AndroidKey, Certificates = new[] { new byte[] { 7, 6 }, new byte[] { 8 } } } };
            bool roundTrip = JoinRequest.TryParse(attested.ToText(), out JoinRequest? read)
                && read!.Attestation is { Format: DeviceKeyAttestation.AndroidKey, Certificates.Count: 2 } && read.Attestation.Certificates[0].AsSpan().SequenceEqual(new byte[] { 7, 7 })
                && JoinRequest.TryParse(plain.ToText(), out JoinRequest? readPlain) && readPlain!.Attestation is null;
            bool payloadBinds = !attested.SignedPayload().AsSpan().SequenceEqual(plain.SignedPayload()) && !attested.SignedPayload().AsSpan().SequenceEqual(other.SignedPayload());
            string tooMany = (plain with { Attestation = new DeviceKeyAttestation { Format = DeviceKeyAttestation.AndroidKey, Certificates = Enumerable.Range(0, JoinRequest.MaxAttestationCertificates + 1).Select(i => new byte[] { (byte)i }).ToArray() } }).ToText();
            string empty = (plain with { Attestation = new DeviceKeyAttestation { Format = DeviceKeyAttestation.AndroidKey, Certificates = new[] { Array.Empty<byte>() } } }).ToText();
            string none = (plain with { Attestation = new DeviceKeyAttestation { Format = DeviceKeyAttestation.AndroidKey, Certificates = Array.Empty<byte[]>() } }).ToText();
            string noFormat = (plain with { Attestation = new DeviceKeyAttestation { Format = string.Empty, Certificates = new[] { new byte[] { 1 } } } }).ToText();
            string huge = (plain with { Attestation = new DeviceKeyAttestation { Format = DeviceKeyAttestation.AndroidKey, Certificates = new[] { new byte[JoinRequest.MaxTextLength] } } }).ToText();
            List<bool> refused = new List<string> { tooMany, empty, none, noFormat, huge }.Select(text => !JoinRequest.TryParse(text, out JoinRequest? ignored)).ToList();
            // A real RSA chain is about 5.6 KB of DER (bam.encryption's test vectors): five certificates of 1.2 KB.
            JoinRequest realSized = plain with { Attestation = new DeviceKeyAttestation { Format = DeviceKeyAttestation.AndroidKey, Certificates = Enumerable.Range(0, 5).Select(index => new byte[1200]).ToArray() } };
            bool revealFits = JoinReveal.TryParse(new JoinReveal(realSized, new byte[JoinCode.RandomBytes]).ToText(), out JoinReveal? bigReveal) && bigReveal!.Request.Attestation!.Certificates.Count == 5;
            return new BoundOutcome(roundTrip && revealFits, payloadBinds, refused);
        })
        .TheTest
        .ShouldPass<BoundOutcome>((because, _, outcome) =>
        {
            because.ItsTrue("an attestation survives the request's text, and its absence too, and a reveal carrying a real-sized chain reads back", outcome.RoundTrip);
            because.ItsTrue("the signed payload covers the attestation", outcome.PayloadBinds);
            because.ItsTrue($"too many certificates, an empty one, none, no format, and an oversized request are refused ({string.Join(",", outcome.Refused)})", outcome.Refused.All(refused => refused));
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void KeepGooglesStatusListFreshAndNeverStale()
    {
        When.A<GoogleAttestationStatusSource>("fetches the list, reuses it, refetches after 12 hours, falls back for a day, then gives none",
            () => new GoogleAttestationStatusSource(new HttpClient(Handler), Clock),
            (source) =>
            {
                Handler.Answers.Enqueue(Ok("{\"entries\":{\"abc\":{\"status\":\"REVOKED\"}}}"));
                AndroidAttestationStatusList? first = source.GetAsync().GetAwaiter().GetResult();
                AndroidAttestationStatusList? reused = source.GetAsync().GetAwaiter().GetResult();
                int afterReuse = Handler.Requests;
                Clock.Advance(TimeSpan.FromHours(13));
                Handler.Answers.Enqueue(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
                AndroidAttestationStatusList? fallback = source.GetAsync().GetAwaiter().GetResult();
                Clock.Advance(TimeSpan.FromHours(12));
                Handler.Answers.Enqueue(Ok("not json"));
                AndroidAttestationStatusList? stale = source.GetAsync().GetAwaiter().GetResult();
                HttpResponseMessage oversized = Ok("{\"entries\":{}}");
                oversized.Content.Headers.ContentLength = 5 * 1024 * 1024;
                Handler.Answers.Enqueue(oversized);
                AndroidAttestationStatusList? tooBig = source.GetAsync().GetAwaiter().GetResult();
                return new StatusOutcome(first?.StatusOf("abc"), ReferenceEquals(first, reused) && afterReuse == 1, ReferenceEquals(first, fallback), stale is null, tooBig is null,
                    Handler.Uris.All(uri => uri == GoogleAttestationStatusSource.StatusUri));
            })
        .TheTest
        .ShouldPass<StatusOutcome>((because, _, outcome) =>
        {
            because.ItsTrue($"the fetched list reads ({outcome.Status})", outcome.Status == "REVOKED");
            because.ItsTrue("within 12 hours it isn't fetched again", outcome.Reused);
            because.ItsTrue("a failed refetch falls back to the copy under a day old", outcome.FellBack);
            because.ItsTrue("past a day with no good fetch, there's no list", outcome.NoStaleList);
            because.ItsTrue("an oversized answer isn't read", outcome.OversizedRefused);
            because.ItsTrue("it asks only Google's status address", outcome.OnlyGoogle);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void BoundTheStatusReadAndTakeItOnlyFromGoogle()
    {
        When.A<GoogleAttestationStatusSource>("reads answers without a length, a redirected answer and an https one from Google",
            () => new GoogleAttestationStatusSource(new HttpClient(BoundsHandler), new ManualClock()),
            (source) =>
            {
                CountingStream huge = new CountingStream(64L * 1024 * 1024);
                BoundsHandler.Answers.Enqueue(new HttpResponseMessage(HttpStatusCode.OK) { Content = new UnsizedContent(huge) });
                AndroidAttestationStatusList? unsizedHuge = source.GetAsync().GetAwaiter().GetResult();
                HttpResponseMessage redirected = Ok("{\"entries\":{\"abc\":{\"status\":\"REVOKED\"}}}");
                redirected.RequestMessage = new HttpRequestMessage(HttpMethod.Get, new Uri("https://example.com/attestation/status"));
                BoundsHandler.Answers.Enqueue(redirected);
                AndroidAttestationStatusList? fromElsewhere = source.GetAsync().GetAwaiter().GetResult();
                HttpResponseMessage plain = Ok("{\"entries\":{\"abc\":{\"status\":\"REVOKED\"}}}");
                plain.RequestMessage = new HttpRequestMessage(HttpMethod.Get, new Uri("http://android.googleapis.com/attestation/status"));
                BoundsHandler.Answers.Enqueue(plain);
                AndroidAttestationStatusList? overHttp = source.GetAsync().GetAwaiter().GetResult();
                byte[] small = System.Text.Encoding.UTF8.GetBytes("{\"entries\":{\"abc\":{\"status\":\"REVOKED\"}}}");
                BoundsHandler.Answers.Enqueue(new HttpResponseMessage(HttpStatusCode.OK) { Content = new UnsizedContent(new MemoryStream(small)) });
                AndroidAttestationStatusList? unsizedSmall = source.GetAsync().GetAwaiter().GetResult();
                return new BoundsOutcome(unsizedHuge is null, huge.BytesRead, fromElsewhere is null, overHttp is null, unsizedSmall?.StatusOf("abc"));
            })
        .TheTest
        .ShouldPass<BoundsOutcome>((because, _, outcome) =>
        {
            because.ItsTrue("an answer over 4 MB with no length is refused", outcome.HugeRefused);
            because.ItsTrue($"and isn't read in full ({outcome.HugeBytesRead} bytes read)", outcome.HugeBytesRead <= 5L * 1024 * 1024);
            because.ItsTrue("an answer that ended up at another host is refused", outcome.RedirectRefused);
            because.ItsTrue("an answer over plain http is refused", outcome.HttpRefused);
            because.ItsTrue($"a small answer with no length reads ({outcome.SmallStatus})", outcome.SmallStatus == "REVOKED");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void KeepTheInviteOpenWhenTheVerifierTimesOut()
    {
        When.A<JoinAttestationShould>("adds an attesting phone whose verifier times out on its own, then tries again", () => this, _ =>
        {
            using HardwareLikeStore first = new HardwareLikeStore();
            using HardwareLikeStore second = new HardwareLikeStore { Attest = AttestWithChallenge };
            TimingOutVerifier verifier = new TimingOutVerifier();
            AccountProfile origin = Create(first);
            DevicePairing onFirst = Pairing(first, verifier);
            DevicePairing onSecond = Pairing(second, verifier);
            DeviceInvite invite = onFirst.CreateInvite(origin);
            JoinStart.Started started = (JoinStart.Started)onSecond.JoinAsync(invite, DeviceKind.Phone).GetAwaiter().GetResult();
            JoinRevealing.Revealed revealed = (JoinRevealing.Revealed)onSecond.Reveal(started.Pending, ((CommitmentAcceptance.Challenged)onFirst.AcceptCommitment(origin, started.Commitment)).Challenge);
            int before = first.Signs;
            DeviceAddition firstTry = onFirst.AddDeviceAsync(origin, revealed.Reveal, revealed.VerificationCode).GetAwaiter().GetResult();
            int signsAfterFirst = first.Signs - before;
            DeviceAddition secondTry = onFirst.AddDeviceAsync(origin, revealed.Reveal, revealed.VerificationCode).GetAwaiter().GetResult();
            return new RetryOutcome(firstTry is DeviceAddition.CheckUnavailable unavailable ? "CheckUnavailable: " + unavailable.Reason : Describe(firstTry), signsAfterFirst, Describe(secondTry));
        })
        .TheTest
        .ShouldPass<RetryOutcome>((because, _, outcome) =>
        {
            because.ItsTrue($"the verifier's own timeout is a check that couldn't be made ({outcome.First})", outcome.First.StartsWith("CheckUnavailable: ", StringComparison.Ordinal) && outcome.First.Contains("took too long", StringComparison.Ordinal));
            because.ItsTrue("nothing was signed", outcome.SignsAfterFirst == 0);
            because.ItsTrue($"the same reveal and code then add the device ({outcome.Second})", outcome.Second == "Added");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    private static readonly StubHandler BoundsHandler = new StubHandler();

    private static readonly StubHandler Handler = new StubHandler();

    // The real chain's device: unlocked, unverified boot, no user authentication. Revocation stays required.
    private static readonly AndroidKeyAttestationPolicy DevicePolicy = new AndroidKeyAttestationPolicy
    {
        AllowedBootStates = AndroidKeyAttestationPolicy.Development.AllowedBootStates,
        RequireDeviceLocked = false,
        RequireUserAuthentication = false,
    };

    private static string VectorFolder => Path.Combine(AppContext.BaseDirectory, "TestData", "AndroidKeyAttestation", "EC_SecurityLevel_TEE");

    private static byte[][] RealChain() => Enumerable.Range(0, 4).Select(i => File.ReadAllBytes(Path.Combine(VectorFolder, $"cert{i}.der"))).ToArray();

    private static byte[] RealLeafSpki()
    {
        using X509Certificate2 leaf = X509CertificateLoader.LoadCertificate(RealChain()[0]);
        return leaf.PublicKey.ExportSubjectPublicKeyInfo();
    }

    private static string RealLeafSerial()
    {
        using X509Certificate2 leaf = X509CertificateLoader.LoadCertificate(RealChain()[0]);
        return leaf.SerialNumber.TrimStart('0').ToLowerInvariant();
    }

    private static readonly ManualClock Clock = new ManualClock();

    private static HttpResponseMessage Ok(string body) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };

    // An attestation for the device key only (the one created with a challenge): the challenge, then the key.
    private static DeviceKeyAttestation? AttestWithChallenge(DeviceKeyCreateRequest request, byte[] spki)
        => request.AttestationChallenge is null ? null : new DeviceKeyAttestation { Format = DeviceKeyAttestation.AndroidKey, Certificates = new[] { (byte[])request.AttestationChallenge.Clone(), spki } };

    private static DeviceAddition Join(DevicePairing existing, DevicePairing joining, AccountProfile profile)
    {
        DeviceInvite invite = existing.CreateInvite(profile);
        JoinStart.Started started = (JoinStart.Started)joining.JoinAsync(invite, DeviceKind.Phone).GetAwaiter().GetResult();
        JoinRevealing.Revealed revealed = (JoinRevealing.Revealed)joining.Reveal(started.Pending, ((CommitmentAcceptance.Challenged)existing.AcceptCommitment(profile, started.Commitment)).Challenge);
        return existing.AddDeviceAsync(profile, revealed.Reveal, revealed.VerificationCode).GetAwaiter().GetResult();
    }

    private static AccountProfile Create(HardwareLikeStore keys)
        => ((AccountCreation.Created)AccountKit.Service(keys, ProcessModes.Dev).CreateAsync(DeviceKind.Phone).GetAwaiter().GetResult()).Profile;

    private static DevicePairing Pairing(HardwareLikeStore keys, IJoinAttestationVerifier? verifier, bool requireAttestation = false)
        => new DevicePairing(keys, new AccountKeyChainAppender(AccountKit.Verifier(ProcessModes.Dev), keys), AccountKit.Verifier(ProcessModes.Dev),
            new AccountKeyServiceOptions { Level = ProcessModes.Dev }, null, verifier, requireAttestation);

    private static string Describe(DeviceAddition addition) => addition switch
    {
        DeviceAddition.Rejected rejected => "Rejected: " + rejected.Reason,
        DeviceAddition.Refused refused => "Refused: " + refused.Refusal.Code,
        _ => addition.GetType().Name
    };

    // Answers with the given verdicts in turn (the last one repeats), or throws when it's null, and records what it was asked.
    private sealed class RecordingVerifier : IJoinAttestationVerifier
    {
        private readonly Queue<JoinAttestationVerdict?> _verdicts;
        private JoinAttestationVerdict? _verdict;

        public RecordingVerifier(params JoinAttestationVerdict?[] verdicts)
        {
            _verdicts = new Queue<JoinAttestationVerdict?>(verdicts);
            _verdict = verdicts.Length > 0 ? verdicts[0] : null;
        }

        public List<VerifierCall> Calls { get; } = new List<VerifierCall>();

        public int? SignsWhenCalled { get; private set; }

        public HardwareLikeStore? Watched { get; set; }

        public Task<JoinAttestationVerdict> VerifyAsync(DeviceKeyAttestation attestation, byte[] deviceSpki, byte[] challenge, CancellationToken cancellationToken = default)
        {
            Calls.Add(new VerifierCall(attestation, deviceSpki, challenge));
            SignsWhenCalled = Watched?.Signs;
            if (_verdicts.Count > 0)
            {
                _verdict = _verdicts.Dequeue();
            }
            return _verdict is null ? throw new InvalidOperationException("told to throw") : Task.FromResult(_verdict);
        }
    }

    private sealed class StaticSource : IAttestationStatusSource
    {
        private readonly AndroidAttestationStatusList? _list;

        public StaticSource(AndroidAttestationStatusList? list) => _list = list;

        public bool Throws { get; init; }

        public Task<AndroidAttestationStatusList?> GetAsync(CancellationToken cancellationToken = default)
            => Throws ? throw new HttpRequestException("offline") : Task.FromResult(_list);
    }

    // The day the vectors were fetched, inside every certificate's validity.
    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        public Queue<HttpResponseMessage> Answers { get; } = new Queue<HttpResponseMessage>();

        public int Requests { get; private set; }

        public List<Uri?> Uris { get; } = new List<Uri?>();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            Uris.Add(request.RequestUri);
            HttpResponseMessage answer = Answers.Count > 0 ? Answers.Dequeue() : new HttpResponseMessage(HttpStatusCode.InternalServerError);
            // As a real handler does; an answer that set its own (a redirect) keeps it.
            answer.RequestMessage ??= request;
            return Task.FromResult(answer);
        }
    }

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed record VerifierCall(DeviceKeyAttestation Attestation, byte[] Spki, byte[] Challenge);

    private sealed record CheckedOutcome(bool DeviceKeyChallenged, bool RequestKeyUnchallenged, bool AttestationCarried, bool VerifierSawTheJoin, bool CheckedBeforePrompt,
        JoinHardware Hardware, DeviceKeyProtection Listed, string? Prompt);

    private sealed record RefusedOutcome(List<string> Results, List<int> Signs);

    private sealed record UnverifiedOutcome(JoinHardware Hardware, string? Prompt, DeviceKeyProtection Listed, int VerifierCalls, string Strict, int StrictSigns);

    private sealed record RetryOutcome(string First, int SignsAfterFirst, string Second);

    private sealed record BoundsOutcome(bool HugeRefused, long HugeBytesRead, bool RedirectRefused, bool HttpRefused, string? SmallStatus);

    private sealed class TimingOutVerifier : IJoinAttestationVerifier
    {
        private int _calls;

        public Task<JoinAttestationVerdict> VerifyAsync(DeviceKeyAttestation attestation, byte[] deviceSpki, byte[] challenge, CancellationToken cancellationToken = default)
        {
            if (_calls++ == 0)
            {
                using CancellationTokenSource own = new CancellationTokenSource();
                own.Cancel();
                throw new OperationCanceledException(own.Token);
            }
            return Task.FromResult(new JoinAttestationVerdict(true, DeviceKeyProtection.Hardware, string.Empty));
        }
    }

    /// <summary>Content whose length isn't known up front, as a chunked answer.</summary>
    private sealed class UnsizedContent : HttpContent
    {
        private readonly Stream _source;

        public UnsizedContent(Stream source) => _source = source;

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => _source.CopyToAsync(stream);

        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult(_source);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    /// <summary>A stream of zeros of a given length that counts what was read from it.</summary>
    private sealed class CountingStream : Stream
    {
        private readonly long _length;

        public CountingStream(long length) => _length = length;

        public long BytesRead { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => BytesRead; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = (int)Math.Min(count, _length - BytesRead);
            Array.Clear(buffer, offset, n);
            BytesRead += n;
            return n;
        }
    }

    private sealed record ClaimOutcome(JoinHardware Hardware, DeviceKeyProtection Listed);

    private sealed record BoundOutcome(bool RoundTrip, bool PayloadBinds, List<bool> Refused);

    private sealed record StatusOutcome(string? Status, bool Reused, bool FellBack, bool NoStaleList, bool OversizedRefused, bool OnlyGoogle);
}
