using Bam.DependencyInjection;
using System.Net;
using Bam.Maui.Passkeys;
using Bam.Maui.Tests.TestClasses;
using Bam.Test;

namespace Bam.Maui.Tests.Unit;

/// <summary>A link's purpose and the approval's pairing flag (bam.maui#155, relay device pairing bam.maui#117).</summary>
[UnitTestMenu("DeviceLinkPurpose Should", Selector = "dlps")]
public class DeviceLinkPurposeShould : UnitTestMenuContainer
{
    public DeviceLinkPurposeShould(ServiceRegistry serviceRegistry) : base(serviceRegistry)
    {
    }

    [UnitTest]
    public void RefuseToPairFromAPreviewThatIsNotPair()
    {
        After.Setup(reg => reg.Set(new DeviceLinkFixture()))
        .When<DeviceLinkFixture>("approves a pairing from an ordinary preview, an ordinary approval from a pairing preview, and with no preview", (fixture, reg) =>
        {
            DeviceLinkClient client = fixture.Client();
            PasskeyResult pairFromPasskey = Wait(client.ApproveAsync("abcd-efgh", Preview(DeviceLinkPurpose.Passkey), true));
            PasskeyResult passkeyFromPair = Wait(client.ApproveAsync("abcd-efgh", Preview(DeviceLinkPurpose.Pair), false));
            PasskeyResult noPreview = Wait(client.ApproveAsync("abcd-efgh", null!, true));
            return new RefusalOutcome(
                pairFromPasskey.Error?.BackendCode, pairFromPasskey.Error?.Category,
                passkeyFromPair.Error?.BackendCode,
                noPreview.Succeeded, noPreview.Error?.Category,
                fixture.Log.Joined);
        })
        .TheTest
        .ShouldPass<RefusalOutcome>((because, outcome) =>
        {
            because.ItsTrue("a pairing approval from an ordinary preview is refused: " + outcome.PairFromPasskeyCode,
                outcome.PairFromPasskeyCode == "DeviceLinkPurposeMismatch" && outcome.PairFromPasskeyCategory == PasskeyErrorCategory.InvalidOptions);
            because.ItsTrue("an ordinary approval from a pairing preview is refused: " + outcome.PasskeyFromPairCode, outcome.PasskeyFromPairCode == "DeviceLinkPurposeMismatch");
            because.ItsTrue("no preview is refused too", !outcome.NoPreviewSucceeded && outcome.NoPreviewCategory == PasskeyErrorCategory.InvalidOptions);
            because.ItsTrue("nothing is sent and no passkey is asked for: '" + outcome.Calls + "'", outcome.Calls.Length == 0);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void PairOnlyFromAPairPreviewAndCarryTheFlagThrough()
    {
        After.Setup(reg => reg.Set(new DeviceLinkFixture()))
        .When<DeviceLinkFixture>("approves a pairing from a pairing preview", (fixture, reg) =>
        {
            PasskeyResult approved = Wait(fixture.Client().ApproveAsync("abcd-efgh", Preview(DeviceLinkPurpose.Pair), true));
            return new FlagOutcome(approved.Succeeded, string.Join(",", fixture.Backend.BeganPairing), fixture.Backend.CompletedPairing, fixture.Log.Joined);
        })
        .TheTest
        .ShouldPass<FlagOutcome>((because, outcome) =>
        {
            because.ItsTrue("the pairing is approved", outcome.Succeeded);
            because.ItsTrue("the approval begins as a pairing: " + outcome.Began, outcome.Began == "True");
            because.ItsTrue("and completes as one", outcome.Completed == true);
            because.ItsTrue("in order: " + outcome.Calls, outcome.Calls == "link.approveBegin,authenticator.assert,link.approveComplete");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void KeepSendingFalseFromTheExistingApprove()
    {
        After.Setup(reg => reg.Set(new DeviceLinkFixture()))
        .When<DeviceLinkFixture>("approves with the existing overload, then with the preview overload for an ordinary link", (fixture, reg) =>
        {
            DeviceLinkClient client = fixture.Client();
            PasskeyResult byId = Wait(client.ApproveAsync("abcd-efgh", "link-1"));
            bool? completedById = fixture.Backend.CompletedPairing;
            PasskeyResult byPreview = Wait(client.ApproveAsync("abcd-efgh", Preview(DeviceLinkPurpose.Passkey), false));
            return new ExistingOutcome(byId.Succeeded, completedById, byPreview.Succeeded, fixture.Backend.CompletedPairing, string.Join(",", fixture.Backend.BeganPairing));
        })
        .TheTest
        .ShouldPass<ExistingOutcome>((because, outcome) =>
        {
            because.ItsTrue("the existing approve still approves", outcome.ByIdSucceeded);
            because.ItsTrue("and sends false at begin and complete: " + outcome.Began, outcome.Began == "False,False" && outcome.CompletedById == false);
            because.ItsTrue("an ordinary preview approves as before", outcome.ByPreviewSucceeded && outcome.CompletedByPreview == false);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void StopWhenTheOpenResponseHasNoPairEcho()
    {
        After.Setup(reg => reg.Set(new DeviceLinkFixture()))
        .When<DeviceLinkFixture>("asks to pair from a server that echoes Passkey, then one that echoes Pair, then asks for an ordinary link and gets Pair", (fixture, reg) =>
        {
            DeviceLinkClient client = fixture.Client();
            PasskeyResult<DeviceLinkTicket> noEcho = Wait(client.RequestLinkAsync(Request(DeviceLinkPurpose.Pair)));
            DeviceLinkPurpose? sent = fixture.Backend.RequestedPurpose;
            bool availableAfter = client.IsAvailable;
            fixture.Backend.Ticket = Ticket(DeviceLinkPurpose.Pair);
            PasskeyResult<DeviceLinkTicket> echoed = Wait(client.RequestLinkAsync(Request(DeviceLinkPurpose.Pair)));
            PasskeyResult<DeviceLinkTicket> wrongWay = Wait(client.RequestLinkAsync(Request(DeviceLinkPurpose.Passkey)));
            return new EchoOutcome(sent, noEcho.Error?.Category, noEcho.Error?.BackendCode, availableAfter, echoed.Succeeded, echoed.Value?.Purpose, wrongWay.Error?.Category);
        })
        .TheTest
        .ShouldPass<EchoOutcome>((because, outcome) =>
        {
            because.ItsTrue("the request asks to pair", outcome.Sent == DeviceLinkPurpose.Pair);
            because.ItsTrue("no Pair echo stops with PairingDisabled: " + outcome.NoEchoCode, outcome.NoEchoCategory == PasskeyErrorCategory.FeatureDisabled && outcome.NoEchoCode == "PairingDisabled");
            because.ItsTrue("device linking itself stays offered", outcome.AvailableAfter);
            because.ItsTrue("a Pair echo goes on with a pairing ticket", outcome.EchoedSucceeded && outcome.EchoedPurpose == DeviceLinkPurpose.Pair);
            because.ItsTrue("a pairing opened for an ordinary request is a bad answer: " + outcome.WrongWayCategory, outcome.WrongWayCategory == PasskeyErrorCategory.InvalidServerResponse);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void RefuseAPairingFromABackendOrClientThatPredatesIt()
    {
        After.Setup(reg => reg.Set(new DeviceLinkFixture()))
        .When<DeviceLinkFixture>("pairs through a backend and a client that implement only the calls from before pairing, then approves ordinarily through both", (fixture, reg) =>
        {
            DeviceLinkClient overOld = new DeviceLinkClient(new PrePairingBackend(fixture.Backend), fixture.Authenticator, fixture.Configuration, new PasskeyErrorNormalizer(fixture.Configuration.Messages));
            PasskeyResult oldBackendPair = Wait(overOld.ApproveAsync("abcd-efgh", Preview(DeviceLinkPurpose.Pair), true));
            string callsAfterPair = fixture.Log.Joined;
            PasskeyResult oldBackendOrdinary = Wait(overOld.ApproveAsync("abcd-efgh", Preview(DeviceLinkPurpose.Passkey), false));
            IDeviceLinkClient oldClient = new PrePairingClient(fixture.Client());
            PasskeyResult oldClientPair = Wait(oldClient.ApproveAsync("abcd-efgh", Preview(DeviceLinkPurpose.Pair), true));
            PasskeyResult oldClientMismatch = Wait(oldClient.ApproveAsync("abcd-efgh", Preview(DeviceLinkPurpose.Passkey), true));
            PasskeyResult oldClientOrdinary = Wait(oldClient.ApproveAsync("abcd-efgh", Preview(DeviceLinkPurpose.Passkey), false));
            return new PredatesOutcome(oldBackendPair.Error?.BackendCode, callsAfterPair, oldBackendOrdinary.Succeeded,
                oldClientPair.Error?.BackendCode, oldClientMismatch.Error?.BackendCode, oldClientOrdinary.Succeeded);
        })
        .TheTest
        .ShouldPass<PredatesOutcome>((because, outcome) =>
        {
            because.ItsTrue("an old backend refuses to pair: " + outcome.OldBackendPairCode, outcome.OldBackendPairCode == "PairingDisabled");
            because.ItsTrue("before any passkey prompt or approval: '" + outcome.CallsAfterPair + "'", !outcome.CallsAfterPair.Contains("authenticator") && !outcome.CallsAfterPair.Contains("approveComplete"));
            because.ItsTrue("and still approves ordinary links", outcome.OldBackendOrdinary);
            because.ItsTrue("an old client refuses to pair: " + outcome.OldClientPairCode, outcome.OldClientPairCode == "PairingDisabled");
            because.ItsTrue("and checks the purpose first: " + outcome.OldClientMismatchCode, outcome.OldClientMismatchCode == "DeviceLinkPurposeMismatch");
            because.ItsTrue("and still approves ordinary links", outcome.OldClientOrdinary);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void RejectAnApprovalWhoseFlagTheBackendChanged()
    {
        After.Setup(reg => reg.Set(new DeviceLinkFixture()))
        .When<DeviceLinkFixture>("pairs through a backend whose approval comes back without the flag", (fixture, reg) =>
        {
            fixture.Backend.AnswerPairing = false;
            PasskeyResult approved = Wait(fixture.Client().ApproveAsync("abcd-efgh", Preview(DeviceLinkPurpose.Pair), true));
            return new ChangedOutcome(approved.Error?.Category, fixture.Log.Joined);
        })
        .TheTest
        .ShouldPass<ChangedOutcome>((because, outcome) =>
        {
            because.ItsTrue("it's a bad answer: " + outcome.Category, outcome.Category == PasskeyErrorCategory.InvalidServerResponse);
            because.ItsTrue("and nothing is asserted or approved: " + outcome.Calls, outcome.Calls == "link.approveBegin");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void RefuseAPairingCodeOnTheApproveScreen()
    {
        After.Setup(reg => reg.Set(new DeviceLinkFixture()))
        .When<DeviceLinkFixture>("checks a pairing code on the ordinary approve screen, then goes Back", (fixture, reg) =>
        {
            fixture.Backend.Preview = Preview(DeviceLinkPurpose.Pair);
            ApproveDeviceViewModel screen = new ApproveDeviceViewModel(new ScriptedPasskeyClient(), fixture.Client(), fixture.Configuration, new FakePasskeyNavigator());
            screen.Code = "abcd-efgh";
            Wait(screen.CheckCodeCommand.ExecuteAsync());
            ScreenShot refused = new ScreenShot(screen.ErrorMessage, screen.ShowsPreview, screen.ApproveCommand.CanExecute(null), screen.TryAgainCommand.CanExecute(null), screen.BackCommand.CanExecute(null));
            Wait(screen.BackCommand.ExecuteAsync());
            ScreenShot back = new ScreenShot(screen.ErrorMessage, screen.ShowsPreview, screen.ApproveCommand.CanExecute(null), screen.TryAgainCommand.CanExecute(null), screen.ShowsForm);
            return new ScreenOutcome(refused, back, fixture.Log.Joined);
        })
        .TheTest
        .ShouldPass<ScreenOutcome>((because, outcome) =>
        {
            because.ItsTrue("the screen says the code is for another kind of request: " + outcome.Refused.Message, outcome.Refused.Message == new PasskeyText().LinkPurposeMismatchMessage);
            because.ItsTrue("the sign-in question never shows, Approve isn't offered, nor Try again; Back is: " + outcome.Refused,
                !outcome.Refused.ShowsPreview && !outcome.Refused.CanApprove && !outcome.Refused.CanTryAgain && outcome.Refused.Last);
            because.ItsTrue("Back returns to the code field, with no preview and no Approve: " + outcome.Back,
                !outcome.Back.ShowsPreview && !outcome.Back.CanApprove && outcome.Back.Last);
            because.ItsTrue("no passkey prompt and no approval: " + outcome.Calls, outcome.Calls == "link.preview");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void RoundTripThePurposeAndTheFlagOnTheWire()
    {
        After.Setup(reg => reg.Set(new FakeAccountEndpoints()))
        .When<FakeAccountEndpoints>("opens an ordinary link and a pairing, reads purposes in several shapes, then approves both ways", (endpoints, reg) =>
        {
            endpoints.Respond(HttpStatusCode.OK, Opened(null));
            endpoints.Respond(HttpStatusCode.OK, Opened("\"Pair\""));
            endpoints.Respond(HttpStatusCode.OK, Opened("\"pair\""));
            endpoints.Respond(HttpStatusCode.OK, Opened("\"Passkey\""));
            endpoints.Respond(HttpStatusCode.OK, Opened("1"));
            endpoints.Respond(HttpStatusCode.OK, Opened("\"Pairing\""));
            endpoints.Respond(HttpStatusCode.OK, Previewed("\"Pair\""));
            endpoints.Respond(HttpStatusCode.OK, Previewed(null));
            endpoints.Respond(HttpStatusCode.OK, "{\"linkId\":\"l1\",\"options\":{\"challenge\":\"y\"}}");
            endpoints.Respond(HttpStatusCode.OK, "{\"linkId\":\"l1\",\"outcome\":\"approved\"}");
            endpoints.Respond(HttpStatusCode.OK, "{\"linkId\":\"l1\",\"options\":{\"challenge\":\"y\"}}");
            endpoints.Respond(HttpStatusCode.OK, "{\"linkId\":\"l1\",\"outcome\":\"approved\"}");
            using HttpPasskeyBackend passkeys = HttpPasskeyBackend.Create(PasskeyClientFixture.ValidConfiguration(), null, endpoints);
            HttpDeviceLinkBackend links = new HttpDeviceLinkBackend(passkeys);
            DeviceLinkTicket ordinary = links.RequestAsync(Request(DeviceLinkPurpose.Passkey)).GetAwaiter().GetResult();
            DeviceLinkTicket pairing = links.RequestAsync(Request(DeviceLinkPurpose.Pair)).GetAwaiter().GetResult();
            string read = string.Join(",", Enumerable.Range(0, 4).Select(_ => links.RequestAsync(Request(DeviceLinkPurpose.Passkey)).GetAwaiter().GetResult().Purpose.ToString()));
            DeviceLinkPreview pairPreview = links.PreviewAsync("ABCD-EFGH").GetAwaiter().GetResult();
            DeviceLinkPreview plainPreview = links.PreviewAsync("ABCD-EFGH").GetAwaiter().GetResult();
            DeviceLinkApproval pairApproval = links.BeginApprovalAsync("abcd-efgh", true).GetAwaiter().GetResult();
            links.CompleteApprovalAsync(pairApproval, new WebAuthnAssertionResponse("{\"id\":\"b\"}")).GetAwaiter().GetResult();
            DeviceLinkApproval plainApproval = links.BeginApprovalAsync("abcd-efgh").GetAwaiter().GetResult();
            links.CompleteApprovalAsync(plainApproval, new WebAuthnAssertionResponse("{\"id\":\"b\"}")).GetAwaiter().GetResult();
            return new WireOutcome(
                endpoints.Requests[0].Body ?? string.Empty, ordinary.Purpose,
                endpoints.Requests[1].Body ?? string.Empty, pairing.Purpose,
                read, pairPreview.Purpose, plainPreview.Purpose,
                endpoints.Requests[8].Body ?? string.Empty, pairApproval.Pairing, endpoints.Requests[9].Body ?? string.Empty,
                endpoints.Requests[10].Body ?? string.Empty, plainApproval.Pairing, endpoints.Requests[11].Body ?? string.Empty);
        })
        .TheTest
        .ShouldPass<WireOutcome>((because, outcome) =>
        {
            because.ItsTrue("an ordinary request names no purpose, as before: " + outcome.OrdinaryBody, !outcome.OrdinaryBody.Contains("purpose"));
            because.ItsTrue("and an answer without one is an ordinary link", outcome.OrdinaryPurpose == DeviceLinkPurpose.Passkey);
            because.ItsTrue("a pairing request says so: " + outcome.PairingBody, outcome.PairingBody.Contains("\"purpose\":\"Pair\""));
            because.ItsTrue("and the Pair echo reads back", outcome.PairingPurpose == DeviceLinkPurpose.Pair);
            because.ItsTrue("only the string Pair, in any case, reads as a pairing: " + outcome.Read, outcome.Read == "Pair,Passkey,Passkey,Passkey");
            because.ItsTrue("a preview carries the purpose, and a missing one is ordinary", outcome.PairPreview == DeviceLinkPurpose.Pair && outcome.PlainPreview == DeviceLinkPurpose.Passkey);
            because.ItsTrue("a pairing approval begins with the flag: " + outcome.PairBeginBody, outcome.PairBeginBody.Contains("\"pairing\":true") && outcome.PairApproval);
            because.ItsTrue("and completes with it: " + outcome.PairCompleteBody, outcome.PairCompleteBody.Contains("\"pairing\":true"));
            because.ItsTrue("the existing begin sends false: " + outcome.PlainBeginBody, outcome.PlainBeginBody.Contains("\"pairing\":false") && !outcome.PlainApproval);
            because.ItsTrue("and so does its complete: " + outcome.PlainCompleteBody, outcome.PlainCompleteBody.Contains("\"pairing\":false"));
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void TakeTheRefusalsWordsFromTheAppsMessages()
    {
        After.Setup(reg => reg.Set(new DeviceLinkFixture()))
        .When<DeviceLinkFixture>("rewords InvalidOptions and FeatureDisabled, then refuses a mismatch through the client, the interface default and a pre-pairing client, and a pairing with no link backend", (fixture, reg) =>
        {
            fixture.Configuration.Messages.InvalidOptions = "reworded invalid";
            fixture.Configuration.Messages.FeatureDisabled = "reworded disabled";
            PasskeyResult client = Wait(fixture.Client().ApproveAsync("abcd-efgh", Preview(DeviceLinkPurpose.Pair), false));
            PasskeyResult noBackend = Wait(fixture.Client(withBackend: false).ApproveAsync("abcd-efgh", Preview(DeviceLinkPurpose.Pair), false));
            IDeviceLinkClient old = new PrePairingClient(fixture.Client());
            PasskeyResult defaultMismatch = Wait(old.ApproveAsync("abcd-efgh", Preview(DeviceLinkPurpose.Passkey), true));
            PasskeyResult defaultPairing = Wait(old.ApproveAsync("abcd-efgh", Preview(DeviceLinkPurpose.Pair), true));
            return new WordsOutcome(client.Error?.Message, client.Error?.BackendCode, noBackend.Error?.BackendCode,
                defaultMismatch.Error?.Message, defaultPairing.Error?.Message);
        })
        .TheTest
        .ShouldPass<WordsOutcome>((because, outcome) =>
        {
            PasskeyMessages defaults = new PasskeyMessages();
            because.ItsTrue("the client's refusal uses the app's own words: " + outcome.ClientMessage, outcome.ClientMessage == "reworded invalid" && outcome.ClientCode == "DeviceLinkPurposeMismatch");
            because.ItsTrue("with no link backend, linking is off comes first: " + outcome.NoBackendCode, outcome.NoBackendCode == "DeviceLinkDisabled");
            because.ItsTrue("the interface default uses the default words, never developer text: " + outcome.DefaultMismatchMessage,
                outcome.DefaultMismatchMessage == defaults.For(PasskeyErrorCategory.InvalidOptions));
            because.ItsTrue("and so does its pairing refusal: " + outcome.DefaultPairingMessage, outcome.DefaultPairingMessage == defaults.For(PasskeyErrorCategory.FeatureDisabled));
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void TreatAServerSaysNoToPairingAsPairingOffNotLinkingOff()
    {
        After.Setup(reg => reg.Set(new FakeAccountEndpoints()))
        .When<FakeAccountEndpoints>("asks to pair from a server whose mailbox is off, through the HTTP backend and the client, and reads the recovery plan on both sides", (endpoints, reg) =>
        {
            endpoints.Respond(HttpStatusCode.Conflict, "{\"error\":\"PairingDisabled\",\"message\":\"Off\"}");
            endpoints.Respond(HttpStatusCode.Conflict, "{\"error\":\"PairingDisabled\",\"message\":\"Off\"}");
            PasskeyConfiguration configuration = PasskeyClientFixture.ValidConfiguration();
            using HttpPasskeyBackend passkeys = HttpPasskeyBackend.Create(configuration, null, endpoints);
            HttpDeviceLinkBackend links = new HttpDeviceLinkBackend(passkeys);
            PasskeyException? thrown = null;
            try
            {
                links.RequestAsync(Request(DeviceLinkPurpose.Pair)).GetAwaiter().GetResult();
            }
            catch (PasskeyException refused)
            {
                thrown = refused;
            }
            DeviceLinkFixture fixture = new DeviceLinkFixture();
            DeviceLinkClient client = new DeviceLinkClient(links, fixture.Authenticator, configuration, new PasskeyErrorNormalizer(configuration.Messages));
            PasskeyResult<DeviceLinkTicket> result = Wait(client.RequestLinkAsync(Request(DeviceLinkPurpose.Pair)));
            PasskeyError error = new PasskeyError(PasskeyErrorCategory.FeatureDisabled, "raw", "PairingDisabled");
            PasskeyRecoveryPlan newDevice = PasskeyRecovery.For(error, PasskeyFlow.LinkDevice, configuration);
            PasskeyRecoveryPlan approving = PasskeyRecovery.For(error, PasskeyFlow.ApproveDevice, configuration);
            return new ServerOffOutcome(thrown?.Category, thrown?.BackendCode, result.Error?.Category, result.Error?.BackendCode, client.IsAvailable,
                newDevice.Title, newDevice.Message, newDevice.Actions.Contains(PasskeyRecoveryAction.TryAgain), approving.Title, approving.Actions.Contains(PasskeyRecoveryAction.TryAgain),
                PasskeyRecovery.EndsDeviceLink("PairingDisabled", PasskeyFlow.LinkDevice));
        })
        .TheTest
        .ShouldPass<ServerOffOutcome>((because, outcome) =>
        {
            PasskeyText text = new PasskeyText();
            because.ItsTrue("the HTTP backend reads it as pairing off: " + outcome.HttpCategory + " " + outcome.HttpCode, outcome.HttpCategory == PasskeyErrorCategory.FeatureDisabled && outcome.HttpCode == "PairingDisabled");
            because.ItsTrue("so does the client: " + outcome.ClientCategory + " " + outcome.ClientCode, outcome.ClientCategory == PasskeyErrorCategory.FeatureDisabled && outcome.ClientCode == "PairingDisabled");
            because.ItsTrue("and device linking stays offered", outcome.StillAvailable);
            because.ItsTrue("the new device is told pairing isn't available: " + outcome.NewDeviceTitle + " / " + outcome.NewDeviceMessage,
                outcome.NewDeviceTitle == text.PairingUnavailableTitle && outcome.NewDeviceMessage == text.PairingUnavailableMessage);
            because.ItsTrue("with no Try again, on either side", !outcome.NewDeviceTryAgain && !outcome.ApprovingTryAgain);
            because.ItsTrue("the approving side gets the same title: " + outcome.ApprovingTitle, outcome.ApprovingTitle == text.PairingUnavailableTitle);
            because.ItsTrue("and it ends the request", outcome.Ends);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    private static T Wait<T>(Task<T> task)
    {
        return task.GetAwaiter().GetResult();
    }

    private static void Wait(Task task)
    {
        task.GetAwaiter().GetResult();
    }

    private static DeviceLinkPreview Preview(DeviceLinkPurpose purpose)
    {
        return new DeviceLinkPreview { LinkId = "link-1", DeviceName = "Pixel 9", Platform = "Android phone", RequestedUtc = new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc), Purpose = purpose };
    }

    private static DeviceLinkRequest Request(DeviceLinkPurpose purpose)
    {
        return new DeviceLinkRequest { DeviceName = "Pixel 9", Platform = "Android phone", Purpose = purpose };
    }

    private static DeviceLinkTicket Ticket(DeviceLinkPurpose purpose)
    {
        return new DeviceLinkTicket
        {
            LinkId = "link-1",
            LinkSecret = "secret-1",
            UserCode = "ABCD-EFGH",
            ExpiresUtc = new DateTimeOffset(2026, 12, 21, 12, 10, 0, TimeSpan.Zero),
            Interval = TimeSpan.FromSeconds(5),
            Purpose = purpose
        };
    }

    private static string Opened(string? purposeJson)
    {
        string purpose = purposeJson is null ? string.Empty : ",\"purpose\":" + purposeJson;
        return "{\"linkId\":\"l1\",\"linkSecret\":\"s1\",\"userCode\":\"ABCD-EFGH\",\"expiresIn\":600,\"interval\":5" + purpose + "}";
    }

    private static string Previewed(string? purposeJson)
    {
        string purpose = purposeJson is null ? string.Empty : ",\"purpose\":" + purposeJson;
        return "{\"linkId\":\"l1\",\"requestedUtc\":\"2026-12-22T00:00:00Z\",\"deviceName\":\"Pixel\",\"platform\":\"Android\"" + purpose + "}";
    }

    /// <summary>A link backend written before pairing: only the original calls, so the interface's defaults apply.</summary>
    private sealed class PrePairingBackend : IDeviceLinkBackend
    {
        private readonly IDeviceLinkBackend _inner;

        public PrePairingBackend(IDeviceLinkBackend inner)
        {
            _inner = inner;
        }

        public Task<DeviceLinkTicket> RequestAsync(DeviceLinkRequest request, CancellationToken cancellationToken = default) => _inner.RequestAsync(request, cancellationToken);
        public Task<DeviceLinkClaim> ClaimAsync(DeviceLinkTicket ticket, CancellationToken cancellationToken = default) => _inner.ClaimAsync(ticket, cancellationToken);
        public Task<PasskeySignIn> FinishAsync(DeviceLinkTicket ticket, WebAuthnRegistrationResponse response, string? name, CancellationToken cancellationToken = default) => _inner.FinishAsync(ticket, response, name, cancellationToken);
        public Task<DeviceLinkPreview> PreviewAsync(string code, CancellationToken cancellationToken = default) => _inner.PreviewAsync(code, cancellationToken);
        public Task<DeviceLinkApproval> BeginApprovalAsync(string code, CancellationToken cancellationToken = default) => _inner.BeginApprovalAsync(code, cancellationToken);
        public Task CompleteApprovalAsync(DeviceLinkApproval approval, WebAuthnAssertionResponse response, CancellationToken cancellationToken = default) => _inner.CompleteApprovalAsync(approval, response, cancellationToken);
        public Task DenyAsync(string linkId, CancellationToken cancellationToken = default) => _inner.DenyAsync(linkId, cancellationToken);
    }

    /// <summary>A link client written before pairing: only the original calls, so the interface's defaults apply.</summary>
    private sealed class PrePairingClient : IDeviceLinkClient
    {
        private readonly IDeviceLinkClient _inner;

        public PrePairingClient(IDeviceLinkClient inner)
        {
            _inner = inner;
        }

        public Task<PasskeyResult<DeviceLinkTicket>> RequestLinkAsync(DeviceLinkRequest request, CancellationToken cancellationToken = default) => _inner.RequestLinkAsync(request, cancellationToken);
        public Task<PasskeyResult<WebAuthnCreationOptions>> WaitForApprovalAsync(DeviceLinkTicket ticket, CancellationToken cancellationToken = default) => _inner.WaitForApprovalAsync(ticket, cancellationToken);
        public Task<PasskeyResult<PasskeySignIn>> FinishLinkAsync(DeviceLinkTicket ticket, WebAuthnCreationOptions options, string? name = null, CancellationToken cancellationToken = default) => _inner.FinishLinkAsync(ticket, options, name, cancellationToken);
        public Task<PasskeyResult<DeviceLinkPreview>> PreviewAsync(string code, CancellationToken cancellationToken = default) => _inner.PreviewAsync(code, cancellationToken);
        public Task<PasskeyResult> ApproveAsync(string code, string linkId, CancellationToken cancellationToken = default) => _inner.ApproveAsync(code, linkId, cancellationToken);
        public Task<PasskeyResult> DenyAsync(string linkId, CancellationToken cancellationToken = default) => _inner.DenyAsync(linkId, cancellationToken);
    }

    private sealed record RefusalOutcome(string? PairFromPasskeyCode, PasskeyErrorCategory? PairFromPasskeyCategory, string? PasskeyFromPairCode, bool NoPreviewSucceeded, PasskeyErrorCategory? NoPreviewCategory, string Calls);

    private sealed record FlagOutcome(bool Succeeded, string Began, bool? Completed, string Calls);

    private sealed record ExistingOutcome(bool ByIdSucceeded, bool? CompletedById, bool ByPreviewSucceeded, bool? CompletedByPreview, string Began);

    private sealed record EchoOutcome(DeviceLinkPurpose? Sent, PasskeyErrorCategory? NoEchoCategory, string? NoEchoCode, bool AvailableAfter, bool EchoedSucceeded, DeviceLinkPurpose? EchoedPurpose, PasskeyErrorCategory? WrongWayCategory);

    private sealed record PredatesOutcome(string? OldBackendPairCode, string CallsAfterPair, bool OldBackendOrdinary, string? OldClientPairCode, string? OldClientMismatchCode, bool OldClientOrdinary);

    private sealed record WordsOutcome(string? ClientMessage, string? ClientCode, string? NoBackendCode, string? DefaultMismatchMessage, string? DefaultPairingMessage);

    private sealed record ServerOffOutcome(PasskeyErrorCategory? HttpCategory, string? HttpCode, PasskeyErrorCategory? ClientCategory, string? ClientCode, bool StillAvailable,
        string NewDeviceTitle, string NewDeviceMessage, bool NewDeviceTryAgain, string ApprovingTitle, bool ApprovingTryAgain, bool Ends);

    private sealed record ChangedOutcome(PasskeyErrorCategory? Category, string Calls);

    private sealed record ScreenShot(string Message, bool ShowsPreview, bool CanApprove, bool CanTryAgain, bool Last);

    private sealed record ScreenOutcome(ScreenShot Refused, ScreenShot Back, string Calls);

    private sealed record WireOutcome(string OrdinaryBody, DeviceLinkPurpose OrdinaryPurpose, string PairingBody, DeviceLinkPurpose PairingPurpose, string Read,
        DeviceLinkPurpose PairPreview, DeviceLinkPurpose PlainPreview, string PairBeginBody, bool PairApproval, string PairCompleteBody,
        string PlainBeginBody, bool PlainApproval, string PlainCompleteBody);
}
