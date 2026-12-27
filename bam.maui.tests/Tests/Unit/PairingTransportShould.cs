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
            endpoints.Respond(HttpStatusCode.BadGateway, "<html>");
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
            because.ItsTrue("a refusal without a code names its status: " + outcome.NoCode, outcome.NoCode == "Http502");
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

    private static RelayPairingTransport Transport(FakeAccountEndpoints endpoints, RelayPairingLink link, TimeSpan? interval = null)
    {
        return new RelayPairingTransport(new HttpClient(endpoints, false), link, new RelayPairingOptions { PollInterval = interval ?? TimeSpan.FromMilliseconds(1) });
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
}
