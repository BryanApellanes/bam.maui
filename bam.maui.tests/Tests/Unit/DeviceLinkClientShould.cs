using Bam.DependencyInjection;
using System.Net;
using Bam.Maui.Passkeys;
using Bam.Maui.Tests.TestClasses;
using Bam.Test;

namespace Bam.Maui.Tests.Unit;

[UnitTestMenu("DeviceLinkClient Should", Selector = "dlcl")]
public class DeviceLinkClientShould : UnitTestMenuContainer
{
    public DeviceLinkClientShould(ServiceRegistry serviceRegistry) : base(serviceRegistry)
    {
    }

    [UnitTest]
    public void LinkANewDeviceFromRequestToSignedIn()
    {
        After.Setup(reg => reg.Set(new DeviceLinkFixture()))
        .When<DeviceLinkFixture>("requests, waits through two pending claims, then makes a passkey and finishes", (fixture, reg) =>
        {
            fixture.Backend.Claims.Enqueue(() => new DeviceLinkClaim { Approved = false });
            fixture.Backend.Claims.Enqueue(() => new DeviceLinkClaim { Approved = false });
            fixture.Backend.Claims.Enqueue(() => new DeviceLinkClaim { Approved = true, Options = new WebAuthnCreationOptions("{\"challenge\":\"new\"}") });
            DeviceLinkClient client = fixture.Client();
            PasskeyResult<DeviceLinkTicket> ticket = Wait(client.RequestLinkAsync(new DeviceLinkRequest { DeviceName = "Pixel 9", Platform = "Android phone" }));
            PasskeyResult<WebAuthnCreationOptions> options = Wait(client.WaitForApprovalAsync(ticket.Value!));
            PasskeyResult<PasskeySignIn> signedIn = Wait(client.FinishLinkAsync(ticket.Value!, options.Value!, "  Pixel  "));
            return new FlowOutcome(ticket.Succeeded, options.Value?.Json, signedIn.Value?.Handle, fixture.Log.Joined, fixture.Waits.Count, fixture.Backend.FinishedName, fixture.Authenticator.CreatedWithJson);
        })
        .TheTest
        .ShouldPass<FlowOutcome>((because, outcome) =>
        {
            because.ItsTrue("the request succeeds", outcome.Requested);
            because.ItsTrue("the approved claim's options are returned", outcome.OptionsJson == "{\"challenge\":\"new\"}");
            because.ItsTrue("it waited between the pending claims: " + outcome.Waits, outcome.Waits == 2);
            because.ItsTrue("the passkey is made with the approved options", outcome.CreatedWith == "{\"challenge\":\"new\"}");
            because.ItsTrue("the device is signed in", outcome.Handle == "ada");
            because.ItsTrue("the name is trimmed", outcome.FinishedName == "Pixel");
            because.ItsTrue("in order: " + outcome.Calls, outcome.Calls == "link.request,link.claim,link.claim,link.claim,authenticator.create,link.finish");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void ApproveAndDenyFromASignedInDevice()
    {
        After.Setup(reg => reg.Set(new DeviceLinkFixture()))
        .When<DeviceLinkFixture>("previews, approves with a passkey, and denies", (fixture, reg) =>
        {
            DeviceLinkClient client = fixture.Client();
            PasskeyResult<DeviceLinkPreview> preview = Wait(client.PreviewAsync(" abcd-efgh "));
            PasskeyResult approved = Wait(client.ApproveAsync("abcd-efgh", "link-1"));
            PasskeyResult denied = Wait(client.DenyAsync("link-1"));
            return new ApproverOutcome(preview.Value?.DeviceName, approved.Succeeded, denied.Succeeded, fixture.Backend.DeniedLinkId, fixture.Log.Joined, fixture.Authenticator.AssertedWithJson);
        })
        .TheTest
        .ShouldPass<ApproverOutcome>((because, outcome) =>
        {
            because.ItsTrue("the preview names the device", outcome.DeviceName == "Pixel 9");
            because.ItsTrue("approval succeeds", outcome.Approved);
            because.ItsTrue("the passkey answers the server's approval options", outcome.AssertedWith == "{\"challenge\":\"approve\"}");
            because.ItsTrue("denial succeeds for the previewed link", outcome.Denied && outcome.DeniedLinkId == "link-1");
            because.ItsTrue("in order: " + outcome.Calls, outcome.Calls == "link.preview,link.approveBegin,authenticator.assert,link.approveComplete,link.deny");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void ReportWhatTheServerDidWhenTheCallerCancelsAfterTheRequestIsSent()
    {
        After.Setup(reg => reg.Set(new CallLog()))
        .When<CallLog>("cancels while finish, approve and deny are each in flight", (unused, reg) =>
        {
            DeviceLinkFixture finish = new DeviceLinkFixture();
            using CancellationTokenSource finishSource = new CancellationTokenSource();
            finish.Backend.BeforeCall = call => CancelAt(call, "link.finish", finishSource);
            PasskeyResult<PasskeySignIn> finished = Wait(finish.Client().FinishLinkAsync(finish.Backend.Ticket, new WebAuthnCreationOptions("{}"), null, finishSource.Token));

            DeviceLinkFixture approve = new DeviceLinkFixture();
            using CancellationTokenSource approveSource = new CancellationTokenSource();
            approve.Backend.BeforeCall = call => CancelAt(call, "link.approveComplete", approveSource);
            PasskeyResult approved = Wait(approve.Client().ApproveAsync("abcd", "link-1", approveSource.Token));

            DeviceLinkFixture deny = new DeviceLinkFixture();
            using CancellationTokenSource denySource = new CancellationTokenSource();
            deny.Backend.BeforeCall = call => CancelAt(call, "link.deny", denySource);
            PasskeyResult denied = Wait(deny.Client().DenyAsync("link-1", denySource.Token));

            // The server refuses after the caller cancelled: the refusal is reported, not a cancel.
            DeviceLinkFixture refused = new DeviceLinkFixture();
            using CancellationTokenSource refusedSource = new CancellationTokenSource();
            refused.Backend.BeforeCall = call => CancelAt(call, "link.approveComplete", refusedSource);
            refused.Backend.Failures["link.approveComplete"] = new PasskeyException(PasskeyErrorCategory.ServerVerificationFailed, null, null, "DeviceLinkApprovalRefused");
            PasskeyResult refusal = Wait(refused.Client().ApproveAsync("abcd", "link-1", refusedSource.Token));

            // The transport gives up after the caller cancelled: a network failure, not the person cancelling.
            DeviceLinkFixture gaveUp = new DeviceLinkFixture();
            using CancellationTokenSource gaveUpSource = new CancellationTokenSource();
            gaveUp.Backend.BeforeCall = call => CancelAt(call, "link.finish", gaveUpSource);
            gaveUp.Backend.Failures["link.finish"] = new OperationCanceledException();
            PasskeyResult<PasskeySignIn> transport = Wait(gaveUp.Client().FinishLinkAsync(gaveUp.Backend.Ticket, new WebAuthnCreationOptions("{}"), null, gaveUpSource.Token));

            bool sentUncancellable = !finish.Backend.CancellableTokens["link.finish"] && !approve.Backend.CancellableTokens["link.approveComplete"] && !deny.Backend.CancellableTokens["link.deny"];
            return new SentOutcome(finished.Value?.Handle, approved.Succeeded, denied.Succeeded, refusal.Error?.Category, refusal.Error?.BackendCode, transport.Error?.Category, sentUncancellable);
        })
        .TheTest
        .ShouldPass<SentOutcome>((because, outcome) =>
        {
            because.ItsTrue("finish reports the sign-in the server made", outcome.FinishedHandle == "ada");
            because.ItsTrue("approve reports the approval the server made", outcome.Approved);
            because.ItsTrue("deny reports the denial the server made", outcome.Denied);
            because.ItsTrue("a refusal after the cancel is the refusal: " + outcome.RefusalCategory, outcome.RefusalCategory == PasskeyErrorCategory.ServerVerificationFailed && outcome.RefusalCode == "DeviceLinkApprovalRefused");
            because.ItsTrue("the transport giving up is a network failure: " + outcome.TransportCategory, outcome.TransportCategory == PasskeyErrorCategory.NetworkFailure);
            because.ItsTrue("the sent calls get a token nobody can cancel", outcome.SentUncancellable);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void LetTheCallerCancelUntilARequestIsSent()
    {
        After.Setup(reg => reg.Set(new DeviceLinkFixture()))
        .When<DeviceLinkFixture>("cancels during the passkey prompt, during the wait, and before asking", (fixture, reg) =>
        {
            DeviceLinkFixture prompt = new DeviceLinkFixture();
            using CancellationTokenSource promptSource = new CancellationTokenSource();
            prompt.Authenticator.AssertFailure = new OperationCanceledException();
            promptSource.Cancel();
            PasskeyResult approve = Wait(prompt.Client().ApproveAsync("abcd", "link-1", promptSource.Token));

            using CancellationTokenSource waitSource = new CancellationTokenSource();
            fixture.Backend.BeforeCall = call => CancelAt(call, "link.claim", waitSource);
            PasskeyResult<WebAuthnCreationOptions> waited = Wait(fixture.Client().WaitForApprovalAsync(fixture.Backend.Ticket, waitSource.Token));

            DeviceLinkFixture early = new DeviceLinkFixture();
            using CancellationTokenSource earlySource = new CancellationTokenSource();
            earlySource.Cancel();
            PasskeyResult<DeviceLinkTicket> asked = Wait(early.Client().RequestLinkAsync(new DeviceLinkRequest { DeviceName = "Pixel", Platform = "Android" }, earlySource.Token));

            return new CancelOutcome(approve.Error?.Category, prompt.Log.Joined.Contains("link.approveComplete"), waited.Error?.Category, asked.Error?.Category, early.Log.Joined);
        })
        .TheTest
        .ShouldPass<CancelOutcome>((because, outcome) =>
        {
            because.ItsTrue("cancelling before approval is sent is a cancel: " + outcome.ApproveCategory, outcome.ApproveCategory == PasskeyErrorCategory.UserCancelled);
            because.ItsTrue("and nothing was approved", !outcome.ApprovalSent);
            because.ItsTrue("cancelling the wait is a cancel: " + outcome.WaitCategory, outcome.WaitCategory == PasskeyErrorCategory.UserCancelled);
            because.ItsTrue("cancelling before asking is a cancel", outcome.RequestCategory == PasskeyErrorCategory.UserCancelled);
            because.ItsTrue("and the server was never asked: " + outcome.EarlyCalls, outcome.EarlyCalls.Length == 0);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void StopWaitingOnlyWhenTheRequestEnds()
    {
        After.Setup(reg => reg.Set(new CallLog()))
        .When<CallLog>("waits through a dropped connection and a rate limit, then hits a denial, and separately the expiry", (unused, reg) =>
        {
            DeviceLinkFixture denied = new DeviceLinkFixture();
            denied.Backend.Claims.Enqueue(() => throw new PasskeyException(PasskeyErrorCategory.NetworkFailure));
            denied.Backend.Claims.Enqueue(() => throw new PasskeyException(PasskeyErrorCategory.RateLimited, null, null, "RateLimited"));
            denied.Backend.Claims.Enqueue(() => new DeviceLinkClaim { Approved = false });
            denied.Backend.Claims.Enqueue(() => throw new PasskeyException(PasskeyErrorCategory.InvalidOptions, null, null, "DeviceLinkDenied"));
            PasskeyResult<WebAuthnCreationOptions> deniedWait = Wait(denied.Client().WaitForApprovalAsync(denied.Backend.Ticket));

            DeviceLinkFixture expired = new DeviceLinkFixture();
            PasskeyResult<WebAuthnCreationOptions> expiredWait = Wait(expired.Client().WaitForApprovalAsync(expired.Backend.Ticket));
            int expiredClaims = expired.Log.Calls.Count(call => call == "link.claim");

            return new WaitOutcome(deniedWait.Error?.BackendCode, string.Join(",", denied.Waits.Select(wait => (int)wait.TotalSeconds)), expiredWait.Error?.Category, expiredWait.Error?.BackendCode, expiredClaims);
        })
        .TheTest
        .ShouldPass<WaitOutcome>((because, outcome) =>
        {
            because.ItsTrue("a denial ends the wait with its code", outcome.DeniedCode == "DeviceLinkDenied");
            because.ItsTrue("a dropped connection keeps the pace, a rate limit doubles it, and a pending answer restores it: " + outcome.DeniedWaits, outcome.DeniedWaits == "5,10,5");
            because.ItsTrue("the expiry ends a wait nobody approves: " + outcome.ExpiredCategory, outcome.ExpiredCategory == PasskeyErrorCategory.ExpiredChallenge && outcome.ExpiredCode == "DeviceLinkExpired");
            because.ItsTrue("ten minutes at five seconds is 121 claims, the last at the expiry: " + outcome.ExpiredClaims, outcome.ExpiredClaims == 121);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void TakeAnApprovalThatLandsInTheLastInterval()
    {
        After.Setup(reg => reg.Set(new DeviceLinkFixture()))
        .When<DeviceLinkFixture>("waits at 7 s on a 600 s ticket, approved only on the claim at the expiry", (fixture, reg) =>
        {
            DeviceLinkTicket ticket = fixture.Backend.Ticket with { Interval = TimeSpan.FromSeconds(7) };
            for (int pending = 0; pending < 86; pending++)
            {
                fixture.Backend.Claims.Enqueue(() => new DeviceLinkClaim { Approved = false });
            }
            fixture.Backend.Claims.Enqueue(() => new DeviceLinkClaim { Approved = true, Options = new WebAuthnCreationOptions("{\"challenge\":\"late\"}") });
            PasskeyResult<WebAuthnCreationOptions> waited = Wait(fixture.Client().WaitForApprovalAsync(ticket));
            return new LateOutcome(waited.Value?.Json, waited.Error?.BackendCode, (int)fixture.Waits[fixture.Waits.Count - 1].TotalSeconds, fixture.Time.Now == ticket.ExpiresUtc);
        })
        .TheTest
        .ShouldPass<LateOutcome>((because, outcome) =>
        {
            because.ItsTrue("the late approval is taken, not reported expired: " + outcome.Code, outcome.OptionsJson == "{\"challenge\":\"late\"}");
            because.ItsTrue("the last wait is clamped to the time left: " + outcome.LastWait, outcome.LastWait == 5);
            because.ItsTrue("so the final claim goes out at the expiry", outcome.ClaimedAtExpiry);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void KeepOnlyTheAccountSitesOwnHttpsAddressAndBoundTheAnswers()
    {
        After.Setup(reg => reg.Set(new FakeAccountEndpoints()))
        .When<FakeAccountEndpoints>("requests with a same-site https address, a same-site http one, and an interval past the bound", (endpoints, reg) =>
        {
            endpoints.Respond(HttpStatusCode.OK, Opened("https://example.com/account/manage", 5));
            endpoints.Respond(HttpStatusCode.OK, Opened("http://example.com/account/manage", 5));
            endpoints.Respond(HttpStatusCode.OK, Opened("https://example.com/account/manage", 61));
            string atCap = Padded(HttpDeviceLinkBackend.MaxAddressLength);
            endpoints.Respond(HttpStatusCode.OK, Opened(atCap, 5));
            endpoints.Respond(HttpStatusCode.OK, Opened(Padded(HttpDeviceLinkBackend.MaxAddressLength + 1), 5));
            // Over the cap as sent but shorter once parsed (the default port is dropped): still refused as sent.
            endpoints.Respond(HttpStatusCode.OK, Opened("https://example.com:443" + Padded(HttpDeviceLinkBackend.MaxAddressLength - 2)["https://example.com".Length..], 5));
            // Under the cap as sent but longer once parsed (each space becomes %20): refused as it would be shown.
            endpoints.Respond(HttpStatusCode.OK, Opened(Padded(HttpDeviceLinkBackend.MaxAddressLength - 10).Insert("https://example.com/account/manage?c=".Length, new string(' ', 10)), 5));
            endpoints.Respond(HttpStatusCode.OK, Opened("https://login.bank.example:x@example.com/account/manage", 5));
            endpoints.Respond(HttpStatusCode.OK, Opened("https://login.bank.example@example.com/account/manage", 5));
            endpoints.Respond(HttpStatusCode.OK, Opened("https://example.com:8443/account/manage", 5));
            endpoints.Respond(HttpStatusCode.OK, Opened("https://example.com:443/account/manage", 5));
            endpoints.Respond(HttpStatusCode.OK, "{\"linkId\":\"l1\",\"requestedUtc\":\"2026-12-22T00:00:00Z\",\"deviceName\":\"" + new string('d', HttpDeviceLinkBackend.MaxDeviceTextLength) + "\",\"platform\":\"Android\",\"warning\":\"" + new string('w', HttpDeviceLinkBackend.MaxWarningLength) + "\"}");
            endpoints.Respond(HttpStatusCode.OK, "{\"linkId\":\"l1\",\"requestedUtc\":\"2026-12-22T00:00:00Z\",\"deviceName\":\"" + new string('d', HttpDeviceLinkBackend.MaxDeviceTextLength + 1) + "\",\"platform\":\"Android\"}");
            endpoints.Respond(HttpStatusCode.OK, "{\"linkId\":\"l1\",\"requestedUtc\":\"2026-12-22T00:00:00Z\",\"deviceName\":\"Pixel\",\"platform\":\"" + new string('p', HttpDeviceLinkBackend.MaxDeviceTextLength + 1) + "\"}");
            endpoints.Respond(HttpStatusCode.OK, "{\"linkId\":\"l1\",\"requestedUtc\":\"2026-12-22T00:00:00Z\",\"deviceName\":\"Pixel\",\"platform\":\"Android\",\"warning\":\"" + new string('w', HttpDeviceLinkBackend.MaxWarningLength + 1) + "\"}");
            using HttpPasskeyBackend passkeys = HttpPasskeyBackend.Create(PasskeyClientFixture.ValidConfiguration(), null, endpoints);
            HttpDeviceLinkBackend links = new HttpDeviceLinkBackend(passkeys);
            DeviceLinkRequest request = new DeviceLinkRequest { DeviceName = "Pixel", Platform = "Android" };
            DeviceLinkTicket https = links.RequestAsync(request).GetAwaiter().GetResult();
            DeviceLinkTicket http = links.RequestAsync(request).GetAwaiter().GetResult();
            PasskeyException? tooSlow = Thrown(() => links.RequestAsync(request).GetAwaiter().GetResult());
            bool atCapKept = links.RequestAsync(request).GetAwaiter().GetResult().VerificationUri == atCap;
            string? overCap = links.RequestAsync(request).GetAwaiter().GetResult().VerificationUri;
            string? sentLong = links.RequestAsync(request).GetAwaiter().GetResult().VerificationUri;
            string? grewLong = links.RequestAsync(request).GetAwaiter().GetResult().VerificationUri;
            string others = string.Join(",", Enumerable.Range(0, 4).Select(_ => links.RequestAsync(request).GetAwaiter().GetResult().VerificationUri ?? "dropped"));
            string previews = string.Join(",", Enumerable.Range(0, 4).Select(_ => Thrown(() => links.PreviewAsync("ABCD-EFGH").GetAwaiter().GetResult())?.Category.ToString() ?? "kept"));
            return new AddressOutcome(https.VerificationUri, http.VerificationUri, tooSlow?.Category, atCapKept, overCap, sentLong, grewLong, previews, others);
        })
        .TheTest
        .ShouldPass<AddressOutcome>((because, outcome) =>
        {
            because.ItsTrue("the site's own https address is kept: " + outcome.Https, outcome.Https == "https://example.com/account/manage");
            because.ItsTrue("the same site over http is dropped: " + outcome.Http, outcome.Http is null);
            because.ItsTrue("an interval past 60 s is not the contract: " + outcome.OutOfBounds, outcome.OutOfBounds == PasskeyErrorCategory.InvalidServerResponse);
            because.ItsTrue("an address of 2048 characters is kept whole", outcome.AtCapKept);
            because.ItsTrue("one of 2049 is dropped, not laid out: " + outcome.OverCap?.Length, outcome.OverCap is null);
            because.ItsTrue("one over the cap as sent is dropped even if parsing shortens it: " + outcome.SentLong?.Length, outcome.SentLong is null);
            because.ItsTrue("one that parsing lengthens past the cap is dropped: " + outcome.GrewLong?.Length, outcome.GrewLong is null);
            because.ItsTrue("user info or another port is dropped; the site's own port written out is kept: " + outcome.Others,
                outcome.Others == "dropped,dropped,dropped,https://example.com/account/manage");
            because.ItsTrue("a preview at the caps is kept; an over-long device name, platform or warning is a bad answer: " + outcome.Previews, outcome.Previews == "kept,InvalidServerResponse,InvalidServerResponse,InvalidServerResponse");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void CleanWhatThePreviewShowsBeforeApproval()
    {
        After.Setup(reg => reg.Set(new FakeAccountEndpoints()))
        .When<FakeAccountEndpoints>("previews a request whose device name hides a bidi override and whose platform and warning carry control characters", (endpoints, reg) =>
        {
            endpoints.Respond(HttpStatusCode.OK, "{\"linkId\":\"l1\",\"requestedUtc\":\"2026-12-22T00:00:00Z\",\"deviceName\":\"Ada's \\u202Eenohp\\u200B\",\"platform\":\"\\n\\n\",\"warning\":\"New\\r\\ndevice\"}");
            using HttpPasskeyBackend passkeys = HttpPasskeyBackend.Create(PasskeyClientFixture.ValidConfiguration(), null, endpoints);
            HttpDeviceLinkBackend links = new HttpDeviceLinkBackend(passkeys);
            DeviceLinkPreview preview = links.PreviewAsync("ABCD-EFGH").GetAwaiter().GetResult();
            return preview.DeviceName + "|" + (preview.Platform.Length == 0 ? "no platform" : preview.Platform) + "|" + (preview.Warning ?? "null");
        })
        .TheTest
        .ShouldPass<string>((because, shown) =>
        {
            because.ItsTrue("the device name reads as sent without the override, a blank platform is empty, and the warning is one line: " + shown,
                shown == "Ada's enohp|no platform|New device");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void KeepAnAddressOnTheAccountSitesOwnNonDefaultPort()
    {
        After.Setup(reg => reg.Set(new FakeAccountEndpoints()))
        .When<FakeAccountEndpoints>("requests against an account endpoint on :8443, with an address on :8443 and one on the default port", (endpoints, reg) =>
        {
            endpoints.Respond(HttpStatusCode.OK, Opened("https://example.com:8443/account/manage", 5));
            endpoints.Respond(HttpStatusCode.OK, Opened("https://example.com/account/manage", 5));
            PasskeyHttpBackendOptions options = new PasskeyHttpBackendOptions { AccountEndpoint = new Uri("https://example.com:8443/account/") };
            using HttpPasskeyBackend passkeys = HttpPasskeyBackend.Create(PasskeyClientFixture.ValidConfiguration(), options, endpoints);
            HttpDeviceLinkBackend links = new HttpDeviceLinkBackend(passkeys);
            DeviceLinkRequest request = new DeviceLinkRequest { DeviceName = "Pixel", Platform = "Android" };
            string? samePort = links.RequestAsync(request).GetAwaiter().GetResult().VerificationUri;
            string? defaultPort = links.RequestAsync(request).GetAwaiter().GetResult().VerificationUri;
            return new PortOutcome(samePort, defaultPort);
        })
        .TheTest
        .ShouldPass<PortOutcome>((because, outcome) =>
        {
            because.ItsTrue("the account site's own port is kept: " + outcome.SamePort, outcome.SamePort == "https://example.com:8443/account/manage");
            because.ItsTrue("the same host on the default port is another server: " + outcome.DefaultPort, outcome.DefaultPort is null);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void DropAnAddressWhoseHostIsNotAscii()
    {
        After.Setup(reg => reg.Set(new FakeAccountEndpoints()))
        .When<FakeAccountEndpoints>("requests while the server names hosts that aren't ASCII, then the site's own address", (endpoints, reg) =>
        {
            endpoints.Respond(HttpStatusCode.OK, Opened("https://evil.com" + (char)0xFF0F + ".example.com/", 5));
            endpoints.Respond(HttpStatusCode.OK, Opened("https://exam" + (char)0x200D + "ple.com/", 5));
            endpoints.Respond(HttpStatusCode.OK, Opened("https://-" + (char)0x05D0 + (char)0x05D1 + (char)0x05D2 + ".example.com/", 5));
            endpoints.Respond(HttpStatusCode.OK, Opened("https://example.com/account/manage", 5));
            using HttpPasskeyBackend passkeys = HttpPasskeyBackend.Create(PasskeyClientFixture.ValidConfiguration(), null, endpoints);
            HttpDeviceLinkBackend links = new HttpDeviceLinkBackend(passkeys);
            DeviceLinkRequest request = new DeviceLinkRequest { DeviceName = "Pixel", Platform = "Android" };
            List<string> seen = new List<string>();
            for (int index = 0; index < 4; index++)
            {
                DeviceLinkTicket ticket = links.RequestAsync(request).GetAwaiter().GetResult();
                seen.Add(ticket.UserCode + "|" + (ticket.VerificationUri ?? "dropped"));
            }
            return new AsciiOutcome(seen);
        })
        .TheTest
        .ShouldPass<AsciiOutcome>((because, outcome) =>
        {
            because.ItsTrue("a fullwidth solidus host still gives a ticket, without the address: " + outcome.Seen[0], outcome.Seen[0] == "ABCD-EFGH|dropped");
            because.ItsTrue("so does a host with a zero width joiner: " + outcome.Seen[1], outcome.Seen[1] == "ABCD-EFGH|dropped");
            because.ItsTrue("and one with a hyphen-led right-to-left label: " + outcome.Seen[2], outcome.Seen[2] == "ABCD-EFGH|dropped");
            because.ItsTrue("the site's own ASCII address is still kept: " + outcome.Seen[3], outcome.Seen[3] == "ABCD-EFGH|https://example.com/account/manage");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void RefuseACodeThePersonCannotType()
    {
        After.Setup(reg => reg.Set(new FakeAccountEndpoints()))
        .When<FakeAccountEndpoints>("requests while the server sends codes with a bidi control, a look-alike letter, a space, then a plain one", (endpoints, reg) =>
        {
            string[] codes = { "ABCD" + (char)0x202E + "EFGH", (char)0x0410 + "BCD-EFGH", "ABCD EFGH", "ABCD-EFGH" };
            foreach (string code in codes)
            {
                endpoints.Respond(HttpStatusCode.OK, "{\"linkId\":\"l1\",\"linkSecret\":\"s1\",\"userCode\":\"" + code + "\",\"expiresIn\":600,\"interval\":5}");
            }
            using HttpPasskeyBackend passkeys = HttpPasskeyBackend.Create(PasskeyClientFixture.ValidConfiguration(), null, endpoints);
            HttpDeviceLinkBackend links = new HttpDeviceLinkBackend(passkeys);
            DeviceLinkRequest request = new DeviceLinkRequest { DeviceName = "Pixel", Platform = "Android" };
            List<string> seen = new List<string>();
            foreach (string code in codes)
            {
                PasskeyException? refused = Thrown(() => links.RequestAsync(request).GetAwaiter().GetResult());
                seen.Add(refused is null ? "kept" : refused.Category.ToString());
            }
            return new TypeableOutcome(seen);
        })
        .TheTest
        .ShouldPass<TypeableOutcome>((because, outcome) =>
        {
            for (int index = 0; index < 3; index++)
            {
                because.ItsTrue("code " + index + " is a bad answer: " + outcome.Seen[index], outcome.Seen[index] == nameof(PasskeyErrorCategory.InvalidServerResponse));
            }
            because.ItsTrue("a plain code is kept: " + outcome.Seen[3], outcome.Seen[3] == "kept");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void SayLinkingIsOffWhenNothingCanLink()
    {
        After.Setup(reg => reg.Set(new DeviceLinkFixture()))
        .When<DeviceLinkFixture>("calls with no link backend, with management off, and on a device without passkeys", (fixture, reg) =>
        {
            PasskeyResult<DeviceLinkTicket> noBackend = Wait(fixture.Client(withBackend: false).RequestLinkAsync(new DeviceLinkRequest { DeviceName = "Pixel", Platform = "Android" }));

            DeviceLinkFixture managementOff = new DeviceLinkFixture();
            managementOff.Configuration.Features.EnableManagement = false;
            PasskeyResult approveOff = Wait(managementOff.Client().ApproveAsync("abcd", "link-1"));

            DeviceLinkFixture unsupported = new DeviceLinkFixture();
            unsupported.Authenticator.Capabilities = PasskeyCapabilities.Unsupported();
            PasskeyResult<PasskeySignIn> finishUnsupported = Wait(unsupported.Client().FinishLinkAsync(unsupported.Backend.Ticket, new WebAuthnCreationOptions("{}")));

            return new OffOutcome(noBackend.Error?.Category, noBackend.Error?.BackendCode, approveOff.Error?.Category, managementOff.Log.Joined, finishUnsupported.Error?.Category, unsupported.Log.Joined);
        })
        .TheTest
        .ShouldPass<OffOutcome>((because, outcome) =>
        {
            because.ItsTrue("no backend reads as linking off", outcome.NoBackendCategory == PasskeyErrorCategory.FeatureDisabled && outcome.NoBackendCode == "DeviceLinkDisabled");
            because.ItsTrue("management off refuses approval", outcome.ManagementOffCategory == PasskeyErrorCategory.FeatureDisabled);
            because.ItsTrue("without calling anything: " + outcome.ManagementOffCalls, outcome.ManagementOffCalls.Length == 0);
            because.ItsTrue("a device without passkeys can't finish: " + outcome.UnsupportedCategory, outcome.UnsupportedCategory == PasskeyErrorCategory.UnsupportedOperatingSystem);
            because.ItsTrue("and the server isn't told anything: " + outcome.UnsupportedCalls, outcome.UnsupportedCalls.Length == 0);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void SpeakTheLinkRoutesAndShareTheSession()
    {
        After.Setup(reg => reg.Set(new FakeAccountEndpoints()))
        .When<FakeAccountEndpoints>("signs in, then requests, claims pending, approves, and calls a server without linking", (endpoints, reg) =>
        {
            endpoints.Respond(HttpStatusCode.OK, "{\"ceremonyId\":\"c1\",\"options\":{\"challenge\":\"x\"}}");
            endpoints.Respond(HttpStatusCode.OK, "{\"handle\":\"ada\"}", "bam-session=abc; Path=/; Secure; HttpOnly");
            endpoints.Respond(HttpStatusCode.OK, "{\"linkId\":\"l1\",\"linkSecret\":\"s1\",\"userCode\":\"ABCD-EFGH\",\"verificationUri\":\"https://evil.example/account/manage\",\"expiresIn\":600,\"interval\":5}");
            endpoints.Respond(HttpStatusCode.Conflict, "{\"error\":\"DeviceLinkPending\",\"message\":\"Waiting\",\"interval\":5}");
            endpoints.Respond(HttpStatusCode.OK, "{\"linkId\":\"l1\",\"options\":{\"challenge\":\"y\"}}");
            endpoints.Respond(HttpStatusCode.OK, "{\"linkId\":\"l1\",\"outcome\":\"approved\"}");
            endpoints.Respond(HttpStatusCode.NotFound, "{\"error\":\"DeviceLinkCodeInvalid\",\"message\":\"No\"}");
            endpoints.Respond(HttpStatusCode.NotFound, null);

            PasskeyConfiguration configuration = PasskeyClientFixture.ValidConfiguration();
            using HttpPasskeyBackend passkeys = HttpPasskeyBackend.Create(configuration, null, endpoints);
            ManualTime time = new ManualTime(new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.Zero));
            HttpDeviceLinkBackend links = new HttpDeviceLinkBackend(passkeys, time);

            PasskeyAuthenticationChallenge challenge = passkeys.BeginAuthenticationAsync(null).GetAwaiter().GetResult();
            passkeys.CompleteAuthenticationAsync(challenge, new WebAuthnAssertionResponse("{\"id\":\"a\"}")).GetAwaiter().GetResult();
            DeviceLinkTicket ticket = links.RequestAsync(new DeviceLinkRequest { DeviceName = "Pixel 9", Platform = "Android phone" }).GetAwaiter().GetResult();
            DeviceLinkClaim claim = links.ClaimAsync(ticket).GetAwaiter().GetResult();
            DeviceLinkApproval approval = links.BeginApprovalAsync("abcd-efgh").GetAwaiter().GetResult();
            links.CompleteApprovalAsync(approval, new WebAuthnAssertionResponse("{\"id\":\"b\"}")).GetAwaiter().GetResult();
            string? wrongCode = Code(() => links.PreviewAsync("zzzz").GetAwaiter().GetResult());
            PasskeyException? off = Thrown(() => links.PreviewAsync("zzzz").GetAwaiter().GetResult());

            RecordedRequest approveComplete = endpoints.Requests[5];
            return new WireOutcome(
                ticket.UserCode, ticket.ExpiresUtc == time.Now.AddSeconds(600), ticket.VerificationUri, claim.Approved,
                endpoints.Requests[2].Uri, endpoints.Requests[2].Body ?? string.Empty, approveComplete.Uri, approveComplete.Cookie,
                wrongCode, off?.Category, off?.BackendCode);
        })
        .TheTest
        .ShouldPass<WireOutcome>((because, outcome) =>
        {
            because.ItsTrue("the ticket carries the code", outcome.UserCode == "ABCD-EFGH");
            because.ItsTrue("and expires 600 s from now by this device's clock", outcome.ExpiresFromNow);
            because.ItsTrue("a verification address on another site is dropped: " + outcome.VerificationUri, outcome.VerificationUri is null);
            because.ItsTrue("a pending claim is not a refusal", !outcome.Approved);
            because.ItsTrue("the request goes to the link route: " + outcome.RequestUri, outcome.RequestUri == "https://example.com/account/devices/link/request");
            because.ItsTrue("and names the device: " + outcome.RequestBody, outcome.RequestBody.Contains("\"deviceName\":\"Pixel 9\"") && outcome.RequestBody.Contains("\"platform\":\"Android phone\""));
            because.ItsTrue("approval completes on its route: " + outcome.ApproveUri, outcome.ApproveUri == "https://example.com/account/devices/link/approve/complete");
            because.ItsTrue("with the session signing in set: " + outcome.ApproveCookie, outcome.ApproveCookie == "bam-session=abc");
            because.ItsTrue("a wrong code is a wrong code, not linking off: " + outcome.WrongCode, outcome.WrongCode == "DeviceLinkCodeInvalid");
            because.ItsTrue("a bare 404 means the server doesn't link: " + outcome.OffCategory, outcome.OffCategory == PasskeyErrorCategory.FeatureDisabled && outcome.OffCode == "DeviceLinkDisabled");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    private static T Wait<T>(Task<T> task)
    {
        return task.GetAwaiter().GetResult();
    }

    private static void CancelAt(string call, string target, CancellationTokenSource source)
    {
        if (call == target)
        {
            source.Cancel();
        }
    }

    private static PasskeyException? Thrown(Action action)
    {
        try
        {
            action();
            return null;
        }
        catch (PasskeyException exception)
        {
            return exception;
        }
    }

    // A same-site https address exactly this long.
    private static string Padded(int length)
    {
        string start = "https://example.com/account/manage?c=";
        return start + new string('a', length - start.Length);
    }

    private static string Opened(string verificationUri, int interval)
    {
        return "{\"linkId\":\"l1\",\"linkSecret\":\"s1\",\"userCode\":\"ABCD-EFGH\",\"verificationUri\":\"" + verificationUri + "\",\"expiresIn\":600,\"interval\":" + interval + "}";
    }

    private static string? Code(Action action)
    {
        return Thrown(action)?.BackendCode;
    }

    private sealed record FlowOutcome(bool Requested, string? OptionsJson, string? Handle, string Calls, int Waits, string? FinishedName, string? CreatedWith);

    private sealed record ApproverOutcome(string? DeviceName, bool Approved, bool Denied, string? DeniedLinkId, string Calls, string? AssertedWith);

    private sealed record SentOutcome(string? FinishedHandle, bool Approved, bool Denied, PasskeyErrorCategory? RefusalCategory, string? RefusalCode, PasskeyErrorCategory? TransportCategory, bool SentUncancellable);

    private sealed record CancelOutcome(PasskeyErrorCategory? ApproveCategory, bool ApprovalSent, PasskeyErrorCategory? WaitCategory, PasskeyErrorCategory? RequestCategory, string EarlyCalls);

    private sealed record WaitOutcome(string? DeniedCode, string DeniedWaits, PasskeyErrorCategory? ExpiredCategory, string? ExpiredCode, int ExpiredClaims);

    private sealed record OffOutcome(PasskeyErrorCategory? NoBackendCategory, string? NoBackendCode, PasskeyErrorCategory? ManagementOffCategory, string ManagementOffCalls, PasskeyErrorCategory? UnsupportedCategory, string UnsupportedCalls);

    private sealed record LateOutcome(string? OptionsJson, string? Code, int LastWait, bool ClaimedAtExpiry);

    private sealed record PortOutcome(string? SamePort, string? DefaultPort);

    private sealed record AddressOutcome(string? Https, string? Http, PasskeyErrorCategory? OutOfBounds, bool AtCapKept, string? OverCap, string? SentLong, string? GrewLong, string Previews, string Others);

    private sealed record AsciiOutcome(List<string> Seen);

    private sealed record TypeableOutcome(List<string> Seen);

    private sealed record WireOutcome(string UserCode, bool ExpiresFromNow, string? VerificationUri, bool Approved, string RequestUri, string RequestBody, string ApproveUri, string? ApproveCookie, string? WrongCode, PasskeyErrorCategory? OffCategory, string? OffCode);
}
