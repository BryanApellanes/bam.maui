namespace Bam.Maui.Sample;

/// <summary>
/// <see cref="Bam.Maui.Accounts.ISecureValueStore"/> over MAUI's <see cref="SecureStorage"/> (bam.maui#119): the
/// Android Keystore-backed encrypted preferences on Android, and the user's DPAPI-protected app data on Windows.
/// </summary>
/// <remarks>
/// Neither store leaves the device: the Android manifest sets <c>allowBackup="false"</c>, and Windows keeps app data
/// out of roaming. An integrator that turns backups on must exclude this store and the app-data folder's
/// <c>accounts</c> directory, or a restore brings back profiles whose keys are gone.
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
    public Task SetAsync(string key, string value) => _storage.SetAsync(key, value);

    /// <inheritdoc />
    public Task<bool> RemoveAsync(string key) => Task.FromResult(_storage.Remove(key));
}
