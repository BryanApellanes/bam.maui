using Bam.DependencyInjection;
using Bam.Maui.Passkeys;
using Bam.Maui.Tests.TestClasses;
using Bam.Test;

namespace Bam.Maui.Tests.Unit;

/// <summary>The device-linking screens (bam.maui#40 part 2b): the new device's and the approving device's.</summary>
[UnitTestMenu("DeviceLinkScreens Should", Selector = "dlsc")]
public class DeviceLinkScreensShould : UnitTestMenuContainer
{
    public DeviceLinkScreensShould(ServiceRegistry serviceRegistry) : base(serviceRegistry) { }

    [UnitTest]
    public void LinkThisDeviceFromCodeToSignedIn()
    {
        After.Setup(reg => reg.Set(new DeviceLinkFixture()))
        .When<DeviceLinkFixture>("names the device, gets a code, is approved, then makes its passkey", (fixture, reg) =>
        {
            fixture.Backend.Claims.Enqueue(() => new DeviceLinkClaim { Approved = false });
            fixture.Backend.Claims.Enqueue(() => new DeviceLinkClaim { Approved = true, Options = new WebAuthnCreationOptions(ApprovedOptions) });
            FakePasskeyNavigator navigator = new FakePasskeyNavigator();
            LinkThisDeviceViewModel screen = new LinkThisDeviceViewModel(new ScriptedPasskeyClient(), fixture.Client(), fixture.Configuration, navigator);
            bool startBlank = screen.StartCommand.CanExecute(null);
            bool formBlank = screen.ShowsForm;
            screen.DeviceName = "  Pixel 9  ";
            screen.Platform = "Android phone";
            bool startNamed = screen.StartCommand.CanExecute(null);
            bool createBefore = screen.CreatePasskeyCommand.CanExecute(null);
            List<string> whileWaiting = new List<string>();
            fixture.Backend.BeforeCall = call =>
            {
                if (call == "link.claim")
                {
                    whileWaiting.Add(screen.Code + "|" + screen.ShowsCode + "|" + screen.ShowsForm + "|" + screen.WorkingText);
                }
            };
            Wait(screen.StartCommand.ExecuteAsync());
            string logAtApproval = fixture.Log.Joined;
            bool approved = screen.IsApproved;
            bool showsCreate = screen.ShowsCreatePasskey;
            bool startAfter = screen.StartCommand.CanExecute(null);
            Wait(screen.CreatePasskeyCommand.ExecuteAsync());
            return new LinkedOutcome(startBlank, formBlank, startNamed, createBefore, string.Join(";", whileWaiting), logAtApproval, approved, showsCreate, startAfter,
                fixture.Log.Joined, navigator.Joined, navigator.SignedInFrom, fixture.Backend.FinishedName, screen.IsApproved, screen.Code);
        })
        .TheTest
        .ShouldPass<LinkedOutcome>((because, outcome) =>
        {
            because.ItsTrue("a code needs a device name", !outcome.StartBlank);
            because.ItsTrue("the form shows first", outcome.FormBlank);
            because.ItsTrue("a named device can ask for a code", outcome.StartNamed);
            because.ItsTrue("no passkey before the approval", !outcome.CreateBefore);
            because.ItsTrue("the code shows, without the form, while waiting: " + outcome.WhileWaiting, outcome.WhileWaiting == "ABCD-EFGH|True|False|Waiting for your other device.;ABCD-EFGH|True|False|Waiting for your other device.");
            because.ItsTrue("the passkey prompt waits for the person's own tap: " + outcome.LogAtApproval, outcome.LogAtApproval == "link.request,link.claim,link.claim");
            because.ItsTrue("the screen says it was approved", outcome.Approved && outcome.ShowsCreate);
            because.ItsTrue("no second code once approved", !outcome.StartAfter);
            because.ItsTrue("the passkey is made then the link finished: " + outcome.Log, outcome.Log == "link.request,link.claim,link.claim,authenticator.create,link.finish");
            because.ItsTrue("the app takes over as signed in from linking: " + outcome.Navigator, outcome.Navigator == "signedIn" && outcome.From == PasskeyFlow.LinkDevice);
            because.ItsTrue("the passkey is named for the device, trimmed: " + outcome.FinishedName, outcome.FinishedName == "Pixel 9");
            because.ItsTrue("the screen is clear for next time", !outcome.ApprovedAfter && outcome.CodeAfter.Length == 0);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void NameTheAccountBeforeThisDeviceMakesItsPasskey()
    {
        After.Setup(reg => reg.Set(new DeviceLinkFixture()))
        .When<DeviceLinkFixture>("is approved for an account, stops because it isn't theirs, then is approved with options naming no account", (fixture, reg) =>
        {
            fixture.Backend.Claims.Enqueue(() => new DeviceLinkClaim { Approved = true, Options = new WebAuthnCreationOptions("{\"challenge\":\"new\",\"user\":{\"name\":\"mallory\\u202e\\u0000\",\"displayName\":\"Ada\"}}") });
            fixture.Backend.Claims.Enqueue(() => new DeviceLinkClaim { Approved = true, Options = new WebAuthnCreationOptions("{\"challenge\":\"new\",\"user\":{\"displayName\":\"Ada\"}}") });
            LinkThisDeviceViewModel screen = new LinkThisDeviceViewModel(new ScriptedPasskeyClient(), fixture.Client(), fixture.Configuration, new FakePasskeyNavigator());
            string joiningBefore = screen.JoiningText;
            bool stopBefore = screen.NotMyAccountCommand.CanExecute(null);
            screen.DeviceName = "Pixel 9";
            Wait(screen.StartCommand.ExecuteAsync());
            string joining = screen.JoiningText;
            bool stopOffered = screen.NotMyAccountCommand.CanExecute(null);
            Wait(screen.NotMyAccountCommand.ExecuteAsync());
            AccountStop stopped = new AccountStop(screen.IsApproved, screen.ShowsForm, screen.ShowsCreatePasskey, screen.JoiningText, screen.Code, screen.CreatePasskeyCommand.CanExecute(null), fixture.Log.Joined);

            Wait(screen.StartCommand.ExecuteAsync());
            return new AccountOutcome(joiningBefore, stopBefore, joining, stopOffered, stopped, screen.HasFailed, screen.ErrorMessage, screen.IsApproved, fixture.Log.Joined);
        })
        .TheTest
        .ShouldPass<AccountOutcome>((because, outcome) =>
        {
            because.ItsTrue("nothing is named before the approval", outcome.JoiningBefore.Length == 0 && !outcome.StopBefore);
            because.ItsTrue("the approval names the account from user.name, cleaned and isolated: " + outcome.Joining, outcome.Joining == PasskeyText.WithIsolatedName(new PasskeyText().LinkJoiningAccount, "mallory"));
            because.ItsTrue("with a way to stop", outcome.StopOffered);
            because.ItsTrue("stopping makes no passkey: " + outcome.Stopped.Log, outcome.Stopped.Log == "link.request,link.claim" && !outcome.Stopped.CanCreate);
            because.ItsTrue("and goes back to the form, with nothing kept", !outcome.Stopped.Approved && outcome.Stopped.Form && !outcome.Stopped.Create && outcome.Stopped.Joining.Length == 0 && outcome.Stopped.Code.Length == 0);
            because.ItsTrue("options naming no account end the request as a bad answer: " + outcome.Message, outcome.Failed && outcome.Message == new PasskeyMessages().For(PasskeyErrorCategory.InvalidServerResponse) && !outcome.ApprovedAfter);
            because.ItsTrue("without a passkey prompt: " + outcome.Log, !outcome.Log.Contains("authenticator.create", StringComparison.Ordinal));
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void KeepWhatADeviceSaysApartFromTheAppsWords()
    {
        After.Setup(reg => reg.Set(new DeviceLinkFixture()))
        .When<DeviceLinkFixture>("previews a device whose name and platform each hold a sentence, then one that sent only a platform", (fixture, reg) =>
        {
            const string Sneaky = "Pixel. This device is verified by whoiam.is";
            const string SneakyPlatform = "Android. Safe to approve";
            DateTime asked = new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);
            fixture.Backend.Preview = new DeviceLinkPreview { LinkId = "link-1", DeviceName = Sneaky, Platform = SneakyPlatform, RequestedUtc = asked };
            ApproveDeviceViewModel screen = new ApproveDeviceViewModel(new ScriptedPasskeyClient(), fixture.Client(), fixture.Configuration, new FakePasskeyNavigator());
            screen.Code = "abcd-efgh";
            Wait(screen.CheckCodeCommand.ExecuteAsync());
            string both = screen.PreviewName;
            string bothOutside = screen.PreviewTitle + "|" + screen.PreviewDetail;
            bool bothShown = screen.HasPreviewName && !screen.ShowsPreviewNoName;
            fixture.Backend.Preview = new DeviceLinkPreview { LinkId = "link-1", DeviceName = "", Platform = "Android phone", RequestedUtc = asked };
            screen.Code = "wxyz-0000";
            Wait(screen.CheckCodeCommand.ExecuteAsync());
            string platformOnly = screen.PreviewName + "|" + screen.HasPreviewName + "|" + screen.ShowsPreviewNoName + "|" + screen.PreviewNoName;
            return new ApartOutcome(both, bothOutside, bothShown, platformOnly, Sneaky, SneakyPlatform);
        })
        .TheTest
        .ShouldPass<ApartOutcome>((because, outcome) =>
        {
            because.ItsTrue("the app's own lines carry neither sentence: " + outcome.Outside, !outcome.Outside.Contains("verified", StringComparison.Ordinal) && !outcome.Outside.Contains("Safe", StringComparison.Ordinal));
            because.ItsTrue("both show whole, together, in the claim: " + outcome.Claim, outcome.Claim == "\u2068" + outcome.Name + "\u2069 (\u2068" + outcome.Platform + "\u2069)" && outcome.Shown);
            because.ItsTrue("a platform alone is the claim, and the no-name line stays hidden: " + outcome.PlatformOnly, outcome.PlatformOnly == "Android phone|True|False|");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void NameNoAccountFromOptionsThePasskeyStepWouldRefuse()
    {
        After.Setup(reg => reg.Set(new DeviceLinkFixture()))
        .When<DeviceLinkFixture>("is approved with an unreadable user.name, then with two name members", (fixture, reg) =>
        {
            fixture.Backend.Claims.Enqueue(() => new DeviceLinkClaim { Approved = true, Options = new WebAuthnCreationOptions("{\"challenge\":\"new\",\"user\":{\"name\":\"ada\\ud800\"}}") });
            fixture.Backend.Claims.Enqueue(() => new DeviceLinkClaim { Approved = true, Options = new WebAuthnCreationOptions("{\"challenge\":\"new\",\"user\":{\"name\":\"ada\",\"name\":\"mallory\"}}") });
            LinkThisDeviceViewModel screen = new LinkThisDeviceViewModel(new ScriptedPasskeyClient(), fixture.Client(), fixture.Configuration, new FakePasskeyNavigator());
            screen.DeviceName = "Pixel 9";
            Wait(screen.StartCommand.ExecuteAsync());
            string unreadable = screen.ErrorMessage + "|" + screen.IsApproved;
            Wait(screen.BackCommand.ExecuteAsync());
            Wait(screen.StartCommand.ExecuteAsync());
            string duplicated = screen.ErrorMessage + "|" + screen.IsApproved;
            return new UnnamedOutcome(unreadable, duplicated, fixture.Log.Joined);
        })
        .TheTest
        .ShouldPass<UnnamedOutcome>((because, outcome) =>
        {
            string bad = new PasskeyMessages().For(PasskeyErrorCategory.InvalidServerResponse) + "|False";
            because.ItsTrue("an unreadable name is a bad answer, not an unknown failure: " + outcome.Unreadable, outcome.Unreadable == bad);
            because.ItsTrue("and so are two name members: " + outcome.Duplicated, outcome.Duplicated == bad);
            because.ItsTrue("with no passkey prompt: " + outcome.Log, !outcome.Log.Contains("authenticator.create", StringComparison.Ordinal));
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void SayTheRequestIsGoneOnTheNewDevice()
    {
        After.Setup(reg => reg.Set(new DeviceLinkFixture()))
        .When<DeviceLinkFixture>("waits on a request the server no longer knows, then on one the other device denied", (fixture, reg) =>
        {
            fixture.Backend.Claims.Enqueue(() => throw new PasskeyException(PasskeyErrorCategory.InvalidOptions, null, null, "DeviceLinkCodeInvalid"));
            fixture.Backend.Claims.Enqueue(() => throw new PasskeyException(PasskeyErrorCategory.InvalidOptions, null, null, "DeviceLinkDenied"));
            LinkThisDeviceViewModel screen = new LinkThisDeviceViewModel(new ScriptedPasskeyClient(), fixture.Client(), fixture.Configuration, new FakePasskeyNavigator());
            screen.DeviceName = "Pixel 9";
            Wait(screen.StartCommand.ExecuteAsync());
            string goneMessage = screen.ErrorMessage;
            string goneTitle = screen.ErrorTitle;
            bool goneTryAgain = screen.OffersTryAgain;
            bool goneBack = screen.OffersBack;
            Wait(screen.BackCommand.ExecuteAsync());
            bool formAfterBack = screen.ShowsForm;
            string codeAfterBack = screen.Code;
            Wait(screen.StartCommand.ExecuteAsync());
            return new GoneOutcome(goneMessage, goneTitle, goneTryAgain, goneBack, formAfterBack, codeAfterBack, screen.ErrorMessage, screen.OffersTryAgain);
        })
        .TheTest
        .ShouldPass<GoneOutcome>((because, outcome) =>
        {
            PasskeyText text = new PasskeyText();
            because.ItsTrue("a code the server doesn't know means the request is gone, not a typo: " + outcome.GoneMessage, outcome.GoneMessage == text.LinkRequestGoneMessage);
            because.ItsTrue("the heading names linking: " + outcome.GoneTitle, outcome.GoneTitle == text.LinkDeviceFailedTitle);
            because.ItsTrue("a request that ended isn't tried again", !outcome.GoneTryAgain);
            because.ItsTrue("Back starts over", outcome.GoneBack && outcome.FormAfterBack && outcome.CodeAfterBack.Length == 0);
            because.ItsTrue("a denial says so: " + outcome.DeniedMessage, outcome.DeniedMessage == text.LinkDeniedMessage && !outcome.DeniedTryAgain);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void ShowTheRequestingDeviceSafely()
    {
        After.Setup(reg => reg.Set(new DeviceLinkFixture()))
        .When<DeviceLinkFixture>("previews a request from a custom backend with a bidi-tricked name, then one with no name, platform or readable warning", (fixture, reg) =>
        {
            DateTime asked = new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);
            fixture.Backend.Preview = new DeviceLinkPreview { LinkId = "link-1", DeviceName = "Ada's \u202Eenohp\n", Platform = "Android\u200B phone", Warning = "New\r\ndevice", RequestedUtc = asked };
            ApproveDeviceViewModel screen = new ApproveDeviceViewModel(new ScriptedPasskeyClient(), fixture.Client(), fixture.Configuration, new FakePasskeyNavigator());
            screen.Code = "abcd-efgh";
            Wait(screen.CheckCodeCommand.ExecuteAsync());
            string named = screen.PreviewTitle + "|" + screen.PreviewName + "|" + screen.HasPreviewName + "|" + screen.PreviewNoName + "|" + screen.PreviewDetail + "|" + screen.PreviewWarning;
            fixture.Backend.Preview = new DeviceLinkPreview { LinkId = "link-1", DeviceName = " ", Platform = "\u200B", Warning = "\n", RequestedUtc = asked };
            screen.Code = "wxyz-0000";
            Wait(screen.CheckCodeCommand.ExecuteAsync());
            string unnamed = screen.PreviewTitle + "|" + screen.PreviewName + "|" + screen.ShowsPreviewNoName + "|" + screen.PreviewNoName + "|" + screen.PreviewDetail + "|" + screen.PreviewWarning;
            return named + "#" + unnamed;
        })
        .TheTest
        .ShouldPass<string>((because, shown) =>
        {
            PasskeyText text = new PasskeyText();
            string at = new DateTimeOffset(new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc)).ToLocalTime().ToString("t", System.Globalization.CultureInfo.CurrentCulture);
            string named = text.ApproveDeviceHeading + "|\u2068Ada's enohp\u2069 (\u2068Android phone\u2069)|True||" + PasskeyText.WithName(text.ApproveDeviceAskedAt, at) + "|New device";
            string unnamed = text.ApproveDeviceHeading + "||True|" + text.ApproveDeviceNoName + "|" + PasskeyText.WithName(text.ApproveDeviceAskedAt, at) + "|" + text.ApproveDeviceWarning;
            because.ItsTrue("the name and platform are cleaned, isolated and shown together as the claim, the time alone below, and the warning is one line; with nothing usable sent, the fallbacks show: " + shown,
                shown == named + "#" + unnamed);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void ApproveOnlyThePreviewedDevice()
    {
        After.Setup(reg => reg.Set(new DeviceLinkFixture()))
        .When<DeviceLinkFixture>("types a code, previews, edits the code, previews again, then approves", (fixture, reg) =>
        {
            ApproveDeviceViewModel screen = new ApproveDeviceViewModel(new ScriptedPasskeyClient(), fixture.Client(), fixture.Configuration, new FakePasskeyNavigator());
            bool checkBlank = screen.CheckCodeCommand.CanExecute(null);
            bool approveBlank = screen.ApproveCommand.CanExecute(null);
            screen.Code = " abcd-efgh ";
            Wait(screen.CheckCodeCommand.ExecuteAsync());
            bool previewed = screen.ShowsPreview;
            string title = screen.PreviewTitle + "|" + screen.PreviewName;
            string warning = screen.PreviewWarning;
            bool approveAfterPreview = screen.ApproveCommand.CanExecute(null);
            screen.Code = "wxyz-0000";
            bool previewAfterEdit = screen.ShowsPreview;
            bool approveAfterEdit = screen.ApproveCommand.CanExecute(null);
            screen.Code = "abcd-efgh";
            bool previewRestoredByTyping = screen.ShowsPreview;
            Wait(screen.CheckCodeCommand.ExecuteAsync());
            Wait(screen.ApproveCommand.ExecuteAsync());
            string outcomeTitle = screen.OutcomeTitle;
            bool hasOutcome = screen.HasOutcome;
            bool checkAfter = screen.CheckCodeCommand.CanExecute(null);
            Wait(screen.LinkAnotherCommand.ExecuteAsync());
            return new ApprovedOutcome(checkBlank, approveBlank, previewed, title, warning, approveAfterPreview, previewAfterEdit, approveAfterEdit, previewRestoredByTyping,
                fixture.Log.Joined, outcomeTitle, hasOutcome, checkAfter, screen.HasOutcome, screen.Code, screen.ShowsForm);
        })
        .TheTest
        .ShouldPass<ApprovedOutcome>((because, outcome) =>
        {
            because.ItsTrue("nothing runs without a code", !outcome.CheckBlank && !outcome.ApproveBlank);
            because.ItsTrue("the preview asks without the name, which shows apart: " + outcome.Title, outcome.Previewed && outcome.Title == new PasskeyText().ApproveDeviceHeading + "|\u2068Pixel 9\u2069 (\u2068Android phone\u2069)");
            because.ItsTrue("the app's warning shows when the site sent none", outcome.Warning == new PasskeyText().ApproveDeviceWarning);
            because.ItsTrue("approve is offered once previewed", outcome.ApproveAfterPreview);
            because.ItsTrue("editing the code clears the preview and approve", !outcome.PreviewAfterEdit && !outcome.ApproveAfterEdit);
            because.ItsTrue("typing the old code back doesn't bring a preview back unseen", !outcome.PreviewRestoredByTyping);
            because.ItsTrue("preview, preview, then approve with a passkey: " + outcome.Log, outcome.Log == "link.preview,link.preview,link.approveBegin,authenticator.assert,link.approveComplete");
            because.ItsTrue("the outcome names the device: " + outcome.OutcomeTitle, outcome.HasOutcome && outcome.OutcomeTitle == "\u2068Pixel 9\u2069 can finish signing in");
            because.ItsTrue("no code check on the outcome", !outcome.CheckAfter);
            because.ItsTrue("link another clears the screen", !outcome.OutcomeAfterReset && outcome.CodeAfterReset.Length == 0 && outcome.FormAfterReset);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void RefuseAnApprovalForAnotherRequest()
    {
        After.Setup(reg => reg.Set(new DeviceLinkFixture()))
        .When<DeviceLinkFixture>("approves link-2 while the code now points at link-1, then with no link id", (fixture, reg) =>
        {
            DeviceLinkClient client = fixture.Client();
            PasskeyResult other = Wait(client.ApproveAsync("abcd", "link-2"));
            PasskeyResult blank = Wait(client.ApproveAsync("abcd", " "));
            return new MismatchOutcome(other.Succeeded, other.Error?.BackendCode, blank.Succeeded, fixture.Log.Joined);
        })
        .TheTest
        .ShouldPass<MismatchOutcome>((because, outcome) =>
        {
            because.ItsTrue("another request's approval fails", !outcome.OtherSucceeded && outcome.OtherCode == "DeviceLinkCodeInvalid");
            because.ItsTrue("a blank link id fails", !outcome.BlankSucceeded);
            because.ItsTrue("it fails before the passkey prompt, and a blank id before any call: " + outcome.Log, outcome.Log == "link.approveBegin");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void DenyThePreviewedRequest()
    {
        After.Setup(reg => reg.Set(new DeviceLinkFixture()))
        .When<DeviceLinkFixture>("previews and denies, then previews a request that has expired by approval", (fixture, reg) =>
        {
            ApproveDeviceViewModel screen = new ApproveDeviceViewModel(new ScriptedPasskeyClient(), fixture.Client(), fixture.Configuration, new FakePasskeyNavigator());
            screen.Code = "abcd-efgh";
            Wait(screen.CheckCodeCommand.ExecuteAsync());
            Wait(screen.DenyCommand.ExecuteAsync());
            string deniedTitle = screen.OutcomeTitle;
            string? deniedId = fixture.Backend.DeniedLinkId;

            ApproveDeviceViewModel late = new ApproveDeviceViewModel(new ScriptedPasskeyClient(), fixture.Client(), fixture.Configuration, new FakePasskeyNavigator());
            late.Code = "abcd-efgh";
            Wait(late.CheckCodeCommand.ExecuteAsync());
            fixture.Backend.Failures["link.approveBegin"] = new PasskeyException(PasskeyErrorCategory.InvalidOptions, null, null, "DeviceLinkExpired");
            Wait(late.ApproveCommand.ExecuteAsync());
            string expiredMessage = late.ErrorMessage;
            bool expiredTryAgain = late.OffersTryAgain;
            Wait(late.BackCommand.ExecuteAsync());
            return new DeniedOutcome(deniedTitle, deniedId, expiredMessage, expiredTryAgain, late.ShowsPreview, late.ShowsForm);
        })
        .TheTest
        .ShouldPass<DeniedOutcome>((because, outcome) =>
        {
            PasskeyText text = new PasskeyText();
            because.ItsTrue("denying says so: " + outcome.DeniedTitle, outcome.DeniedTitle == text.DeviceDeniedTitle);
            because.ItsTrue("the previewed request is the one denied", outcome.DeniedId == "link-1");
            because.ItsTrue("an expired request says so, without try again: " + outcome.ExpiredMessage, outcome.ExpiredMessage == text.LinkExpiredMessage && !outcome.ExpiredTryAgain);
            because.ItsTrue("Back from an ended request drops the preview", !outcome.PreviewAfterBack && outcome.FormAfterBack);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void OfferLinkingFromSignInAndManagement()
    {
        After.Setup(reg => reg.Set(new ScriptedPasskeyClient()))
        .When<ScriptedPasskeyClient>("follows both entry points, with linking on and off, and through an older navigator", (client, reg) =>
        {
            FakePasskeyNavigator navigator = new FakePasskeyNavigator();
            PasskeySignInViewModel signIn = new PasskeySignInViewModel(client, PasskeyClientFixture.ValidConfiguration(), navigator);
            PasskeyManagementViewModel manage = new PasskeyManagementViewModel(client, PasskeyClientFixture.ValidConfiguration(), navigator);
            bool signInOffers = signIn.OffersDeviceLinking;
            bool manageOffers = manage.OffersDeviceLinking;
            Wait(signIn.LinkDeviceCommand.ExecuteAsync());
            Wait(manage.ApproveDeviceCommand.ExecuteAsync());
            string calls = navigator.Joined;

            PasskeyConfiguration off = PasskeyClientFixture.ValidConfiguration();
            off.Experience.OfferDeviceLinking = false;
            PasskeySignInViewModel signInOff = new PasskeySignInViewModel(client, off, navigator);
            PasskeyManagementViewModel manageOff = new PasskeyManagementViewModel(client, off, navigator);

            OlderPasskeyNavigator older = new OlderPasskeyNavigator();
            PasskeySignInViewModel olderSignIn = new PasskeySignInViewModel(client, PasskeyClientFixture.ValidConfiguration(), older);
            PasskeyManagementViewModel olderManage = new PasskeyManagementViewModel(client, PasskeyClientFixture.ValidConfiguration(), older);
            Wait(olderSignIn.LinkDeviceCommand.ExecuteAsync());
            Wait(olderManage.ApproveDeviceCommand.ExecuteAsync());
            return new EntryOutcome(signInOffers, manageOffers, calls, signInOff.OffersDeviceLinking, signInOff.LinkDeviceCommand.CanExecute(null),
                manageOff.OffersDeviceLinking, manageOff.ApproveDeviceCommand.CanExecute(null), string.Join(",", older.Calls), olderManage.State, olderManage.OffersTryAgain);
        })
        .TheTest
        .ShouldPass<EntryOutcome>((because, outcome) =>
        {
            because.ItsTrue("both screens offer linking by default", outcome.SignInOffers && outcome.ManageOffers);
            because.ItsTrue("each entry asks the navigator for its screen: " + outcome.Calls, outcome.Calls == "linkDevice,approveDevice");
            because.ItsTrue("turned off, sign-in neither offers nor runs it", !outcome.SignInOffOffers && !outcome.SignInOffRuns);
            because.ItsTrue("turned off, management neither offers nor runs it", !outcome.ManageOffOffers && !outcome.ManageOffRuns);
            because.ItsTrue("an older navigator shows sign-in for the new device: " + outcome.OlderCalls, outcome.OlderCalls == "signIn");
            because.ItsTrue("an older navigator's approval is a failure with try again, never silent", outcome.OlderManageState == PasskeyViewState.Failed && outcome.OlderManageTryAgain);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void WordEachRefusalForItsSide()
    {
        After.Setup(reg => reg.Set(PasskeyClientFixture.ValidConfiguration()))
        .When<PasskeyConfiguration>("plans every link refusal on both sides", (configuration, reg) =>
        {
            string[] codes = { "DeviceLinkCodeInvalid", "DeviceLinkExpired", "DeviceLinkDenied", "DeviceLinkLocked", "DeviceLinkUsed", "DeviceLinkApprovalRefused", "DeviceLinkDisabled" };
            List<string> plans = new List<string>();
            foreach (PasskeyFlow flow in new[] { PasskeyFlow.LinkDevice, PasskeyFlow.ApproveDevice })
            {
                foreach (string code in codes)
                {
                    PasskeyRecoveryPlan plan = PasskeyRecovery.For(new PasskeyError(PasskeyErrorCategory.InvalidOptions, "raw", code), flow, configuration);
                    plans.Add(flow + "/" + code + "=" + plan.Title + "|" + plan.Message + "|" + string.Join(",", plan.Actions));
                }
            }
            PasskeyRecoveryPlan signIn = PasskeyRecovery.For(new PasskeyError(PasskeyErrorCategory.InvalidOptions, "raw", "DeviceLinkExpired"), PasskeyFlow.SignIn, configuration);
            return new WordingOutcome(plans, signIn.Message);
        })
        .TheTest
        .ShouldPass<WordingOutcome>((because, outcome) =>
        {
            PasskeyText text = new PasskeyText();
            string link = text.LinkDeviceFailedTitle;
            string approve = text.ApproveDeviceFailedTitle;
            List<string> expected = new List<string>
            {
                $"LinkDevice/DeviceLinkCodeInvalid={link}|{text.LinkRequestGoneMessage}|Back",
                $"LinkDevice/DeviceLinkExpired={link}|{text.LinkExpiredMessage}|Back",
                $"LinkDevice/DeviceLinkDenied={link}|{text.LinkDeniedMessage}|Back",
                $"LinkDevice/DeviceLinkLocked={link}|{text.LinkLockedMessage}|Back",
                $"LinkDevice/DeviceLinkUsed={link}|{text.LinkUsedMessage}|Back",
                $"LinkDevice/DeviceLinkApprovalRefused={link}|{text.LinkApprovalRefusedMessage}|TryAgain,Back",
                $"LinkDevice/DeviceLinkDisabled={text.LinkUnavailableTitle}|{text.LinkUnavailableMessage}|Back",
                $"ApproveDevice/DeviceLinkCodeInvalid={approve}|{text.LinkCodeWrongMessage}|TryAgain,Back",
                $"ApproveDevice/DeviceLinkExpired={approve}|{text.LinkExpiredMessage}|Back",
                $"ApproveDevice/DeviceLinkDenied={approve}|{text.LinkRequestGoneMessage}|Back",
                $"ApproveDevice/DeviceLinkLocked={approve}|{text.LinkLockedMessage}|Back",
                $"ApproveDevice/DeviceLinkUsed={approve}|{text.LinkUsedMessage}|Back",
                $"ApproveDevice/DeviceLinkApprovalRefused={approve}|{text.LinkApprovalRefusedMessage}|TryAgain,Back",
                $"ApproveDevice/DeviceLinkDisabled={text.LinkUnavailableTitle}|{text.LinkUnavailableMessage}|Back"
            };
            for (int i = 0; i < expected.Count; i++)
            {
                because.ItsTrue("planned " + expected[i] + ", got " + outcome.Plans[i], outcome.Plans[i] == expected[i]);
            }
            because.ItsTrue("other flows keep the error's own message", outcome.SignInMessage == "raw");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void HideTheEntryPointsWhenTheServerDoesNotLinkDevices()
    {
        After.Setup(reg => reg.Set(new DeviceLinkFixture()))
        .When<DeviceLinkFixture>("shows both entry points, then a link call finds linking off, then an app with no link backend", (fixture, reg) =>
        {
            FakePasskeyNavigator navigator = new FakePasskeyNavigator();
            ScriptedPasskeyClient passkeys = new ScriptedPasskeyClient();
            PasskeySignInViewModel signIn = new PasskeySignInViewModel(passkeys, fixture.Configuration, navigator, null, fixture.Client());
            PasskeyManagementViewModel manage = new PasskeyManagementViewModel(passkeys, fixture.Configuration, navigator, null, fixture.Client());
            bool before = signIn.OffersDeviceLinking && manage.OffersDeviceLinking;
            List<string> raised = new List<string>();
            signIn.PropertyChanged += (_, args) => raised.Add(args.PropertyName ?? string.Empty);

            fixture.Backend.Failures["link.request"] = new PasskeyException(PasskeyErrorCategory.FeatureDisabled, null, null, "DeviceLinkDisabled");
            LinkThisDeviceViewModel link = new LinkThisDeviceViewModel(passkeys, fixture.Client(), fixture.Configuration, navigator);
            link.DeviceName = "Pixel 9";
            Wait(link.StartCommand.ExecuteAsync());
            string message = link.ErrorMessage;
            Wait(signIn.LoadAsync());
            bool signInAfter = signIn.OffersDeviceLinking;
            bool runsAfter = signIn.LinkDeviceCommand.CanExecute(null);
            bool manageAfter = new PasskeyManagementViewModel(passkeys, fixture.Configuration, navigator, null, fixture.Client()).OffersDeviceLinking;

            PasskeySignInViewModel noBackend = new PasskeySignInViewModel(passkeys, fixture.Configuration, navigator, null, new DeviceLinkFixture().Client(withBackend: false));
            return new HiddenOutcome(before, message, signInAfter, runsAfter, raised.Contains(nameof(PasskeySignInViewModel.OffersDeviceLinking)), manageAfter, noBackend.OffersDeviceLinking);
        })
        .TheTest
        .ShouldPass<HiddenOutcome>((because, outcome) =>
        {
            because.ItsTrue("both entry points show while linking is unknown", outcome.Before);
            because.ItsTrue("the link screen says linking isn't available: " + outcome.Message, outcome.Message == new PasskeyText().LinkUnavailableMessage);
            because.ItsTrue("sign-in stops offering it and can't run it", !outcome.SignInAfter && !outcome.RunsAfter);
            because.ItsTrue("the bound view hears about it", outcome.Raised);
            because.ItsTrue("management stops offering it too", !outcome.ManageAfter);
            because.ItsTrue("an app with no link backend never offers it", !outcome.NoBackend);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void SendAnApprovalForAnotherRequestBackToTheCode()
    {
        After.Setup(reg => reg.Set(new DeviceLinkFixture()))
        .When<DeviceLinkFixture>("previews, then approves after the code came to name another request", (fixture, reg) =>
        {
            ApproveDeviceViewModel screen = new ApproveDeviceViewModel(new ScriptedPasskeyClient(), fixture.Client(), fixture.Configuration, new FakePasskeyNavigator());
            screen.Code = "abcd-efgh";
            Wait(screen.CheckCodeCommand.ExecuteAsync());
            fixture.Backend.Failures["link.approveBegin"] = new PasskeyException(PasskeyErrorCategory.InvalidOptions, null, null, "DeviceLinkCodeInvalid");
            Wait(screen.ApproveCommand.ExecuteAsync());
            bool tryAgain = screen.OffersTryAgain;
            Wait(screen.BackCommand.ExecuteAsync());
            bool previewGone = !screen.ShowsPreview;
            bool approveAfterBack = screen.ApproveCommand.CanExecute(null);
            bool formAfterBack = screen.ShowsForm;
            screen.Code = "abcd-efgh";
            fixture.Backend.Failures.Remove("link.approveBegin");
            Wait(screen.CheckCodeCommand.ExecuteAsync());
            fixture.Backend.Failures["link.deny"] = new PasskeyException(PasskeyErrorCategory.InvalidOptions, null, null, "DeviceLinkCodeInvalid");
            Wait(screen.DenyCommand.ExecuteAsync());
            return new StaleOutcome(tryAgain, !previewGone, approveAfterBack, formAfterBack, screen.OffersTryAgain);
        })
        .TheTest
        .ShouldPass<StaleOutcome>((because, outcome) =>
        {
            because.ItsTrue("no Try again that can only fail the same way", !outcome.TryAgain);
            because.ItsTrue("Back drops the stale preview and Approve", !outcome.Preview && !outcome.Approve && outcome.Form);
            because.ItsTrue("a deny refused for its code offers no Try again either", !outcome.DenyTryAgain);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void StopWaitingWhenThePageGoesAway()
    {
        After.Setup(reg => reg.Set(new DeviceLinkFixture()))
        .When<DeviceLinkFixture>("leaves the page while the code shows, and before asking for one", (fixture, reg) =>
        {
            LinkThisDeviceViewModel screen = new LinkThisDeviceViewModel(new ScriptedPasskeyClient(), fixture.Client(), fixture.Configuration, new FakePasskeyNavigator());
            screen.StopWaiting();
            PasskeyViewState idle = screen.State;
            screen.DeviceName = "Pixel 9";
            fixture.Backend.BeforeCall = call =>
            {
                if (call == "link.claim")
                {
                    screen.StopWaiting();
                }
            };
            Wait(screen.StartCommand.ExecuteAsync());
            int claims = fixture.Log.Calls.Count(call => call == "link.claim");

            LinkThisDeviceViewModel early = new LinkThisDeviceViewModel(new ScriptedPasskeyClient(), fixture.Client(), fixture.Configuration, new FakePasskeyNavigator());
            early.DeviceName = "Pixel 9";
            fixture.Backend.BeforeCall = call =>
            {
                if (call == "link.request")
                {
                    early.StopWaiting();
                }
            };
            int before = fixture.Log.Calls.Count;
            Wait(early.StartCommand.ExecuteAsync());
            string afterEarly = string.Join(",", fixture.Log.Calls.Skip(before));
            return new LeftOutcome(idle, claims, screen.State, screen.ShowsCode, afterEarly, early.State);
        })
        .TheTest
        .ShouldPass<LeftOutcome>((because, outcome) =>
        {
            because.ItsTrue("leaving before a code does nothing", outcome.Idle == PasskeyViewState.Ready);
            because.ItsTrue("leaving while waiting stops the claims: " + outcome.Claims, outcome.Claims == 1);
            because.ItsTrue("and the wait ends quietly: " + outcome.State, outcome.State == PasskeyViewState.Ready && !outcome.ShowsCode);
            because.ItsTrue("leaving while the code is requested never starts the wait: " + outcome.AfterEarly, outcome.AfterEarly == "link.request" && outcome.EarlyState == PasskeyViewState.Ready);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void ShowOnlyAnApprovalAddressOnTheAppsOwnSite()
    {
        After.Setup(reg => reg.Set(new DeviceLinkFixture()))
        .When<DeviceLinkFixture>("a custom link backend hands the screen each kind of address", (fixture, reg) =>
        {
            string[] candidates =
            {
                "https://example.com/account/manage",
                "https://login.example.com/approve",
                "https://example.com:8443/account/manage",
                "http://example.com/account/manage",
                "https://evil.example/account/manage",
                "https://notexample.com/account/manage",
                "https://example.com.evil.example/account/manage",
                "https://other.example@example.com/account/manage",
                "https://example.com/" + new string('a', DeviceLinkAddress.MaxLength),
                "https://example.com/account/manage?c=" + new string(' ', 10) + new string('a', DeviceLinkAddress.MaxLength - 60),
                "not an address",
                "javascript:alert(1)",
                "https://evil.com" + (char)0x2215 + ".example.com/",
                "https://" + (char)0x05D0 + (char)0x05D1 + (char)0x05D2 + ".example.com/approve",
                "https://example" + (char)0x3002 + "com/",
                "https://" + (char)0x0430 + (char)0x0440 + (char)0x0440 + (char)0x04CF + (char)0x0435 + ".example.com/",
                ""
            };
            List<string> shown = new List<string>();
            foreach (string candidate in candidates)
            {
                shown.Add(Shown(fixture, candidate));
            }
            foreach (string host in HostileHosts)
            {
                shown.Add(Shown(fixture, host));
            }
            shown.Add(Shown(fixture, null));
            Uri site = new Uri("https://example.com/account/");
            List<string> direct = HostileHosts.Select(host => Direct(() => DeviceLinkAddress.OnRelyingPartyOrNull(host, "example.com")) + "/" + Direct(() => DeviceLinkAddress.OnSiteOrNull(host, site))).ToList();
            return new AddressOutcome(shown, direct);
        })
        .TheTest
        .ShouldPass<AddressOutcome>((because, outcome) =>
        {
            because.ItsTrue("the relying party's own address shows: " + outcome.Shown[0], outcome.Shown[0] == "True|Or go to https://example.com/account/manage");
            because.ItsTrue("so does one on a subdomain, where the account endpoint may be: " + outcome.Shown[1], outcome.Shown[1] == "True|Or go to https://login.example.com/approve");
            because.ItsTrue("and one on the relying party's host on another port: " + outcome.Shown[2], outcome.Shown[2] == "True|Or go to https://example.com:8443/account/manage");
            for (int index = 3; index < outcome.Shown.Count; index++)
            {
                because.ItsTrue("address " + index + " is not shown, and the code still is: " + outcome.Shown[index], outcome.Shown[index] == "False|");
            }
            for (int index = 0; index < outcome.Direct.Count; index++)
            {
                because.ItsTrue("both checks drop hostile host " + index + " without throwing: " + outcome.Direct[index], outcome.Direct[index] == "dropped/dropped");
            }
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void KeepANameInsideItsIsolate()
    {
        After.Setup(reg => reg.Set(new List<string>()))
        .When<List<string>>("puts uncleaned names into a template", (unused, reg) =>
        {
            string open = ((char)0x2068).ToString();
            string close = ((char)0x2069).ToString();
            string escaping = PasskeyText.WithIsolatedName("Approve {0}?", "Pixel" + close + " 9" + (char)0x202E);
            string blank = PasskeyText.WithIsolatedName("Approve {0}?", ((char)0x200B).ToString());
            string plain = PasskeyText.WithIsolatedName("Approve {0}?", "Pixel 9");
            return new IsolateOutcome(escaping, blank, plain, open + "Pixel 9" + close);
        })
        .TheTest
        .ShouldPass<IsolateOutcome>((because, outcome) =>
        {
            because.ItsTrue("a bidi control in the name can't close the isolate early", outcome.Escaping == "Approve " + outcome.Isolated + "?");
            because.ItsTrue("a name with nothing visible leaves an empty isolate", outcome.Blank == "Approve " + outcome.Isolated.Replace("Pixel 9", "", StringComparison.Ordinal) + "?");
            because.ItsTrue("a clean name is unchanged", outcome.Plain == "Approve " + outcome.Isolated + "?");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void ShowNoOldCodeWhileTheNextOneLoads()
    {
        After.Setup(reg => reg.Set(new DeviceLinkFixture()))
        .When<DeviceLinkFixture>("gets a code, cancels while waiting, then asks for another", (fixture, reg) =>
        {
            LinkThisDeviceViewModel screen = new LinkThisDeviceViewModel(new ScriptedPasskeyClient(), fixture.Client(), fixture.Configuration, new FakePasskeyNavigator());
            screen.DeviceName = "Pixel 9";
            int requests = 0;
            string whileCancelling = "never waited";
            string whileLoading = "never asked again";
            fixture.Backend.BeforeCall = call =>
            {
                if (call == "link.claim" && requests == 1)
                {
                    whileCancelling = screen.Code + "|" + screen.ShowsCode;
                    screen.CancelCommand.Execute(null);
                }
                else if (call == "link.request")
                {
                    requests++;
                    if (requests == 2)
                    {
                        whileLoading = screen.Code + "|" + screen.ShowsCode;
                    }
                }
            };
            Wait(screen.StartCommand.ExecuteAsync());
            string afterCancel = screen.State + "|" + screen.ShowsForm + "|" + screen.Code;
            fixture.Backend.Ticket = new DeviceLinkTicket
            {
                LinkId = "link-2",
                LinkSecret = "secret-2",
                UserCode = "WXYZ-2345",
                ExpiresUtc = new DateTimeOffset(2026, 12, 21, 12, 20, 0, TimeSpan.Zero),
                Interval = TimeSpan.FromSeconds(5)
            };
            fixture.Backend.Claims.Enqueue(() => new DeviceLinkClaim { Approved = true, Options = new WebAuthnCreationOptions(ApprovedOptions) });
            string whileWaitingAgain = "never waited";
            fixture.Backend.BeforeCall = call =>
            {
                if (call == "link.request")
                {
                    whileLoading = screen.Code + "|" + screen.ShowsCode;
                }
                else if (call == "link.claim")
                {
                    whileWaitingAgain = screen.Code + "|" + screen.ShowsCode;
                }
            };
            Wait(screen.StartCommand.ExecuteAsync());
            return new StaleCodeOutcome(whileCancelling, afterCancel, whileLoading, whileWaitingAgain);
        })
        .TheTest
        .ShouldPass<StaleCodeOutcome>((because, outcome) =>
        {
            because.ItsTrue("the first code showed while waiting: " + outcome.WhileCancelling, outcome.WhileCancelling == "ABCD-EFGH|True");
            because.ItsTrue("cancelling goes back to the form: " + outcome.AfterCancel, outcome.AfterCancel.Contains("|True|", StringComparison.Ordinal));
            because.ItsTrue("no old code shows while the next request loads: " + outcome.WhileLoading, outcome.WhileLoading == "|False");
            because.ItsTrue("the new code shows while waiting again: " + outcome.WhileWaitingAgain, outcome.WhileWaitingAgain == "WXYZ-2345|True");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void ShowOnlyACodeThePersonCanType()
    {
        After.Setup(reg => reg.Set(new DeviceLinkFixture()))
        .When<DeviceLinkFixture>("a custom link backend hands the screen each kind of code", (fixture, reg) =>
        {
            string[] codes =
            {
                "ABCD-EFGH",
                "abcd-1234",
                new string('A', DeviceLinkCode.MaxLength),
                "ABCD" + (char)0x202E + "EFGH",
                (char)0x0410 + "BCD-EFGH",
                "ABCD EFGH",
                "ABCD_EFGH",
                "ABCD-" + (char)0x0661 + "234",
                new string('A', DeviceLinkCode.MaxLength + 1),
                ""
            };
            List<string> seen = new List<string>();
            foreach (string code in codes)
            {
                seen.Add(CodeShown(fixture, code));
            }
            return new CodeOutcome(seen);
        })
        .TheTest
        .ShouldPass<CodeOutcome>((because, outcome) =>
        {
            string refused = "refused|" + new PasskeyMessages().InvalidServerResponse + "|no claim";
            because.ItsTrue("a plain code shows: " + outcome.Seen[0], outcome.Seen[0] == "shown|ABCD-EFGH");
            because.ItsTrue("lowercase and digits show: " + outcome.Seen[1], outcome.Seen[1] == "shown|abcd-1234");
            because.ItsTrue("a code at the limit shows: " + outcome.Seen[2], outcome.Seen[2] == "shown|" + new string('A', DeviceLinkCode.MaxLength));
            for (int index = 3; index < outcome.Seen.Count; index++)
            {
                because.ItsTrue("code " + index + " is never shown, and the request ends as a bad answer: " + outcome.Seen[index], outcome.Seen[index] == refused);
            }
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    // Requests a code with the given user code; reports the code shown while waiting, or the failure and whether any claim was made.
    private static string CodeShown(DeviceLinkFixture fixture, string code)
    {
        fixture.Backend.Ticket = new DeviceLinkTicket
        {
            LinkId = "link-1",
            LinkSecret = "secret-1",
            UserCode = code,
            ExpiresUtc = new DateTimeOffset(2026, 12, 21, 12, 10, 0, TimeSpan.Zero),
            Interval = TimeSpan.FromSeconds(5)
        };
        fixture.Backend.Claims.Clear();
        fixture.Backend.Claims.Enqueue(() => new DeviceLinkClaim { Approved = true, Options = new WebAuthnCreationOptions(ApprovedOptions) });
        LinkThisDeviceViewModel screen = new LinkThisDeviceViewModel(new ScriptedPasskeyClient(), fixture.Client(), fixture.Configuration, new FakePasskeyNavigator());
        screen.DeviceName = "Pixel 9";
        string? shown = null;
        bool claimed = false;
        fixture.Backend.BeforeCall = call =>
        {
            if (call == "link.claim")
            {
                claimed = true;
                shown = screen.ShowsCode ? screen.Code : "not shown";
            }
        };
        Wait(screen.StartCommand.ExecuteAsync());
        fixture.Backend.BeforeCall = null;
        return claimed ? "shown|" + shown : "refused|" + screen.ErrorMessage + "|no claim";
    }

    // Hosts whose compared spelling isn't what the screen would show.  IdnHost returns the first two unchanged (a label
    // over 63 characters once encoded, a label starting with a hyphen) and throws on the next two (a FULLWIDTH SOLIDUS, a
    // ZERO WIDTH JOINER).  The next normalizes to ASCII punctuation (U+037E becomes ';').  The last two are IPv6
    // addresses whose zone id ends with the relying party's name, which IdnHost carries.
    private static readonly string[] HostileHosts =
    {
        "https://evil.com" + (char)0x30CE + "." + new string('a', 64) + ".example.com/",
        "https://-" + (char)0x05D0 + (char)0x05D1 + (char)0x05D2 + ".example.com/",
        "https://evil.com" + (char)0xFF0F + ".example.com/",
        "https://exam" + (char)0x200D + "ple.com/",
        "https://evil.com" + (char)0x037E + ".example.com/",
        "https://[2001:db8::bad%.example.com]/approve",
        "https://[2001:db8::bad%25.example.com]/approve"
    };

    private static string Direct(Func<string?> check)
    {
        try
        {
            return check() is null ? "dropped" : "kept";
        }
        catch (Exception exception)
        {
            return exception.GetType().Name;
        }
    }

    // Requests a code with the address on the ticket and reads the address line while the code shows.
    private static string Shown(DeviceLinkFixture fixture, string? address)
    {
        fixture.Backend.Ticket = new DeviceLinkTicket
        {
            LinkId = "link-1",
            LinkSecret = "secret-1",
            UserCode = "ABCD-EFGH",
            VerificationUri = address,
            ExpiresUtc = new DateTimeOffset(2026, 12, 21, 12, 10, 0, TimeSpan.Zero),
            Interval = TimeSpan.FromSeconds(5)
        };
        fixture.Backend.Claims.Enqueue(() => new DeviceLinkClaim { Approved = true, Options = new WebAuthnCreationOptions(ApprovedOptions) });
        LinkThisDeviceViewModel screen = new LinkThisDeviceViewModel(new ScriptedPasskeyClient(), fixture.Client(), fixture.Configuration, new FakePasskeyNavigator());
        screen.DeviceName = "Pixel 9";
        string seen = "not waited";
        fixture.Backend.BeforeCall = call =>
        {
            if (call == "link.claim")
            {
                seen = (screen.ShowsCode && screen.Code == "ABCD-EFGH" ? "" : "no code;") + screen.HasAddress + "|" + screen.AddressText;
            }
        };
        Wait(screen.StartCommand.ExecuteAsync());
        fixture.Backend.BeforeCall = null;
        return seen;
    }

    private static void Wait(Task task)
    {
        task.GetAwaiter().GetResult();
    }

    private static TResult Wait<TResult>(Task<TResult> task)
    {
        return task.GetAwaiter().GetResult();
    }

    private const string ApprovedOptions = "{\"challenge\":\"new\",\"user\":{\"name\":\"ada\",\"displayName\":\"Ada\"}}";

    private sealed record ApartOutcome(string Claim, string Outside, bool Shown, string PlatformOnly, string Name, string Platform);

    private sealed record UnnamedOutcome(string Unreadable, string Duplicated, string Log);

    private sealed record AccountStop(bool Approved, bool Form, bool Create, string Joining, string Code, bool CanCreate, string Log);

    private sealed record AccountOutcome(string JoiningBefore, bool StopBefore, string Joining, bool StopOffered, AccountStop Stopped, bool Failed, string Message, bool ApprovedAfter, string Log);

    private sealed record LinkedOutcome(bool StartBlank, bool FormBlank, bool StartNamed, bool CreateBefore, string WhileWaiting, string LogAtApproval, bool Approved, bool ShowsCreate,
        bool StartAfter, string Log, string Navigator, PasskeyFlow? From, string? FinishedName, bool ApprovedAfter, string CodeAfter);

    private sealed record GoneOutcome(string GoneMessage, string GoneTitle, bool GoneTryAgain, bool GoneBack, bool FormAfterBack, string CodeAfterBack, string DeniedMessage, bool DeniedTryAgain);

    private sealed record ApprovedOutcome(bool CheckBlank, bool ApproveBlank, bool Previewed, string Title, string Warning, bool ApproveAfterPreview, bool PreviewAfterEdit,
        bool ApproveAfterEdit, bool PreviewRestoredByTyping, string Log, string OutcomeTitle, bool HasOutcome, bool CheckAfter, bool OutcomeAfterReset, string CodeAfterReset, bool FormAfterReset);

    private sealed record MismatchOutcome(bool OtherSucceeded, string? OtherCode, bool BlankSucceeded, string Log);

    private sealed record DeniedOutcome(string DeniedTitle, string? DeniedId, string ExpiredMessage, bool ExpiredTryAgain, bool PreviewAfterBack, bool FormAfterBack);

    private sealed record HiddenOutcome(bool Before, string Message, bool SignInAfter, bool RunsAfter, bool Raised, bool ManageAfter, bool NoBackend);

    private sealed record StaleOutcome(bool TryAgain, bool Preview, bool Approve, bool Form, bool DenyTryAgain);

    private sealed record LeftOutcome(PasskeyViewState Idle, int Claims, PasskeyViewState State, bool ShowsCode, string AfterEarly, PasskeyViewState EarlyState);

    private sealed record WordingOutcome(List<string> Plans, string SignInMessage);

    private sealed record EntryOutcome(bool SignInOffers, bool ManageOffers, string Calls, bool SignInOffOffers, bool SignInOffRuns, bool ManageOffOffers, bool ManageOffRuns,
        string OlderCalls, PasskeyViewState OlderManageState, bool OlderManageTryAgain);

    private sealed record CodeOutcome(List<string> Seen);

    private sealed record StaleCodeOutcome(string WhileCancelling, string AfterCancel, string WhileLoading, string WhileWaitingAgain);

    private sealed record AddressOutcome(List<string> Shown, List<string> Direct);

    private sealed record IsolateOutcome(string Escaping, string Blank, string Plain, string Isolated);
}
