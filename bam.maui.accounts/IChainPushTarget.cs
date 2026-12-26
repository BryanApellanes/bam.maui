using Bam.Protocol.Accounts;

namespace Bam.Maui.Accounts;

/// <summary>
/// One place the app sends a new chain head: each linked domain, and the level's key repository (threeheadz-tracker#62,
/// <c>IChainPushTarget</c>). Where the chain's home is (q:radix-chain-home) is still open, so targets are plugged in and
/// <see cref="AccountKeyService"/> has no branch for any one of them.
/// </summary>
public interface IChainPushTarget
{
    /// <summary>A short name for the target, such as its domain, for results and logs.</summary>
    string Name { get; }

    /// <summary>Sends the envelopes since the target's last known head.</summary>
    /// <param name="accountId">The account id: the genesis device key's fingerprint.</param>
    /// <param name="envelopes">The new envelopes, oldest first; for a new account, the genesis envelope alone.</param>
    /// <param name="cancellationToken">Cancelled when the caller cancels or the push timeout passes; honour it, since a
    /// push that runs on afterwards may still land after it was reported as failed.</param>
    /// <returns>What the target made of them.</returns>
    Task<AccountKeyPushResult> PushAsync(string accountId, IReadOnlyList<byte[]> envelopes, CancellationToken cancellationToken = default);
}
