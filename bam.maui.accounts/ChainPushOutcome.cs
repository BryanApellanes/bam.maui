using Bam.Protocol.Accounts;

namespace Bam.Maui.Accounts;

/// <summary>
/// What one <see cref="IChainPushTarget"/> did with a push: its result, or why it couldn't be reached in time. One
/// target failing never stops the others.
/// </summary>
/// <param name="Target">The target's <see cref="IChainPushTarget.Name"/>.</param>
/// <param name="Result">The target's result, or null when the push failed before it answered.</param>
/// <param name="Failure">Why the push failed, or null when the target answered. A target that ignores its token may
/// still land a push reported as timed out or cancelled; pushing again is harmless (it answers <c>AlreadyHeld</c>).</param>
public sealed record ChainPushOutcome(string Target, AccountKeyPushResult? Result, string? Failure)
{
    /// <summary>
    /// Whether the target now holds the chain up to the pushed head: it took the envelopes (<c>Extended</c>), already had
    /// exactly them (<c>AlreadyHeld</c>) or more (<c>Behind</c>), or replaced its branch with the pushed one
    /// (<c>Settled</c>). <c>Refused</c>, <c>ConflictBelowHead</c>, <c>Fork</c> and failures don't hold.
    /// </summary>
    public bool Holds => Result is AccountKeyPushResult.Extended or AccountKeyPushResult.AlreadyHeld or AccountKeyPushResult.Behind or AccountKeyPushResult.Settled;
}
