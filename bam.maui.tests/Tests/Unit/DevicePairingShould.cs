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
        When.A<DevicePairingShould>("pairs a second phone through all four text messages and saves both profiles", () => this, _ =>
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
            bool commitRead = JoinCommitment.TryParse(started.Commitment.ToText(), out JoinCommitment? commitment);
            CommitmentAcceptance.Challenged challenged = (CommitmentAcceptance.Challenged)onFirst.AcceptCommitment(origin, commitment!);
            bool challengeRead = JoinChallenge.TryParse(challenged.Challenge.ToText(), out JoinChallenge? challenge);
            JoinRevealing.Revealed revealed = (JoinRevealing.Revealed)onSecond.Reveal(started.Pending, challenge!);
            bool revealRead = JoinReveal.TryParse(revealed.Reveal.ToText(), out JoinReveal? reveal);
            JoinCompletion before = onSecond.CompleteJoin(started.Pending, origin.Chain);
            string shown = revealed.VerificationCode;
            DeviceAddition.Added added = (DeviceAddition.Added)onFirst.AddDeviceAsync(origin, reveal!, shown.Insert(3, " "), "Add a device").GetAwaiter().GetResult();
            JoinCompletion after = onSecond.CompleteJoin(started.Pending, added.Profile.Chain);
            AccountProfile joined = ((JoinCompletion.Joined)after).Profile;

            InMemorySecureValueStore firstVault = new InMemorySecureValueStore();
            InMemorySecureValueStore secondVault = new InMemorySecureValueStore();
            Vault(firstVault, first).SaveAsync(added.Profile).GetAwaiter().GetResult();
            Vault(secondVault, second).SaveAsync(joined).GetAwaiter().GetResult();
            string firstLoad = Vault(firstVault, first).LoadAsync(origin.AccountId).GetAwaiter().GetResult().GetType().Name;
            string secondLoad = Vault(secondVault, second).LoadAsync(origin.AccountId).GetAwaiter().GetResult().GetType().Name;
            List<string> names = added.Appended.State.Devices.Values.Select(record => record.Key.Name).OrderBy(name => name, StringComparer.Ordinal).ToList();
            return new PairOutcome(inviteRead && carried == invite && commitRead && challengeRead && revealRead, before.GetType().Name, joined.AccountId == origin.AccountId, joined.DeviceLabel,
                names, firstLoad, secondLoad, second.Reasons.ToList(), first.Reasons.Last(), second.Held(), first.Held(),
                shown.Length == 6 && shown.All(char.IsAsciiDigit) && shown == JoinCode.For(reveal!.Request, reveal.Secret, challenge!.Challenge));
        })
        .TheTest
        .ShouldPass<PairOutcome>((because, outcome) =>
        {
            because.ItsTrue("the invite and all three pairing messages survive their text forms", outcome.MessagesRoundTrip);
            because.ItsTrue($"before the add, the new device isn't on the chain yet ({outcome.Before})", outcome.Before == "NotYet");
            because.ItsTrue($"after it, the new device joins the same account as \"Phone 2\" ({outcome.JoinedLabel})", outcome.SameAccount && outcome.JoinedLabel == "Phone 2");
            because.ItsTrue($"the chain names only neutral labels ({string.Join(",", outcome.Names)})", outcome.Names.SequenceEqual(new[] { "Phone 1", "Phone 2" }));
            because.ItsTrue($"both profiles save and load ({outcome.FirstLoad}, {outcome.SecondLoad})", outcome.FirstLoad == "Found" && outcome.SecondLoad == "Found");
            because.ItsTrue("the new device signed its request behind its owner's prompt", outcome.SecondPrompts.SequenceEqual(new string?[] { "Join the account" }));
            because.ItsTrue("and the existing device signed the add behind its own, saying the unattested device's hardware can't be checked", outcome.FirstPrompt == "Add a device. Its hardware can't be checked.");
            because.ItsTrue($"each device holds just its own two keys ({outcome.SecondKeys}, {outcome.FirstKeys})", outcome.SecondKeys == 2 && outcome.FirstKeys == 2);
            because.ItsTrue("the code shown is six digits both sides compute, and it was typed with a space", outcome.CodeAgrees);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void RejectAnyRequestThatDoesNotCheckOut()
    {
        When.A<DevicePairingShould>("reveals ten bad join requests, each with a commitment and code of its own", () => this, _ =>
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
            Dictionary<string, Func<JoinRequest, JoinRequest, JoinRequest>> bad = new Dictionary<string, Func<JoinRequest, JoinRequest, JoinRequest>>
            {
                ["another nonce"] = (good, _) => good with { Nonce = DeviceInvite.Create(origin, clock.GetUtcNow()).Nonce },
                ["another account"] = (good, _) => good with { AccountId = other.AccountId },
                ["another level"] = (good, _) => good with { Level = ProcessModes.Test },
                ["a changed kind"] = (good, _) => good with { Kind = DeviceKind.Computer },
                ["a flipped signature byte"] = (good, _) => good with { Signature = Flip(good.Signature) },
                ["another device key"] = (good, otherKeys) => good with { DeviceSpki = otherKeys.DeviceSpki },
                ["another request key"] = (good, otherKeys) => good with { RequestSpki = otherKeys.RequestSpki },
                ["not a key"] = (good, _) => good with { DeviceSpki = new byte[] { 1, 2, 3 } }
            };
            Dictionary<string, string> results = new Dictionary<string, string>();
            foreach (KeyValuePair<string, Func<JoinRequest, JoinRequest, JoinRequest>> pair in bad)
            {
                DeviceInvite fresh = onFirst.CreateInvite(origin);
                JoinRequest good = Join(onSecond, fresh).Pending.Request;
                JoinRequest otherKeys = Join(onSecond, fresh).Pending.Request;
                JoinRequest tampered = pair.Value(good, otherKeys);
                // The sender commits to the tampered request under the real invite's nonce. These aren't signed again, so the
                // signature check may refuse them first; the rules a re-signed request reaches are tested in CloseEveryGap.
                results[pair.Key] = Describe(Answer(onFirst, origin, tampered with { Nonce = fresh.Nonce }, pair.Key == "another nonce" ? tampered.Nonce : null));
            }
            return new BadRequestOutcome(results, first.Signs - signsBefore);
        })
        .TheTest
        .ShouldPass<BadRequestOutcome>((because, outcome) =>
        {
            foreach (KeyValuePair<string, string> result in outcome.Results)
            {
                because.ItsTrue($"{result.Key} is rejected ({result.Value})", result.Value.StartsWith("Rejected", StringComparison.Ordinal));
            }
            because.ItsTrue($"and none of them reached the prompt ({outcome.SignsForBad} signatures)", outcome.SignsForBad == 0);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void StopSomeoneWhoSeesTheMessagesFromTakingTheOwnersPlace()
    {
        When.A<DevicePairingShould>("plays an onlooker against the commitment, the reveal, reuse, codes and expiry", () => this, _ =>
        {
            using HardwareLikeStore first = new HardwareLikeStore();
            using HardwareLikeStore second = new HardwareLikeStore();
            using HardwareLikeStore onlooker = new HardwareLikeStore();
            ManualClock clock = new ManualClock();
            AccountProfile origin = Create(first);
            DevicePairing onFirst = Pairing(first, clock);
            DevicePairing onSecond = Pairing(second, clock);
            DevicePairing byOnlooker = Pairing(onlooker, clock);

            // A second commitment for the same invite cancels it: the owner starts again, nobody is chosen.
            DeviceInvite contested = onFirst.CreateInvite(origin);
            JoinStart.Started theirs = Join(byOnlooker, contested);
            JoinStart.Started mine = Join(onSecond, contested);
            string firstCommit = onFirst.AcceptCommitment(origin, mine.Commitment).GetType().Name;
            string secondCommit = Describe(onFirst.AcceptCommitment(origin, theirs.Commitment));
            JoinChallenge stale = new JoinChallenge(contested.Nonce, new byte[JoinCode.RandomBytes]);
            string afterCancel = Describe(onFirst.AddDeviceAsync(origin, new JoinReveal(mine.Pending.Request, mine.Pending.Secret),
                JoinCode.For(mine.Pending.Request, mine.Pending.Secret, stale.Challenge)).GetAwaiter().GetResult());

            // The onlooker sees the owner's commitment and challenge, and swaps in its own request at the reveal.
            DeviceInvite swapped = onFirst.CreateInvite(origin);
            JoinStart.Started owner = Join(onSecond, swapped);
            JoinStart.Started stand = Join(byOnlooker, swapped);
            JoinChallenge challenge = ((CommitmentAcceptance.Challenged)onFirst.AcceptCommitment(origin, owner.Commitment)).Challenge;
            string ownersCode = ((JoinRevealing.Revealed)onSecond.Reveal(owner.Pending, challenge)).VerificationCode;
            JoinRevealing.Revealed standIn = (JoinRevealing.Revealed)byOnlooker.Reveal(stand.Pending, challenge);
            int signsBefore = first.Signs;
            string swappedReveal = Describe(onFirst.AddDeviceAsync(origin, standIn.Reveal, ownersCode).GetAwaiter().GetResult());
            string ownerAfterSwap = Describe(onFirst.AddDeviceAsync(origin, ((JoinRevealing.Revealed)onSecond.Reveal(owner.Pending, challenge)).Reveal, ownersCode).GetAwaiter().GetResult());
            int signsOnSwap = first.Signs - signsBefore;

            // Once a device is added, the invite is used up, even for the stale pre-add profile.
            DeviceInvite used = onFirst.CreateInvite(origin);
            JoinStart.Started joining = Join(onSecond, used);
            JoinRevealing.Revealed answer = (JoinRevealing.Revealed)onSecond.Reveal(joining.Pending, ((CommitmentAcceptance.Challenged)onFirst.AcceptCommitment(origin, joining.Commitment)).Challenge);
            DeviceAddition.Added added = (DeviceAddition.Added)onFirst.AddDeviceAsync(origin, answer.Reveal, answer.VerificationCode).GetAwaiter().GetResult();
            int signsBeforeReuse = first.Signs;
            string reused = Describe(onFirst.AddDeviceAsync(added.Profile, answer.Reveal, answer.VerificationCode).GetAwaiter().GetResult());
            string staleProfile = Describe(onFirst.AddDeviceAsync(origin, answer.Reveal, answer.VerificationCode).GetAwaiter().GetResult());
            string recommit = Describe(onFirst.AcceptCommitment(origin, joining.Commitment));
            int signsOnReuse = first.Signs - signsBeforeReuse;

            // Wrong codes: three use the invite up; letters and other non-digits are slips and don't count; other scripts' digits do.
            DeviceInvite guessed = onFirst.CreateInvite(origin);
            JoinStart.Started guessing = Join(onSecond, guessed);
            JoinRevealing.Revealed guess = (JoinRevealing.Revealed)onSecond.Reveal(guessing.Pending, ((CommitmentAcceptance.Challenged)onFirst.AcceptCommitment(origin, guessing.Commitment)).Challenge);
            string wrongCode = guess.VerificationCode == "000000" ? "111111" : "000000";
            List<string> slips = new[] { "12345", "abc123", "1234567", "" }.Select(text => Describe(onFirst.AddDeviceAsync(origin, guess.Reveal, text).GetAwaiter().GetResult())).ToList();
            List<string> wrong = Enumerable.Range(0, 2).Select(_ => Describe(onFirst.AddDeviceAsync(origin, guess.Reveal, wrongCode).GetAwaiter().GetResult())).ToList();
            string fullWidth = new string(guess.VerificationCode.Select(c => (char)('\uFF10' + (c - '0'))).ToArray());
            string fullWidthRight = Describe(onFirst.AddDeviceAsync(origin, guess.Reveal, fullWidth).GetAwaiter().GetResult());

            DeviceInvite limited = onFirst.CreateInvite(origin);
            JoinStart.Started limiting = Join(onSecond, limited);
            JoinRevealing.Revealed limit = (JoinRevealing.Revealed)onSecond.Reveal(limiting.Pending, ((CommitmentAcceptance.Challenged)onFirst.AcceptCommitment(origin, limiting.Commitment)).Challenge);
            string limitWrong = limit.VerificationCode == "000000" ? "111111" : "000000";
            List<string> threeWrong = Enumerable.Range(0, 3).Select(_ => Describe(onFirst.AddDeviceAsync(origin, limit.Reveal, limitWrong).GetAwaiter().GetResult())).ToList();
            string rightAfterLimit = Describe(onFirst.AddDeviceAsync(origin, limit.Reveal, limit.VerificationCode).GetAwaiter().GetResult());

            // An invite another instance issued, and one past its expiry.
            DeviceInvite foreign = Pairing(first, clock).CreateInvite(origin);
            string notIssuedHere = Describe(onFirst.AcceptCommitment(origin, Join(onSecond, foreign).Commitment));
            DeviceInvite expiring = onFirst.CreateInvite(origin);
            JoinStart.Started late = Join(onSecond, expiring);
            clock.Advance(DeviceInvite.DefaultLifetime + TimeSpan.FromSeconds(1));
            string expiredCommit = Describe(onFirst.AcceptCommitment(origin, late.Commitment));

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
            string wrongChallenge = byOnlooker.Reveal(stand.Pending, new JoinChallenge(contested.Nonce, challenge.Challenge)).GetType().Name;
            return new OnlookerOutcome(firstCommit, secondCommit, afterCancel, swappedReveal, ownerAfterSwap, signsOnSwap, reused, staleProfile, recommit, signsOnReuse,
                slips, wrong, fullWidthRight, threeWrong, rightAfterLimit, notIssuedHere, expiredCommit, joinSkewed, joinTooLate, tooLate.Held(), otherLevelJoin,
                testLevel.Held("acct.test"), spacedNonce, wrongChallenge);
        })
        .TheTest
        .ShouldPass<OnlookerOutcome>((because, outcome) =>
        {
            because.ItsTrue($"the first commitment gets a challenge ({outcome.FirstCommit})", outcome.FirstCommit == "Challenged");
            because.ItsTrue($"a second commitment for the invite cancels it ({outcome.SecondCommit})", outcome.SecondCommit.StartsWith("Rejected: Two devices answered", StringComparison.Ordinal));
            because.ItsTrue($"so nothing more can answer it ({outcome.AfterCancel})", outcome.AfterCancel.StartsWith("Rejected", StringComparison.Ordinal));
            because.ItsTrue($"a request swapped in at the reveal fails the commitment ({outcome.SwappedReveal})", outcome.SwappedReveal.StartsWith("Rejected: The new device's answer doesn't match", StringComparison.Ordinal));
            because.ItsTrue($"and cancels the invite, so the owner sees their own device refused and starts again ({outcome.OwnerAfterSwap})", outcome.OwnerAfterSwap.StartsWith("Rejected", StringComparison.Ordinal));
            because.ItsTrue($"once a device is added, the invite is used up ({outcome.Reused})", outcome.Reused.StartsWith("Rejected: That doesn't answer an open invite", StringComparison.Ordinal));
            because.ItsTrue($"even with the stale profile, so no fork ({outcome.StaleProfile}), and it takes no new commitment ({outcome.Recommit})",
                outcome.StaleProfile.StartsWith("Rejected", StringComparison.Ordinal) && outcome.Recommit.StartsWith("Rejected", StringComparison.Ordinal));
            because.ItsTrue($"neither the swap nor the reuse reached the prompt ({outcome.SignsOnSwap}, {outcome.SignsOnReuse})", outcome.SignsOnSwap == 0 && outcome.SignsOnReuse == 0);
            because.ItsTrue($"slips that aren't six digits don't count ({string.Join(" | ", outcome.Slips)})", outcome.Slips.All(text => text.StartsWith("Rejected: Type the six digits", StringComparison.Ordinal)));
            because.ItsTrue($"two wrong codes are refused ({string.Join(" | ", outcome.Wrong)})", outcome.Wrong.All(text => text.StartsWith("Rejected: The code doesn't match", StringComparison.Ordinal)));
            because.ItsTrue($"and the right code in full-width digits then adds the device ({outcome.FullWidthRight})", outcome.FullWidthRight == "Added");
            because.ItsTrue($"three wrong codes use the invite up ({string.Join(" | ", outcome.ThreeWrong)})", outcome.ThreeWrong[2].Contains("used up", StringComparison.Ordinal));
            because.ItsTrue($"so the right code after that is refused ({outcome.RightAfterLimit})", outcome.RightAfterLimit.StartsWith("Rejected", StringComparison.Ordinal));
            because.ItsTrue($"an invite another instance issued is refused ({outcome.NotIssuedHere})", outcome.NotIssuedHere.StartsWith("Rejected", StringComparison.Ordinal));
            because.ItsTrue($"an expired invite is refused ({outcome.ExpiredCommit})", outcome.ExpiredCommit.StartsWith("Rejected", StringComparison.Ordinal));
            because.ItsTrue($"a new device whose clock runs a minute fast still joins ({outcome.JoinSkewed})", outcome.JoinSkewed == "Started");
            because.ItsTrue($"past the skew it refuses and makes no keys ({outcome.JoinTooLate}, {outcome.TooLateKeys})", outcome.JoinTooLate == "InviteRejected" && outcome.TooLateKeys == 0);
            because.ItsTrue($"a dev invite doesn't join a test-level app ({outcome.OtherLevelJoin}, {outcome.TestLevelKeys})", outcome.OtherLevelJoin == "InviteRejected" && outcome.TestLevelKeys == 0);
            because.ItsTrue($"a nonce that isn't canonical is refused ({outcome.SpacedNonce})", outcome.SpacedNonce == "InviteRejected");
            because.ItsTrue($"a challenge for another invite isn't answered ({outcome.WrongChallenge})", outcome.WrongChallenge == "Rejected");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void AnswerOnlyOneChallengePerJoin()
    {
        When.A<DevicePairingShould>("plays a middleman who sends the owner's new device two challenges", () => this, _ =>
        {
            using HardwareLikeStore first = new HardwareLikeStore();
            using HardwareLikeStore second = new HardwareLikeStore();
            ManualClock clock = new ManualClock();
            AccountProfile origin = Create(first);
            DevicePairing onFirst = Pairing(first, clock);
            DevicePairing onSecond = Pairing(second, clock);
            DeviceInvite invite = onFirst.CreateInvite(origin);
            JoinStart.Started started = Join(onSecond, invite);
            JoinChallenge chosen = new JoinChallenge(invite.Nonce, System.Security.Cryptography.RandomNumberGenerator.GetBytes(JoinCode.RandomBytes));
            JoinChallenge searched = new JoinChallenge(invite.Nonce, System.Security.Cryptography.RandomNumberGenerator.GetBytes(JoinCode.RandomBytes));
            JoinRevealing firstAnswer = onSecond.Reveal(started.Pending, chosen);
            JoinRevealing repeated = onSecond.Reveal(started.Pending, chosen);
            JoinRevealing secondAnswer = onSecond.Reveal(started.Pending, searched);
            JoinRevealing afterEnd = onSecond.Reveal(started.Pending, chosen);
            JoinStart.Started elsewhere = Join(onSecond, invite);
            JoinRevealing otherInstance = Pairing(second, clock).Reveal(elsewhere.Pending, chosen);
            return new OneChallengeOutcome(firstAnswer.GetType().Name, (repeated as JoinRevealing.Revealed)?.VerificationCode == (firstAnswer as JoinRevealing.Revealed)?.VerificationCode,
                Reason(secondAnswer), Reason(afterEnd), Reason(otherInstance));
        })
        .TheTest
        .ShouldPass<OneChallengeOutcome>((because, outcome) =>
        {
            because.ItsTrue($"the first challenge is answered ({outcome.First})", outcome.First == "Revealed");
            because.ItsTrue("the same challenge again, a QR code read twice, gets the same code", outcome.RepeatSameCode);
            because.ItsTrue($"a different second challenge is refused and shows no code ({outcome.Second})", outcome.Second.StartsWith("Rejected: A second, different challenge", StringComparison.Ordinal));
            because.ItsTrue($"and the join is over, even for the first challenge ({outcome.AfterEnd})", outcome.AfterEnd.StartsWith("Rejected: This join was cancelled", StringComparison.Ordinal));
            because.ItsTrue($"a pending join another instance started isn't answered ({outcome.OtherInstance})", outcome.OtherInstance.StartsWith("Rejected: This join wasn't started here", StringComparison.Ordinal));
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void CloseEveryGap()
    {
        When.A<DevicePairingShould>("re-signs bad requests, reuses keys, damages the saved chain, repeats a commitment and cancels from the store", () => this, _ =>
        {
            using HardwareLikeStore first = new HardwareLikeStore();
            using HardwareLikeStore second = new HardwareLikeStore();
            ManualClock clock = new ManualClock();
            AccountProfile origin = Create(first);
            DevicePairing onFirst = Pairing(first, clock);
            DevicePairing onSecond = Pairing(second, clock);
            int signsBefore = first.Signs;

            // Signed again by the joining device's own key, so each reaches the rule it breaks.
            JoinStart.Started softStart = Join(onSecond, onFirst.CreateInvite(origin));
            JoinRequest soft = Resign(second, softStart.Pending, softStart.Pending.Request with { Protection = DeviceKeyProtection.Software });
            string software = Describe(Answer(onFirst, origin, soft));
            JoinStart.Started twiceStart = Join(onSecond, onFirst.CreateInvite(origin));
            JoinRequest twice = Resign(second, twiceStart.Pending, twiceStart.Pending.Request with { RequestSpki = twiceStart.Pending.Request.DeviceSpki });
            string sameKey = Describe(Answer(onFirst, origin, twice));

            // A damaged saved chain: whatever the verifier makes of it, the add is refused before the prompt.
            JoinStart.Started damagedStart = Join(onSecond, onFirst.CreateInvite(origin));
            AccountProfile damaged = origin with { Chain = new AccountKeyChain(new[] { origin.Chain.Envelopes[0], null! }) };
            string damagedChain = Describe(Answer(onFirst, damaged, damagedStart.Pending.Request));
            int signsForBad = first.Signs - signsBefore;

            // Keys already on the account: the joined device answers a new invite with the same keys.
            JoinStart.Started joined = Join(onSecond, onFirst.CreateInvite(origin));
            DeviceAddition.Added added = Pair(onFirst, onSecond, origin, joined);
            DeviceInvite again = onFirst.CreateInvite(added.Profile);
            JoinRequest reused = Resign(second, joined.Pending, joined.Pending.Request with { Nonce = again.Nonce });
            string alreadyOn = Describe(Answer(onFirst, added.Profile, reused));

            // The same commitment twice gets the same challenge; a different one while the owner approves is refused
            // without cancelling, and the approval still adds the device.
            DeviceInvite open = onFirst.CreateInvite(added.Profile);
            JoinStart.Started third = Join(onSecond, open);
            JoinChallenge one = ((CommitmentAcceptance.Challenged)onFirst.AcceptCommitment(added.Profile, third.Commitment)).Challenge;
            JoinChallenge two = ((CommitmentAcceptance.Challenged)onFirst.AcceptCommitment(added.Profile, third.Commitment)).Challenge;
            JoinRevealing.Revealed thirdRevealed = (JoinRevealing.Revealed)onSecond.Reveal(third.Pending, one);
            first.SignGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<DeviceAddition> approving = Task.Run(() => onFirst.AddDeviceAsync(added.Profile, thirdRevealed.Reveal, thirdRevealed.VerificationCode));
            first.SignWaiting.Task.Wait(TimeSpan.FromSeconds(10));
            string whileApproving = Describe(onFirst.AcceptCommitment(added.Profile, Join(onSecond, open).Commitment));
            first.SignGate.SetResult(true);
            string approved = approving.Wait(TimeSpan.FromSeconds(10)) ? Describe(approving.Result) : "hung";
            first.SignGate = null;

            // A cancellation the caller didn't ask for comes out of the store: the appender reports it, and the invite stays open.
            DeviceInvite released = onFirst.CreateInvite(added.Profile);
            JoinStart.Started fourth = Join(onSecond, released);
            JoinRevealing.Revealed fourthRevealed = (JoinRevealing.Revealed)onSecond.Reveal(fourth.Pending, ((CommitmentAcceptance.Challenged)onFirst.AcceptCommitment(added.Profile, fourth.Commitment)).Challenge);
            using CancellationTokenSource unrelated = new CancellationTokenSource();
            first.ThrowAt = "sign";
            first.CancelOnThrow = unrelated;
            string storeCancel = Describe(onFirst.AddDeviceAsync(added.Profile, fourthRevealed.Reveal, fourthRevealed.VerificationCode).GetAwaiter().GetResult());
            first.ThrowAt = null;
            first.CancelOnThrow = null;
            string afterRethrow = Describe(onFirst.AddDeviceAsync(added.Profile, fourthRevealed.Reveal, fourthRevealed.VerificationCode).GetAwaiter().GetResult());
            return new GapOutcome(software, sameKey, damagedChain, signsForBad, alreadyOn, one.Challenge.AsSpan().SequenceEqual(two.Challenge), whileApproving, approved, storeCancel, afterRethrow);
        })
        .TheTest
        .ShouldPass<GapOutcome>((because, outcome) =>
        {
            because.ItsTrue($"a signed request for a software key is refused for that ({outcome.Software})", outcome.Software.StartsWith("Rejected: The join request's device can't hold", StringComparison.Ordinal));
            because.ItsTrue($"a signed request listing one key twice is refused for that ({outcome.SameKey})", outcome.SameKey.StartsWith("Rejected: The join request lists one key twice", StringComparison.Ordinal));
            because.ItsTrue($"a damaged saved chain is refused ({outcome.DamagedChain})", outcome.DamagedChain.StartsWith("Rejected: This device's saved chain", StringComparison.Ordinal));
            because.ItsTrue($"none of those reached the prompt ({outcome.SignsForBad})", outcome.SignsForBad == 0);
            because.ItsTrue($"keys already on the account are refused ({outcome.AlreadyOn})", outcome.AlreadyOn.StartsWith("Rejected: That device's keys are already on the account", StringComparison.Ordinal));
            because.ItsTrue("the same commitment twice gets the same challenge", outcome.SameChallenge);
            because.ItsTrue($"another device answering while the owner approves is refused without cancelling ({outcome.WhileApproving})", outcome.WhileApproving.StartsWith("Rejected: Another device already answered", StringComparison.Ordinal));
            because.ItsTrue($"and the approval still adds the device ({outcome.Approved})", outcome.Approved == "Added");
            because.ItsTrue($"a cancellation from the store that the caller didn't ask for is reported ({outcome.StoreCancel})", outcome.StoreCancel == "DeviceKeyFailed");
            because.ItsTrue($"and the invite stays open, so the next try adds the device ({outcome.AfterRethrow})", outcome.AfterRethrow == "Added");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void HoldTheInviteWhileTheOwnerDecidesAndReleaseItAfter()
    {
        When.A<DevicePairingShould>("sends a second reveal while the owner's prompt is open, then cancels, throws and approves", () => this, _ =>
        {
            using HardwareLikeStore first = new HardwareLikeStore();
            using HardwareLikeStore second = new HardwareLikeStore();
            ManualClock clock = new ManualClock();
            AccountProfile origin = Create(first);
            DevicePairing onFirst = Pairing(first, clock);
            DevicePairing onSecond = Pairing(second, clock);
            DeviceInvite invite = onFirst.CreateInvite(origin);
            JoinStart.Started started = Join(onSecond, invite);
            JoinRevealing.Revealed revealed = (JoinRevealing.Revealed)onSecond.Reveal(started.Pending, ((CommitmentAcceptance.Challenged)onFirst.AcceptCommitment(origin, started.Commitment)).Challenge);

            first.FailSign = new DeviceKeyError(DeviceKeyErrorCategory.Cancelled, "the owner cancelled");
            string cancelled = Describe(onFirst.AddDeviceAsync(origin, revealed.Reveal, revealed.VerificationCode).GetAwaiter().GetResult());
            first.FailSign = null;
            first.ThrowAt = "sign";
            string threw = Describe(onFirst.AddDeviceAsync(origin, revealed.Reveal, revealed.VerificationCode).GetAwaiter().GetResult());
            first.ThrowAt = null;

            first.SignGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<DeviceAddition> waiting = Task.Run(() => onFirst.AddDeviceAsync(origin, revealed.Reveal, revealed.VerificationCode));
            first.SignWaiting.Task.Wait(TimeSpan.FromSeconds(10));
            int signsWhileOpen = first.Signs;
            // Bounded: a duplicate that got past the hold would wait at the same open prompt.
            Task<DeviceAddition> again = Task.Run(() => onFirst.AddDeviceAsync(origin, revealed.Reveal, revealed.VerificationCode));
            string duplicate = again.Wait(TimeSpan.FromSeconds(5)) ? Describe(again.Result) : "Reached the prompt";
            int signsAfterDuplicate = first.Signs;
            first.SignGate.SetResult(true);
            again.Wait(TimeSpan.FromSeconds(10));
            string approved = Describe(waiting.GetAwaiter().GetResult());
            return new HoldOutcome(cancelled, threw, duplicate, signsAfterDuplicate - signsWhileOpen, approved, first.Reasons.Last());
        })
        .TheTest
        .ShouldPass<HoldOutcome>((because, outcome) =>
        {
            because.ItsTrue($"a cancelled prompt is reported and leaves the invite open ({outcome.Cancelled})", outcome.Cancelled == "DeviceKeyFailed");
            because.ItsTrue($"a store that throws is reported, not thrown, and leaves it open ({outcome.Threw})", outcome.Threw == "DeviceKeyFailed");
            because.ItsTrue($"while the owner's prompt is open, a second answer is refused ({outcome.Duplicate})", outcome.Duplicate.StartsWith("Rejected: That doesn't answer an open invite", StringComparison.Ordinal));
            because.ItsTrue($"without a prompt ({outcome.SignsForDuplicate})", outcome.SignsForDuplicate == 0);
            because.ItsTrue($"and approving the open prompt adds the device ({outcome.Approved})", outcome.Approved == "Added");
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
            DeviceAddition.Added added = Pair(onFirst, onJoining, origin, started);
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
            JoinStart.Started started = (JoinStart.Started)Pairing(second, clock).JoinAsync(invite, DeviceKind.Phone).GetAwaiter().GetResult();
            JoinRequest request = started.Pending.Request;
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
            bool everyBadMessageRefused = !JoinCommitment.TryParse(new JoinCommitment(invite.Nonce, new byte[31]).ToText(), out JoinCommitment? parsed1)
                && !JoinCommitment.TryParse(new JoinCommitment("short", new byte[32]).ToText(), out JoinCommitment? parsed2)
                && !JoinChallenge.TryParse(new JoinChallenge(invite.Nonce, new byte[15]).ToText(), out JoinChallenge? parsed3)
                && !JoinReveal.TryParse(new JoinReveal(request, new byte[15]).ToText(), out JoinReveal? parsed4)
                && !JoinReveal.TryParse(new JoinReveal(request, new byte[16]).ToText().Replace("bam-reveal.1.", "bam-commit.1.", StringComparison.Ordinal), out JoinReveal? parsed5)
                && JoinCommitment.TryParse(started.Commitment.ToText(), out JoinCommitment? parsed6);
            bool requestBack = JoinRequest.TryParse(requestText, out JoinRequest? back) && back is not null && back.SignedPayload().AsSpan().SequenceEqual(request.SignedPayload())
                && back.Signature.AsSpan().SequenceEqual(request.Signature);
            bool tooLong = Throws<ArgumentOutOfRangeException>(() => DeviceInvite.Create(origin, clock.GetUtcNow(), TimeSpan.FromHours(1)));
            bool zero = Throws<ArgumentOutOfRangeException>(() => DeviceInvite.Create(origin, clock.GetUtcNow(), TimeSpan.Zero));
            bool nonceFresh = invite.Nonce != Pairing(first, clock).CreateInvite(origin).Nonce;
            return new CodecOutcome(everyBadInviteRefused, everyBadRequestRefused && everyBadMessageRefused, requestBack, inviteText.Length, tooLong && zero, nonceFresh);
        })
        .TheTest
        .ShouldPass<CodecOutcome>((because, outcome) =>
        {
            because.ItsTrue("malformed, oversized, mislabelled or lower-case-level invites aren't read", outcome.BadInvitesRefused);
            because.ItsTrue("malformed, oversized or mislabelled join requests, commitments, challenges and reveals aren't read", outcome.BadRequestsRefused);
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

    private static JoinStart.Started Join(DevicePairing pairing, DeviceInvite invite)
        => (JoinStart.Started)pairing.JoinAsync(invite, DeviceKind.Tablet).GetAwaiter().GetResult();

    // A sender that runs the protocol honestly for a request of its choosing: commits under the request's nonce, then
    // reveals (optionally under another nonce) with the code computed from the challenge it got.
    private static DeviceAddition Answer(DevicePairing existing, AccountProfile profile, JoinRequest request, string? revealNonce = null)
    {
        JoinRequest revealed = revealNonce is null ? request : request with { Nonce = revealNonce };
        byte[] secret = System.Security.Cryptography.RandomNumberGenerator.GetBytes(JoinCode.RandomBytes);
        CommitmentAcceptance accepted = existing.AcceptCommitment(profile, new JoinCommitment(request.Nonce, JoinCode.Commit(revealed, secret)));
        if (accepted is not CommitmentAcceptance.Challenged challenged)
        {
            return new DeviceAddition.Rejected("commitment: " + ((CommitmentAcceptance.Rejected)accepted).Reason);
        }
        return existing.AddDeviceAsync(profile, new JoinReveal(revealed, secret), JoinCode.For(revealed, secret, challenged.Challenge.Challenge)).GetAwaiter().GetResult();
    }

    private static JoinRequest Resign(HardwareLikeStore store, PendingJoin pending, JoinRequest changed)
        => changed with { Signature = store.SignAsync(pending.DeviceKey, changed.SignedPayload()).GetAwaiter().GetResult().Value!.Der };

    private static string Reason(JoinRevealing revealing) => revealing is JoinRevealing.Rejected rejected ? "Rejected: " + rejected.Reason : revealing.GetType().Name;

    private static DeviceAddition.Added Pair(DevicePairing existing, DevicePairing joining, AccountProfile profile, JoinStart.Started started)
    {
        JoinRevealing.Revealed revealed = (JoinRevealing.Revealed)joining.Reveal(started.Pending, ((CommitmentAcceptance.Challenged)existing.AcceptCommitment(profile, started.Commitment)).Challenge);
        return (DeviceAddition.Added)existing.AddDeviceAsync(profile, revealed.Reveal, revealed.VerificationCode).GetAwaiter().GetResult();
    }

    private static AccountProfile Create(HardwareLikeStore keys)
        => ((AccountCreation.Created)AccountKit.Service(keys, ProcessModes.Dev).CreateAsync(DeviceKind.Phone).GetAwaiter().GetResult()).Profile;

    private static DevicePairing Pairing(HardwareLikeStore keys, TimeProvider clock, ProcessModes level = ProcessModes.Dev)
        => new DevicePairing(keys, new AccountKeyChainAppender(AccountKit.Verifier(level), keys), AccountKit.Verifier(level), new AccountKeyServiceOptions { Level = level }, clock);

    // One file store per secure store, as on a device.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ISecureValueStore, InMemoryAppFileStore> FileStores = new System.Runtime.CompilerServices.ConditionalWeakTable<ISecureValueStore, InMemoryAppFileStore>();

    private static ProfileVault Vault(ISecureValueStore store, HardwareLikeStore keys)
        => new ProfileVault(store, FileStores.GetValue(store, _ => new InMemoryAppFileStore()), keys, AccountKit.Verifier(ProcessModes.Dev), new AccountKeyServiceOptions { Level = ProcessModes.Dev });

    private static string Describe(CommitmentAcceptance acceptance) => acceptance switch
    {
        CommitmentAcceptance.Rejected rejected => "Rejected: " + rejected.Reason,
        _ => acceptance.GetType().Name
    };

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

    private sealed record PairOutcome(bool MessagesRoundTrip, string Before, bool SameAccount, string JoinedLabel, List<string> Names,
        string FirstLoad, string SecondLoad, List<string?> SecondPrompts, string? FirstPrompt, int SecondKeys, int FirstKeys, bool CodeAgrees);

    private sealed record BadRequestOutcome(Dictionary<string, string> Results, int SignsForBad);

    private sealed record OnlookerOutcome(string FirstCommit, string SecondCommit, string AfterCancel, string SwappedReveal, string OwnerAfterSwap, int SignsOnSwap,
        string Reused, string StaleProfile, string Recommit, int SignsOnReuse, List<string> Slips, List<string> Wrong, string FullWidthRight, List<string> ThreeWrong,
        string RightAfterLimit, string NotIssuedHere, string ExpiredCommit, string JoinSkewed, string JoinTooLate, int TooLateKeys, string OtherLevelJoin,
        int TestLevelKeys, string SpacedNonce, string WrongChallenge);

    private sealed record OneChallengeOutcome(string First, bool RepeatSameCode, string Second, string AfterEnd, string OtherInstance);

    private sealed record GapOutcome(string Software, string SameKey, string DamagedChain, int SignsForBad, string AlreadyOn, bool SameChallenge, string WhileApproving,
        string Approved, string StoreCancel, string AfterRethrow);

    private sealed record HoldOutcome(string Cancelled, string Threw, string Duplicate, int SignsForDuplicate, string Approved, string? Prompt);

    private sealed record CleanupOutcome(List<string> Failures, List<int> Held, DeviceKeyErrorCategory? CancelCategory, int CancelledKeys, int HeldWhilePending,
        string OtherChain, string BrokenChain, int HeldAfterCancel, bool KeptOnceJoined);

    private sealed record CodecOutcome(bool BadInvitesRefused, bool BadRequestsRefused, bool RequestRoundTrips, int InviteLength, bool LifetimeBounded, bool NonceFresh);

    private sealed record AuthorityOutcome(List<SecondAuthorityOption> Options, string SkipWarning);
}
