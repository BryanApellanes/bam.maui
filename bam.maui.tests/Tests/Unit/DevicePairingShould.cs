using Bam.DependencyInjection;
using Bam.Encryption.DeviceKeys;
using Bam.Maui.Accounts;
using Bam.Maui.Tests.TestClasses;
using Bam.Protocol.Accounts;
using Bam.Test;

namespace Bam.Maui.Tests.Unit;

/// <summary>
/// A second device as a second authority (bam.maui#36, Q5 a): an invite from the existing device, a signed join
/// request from the new one, the add-device entry, and the new device finding itself on the chain. Each device has its
/// own key store, and the chain comes from bam.protocol's real appender and verifier.
/// </summary>
[UnitTestMenu("DevicePairing Should", Selector = "pair")]
public class DevicePairingShould : UnitTestMenuContainer
{
    public DevicePairingShould(ServiceRegistry serviceRegistry) : base(serviceRegistry) { }

    [UnitTest]
    public void AddASecondPhoneThatThenLoadsItsOwnProfile()
    {
        When.A<DevicePairingShould>("pairs a second phone through the text forms and saves both profiles", () => this, _ =>
        {
            using HardwareLikeStore first = new HardwareLikeStore();
            using HardwareLikeStore second = new HardwareLikeStore();
            ManualClock clock = new ManualClock();
            AccountProfile origin = Create(first);
            DevicePairing onFirst = Pairing(first, clock);
            DevicePairing onSecond = Pairing(second, clock);

            DeviceInvite invite = onFirst.CreateInvite(origin);
            bool inviteRead = DeviceInvite.TryParse(invite.ToText(), out DeviceInvite? carried);
            JoinStart.Started started = (JoinStart.Started)onSecond.JoinAsync(carried!, DeviceKind.Phone, "Join the account").GetAwaiter().GetResult();
            bool requestRead = JoinRequest.TryParse(started.Request.ToText(), out JoinRequest? answered);
            JoinCompletion before = onSecond.CompleteJoin(started.Pending, origin.Chain);
            string shown = started.Pending.VerificationCode;
            DeviceAddition addition = onFirst.AddDeviceAsync(origin, answered!, shown.Insert(3, " "), "Add a device").GetAwaiter().GetResult();
            DeviceAddition.Added added = (DeviceAddition.Added)addition;
            JoinCompletion after = onSecond.CompleteJoin(started.Pending, added.Profile.Chain);
            AccountProfile joined = ((JoinCompletion.Joined)after).Profile;

            InMemorySecureValueStore firstVault = new InMemorySecureValueStore();
            InMemorySecureValueStore secondVault = new InMemorySecureValueStore();
            Vault(firstVault, first).SaveAsync(added.Profile).GetAwaiter().GetResult();
            Vault(secondVault, second).SaveAsync(joined).GetAwaiter().GetResult();
            string firstLoad = Vault(firstVault, first).LoadAsync(origin.AccountId).GetAwaiter().GetResult().GetType().Name;
            string secondLoad = Vault(secondVault, second).LoadAsync(origin.AccountId).GetAwaiter().GetResult().GetType().Name;
            List<string> names = added.Appended.State.Devices.Values.Select(record => record.Key.Name).OrderBy(name => name, StringComparer.Ordinal).ToList();
            return new PairOutcome(inviteRead && carried == invite, requestRead, before.GetType().Name, joined.AccountId == origin.AccountId, joined.DeviceLabel,
                names, firstLoad, secondLoad, second.Reasons.ToList(), first.Reasons.Last(), second.Held(), first.Held(), shown == answered!.VerificationCode && shown.Length == 6 && shown.All(char.IsAsciiDigit));
        })
        .TheTest
        .ShouldPass<PairOutcome>((because, outcome) =>
        {
            because.ItsTrue("the invite and the join request survive their text forms", outcome.InviteRoundTrips && outcome.RequestRoundTrips);
            because.ItsTrue($"before the add, the new device isn't on the chain yet ({outcome.Before})", outcome.Before == "NotYet");
            because.ItsTrue($"after it, the new device joins the same account as \"Phone 2\" ({outcome.JoinedLabel})", outcome.SameAccount && outcome.JoinedLabel == "Phone 2");
            because.ItsTrue($"the chain names only neutral labels ({string.Join(",", outcome.Names)})", outcome.Names.SequenceEqual(new[] { "Phone 1", "Phone 2" }));
            because.ItsTrue($"both profiles save and load ({outcome.FirstLoad}, {outcome.SecondLoad})", outcome.FirstLoad == "Found" && outcome.SecondLoad == "Found");
            because.ItsTrue("the new device signed its request behind its owner's prompt", outcome.SecondPrompts.SequenceEqual(new string?[] { "Join the account" }));
            because.ItsTrue("and the existing device signed the add behind its own", outcome.FirstPrompt == "Add a device");
            because.ItsTrue("the code the new device shows is the one the existing device computes, six digits, typed with a space", outcome.CodesAgree);
            because.ItsTrue($"each device holds just its own two keys ({outcome.SecondKeys}, {outcome.FirstKeys})", outcome.SecondKeys == 2 && outcome.FirstKeys == 2);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void RejectAnyJoinRequestThatDoesNotAnswerTheInvite()
    {
        When.A<DevicePairingShould>("tries ten bad join requests, then reuse, wrong codes, foreign and expired invites", () => this, _ =>
        {
            using HardwareLikeStore first = new HardwareLikeStore();
            using HardwareLikeStore second = new HardwareLikeStore();
            using HardwareLikeStore stranger = new HardwareLikeStore();
            ManualClock clock = new ManualClock();
            AccountProfile origin = Create(first);
            AccountProfile other = Create(stranger);
            DevicePairing onFirst = Pairing(first, clock);
            DevicePairing onSecond = Pairing(second, clock);
            int signsBefore = first.Signs;

            // Each bad request answers its own fresh invite, with its own code, so only the flaw under test can refuse it.
            Dictionary<string, Func<JoinRequest, JoinRequest, JoinRequest>> bad = new Dictionary<string, Func<JoinRequest, JoinRequest, JoinRequest>>
            {
                ["another nonce"] = (good, _) => good with { Nonce = DeviceInvite.Create(origin, clock.GetUtcNow()).Nonce },
                ["another account"] = (good, _) => good with { AccountId = other.AccountId },
                ["another level"] = (good, _) => good with { Level = ProcessModes.Test },
                ["a changed kind"] = (good, _) => good with { Kind = DeviceKind.Computer },
                ["a flipped signature byte"] = (good, _) => good with { Signature = Flip(good.Signature) },
                ["another device key"] = (good, otherKeys) => good with { DeviceSpki = otherKeys.DeviceSpki },
                ["another request key"] = (good, otherKeys) => good with { RequestSpki = otherKeys.RequestSpki },
                ["the same key twice"] = (good, _) => good with { RequestSpki = good.DeviceSpki },
                ["a software key"] = (good, _) => good with { Protection = DeviceKeyProtection.Software },
                ["not a key"] = (good, _) => good with { DeviceSpki = new byte[] { 1, 2, 3 } }
            };
            Dictionary<string, string> results = new Dictionary<string, string>();
            foreach (KeyValuePair<string, Func<JoinRequest, JoinRequest, JoinRequest>> pair in bad)
            {
                DeviceInvite fresh = onFirst.CreateInvite(origin);
                JoinRequest good = Join(onSecond, fresh);
                JoinRequest otherKeys = Join(onSecond, fresh);
                JoinRequest tampered = pair.Value(good, otherKeys);
                results[pair.Key] = Describe(onFirst.AddDeviceAsync(origin, tampered, tampered.VerificationCode).GetAwaiter().GetResult());
            }
            int signsForBad = first.Signs - signsBefore;

            // One invite, answered by the owner's device and by someone who saw the QR.
            DeviceInvite invite = onFirst.CreateInvite(origin);
            JoinRequest mine = Join(onSecond, invite);
            JoinRequest sniffed = Join(onSecond, invite);
            string sniffedWithMyCode = Describe(onFirst.AddDeviceAsync(origin, sniffed, mine.VerificationCode).GetAwaiter().GetResult());
            DeviceAddition.Added added = (DeviceAddition.Added)onFirst.AddDeviceAsync(origin, mine, mine.VerificationCode).GetAwaiter().GetResult();
            int signsBeforeReuse = first.Signs;
            string reused = Describe(onFirst.AddDeviceAsync(added.Profile, sniffed, sniffed.VerificationCode).GetAwaiter().GetResult());
            string staleProfile = Describe(onFirst.AddDeviceAsync(origin, sniffed, sniffed.VerificationCode).GetAwaiter().GetResult());
            int signsOnReuse = first.Signs - signsBeforeReuse;

            // Wrong codes: the third uses the invite up.
            DeviceInvite guessed = onFirst.CreateInvite(origin);
            JoinRequest guess = Join(onSecond, guessed);
            List<string> wrong = Enumerable.Range(0, 3).Select(_ => Describe(onFirst.AddDeviceAsync(origin, guess, "000000" == guess.VerificationCode ? "111111" : "000000").GetAwaiter().GetResult())).ToList();
            string rightAfterLimit = Describe(onFirst.AddDeviceAsync(origin, guess, guess.VerificationCode).GetAwaiter().GetResult());

            // An invite another instance issued, and one past its expiry.
            DeviceInvite foreign = Pairing(first, clock).CreateInvite(origin);
            JoinRequest foreignAnswer = Join(onSecond, foreign);
            string notIssuedHere = Describe(onFirst.AddDeviceAsync(origin, foreignAnswer, foreignAnswer.VerificationCode).GetAwaiter().GetResult());
            DeviceInvite expiring = onFirst.CreateInvite(origin);
            JoinRequest late = Join(onSecond, expiring);
            clock.Advance(DeviceInvite.DefaultLifetime + TimeSpan.FromSeconds(1));
            string expiredAdd = Describe(onFirst.AddDeviceAsync(origin, late, late.VerificationCode).GetAwaiter().GetResult());

            // The joining side allows a fast clock up to two minutes, and no more.
            using HardwareLikeStore skewed = new HardwareLikeStore();
            string joinSkewed = Pairing(skewed, clock).JoinAsync(expiring, DeviceKind.Phone).GetAwaiter().GetResult().GetType().Name;
            clock.Advance(TimeSpan.FromMinutes(2));
            using HardwareLikeStore tooLate = new HardwareLikeStore();
            string joinTooLate = Pairing(tooLate, clock).JoinAsync(expiring, DeviceKind.Phone).GetAwaiter().GetResult().GetType().Name;

            DeviceInvite devInvite = Pairing(first, new ManualClock()).CreateInvite(origin);
            using HardwareLikeStore testLevel = new HardwareLikeStore();
            string otherLevelJoin = Pairing(testLevel, new ManualClock(), ProcessModes.Test).JoinAsync(devInvite, DeviceKind.Phone).GetAwaiter().GetResult().GetType().Name;
            string spacedNonce = Pairing(testLevel, new ManualClock()).JoinAsync(devInvite with { Nonce = devInvite.Nonce[..11] + "\n" + devInvite.Nonce[11..] }, DeviceKind.Phone).GetAwaiter().GetResult().GetType().Name;
            return new RejectOutcome(results, signsForBad, sniffedWithMyCode, reused, staleProfile, signsOnReuse, wrong, rightAfterLimit, notIssuedHere, expiredAdd,
                joinSkewed, joinTooLate, tooLate.Held(), otherLevelJoin, testLevel.Held("acct.test"), spacedNonce);
        })
        .TheTest
        .ShouldPass<RejectOutcome>((because, outcome) =>
        {
            foreach (KeyValuePair<string, string> result in outcome.Results)
            {
                because.ItsTrue($"{result.Key} is rejected ({result.Value})", result.Value.StartsWith("Rejected", StringComparison.Ordinal));
            }
            because.ItsTrue($"and none of them reached the prompt ({outcome.SignsForBad} signatures)", outcome.SignsForBad == 0);
            because.ItsTrue($"a request from someone who saw the QR fails the owner's code ({outcome.SniffedWithMyCode})", outcome.SniffedWithMyCode.StartsWith("Rejected: The code", StringComparison.Ordinal));
            because.ItsTrue($"once a device is added, the invite is used up ({outcome.Reused})", outcome.Reused.StartsWith("Rejected: The join request doesn't answer an open invite", StringComparison.Ordinal));
            because.ItsTrue($"even with the stale profile, so no fork ({outcome.StaleProfile})", outcome.StaleProfile.StartsWith("Rejected", StringComparison.Ordinal));
            because.ItsTrue($"and neither reached the prompt ({outcome.SignsOnReuse})", outcome.SignsOnReuse == 0);
            because.ItsTrue($"three wrong codes use the invite up ({string.Join(" | ", outcome.Wrong)})",
                outcome.Wrong.Take(2).All(text => text.StartsWith("Rejected: The code doesn't match", StringComparison.Ordinal)) && outcome.Wrong[2].Contains("used up", StringComparison.Ordinal));
            because.ItsTrue($"so the right code after that is refused ({outcome.RightAfterLimit})", outcome.RightAfterLimit.StartsWith("Rejected", StringComparison.Ordinal));
            because.ItsTrue($"an invite another instance issued is refused ({outcome.NotIssuedHere})", outcome.NotIssuedHere.StartsWith("Rejected", StringComparison.Ordinal));
            because.ItsTrue($"an expired invite is refused ({outcome.ExpiredAdd})", outcome.ExpiredAdd.StartsWith("Rejected", StringComparison.Ordinal));
            because.ItsTrue($"a new device whose clock runs a minute fast still joins ({outcome.JoinSkewed})", outcome.JoinSkewed == "Started");
            because.ItsTrue($"past the skew it refuses and makes no keys ({outcome.JoinTooLate}, {outcome.TooLateKeys})", outcome.JoinTooLate == "InviteRejected" && outcome.TooLateKeys == 0);
            because.ItsTrue($"a dev invite doesn't join a test-level app ({outcome.OtherLevelJoin}, {outcome.TestLevelKeys})", outcome.OtherLevelJoin == "InviteRejected" && outcome.TestLevelKeys == 0);
            because.ItsTrue($"a nonce that isn't canonical is refused ({outcome.SpacedNonce})", outcome.SpacedNonce == "InviteRejected");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void KeepTheInviteOpenWhenTheOwnerCancels()
    {
        When.A<DevicePairingShould>("cancels the existing device's prompt once, then approves", () => this, _ =>
        {
            using HardwareLikeStore first = new HardwareLikeStore();
            using HardwareLikeStore second = new HardwareLikeStore();
            ManualClock clock = new ManualClock();
            AccountProfile origin = Create(first);
            DevicePairing onFirst = Pairing(first, clock);
            DeviceInvite invite = onFirst.CreateInvite(origin);
            JoinRequest request = Join(Pairing(second, clock), invite);
            first.FailSign = new DeviceKeyError(DeviceKeyErrorCategory.Cancelled, "the owner cancelled");
            string cancelled = Describe(onFirst.AddDeviceAsync(origin, request, request.VerificationCode).GetAwaiter().GetResult());
            first.FailSign = null;
            string retried = Describe(onFirst.AddDeviceAsync(origin, request, request.VerificationCode).GetAwaiter().GetResult());
            return new CancelOutcome(cancelled, retried, first.Reasons.Last());
        })
        .TheTest
        .ShouldPass<CancelOutcome>((because, outcome) =>
        {
            because.ItsTrue($"a cancelled prompt is reported ({outcome.Cancelled})", outcome.Cancelled == "DeviceKeyFailed");
            because.ItsTrue($"and the invite stays open, so approving next time adds the device ({outcome.Retried})", outcome.Retried == "Added");
            because.ItsTrue($"the default prompt names the code ({outcome.Prompt})", outcome.Prompt is not null && outcome.Prompt.StartsWith("Add the device showing ", StringComparison.Ordinal));
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void LeaveNoKeysBehindWhenJoiningFailsOrIsAbandoned()
    {
        When.A<DevicePairingShould>("fails a join at each step, abandons one, and offers the new device bad chains", () => this, _ =>
        {
            using HardwareLikeStore first = new HardwareLikeStore();
            using HardwareLikeStore stranger = new HardwareLikeStore();
            ManualClock clock = new ManualClock();
            AccountProfile origin = Create(first);
            AccountProfile other = Create(stranger);
            DeviceInvite invite = Pairing(first, clock).CreateInvite(origin);
            List<string> failures = new List<string>();
            List<int> held = new List<int>();
            foreach (Action<HardwareLikeStore> fail in new Action<HardwareLikeStore>[]
            {
                store => store.FailCreateNumber = 1,
                store => store.FailCreateNumber = 2,
                store => store.FailSign = new DeviceKeyError(DeviceKeyErrorCategory.Cancelled, "the owner cancelled"),
                store => store.ThrowAt = "sign",
                store => store.SupportedAccess = new[] { DeviceKeyAccess.None }
            })
            {
                using HardwareLikeStore second = new HardwareLikeStore();
                fail(second);
                failures.Add(Pairing(second, clock).JoinAsync(invite, DeviceKind.Phone).GetAwaiter().GetResult().GetType().Name);
                held.Add(second.Held());
            }
            using HardwareLikeStore cancelled = new HardwareLikeStore();
            using CancellationTokenSource source = new CancellationTokenSource();
            cancelled.ThrowAt = "create2";
            cancelled.CancelOnThrow = source;
            JoinStart onCancel = Pairing(cancelled, clock).JoinAsync(invite, DeviceKind.Phone, null, source.Token).GetAwaiter().GetResult();

            using HardwareLikeStore abandoning = new HardwareLikeStore();
            DevicePairing pairing = Pairing(abandoning, clock);
            PendingJoin pending = ((JoinStart.Started)pairing.JoinAsync(invite, DeviceKind.Phone).GetAwaiter().GetResult()).Pending;
            int heldWhilePending = abandoning.Held();
            string otherChain = pairing.CompleteJoin(pending, other.Chain).GetType().Name;
            AccountKeyChain broken = new AccountKeyChain(new[] { Flip(origin.Chain.Envelopes[0]) });
            string brokenChain = pairing.CompleteJoin(pending, broken).GetType().Name;
            bool deleted = pairing.CancelJoinAsync(pending, origin.Chain).GetAwaiter().GetResult();
            int heldAfterCancel = abandoning.Held();

            // Joined, then cancelled with the chain that lists it: the keys stay.
            using HardwareLikeStore joining = new HardwareLikeStore();
            DevicePairing onFirst = Pairing(first, clock);
            DevicePairing onJoining = Pairing(joining, clock);
            DeviceInvite open = onFirst.CreateInvite(origin);
            JoinStart.Started started = (JoinStart.Started)onJoining.JoinAsync(open, DeviceKind.Phone).GetAwaiter().GetResult();
            DeviceAddition.Added added = (DeviceAddition.Added)onFirst.AddDeviceAsync(origin, started.Request, started.Pending.VerificationCode).GetAwaiter().GetResult();
            bool keptOnceJoined = !onJoining.CancelJoinAsync(started.Pending, added.Profile.Chain).GetAwaiter().GetResult() && joining.Held() == 2;
            return new CleanupOutcome(failures, held, (onCancel as JoinStart.DeviceKeyFailed)?.Error.Category, cancelled.Held(), heldWhilePending, otherChain, brokenChain,
                deleted ? heldAfterCancel : -1, keptOnceJoined);
        })
        .TheTest
        .ShouldPass<CleanupOutcome>((because, outcome) =>
        {
            because.ItsTrue($"each failure is reported ({string.Join(",", outcome.Failures)})",
                outcome.Failures.SequenceEqual(new[] { "DeviceKeyFailed", "DeviceKeyFailed", "DeviceKeyFailed", "DeviceKeyFailed", "Unsupported" }));
            because.ItsTrue($"and leaves no keys ({string.Join(",", outcome.Held)})", outcome.Held.All(count => count == 0));
            because.ItsTrue($"a cancel is Cancelled and leaves no keys ({outcome.CancelCategory}, {outcome.CancelledKeys})", outcome.CancelCategory == DeviceKeyErrorCategory.Cancelled && outcome.CancelledKeys == 0);
            because.ItsTrue($"another account's chain or a broken one is rejected ({outcome.OtherChain}, {outcome.BrokenChain})", outcome.OtherChain == "Rejected" && outcome.BrokenChain == "Rejected");
            because.ItsTrue($"abandoning a pending join deletes its two keys ({outcome.HeldWhilePending} → {outcome.HeldAfterCancel})", outcome.HeldWhilePending == 2 && outcome.HeldAfterCancel == 0);
            because.ItsTrue("but not once the chain lists the device", outcome.KeptOnceJoined);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void ReadOnlyWellFormedInvitesAndJoinRequests()
    {
        When.A<DevicePairingShould>("parses good and bad text forms", () => this, _ =>
        {
            using HardwareLikeStore first = new HardwareLikeStore();
            using HardwareLikeStore second = new HardwareLikeStore();
            ManualClock clock = new ManualClock();
            AccountProfile origin = Create(first);
            DeviceInvite invite = Pairing(first, clock).CreateInvite(origin);
            JoinRequest request = ((JoinStart.Started)Pairing(second, clock).JoinAsync(invite, DeviceKind.Phone).GetAwaiter().GetResult()).Request;
            string inviteText = invite.ToText();
            string requestText = request.ToText();
            string[] badInvites =
            {
                "", "garbage", "bam-invite.1.", "bam-invite.1.!!!", "bam-join.1." + inviteText[13..], inviteText + new string('A', 1100),
                "bam-invite.1." + Base64Url("{\"AccountId\":\"" + invite.AccountId + "\",\"Level\":\"dev\",\"Nonce\":\"" + invite.Nonce + "\",\"ExpiresAt\":1}"),
                "bam-invite.1." + Base64Url("{\"AccountId\":\"" + invite.AccountId + "\",\"Level\":\"Dev\",\"Nonce\":\"AAAA\",\"ExpiresAt\":1}"),
                "bam-invite.1." + Base64Url("{\"AccountId\":\"" + invite.AccountId + "\",\"Level\":\"Dev\",\"Nonce\":\"" + invite.Nonce[..11] + " " + invite.Nonce[11..] + "\",\"ExpiresAt\":1}"),
                "bam-invite.1." + Base64Url("{\"AccountId\":\"a b\",\"Level\":\"Dev\",\"Nonce\":\"" + invite.Nonce + "\",\"ExpiresAt\":1}")
            };
            string[] badRequests =
            {
                "", "bam-join.1.", "bam-join.1.e30", requestText.Replace("bam-join.1.", "bam-invite.1.", StringComparison.Ordinal), requestText + new string('A', 4100)
            };
            bool everyBadInviteRefused = badInvites.All(text => !DeviceInvite.TryParse(text, out DeviceInvite? parsed) && parsed is null);
            bool everyBadRequestRefused = badRequests.All(text => !JoinRequest.TryParse(text, out JoinRequest? parsed) && parsed is null);
            bool requestBack = JoinRequest.TryParse(requestText, out JoinRequest? back) && back is not null && back.SignedPayload().AsSpan().SequenceEqual(request.SignedPayload())
                && back.Signature.AsSpan().SequenceEqual(request.Signature);
            bool tooLong = Throws<ArgumentOutOfRangeException>(() => DeviceInvite.Create(origin, clock.GetUtcNow(), TimeSpan.FromHours(1)));
            bool zero = Throws<ArgumentOutOfRangeException>(() => DeviceInvite.Create(origin, clock.GetUtcNow(), TimeSpan.Zero));
            bool nonceFresh = invite.Nonce != Pairing(first, clock).CreateInvite(origin).Nonce;
            return new CodecOutcome(everyBadInviteRefused, everyBadRequestRefused, requestBack, inviteText.Length, tooLong && zero, nonceFresh);
        })
        .TheTest
        .ShouldPass<CodecOutcome>((because, outcome) =>
        {
            because.ItsTrue("malformed, oversized, mislabelled or lower-case-level invites aren't read", outcome.BadInvitesRefused);
            because.ItsTrue("malformed, oversized or mislabelled join requests aren't read", outcome.BadRequestsRefused);
            because.ItsTrue("a join request reads back to the same signed payload and signature", outcome.RequestRoundTrips);
            because.ItsTrue($"an invite is short enough for a QR code ({outcome.InviteLength} characters)", outcome.InviteLength < 300);
            because.ItsTrue("an invite lasts more than zero and at most 30 minutes", outcome.LifetimeBounded);
            because.ItsTrue("each invite has a new nonce", outcome.NonceFresh);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void OfferASecondDeviceNowAndWarnOnSkip()
    {
        When.A<DevicePairingShould>("reads the second-authority choices", () => this, _ =>
            new AuthorityOutcome(SecondAuthority.Options.ToList(), SecondAuthority.SkipWarning))
        .TheTest
        .ShouldPass<AuthorityOutcome>((because, outcome) =>
        {
            because.ItsTrue("a second device comes first and is the only one available",
                outcome.Options[0].Kind == SecondAuthorityKind.SecondDevice && outcome.Options.Count(option => option.IsAvailable) == 1 && outcome.Options[0].IsAvailable);
            because.ItsTrue("a recovery passkey and a security key are listed as available soon",
                outcome.Options.Skip(1).Select(option => option.Kind).SequenceEqual(new[] { SecondAuthorityKind.RecoveryPasskey, SecondAuthorityKind.HardwareKey })
                && outcome.Options.Skip(1).All(option => option.Note == "Available soon"));
            because.ItsTrue("skipping warns that losing the device locks the owner out", outcome.SkipWarning.Contains("locks you out", StringComparison.Ordinal));
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    private static JoinRequest Join(DevicePairing pairing, DeviceInvite invite)
        => ((JoinStart.Started)pairing.JoinAsync(invite, DeviceKind.Tablet).GetAwaiter().GetResult()).Request;

    private static AccountProfile Create(HardwareLikeStore keys)
        => ((AccountCreation.Created)AccountKit.Service(keys, ProcessModes.Dev).CreateAsync(DeviceKind.Phone).GetAwaiter().GetResult()).Profile;

    private static DevicePairing Pairing(HardwareLikeStore keys, TimeProvider clock, ProcessModes level = ProcessModes.Dev)
        => new DevicePairing(keys, new AccountKeyChainAppender(AccountKit.Verifier(level), keys), AccountKit.Verifier(level), new AccountKeyServiceOptions { Level = level }, clock);

    private static ProfileVault Vault(ISecureValueStore store, HardwareLikeStore keys)
        => new ProfileVault(store, keys, AccountKit.Verifier(ProcessModes.Dev), new AccountKeyServiceOptions { Level = ProcessModes.Dev });

    private static string Describe(DeviceAddition addition) => addition switch
    {
        DeviceAddition.Rejected rejected => "Rejected: " + rejected.Reason,
        DeviceAddition.Refused refused => "Refused: " + refused.Refusal.Code,
        _ => addition.GetType().Name
    };

    private static byte[] Flip(byte[] bytes)
    {
        byte[] copy = (byte[])bytes.Clone();
        copy[copy.Length / 2] ^= 0x01;
        return copy;
    }

    private static string Base64Url(string json) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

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

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed record PairOutcome(bool InviteRoundTrips, bool RequestRoundTrips, string Before, bool SameAccount, string JoinedLabel, List<string> Names,
        string FirstLoad, string SecondLoad, List<string?> SecondPrompts, string? FirstPrompt, int SecondKeys, int FirstKeys, bool CodesAgree);

    private sealed record RejectOutcome(Dictionary<string, string> Results, int SignsForBad, string SniffedWithMyCode, string Reused, string StaleProfile, int SignsOnReuse,
        List<string> Wrong, string RightAfterLimit, string NotIssuedHere, string ExpiredAdd, string JoinSkewed, string JoinTooLate, int TooLateKeys,
        string OtherLevelJoin, int TestLevelKeys, string SpacedNonce);

    private sealed record CancelOutcome(string Cancelled, string Retried, string? Prompt);

    private sealed record CleanupOutcome(List<string> Failures, List<int> Held, DeviceKeyErrorCategory? CancelCategory, int CancelledKeys, int HeldWhilePending,
        string OtherChain, string BrokenChain, int HeldAfterCancel, bool KeptOnceJoined);

    private sealed record CodecOutcome(bool BadInvitesRefused, bool BadRequestsRefused, bool RequestRoundTrips, int InviteLength, bool LifetimeBounded, bool NonceFresh);

    private sealed record AuthorityOutcome(List<SecondAuthorityOption> Options, string SkipWarning);
}
