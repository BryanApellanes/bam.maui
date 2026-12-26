namespace Bam.Maui.Sample;

/// <summary>
/// <see cref="Bam.Maui.Accounts.ISecureValueStore"/> over MAUI's <see cref="ISecureStorage"/> (bam.maui#119): the
/// Android Keystore-backed encrypted preferences on Android, and DPAPI-protected app data on Windows.
/// </summary>
/// <remarks>
/// <para>
/// <b>Writes are read back.</b> MAUI's Android <c>SetAsync</c> does nothing and reports success when it can't open its
/// encrypted preferences. <see cref="SetAsync"/> reads the value back and throws when it isn't there, so a vault save
/// fails instead of reporting a profile it didn't keep.
/// </para>
/// <para>
/// <b>A corrupt store reads as empty.</b> When MAUI can't decrypt its preferences (after a restore onto another device,
/// say), it deletes them all and returns null. The vault then lists no profile, rather than reporting the store as
/// unavailable, and any profile it held is gone from this device.
/// </para>
/// <para>
/// <b>Neither store is backed up or transferred.</b> The sample's Android manifest turns backup off and its data
/// extraction rules exclude every domain from cloud backup and device-to-device transfer. See the README's "Account
/// profiles" section for what an integrator must do.
/// </para>
/// </remarks>
public sealed class MauiSecureValueStore : Bam.Maui.Accounts.ISecureValueStore
{
    private readonly ISecureStorage _storage;

    /// <summary>Creates the store.</summary>
    /// <param name="storage">MAUI's secure storage, normally <see cref="SecureStorage.Default"/>.</param>
    public MauiSecureValueStore(ISecureStorage storage)
    {
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
    }

    /// <inheritdoc />
    public Task<string?> GetAsync(string key) => _storage.GetAsync(key);

    /// <inheritdoc />
    /// <exception cref="IOException">The value read back isn't the value written.</exception>
    public async Task SetAsync(string key, string value)
    {
        await _storage.SetAsync(key, value).ConfigureAwait(false);
        string? stored = await _storage.GetAsync(key).ConfigureAwait(false);
        if (!string.Equals(stored, value, StringComparison.Ordinal))
        {
            throw new IOException("The secure store didn't keep the value written.");
        }
    }

    /// <inheritdoc />
    /// <remarks>MAUI's Android <c>Remove</c> reports true whether or not there was a value, so this reads first.</remarks>
    public async Task<bool> RemoveAsync(string key)
    {
        bool present = await _storage.GetAsync(key).ConfigureAwait(false) is not null;
        bool removed = _storage.Remove(key);
        return present && removed;
    }
}
