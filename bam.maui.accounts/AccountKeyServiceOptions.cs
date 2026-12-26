namespace Bam.Maui.Accounts;

/// <summary>Settings for <see cref="AccountKeyService"/>.</summary>
public sealed class AccountKeyServiceOptions
{
    /// <summary>The store scope account keys are created under.</summary>
    public const string DefaultScope = "bam.accounts";

    /// <summary>
    /// The level profiles are made for. It must be the level the appender's verifier expects
    /// (<c>AccountKeyChainOptions.ExpectedLevel</c>), so one setting at registration should feed both.
    /// </summary>
    public ProcessModes Level { get; init; } = ProcessModes.Dev;

    /// <summary>The store scope account keys are created under.</summary>
    public string Scope { get; init; } = DefaultScope;
}
