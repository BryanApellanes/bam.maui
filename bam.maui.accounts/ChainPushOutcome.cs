using Bam.Protocol.Accounts;

namespace Bam.Maui.Accounts;

/// <summary>
/// What one <see cref="IChainPushTarget"/> did with a push: its result, or why it couldn't be reached. One target
/// failing never stops the others.
/// </summary>
/// <param name="Target">The target's <see cref="IChainPushTarget.Name"/>.</param>
/// <param name="Result">The target's result, or null when the push failed before it answered.</param>
/// <param name="Failure">Why the push failed, or null when the target answered.</param>
public sealed record ChainPushOutcome(string Target, AccountKeyPushResult? Result, string? Failure)
{
    /// <summary>Whether the target now holds the chain up to the pushed head: it took the envelopes or already had them.</summary>
    public bool Holds => Result is AccountKeyPushResult.Extended or AccountKeyPushResult.AlreadyHeld;
}
