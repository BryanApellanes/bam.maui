using Bam.Encryption;
using Bam.Encryption.DeviceKeys;
using Bam.Maui.Accounts;
using Bam.Protocol.Accounts;

namespace Bam.Maui.Sample;

/// <summary>Builds the Account tab's services for one level from the stores it's given (bam.maui#119).</summary>
public static class SampleAccounts
{
    /// <summary>The app-data subfolder that holds account chain files.</summary>
    public const string FolderName = "accounts";

    /// <summary>Builds the tab.</summary>
    /// <param name="level">The level whose profiles the tab holds.</param>
    /// <param name="secure">The secure store for profile records.</param>
    /// <param name="files">The app file store for chain files.</param>
    /// <param name="keys">The device key store, or null when the device has none.</param>
    /// <param name="kind">What kind of device this is.</param>
    /// <returns>The tab.</returns>
    public static AccountTab Tab(ProcessModes level, ISecureValueStore secure, IAppFileStore files, IDeviceKeyStore? keys, DeviceKind kind)
    {
        ArgumentNullException.ThrowIfNull(secure);
        ArgumentNullException.ThrowIfNull(files);
        AccountKeyServiceOptions options = new AccountKeyServiceOptions { Level = level };
        AccountKeyChainVerifier verifier = new AccountKeyChainVerifier(new AccountKeyChainOptions { ExpectedLevel = level }, new DetachedSignatureVerifier());
        if (keys is null)
        {
            // A device with no key store can't have created a profile, and the tab offers no create. The vault still lists
            // what's saved; any record found loads as KeysUnusable, which is true: this device holds no keys for it.
            return new AccountTab(new ProfileVault(secure, files, new InMemoryDeviceKeyStore(), verifier, options), null, null, kind);
        }
        ProfileVault vault = new ProfileVault(secure, files, keys, verifier, options);
        AccountKeyService service = new AccountKeyService(keys, new AccountKeyChainAppender(verifier, keys), Array.Empty<IChainPushTarget>(), options);
        return new AccountTab(vault, service, keys, kind);
    }
}
