using Bam.DependencyInjection;
using Bam.Maui.Passkeys;
using Bam.Test;

namespace Bam.Maui.Tests.Unit;

/// <summary>
/// The send rule extracted from PasskeyClient (bam.maui#40) so every client shares it.  PasskeyClient's own tests
/// (PasskeyClientDiagnosticsShould and the rest) pin that the extraction changed nothing.
/// </summary>
[UnitTestMenu("PasskeySendBoundary Should", Selector = "pksb")]
public class PasskeySendBoundaryShould : UnitTestMenuContainer
{
    public PasskeySendBoundaryShould(ServiceRegistry serviceRegistry) : base(serviceRegistry) { }

    [UnitTest]
    public void LetTheCallerCancelOnlyUntilTheRequestIsSent()
    {
        After.Setup(reg => reg.Set(new CancellationTokenSource()))
        .When<CancellationTokenSource>("sends with a token cancelled before, and one cancelled while the call runs", (late, reg) => Run(async () =>
        {
            using CancellationTokenSource early = new CancellationTokenSource();
            early.Cancel();
            bool earlyCalled = false;
            bool earlyCancelled = false;
            try
            {
                await PasskeySendBoundary.SendAsync(token => { earlyCalled = true; return Task.FromResult(1); }, early.Token);
            }
            catch (OperationCanceledException)
            {
                earlyCancelled = true;
            }

            CancellationToken given = new CancellationToken(true);
            int value = await PasskeySendBoundary.SendAsync(token =>
            {
                given = token;
                late.Cancel();
                return Task.FromResult(42);
            }, late.Token);
            return new SendOutcome(earlyCalled, earlyCancelled, given.CanBeCanceled, value);
        }))
        .TheTest
        .ShouldPass<SendOutcome>((because, outcome) =>
        {
            because.ItsTrue("a token cancelled before sending stops the call before it starts", !outcome.EarlyCalled && outcome.EarlyCancelled);
            because.ItsTrue("the call itself gets a token that can't be cancelled", !outcome.GivenCanBeCancelled);
            because.ItsTrue("a cancel after sending doesn't change the result: " + outcome.Value, outcome.Value == 42);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void HandBackEverySentFailureAsItselfForTheClientToReport()
    {
        After.Setup(reg => reg.Set(new PasskeyException(PasskeyErrorCategory.ServerVerificationFailed, "refused", backendCode: "SignInFailed")))
        .When<PasskeyException>("fails a sent call asynchronously, synchronously, and by the transport giving up", (refusal, reg) => Run(async () =>
        {
            Exception? asynchronous = await Caught(() => PasskeySendBoundary.SendAsync<int>(async token => { await Task.Yield(); throw refusal; }, CancellationToken.None));
            Exception? synchronous = await Caught(() => PasskeySendBoundary.SendAsync<int>(token => throw new ArgumentException("bad"), CancellationToken.None));
            Exception? transport = await Caught(() => PasskeySendBoundary.SendAsync<int>(token => throw new TaskCanceledException("timed out"), CancellationToken.None));

            bool asyncSent = PasskeySendBoundary.IsSent(asynchronous!, out Exception? asyncFailure);
            bool syncSent = PasskeySendBoundary.IsSent(synchronous!, out Exception? syncFailure);
            bool transportSent = PasskeySendBoundary.IsSent(transport!, out Exception? transportFailure);
            bool plainSent = PasskeySendBoundary.IsSent(new InvalidOperationException("not sent"), out Exception? plainFailure);
            return new UnwrapOutcome(
                asyncSent && ReferenceEquals(asyncFailure, refusal),
                syncSent && syncFailure is ArgumentException,
                transportSent && transportFailure is PasskeyException { Category: PasskeyErrorCategory.NetworkFailure },
                !plainSent && plainFailure is null,
                asynchronous is not PasskeyException);
        }))
        .TheTest
        .ShouldPass<UnwrapOutcome>((because, outcome) =>
        {
            because.ItsTrue("an asynchronous refusal comes back as the same exception", outcome.Asynchronous);
            because.ItsTrue("a synchronous throw before the request went out is still that call's failure", outcome.Synchronous);
            because.ItsTrue("the transport giving up is a network failure, not a cancel", outcome.Transport);
            because.ItsTrue("an exception that wasn't sent isn't unwrapped", outcome.NotSent);
            because.ItsTrue("a sent failure is wrapped, so a run wrapper can tell it from a cancel", outcome.Wrapped);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void ReportTheTransportGivingUpEvenWhenTheCallerCancelledMeanwhile()
    {
        After.Setup(reg => reg.Set(new CancellationTokenSource()))
        .When<CancellationTokenSource>("cancels the caller's token while a sent call is in flight, then the transport gives up", (caller, reg) => Run(async () =>
        {
            Exception? thrown = await Caught(() => PasskeySendBoundary.SendAsync<int>(token =>
            {
                caller.Cancel();
                throw new OperationCanceledException();
            }, caller.Token));
            bool sent = PasskeySendBoundary.IsSent(thrown!, out Exception? failure);
            return new InFlightOutcome(sent, failure is PasskeyException { Category: PasskeyErrorCategory.NetworkFailure }, failure?.GetType().Name ?? "none");
        }))
        .TheTest
        .ShouldPass<InFlightOutcome>((because, outcome) =>
        {
            because.ItsTrue("the failure is still a sent request's", outcome.Sent);
            // Judged against the call's own token, never the caller's: a cancel after sending must not make the
            // transport's failure read as the person cancelling (bam.maui#41 review).
            because.ItsTrue("it is a network failure, not the caller's cancel: " + outcome.FailureType, outcome.IsNetworkFailure);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void TellTheCallersCancelFromTheTransportGivingUp()
    {
        After.Setup(reg => reg.Set(new CancellationTokenSource()))
        .When<CancellationTokenSource>("awaits a backend call that is cancelled with and without the caller asking", (caller, reg) => Run(async () =>
        {
            Exception? unasked = await Caught(() => PasskeySendBoundary.FromBackendAsync<int>(() => throw new OperationCanceledException(), caller.Token));
            caller.Cancel();
            Exception? asked = await Caught(() => PasskeySendBoundary.FromBackendAsync<int>(() => throw new OperationCanceledException(caller.Token), caller.Token));
            int value = await PasskeySendBoundary.FromBackendAsync(() => Task.FromResult(7), CancellationToken.None);
            return new FromBackendOutcome(
                unasked is PasskeyException { Category: PasskeyErrorCategory.NetworkFailure },
                asked is OperationCanceledException,
                value);
        }))
        .TheTest
        .ShouldPass<FromBackendOutcome>((because, outcome) =>
        {
            because.ItsTrue("a cancel nobody asked for is a network failure", outcome.UnaskedIsNetwork);
            because.ItsTrue("the caller's own cancel stays a cancel", outcome.AskedIsCancel);
            because.ItsTrue("a value passes through: " + outcome.Value, outcome.Value == 7);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    // The test lambdas are synchronous, as in the other suites; the awaits stay inside.
    private static TResult Run<TResult>(Func<Task<TResult>> work)
    {
        return work().GetAwaiter().GetResult();
    }

    private static async Task<Exception?> Caught(Func<Task<int>> call)
    {
        try
        {
            await call();
            return null;
        }
        catch (Exception exception)
        {
            return exception;
        }
    }

    private sealed record SendOutcome(bool EarlyCalled, bool EarlyCancelled, bool GivenCanBeCancelled, int Value);

    private sealed record UnwrapOutcome(bool Asynchronous, bool Synchronous, bool Transport, bool NotSent, bool Wrapped);

    private sealed record InFlightOutcome(bool Sent, bool IsNetworkFailure, string FailureType);

    private sealed record FromBackendOutcome(bool UnaskedIsNetwork, bool AskedIsCancel, int Value);
}
