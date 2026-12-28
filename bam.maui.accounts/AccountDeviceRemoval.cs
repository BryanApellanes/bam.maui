using Bam.Encryption.DeviceKeys;
using Bam.Protocol.Accounts;

namespace Bam.Maui.Accounts;

/// <summary>
/// Signs the chain's <c>remove-device</c> for another listed device (bam.maui#157, relay device pairing): a device that was
/// added but never set up, or that the person no longer wants. This device's key signs it, with a prompt, as an add does.
/// It never removes this device itself, and refuses before the prompt when it can't tell which device that is. Save the
/// returned profile and push the new head afterwards, as after an add.
/// </summary>
public sealed class AccountDeviceRemoval
{
    private readonly IDeviceKeyStore _keys;
    private readonly AccountKeyChainAppender _appender;
    private readonly AccountKeyChainVerifier _verifier;

    /// <summary>Makes the removal.</summary>
    /// <param name="keys">This device's key store, to tell this device's key from the one being removed.</param>
    /// <param name="appender">The appender that signs with this device's key.</param>
    /// <param name="verifier">The verifier for this level's chains.</param>
    public AccountDeviceRemoval(IDeviceKeyStore keys, AccountKeyChainAppender appender, AccountKeyChainVerifier verifier)
    {
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(appender);
        ArgumentNullException.ThrowIfNull(verifier);
        _keys = keys;
        _appender = appender;
        _verifier = verifier;
    }

    /// <summary>Signs <c>remove-device</c> for the device with this key fingerprint, retired.</summary>
    /// <param name="profile">This device's profile.</param>
    /// <param name="deviceFingerprint">The device key fingerprint to remove, as the chain lists it.</param>
    /// <param name="promptReason">Shown in this device's prompt; by default it says a device is being removed.</param>
    /// <param name="cancellationToken">Cancels before signing; a cancelled prompt can be tried again.</param>
    /// <returns>The outcome; never throws for the chain's content or the key store.</returns>
    public async Task<DeviceRemoval> RemoveAsync(AccountProfile profile, string deviceFingerprint, string? promptReason = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceFingerprint);
        AccountKeyVerification verification;
        try
        {
            verification = _verifier.Verify(profile.Chain);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidOperationException)
        {
            return new DeviceRemoval.Rejected("This device's saved chain can't be read; load the profile again.");
        }
        if (verification is not AccountKeyVerification.Verified verified
            || verified.State.AccountId != profile.AccountId || verified.State.Level != profile.Level)
        {
            return new DeviceRemoval.Rejected("This device's saved chain doesn't verify; load the profile again.");
        }
        string? self = await ThisDeviceAsync(profile).ConfigureAwait(false);
        if (self is null)
        {
            return new DeviceRemoval.Rejected("This device's key can't be read, so the removal can't be checked; nothing was signed.");
        }
        if (string.Equals(self, deviceFingerprint, StringComparison.Ordinal))
        {
            // The chain allows a key to remove itself; this flow never does: it is for another device.
            return new DeviceRemoval.Rejected("This is the device you're using; it can't remove itself here.");
        }
        if (!verified.State.Devices.ContainsKey(deviceFingerprint))
        {
            // Already removed, or never added: the add can be settled without signing anything.
            return new DeviceRemoval.NotListed(profile);
        }
        RemoveDeviceOperation operation = new RemoveDeviceOperation(deviceFingerprint, AccountKeyRemovalReason.Retired, null);
        AccountKeyAppendResult appended;
        try
        {
            appended = await _appender.AppendAsync(profile.Chain, operation, profile.DeviceKey, promptReason ?? "Remove a device from your account", cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new DeviceRemoval.DeviceKeyFailed(new DeviceKeyError(DeviceKeyErrorCategory.Cancelled, "Removing the device was cancelled."));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The type, not the message: a store's message can carry the native key name.
            return new DeviceRemoval.DeviceKeyFailed(new DeviceKeyError(DeviceKeyErrorCategory.PlatformFailure, "The device key store failed: " + ex.GetType().Name + "."));
        }
        return appended switch
        {
            AccountKeyAppendResult.Appended removed => new DeviceRemoval.Removed(profile with { Chain = removed.Chain }, removed),
            AccountKeyAppendResult.Refused refused => new DeviceRemoval.Refused(refused),
            AccountKeyAppendResult.DeviceKeyFailed failed => new DeviceRemoval.DeviceKeyFailed(failed.Error),
            _ => new DeviceRemoval.DeviceKeyFailed(new DeviceKeyError(DeviceKeyErrorCategory.InvalidRequest, "The appender failed without saying why."))
        };
    }

    // This device's key fingerprint, or null when the key store can't give it.
    private async Task<string?> ThisDeviceAsync(AccountProfile profile)
    {
        try
        {
            DeviceKeyResult<DeviceKeyInfo> device = await _keys.GetAsync(profile.DeviceKey).ConfigureAwait(false);
            return device.Succeeded && device.Value is not null && !string.IsNullOrEmpty(device.Value.Fingerprint) ? device.Value.Fingerprint : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }
}

/// <summary>What <see cref="AccountDeviceRemoval.RemoveAsync"/> gives back.</summary>
public abstract record DeviceRemoval
{
    private DeviceRemoval()
    {
    }

    /// <summary>The device is off the chain. Save <see cref="Profile"/> and push the new head.</summary>
    /// <param name="Profile">This device's profile with the new chain.</param>
    /// <param name="Appended">The <c>remove-device</c> entry, envelope and new chain.</param>
    public sealed record Removed(AccountProfile Profile, AccountKeyAppendResult.Appended Appended) : DeviceRemoval;

    /// <summary>The chain doesn't list the device: nothing to sign, and the add can be settled.</summary>
    /// <param name="Profile">This device's profile, unchanged.</param>
    public sealed record NotListed(AccountProfile Profile) : DeviceRemoval;

    /// <summary>This device's saved chain can't be used. Nothing was signed.</summary>
    /// <param name="Reason">Why.</param>
    public sealed record Rejected(string Reason) : DeviceRemoval;

    /// <summary>The appender refused the entry.</summary>
    /// <param name="Refusal">Its refusal.</param>
    public sealed record Refused(AccountKeyAppendResult.Refused Refusal) : DeviceRemoval;

    /// <summary>The device key didn't sign: cancelled, locked out, or the store failed. It can be tried again.</summary>
    /// <param name="Error">The key store's error.</param>
    public sealed record DeviceKeyFailed(DeviceKeyError Error) : DeviceRemoval;
}
