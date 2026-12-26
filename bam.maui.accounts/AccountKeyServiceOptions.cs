namespace Bam.Maui.Accounts;

/// <summary>Settings for <see cref="AccountKeyService"/>.</summary>
public sealed class AccountKeyServiceOptions
{
    /// <summary>The push timeout when none is set.</summary>
    public static readonly TimeSpan DefaultPushTimeout = TimeSpan.FromSeconds(15);

    /// <summary>The longest push timeout: what a cancellation timer can hold (about 24.8 days).</summary>
    public static readonly TimeSpan MaxPushTimeout = TimeSpan.FromMilliseconds(int.MaxValue);

    /// <summary>
    /// The level profiles are made for. Required, like the verifier's <c>AccountKeyChainOptions.ExpectedLevel</c>, and
    /// it must be the same value: feed both from one setting at registration. A mismatch is refused by the appender.
    /// </summary>
    public required ProcessModes Level { get; init; }

    /// <summary>
    /// The store scope account keys are created under, or null for <see cref="ScopeFor"/> of <see cref="Level"/>. Each
    /// level has its own scope, so a dev build and a prod build on one device never list or delete each other's keys
    /// (threeheadz-tracker#45, deployment levels).
    /// </summary>
    public string? Scope { get; init; }

    /// <summary>
    /// How long one push target gets before its push counts as failed; its token is cancelled then too. Positive and at
    /// most <see cref="MaxPushTimeout"/>.
    /// </summary>
    public TimeSpan PushTimeout { get; init; } = DefaultPushTimeout;

    /// <summary>The scope keys are created under: <see cref="Scope"/> when set, else <see cref="ScopeFor"/> of <see cref="Level"/>.</summary>
    public string EffectiveScope => Scope ?? ScopeFor(Level);

    /// <summary>
    /// The default scope for a level: <c>acct.dev</c>, <c>acct.test</c> or <c>acct.prod</c>. The design's
    /// <c>acct.&lt;level&gt;.&lt;account id prefix&gt;</c> can't apply at genesis, because the account id is the
    /// fingerprint of the key being created; the level alone keeps levels apart.
    /// </summary>
    /// <param name="level">The level.</param>
    /// <returns>The scope.</returns>
    public static string ScopeFor(ProcessModes level) => "acct." + level.ToString().ToLowerInvariant();
}
