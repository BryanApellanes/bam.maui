namespace Bam.Maui.Accounts;

/// <summary>
/// The app side of the account key chain (bam.maui#36). This change has creating a profile and pushing; pairing,
/// linking, recovery and deletion follow.
/// </summary>
public interface IAccountKeyService
{
    /// <summary>
    /// Creates a profile on this device: a hardware device key that asks for a biometric or the passcode, a request
    /// key, and a genesis entry carrying the level and a neutral device label, signed with the device key (one prompt).
    /// Then pushes the genesis envelope to every target.
    /// </summary>
    /// <param name="kind">What this device is, for its neutral label.</param>
    /// <param name="promptReason">What the signing prompt tells the person, or null for the store's default.</param>
    /// <param name="cancellationToken">Cancels creation.</param>
    /// <returns>The result; never thrown.</returns>
    Task<AccountCreation> CreateAsync(DeviceKind kind, string? promptReason = null, CancellationToken cancellationToken = default);

    /// <summary>Pushes envelopes to every target at once. One target failing doesn't stop the rest.</summary>
    /// <param name="accountId">The account id.</param>
    /// <param name="envelopes">The new envelopes, oldest first.</param>
    /// <param name="cancellationToken">Cancels the pushes.</param>
    /// <returns>One outcome per target, in the targets' order.</returns>
    Task<IReadOnlyList<ChainPushOutcome>> PushAsync(string accountId, IReadOnlyList<byte[]> envelopes, CancellationToken cancellationToken = default);
}
