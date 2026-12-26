using Bam.DependencyInjection;
using Bam.Maui.Passkeys;
using Bam.Test;

namespace Bam.Maui.Tests.Unit;

/// <summary>
/// Pins <see cref="RepeatingCancel"/> (bam.maui#8): webauthn.dll ignores a cancel sent before the operation starts, so
/// the Windows authenticator keeps sending it until the blocking call returns.
/// </summary>
[UnitTestMenu("RepeatingCancel Should", Selector = "rpc")]
public class RepeatingCancelShould : UnitTestMenuContainer
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(10);

    public RepeatingCancelShould(ServiceRegistry serviceRegistry) : base(serviceRegistry) { }

    [UnitTest]
    public void SendAtOnceThenKeepSendingUntilTheCallReturns()
    {
        When.A<CancelCounter>("starts a repeater, waits for several repeats, then disposes it as the call returning would",
            new CancelCounter(),
            (counter) =>
            {
                RepeatingCancel repeater = new RepeatingCancel(counter.Cancel, Interval, 1000);
                repeater.Start();
                int atOnce = counter.Count;
                SpinWait.SpinUntil(() => counter.Count >= 4, TimeSpan.FromSeconds(5));
                int beforeStop = counter.Count;
                repeater.Dispose();
                repeater.Repeats.Wait(TimeSpan.FromSeconds(5));
                int atStop = counter.Count;
                Thread.Sleep(Interval * 10);
                return new RepeatOutcome(atOnce, beforeStop, atStop, counter.Count, repeater.Attempts, repeater.Repeats.IsCompleted);
            })
        .TheTest
        .ShouldPass<RepeatOutcome>((because, _, outcome) =>
        {
            because.ItsTrue($"the first cancel is sent at once, on the calling thread ({outcome.AtOnce})", outcome.AtOnce == 1);
            because.ItsTrue($"it is sent again while the call is still running ({outcome.BeforeStop})", outcome.BeforeStop >= 4);
            because.ItsTrue("disposing ends the repeats", outcome.RepeatsEnded);
            because.ItsTrue($"and nothing is sent after that ({outcome.AtStop} then {outcome.Later})", outcome.Later == outcome.AtStop);
            because.ItsTrue("Attempts counts every send", outcome.Attempts == outcome.Later);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void StopAtTheMaximumAttempts()
    {
        When.A<CancelCounter>("starts a repeater allowed three sends and lets it run out",
            new CancelCounter(),
            (counter) =>
            {
                RepeatingCancel repeater = new RepeatingCancel(counter.Cancel, Interval, 3);
                repeater.Start();
                repeater.Repeats.Wait(TimeSpan.FromSeconds(5));
                Thread.Sleep(Interval * 10);
                int count = counter.Count;
                repeater.Dispose();
                return count;
            })
        .TheTest
        .ShouldPass<int>((because, _, count) =>
        {
            because.ItsTrue($"it sends exactly three times ({count})", count == 3);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void SendNothingOnceTheCallHasReturnedOrWhenStartedTwice()
    {
        When.A<CancelCounter>("disposes one repeater before its token fires, and starts another twice with one send allowed",
            new CancelCounter(),
            (counter) =>
            {
                RepeatingCancel late = new RepeatingCancel(counter.Cancel, Interval, 1000);
                late.Dispose();
                late.Start();
                int afterLate = counter.Count;
                RepeatingCancel twice = new RepeatingCancel(counter.Cancel, Interval, 1);
                twice.Start();
                twice.Start();
                twice.Dispose();
                return new StartOutcome(afterLate, counter.Count - afterLate);
            })
        .TheTest
        .ShouldPass<StartOutcome>((because, _, outcome) =>
        {
            because.ItsTrue($"a token firing after the call returned sends nothing ({outcome.AfterDisposedStart})", outcome.AfterDisposedStart == 0);
            because.ItsTrue($"a second Start does nothing ({outcome.FromTwoStarts})", outcome.FromTwoStarts == 1);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void KeepTryingWhenACancelThrows()
    {
        When.A<CancelCounter>("starts a repeater whose cancel throws every time, allowed three sends",
            new CancelCounter { Throw = true },
            (counter) =>
            {
                RepeatingCancel repeater = new RepeatingCancel(counter.Cancel, Interval, 3);
                repeater.Start();
                bool finished = repeater.Repeats.Wait(TimeSpan.FromSeconds(5));
                repeater.Dispose();
                return new ThrowOutcome(counter.Count, finished && !repeater.Repeats.IsFaulted);
            })
        .TheTest
        .ShouldPass<ThrowOutcome>((because, _, outcome) =>
        {
            because.ItsTrue($"every try is made though each throws ({outcome.Count})", outcome.Count == 3);
            because.ItsTrue("and the repeats end without a fault", outcome.EndedCleanly);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    private sealed class CancelCounter
    {
        private int _count;

        public bool Throw { get; init; }

        public int Count => Volatile.Read(ref _count);

        public void Cancel()
        {
            Interlocked.Increment(ref _count);
            if (Throw)
            {
                throw new InvalidOperationException("webauthn.dll isn't here");
            }
        }
    }

    private sealed record RepeatOutcome(int AtOnce, int BeforeStop, int AtStop, int Later, int Attempts, bool RepeatsEnded);

    private sealed record StartOutcome(int AfterDisposedStart, int FromTwoStarts);

    private sealed record ThrowOutcome(int Count, bool EndedCleanly);
}
