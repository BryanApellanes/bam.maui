using Bam.DependencyInjection;
using System.Net;
using System.Text.Json;
using Bam.Maui.Accounts;
using Bam.Maui.Tests.TestClasses;
using Bam.Protocol.Accounts;
using Bam.Test;

namespace Bam.Maui.Tests.Unit;

/// <summary>The pairing transports, the chain message and the account short name (bam.maui#156, relay device pairing bam.maui#117).</summary>
[UnitTestMenu("PairingTransport Should", Selector = "pts")]
public class PairingTransportShould : UnitTestMenuContainer
{
    private const string Secret = "s3cr3t-link-secret-value";
    private static readonly Uri Server = new Uri("https://dev.whoiam.is/");

    public PairingTransportShould(ServiceRegistry serviceRegistry) : base(serviceRegistry)
    {
    }

    [UnitTest]
    public void GiveTwentyCharactersInFiveGroupsForTheAccountName()
    {
        After.Setup(reg => reg.Set(new FakeAccountEndpoints()))
        .When<FakeAccountEndpoints>("formats a lowercase id, an uppercase id, a short id and one that isn't hex", (endpoints, reg) =>
        {
            string id = "3f9a07c2e1b458d0aa61" + new string('b', 44);
            string lower = AccountShortName.Format(id);
            string upper = AccountShortName.Format(id.ToUpperInvariant());
            bool shortRefused = Throws(() => AccountShortName.Format("3f9a07c2e1b458d0aa6"));
            bool notHexRefused = Throws(() => AccountShortName.Format("3f9a07c2e1b458d0aa6z" + new string('b', 44)));
            return new NameOutcome(lower, upper, shortRefused, notHexRefused);
        })
        .TheTest
        .ShouldPass<NameOutcome>((because, outcome) =>
        {
            because.ItsTrue("five groups of four: " + outcome.Lower, outcome.Lower == "3f9a 07c2 e1b4 58d0 aa61");
            because.ItsTrue("20 hex characters", outcome.Lower.Replace(" ", string.Empty).Length == 20 && outcome.Lower.Split(' ').Length == 5);
            because.ItsTrue("the same name from an uppercase id: " + outcome.Upper, outcome.Upper == outcome.Lower);
            because.ItsTrue("a short id and one that isn't hex are refused", outcome.ShortRefused && outcome.NotHexRefused);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void RoundTripTheChainAndRefuseTextOverItsCap()
    {
        After.Setup(reg => reg.Set(new FakeAccountEndpoints()))
        .When<FakeAccountEndpoints>("writes and reads a chain, one too big for the slot, text over the cap, and bad text", (endpoints, reg) =>
        {
            AccountKeyChain chain = new AccountKeyChain(new[] { new byte[] { 1, 2, 3, 250 }, new byte[] { 9, 8, 7 } });
            string text = ChainMessage.ToText(chain);
            bool read = ChainMessage.TryParse(text, out AccountKeyChain? back);
            AccountKeyChain big = new AccountKeyChain(Enumerable.Range(0, 80).Select(i => new byte[500]).ToList());
            string bigText = ChainMessage.ToText(big);
            bool bigRead = ChainMessage.TryParse(bigText, out AccountKeyChain? bigBack);
            string overCap = ChainMessage.Prefix + new string('A', ChainMessage.MaxTextLength);
            bool overCapRead = ChainMessage.TryParse(overCap, out AccountKeyChain? _);
            bool wrongPrefix = ChainMessage.TryParse("bam-invite.1." + text[ChainMessage.Prefix.Length..], out AccountKeyChain? _);
            bool empty = ChainMessage.TryParse(ChainMessage.Prefix + "eyJFbnZlbG9wZXMiOltdfQ", out AccountKeyChain? _);
            bool junk = ChainMessage.TryParse(ChainMessage.Prefix + "!!!", out AccountKeyChain? _);
            bool nullEnvelope = ChainMessage.TryParse(ChainMessage.Prefix + "eyJFbnZlbG9wZXMiOltudWxsXX0", out AccountKeyChain? _);
            bool same = read && back!.Envelopes.Count == 2 && back.Envelopes[0].SequenceEqual(chain.Envelopes[0]) && back.Envelopes[1].SequenceEqual(chain.Envelopes[1]);
            return new ChainOutcome(text.StartsWith("bam-chain.1.", StringComparison.Ordinal), same, ChainMessage.FitsSlot(text),
                ChainMessage.FitsSlot(bigText), bigRead && bigBack!.Envelopes.Count == 80, overCapRead, wrongPrefix, empty, junk, nullEnvelope);
        })
        .TheTest
        .ShouldPass<ChainOutcome>((because, outcome) =>
        {
            because.ItsTrue("the text has the chain prefix", outcome.Prefixed);
            because.ItsTrue("it reads back to the same envelopes", outcome.SameBack);
            because.ItsTrue("a small chain fits the slot", outcome.SmallFits);
            because.ItsTrue("a large chain doesn't fit the slot, so it goes as text, and still reads", !outcome.BigFits && outcome.BigReads);
            because.ItsTrue("text over the cap is refused", !outcome.OverCapReads);
            because.ItsTrue("another message's prefix, no envelopes, junk and a null envelope are refused",
                !outcome.WrongPrefixReads && !outcome.EmptyReads && !outcome.JunkReads && !outcome.NullEnvelopeReads);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void PollTheNewDevicesReadsAndSendTheSecretOnlyThere()
    {
        After.Setup(reg => reg.Set(new FakeAccountEndpoints()))
        .When<FakeAccountEndpoints>("the new device waits for an invite through two 'not yet' answers, then posts its commitment", (endpoints, reg) =>
        {
            endpoints.Respond(HttpStatusCode.OK, State("Open"));
            endpoints.Respond(HttpStatusCode.OK, State("Open"));
            endpoints.Respond(HttpStatusCode.OK, State("Open", text: "bam-invite.1.abc"));
            endpoints.Respond(HttpStatusCode.OK, State("Open"));
            RelayPairingLink link = RelayPairingLink.ForRequester(Server, "link-1", Secret);
            RelayPairingTransport transport = Transport(endpoints, link);
            PairingReceipt invite = Wait(transport.ReceiveInviteAsync());
            PairingEnd? sent = Wait(transport.SendCommitmentAsync("bam-commit.1.xyz"));
            JsonElement read = Json(endpoints.Requests[0].Body);
            JsonElement post = Json(endpoints.Requests[3].Body);
            return new RequesterOutcome(invite.Text, sent, endpoints.Requests.Count,
                endpoints.Requests[0].Uri, endpoints.Requests[3].Uri,
                endpoints.Requests.All(r => r.Method == "POST" && r.AccountHeader == "bam.maui" && !r.HasOrigin && !r.Uri.Contains(Secret, StringComparison.Ordinal)),
                read.GetProperty("linkId").GetString(), read.GetProperty("secret").GetString(), read.GetProperty("slot").GetString(),
                post.GetProperty("slot").GetString(), post.GetProperty("text").GetString(), post.GetProperty("secret").GetString(),
                link.ToString(), link.HasSecret);
        })
        .TheTest
        .ShouldPass<RequesterOutcome>((because, outcome) =>
        {
            because.ItsTrue("the invite arrives after the 'not yet' answers: " + outcome.InviteText, outcome.InviteText == "bam-invite.1.abc");
            because.ItsTrue("three reads, then one post: " + outcome.Requests, outcome.Requests == 4 && outcome.Sent is null);
            because.ItsTrue("reads go to requester/read: " + outcome.ReadUri, outcome.ReadUri == "https://dev.whoiam.is/account/devices/link/pair/requester/read");
            because.ItsTrue("posts go to requester/post: " + outcome.PostUri, outcome.PostUri == "https://dev.whoiam.is/account/devices/link/pair/requester/post");
            because.ItsTrue("every call is a POST with the account header, no Origin, and nothing in the URL", outcome.AllPostsWithHeader);
            because.ItsTrue("a read carries the link id, the secret and the slot",
                outcome.ReadLinkId == "link-1" && outcome.ReadSecret == Secret && outcome.ReadSlot == "Invite");
            because.ItsTrue("a post carries the slot name, the text and the secret",
                outcome.PostSlot == "Commitment" && outcome.PostText == "bam-commit.1.xyz" && outcome.PostSecret == Secret);
            because.ItsTrue("the link never shows its secret: " + outcome.LinkText,
                outcome.HasSecret && !outcome.LinkText.Contains(Secret, StringComparison.Ordinal) && outcome.LinkText.Contains("link-1", StringComparison.Ordinal));
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void RunTheExistingDevicesSideWithoutTheSecret()
    {
        After.Setup(reg => reg.Set(new FakeAccountEndpoints()))
        .When<FakeAccountEndpoints>("the existing device posts the invite, reads the commitment, posts the challenge, reads the reveal, posts Added and the chain, and waits for Paired", (endpoints, reg) =>
        {
            endpoints.Respond(HttpStatusCode.OK, State("Open"));
            endpoints.Respond(HttpStatusCode.OK, State("Open", text: "bam-commit.1.c"));
            endpoints.Respond(HttpStatusCode.OK, State("Open"));
            endpoints.Respond(HttpStatusCode.OK, State("Open", text: "bam-reveal.1.r"));
            endpoints.Respond(HttpStatusCode.OK, State("Open", added: "2026-12-27T10:00:00Z"));
            endpoints.Respond(HttpStatusCode.OK, State("Open", added: "2026-12-27T10:00:00Z"));
            endpoints.Respond(HttpStatusCode.OK, State("Open", added: "2026-12-27T10:00:00Z"));
            endpoints.Respond(HttpStatusCode.OK, State("Paired", added: "2026-12-27T10:00:00Z"));
            RelayPairingTransport transport = Transport(endpoints, RelayPairingLink.ForApprover(Server, "link-2"));
            PairingEnd? invite = Wait(transport.SendInviteAsync("bam-invite.1.i"));
            PairingReceipt commitment = Wait(transport.ReceiveCommitmentAsync());
            PairingEnd? challenge = Wait(transport.SendChallengeAsync("bam-challenge.1.h"));
            PairingReceipt reveal = Wait(transport.ReceiveRevealAsync());
            PairingEnd? added = Wait(transport.SendAddedAsync());
            PairingEnd? chain = Wait(transport.SendChainAsync(ChainMessage.Prefix + "e30"));
            PairingEnd? paired = Wait(transport.WaitForConfirmAsync());
            List<string> routes = endpoints.Requests.Select(r => Route(r) + ":" + Json(r.Body).GetProperty("slot").GetString()).ToList();
            bool noSecret = endpoints.Requests.All(r => !Json(r.Body).TryGetProperty("secret", out JsonElement _));
            return new ApproverOutcome(invite is null && challenge is null && added is null && chain is null && paired is null,
                commitment.Text, reveal.Text, string.Join(",", routes), noSecret, Json(endpoints.Requests[4].Body).GetProperty("text").GetString(), transport.Ended);
        })
        .TheTest
        .ShouldPass<ApproverOutcome>((because, outcome) =>
        {
            because.ItsTrue("every send went and the pairing ended Paired", outcome.AllSent && outcome.Ended is null);
            because.ItsTrue("the commitment and reveal arrive: " + outcome.Commitment + " " + outcome.Reveal, outcome.Commitment == "bam-commit.1.c" && outcome.Reveal == "bam-reveal.1.r");
            because.ItsTrue("the routes and slots in order: " + outcome.Routes, outcome.Routes ==
                "approver/post:Invite,approver/read:Commitment,approver/post:Challenge,approver/read:Reveal,approver/post:Added,approver/post:Chain,approver/read:Reveal,approver/read:Reveal");
            because.ItsTrue("the existing device never sends a secret", outcome.NoSecret);
            because.ItsTrue("Added carries its fixed text: " + outcome.AddedText, outcome.AddedText == RelayPairingTransport.AddedText);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void ReportAnEndWithItsSideAndWhetherItCameAfterAdded()
    {
        After.Setup(reg => reg.Set(new FakeAccountEndpoints()))
        .When<FakeAccountEndpoints>("the new device reads an approver end before Added, a link end after Added, and ends itself", (endpoints, reg) =>
        {
            endpoints.Respond(HttpStatusCode.OK, State("Ended", reason: "WrongCodes", by: "Approver"));
            RelayPairingTransport wrong = Transport(endpoints, RelayPairingLink.ForRequester(Server, "link-3", Secret));
            PairingReceipt ended = Wait(wrong.ReceiveChallengeAsync());
            int before = endpoints.Requests.Count;
            PairingReceipt again = Wait(wrong.ReceiveChainAsync());
            PairingEnd? sendAfter = Wait(wrong.SendRevealAsync("bam-reveal.1.r"));
            int after = endpoints.Requests.Count;

            endpoints.Respond(HttpStatusCode.OK, State("Ended", reason: "Locked", by: "Link", added: "2026-12-27T10:00:00Z"));
            RelayPairingTransport locked = Transport(endpoints, RelayPairingLink.ForRequester(Server, "link-4", Secret));
            PairingReceipt lockedEnd = Wait(locked.ReceiveChainAsync());

            endpoints.Respond(HttpStatusCode.OK, State("Ended", reason: "NotAdded", by: "Requester", added: "2026-12-27T10:00:00Z"));
            RelayPairingTransport self = Transport(endpoints, RelayPairingLink.ForRequester(Server, "link-5", Secret));
            PairingEnd mine = Wait(self.EndAsync(PairingEndReason.NotAdded));
            JsonElement endBody = Json(endpoints.Last.Body);
            return new EndOutcome(ended.End, again.End, sendAfter, after - before, lockedEnd.End, mine,
                endpoints.Last.Uri, endBody.GetProperty("reason").GetString(), endBody.GetProperty("secret").GetString());
        })
        .TheTest
        .ShouldPass<EndOutcome>((because, outcome) =>
        {
            because.ItsTrue("an approver end before Added: " + outcome.Wrong,
                outcome.Wrong == new PairingEnd(PairingEndReason.WrongCodes, PairingSide.Approver, false, false));
            because.ItsTrue("once ended, reads and posts answer the end without calling the server: " + outcome.CallsAfterEnd,
                outcome.Again == outcome.Wrong && outcome.SendAfter == outcome.Wrong && outcome.CallsAfterEnd == 0);
            because.ItsTrue("a link end after Added says so: " + outcome.Locked,
                outcome.Locked == new PairingEnd(PairingEndReason.Locked, PairingSide.Link, false, true));
            because.ItsTrue("this device's own end is by itself: " + outcome.Mine, outcome.Mine == new PairingEnd(PairingEndReason.NotAdded, PairingSide.Requester, true, true));
            because.ItsTrue("it went to requester/end with the reason and the secret: " + outcome.EndUri,
                outcome.EndUri.EndsWith("/pair/requester/end", StringComparison.Ordinal) && outcome.EndReason == "NotAdded" && outcome.EndSecret == Secret);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void TellNotYetFromARefusalAndKeepWaitingThroughDroppedConnections()
    {
        After.Setup(reg => reg.Set(new FakeAccountEndpoints()))
        .When<FakeAccountEndpoints>("reads through a dropped connection and a rate limit, then meets refusals, a bad answer and a number for a name", (endpoints, reg) =>
        {
            endpoints.Respond(new FakeResponse { Throw = new HttpRequestException("down") });
            endpoints.Respond(HttpStatusCode.TooManyRequests, "{\"error\":\"RateLimited\"}");
            endpoints.Respond(HttpStatusCode.OK, State("Open", text: "bam-challenge.1.h"));
            RelayPairingTransport transport = Transport(endpoints, RelayPairingLink.ForRequester(Server, "link-6", Secret));
            PairingReceipt through = Wait(transport.ReceiveChallengeAsync());
            List<string> messages = new List<string>();

            endpoints.Respond(HttpStatusCode.Conflict, "{\"error\":\"PairingSlotTaken\"}");
            string taken = Code(() => transport.SendRevealAsync("bam-reveal.1.r"), messages);
            endpoints.Respond(HttpStatusCode.NotFound, "{\"error\":\"DeviceLinkCodeInvalid\"}");
            string invalid = Code(() => transport.ReceiveChainAsync(), messages);
            endpoints.Respond(HttpStatusCode.Conflict, "{\"error\":\"PairingDisabled\"}");
            string disabled = Code(() => transport.ReceiveChainAsync(), messages);
            endpoints.Respond(HttpStatusCode.OK, "not json");
            string notJson = Code(() => transport.ReceiveChainAsync(), messages);
            endpoints.Respond(HttpStatusCode.OK, "{\"phase\":\"1\"}");
            string number = Code(() => transport.ReceiveChainAsync(), messages);
            endpoints.Respond(HttpStatusCode.OK, "{\"phase\":\"Ended\",\"endReason\":\"Whatever\",\"endedBy\":\"Approver\"}");
            string unknownReason = Code(() => transport.ReceiveChainAsync(), messages);
            endpoints.Respond(HttpStatusCode.InternalServerError, "<html>");
            string noCode = Code(() => transport.ReceiveChainAsync(), messages);
            bool messagesClean = messages.All(m => !m.Contains(Secret, StringComparison.Ordinal) && !m.Contains("bam-reveal", StringComparison.Ordinal));
            return new RefusalOutcome(through.Text, taken, invalid, disabled, notJson, number, unknownReason, noCode, transport.Ended, messagesClean);
        })
        .TheTest
        .ShouldPass<RefusalOutcome>((because, outcome) =>
        {
            because.ItsTrue("a dropped connection and a rate limit are read again: " + outcome.Through, outcome.Through == "bam-challenge.1.h");
            because.ItsTrue("refusals stop with the server's code: " + outcome.Taken + " " + outcome.Invalid + " " + outcome.Disabled,
                outcome.Taken == "PairingSlotTaken" && outcome.Invalid == "DeviceLinkCodeInvalid" && outcome.Disabled == "PairingDisabled");
            because.ItsTrue("answers it can't read are InvalidResponse: " + outcome.NotJson + " " + outcome.Number + " " + outcome.UnknownReason,
                outcome.NotJson == "InvalidResponse" && outcome.Number == "InvalidResponse" && outcome.UnknownReason == "InvalidResponse");
            because.ItsTrue("a refusal without a code names its status: " + outcome.NoCode, outcome.NoCode == "Http500");
            because.ItsTrue("none of them ended the pairing", outcome.Ended is null);
            because.ItsTrue("no exception message holds the secret or message text", outcome.MessagesClean);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void StopOnCancellationAndCheckTheChainCapBeforeSending()
    {
        After.Setup(reg => reg.Set(new FakeAccountEndpoints()))
        .When<FakeAccountEndpoints>("cancels a wait, posts a chain over the slot's cap, and calls the other side's methods", (endpoints, reg) =>
        {
            for (int i = 0; i < 50; i++)
            {
                endpoints.Respond(HttpStatusCode.OK, State("Open"));
            }
            RelayPairingTransport approver = Transport(endpoints, RelayPairingLink.ForApprover(Server, "link-7"), TimeSpan.FromMilliseconds(20));
            using CancellationTokenSource cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(120));
            bool cancelled = false;
            try
            {
                approver.ReceiveCommitmentAsync(cancel.Token).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
            }
            int beforeChain = endpoints.Requests.Count;
            string tooBig = Code(() => approver.SendChainAsync(ChainMessage.Prefix + new string('A', ChainMessage.MaxLength)), new List<string>());
            int afterChain = endpoints.Requests.Count;
            bool approverAsJoin = Throws(() => approver.ReceiveInviteAsync().GetAwaiter().GetResult());
            RelayPairingTransport requester = Transport(endpoints, RelayPairingLink.ForRequester(Server, "link-8", Secret));
            bool requesterAsInvite = Throws(() => requester.SendInviteAsync("x").GetAwaiter().GetResult());
            bool noSecretRefused = Throws(() => RelayPairingLink.ForRequester(Server, "link-9", " "));
            bool httpRefused = Throws(() => RelayPairingLink.ForApprover(new Uri("http://dev.whoiam.is/"), "link-9"));
            return new CancelOutcome(cancelled, beforeChain > 0 && beforeChain < 50, tooBig, afterChain - beforeChain, approverAsJoin, requesterAsInvite, noSecretRefused, httpRefused);
        })
        .TheTest
        .ShouldPass<CancelOutcome>((because, outcome) =>
        {
            because.ItsTrue("the caller's token stops the wait", outcome.Cancelled && outcome.StoppedPolling);
            because.ItsTrue("a chain over the cap is refused before anything is sent: " + outcome.TooBig, outcome.TooBig == "PairingTooLarge" && outcome.CallsForChain == 0);
            because.ItsTrue("each side's transport refuses the other side's calls", outcome.ApproverAsJoin && outcome.RequesterAsInvite);
            because.ItsTrue("a new device's link needs its secret, and the server an https address", outcome.NoSecretRefused && outcome.HttpRefused);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void ConfirmOnlyAfterAddedAndStopForGoodOnADeniedLink()
    {
        After.Setup(reg => reg.Set(new FakeAccountEndpoints()))
        .When<FakeAccountEndpoints>("confirms after waiting for Added, then confirms on a link denied after Added", (endpoints, reg) =>
        {
            endpoints.Respond(HttpStatusCode.OK, State("Open"));
            endpoints.Respond(HttpStatusCode.OK, State("Open", text: RelayPairingTransport.AddedText, added: "2026-12-27T10:00:00Z"));
            endpoints.Respond(HttpStatusCode.OK, State("Paired", added: "2026-12-27T10:00:00Z"));
            RelayPairingTransport transport = Transport(endpoints, RelayPairingLink.ForRequester(Server, "link-10", Secret));
            PairingEnd? confirmed = Wait(transport.ConfirmAsync());
            List<string> routes = endpoints.Requests.Select(Route).ToList();
            string confirmSlot = Json(endpoints.Requests[2].Body).TryGetProperty("slot", out JsonElement slot) ? slot.GetString() ?? "null" : "none";

            endpoints.Respond(HttpStatusCode.OK, State("Open", text: RelayPairingTransport.AddedText, added: "2026-12-27T10:00:00Z", denied: "2026-12-27T10:01:00Z"));
            endpoints.Respond(HttpStatusCode.Conflict, "{\"error\":\"DeviceLinkDenied\"}");
            RelayPairingTransport denied = Transport(endpoints, RelayPairingLink.ForRequester(Server, "link-11", Secret));
            string deniedCode = Code(() => denied.ConfirmAsync(), new List<string>());
            return new ConfirmOutcome(confirmed, string.Join(",", routes), confirmSlot, deniedCode, denied.Ended);
        })
        .TheTest
        .ShouldPass<ConfirmOutcome>((because, outcome) =>
        {
            because.ItsTrue("confirmed: Paired", outcome.Confirmed is null);
            because.ItsTrue("it waits for Added, then confirms: " + outcome.Routes, outcome.Routes == "requester/read,requester/read,requester/confirm");
            because.ItsTrue("the confirmation names no slot: " + outcome.ConfirmSlot, outcome.ConfirmSlot == "none");
            because.ItsTrue("a denied link refuses with its code, for the caller to stop retrying: " + outcome.DeniedCode, outcome.DeniedCode == "DeviceLinkDenied" && outcome.DeniedEnded is null);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void CarryTextFaceToFaceAndEndWhenThePersonCancels()
    {
        After.Setup(reg => reg.Set(new FakeAccountEndpoints()))
        .When<FakeAccountEndpoints>("a new device shows its commitment, reads the challenge and the chain from the person, then the person cancels", (endpoints, reg) =>
        {
            List<string> shown = new List<string>();
            Queue<string?> typed = new Queue<string?>(new string?[] { "bam-invite.1.i", "bam-challenge.1.h", "bam-chain.1.c", null });
            TextPairingTransport join = new TextPairingTransport(
                (slot, text, token) => { shown.Add(slot + "=" + text); return Task.CompletedTask; },
                (slot, token) => Task.FromResult(typed.Dequeue()),
                PairingSide.Requester);
            PairingReceipt invite = Wait(join.ReceiveInviteAsync());
            PairingEnd? commit = Wait(join.SendCommitmentAsync("bam-commit.1.c"));
            PairingReceipt challenge = Wait(join.ReceiveChallengeAsync());
            PairingEnd? reveal = Wait(join.SendRevealAsync("bam-reveal.1.r"));
            PairingReceipt chain = Wait(join.ReceiveChainAsync());
            PairingEnd? confirm = Wait(join.ConfirmAsync());
            PairingReceipt cancelled = Wait(join.ReceiveChainAsync());
            PairingEnd? afterEnd = Wait(join.SendRevealAsync("again"));

            TextPairingTransport existing = new TextPairingTransport((slot, text, token) => Task.CompletedTask, (slot, token) => Task.FromResult<string?>(null), PairingSide.Approver);
            PairingReceipt noCommitment = Wait(existing.ReceiveCommitmentAsync());
            bool linkSideRefused = Throws(() => new TextPairingTransport((slot, text, token) => Task.CompletedTask, (slot, token) => Task.FromResult<string?>(null), PairingSide.Link));
            return new TextOutcome(string.Join(",", shown), invite.Text, challenge.Text, chain.Text, commit is null && reveal is null && confirm is null,
                cancelled.End, afterEnd, noCommitment.End, linkSideRefused);
        })
        .TheTest
        .ShouldPass<TextOutcome>((because, outcome) =>
        {
            because.ItsTrue("it shows what it sends, by slot: " + outcome.Shown, outcome.Shown == "Commitment=bam-commit.1.c,Reveal=bam-reveal.1.r");
            because.ItsTrue("it gives what the person typed", outcome.Invite == "bam-invite.1.i" && outcome.Challenge == "bam-challenge.1.h" && outcome.Chain == "bam-chain.1.c");
            because.ItsTrue("sends and the confirmation go through", outcome.SendsWent);
            because.ItsTrue("a cancel after the chain ends it by this device, after Added: " + outcome.Cancelled,
                outcome.Cancelled == new PairingEnd(PairingEndReason.Cancelled, PairingSide.Requester, true, true) && outcome.AfterEnd == outcome.Cancelled);
            because.ItsTrue("a cancel before anything was added says so: " + outcome.NoCommitment,
                outcome.NoCommitment == new PairingEnd(PairingEndReason.Cancelled, PairingSide.Approver, true, false));
            because.ItsTrue("a device isn't the link's side", outcome.LinkSideRefused);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void ReadAgainThroughABrokenOrStalledBodyAndAGatewayRestart()
    {
        After.Setup(reg => reg.Set(new FakeAccountEndpoints()))
        .When<FakeAccountEndpoints>("waits through a dropped body, a stalled body, 503, 504 and a bare 429, then meets the same failures on posts and refusals without a usable code", (endpoints, reg) =>
        {
            endpoints.Respond(new FakeResponse { BreakBody = true });
            endpoints.Respond(new FakeResponse { StallBody = true });
            endpoints.Respond(HttpStatusCode.ServiceUnavailable, "<html>down</html>");
            endpoints.Respond(HttpStatusCode.GatewayTimeout, null);
            endpoints.Respond(HttpStatusCode.TooManyRequests, null);
            endpoints.Respond(HttpStatusCode.OK, State("Open", text: "bam-invite.1.i"));
            RelayPairingTransport transport = Transport(endpoints, RelayPairingLink.ForRequester(Server, "link-20", Secret), timeout: TimeSpan.FromMilliseconds(150));
            PairingReceipt invite = Wait(transport.ReceiveInviteAsync());
            int waitCalls = endpoints.Requests.Count;
            List<string> messages = new List<string>();

            endpoints.Respond(new FakeResponse { BreakBody = true });
            string brokenPost = Code(() => transport.SendCommitmentAsync("bam-commit.1.c"), messages);
            endpoints.Respond(new FakeResponse { StallBody = true });
            string stalledPost = Code(() => transport.SendCommitmentAsync("bam-commit.1.c"), messages);
            endpoints.Respond(new FakeResponse { Throw = new TaskCanceledException("the client's own timeout") });
            string clientTimeout = Code(() => transport.SendCommitmentAsync("bam-commit.1.c"), messages);
            endpoints.Respond(HttpStatusCode.BadGateway, null);
            string gatewayPost = Code(() => transport.SendCommitmentAsync("bam-commit.1.c"), messages);
            endpoints.Respond(HttpStatusCode.InternalServerError, null);
            string serverError = Code(() => transport.ReceiveChallengeAsync(), messages);
            endpoints.Respond(HttpStatusCode.Conflict, "{\"error\":\"Bad-Code!\"}");
            string badCode = Code(() => transport.ReceiveChallengeAsync(), messages);
            endpoints.Respond(HttpStatusCode.Forbidden, "{\"error\":\"\\ud800\"}");
            string unreadableCode = Code(() => transport.ReceiveChallengeAsync(), messages);
            bool clean = messages.All(m => !m.Contains(Secret, StringComparison.Ordinal) && !m.Contains("10.0.0.7", StringComparison.Ordinal));
            return new ThroughOutcome(invite.Text, waitCalls, brokenPost, stalledPost, clientTimeout, gatewayPost, serverError, badCode, unreadableCode, transport.Ended, clean);
        })
        .TheTest
        .ShouldPass<ThroughOutcome>((because, outcome) =>
        {
            because.ItsTrue("a wait reads again through each failure and gets the invite: " + outcome.Invite + " after " + outcome.WaitCalls,
                outcome.Invite == "bam-invite.1.i" && outcome.WaitCalls == 6);
            because.ItsTrue("on a post, a dropped body, a stalled body, the client's timeout and a gateway error are Unreachable: "
                + outcome.BrokenPost + " " + outcome.StalledPost + " " + outcome.ClientTimeout + " " + outcome.GatewayPost,
                outcome.BrokenPost == "Unreachable" && outcome.StalledPost == "Unreachable" && outcome.ClientTimeout == "Unreachable" && outcome.GatewayPost == "Unreachable");
            because.ItsTrue("a 500 without a code stops with its status: " + outcome.ServerError, outcome.ServerError == "Http500");
            because.ItsTrue("a code that isn't letters and digits, or isn't valid text, gives way to the status: " + outcome.BadCode + " " + outcome.UnreadableCode,
                outcome.BadCode == "Http409" && outcome.UnreadableCode == "Http403");
            because.ItsTrue("none of them ended the pairing", outcome.Ended is null);
            because.ItsTrue("no message holds the secret or the socket detail", outcome.MessagesClean);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void RefuseTextThatIsntValidAndAnswersOverTheCap()
    {
        After.Setup(reg => reg.Set(new FakeAccountEndpoints()))
        .When<FakeAccountEndpoints>("reads text with a lone surrogate, an answer whose length is over the cap, and one over the cap with no length", (endpoints, reg) =>
        {
            RelayPairingTransport transport = Transport(endpoints, RelayPairingLink.ForRequester(Server, "link-21", Secret), maxBytes: 300);
            endpoints.Respond(HttpStatusCode.OK, "{\"phase\":\"Open\",\"text\":\"\\ud800\"}");
            string surrogate = Code(() => transport.ReceiveInviteAsync(), new List<string>());
            string big = State("Open", text: new string('a', 400));
            endpoints.Respond(HttpStatusCode.OK, big);
            string declared = Code(() => transport.ReceiveInviteAsync(), new List<string>());
            endpoints.Respond(new FakeResponse { Body = big, OmitLength = true });
            string undeclared = Code(() => transport.ReceiveInviteAsync(), new List<string>());
            endpoints.Respond(HttpStatusCode.OK, State("Open", text: new string('a', 100)));
            PairingReceipt small = Wait(transport.ReceiveInviteAsync());
            return new CapOutcome(surrogate, declared, undeclared, small.Text?.Length ?? 0);
        })
        .TheTest
        .ShouldPass<CapOutcome>((because, outcome) =>
        {
            because.ItsTrue("text that isn't valid is InvalidResponse, not a programming error: " + outcome.Surrogate, outcome.Surrogate == "InvalidResponse");
            because.ItsTrue("an answer over the cap is refused, with or without its length: " + outcome.Declared + " " + outcome.Undeclared,
                outcome.Declared == "InvalidResponse" && outcome.Undeclared == "InvalidResponse");
            because.ItsTrue("one under the cap reads", outcome.SmallLength == 100);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void KeepAnEndFinalAndRememberAdded()
    {
        After.Setup(reg => reg.Set(new FakeAccountEndpoints()))
        .When<FakeAccountEndpoints>("reads the chain with Added set, then an approver end without it, confirms after the end, waits after an end, and reads a confirmed pairing", (endpoints, reg) =>
        {
            endpoints.Respond(HttpStatusCode.OK, State("Open", text: "bam-chain.1.c", added: "2026-12-27T10:00:00Z"));
            endpoints.Respond(HttpStatusCode.OK, State("Ended", reason: "Cancelled", by: "Approver"));
            RelayPairingTransport joining = Transport(endpoints, RelayPairingLink.ForRequester(Server, "link-22", Secret));
            PairingReceipt chain = Wait(joining.ReceiveChainAsync());
            PairingEnd? ended = Wait(joining.ConfirmAsync());
            int beforeAgain = endpoints.Requests.Count;
            PairingEnd? again = Wait(joining.ConfirmAsync());
            int confirmCalls = endpoints.Requests.Count - beforeAgain;

            endpoints.Respond(HttpStatusCode.OK, State("Ended", reason: "Cancelled", by: "Requester"));
            RelayPairingTransport adding = Transport(endpoints, RelayPairingLink.ForApprover(Server, "link-23"));
            PairingEnd? inviteEnd = Wait(adding.SendInviteAsync("bam-invite.1.i"));
            int beforeWait = endpoints.Requests.Count;
            PairingEnd? waited = Wait(adding.WaitForConfirmAsync());
            int waitCalls = endpoints.Requests.Count - beforeWait;

            endpoints.Respond(HttpStatusCode.OK, State("Paired", added: "2026-12-27T10:00:00Z"));
            RelayPairingTransport resumed = Transport(endpoints, RelayPairingLink.ForRequester(Server, "link-24", Secret));
            int beforePaired = endpoints.Requests.Count;
            string paired = Code(() => resumed.ReceiveChainAsync(), new List<string>());
            int pairedCalls = endpoints.Requests.Count - beforePaired;
            return new FinalOutcome(chain.Text, ended, again, confirmCalls, inviteEnd, waited, waitCalls, paired, pairedCalls);
        })
        .TheTest
        .ShouldPass<FinalOutcome>((because, outcome) =>
        {
            because.ItsTrue("the chain arrives", outcome.Chain == "bam-chain.1.c");
            because.ItsTrue("an end after an answer showed Added still counts as after Added: " + outcome.Ended,
                outcome.Ended == new PairingEnd(PairingEndReason.Cancelled, PairingSide.Approver, false, true));
            because.ItsTrue("confirming after the end answers the end without a call: " + outcome.ConfirmCalls, outcome.Again == outcome.Ended && outcome.ConfirmCalls == 0);
            because.ItsTrue("waiting for a confirmation after an end answers the end without a call: " + outcome.WaitCalls,
                outcome.InviteEnd is not null && outcome.Waited == outcome.InviteEnd && outcome.WaitCalls == 0);
            because.ItsTrue("a read that finds the pairing confirmed stops at once with its code: " + outcome.Paired + " after " + outcome.PairedCalls,
                outcome.Paired == "PairingAlreadyPaired" && outcome.PairedCalls == 1);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void CheckTheTextTransportsSideAndTheLinksAddress()
    {
        After.Setup(reg => reg.Set(new FakeAccountEndpoints()))
        .When<FakeAccountEndpoints>("calls the other side's methods on a text transport, ends after Added, and makes links with odd addresses", (endpoints, reg) =>
        {
            TextPairingTransport existing = new TextPairingTransport((slot, text, token) => Task.CompletedTask, (slot, token) => Task.FromResult<string?>("x"), PairingSide.Approver);
            bool approverAsJoin = Throws(() => existing.ReceiveInviteAsync().GetAwaiter().GetResult());
            bool approverConfirm = Throws(() => existing.ConfirmAsync().GetAwaiter().GetResult());
            PairingEnd? added = Wait(existing.SendAddedAsync());
            PairingEnd end = Wait(existing.EndAsync(PairingEndReason.TimedOut));
            TextPairingTransport joining = new TextPairingTransport((slot, text, token) => Task.CompletedTask, (slot, token) => Task.FromResult<string?>("x"), PairingSide.Requester);
            bool requesterAsInvite = Throws(() => joining.SendInviteAsync("x").GetAwaiter().GetResult());
            bool requesterAdded = Throws(() => joining.SendAddedAsync().GetAwaiter().GetResult());
            bool fileRefused = Throws(() => RelayPairingLink.ForApprover(new Uri("file:///c:/x"), "link-25"));
            bool loopbackHttp = !Throws(() => RelayPairingLink.ForApprover(new Uri("http://localhost:5000/"), "link-25"));
            return new SideOutcome(approverAsJoin && approverConfirm, added, end, requesterAsInvite && requesterAdded, fileRefused, loopbackHttp);
        })
        .TheTest
        .ShouldPass<SideOutcome>((because, outcome) =>
        {
            because.ItsTrue("the existing device's text transport refuses the new device's calls", outcome.ApproverRefusesJoin);
            because.ItsTrue("Added counts for an end after it: " + outcome.End, outcome.Added is null && outcome.End == new PairingEnd(PairingEndReason.TimedOut, PairingSide.Approver, true, true));
            because.ItsTrue("the new device's text transport refuses the existing device's calls", outcome.RequesterRefusesInvite);
            because.ItsTrue("a file address is refused; http to this machine is allowed for development", outcome.FileRefused && outcome.LoopbackHttp);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void StopAsACancellationWhenTheCallerCancelsMidCall()
    {
        After.Setup(reg => reg.Set(new FakeAccountEndpoints()))
        .When<FakeAccountEndpoints>("cancels a post while its body stalls, and while its body fails on the cancel", (endpoints, reg) =>
        {
            endpoints.Respond(new FakeResponse { StallBody = true });
            endpoints.Respond(new FakeResponse { IoErrorOnCancel = true });
            RelayPairingTransport approver = Transport(endpoints, RelayPairingLink.ForApprover(Server, "link-30"));
            using CancellationTokenSource stalled = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
            string stalledPost = Outcome(() => approver.SendInviteAsync("bam-invite.1.i", stalled.Token));
            using CancellationTokenSource failing = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
            string failingPost = Outcome(() => approver.SendChallengeAsync("bam-challenge.1.c", failing.Token));
            return new MidCallOutcome(stalledPost, failingPost, endpoints.Requests.Count, approver.Ended);
        })
        .TheTest
        .ShouldPass<MidCallOutcome>((because, outcome) =>
        {
            because.ItsTrue("a cancel while the body stalls is a cancellation, not an unreachable server: " + outcome.Stalled, outcome.Stalled == "cancelled");
            because.ItsTrue("a body that fails with an IOException on the cancel is a cancellation too: " + outcome.Failing, outcome.Failing == "cancelled");
            because.ItsTrue("neither is sent again, and the pairing hasn't ended", outcome.Calls == 2 && outcome.Ended is null);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void FinishAConfirmationThatReachedTheServerBeforeTheAppStopped()
    {
        After.Setup(reg => reg.Set(new FakeAccountEndpoints()))
        .When<FakeAccountEndpoints>("confirms on a fresh transport whose first read finds the pairing confirmed", (endpoints, reg) =>
        {
            endpoints.Respond(HttpStatusCode.OK, State("Paired", added: "2026-12-27T10:00:00Z"));
            RelayPairingTransport resumed = Transport(endpoints, RelayPairingLink.ForRequester(Server, "link-31", Secret));
            PairingEnd? confirmed = Wait(resumed.ConfirmAsync());
            return new ResumeOutcome(confirmed, string.Join(",", endpoints.Requests.Select(Route)), resumed.Ended);
        })
        .TheTest
        .ShouldPass<ResumeOutcome>((because, outcome) =>
        {
            because.ItsTrue("an earlier confirmation that landed counts as confirmed", outcome.Confirmed is null && outcome.Ended is null);
            because.ItsTrue("one read, and no second confirmation: " + outcome.Routes, outcome.Routes == "requester/read");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void CountTheAddedAndChainTextAsAddedWhenTheAnswerLeavesTheTimeOut()
    {
        After.Setup(reg => reg.Set(new FakeAccountEndpoints()))
        .When<FakeAccountEndpoints>("reads the chain, reads Added, posts Added and reads the invite, each without addedUtc, then gets an end; and posts Added that loses to an end", (endpoints, reg) =>
        {
            endpoints.Respond(HttpStatusCode.OK, State("Open", text: "bam-chain.1.c"));
            endpoints.Respond(HttpStatusCode.OK, State("Ended", reason: "Cancelled", by: "Approver"));
            RelayPairingTransport chained = Transport(endpoints, RelayPairingLink.ForRequester(Server, "link-32", Secret));
            Wait(chained.ReceiveChainAsync());
            PairingEnd? afterChain = Wait(chained.ConfirmAsync());

            endpoints.Respond(HttpStatusCode.OK, State("Open", text: RelayPairingTransport.AddedText));
            endpoints.Respond(HttpStatusCode.OK, State("Ended", reason: "Cancelled", by: "Approver"));
            RelayPairingTransport confirming = Transport(endpoints, RelayPairingLink.ForRequester(Server, "link-33", Secret));
            PairingEnd? afterAdded = Wait(confirming.ConfirmAsync());

            endpoints.Respond(HttpStatusCode.OK, State("Open"));
            endpoints.Respond(HttpStatusCode.OK, State("Ended", reason: "Cancelled", by: "Approver"));
            RelayPairingTransport adding = Transport(endpoints, RelayPairingLink.ForApprover(Server, "link-34"));
            Wait(adding.SendAddedAsync());
            PairingEnd afterPost = Wait(adding.EndAsync(PairingEndReason.Cancelled));

            endpoints.Respond(HttpStatusCode.OK, State("Open", text: "bam-invite.1.i"));
            endpoints.Respond(HttpStatusCode.OK, State("Ended", reason: "Cancelled", by: "Approver"));
            RelayPairingTransport early = Transport(endpoints, RelayPairingLink.ForRequester(Server, "link-35", Secret));
            Wait(early.ReceiveInviteAsync());
            PairingReceipt beforeAdded = Wait(early.ReceiveChallengeAsync());

            // The new device's person cancels while this device is at its signing prompt: the post is answered with the end.
            endpoints.Respond(HttpStatusCode.OK, State("Ended", reason: "Cancelled", by: "Requester"));
            RelayPairingTransport refused = Transport(endpoints, RelayPairingLink.ForApprover(Server, "link-37"));
            PairingEnd? refusedPost = Wait(refused.SendAddedAsync());
            return new AddedTextOutcome(afterChain, afterAdded, afterPost, beforeAdded.End, refusedPost);
        })
        .TheTest
        .ShouldPass<AddedTextOutcome>((because, outcome) =>
        {
            because.ItsTrue("an end after the chain was read counts as after Added: " + outcome.AfterChain, outcome.AfterChain?.AfterAdded == true);
            because.ItsTrue("an end after the Added text was read counts as after Added: " + outcome.AfterAdded, outcome.AfterAdded?.AfterAdded == true);
            because.ItsTrue("the existing device's end after posting Added counts as after Added: " + outcome.AfterPost, outcome.AfterPost.AfterAdded && outcome.AfterPost.BySelf);
            because.ItsTrue("an end after only the invite doesn't: " + outcome.BeforeAdded, outcome.BeforeAdded is not null && !outcome.BeforeAdded.AfterAdded);
            because.ItsTrue("nor does a post of Added answered with an end, which the server didn't store: " + outcome.RefusedPost,
                outcome.RefusedPost is not null && !outcome.RefusedPost.AfterAdded && !outcome.RefusedPost.BySelf);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void RefuseTimingThatIsntPositiveAndRefusalsThatClaimTheTransportsOwnCodes()
    {
        After.Setup(reg => reg.Set(new FakeAccountEndpoints()))
        .When<FakeAccountEndpoints>("makes transports with zero or negative timing, and gets refusals that name the transport's own codes", (endpoints, reg) =>
        {
            RelayPairingLink link = RelayPairingLink.ForApprover(Server, "link-36");
            bool zeroInterval = Throws(() => new RelayPairingTransport(new HttpClient(endpoints, false), link, new RelayPairingOptions { PollInterval = TimeSpan.Zero }));
            bool zeroTimeout = Throws(() => new RelayPairingTransport(new HttpClient(endpoints, false), link, new RelayPairingOptions { Timeout = TimeSpan.Zero }));
            bool infiniteTimeout = Throws(() => new RelayPairingTransport(new HttpClient(endpoints, false), link, new RelayPairingOptions { Timeout = Timeout.InfiniteTimeSpan }));
            bool zeroSize = Throws(() => new RelayPairingTransport(new HttpClient(endpoints, false), link, new RelayPairingOptions { MaxResponseBytes = 0 }));

            endpoints.Respond(HttpStatusCode.BadRequest, "{\"error\":\"Unreachable\"}");
            endpoints.Respond(HttpStatusCode.Conflict, "{\"error\":\"PairingAlreadyPaired\"}");
            endpoints.Respond(HttpStatusCode.BadRequest, "{\"error\":\"InvalidResponse\"}");
            RelayPairingTransport approver = Transport(endpoints, link);
            List<string> messages = new List<string>();
            string unreachable = Code(() => approver.ReceiveCommitmentAsync(), messages);
            string paired = Code(() => approver.SendInviteAsync("bam-invite.1.i"), messages);
            string invalid = Code(() => approver.SendChallengeAsync("bam-challenge.1.c"), messages);
            return new OwnCodeOutcome(zeroInterval && zeroTimeout && infiniteTimeout && zeroSize, unreachable, paired, invalid, endpoints.Requests.Count);
        })
        .TheTest
        .ShouldPass<OwnCodeOutcome>((because, outcome) =>
        {
            because.ItsTrue("a zero interval, a zero or unbounded timeout and a zero size are refused", outcome.TimingRefused);
            because.ItsTrue("a refusal naming Unreachable stops the wait with its status: " + outcome.Unreachable + " after " + outcome.Calls,
                outcome.Unreachable == "Http400" && outcome.Calls == 3);
            because.ItsTrue("the other own codes go by the status too: " + outcome.Paired + ", " + outcome.Invalid, outcome.Paired == "Http409" && outcome.Invalid == "Http400");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    private static RelayPairingTransport Transport(FakeAccountEndpoints endpoints, RelayPairingLink link, TimeSpan? interval = null, TimeSpan? timeout = null, int? maxBytes = null)
    {
        RelayPairingOptions options = new RelayPairingOptions { PollInterval = interval ?? TimeSpan.FromMilliseconds(1) };
        if (timeout is not null)
        {
            options.Timeout = timeout.Value;
        }
        if (maxBytes is not null)
        {
            options.MaxResponseBytes = maxBytes.Value;
        }
        return new RelayPairingTransport(new HttpClient(endpoints, false), link, options);
    }

    private static string Route(RecordedRequest request)
    {
        return request.Uri[(Server.AbsoluteUri.Length + RelayPairingTransport.RoutePrefix.Length)..];
    }

    private static string State(string phase, string? text = null, string? reason = null, string? by = null, string? added = null, string? denied = null)
    {
        Dictionary<string, string?> state = new Dictionary<string, string?>
        {
            ["phase"] = phase,
            ["endReason"] = reason,
            ["endedBy"] = by,
            ["addedUtc"] = added,
            ["deniedUtc"] = denied,
            ["text"] = text,
        };
        return JsonSerializer.Serialize(state);
    }

    private static JsonElement Json(string? body)
    {
        using JsonDocument document = JsonDocument.Parse(body ?? "{}");
        return document.RootElement.Clone();
    }

    private static string Code(Func<Task> call, List<string> messages)
    {
        try
        {
            call().GetAwaiter().GetResult();
            return "none";
        }
        catch (PairingTransportException refused)
        {
            messages.Add(refused.Message);
            return refused.Code;
        }
    }

    private static string Outcome(Func<Task> call)
    {
        try
        {
            call().GetAwaiter().GetResult();
            return "none";
        }
        catch (PairingTransportException refused)
        {
            return refused.Code;
        }
        catch (OperationCanceledException)
        {
            return "cancelled";
        }
    }

    private static bool Throws(Action call)
    {
        try
        {
            call();
            return false;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return true;
        }
    }

    private static T Wait<T>(Task<T> task)
    {
        return task.GetAwaiter().GetResult();
    }

    private sealed record ThroughOutcome(string? Invite, int WaitCalls, string BrokenPost, string StalledPost, string ClientTimeout, string GatewayPost, string ServerError, string BadCode, string UnreadableCode, PairingEnd? Ended, bool MessagesClean);

    private sealed record CapOutcome(string Surrogate, string Declared, string Undeclared, int SmallLength);

    private sealed record FinalOutcome(string? Chain, PairingEnd? Ended, PairingEnd? Again, int ConfirmCalls, PairingEnd? InviteEnd, PairingEnd? Waited, int WaitCalls, string Paired, int PairedCalls);

    private sealed record SideOutcome(bool ApproverRefusesJoin, PairingEnd? Added, PairingEnd End, bool RequesterRefusesInvite, bool FileRefused, bool LoopbackHttp);

    private sealed record NameOutcome(string Lower, string Upper, bool ShortRefused, bool NotHexRefused);

    private sealed record ChainOutcome(bool Prefixed, bool SameBack, bool SmallFits, bool BigFits, bool BigReads, bool OverCapReads, bool WrongPrefixReads, bool EmptyReads, bool JunkReads, bool NullEnvelopeReads);

    private sealed record RequesterOutcome(string? InviteText, PairingEnd? Sent, int Requests, string ReadUri, string PostUri, bool AllPostsWithHeader,
        string? ReadLinkId, string? ReadSecret, string? ReadSlot, string? PostSlot, string? PostText, string? PostSecret, string LinkText, bool HasSecret);

    private sealed record ApproverOutcome(bool AllSent, string? Commitment, string? Reveal, string Routes, bool NoSecret, string? AddedText, PairingEnd? Ended);

    private sealed record EndOutcome(PairingEnd? Wrong, PairingEnd? Again, PairingEnd? SendAfter, int CallsAfterEnd, PairingEnd? Locked, PairingEnd Mine, string EndUri, string? EndReason, string? EndSecret);

    private sealed record RefusalOutcome(string? Through, string Taken, string Invalid, string Disabled, string NotJson, string Number, string UnknownReason, string NoCode, PairingEnd? Ended, bool MessagesClean);

    private sealed record CancelOutcome(bool Cancelled, bool StoppedPolling, string TooBig, int CallsForChain, bool ApproverAsJoin, bool RequesterAsInvite, bool NoSecretRefused, bool HttpRefused);

    private sealed record ConfirmOutcome(PairingEnd? Confirmed, string Routes, string ConfirmSlot, string DeniedCode, PairingEnd? DeniedEnded);

    private sealed record TextOutcome(string Shown, string? Invite, string? Challenge, string? Chain, bool SendsWent, PairingEnd? Cancelled, PairingEnd? AfterEnd, PairingEnd? NoCommitment, bool LinkSideRefused);

    private sealed record MidCallOutcome(string Stalled, string Failing, int Calls, PairingEnd? Ended);

    private sealed record ResumeOutcome(PairingEnd? Confirmed, string Routes, PairingEnd? Ended);

    private sealed record AddedTextOutcome(PairingEnd? AfterChain, PairingEnd? AfterAdded, PairingEnd AfterPost, PairingEnd? BeforeAdded, PairingEnd? RefusedPost);

    private sealed record OwnCodeOutcome(bool TimingRefused, string Unreachable, string Paired, string Invalid, int Calls);
}
