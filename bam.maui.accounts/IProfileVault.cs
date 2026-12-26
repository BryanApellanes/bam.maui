namespace Bam.Maui.Accounts;

/// <summary>
/// Keeps this device's account profiles between runs (bam.maui#36): the account id, level, label, the store ids of
/// its keys, and the chain. Save a new profile before pushing its genesis, so an app closed mid-push still has it.
/// Each vault serves one level; profiles of other levels on the device are invisible to it.
/// </summary>
public interface IProfileVault
{
    /// <summary>Saves <paramref name="profile"/>, replacing any saved profile with its account id.</summary>
    /// <param name="profile">The profile; its level must be the vault's.</param>
    /// <returns>A task that completes when the profile is stored.</returns>
    Task SaveAsync(AccountProfile profile);

    /// <summary>Loads the profile saved for <paramref name="accountId"/>, checking its chain on the way.</summary>
    /// <param name="accountId">The account id.</param>
    /// <returns>The result; never thrown.</returns>
    Task<ProfileLoad> LoadAsync(string accountId);

    /// <summary>The account ids saved at this vault's level, in the order they were first saved.</summary>
    /// <returns>The ids.</returns>
    Task<IReadOnlyList<string>> ListAsync();

    /// <summary>Forgets the saved profile for <paramref name="accountId"/>. Its keys stay in the device key store.</summary>
    /// <param name="accountId">The account id.</param>
    /// <returns>Whether there was a profile to forget.</returns>
    Task<bool> DeleteAsync(string accountId);
}
