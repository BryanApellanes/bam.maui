using Bam.DependencyInjection;
using Bam.Logging;
using Bam.Maui.Passkeys;
using Bam.Maui.Tests.TestClasses;
using Bam.Test;

namespace Bam.Maui.Tests.Unit;

[UnitTestMenu("PasskeyClient diagnostics Should", Selector = "pkdg")]
public class PasskeyClientDiagnosticsShould : UnitTestMenuContainer
{
    private const string Marker = "SECRET-MARKER-eyJjaGFsbGVuZ2Ui";

    public PasskeyClientDiagnosticsShould(ServiceRegistry serviceRegistry) : base(serviceRegistry) { }

    [UnitTest]
    public void ReportCancellationOnlyWhenTheCallerOrTheUserCancelled()
    {
        After.Setup(reg => reg.Set(new CallLog()))
        .When<CallLog>("cancels from the backend, from the caller and from the authenticator", (unused, reg) =>
        {
            // The backend gives up on its own; the caller's token is live.
            PasskeyClientFixture backendAbort = new PasskeyClientFixture();
            backendAbort.Backend.Failures["backend.beginAuthentication"] = new TaskCanceledException();
            PasskeyResult<PasskeySignIn> aborted = Wait(backendAbort.Client().AuthenticateAsync(CancellationToken.None));

            PasskeyClientFixture completeAbort = new PasskeyClientFixture();
            completeAbort.Backend.Failures["backend.completeAuthentication"] = new OperationCanceledException();
            PasskeyResult<PasskeySignIn> abortedAtComplete = Wait(completeAbort.Client().AuthenticateAsync());

            PasskeyClientFixture listAbort = new PasskeyClientFixture();
            listAbort.Backend.Failures["backend.getPasskeys"] = new TaskCanceledException();
            PasskeyResult<IReadOnlyList<PasskeyCredential>> abortedListing = Wait(listAbort.Client().GetRegisteredPasskeysAsync());

            PasskeyClientFixture deleteAbort = new PasskeyClientFixture();
            deleteAbort.Backend.Failures["backend.deletePasskey"] = new TaskCanceledException();
            PasskeyResult abortedDelete = Wait(deleteAbort.Client().DeletePasskeyAsync("id"));

            PasskeyClientFixture registerAbort = new PasskeyClientFixture();
            registerAbort.Backend.Failures["backend.beginRegistration"] = new TaskCanceledException();
            PasskeyResult<PasskeySignIn> abortedRegistration = Wait(registerAbort.Client().RegisterPasskeyAsync(new PasskeyRegistrationRequest { Handle = "ada" }));

            PasskeyClientFixture registerCompleteAbort = new PasskeyClientFixture();
            registerCompleteAbort.Backend.Failures["backend.completeRegistration"] = new TaskCanceledException();
            PasskeyResult<PasskeySignIn> abortedRegistrationComplete = Wait(registerCompleteAbort.Client().RegisterPasskeyAsync(new PasskeyRegistrationRequest { Handle = "ada" }));

            PasskeyClientFixture addAbort = new PasskeyClientFixture();
            addAbort.Backend.Failures["backend.beginAdditional"] = new TaskCanceledException();
            PasskeyResult abortedAdd = Wait(addAbort.Client().AddPasskeyAsync());

            PasskeyClientFixture addCompleteAbort = new PasskeyClientFixture();
            addCompleteAbort.Backend.Failures["backend.completeAdditional"] = new TaskCanceledException();
            PasskeyResult abortedAddComplete = Wait(addCompleteAbort.Client().AddPasskeyAsync());

            // The caller cancels and the transport reports it as a timeout; the caller's cancellation wins.
            PasskeyClientFixture timeoutShape = new PasskeyClientFixture();
            using CancellationTokenSource timeoutSource = new CancellationTokenSource();
            timeoutShape.Backend.BeforeCall = call => timeoutSource.Cancel();
            timeoutShape.Backend.Failures["backend.beginAuthentication"] = new TaskCanceledException("timeout", new TimeoutException());
            PasskeyResult<PasskeySignIn> cancelledWithTimeoutShape = Wait(timeoutShape.Client().AuthenticateAsync(timeoutSource.Token));

            // The caller cancels while the backend call is in flight.
            PasskeyClientFixture callerCancels = new PasskeyClientFixture();
            using CancellationTokenSource source = new CancellationTokenSource();
            callerCancels.Backend.BeforeCall = call => source.Cancel();
            callerCancels.Backend.Failures["backend.beginAuthentication"] = new OperationCanceledException();
            PasskeyResult<PasskeySignIn> callerCancelled = Wait(callerCancels.Client().AuthenticateAsync(source.Token));

            // The user dismisses the native prompt; the caller's token is live.
            PasskeyClientFixture dismissed = new PasskeyClientFixture();
            dismissed.Authenticator.AssertFailure = new OperationCanceledException();
            PasskeyResult<PasskeySignIn> userDismissed = Wait(dismissed.Client().AuthenticateAsync());

            return new CancellationSourceOutcome(
                aborted.Error?.Category, aborted.WasCancelled,
                abortedAtComplete.Error?.Category,
                abortedListing.Error?.Category,
                abortedDelete.Error?.Category,
                callerCancelled.Error?.Category,
                userDismissed.Error?.Category,
                abortedRegistration.Error?.Category,
                abortedRegistrationComplete.Error?.Category,
                abortedAdd.Error?.Category,
                abortedAddComplete.Error?.Category,
                cancelledWithTimeoutShape.Error?.Category);
        })
        .TheTest
        .ShouldPass<CancellationSourceOutcome>((because, outcome) =>
        {
            because.ItsTrue("a backend cancellation with the caller's token live is a network failure", outcome.BackendAbort == PasskeyErrorCategory.NetworkFailure);
            because.ItsTrue("and is not reported as cancelled", !outcome.BackendAbortWasCancelled);
            because.ItsTrue("the same holds at completion", outcome.BackendAbortAtComplete == PasskeyErrorCategory.NetworkFailure);
            because.ItsTrue("the same holds for listing", outcome.ListingAbort == PasskeyErrorCategory.NetworkFailure);
            because.ItsTrue("the same holds for deletion", outcome.DeleteAbort == PasskeyErrorCategory.NetworkFailure);
            because.ItsTrue("a cancellation after the caller cancelled is user cancelled", outcome.CallerCancelled == PasskeyErrorCategory.UserCancelled);
            because.ItsTrue("a cancellation from the authenticator is user cancelled", outcome.UserDismissed == PasskeyErrorCategory.UserCancelled);
            because.ItsTrue("a backend cancellation at registration begin is a network failure", outcome.RegistrationAbort == PasskeyErrorCategory.NetworkFailure);
            because.ItsTrue("a backend cancellation at registration complete is a network failure", outcome.RegistrationCompleteAbort == PasskeyErrorCategory.NetworkFailure);
            because.ItsTrue("a backend cancellation at add begin is a network failure", outcome.AddAbort == PasskeyErrorCategory.NetworkFailure);
            because.ItsTrue("a backend cancellation at add complete is a network failure", outcome.AddCompleteAbort == PasskeyErrorCategory.NetworkFailure);
            because.ItsTrue("the caller's cancellation wins over a timeout-shaped exception", outcome.CallerCancelledWithTimeoutShape == PasskeyErrorCategory.UserCancelled);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void NotMistakeACancelledProbeForAnUnsupportedDevice()
    {
        After.Setup(reg => reg.Set(new CallLog()))
        .When<CallLog>("cancels while the capability probe is running", (unused, reg) =>
        {
            PasskeyClientFixture fixture = new PasskeyClientFixture();
            using CancellationTokenSource source = new CancellationTokenSource();
            fixture.Authenticator.CapabilitiesProbe = token =>
            {
                source.Cancel();
                token.ThrowIfCancellationRequested();
                return Task.FromResult(fixture.Authenticator.Capabilities);
            };
            PasskeyClient client = fixture.Client();
            PasskeyResult<PasskeySignIn> ceremony = Wait(client.AuthenticateAsync(source.Token));

            // Platform APIs do not signal cancellation with OperationCanceledException; the token decides.
            List<string> misreported = new List<string>();
            Exception[] shapes =
            {
                new InvalidOperationException("java cancellation"),
                new AggregateException(new TaskCanceledException()),
                new PasskeyException(PasskeyErrorCategory.UserCancelled),
                new PasskeyException(PasskeyErrorCategory.PlatformFailure)
            };
            foreach (Exception shape in shapes)
            {
                PasskeyClientFixture shaped = new PasskeyClientFixture();
                using CancellationTokenSource shapedSource = new CancellationTokenSource();
                shaped.Authenticator.CapabilitiesProbe = token =>
                {
                    shapedSource.Cancel();
                    throw shape;
                };
                PasskeyClient shapedClient = shaped.Client();
                PasskeyResult<PasskeySignIn> shapedCeremony = Wait(shapedClient.AuthenticateAsync(shapedSource.Token));
                // Each probe gets its own client and a token that is live until the authenticator is running.
                bool probesThrow = CancelsDuringProbe(shape, (probed, token) => probed.GetCapabilitiesAsync(token))
                    && CancelsDuringProbe(shape, (probed, token) => probed.IsSupportedAsync(token))
                    && CancelsDuringProbe(shape, (probed, token) => probed.GetPasskeyStatusAsync(token));
                if (shapedCeremony.Error?.Category != PasskeyErrorCategory.UserCancelled || !probesThrow)
                {
                    misreported.Add(shape.GetType().Name + ":" + shapedCeremony.Error?.Category);
                }
            }

            // The caller cancels while the status call is listing passkeys, after the probe has answered.
            PasskeyClientFixture listing = new PasskeyClientFixture();
            using CancellationTokenSource listingSource = new CancellationTokenSource();
            listing.Backend.BeforeCall = call => listingSource.Cancel();
            bool statusThrewDuringListing = Cancels(() => Wait(listing.Client().GetPasskeyStatusAsync(listingSource.Token)));

            // A probe that throws a cancellation nobody asked for is a failed probe, not a cancelled one.
            PasskeyClientFixture strayCancellation = new PasskeyClientFixture();
            strayCancellation.Authenticator.CapabilitiesFailure = new OperationCanceledException();
            CapturingLogger strayLogger = new CapturingLogger();
            PasskeyClient strayClient = new PasskeyClient(strayCancellation.Backend, strayCancellation.Authenticator, strayCancellation.Configuration, new PasskeyErrorNormalizer(strayCancellation.Configuration.Messages), strayLogger);
            bool strayIsSupported = Wait(strayClient.IsSupportedAsync());
            LogEventType? straySeverity = strayLogger.Events.Select(e => (LogEventType?)e.Severity).FirstOrDefault();

            return new ProbeOutcome(
                ceremony.Error?.Category,
                ceremony.WasCancelled,
                fixture.Log.Calls.Count,
                Cancels(() => Wait(client.GetCapabilitiesAsync(source.Token))),
                Cancels(() => Wait(client.IsSupportedAsync(source.Token))),
                Cancels(() => Wait(client.GetPasskeyStatusAsync(source.Token))),
                strayIsSupported,
                string.Join(" ", misreported),
                statusThrewDuringListing,
                straySeverity);
        })
        .TheTest
        .ShouldPass<ProbeOutcome>((because, outcome) =>
        {
            because.ItsTrue("a ceremony cancelled during the probe is user cancelled, not unsupported", outcome.CeremonyCategory == PasskeyErrorCategory.UserCancelled);
            because.ItsTrue("and says it was cancelled", outcome.CeremonyWasCancelled);
            because.ItsTrue("and reaches neither the backend nor a ceremony", outcome.CollaboratorCalls == 0);
            because.ItsTrue("GetCapabilitiesAsync rethrows the caller's cancellation", outcome.CapabilitiesThrew);
            because.ItsTrue("IsSupportedAsync rethrows the caller's cancellation", outcome.IsSupportedThrew);
            because.ItsTrue("GetPasskeyStatusAsync rethrows the caller's cancellation", outcome.StatusThrew);
            because.ItsTrue("a cancellation the caller did not ask for is a failed probe: not supported, no throw", !outcome.StrayCancellationSupported);
            because.ItsTrue("and it is logged as a failure, not as a cancellation", outcome.StrayCancellationSeverity == LogEventType.Warning);
            because.ItsTrue("whatever the authenticator throws after the caller cancelled is a cancelled probe: " + outcome.Misreported, outcome.Misreported.Length == 0);
            because.ItsTrue("GetPasskeyStatusAsync rethrows a cancellation that arrives during the listing", outcome.StatusThrewDuringListing);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void LogCategoryAndTypeNamesButNeverExceptionText()
    {
        After.Setup(reg => reg.Set(new CapturingLogger()))
        .When<CapturingLogger>("fails ceremonies with exceptions that carry marker text everywhere", (logger, reg) =>
        {
            SignInWith(logger, f => f.Authenticator.AssertFailure = new InvalidOperationException(Marker));
            SignInWith(logger, f => f.Backend.Failures["backend.completeAuthentication"] = new PasskeyException(PasskeyErrorCategory.ServerVerificationFailed, Marker, new FormatException(Marker)));
            SignInWith(logger, f => f.Backend.Failures["backend.beginAuthentication"] = new HttpRequestException(Marker, new IOException(Marker)));
            SignInWith(logger, f => f.Authenticator.CapabilitiesFailure = new InvalidOperationException(Marker));
            int failureEvents = logger.Events.Count;
            SignInWith(logger, f => f.Authenticator.AssertFailure = new PasskeyException(PasskeyErrorCategory.UserCancelled, Marker));

            IReadOnlyList<LogEvent> events = logger.Events;
            string text = logger.AllText;
            return new LogOutcome(
                failureEvents,
                events.Take(failureEvents).All(e => e.Severity == LogEventType.Warning),
                events.Last().Severity,
                text.Contains(Marker),
                text.Contains("username-less authentication"),
                text.Contains(nameof(PasskeyErrorCategory.ServerVerificationFailed)),
                text.Contains(nameof(InvalidOperationException)),
                text.Contains(nameof(FormatException)),
                text.Contains(nameof(PasskeyErrorCategory.NetworkFailure)),
                text.Contains("capability probe"), string.Join(",", events.Select(e => e.Severity + ":" + e.MessageSignature)),
                string.Join(",", events.Last().MessageVariableValues ?? Array.Empty<string?>()));
        })
        .TheTest
        .ShouldPass<LogOutcome>((because, outcome) =>
        {
            because.ItsTrue("each of the four failures is logged once", outcome.FailureEvents == 4);
            because.ItsTrue("failures are logged as warnings", outcome.FailuresAreWarnings);
            because.ItsTrue("a cancellation is logged as information: " + outcome.Entries, outcome.CancellationSeverity == LogEventType.Information);
            because.ItsTrue("the cancellation line names the operation, the exception type and its cause: " + outcome.CancellationValues, outcome.CancellationValues == "username-less authentication,PasskeyException,none");
            because.ItsTrue("no exception message, diagnostic message or inner message is logged", !outcome.MarkerLogged);
            because.ItsTrue("the operation is named", outcome.OperationLogged);
            because.ItsTrue("the category is named", outcome.CategoryLogged);
            because.ItsTrue("the exception type is named", outcome.TypeLogged);
            because.ItsTrue("the inner exception type is named", outcome.InnerTypeLogged);
            because.ItsTrue("a transport failure is logged under its category", outcome.NetworkLogged);
            because.ItsTrue("a failed capability probe is logged", outcome.ProbeLogged);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void SurviveABrokenLoggerAndUseTheRegistryLogger()
    {
        After.Setup(reg => reg.Set(new CapturingLogger()))
        .When<CapturingLogger>("fails a ceremony with a logger that throws, then with a logger bound on the registry", (logger, reg) =>
        {
            PasskeyClientFixture broken = new PasskeyClientFixture();
            broken.Authenticator.AssertFailure = new InvalidOperationException("boom");
            PasskeyClient withBrokenLogger = new PasskeyClient(broken.Backend, broken.Authenticator, broken.Configuration, new PasskeyErrorNormalizer(broken.Configuration.Messages), new ThrowingLogger());
            PasskeyResult<PasskeySignIn> result = Wait(withBrokenLogger.AuthenticateAsync());

            PasskeyClientFixture bound = new PasskeyClientFixture();
            bound.Authenticator.AssertFailure = new InvalidOperationException(Marker);
            ServiceRegistry registry = new ServiceRegistry();
            registry.For<IPasskeyBackend>().Use(bound.Backend);
            registry.For<IPasskeyAuthenticator>().Use(bound.Authenticator);
            registry.For<ILogger>().Use(logger);
            registry.AddPasskeyClient(bound.Configuration);
            Wait(registry.Get<IPasskeyClient>().AuthenticateAsync());

            return new LoggerWiringOutcome(result.Error?.Category, logger.Events.Count, logger.AllText.Contains(Marker));
        })
        .TheTest
        .ShouldPass<LoggerWiringOutcome>((because, outcome) =>
        {
            because.ItsTrue("a logger that throws does not replace the result", outcome.BrokenLoggerCategory == PasskeyErrorCategory.Unknown);
            because.ItsTrue("a logger bound on the registry receives the failure: " + outcome.RegistryLoggerEvents, outcome.RegistryLoggerEvents == 1);
            because.ItsTrue("and still gets no exception text", !outcome.MarkerLogged);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void ReportWhatTheServerDidWhenTheCallerCancelsAfterTheRequestIsSent()
    {
        After.Setup(reg => reg.Set(new CallLog()))
        .When<CallLog>("cancels while each state-changing request is in flight, and once just before one is sent", (unused, reg) =>
        {
            // Sign-in: the caller cancels while the completion is in flight, and the server signs the account in.
            PasskeyClientFixture signIn = new PasskeyClientFixture();
            using CancellationTokenSource signInSource = new CancellationTokenSource();
            signIn.Backend.BeforeCall = call => CancelAt(call, "backend.completeAuthentication", signInSource);
            PasskeyResult<PasskeySignIn> signedIn = Wait(signIn.Client().AuthenticateAsync(signInSource.Token));

            // Registration: the account is created although the caller cancelled mid-request.
            PasskeyClientFixture register = new PasskeyClientFixture();
            using CancellationTokenSource registerSource = new CancellationTokenSource();
            register.Backend.BeforeCall = call => CancelAt(call, "backend.completeRegistration", registerSource);
            PasskeyResult<PasskeySignIn> registered = Wait(register.Client().RegisterPasskeyAsync(new PasskeyRegistrationRequest { Handle = "ada" }, registerSource.Token));

            // Adding a passkey, removing one, and signing out.
            PasskeyClientFixture add = new PasskeyClientFixture();
            using CancellationTokenSource addSource = new CancellationTokenSource();
            add.Backend.BeforeCall = call => CancelAt(call, "backend.completeAdditional", addSource);
            PasskeyResult<string> added = Wait(add.Client().AddPasskeyAsync(null, addSource.Token));

            PasskeyClientFixture remove = new PasskeyClientFixture();
            using CancellationTokenSource removeSource = new CancellationTokenSource();
            remove.Backend.DeleteResult = new PasskeySignOut { SignedOut = true, NextUrl = "/account/signedout" };
            remove.Backend.BeforeCall = call => CancelAt(call, "backend.deletePasskey", removeSource);
            PasskeyResult<PasskeySignOut> removed = Wait(remove.Client().DeletePasskeyAsync("cred-1", removeSource.Token));

            PasskeyClientFixture signOut = new PasskeyClientFixture();
            using CancellationTokenSource signOutSource = new CancellationTokenSource();
            signOut.Backend.BeforeCall = call => CancelAt(call, "backend.signOut", signOutSource);
            PasskeyResult<PasskeySignOut> signedOut = Wait(signOut.Client().SignOutAsync(signOutSource.Token));

            // The server refuses after the caller cancelled: the refusal is reported, not a cancel.
            PasskeyClientFixture refused = new PasskeyClientFixture();
            using CancellationTokenSource refusedSource = new CancellationTokenSource();
            refused.Backend.BeforeCall = call => CancelAt(call, "backend.completeAuthentication", refusedSource);
            refused.Backend.Failures["backend.completeAuthentication"] = new PasskeyException(PasskeyErrorCategory.ServerVerificationFailed);
            CapturingLogger refusedLogger = new CapturingLogger();
            PasskeyClient refusedClient = new PasskeyClient(refused.Backend, refused.Authenticator, refused.Configuration, new PasskeyErrorNormalizer(refused.Configuration.Messages), refusedLogger);
            PasskeyResult<PasskeySignIn> refusal = Wait(refusedClient.AuthenticateAsync(refusedSource.Token));
            string refusalLog = refusedLogger.AllText;

            // The server answers without naming the account after the caller cancelled: still a bad answer, not a cancel.
            PasskeyClientFixture nameless = new PasskeyClientFixture();
            using CancellationTokenSource namelessSource = new CancellationTokenSource();
            nameless.Backend.SignIn = new PasskeySignIn { Handle = "" };
            nameless.Backend.BeforeCall = call => CancelAt(call, "backend.completeAuthentication", namelessSource);
            PasskeyResult<PasskeySignIn> namelessAnswer = Wait(nameless.Client().AuthenticateAsync(namelessSource.Token));

            // The transport gives up after the caller cancelled: nobody knows what the server did, so it is a network failure.
            PasskeyClientFixture aborted = new PasskeyClientFixture();
            using CancellationTokenSource abortedSource = new CancellationTokenSource();
            aborted.Backend.BeforeCall = call => CancelAt(call, "backend.completeAuthentication", abortedSource);
            aborted.Backend.Failures["backend.completeAuthentication"] = new TaskCanceledException("timeout", new TimeoutException());
            PasskeyResult<PasskeySignIn> abortedAnswer = Wait(aborted.Client().AuthenticateAsync(abortedSource.Token));

            // The caller cancels before the completion is sent (here, during begin; the fake authenticator ignores its token): cancelled, and nothing is sent.
            PasskeyClientFixture early = new PasskeyClientFixture();
            using CancellationTokenSource earlySource = new CancellationTokenSource();
            early.Backend.BeforeCall = call => CancelAt(call, "backend.beginAuthentication", earlySource);
            PasskeyResult<PasskeySignIn> earlyCancel = Wait(early.Client().AuthenticateAsync(earlySource.Token));

            return new SentRequestOutcome(
                signedIn.Succeeded, signedIn.Value?.Handle, signIn.Backend.CancellableTokens["backend.completeAuthentication"],
                registered.Succeeded,
                added.Succeeded, added.Value,
                removed.Succeeded, removed.Value?.SignedOut,
                signedOut.Succeeded,
                refusal.Error?.Category, refusal.WasCancelled, refusalLog,
                namelessAnswer.Error?.Category,
                abortedAnswer.Error?.Category,
                earlyCancel.WasCancelled, early.Log.Joined);
        })
        .TheTest
        .ShouldPass<SentRequestOutcome>((because, outcome) =>
        {
            because.ItsTrue("a sign-in the server completed is reported as signed in", outcome.SignedIn && outcome.SignedInHandle == "ada");
            because.ItsTrue("the completion is sent without the caller's token", !outcome.CompletionTokenCancellable);
            because.ItsTrue("an account the server created is reported as created", outcome.Registered);
            because.ItsTrue("a passkey the server added is reported with its id", outcome.Added && outcome.AddedId == "added-1");
            because.ItsTrue("a removal the server made is reported, with the session it ended", outcome.Removed && outcome.RemovedSignedOut == true);
            because.ItsTrue("a sign-out the server made is reported", outcome.SignedOut);
            because.ItsTrue("a refusal after the cancel is the refusal", outcome.RefusalCategory == PasskeyErrorCategory.ServerVerificationFailed && !outcome.RefusalWasCancelled);
            because.ItsTrue("and is logged by the refusal's own type, not the client's wrapper: " + outcome.RefusalLog, outcome.RefusalLog.Contains(nameof(PasskeyException)) && !outcome.RefusalLog.Contains("SentRequestFailed"));
            because.ItsTrue("a nameless answer after the cancel is a bad answer", outcome.NamelessCategory == PasskeyErrorCategory.InvalidServerResponse);
            because.ItsTrue("a transport abort after the cancel is a network failure", outcome.AbortedCategory == PasskeyErrorCategory.NetworkFailure);
            because.ItsTrue("a cancel before the completion is sent is a cancel", outcome.EarlyCancelled);
            because.ItsTrue("and the completion is never sent: " + outcome.EarlyCalls, !outcome.EarlyCalls.Contains("backend.completeAuthentication"));
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void SendEveryStateChangingRequestWithoutTheCallersTokenAndEveryOtherCallWithIt()
    {
        After.Setup(reg => reg.Set(new PasskeyClientFixture()))
        .When<PasskeyClientFixture>("runs every operation with a live caller token", (fixture, reg) =>
        {
            using CancellationTokenSource source = new CancellationTokenSource();
            CancellationToken token = source.Token;
            PasskeyClient client = fixture.Client();
            Wait(client.RegisterPasskeyAsync(new PasskeyRegistrationRequest { Handle = "ada" }, token));
            Wait(client.AddPasskeyAsync("Laptop", token));
            Wait(client.AuthenticateAsync(token));
            Wait(client.GetPasskeyListAsync(token));
            Wait(client.GetRegisteredPasskeysAsync(token));
            Wait(client.DeletePasskeyAsync("cred-1", token));
            Wait(client.HandOverKeySetAsync("cred-1", "cred-2", token));
            Wait(client.RecoverKeySetAsync("cred-2", "cred-1", token));
            WaitAll(client.CancelKeySetRecoveryAsync("recovery-1", token));
            WaitAll(client.RenamePasskeyAsync("cred-1", "Phone", token));
            Wait(client.SignOutAsync(token));
            WaitAll(client.SaveProfileAsync(new PasskeyProfile { DisplayName = "Ada" }, token));
            string[] sent = { "backend.completeRegistration", "backend.completeAdditional", "backend.completeAuthentication", "backend.deletePasskey",
                "backend.completeHandover", "backend.completeRecovery", "backend.cancelRecovery", "backend.renamePasskey", "backend.signOut", "backend.saveProfile" };
            string[] honoured = { "backend.beginRegistration", "backend.beginAdditional", "backend.beginAuthentication", "backend.getPasskeyList",
                "backend.getPasskeys", "backend.beginHandover", "backend.beginRecovery" };
            string missing = string.Join(",", sent.Concat(honoured).Where(call => !fixture.Backend.CancellableTokens.ContainsKey(call)));
            string sentWithCallersToken = string.Join(",", sent.Where(call => fixture.Backend.CancellableTokens.TryGetValue(call, out bool cancellable) && cancellable));
            string otherWithoutCallersToken = string.Join(",", honoured.Where(call => fixture.Backend.CancellableTokens.TryGetValue(call, out bool cancellable) && !cancellable));
            return new TokenRoutingOutcome(missing, sentWithCallersToken, otherWithoutCallersToken);
        })
        .TheTest
        .ShouldPass<TokenRoutingOutcome>((because, outcome) =>
        {
            because.ItsTrue("every operation reached the backend: missing " + outcome.Missing, outcome.Missing.Length == 0);
            because.ItsTrue("no state-changing request carries the caller's token: " + outcome.SentWithCallersToken, outcome.SentWithCallersToken.Length == 0);
            because.ItsTrue("every begin and read still carries it: " + outcome.OtherWithoutCallersToken, outcome.OtherWithoutCallersToken.Length == 0);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    private static void WaitAll(Task task)
    {
        task.GetAwaiter().GetResult();
    }

    private static void CancelAt(string call, string target, CancellationTokenSource source)
    {
        if (call == target)
        {
            source.Cancel();
        }
    }

    private static void SignInWith(ILogger logger, Action<PasskeyClientFixture> arrange)
    {
        PasskeyClientFixture fixture = new PasskeyClientFixture();
        arrange(fixture);
        PasskeyClient client = new PasskeyClient(fixture.Backend, fixture.Authenticator, fixture.Configuration, new PasskeyErrorNormalizer(fixture.Configuration.Messages), logger);
        Wait(client.AuthenticateAsync());
    }

    private static bool CancelsDuringProbe<TResult>(Exception shape, Func<PasskeyClient, CancellationToken, Task<TResult>> probe)
    {
        PasskeyClientFixture fixture = new PasskeyClientFixture();
        using CancellationTokenSource source = new CancellationTokenSource();
        bool tokenWasLive = false;
        fixture.Authenticator.CapabilitiesProbe = token =>
        {
            tokenWasLive = !token.IsCancellationRequested;
            source.Cancel();
            throw shape;
        };
        PasskeyClient client = fixture.Client();
        return Cancels(() => Wait(probe(client, source.Token))) && tokenWasLive;
    }

    private static bool Cancels(Action action)
    {
        try
        {
            action();
            return false;
        }
        catch (OperationCanceledException)
        {
            return true;
        }
    }

    private static TResult Wait<TResult>(Task<TResult> task)
    {
        return task.GetAwaiter().GetResult();
    }

    private sealed record CancellationSourceOutcome(PasskeyErrorCategory? BackendAbort, bool BackendAbortWasCancelled, PasskeyErrorCategory? BackendAbortAtComplete, PasskeyErrorCategory? ListingAbort, PasskeyErrorCategory? DeleteAbort, PasskeyErrorCategory? CallerCancelled, PasskeyErrorCategory? UserDismissed, PasskeyErrorCategory? RegistrationAbort, PasskeyErrorCategory? RegistrationCompleteAbort, PasskeyErrorCategory? AddAbort, PasskeyErrorCategory? AddCompleteAbort, PasskeyErrorCategory? CallerCancelledWithTimeoutShape);

    private sealed record TokenRoutingOutcome(string Missing, string SentWithCallersToken, string OtherWithoutCallersToken);

    private sealed record SentRequestOutcome(bool SignedIn, string? SignedInHandle, bool CompletionTokenCancellable, bool Registered, bool Added, string? AddedId, bool Removed, bool? RemovedSignedOut, bool SignedOut, PasskeyErrorCategory? RefusalCategory, bool RefusalWasCancelled, string RefusalLog, PasskeyErrorCategory? NamelessCategory, PasskeyErrorCategory? AbortedCategory, bool EarlyCancelled, string EarlyCalls);

    private sealed record ProbeOutcome(PasskeyErrorCategory? CeremonyCategory, bool CeremonyWasCancelled, int CollaboratorCalls, bool CapabilitiesThrew, bool IsSupportedThrew, bool StatusThrew, bool StrayCancellationSupported, string Misreported, bool StatusThrewDuringListing, LogEventType? StrayCancellationSeverity);

    private sealed record LogOutcome(int FailureEvents, bool FailuresAreWarnings, LogEventType CancellationSeverity, bool MarkerLogged, bool OperationLogged, bool CategoryLogged, bool TypeLogged, bool InnerTypeLogged, bool NetworkLogged, bool ProbeLogged, string Entries, string CancellationValues);

    private sealed record LoggerWiringOutcome(PasskeyErrorCategory? BrokenLoggerCategory, int RegistryLoggerEvents, bool MarkerLogged);
}
