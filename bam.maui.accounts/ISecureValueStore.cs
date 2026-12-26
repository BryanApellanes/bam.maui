namespace Bam.Maui.Accounts;

/// <summary>
/// Small strings kept where only this app can read them, encrypted at rest by the platform. MAUI's
/// <c>SecureStorage</c> backs it on a device; <see cref="InMemorySecureValueStore"/> backs tests. It's the seam
/// <see cref="ProfileVault"/> stores through, so the vault has no platform code. Register one instance per underlying
/// storage: vaults serialize their index updates per <see cref="ISecureValueStore"/> instance.
/// </summary>
public interface ISecureValueStore
{
    /// <summary>The value stored under <paramref name="key"/>, or null when there is none.</summary>
    /// <param name="key">The key.</param>
    /// <returns>The value, or null.</returns>
    Task<string?> GetAsync(string key);

    /// <summary>Stores <paramref name="value"/> under <paramref name="key"/>, replacing any value there.</summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The value.</param>
    /// <returns>A task that completes when the value is stored.</returns>
    Task SetAsync(string key, string value);

    /// <summary>Removes the value under <paramref name="key"/>.</summary>
    /// <param name="key">The key.</param>
    /// <returns>Whether there was a value to remove.</returns>
    Task<bool> RemoveAsync(string key);
}
