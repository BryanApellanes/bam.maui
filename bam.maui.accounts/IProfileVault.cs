namespace Bam.Maui.Accounts;

/// <summary>
/// Keeps this device's account profiles between runs (bam.maui#36): the account id, level, label, the store ids of
/// its keys, and the chain. Save a new profile before pushing its genesis, so an app closed mid-push still has it.
/// Each vault serves one level; profiles of other levels on the device are invisible to it.
/// </summary>
public interface IProfileVault
{
    /// <summary>
    /// Saves <paramref name="profile"/>, replacing any saved profile with its account id. The profile must pass the
    /// checks <see cref="LoadAsync"/> makes, so a good record is never replaced by one that won't load.
    /// </summary>
    /// <param name="profile">The profile; its level and key scope must be the vault's.</param>
    /// <returns>A task that completes when the profile is stored.</returns>
    /// <exception cref="ArgumentException">The profile wouldn't load: another level or scope, invalid or identical key ids, keys that aren't its chain's, or a chain that doesn't verify.</exception>
    /// <exception cref="InvalidOperationException">The device key store couldn't be read to check the keys, the index can't be completed, or a newer version of the app saved the existing record.</exception>
    Task SaveAsync(AccountProfile profile);

    /// <summary>Loads the profile saved for <paramref name="accountId"/>, checking its chain and keys on the way.</summary>
    /// <param name="accountId">The account id.</param>
    /// <returns>The result; never thrown.</returns>
    Task<ProfileLoad> LoadAsync(string accountId);

    /// <summary>The account ids saved at this vault's level, rebuilding the index if it's missing or damaged.</summary>
    /// <returns>The ids and how complete they are. A listed id can load as <see cref="ProfileLoad.NotFound"/>: a save writes the index before the record.</returns>
    /// <exception cref="Exception">Whatever the secure store throws; unlike <see cref="LoadAsync"/>, listing passes store failures on.</exception>
    Task<ProfileList> ListAsync();

    /// <summary>Forgets the saved profile for <paramref name="accountId"/>. Its keys stay in the device key store.</summary>
    /// <param name="accountId">The account id.</param>
    /// <returns>Whether there was a profile to forget.</returns>
    Task<bool> DeleteAsync(string accountId);
}
