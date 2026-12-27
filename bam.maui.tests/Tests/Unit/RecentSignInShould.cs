using System.Net;
using System.Text.Json;
using Bam.DependencyInjection;
using Bam.Maui.Passkeys;
using Bam.Maui.Tests.TestClasses;
using Bam.Test;

namespace Bam.Maui.Tests.Unit;

/// <summary>
/// A backend that wants a recent passkey sign-in before adding or removing a passkey (bam.useraccounts#193): the
/// refusal, the confirmation, and the screens asking for a passkey once and making the same call again (bam.maui#144).
/// </summary>
[UnitTestMenu("Recent Sign-in Should", Selector = "pkrsi")]
public class RecentSignInShould : UnitTestMenuContainer
{
    private const string Credential = "{\"id\":\"AQID\",\"rawId\":\"AQID\",\"type\":\"public-key\",\"response\":{\"clientDataJSON\":\"e30\"}}";
    private const string SessionCookie = ".Bam.Account=s3ss10n; Path=/; Secure; HttpOnly; SameSite=Lax";
    private const string RenewedCookie = ".Bam.Account=r3n3w3d; Path=/; Secure; HttpOnly; SameSite=Lax";
    private const string ServerOptions = "{\"challenge\":\"YWdhaW4\",\"rpId\":\"example.com\",\"allowCredentials\":[{\"type\":\"public-key\",\"id\":\"AQID\"}],\"userVerification\":\"preferred\"}";

    public RecentSignInShould(ServiceRegistry serviceRegistry) : base(serviceRegistry) { }

    [UnitTest]
    public void ReadTheRefusalAndConfirmOverHttp()
    {
        After.Setup(reg => reg.Set(new FakeAccountEndpoints()))
        .When<FakeAccountEndpoints>("signs in, is refused a removal for want of a recent sign-in, confirms, and removes again", (fake, reg) =>
        {
            fake.Respond(HttpStatusCode.OK, "{\"handle\":\"ada\",\"displayName\":\"Ada\",\"nextUrl\":\"/\"}", SessionCookie)
                .Respond(HttpStatusCode.Forbidden, "{\"error\":\"RecentSignInRequired\",\"message\":\"Sign in again with your passkey to continue.\"}")
                .Respond(HttpStatusCode.OK, "{\"options\":" + ServerOptions + ",\"ceremonyId\":\"reauth-7\"}")
                .Respond(HttpStatusCode.OK, "{\"handle\":\"ada\",\"displayName\":\"Ada\",\"nextUrl\":\"/\"}", RenewedCookie)
                .Respond(HttpStatusCode.OK, "{\"signedOut\":false}");
            using HttpPasskeyBackend backend = HttpPasskeyBackend.Create(PasskeyClientFixture.ValidConfiguration(), null, fake);
            PasskeyAuthenticationChallenge signInChallenge = new PasskeyAuthenticationChallenge { Options = new WebAuthnRequestOptions("{\"challenge\":\"x\"}"), CeremonyId = "ceremony-1" };

            backend.CompleteAuthenticationAsync(signInChallenge, new WebAuthnAssertionResponse(Credential)).GetAwaiter().GetResult();
            PasskeyException? refused = Caught(() => backend.DeletePasskeyAsync("BAUG"));
            PasskeyAuthenticationChallenge again = backend.BeginReauthenticationAsync().GetAwaiter().GetResult();
            backend.CompleteAuthenticationAsync(again, new WebAuthnAssertionResponse(Credential)).GetAwaiter().GetResult();
            PasskeySignOut removed = backend.DeletePasskeyAsync("BAUG").GetAwaiter().GetResult();

            List<RecordedRequest> requests = fake.Requests;
            using JsonDocument completeBody = JsonDocument.Parse(requests[3].Body!);
            using JsonDocument sentOptions = JsonDocument.Parse(again.Options.Json);
            using JsonDocument serverOptions = JsonDocument.Parse(ServerOptions);
            return new HttpOutcome(
                refused?.Category,
                refused?.BackendCode,
                refused?.Message ?? string.Empty,
                requests[2].Method + " " + requests[2].Uri,
                requests[2].Body ?? "no body",
                requests[2].Cookie,
                JsonElement.DeepEquals(sentOptions.RootElement, serverOptions.RootElement),
                again.CeremonyId,
                requests[3].Uri,
                completeBody.RootElement.GetProperty("ceremonyId").GetString(),
                requests[4].Cookie,
                removed.SignedOut);
        })
        .TheTest
        .ShouldPass<HttpOutcome>((because, outcome) =>
        {
            because.ItsTrue("the refusal is its own category: " + outcome.Category, outcome.Category == PasskeyErrorCategory.RecentSignInRequired);
            because.ItsTrue("and keeps the server's code", outcome.Code == "RecentSignInRequired");
            because.ItsTrue("but not the server's text: " + outcome.Message, !outcome.Message.Contains("Sign in again", StringComparison.Ordinal));
            because.ItsTrue("the confirmation starts at reauthentication/begin: " + outcome.Begin, outcome.Begin.StartsWith("POST ", StringComparison.Ordinal) && outcome.Begin.EndsWith("/account/passkey/reauthentication/begin", StringComparison.Ordinal));
            because.ItsTrue("with an empty object: " + outcome.BeginBody, outcome.BeginBody == "{}");
            because.ItsTrue("on the session the refusal kept: " + outcome.BeginCookie, outcome.BeginCookie == ".Bam.Account=s3ss10n");
            because.ItsTrue("the server's options come back as sent", outcome.OptionsAsSent);
            because.ItsTrue("with its ceremony: " + outcome.CeremonyId, outcome.CeremonyId == "reauth-7");
            because.ItsTrue("the assertion goes to assertion/complete: " + outcome.Complete, outcome.Complete.EndsWith("/account/passkey/assertion/complete", StringComparison.Ordinal));
            because.ItsTrue("naming that ceremony: " + outcome.CompleteCeremonyId, outcome.CompleteCeremonyId == "reauth-7");
            because.ItsTrue("and the removal goes again on the renewed session: " + outcome.RetryCookie, outcome.RetryCookie == ".Bam.Account=r3n3w3d");
            because.ItsTrue("which keeps this session", !outcome.SignedOut);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void ConfirmWithTheServersOptionsAsSent()
    {
        After.Setup(reg => reg.Set(new PasskeyClientFixture()))
        .When<PasskeyClientFixture>("confirms a recent sign-in, then with management off, then with the prompt dismissed", (fixture, reg) =>
        {
            PasskeyResult confirmed = fixture.Client().ConfirmRecentSignInAsync().GetAwaiter().GetResult();
            string calls = string.Join(",", fixture.Log.Calls);
            string? asserted = fixture.Authenticator.AssertedWithJson;
            string? completedCeremony = fixture.Backend.CompletedChallenge?.CeremonyId;
            bool completeCancellable = fixture.Backend.CancellableTokens["backend.completeAuthentication"];

            PasskeyClientFixture off = new PasskeyClientFixture();
            off.Configuration.Features.EnableManagement = false;
            PasskeyResult disabled = off.Client().ConfirmRecentSignInAsync().GetAwaiter().GetResult();

            PasskeyClientFixture dismissed = new PasskeyClientFixture();
            dismissed.Authenticator.AssertFailure = new OperationCanceledException();
            PasskeyResult cancelled = dismissed.Client().ConfirmRecentSignInAsync().GetAwaiter().GetResult();
            bool completedAfterCancel = dismissed.Log.Calls.Contains("backend.completeAuthentication");

            return new ConfirmOutcome(confirmed.Succeeded, calls, asserted == fixture.Backend.ReauthenticationOptions, completedCeremony, completeCancellable, disabled.Error?.Category, off.Log.Calls.Count, cancelled.Error?.Category, completedAfterCancel);
        })
        .TheTest
        .ShouldPass<ConfirmOutcome>((because, outcome) =>
        {
            because.ItsTrue("it succeeds", outcome.Succeeded);
            because.ItsTrue("begin, prompt, complete: " + outcome.Calls, outcome.Calls.EndsWith("backend.beginReauthentication,authenticator.assert,backend.completeAuthentication", StringComparison.Ordinal));
            because.ItsTrue("the prompt gets the server's options unchanged", outcome.OptionsUnchanged);
            because.ItsTrue("the assertion answers the confirmation's ceremony: " + outcome.Ceremony, outcome.Ceremony == "reauth-1");
            because.ItsTrue("and once sent, the caller can't cancel it", !outcome.CompleteCancellable);
            because.ItsTrue("management off is disabled: " + outcome.Disabled, outcome.Disabled == PasskeyErrorCategory.FeatureDisabled);
            because.ItsTrue("without calling anything", outcome.DisabledCalls == 0);
            because.ItsTrue("a dismissed prompt is a cancellation: " + outcome.Cancelled, outcome.Cancelled == PasskeyErrorCategory.UserCancelled);
            because.ItsTrue("that sends nothing", !outcome.CompletedAfterCancel);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void AskForAPasskeyOnceThenTryTheSameCallAgain()
    {
        After.Setup(reg => reg.Set(new ScriptedPasskeyClient()))
        .When<ScriptedPasskeyClient>("removes and adds past the limit, is refused twice, dismisses the prompt, and removes within the limit", (client, reg) =>
        {
            PasskeyManagementViewModel screen = Screen(client);
            Wait(screen.LoadAsync());
            string confirmingLine = string.Empty;
            client.WhileConfirming = () => confirmingLine = screen.WorkingText;

            // Past the limit: the removal is refused, a passkey confirms it's them, and the removal goes again.
            client.Calls.Clear();
            client.DeleteResults.Enqueue(Refused<PasskeySignOut>());
            Remove(screen, 1);
            string removed = string.Join(",", client.Calls);
            PasskeyViewState afterRemove = screen.State;

            // Adding the same way.
            client.Calls.Clear();
            client.AddResults.Enqueue(Refused<string>());
            Wait(screen.AddCommand.ExecuteAsync());
            string added = string.Join(",", client.Calls);

            // Refused again after confirming: shown, not asked again.
            client.Calls.Clear();
            client.DeleteResults.Enqueue(Refused<PasskeySignOut>());
            client.DeleteResults.Enqueue(Refused<PasskeySignOut>());
            Remove(screen, 1);
            string twice = string.Join(",", client.Calls);
            RefusedShot shown = new RefusedShot(screen.HasFailed, screen.ErrorMessage, screen.OffersTryAgain);
            Wait(screen.BackCommand.ExecuteAsync());

            // The confirmation's prompt dismissed: a quiet cancellation, and nothing goes again.
            client.Calls.Clear();
            client.ConfirmResult = PasskeyResult.Failure(ScriptedPasskeyClient.Error(PasskeyErrorCategory.UserCancelled));
            client.DeleteResults.Enqueue(Refused<PasskeySignOut>());
            Remove(screen, 1);
            string dismissed = string.Join(",", client.Calls);
            bool quiet = screen.State == PasskeyViewState.Ready && !screen.HasFailed;

            // Within the limit nothing changes.
            client.Calls.Clear();
            client.ConfirmResult = PasskeyResult.Success();
            Remove(screen, 1);
            string within = string.Join(",", client.Calls);

            return new RetryOutcome(removed, afterRemove, confirmingLine, added, twice, shown, dismissed, quiet, within);
        })
        .TheTest
        .ShouldPass<RetryOutcome>((because, outcome) =>
        {
            because.ItsTrue("a refused removal confirms, reloads the list, then removes again: " + outcome.Removed, outcome.Removed == "delete,confirm,list,delete,list");
            because.ItsTrue("and succeeds: " + outcome.AfterRemove, outcome.AfterRemove != PasskeyViewState.Failed);
            because.ItsTrue("the screen says why the prompt is up: " + outcome.ConfirmingLine, outcome.ConfirmingLine == new PasskeyText().ConfirmingRecentSignIn);
            because.ItsTrue("a refused add does the same: " + outcome.Added, outcome.Added == "add,confirm,list,add,list");
            because.ItsTrue("a second refusal asks no more: " + outcome.Twice, outcome.Twice == "delete,confirm,list,delete");
            because.ItsTrue("it's shown: " + outcome.Shown, outcome.Shown.Failed && outcome.Shown.Message == "message for RecentSignInRequired");
            because.ItsTrue("with try again, for the person to choose", outcome.Shown.TryAgain);
            because.ItsTrue("a dismissed confirmation removes nothing more: " + outcome.Dismissed, outcome.Dismissed == "delete,confirm");
            because.ItsTrue("and isn't an error", outcome.Quiet);
            because.ItsTrue("within the limit, no confirmation: " + outcome.Within, outcome.Within == "delete,list");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void NameThePasskeyBeingRemovedToTheConfirmation()
    {
        After.Setup(reg => reg.Set(new FakeAccountEndpoints()))
        .When<FakeAccountEndpoints>("begins a confirmation for a removal over HTTP, is refused as the last passkey, then confirms through the client", (fake, reg) =>
        {
            fake.Respond(HttpStatusCode.OK, "{\"options\":" + ServerOptions + ",\"ceremonyId\":\"reauth-7\"}")
                .Respond(HttpStatusCode.Conflict, "{\"error\":\"LastPasskey\",\"message\":\"That's your only passkey.\"}");
            using HttpPasskeyBackend backend = HttpPasskeyBackend.Create(PasskeyClientFixture.ValidConfiguration(), null, fake);
            backend.BeginReauthenticationAsync("BAUG").GetAwaiter().GetResult();
            PasskeyException? last = Caught(() => backend.BeginReauthenticationAsync("BAUG"));
            string sent = fake.Requests[0].Body ?? "no body";

            PasskeyClientFixture fixture = new PasskeyClientFixture();
            PasskeyResult confirmed = fixture.Client().ConfirmRecentSignInAsync("laptop").GetAwaiter().GetResult();
            string? throughClient = fixture.Backend.ReauthenticationRemoving;
            PasskeyClientFixture plain = new PasskeyClientFixture();
            plain.Client().ConfirmRecentSignInAsync().GetAwaiter().GetResult();
            return new NamedOutcome(sent, last?.BackendCode, confirmed.Succeeded, throughClient, plain.Backend.ReauthenticationRemoving);
        })
        .TheTest
        .ShouldPass<NamedOutcome>((because, outcome) =>
        {
            because.ItsTrue("begin names the passkey being removed: " + outcome.Sent, outcome.Sent == "{\"removingCredentialId\":\"BAUG\"}");
            because.ItsTrue("the last passkey's refusal keeps its code: " + outcome.LastCode, outcome.LastCode == "LastPasskey");
            because.ItsTrue("the client passes the id on: " + outcome.ThroughClient, outcome.Confirmed && outcome.ThroughClient == "laptop");
            because.ItsTrue("and sends none for a confirmation that removes nothing", outcome.Plain is null);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void KeepTheListTrueToTheSessionAfterAConfirmation()
    {
        After.Setup(reg => reg.Set(new ScriptedPasskeyClient()))
        .When<ScriptedPasskeyClient>("removes the laptop past the limit, then adds and dismisses the prompt after a confirmation with the laptop", (client, reg) =>
        {
            PasskeyManagementViewModel screen = Screen(client);
            Wait(screen.LoadAsync());
            client.DeleteResults.Enqueue(Refused<PasskeySignOut>());
            Remove(screen, 1);
            string removing = string.Join(",", client.ConfirmedRemoving);

            // The person confirms with the laptop: the session now uses it, and the add's prompt is dismissed.
            Wait(screen.LoadAsync());
            client.ListResults.Clear();
            client.ListResults.Enqueue(ScriptedPasskeyClient.Listed(Current(ScriptedPasskeyClient.Phone, false), Current(ScriptedPasskeyClient.Laptop, true)));
            client.AddResults.Enqueue(Refused<string>());
            client.AddResults.Enqueue(PasskeyResult<string>.Failure(ScriptedPasskeyClient.Error(PasskeyErrorCategory.UserCancelled)));
            Wait(screen.AddCommand.ExecuteAsync());
            string marked = string.Join(",", screen.Passkeys.Select(passkey => passkey.CredentialId + "=" + passkey.IsCurrent));
            return new MarkerOutcome(removing, marked, string.Join(",", client.ConfirmedRemoving));
        })
        .TheTest
        .ShouldPass<MarkerOutcome>((because, outcome) =>
        {
            because.ItsTrue("the removal's confirmation names the laptop: " + outcome.Removing, outcome.Removing == "laptop");
            because.ItsTrue("an add's names nothing: " + outcome.AllConfirmed, outcome.AllConfirmed == "laptop");
            because.ItsTrue("after the confirmation the list marks the laptop, not the phone: " + outcome.Marked, outcome.Marked == "phone=False,laptop=True");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void AskAgainWithTheWarningWhenTheRemovedPasskeyBecameThisSessions()
    {
        After.Setup(reg => reg.Set(new ScriptedPasskeyClient()))
        .When<ScriptedPasskeyClient>("removes the laptop past the limit against a backend that lets it confirm with the laptop, then the phone as the last passkey", (client, reg) =>
        {
            PasskeyManagementViewModel screen = Screen(client);
            Wait(screen.LoadAsync());
            client.ListResults.Clear();
            client.ListResults.Enqueue(ScriptedPasskeyClient.Listed(Current(ScriptedPasskeyClient.Phone, false), Current(ScriptedPasskeyClient.Laptop, true)));
            client.Calls.Clear();
            client.DeleteResults.Enqueue(Refused<PasskeySignOut>());
            Remove(screen, 1);
            AskedAgain asked = new AskedAgain(string.Join(",", client.Calls), screen.State, screen.HasFailed, screen.PendingRemoval?.CredentialId, screen.RemovalWarning, screen.TryAgainCommand.CanExecute(null));

            Wait(screen.KeepCommand.ExecuteAsync());
            client.Calls.Clear();
            client.ConfirmResult = PasskeyResult.Failure(ScriptedPasskeyClient.Error(PasskeyErrorCategory.InvalidOptions, "LastPasskey"));
            client.DeleteResults.Enqueue(Refused<PasskeySignOut>());
            Remove(screen, 0);
            string lastCalls = string.Join(",", client.Calls);
            string lastMessage = screen.ErrorMessage;
            client.Calls.Clear();
            Wait(screen.BackCommand.ExecuteAsync());
            return new WarnedOutcome(asked, lastCalls, lastMessage, string.Join(",", client.Calls));
        })
        .TheTest
        .ShouldPass<WarnedOutcome>((because, outcome) =>
        {
            because.ItsTrue("the removal isn't made again: " + outcome.Asked.Calls, outcome.Asked.Calls == "delete,confirm,list");
            because.ItsTrue("the screen is ready, not failed: " + outcome.Asked.State, outcome.Asked.State == PasskeyViewState.Ready && !outcome.Asked.Failed);
            because.ItsTrue("and asks about the laptop again: " + outcome.Asked.Pending, outcome.Asked.Pending == "laptop");
            because.ItsTrue("with the warning that it signs out: " + outcome.Asked.Warning, outcome.Asked.Warning == new PasskeyText().RemoveCurrentMessage);
            because.ItsTrue("the last passkey's refusal asks nothing more: " + outcome.LastCalls, outcome.LastCalls == "delete,confirm");
            because.ItsTrue("and says why in the app's words: " + outcome.LastMessage, outcome.LastMessage == new PasskeyText().LastPasskeyMessage);
            because.ItsTrue("the stopped removal isn't kept as try again", !outcome.Asked.TryAgain);
            because.ItsTrue("Back after the last-passkey refusal loads a fresh list: " + outcome.AfterBack, outcome.AfterBack == "list");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void NameThePasskeyOnEveryRemoval()
    {
        After.Setup(reg => reg.Set(new ScriptedPasskeyClient()))
        .When<ScriptedPasskeyClient>("hands the key over, removes without moving, recovers, removes the lost passkey and recovers with none named, each past the limit", (client, reg) =>
        {
            PasskeyCredential tablet = new PasskeyCredential { CredentialId = "tablet", CreatedUtc = new DateTime(2026, 11, 3, 12, 0, 0, DateTimeKind.Utc), IsCurrent = false, IsRegisteredKeySet = false };
            client.ListResults.Enqueue(ScriptedPasskeyClient.Listed(ScriptedPasskeyClient.Phone, ScriptedPasskeyClient.Laptop, tablet));
            PasskeyManagementViewModel screen = new PasskeyManagementViewModel(client, PasskeyClientFixture.ValidConfiguration(), new FakePasskeyNavigator());
            Wait(screen.LoadAsync());
            client.Calls.Clear();

            // The phone holds the account key and is this session's: removing it opens the move panel.
            OpenMovePanel(client, screen);
            screen.SelectedHeir = screen.HeirChoices[0];
            client.HandoverResults.Enqueue(Refused<PasskeySignOut>());
            Wait(screen.MoveAccountKeyCommand.ExecuteAsync());

            // It was already this session's passkey, so confirming with it isn't a change: the removal goes again.
            OpenMovePanel(client, screen);
            client.DeleteResults.Enqueue(Refused<PasskeySignOut>());
            Wait(screen.RemoveWithoutMovingCommand.ExecuteAsync());

            Wait(screen.Passkeys[0].LostCommand.ExecuteAsync());
            screen.SelectedHeir = screen.HeirChoices[0];
            client.RecoveryResults.Enqueue(Refused<PasskeyRecoveryStarted>());
            Wait(screen.StartRecoveryCommand.ExecuteAsync());

            Wait(screen.Passkeys[0].LostCommand.ExecuteAsync());
            client.DeleteResults.Enqueue(Refused<PasskeySignOut>());
            Wait(screen.RemoveLostWithoutMovingCommand.ExecuteAsync());

            client.KeySetRecoverable = true;
            Wait(screen.LoadAsync());
            Wait(screen.OpenRecoveryCommand.ExecuteAsync());
            screen.SelectedHeir = screen.HeirChoices[0];
            client.RecoveryResults.Enqueue(Refused<PasskeyRecoveryStarted>());
            Wait(screen.StartRecoveryCommand.ExecuteAsync());
            return new EveryRemovalOutcome(string.Join(",", client.ConfirmedRemoving), string.Join(",", client.Calls.Where(call => call != "list")));
        })
        .TheTest
        .ShouldPass<EveryRemovalOutcome>((because, outcome) =>
        {
            because.ItsTrue("the handover, both removals without moving and the recovery with a lost passkey each name it, and a recovery with none names nothing: " + outcome.Named,
                outcome.Named == "phone,phone,phone,phone");
            because.ItsTrue("each call goes again after its confirmation: " + outcome.Calls,
                outcome.Calls == "delete,handover,confirm,handover,delete,deleteKeepingKeySet,confirm,deleteKeepingKeySet,recover,confirm,recover,deleteKeepingKeySet,confirm,deleteKeepingKeySet,recover,confirm,recover");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void MakeNoRemovalAgainWhenTheListCantBeFetched()
    {
        After.Setup(reg => reg.Set(new ScriptedPasskeyClient()))
        .When<ScriptedPasskeyClient>("removes the laptop past the limit, confirms, and can't fetch the list, then tries again", (client, reg) =>
        {
            PasskeyManagementViewModel screen = Screen(client);
            Wait(screen.LoadAsync());
            client.ListResults.Clear();
            client.ListResults.Enqueue(PasskeyResult<IReadOnlyList<PasskeyCredential>>.Failure(ScriptedPasskeyClient.Error(PasskeyErrorCategory.NetworkFailure)));
            client.Calls.Clear();
            client.DeleteResults.Enqueue(Refused<PasskeySignOut>());
            Remove(screen, 1);
            string calls = string.Join(",", client.Calls);
            bool failed = screen.HasFailed;
            client.ListResults.Clear();
            client.ListResults.Enqueue(ScriptedPasskeyClient.Listed(ScriptedPasskeyClient.Phone, ScriptedPasskeyClient.Laptop));
            client.Calls.Clear();
            Wait(screen.TryAgainCommand.ExecuteAsync());
            return new UnknownOutcome(calls, failed, string.Join(",", client.Calls));
        })
        .TheTest
        .ShouldPass<UnknownOutcome>((because, outcome) =>
        {
            because.ItsTrue("the removal isn't made again: " + outcome.Calls, outcome.Calls == "delete,confirm,list");
            because.ItsTrue("the list's failure shows", outcome.Failed);
            because.ItsTrue("and try again loads the list, not the removal: " + outcome.AfterTryAgain, outcome.AfterTryAgain == "list");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void LoadTheListBeforeARemovalWhenItCouldntBeRefreshed()
    {
        After.Setup(reg => reg.Set(new ScriptedPasskeyClient()))
        .When<ScriptedPasskeyClient>("leaves the list unrefreshed after a confirmation four ways, then taps Remove on the passkey the session now uses", (client, reg) =>
        {
            List<StaleShot> shots = new List<StaleShot>();

            // An add: the fetch fails and the add's prompt is dismissed.
            PasskeyManagementViewModel screen = ThreeRows(client);
            FailNextList(client);
            client.AddResults.Enqueue(Refused<string>());
            client.AddResults.Enqueue(PasskeyResult<string>.Failure(ScriptedPasskeyClient.Error(PasskeyErrorCategory.UserCancelled)));
            Wait(screen.AddCommand.ExecuteAsync());
            shots.Add(RemoveTablet(client, screen, false));

            // An add: the fetch is cancelled.
            screen = ThreeRows(client);
            client.AddResults.Enqueue(Refused<string>());
            CancelDuringList(client, screen, () => screen.AddCommand.ExecuteAsync(), true);
            shots.Add(RemoveTablet(client, screen, false));

            // A removal: the fetch is cancelled.
            screen = ThreeRows(client);
            client.DeleteResults.Enqueue(Refused<PasskeySignOut>());
            Wait(screen.Passkeys[1].RemoveCommand.ExecuteAsync());
            CancelDuringList(client, screen, () => screen.ConfirmRemoveCommand.ExecuteAsync(), true);
            shots.Add(RemoveTablet(client, screen, true));

            // A removal: the fetch fails, then its try again is cancelled.
            screen = ThreeRows(client);
            FailNextList(client);
            client.DeleteResults.Enqueue(Refused<PasskeySignOut>());
            Remove(screen, 1);
            CancelDuringList(client, screen, () => screen.TryAgainCommand.ExecuteAsync(), false);
            shots.Add(RemoveTablet(client, screen, false));
            return shots;
        })
        .TheTest
        .ShouldPass<List<StaleShot>>((because, shots) =>
        {
            string warning = new PasskeyText().RemoveCurrentMessage;
            for (int i = 0; i < shots.Count; i++)
            {
                StaleShot shot = shots[i];
                because.ItsTrue($"case {i + 1}: Remove loads the list first: {shot.Calls}", shot.Calls == "list");
                because.ItsTrue($"case {i + 1}: then asks about the tablet: {shot.Pending}", shot.Pending == "tablet");
                because.ItsTrue($"case {i + 1}: with the warning: {shot.Warning}", shot.Warning == warning);
            }
            because.ItsTrue("a cancelled fetch during a removal leaves the screen ready, not failed", shots[2].QuietBefore);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void ForgetARemovalWhoseLoadWasCancelled()
    {
        After.Setup(reg => reg.Set(new ScriptedPasskeyClient()))
        .When<ScriptedPasskeyClient>("leaves the list stale, taps Remove on the laptop, cancels the load, then refreshes; again with the load failing and its try again cancelled", (client, reg) =>
        {
            PasskeyManagementViewModel screen = StaleThreeRows(client);
            CancelDuringList(client, screen, () => screen.Passkeys[1].RemoveCommand.ExecuteAsync(), false);
            string? afterCancel = screen.PendingRemoval?.CredentialId;
            client.Calls.Clear();
            Wait(screen.RefreshCommand.ExecuteAsync());
            string calls = string.Join(",", client.Calls);
            string? afterRefresh = screen.PendingRemoval?.CredentialId;

            // The load Remove started fails; its try again is cancelled; then a refresh.
            screen = StaleThreeRows(client);
            FailNextList(client);
            Wait(screen.Passkeys[1].RemoveCommand.ExecuteAsync());
            bool failed = screen.HasFailed;
            client.ListResults.Clear();
            client.ListResults.Enqueue(ScriptedPasskeyClient.Listed(ScriptedPasskeyClient.Phone, ScriptedPasskeyClient.Laptop, Tablet));
            CancelDuringList(client, screen, () => screen.TryAgainCommand.ExecuteAsync(), false);
            Wait(screen.RefreshCommand.ExecuteAsync());
            return new ForgottenOutcome(afterCancel, calls, afterRefresh, failed, screen.PendingRemoval?.CredentialId);
        })
        .TheTest
        .ShouldPass<ForgottenOutcome>((because, outcome) =>
        {
            because.ItsTrue("nothing is asked after the cancel: " + outcome.AfterCancel, outcome.AfterCancel is null);
            because.ItsTrue("the refresh loads: " + outcome.Calls, outcome.Calls == "list");
            because.ItsTrue("and asks about nothing: " + outcome.AfterRefresh, outcome.AfterRefresh is null);
            because.ItsTrue("a failed load shows its failure", outcome.Failed);
            because.ItsTrue("and after its try again is cancelled, a refresh asks about nothing: " + outcome.AfterFailedThenRefresh, outcome.AfterFailedThenRefresh is null);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void OnlyLoadTheListFromTheRecoveryPanelWhenItsStale()
    {
        After.Setup(reg => reg.Set(new ScriptedPasskeyClient()))
        .When<ScriptedPasskeyClient>("opens the recovery panel from stale rows, then starts the recovery; again, then removes without moving", (client, reg) =>
        {
            PasskeyManagementViewModel screen = StaleThreeRows(client);
            Wait(screen.Passkeys[0].LostCommand.ExecuteAsync());
            screen.SelectedHeir = screen.HeirChoices[0];
            client.Calls.Clear();
            Wait(screen.StartRecoveryCommand.ExecuteAsync());
            string recover = string.Join(",", client.Calls) + "|" + screen.ShowsRecovery;

            screen = StaleThreeRows(client);
            Wait(screen.Passkeys[0].LostCommand.ExecuteAsync());
            client.Calls.Clear();
            Wait(screen.RemoveLostWithoutMovingCommand.ExecuteAsync());
            string remove = string.Join(",", client.Calls) + "|" + screen.ShowsRecovery;
            return new PanelStaleOutcome(recover, remove);
        })
        .TheTest
        .ShouldPass<PanelStaleOutcome>((because, outcome) =>
        {
            because.ItsTrue("Recover only loads the list, and the panel closes: " + outcome.Recover, outcome.Recover == "list|False");
            because.ItsTrue("so does Remove without moving: " + outcome.Remove, outcome.Remove == "list|False");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void KeepTheRecoveryWarningTrueToTheSessionAfterAConfirmation()
    {
        After.Setup(reg => reg.Set(new ScriptedPasskeyClient()))
        .When<ScriptedPasskeyClient>("marks this session's passkey lost, removes it without moving, confirms with the tablet, and the removal then fails", (client, reg) =>
        {
            PasskeyCredential keyPhone = new PasskeyCredential { CredentialId = "phone", Name = "Phone", IsCurrent = true, IsRegisteredKeySet = true };
            client.ListResults.Enqueue(ScriptedPasskeyClient.Listed(keyPhone, Tablet));
            PasskeyManagementViewModel screen = new PasskeyManagementViewModel(client, PasskeyClientFixture.ValidConfiguration(), new FakePasskeyNavigator());
            Wait(screen.LoadAsync());
            Wait(screen.Passkeys[0].LostCommand.ExecuteAsync());
            bool warnedBefore = screen.HasRecoveryWarning;

            client.DeleteResults.Enqueue(Refused<PasskeySignOut>());
            client.DeleteResults.Enqueue(PasskeyResult<PasskeySignOut>.Failure(ScriptedPasskeyClient.Error(PasskeyErrorCategory.NetworkFailure)));
            client.ListResults.Clear();
            client.ListResults.Enqueue(ScriptedPasskeyClient.Listed(Current(keyPhone, false), Current(Tablet, true)));
            Wait(screen.RemoveLostWithoutMovingCommand.ExecuteAsync());
            PasskeyItem? lost = screen.RecoveryRemoves;
            return new RecoveryWarningOutcome(warnedBefore, lost?.CredentialId, lost?.IsCurrent, screen.RecoveryWarning);
        })
        .TheTest
        .ShouldPass<RecoveryWarningOutcome>((because, outcome) =>
        {
            because.ItsTrue("the panel warns while the lost passkey is this session's", outcome.WarnedBefore);
            because.ItsTrue("after the confirmation the panel's lost passkey is the refreshed row: " + outcome.LostId + " " + outcome.LostIsCurrent, outcome.LostId == "phone" && outcome.LostIsCurrent == false);
            because.ItsTrue("so it no longer warns: " + outcome.Warning, outcome.Warning.Length == 0);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void WarnFromTheRefreshedRowWhenTheMovePanelOpensRecovery()
    {
        After.Setup(reg => reg.Set(new ScriptedPasskeyClient()))
        .When<ScriptedPasskeyClient>("removes this session's key passkey, confirms with the tablet, is asked to move the key, then says the phone is lost", (client, reg) =>
        {
            PasskeyCredential keyPhone = new PasskeyCredential { CredentialId = "phone", Name = "Phone", IsCurrent = true, IsRegisteredKeySet = true };
            client.ListResults.Enqueue(ScriptedPasskeyClient.Listed(keyPhone, Tablet));
            PasskeyManagementViewModel screen = new PasskeyManagementViewModel(client, PasskeyClientFixture.ValidConfiguration(), new FakePasskeyNavigator());
            Wait(screen.LoadAsync());
            client.DeleteResults.Enqueue(Refused<PasskeySignOut>());
            client.DeleteResults.Enqueue(PasskeyResult<PasskeySignOut>.Failure(ScriptedPasskeyClient.Error(PasskeyErrorCategory.InvalidOptions, "KeySetHandoverRequired")));
            client.ListResults.Clear();
            client.ListResults.Enqueue(ScriptedPasskeyClient.Listed(Current(keyPhone, false), Current(Tablet, true)));
            Remove(screen, 0);
            bool moving = screen.ShowsHandover;
            Wait(screen.LostDeviceCommand.ExecuteAsync());
            return new MoveThenLostOutcome(moving, screen.ShowsRecovery, screen.RecoveryRemoves?.IsCurrent, screen.RecoveryWarning);
        })
        .TheTest
        .ShouldPass<MoveThenLostOutcome>((because, outcome) =>
        {
            because.ItsTrue("the retried removal asks to move the key", outcome.Moving);
            because.ItsTrue("the recovery panel opens on the phone's refreshed row: " + outcome.LostIsCurrent, outcome.ShowsRecovery && outcome.LostIsCurrent == false);
            because.ItsTrue("so it doesn't warn about signing out: " + outcome.Warning, outcome.Warning.Length == 0);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void CloseTheRecoveryPanelWhenItsLostPasskeyIsGoneAfterAConfirmation()
    {
        After.Setup(reg => reg.Set(new ScriptedPasskeyClient()))
        .When<ScriptedPasskeyClient>("marks this session's passkey lost, removes it without moving, confirms, and the refreshed list no longer has it", (client, reg) =>
        {
            PasskeyCredential keyPhone = new PasskeyCredential { CredentialId = "phone", Name = "Phone", IsCurrent = true, IsRegisteredKeySet = true };
            client.ListResults.Enqueue(ScriptedPasskeyClient.Listed(keyPhone, Tablet));
            PasskeyManagementViewModel screen = new PasskeyManagementViewModel(client, PasskeyClientFixture.ValidConfiguration(), new FakePasskeyNavigator());
            Wait(screen.LoadAsync());
            Wait(screen.Passkeys[0].LostCommand.ExecuteAsync());
            client.DeleteResults.Enqueue(Refused<PasskeySignOut>());
            client.DeleteResults.Enqueue(PasskeyResult<PasskeySignOut>.Failure(ScriptedPasskeyClient.Error(PasskeyErrorCategory.NetworkFailure)));
            client.ListResults.Clear();
            client.ListResults.Enqueue(ScriptedPasskeyClient.Listed(Current(Tablet, true)));
            client.Calls.Clear();
            Wait(screen.RemoveLostWithoutMovingCommand.ExecuteAsync());
            string calls = string.Join(",", client.Calls);
            string said = screen.HasFailed + "|" + screen.ErrorMessage + "|" + screen.OffersTryAgain + "|" + screen.OffersBack;
            client.Calls.Clear();
            Wait(screen.BackCommand.ExecuteAsync());
            string back = string.Join(",", client.Calls) + "|" + screen.IsReady + "|" + screen.Passkeys.Count;
            return new GoneLostOutcome(screen.RecoveryRemoves?.CredentialId, screen.HeirChoices.Count, screen.RecoveryWarning, calls, said, back);
        })
        .TheTest
        .ShouldPass<GoneLostOutcome>((because, outcome) =>
        {
            because.ItsTrue("the panel closed, naming nothing: " + outcome.Removes, outcome.Removes is null && outcome.Heirs == 0);
            because.ItsTrue("and warns about nothing", outcome.Warning.Length == 0);
            because.ItsTrue("the removal isn't made again for a passkey already gone: " + outcome.Calls, outcome.Calls == "deleteKeepingKeySet,confirm,list");
            because.ItsTrue("the recovery the person asked for didn't happen, so the screen says the passkeys changed: " + outcome.Said, outcome.Said == "True|" + new PasskeyText().PasskeysChangedMessage + "|False|True");
            because.ItsTrue("with no try again, since the same call would be refused", outcome.Said.Contains("|False|"));
            because.ItsTrue("and Back shows the refreshed list without loading it again: " + outcome.Back, outcome.Back == "|True|1");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void WarnInTheMovePanelWhenItsPasskeyIsThisSessions()
    {
        After.Setup(reg => reg.Set(new ScriptedPasskeyClient()))
        .When<ScriptedPasskeyClient>("removes this session's key passkey and is asked to move the key; then removes without moving, confirms with the tablet, and the removal fails", (client, reg) =>
        {
            PasskeyCredential keyPhone = new PasskeyCredential { CredentialId = "phone", Name = "Phone", IsCurrent = true, IsRegisteredKeySet = true };
            PasskeyCredential keyLaptop = new PasskeyCredential { CredentialId = "laptop", Name = "Laptop", IsCurrent = false, IsRegisteredKeySet = true };

            // Another device's key passkey: no warning.
            client.ListResults.Enqueue(ScriptedPasskeyClient.Listed(Current(ScriptedPasskeyClient.Phone, true), keyLaptop));
            PasskeyManagementViewModel other = new PasskeyManagementViewModel(client, PasskeyClientFixture.ValidConfiguration(), new FakePasskeyNavigator());
            Wait(other.LoadAsync());
            client.DeleteResults.Enqueue(PasskeyResult<PasskeySignOut>.Failure(ScriptedPasskeyClient.Error(PasskeyErrorCategory.InvalidOptions, "KeySetHandoverRequired")));
            Remove(other, 1);
            string otherWarning = other.ShowsHandover + "|" + other.HandoverWarning;

            client.ListResults.Clear();
            client.ListResults.Enqueue(ScriptedPasskeyClient.Listed(keyPhone, Tablet));
            PasskeyManagementViewModel screen = new PasskeyManagementViewModel(client, PasskeyClientFixture.ValidConfiguration(), new FakePasskeyNavigator());
            Wait(screen.LoadAsync());
            List<string> changed = new List<string>();
            screen.PropertyChanged += (sender, args) => changed.Add(args.PropertyName ?? string.Empty);
            client.DeleteResults.Enqueue(PasskeyResult<PasskeySignOut>.Failure(ScriptedPasskeyClient.Error(PasskeyErrorCategory.InvalidOptions, "KeySetHandoverRequired")));
            Remove(screen, 0);
            bool moving = screen.ShowsHandover;
            string before = screen.HandoverWarning;
            string raised = changed.Contains(nameof(PasskeyManagementViewModel.HandoverWarning)) + "|" + changed.Contains(nameof(PasskeyManagementViewModel.HasHandoverWarning));

            client.DeleteResults.Enqueue(Refused<PasskeySignOut>());
            client.DeleteResults.Enqueue(PasskeyResult<PasskeySignOut>.Failure(ScriptedPasskeyClient.Error(PasskeyErrorCategory.NetworkFailure)));
            client.ListResults.Clear();
            client.ListResults.Enqueue(ScriptedPasskeyClient.Listed(Current(keyPhone, false), Current(Tablet, true)));
            Wait(screen.RemoveWithoutMovingCommand.ExecuteAsync());
            return new HandoverWarningOutcome(moving, before, raised, otherWarning, screen.PendingHandover?.IsCurrent, screen.HandoverWarning);
        })
        .TheTest
        .ShouldPass<HandoverWarningOutcome>((because, outcome) =>
        {
            because.ItsTrue("another device's passkey moves with no warning: " + outcome.OtherWarning, outcome.OtherWarning == "True|");
            because.ItsTrue("this session's passkey opens the move panel", outcome.Moving);
            because.ItsTrue("which warns that removing it signs out here: " + outcome.WarningBefore, outcome.WarningBefore == new PasskeyText().RemoveCurrentMessage);
            because.ItsTrue("and the view hears both change: " + outcome.RaisedOnOpen, outcome.RaisedOnOpen == "True|True");
            because.ItsTrue("after the confirmation the panel holds the refreshed row: " + outcome.MovingIsCurrent, outcome.MovingIsCurrent == false);
            because.ItsTrue("so it no longer warns: " + outcome.WarningAfter, outcome.WarningAfter.Length == 0);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void OpenTheMovePanelOnTheRefreshedRowAfterAConfirmation()
    {
        After.Setup(reg => reg.Set(new ScriptedPasskeyClient()))
        .When<ScriptedPasskeyClient>("removes this session's key passkey, confirms with the tablet, and the retried removal asks to move the key", (client, reg) =>
        {
            PasskeyCredential keyPhone = new PasskeyCredential { CredentialId = "phone", Name = "Phone", IsCurrent = true, IsRegisteredKeySet = true };
            client.ListResults.Enqueue(ScriptedPasskeyClient.Listed(keyPhone, ScriptedPasskeyClient.Laptop, Tablet));
            PasskeyManagementViewModel screen = new PasskeyManagementViewModel(client, PasskeyClientFixture.ValidConfiguration(), new FakePasskeyNavigator());
            Wait(screen.LoadAsync());
            client.DeleteResults.Enqueue(Refused<PasskeySignOut>());
            client.DeleteResults.Enqueue(PasskeyResult<PasskeySignOut>.Failure(ScriptedPasskeyClient.Error(PasskeyErrorCategory.InvalidOptions, "KeySetHandoverRequired")));
            client.ListResults.Clear();
            client.ListResults.Enqueue(ScriptedPasskeyClient.Listed(Current(keyPhone, false), Current(ScriptedPasskeyClient.Laptop, false), Current(Tablet, true)));
            Remove(screen, 0);
            string heirs = string.Join(",", screen.HeirChoices.Select(item => item.CredentialId + ":" + item.IsCurrent));
            return new HandoverRowOutcome(screen.ShowsHandover, screen.PendingHandover?.IsCurrent, screen.HandoverWarning, heirs, screen.SelectedHeir?.CredentialId);
        })
        .TheTest
        .ShouldPass<HandoverRowOutcome>((because, outcome) =>
        {
            because.ItsTrue("the retried removal opens the move panel", outcome.Moving);
            because.ItsTrue("on the phone's refreshed row: " + outcome.MovingIsCurrent, outcome.MovingIsCurrent == false);
            because.ItsTrue("so it doesn't warn about signing out: " + outcome.Warning, outcome.Warning.Length == 0);
            because.ItsTrue("its heirs are the refreshed rows, with the session's passkey chosen: " + outcome.Heirs + " " + outcome.Selected, outcome.Heirs == "laptop:False,tablet:True" && outcome.Selected == "tablet");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void RefreshTheMovePanelsHeirsAfterAConfirmationKeepingThePersonsChoice()
    {
        After.Setup(reg => reg.Set(new ScriptedPasskeyClient()))
        .When<ScriptedPasskeyClient>("opens the move panel for the laptop, picks the tablet, removes without moving, confirms with the watch; again with the tablet gone", (client, reg) =>
        {
            HeirShot kept = HeirsAfterConfirmation(client, true);
            HeirShot gone = HeirsAfterConfirmation(client, false);
            return new HeirRefreshOutcome(kept, gone);
        })
        .TheTest
        .ShouldPass<HeirRefreshOutcome>((because, outcome) =>
        {
            because.ItsTrue("before, the panel offers the others with the person's pick: " + outcome.Kept.Before, outcome.Kept.Before == "phone:True,tablet:False,watch:False|tablet");
            because.ItsTrue("after the confirmation the heirs are the refreshed rows, and the pick is kept: " + outcome.Kept.After, outcome.Kept.After == "phone:False,tablet:False,watch:True|tablet");
            because.ItsTrue("a pick gone from the refreshed list falls back to the session's passkey: " + outcome.Gone.After, outcome.Gone.After == "phone:False,watch:True|watch");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void ShowTheRefusalWhenTheClientCantConfirm()
    {
        After.Setup(reg => reg.Set(new ScriptedPasskeyClient()))
        .When<ScriptedPasskeyClient>("is refused a removal with a client that can't confirm a recent sign-in", (client, reg) =>
        {
            PasskeyManagementViewModel screen = Screen(client);
            Wait(screen.LoadAsync());
            client.ConfirmResult = PasskeyResult.Failure(ScriptedPasskeyClient.Error(PasskeyErrorCategory.FeatureDisabled));
            client.DeleteResults.Enqueue(Refused<PasskeySignOut>());
            Remove(screen, 1);
            return new RefusedShot(screen.HasFailed, screen.ErrorMessage, screen.OffersTryAgain);
        })
        .TheTest
        .ShouldPass<RefusedShot>((because, shown) =>
        {
            because.ItsTrue("the refusal is shown, not \"unavailable\": " + shown.Message, shown.Failed && shown.Message == "message for RecentSignInRequired");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void RefuseAsDisabledWhenWrittenBeforeConfirmingExisted()
    {
        After.Setup(reg => reg.Set(new PasskeyClientFixture()))
        .When<PasskeyClientFixture>("asks a backend and a client written before these members to confirm a recent sign-in", (fixture, reg) =>
        {
            IPasskeyBackend olderBackend = new OlderPasskeyBackend();
            PasskeyException? backendRefusal = Caught(() => olderBackend.BeginReauthenticationAsync());
            PasskeyClient client = new PasskeyClient(olderBackend, fixture.Authenticator, fixture.Configuration, new PasskeyErrorNormalizer(fixture.Configuration.Messages));
            PasskeyResult throughClient = client.ConfirmRecentSignInAsync().GetAwaiter().GetResult();
            IPasskeyClient olderClient = new OlderPasskeyClient();
            PasskeyResult clientDefault = olderClient.ConfirmRecentSignInAsync().GetAwaiter().GetResult();
            return new DefaultsOutcome(backendRefusal?.Category, throughClient.Error?.Category, fixture.Log.Calls.Contains("authenticator.assert"), clientDefault.Error?.Category, clientDefault.Error?.Message ?? string.Empty);
        })
        .TheTest
        .ShouldPass<DefaultsOutcome>((because, outcome) =>
        {
            because.ItsTrue("the backend's default refuses as disabled: " + outcome.Backend, outcome.Backend == PasskeyErrorCategory.FeatureDisabled);
            because.ItsTrue("which the client reports as disabled: " + outcome.ThroughClient, outcome.ThroughClient == PasskeyErrorCategory.FeatureDisabled);
            because.ItsTrue("without a prompt", !outcome.Prompted);
            because.ItsTrue("the client's default is disabled too, so the screens show the refusal: " + outcome.Client, outcome.Client == PasskeyErrorCategory.FeatureDisabled);
            because.ItsTrue("with the disabled message", outcome.ClientMessage == new PasskeyMessages().FeatureDisabled);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void SayWhatToDoForTheRefusal()
    {
        After.Setup(reg => reg.Set(new PasskeyConfiguration()))
        .When<PasskeyConfiguration>("looks up the message and the text for a recent sign-in", (configuration, reg) =>
        {
            return new WordingOutcome(configuration.Messages.For(PasskeyErrorCategory.RecentSignInRequired), configuration.Messages.Unknown, configuration.Text.ConfirmingRecentSignIn);
        })
        .TheTest
        .ShouldPass<WordingOutcome>((because, outcome) =>
        {
            because.ItsTrue("the refusal has its own message: " + outcome.Message, outcome.Message.Length > 0 && outcome.Message != outcome.Unknown);
            because.ItsTrue("and the prompt has its own line: " + outcome.Prompt, outcome.Prompt.Length > 0);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    private static PasskeyManagementViewModel Screen(ScriptedPasskeyClient client)
    {
        client.ListResults.Enqueue(ScriptedPasskeyClient.Listed(ScriptedPasskeyClient.Phone, ScriptedPasskeyClient.Laptop));
        return new PasskeyManagementViewModel(client, PasskeyClientFixture.ValidConfiguration(), new FakePasskeyNavigator());
    }

    private static void Remove(PasskeyManagementViewModel screen, int index)
    {
        Wait(screen.Passkeys[index].RemoveCommand.ExecuteAsync());
        Wait(screen.ConfirmRemoveCommand.ExecuteAsync());
    }

    private static readonly PasskeyCredential Tablet = new PasskeyCredential { CredentialId = "tablet", CreatedUtc = new DateTime(2026, 11, 3, 12, 0, 0, DateTimeKind.Utc), IsCurrent = false, IsRegisteredKeySet = false };

    // Phone (this session's), laptop and tablet, loaded.
    private static PasskeyManagementViewModel ThreeRows(ScriptedPasskeyClient client)
    {
        client.ListResults.Clear();
        client.ListResults.Enqueue(ScriptedPasskeyClient.Listed(ScriptedPasskeyClient.Phone, ScriptedPasskeyClient.Laptop, Tablet));
        PasskeyManagementViewModel screen = new PasskeyManagementViewModel(client, PasskeyClientFixture.ValidConfiguration(), new FakePasskeyNavigator());
        Wait(screen.LoadAsync());
        return screen;
    }

    // Three rows, left stale by an add whose list fetch after the confirmation failed; the next fetch succeeds.
    private static PasskeyManagementViewModel StaleThreeRows(ScriptedPasskeyClient client)
    {
        PasskeyManagementViewModel screen = ThreeRows(client);
        FailNextList(client);
        client.AddResults.Enqueue(Refused<string>());
        client.AddResults.Enqueue(PasskeyResult<string>.Failure(ScriptedPasskeyClient.Error(PasskeyErrorCategory.UserCancelled)));
        Wait(screen.AddCommand.ExecuteAsync());
        client.ListResults.Clear();
        client.ListResults.Enqueue(ScriptedPasskeyClient.Listed(ScriptedPasskeyClient.Phone, ScriptedPasskeyClient.Laptop, Tablet));
        return screen;
    }

    private static void FailNextList(ScriptedPasskeyClient client)
    {
        client.ListResults.Clear();
        client.ListResults.Enqueue(PasskeyResult<IReadOnlyList<PasskeyCredential>>.Failure(ScriptedPasskeyClient.Error(PasskeyErrorCategory.NetworkFailure)));
    }

    // Starts a call, holds the next list fetch after the confirmation (or the call's own fetch), and cancels it there.
    private static void CancelDuringList(ScriptedPasskeyClient client, PasskeyManagementViewModel screen, Func<Task> call, bool afterConfirmation)
    {
        if (afterConfirmation)
        {
            client.WhileConfirming = () => client.Gate = new TaskCompletionSource<bool>();
        }
        else
        {
            client.Gate = new TaskCompletionSource<bool>();
        }
        Task running = call();
        Wait(screen.CancelCommand.ExecuteAsync());
        Wait(running);
        client.Gate = null;
        client.WhileConfirming = null;
    }

    // The session now uses the tablet; the list says so once fetched.  Taps Remove on the tablet.
    private static StaleShot RemoveTablet(ScriptedPasskeyClient client, PasskeyManagementViewModel screen, bool checkQuiet)
    {
        bool quiet = !checkQuiet || (screen.State == PasskeyViewState.Ready && !screen.HasFailed);
        client.ListResults.Clear();
        client.ListResults.Enqueue(ScriptedPasskeyClient.Listed(Current(ScriptedPasskeyClient.Phone, false), ScriptedPasskeyClient.Laptop, Current(Tablet, true)));
        client.Calls.Clear();
        Wait(screen.Passkeys[2].RemoveCommand.ExecuteAsync());
        return new StaleShot(string.Join(",", client.Calls), screen.PendingRemoval?.CredentialId, screen.RemovalWarning, quiet);
    }

    // Opens the removal confirmation for the phone, which holds the account key, and has the backend ask for it to move first.
    private static void OpenMovePanel(ScriptedPasskeyClient client, PasskeyManagementViewModel screen)
    {
        Wait(screen.Passkeys[0].RemoveCommand.ExecuteAsync());
        client.DeleteResults.Enqueue(PasskeyResult<PasskeySignOut>.Failure(ScriptedPasskeyClient.Error(PasskeyErrorCategory.InvalidOptions, "KeySetHandoverRequired")));
        Wait(screen.ConfirmRemoveCommand.ExecuteAsync());
    }

    private static PasskeyCredential Current(PasskeyCredential credential, bool current)
    {
        return new PasskeyCredential { CredentialId = credential.CredentialId, Name = credential.Name, CreatedUtc = credential.CreatedUtc, LastUsedUtc = credential.LastUsedUtc, IsCurrent = current, IsRegisteredKeySet = credential.IsRegisteredKeySet };
    }

    private static PasskeyResult<TValue> Refused<TValue>()
    {
        return PasskeyResult<TValue>.Failure(ScriptedPasskeyClient.Error(PasskeyErrorCategory.RecentSignInRequired, "RecentSignInRequired"));
    }

    private static void Wait(Task task)
    {
        task.GetAwaiter().GetResult();
    }

    private static PasskeyException? Caught(Func<Task> call)
    {
        try
        {
            call().GetAwaiter().GetResult();
            return null;
        }
        catch (PasskeyException exception)
        {
            return exception;
        }
    }

    private sealed record HttpOutcome(PasskeyErrorCategory? Category, string? Code, string Message, string Begin, string BeginBody, string? BeginCookie, bool OptionsAsSent, string? CeremonyId, string Complete, string? CompleteCeremonyId, string? RetryCookie, bool SignedOut);

    private sealed record ConfirmOutcome(bool Succeeded, string Calls, bool OptionsUnchanged, string? Ceremony, bool CompleteCancellable, PasskeyErrorCategory? Disabled, int DisabledCalls, PasskeyErrorCategory? Cancelled, bool CompletedAfterCancel);

    private sealed record NamedOutcome(string Sent, string? LastCode, bool Confirmed, string? ThroughClient, string? Plain);

    private sealed record MarkerOutcome(string Removing, string Marked, string AllConfirmed);

    private sealed record AskedAgain(string Calls, PasskeyViewState State, bool Failed, string? Pending, string Warning, bool TryAgain);

    private sealed record WarnedOutcome(AskedAgain Asked, string LastCalls, string LastMessage, string AfterBack);

    private sealed record MoveThenLostOutcome(bool Moving, bool ShowsRecovery, bool? LostIsCurrent, string Warning);

    private static readonly PasskeyCredential Watch = new PasskeyCredential { CredentialId = "watch", CreatedUtc = new DateTime(2026, 11, 4, 12, 0, 0, DateTimeKind.Utc), IsCurrent = false, IsRegisteredKeySet = false };

    // The laptop holds the key; the move panel opens for it, the person picks the tablet, and "Remove without moving" is
    // confirmed with the watch, then fails, so the panel stays open on the refreshed list (with or without the tablet).
    private static HeirShot HeirsAfterConfirmation(ScriptedPasskeyClient client, bool tabletStays)
    {
        PasskeyCredential keyLaptop = new PasskeyCredential { CredentialId = "laptop", Name = "Laptop", IsCurrent = false, IsRegisteredKeySet = true };
        client.ListResults.Clear();
        client.ListResults.Enqueue(ScriptedPasskeyClient.Listed(Current(ScriptedPasskeyClient.Phone, true), keyLaptop, Tablet, Watch));
        PasskeyManagementViewModel screen = new PasskeyManagementViewModel(client, PasskeyClientFixture.ValidConfiguration(), new FakePasskeyNavigator());
        Wait(screen.LoadAsync());
        client.DeleteResults.Enqueue(PasskeyResult<PasskeySignOut>.Failure(ScriptedPasskeyClient.Error(PasskeyErrorCategory.InvalidOptions, "KeySetHandoverRequired")));
        Remove(screen, 1);
        screen.SelectedHeir = screen.HeirChoices.First(item => item.CredentialId == "tablet");
        string before = Heirs(screen);
        client.DeleteResults.Enqueue(Refused<PasskeySignOut>());
        client.DeleteResults.Enqueue(PasskeyResult<PasskeySignOut>.Failure(ScriptedPasskeyClient.Error(PasskeyErrorCategory.NetworkFailure)));
        client.ListResults.Clear();
        client.ListResults.Enqueue(tabletStays
            ? ScriptedPasskeyClient.Listed(Current(ScriptedPasskeyClient.Phone, false), keyLaptop, Tablet, Current(Watch, true))
            : ScriptedPasskeyClient.Listed(Current(ScriptedPasskeyClient.Phone, false), keyLaptop, Current(Watch, true)));
        Wait(screen.RemoveWithoutMovingCommand.ExecuteAsync());
        return new HeirShot(before, Heirs(screen));
    }

    private static string Heirs(PasskeyManagementViewModel screen)
    {
        return string.Join(",", screen.HeirChoices.Select(item => item.CredentialId + ":" + item.IsCurrent)) + "|" + screen.SelectedHeir?.CredentialId;
    }

    private sealed record HeirShot(string Before, string After);

    private sealed record HeirRefreshOutcome(HeirShot Kept, HeirShot Gone);

    private sealed record GoneLostOutcome(string? Removes, int Heirs, string Warning, string Calls, string Said, string Back);

    private sealed record HandoverRowOutcome(bool Moving, bool? MovingIsCurrent, string Warning, string Heirs, string? Selected);

    private sealed record HandoverWarningOutcome(bool Moving, string WarningBefore, string RaisedOnOpen, string OtherWarning, bool? MovingIsCurrent, string WarningAfter);

    private sealed record RecoveryWarningOutcome(bool WarnedBefore, string? LostId, bool? LostIsCurrent, string Warning);

    private sealed record ForgottenOutcome(string? AfterCancel, string Calls, string? AfterRefresh, bool Failed, string? AfterFailedThenRefresh);

    private sealed record PanelStaleOutcome(string Recover, string Remove);

    private sealed record StaleShot(string Calls, string? Pending, string Warning, bool QuietBefore);

    private sealed record EveryRemovalOutcome(string Named, string Calls);

    private sealed record UnknownOutcome(string Calls, bool Failed, string AfterTryAgain);

    private sealed record RefusedShot(bool Failed, string Message, bool TryAgain);

    private sealed record RetryOutcome(string Removed, PasskeyViewState AfterRemove, string ConfirmingLine, string Added, string Twice, RefusedShot Shown, string Dismissed, bool Quiet, string Within);

    private sealed record DefaultsOutcome(PasskeyErrorCategory? Backend, PasskeyErrorCategory? ThroughClient, bool Prompted, PasskeyErrorCategory? Client, string ClientMessage);

    private sealed record WordingOutcome(string Message, string Unknown, string Prompt);
}
