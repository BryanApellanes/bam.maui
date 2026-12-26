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
            DeviceAddition addition = onFirst.AddDeviceAsync(origin, invite, answered!, "Add a device").GetAwaiter().GetResult();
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
                names, firstLoad, secondLoad, second.Reasons.ToList(), first.Reasons.Last(), second.Held(), first.Held());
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
            because.ItsTrue($"each device holds just its own two keys ({outcome.SecondKeys}, {outcome.FirstKeys})", outcome.SecondKeys == 2 && outcome.FirstKeys == 2);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void RejectAnyJoinRequestThatDoesNotAnswerTheInvite()
    {
        When.A<DevicePairingShould>("tries ten bad join requests and two bad invites", () => this, _ =>
        {
            using HardwareLikeStore first = new HardwareLikeStore();
            using HardwareLikeStore second = new HardwareLikeStore();
            using HardwareLikeStore stranger = new HardwareLikeStore();
            ManualClock clock = new ManualClock();
            AccountProfile origin = Create(first);
            AccountProfile other = Create(stranger);
            DevicePairing onFirst = Pairing(first, clock);
            DevicePairing onSecond = Pairing(second, clock);
            DeviceInvite invite = onFirst.CreateInvite(origin);
            JoinRequest good = ((JoinStart.Started)onSecond.JoinAsync(invite, DeviceKind.Tablet).GetAwaiter().GetResult()).Request;
            JoinRequest otherKeys = ((JoinStart.Started)onSecond.JoinAsync(invite, DeviceKind.Phone).GetAwaiter().GetResult()).Request;
            int signsBefore = first.Signs;

            Dictionary<string, JoinRequest> bad = new Dictionary<string, JoinRequest>
            {
                ["another nonce"] = good with { Nonce = onFirst.CreateInvite(origin).Nonce },
                ["another account"] = good with { AccountId = other.AccountId },
                ["another level"] = good with { Level = ProcessModes.Test },
                ["a changed kind"] = good with { Kind = DeviceKind.Computer },
                ["a flipped signature byte"] = good with { Signature = Flip(good.Signature) },
                ["another device key"] = good with { DeviceSpki = otherKeys.DeviceSpki },
                ["another request key"] = good with { RequestSpki = otherKeys.RequestSpki },
                ["the same key twice"] = good with { RequestSpki = good.DeviceSpki },
                ["a software key"] = good with { Protection = DeviceKeyProtection.Software },
                ["not a key"] = good with { DeviceSpki = new byte[] { 1, 2, 3 } }
            };
            Dictionary<string, string> results = bad.ToDictionary(pair => pair.Key, pair => Describe(onFirst.AddDeviceAsync(origin, invite, pair.Value).GetAwaiter().GetResult()));
            int signsAfterBad = first.Signs;

            DeviceAddition.Added added = (DeviceAddition.Added)onFirst.AddDeviceAsync(origin, invite, good).GetAwaiter().GetResult();
            string again = Describe(onFirst.AddDeviceAsync(added.Profile, invite, good).GetAwaiter().GetResult());

            clock.Advance(DeviceInvite.DefaultLifetime + TimeSpan.FromSeconds(1));
            string expiredAdd = Describe(onFirst.AddDeviceAsync(origin, invite, otherKeys).GetAwaiter().GetResult());
            using HardwareLikeStore late = new HardwareLikeStore();
            string expiredJoin = Pairing(late, clock).JoinAsync(invite, DeviceKind.Phone).GetAwaiter().GetResult().GetType().Name;
            DeviceInvite devInvite = Pairing(first, new ManualClock()).CreateInvite(origin);
            using HardwareLikeStore testLevel = new HardwareLikeStore();
            string otherLevelJoin = Pairing(testLevel, new ManualClock(), ProcessModes.Test).JoinAsync(devInvite, DeviceKind.Phone).GetAwaiter().GetResult().GetType().Name;
            bool notThisProfile = Throws<ArgumentException>(() => onFirst.AddDeviceAsync(other, invite, good).GetAwaiter().GetResult());
            return new RejectOutcome(results, signsAfterBad - signsBefore, again, expiredAdd, expiredJoin, late.Held(), otherLevelJoin, testLevel.Held("acct.test"), notThisProfile);
        })
        .TheTest
        .ShouldPass<RejectOutcome>((because, outcome) =>
        {
            foreach (KeyValuePair<string, string> result in outcome.Results)
            {
                because.ItsTrue($"{result.Key} is rejected ({result.Value})", result.Value.StartsWith("Rejected", StringComparison.Ordinal));
            }
            because.ItsTrue($"and none of them reached the prompt ({outcome.SignsForBad} signatures)", outcome.SignsForBad == 0);
            because.ItsTrue($"a device already on the account is rejected ({outcome.Again})", outcome.Again.StartsWith("Rejected", StringComparison.Ordinal));
            because.ItsTrue($"an expired invite is rejected by the existing device ({outcome.ExpiredAdd})", outcome.ExpiredAdd.StartsWith("Rejected", StringComparison.Ordinal));
            because.ItsTrue($"and by a new device, which makes no keys ({outcome.ExpiredJoin}, {outcome.LateKeys})", outcome.ExpiredJoin == "InviteRejected" && outcome.LateKeys == 0);
            because.ItsTrue($"a dev invite doesn't join a test-level app ({outcome.OtherLevelJoin}, {outcome.TestLevelKeys})", outcome.OtherLevelJoin == "InviteRejected" && outcome.TestLevelKeys == 0);
            because.ItsTrue("an invite for another profile is the caller's mistake, so it throws", outcome.NotThisProfile);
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
            pairing.CancelJoinAsync(pending).GetAwaiter().GetResult();
            return new CleanupOutcome(failures, held, (onCancel as JoinStart.DeviceKeyFailed)?.Error.Category, cancelled.Held(), heldWhilePending, otherChain, brokenChain, abandoning.Held());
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
        string FirstLoad, string SecondLoad, List<string?> SecondPrompts, string? FirstPrompt, int SecondKeys, int FirstKeys);

    private sealed record RejectOutcome(Dictionary<string, string> Results, int SignsForBad, string Again, string ExpiredAdd, string ExpiredJoin, int LateKeys,
        string OtherLevelJoin, int TestLevelKeys, bool NotThisProfile);

    private sealed record CleanupOutcome(List<string> Failures, List<int> Held, DeviceKeyErrorCategory? CancelCategory, int CancelledKeys, int HeldWhilePending,
        string OtherChain, string BrokenChain, int HeldAfterCancel);

    private sealed record CodecOutcome(bool BadInvitesRefused, bool BadRequestsRefused, bool RequestRoundTrips, int InviteLength, bool LifetimeBounded, bool NonceFresh);

    private sealed record AuthorityOutcome(List<SecondAuthorityOption> Options, string SkipWarning);
}
