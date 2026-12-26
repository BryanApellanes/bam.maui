namespace Bam.Maui.Accounts;

/// <summary>What loading a saved profile found. Never thrown: match on the case.</summary>
public abstract record ProfileLoad
{
    private ProfileLoad()
    {
    }

    /// <summary>
    /// The profile. Its chain verifies for its account and level; its device key is in this device's store and is a
    /// current device on that chain; its request key is the one the chain lists for that device. The chain may be older
    /// than the network's: pull the current head before relying on its device list.
    /// </summary>
    /// <param name="Profile">The profile.</param>
    public sealed record Found(AccountProfile Profile) : ProfileLoad;

    /// <summary>Nothing is saved for that account at this level.</summary>
    public sealed record NotFound : ProfileLoad;

    /// <summary>
    /// The secure store or the device key store failed, so nothing was decided about the record. Try again; don't
    /// delete it.
    /// </summary>
    /// <param name="Reason">Why, for logs: the exception type only.</param>
    public sealed record Unavailable(string Reason) : ProfileLoad;

    /// <summary>The record was saved by a newer version of the app. Keep it: an update will read it.</summary>
    /// <param name="Version">The record's version.</param>
    public sealed record SavedByNewerVersion(int Version) : ProfileLoad;

    /// <summary>
    /// The record and its chain are good, but a key it names is gone from this device or the OS invalidated it (for
    /// example after the lock screen was turned off). Recover, don't delete: <see cref="Chain"/> is where recovery or
    /// re-adding this device starts.
    /// </summary>
    /// <param name="AccountId">The account id.</param>
    /// <param name="Chain">The saved chain, verified for the account and level.</param>
    /// <param name="Reason">Why, for logs; it names no stored value.</param>
    public sealed record KeysUnusable(string AccountId, Bam.Protocol.Accounts.AccountKeyChain Chain, string Reason) : ProfileLoad;

    /// <summary>
    /// Something is saved but can't be used: it doesn't parse, its chain doesn't verify or belongs to another account or
    /// level, or its key ids aren't this account's keys. The record is left in place for the app to show or delete.
    /// </summary>
    /// <param name="Reason">Why, for logs; it names no stored value.</param>
    public sealed record Unreadable(string Reason) : ProfileLoad;

    /// <summary>
    /// The record is good but its chain file is missing, damaged, or isn't the chain the record names: on iOS, for
    /// instance, the record and keys survive a reinstall and app files don't. The chain is public, so pull it again (from
    /// the account's home or another device) and save it with <see cref="ProfileVault.SaveRecoveredAsync"/>, which
    /// refuses a pulled chain that doesn't reach this record's length and head (<see cref="Admits"/>), so a stale source
    /// can't move the device back. Never recover through <see cref="ProfileVault.SaveAsync"/>, which takes any chain that
    /// verifies, older ones included, for deliberate fork saves. Don't delete the record or its keys for this.
    /// </summary>
    /// <param name="AccountId">The account.</param>
    /// <param name="DeviceKey">This device's key on the account.</param>
    /// <param name="RequestKey">This device's request key.</param>
    /// <param name="DeviceLabel">The device's label on the account.</param>
    /// <param name="ChainLength">The number of entries in the chain last saved.</param>
    /// <param name="ChainHead">The hash of that chain's last entry, which a pulled chain of that length should end with.</param>
    /// <param name="Reason">Why, for logs.</param>
    public sealed record ChainNeeded(string AccountId, Bam.Encryption.DeviceKeys.DeviceKeyId DeviceKey, Bam.Encryption.DeviceKeys.DeviceKeyId RequestKey, string DeviceLabel,
        long ChainLength, string ChainHead, string Reason) : ProfileLoad
    {
        /// <summary>Whether <paramref name="chain"/> reaches the saved anchor: at least <see cref="ChainLength"/> entries, the first that many ending in <see cref="ChainHead"/>.</summary>
        /// <param name="chain">A pulled chain.</param>
        /// <returns>Whether it reaches the chain last saved. It doesn't verify the chain: <see cref="ProfileVault.SaveRecoveredAsync"/> does, so never treat this alone as acceptance.</returns>
        public bool Admits(Bam.Protocol.Accounts.AccountKeyChain chain)
        {
            ArgumentNullException.ThrowIfNull(chain);
            return ChainLength >= 1 && chain.NextSeq >= ChainLength
                && string.Equals(new Bam.Protocol.Accounts.AccountKeyChain(chain.Envelopes.Take((int)ChainLength)).NextPrev, ChainHead, StringComparison.Ordinal);
        }
    }
}
