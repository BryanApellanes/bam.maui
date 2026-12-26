using Bam.Encryption;
using Bam.Encryption.DeviceKeys;
using Bam.Protocol.Accounts;
using Org.BouncyCastle.Security;

namespace Bam.Maui.Accounts;

/// <summary>
/// Adds a second device to a profile as a second authority (bam.maui#36, Q5 a), so losing one device doesn't lose the
/// account. Three steps, with the transport between devices left to the caller (a QR code, or a linked domain):
/// <list type="number">
/// <item>The existing device makes a <see cref="DeviceInvite"/> (<see cref="CreateInvite"/>) and shows it.</item>
/// <item>The new device answers with <see cref="JoinAsync"/>: it makes hardware-backed device and request keys in the
/// level's scope and signs a <see cref="JoinRequest"/> with the new device key, behind its owner's prompt.</item>
/// <item>The existing device checks the request against its invite and adds the new device with
/// <see cref="AddDeviceAsync"/>, behind its own owner's prompt. The new device then reads the new chain with
/// <see cref="CompleteJoinAsync"/> and saves its own profile.</item>
/// </list>
/// The chain names the new device by <see cref="NeutralDeviceLabel"/> only, numbered after the devices already on it.
/// Nothing here pushes: the caller saves the profile and pushes the head, as after creation. Results never throw for
/// bad input from the other device; argument errors from this device's own caller do.
/// </summary>
public sealed class DevicePairing
{
    private readonly IDeviceKeyStore _store;
    private readonly AccountKeyChainAppender _appender;
    private readonly AccountKeyChainVerifier _verifier;
    private readonly AccountKeyServiceOptions _options;
    private readonly TimeProvider _time;
    private readonly DetachedSignatureVerifier _signatures = new DetachedSignatureVerifier();

    /// <summary>Creates the pairing helper.</summary>
    /// <param name="store">This device's key store.</param>
    /// <param name="appender">Signs entries with <paramref name="store"/>'s keys; at the options' level.</param>
    /// <param name="verifier">Verifies chains at the options' level.</param>
    /// <param name="options">The same options as the <see cref="AccountKeyService"/>.</param>
    /// <param name="time">The clock for invites; the system clock when null.</param>
    public DevicePairing(IDeviceKeyStore store, AccountKeyChainAppender appender, AccountKeyChainVerifier verifier, AccountKeyServiceOptions options, TimeProvider? time = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _appender = appender ?? throw new ArgumentNullException(nameof(appender));
        _verifier = verifier ?? throw new ArgumentNullException(nameof(verifier));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        if (string.IsNullOrWhiteSpace(_options.EffectiveScope))
        {
            throw new ArgumentException("The key scope is empty.", nameof(options));
        }
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Step 1, on the existing device: an invite for its profile's account.</summary>
    /// <param name="profile">This device's profile, at this helper's level.</param>
    /// <param name="lifetime">How long the invite lasts; <see cref="DeviceInvite.DefaultLifetime"/> when null.</param>
    /// <returns>The invite to show.</returns>
    public DeviceInvite CreateInvite(AccountProfile profile, TimeSpan? lifetime = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (profile.Level != _options.Level)
        {
            throw new ArgumentException("The profile is for another level.", nameof(profile));
        }
        return DeviceInvite.Create(profile, _time.GetUtcNow(), lifetime);
    }

    /// <summary>Step 2, on the new device: makes its keys and signs the join request.</summary>
    /// <param name="invite">The invite read from the existing device.</param>
    /// <param name="kind">What this device is.</param>
    /// <param name="promptReason">Shown in the prompt for the new device key's first signature.</param>
    /// <param name="cancellationToken">Cancels the step; any key made is deleted.</param>
    /// <returns>The outcome; never throws for the invite's content.</returns>
    public async Task<JoinStart> JoinAsync(DeviceInvite invite, DeviceKind kind, string? promptReason = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(invite);
        if (invite.Level != _options.Level)
        {
            return new JoinStart.InviteRejected("The invite is for another level of the app.");
        }
        if (invite.IsExpired(_time.GetUtcNow()))
        {
            return new JoinStart.InviteRejected("The invite has expired. Ask for a new one.");
        }
        DeviceKeyInfo? device = null;
        DeviceKeyInfo? request = null;
        JoinStart start;
        try
        {
            DeviceKeyCapabilities capabilities = await _store.GetCapabilitiesAsync(cancellationToken).ConfigureAwait(false);
            string? unsupported = AccountKeyService.Unsupported(capabilities);
            if (unsupported is not null)
            {
                return new JoinStart.Unsupported(unsupported);
            }
            DeviceKeyResult<DeviceKeyInfo> madeDevice = await CreateKeyAsync(DeviceKeyAccess.BiometryOrDevicePasscode, cancellationToken).ConfigureAwait(false);
            device = madeDevice.Value;
            if (!madeDevice.Succeeded || device is null)
            {
                return await FailJoinAsync(madeDevice.Error, device, null).ConfigureAwait(false);
            }
            DeviceKeyResult<DeviceKeyInfo> madeRequest = await CreateKeyAsync(DeviceKeyAccess.None, cancellationToken).ConfigureAwait(false);
            request = madeRequest.Value;
            if (!madeRequest.Succeeded || request is null)
            {
                return await FailJoinAsync(madeRequest.Error, device, request).ConfigureAwait(false);
            }
            byte[] payload = JoinRequest.Payload(invite.AccountId, invite.Level, invite.Nonce, device.PublicKeySpki, request.PublicKeySpki, device.Protection, kind);
            DeviceKeyResult<DeviceKeySignature> signed = await _store.SignAsync(device.Id, payload, promptReason, cancellationToken).ConfigureAwait(false);
            if (!signed.Succeeded || signed.Value is null)
            {
                return await FailJoinAsync(signed.Error, device, request).ConfigureAwait(false);
            }
            JoinRequest joinRequest = new JoinRequest(invite.AccountId, invite.Level, invite.Nonce, device.PublicKeySpki, request.PublicKeySpki, device.Protection, kind, signed.Value.Der);
            AccountDeviceKey listed = new AccountDeviceKey(device.PublicKeySpki, request.PublicKeySpki, string.Empty, device.Protection);
            start = new JoinStart.Started(joinRequest, new PendingJoin(invite, kind, device.Id, request.Id, listed.DeviceFingerprint, listed.RequestFingerprint));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            start = await FailJoinAsync(new DeviceKeyError(DeviceKeyErrorCategory.Cancelled, "Joining was cancelled."), device, request).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            start = await FailJoinAsync(new DeviceKeyError(DeviceKeyErrorCategory.PlatformFailure, "The device key store failed: " + ex.GetType().Name + "."), device, request).ConfigureAwait(false);
        }
        return start;
    }

    /// <summary>Step 3, on the existing device: checks the join request against the invite and adds the new device.</summary>
    /// <param name="profile">This device's profile.</param>
    /// <param name="invite">The invite this device made and still holds.</param>
    /// <param name="request">The join request read from the new device.</param>
    /// <param name="promptReason">Shown in this device's prompt before it signs.</param>
    /// <param name="cancellationToken">Cancels the step.</param>
    /// <returns>The outcome; never throws for the request's content.</returns>
    public async Task<DeviceAddition> AddDeviceAsync(AccountProfile profile, DeviceInvite invite, JoinRequest request, string? promptReason = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(invite);
        ArgumentNullException.ThrowIfNull(request);
        if (profile.Level != _options.Level || invite.AccountId != profile.AccountId || invite.Level != profile.Level)
        {
            throw new ArgumentException("The invite isn't for this profile.", nameof(invite));
        }
        if (invite.IsExpired(_time.GetUtcNow()))
        {
            return new DeviceAddition.Rejected("The invite has expired. Make a new one.");
        }
        if (!string.Equals(request.AccountId, invite.AccountId, StringComparison.Ordinal) || request.Level != invite.Level
            || !string.Equals(request.Nonce, invite.Nonce, StringComparison.Ordinal))
        {
            return new DeviceAddition.Rejected("The join request doesn't answer this invite.");
        }
        if (!Enum.IsDefined(request.Kind) || !Enum.IsDefined(request.Protection) || request.Protection < DeviceKeyProtection.Hardware)
        {
            return new DeviceAddition.Rejected("The join request's device can't hold an account's keys.");
        }
        if (request.DeviceSpki is null || request.RequestSpki is null || request.Signature is null
            || request.DeviceSpki.AsSpan().SequenceEqual(request.RequestSpki) || !SignatureVerifies(request))
        {
            return new DeviceAddition.Rejected("The join request's signature doesn't verify.");
        }
        if (_verifier.Verify(profile.Chain) is not AccountKeyVerification.Verified verified
            || verified.State.AccountId != profile.AccountId || verified.State.Level != profile.Level)
        {
            return new DeviceAddition.Rejected("This device's saved chain doesn't verify; load the profile again.");
        }
        AccountKeyState state = verified.State;
        AccountDeviceKey candidate = new AccountDeviceKey(request.DeviceSpki, request.RequestSpki, string.Empty, request.Protection);
        HashSet<string> held = new HashSet<string>(state.Devices.Keys.Concat(state.Devices.Values.Select(record => record.Key.RequestFingerprint)), StringComparer.Ordinal);
        if (held.Contains(candidate.DeviceFingerprint) || held.Contains(candidate.RequestFingerprint))
        {
            // A key the chain once held and removed is refused by the appender itself.
            return new DeviceAddition.Rejected("That device's keys are already on the account.");
        }
        string label = NeutralDeviceLabel.For(request.Kind, state.Devices.Values.Select(record => record.Key.Name));
        AddDeviceOperation operation = new AddDeviceOperation(new AccountDeviceKey(request.DeviceSpki, request.RequestSpki, label, request.Protection));
        AccountKeyAppendResult appended;
        try
        {
            appended = await _appender.AppendAsync(profile.Chain, operation, profile.DeviceKey, promptReason, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new DeviceAddition.DeviceKeyFailed(new DeviceKeyError(DeviceKeyErrorCategory.Cancelled, "Adding the device was cancelled."));
        }
        return appended switch
        {
            AccountKeyAppendResult.Appended added => new DeviceAddition.Added(profile with { Chain = added.Chain }, added),
            AccountKeyAppendResult.Refused refused => new DeviceAddition.Refused(refused),
            AccountKeyAppendResult.DeviceKeyFailed failed => new DeviceAddition.DeviceKeyFailed(failed.Error),
            _ => new DeviceAddition.DeviceKeyFailed(new DeviceKeyError(DeviceKeyErrorCategory.InvalidRequest, "The appender failed without saying why."))
        };
    }

    /// <summary>Step 3, on the new device: reads the chain the existing device sent and, once it lists this device, gives the profile to save.</summary>
    /// <param name="pending">What <see cref="JoinAsync"/> returned.</param>
    /// <param name="chain">The account's chain, from the existing device or a linked domain.</param>
    /// <returns>The outcome; never throws for the chain's content.</returns>
    public JoinCompletion CompleteJoin(PendingJoin pending, AccountKeyChain chain)
    {
        ArgumentNullException.ThrowIfNull(pending);
        ArgumentNullException.ThrowIfNull(chain);
        AccountKeyVerification verification;
        try
        {
            verification = _verifier.Verify(chain);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidOperationException)
        {
            return new JoinCompletion.Rejected("The chain can't be read.");
        }
        if (verification is not AccountKeyVerification.Verified verified)
        {
            return new JoinCompletion.Rejected("The chain doesn't verify.");
        }
        if (verified.State.AccountId != pending.Invite.AccountId || verified.State.Level != pending.Invite.Level)
        {
            return new JoinCompletion.Rejected("The chain is another account's.");
        }
        if (!verified.State.Devices.TryGetValue(pending.DeviceFingerprint, out AccountDeviceRecord? record)
            || record.Key.RequestFingerprint != pending.RequestFingerprint)
        {
            return new JoinCompletion.NotYet();
        }
        return new JoinCompletion.Joined(new AccountProfile(pending.Invite.AccountId, pending.Invite.Level, pending.DeviceKey, pending.RequestKey, record.Key.Name, chain));
    }

    /// <summary>Step 3 as a task, for callers that read the chain asynchronously; the same as <see cref="CompleteJoin"/>.</summary>
    /// <param name="pending">What <see cref="JoinAsync"/> returned.</param>
    /// <param name="chain">The account's chain.</param>
    /// <returns>The outcome.</returns>
    public Task<JoinCompletion> CompleteJoinAsync(PendingJoin pending, AccountKeyChain chain) => Task.FromResult(CompleteJoin(pending, chain));

    /// <summary>Gives up a join that won't finish: deletes the keys <see cref="JoinAsync"/> made. Don't call it once joined.</summary>
    /// <param name="pending">What <see cref="JoinAsync"/> returned.</param>
    /// <returns>A task.</returns>
    public async Task CancelJoinAsync(PendingJoin pending)
    {
        ArgumentNullException.ThrowIfNull(pending);
        await DeleteAsync(pending.DeviceKey).ConfigureAwait(false);
        await DeleteAsync(pending.RequestKey).ConfigureAwait(false);
    }

    private bool SignatureVerifies(JoinRequest request)
    {
        try
        {
            IPublicKey key = new EccPublicKey(PublicKeyFactory.CreateKey(request.DeviceSpki));
            return _signatures.Verify(request.SignedPayload(), request.Signature, key, AccountKeyChainVerifier.DeviceKeyAlgorithm).Success;
        }
        catch (Exception)
        {
            // Not a key, or not a signature: either way it doesn't verify.
            return false;
        }
    }

    private Task<DeviceKeyResult<DeviceKeyInfo>> CreateKeyAsync(DeviceKeyAccess access, CancellationToken cancellationToken)
    {
        DeviceKeyCreateRequest request = new DeviceKeyCreateRequest
        {
            Scope = _options.EffectiveScope,
            Access = access,
            MinimumProtection = DeviceKeyProtection.Hardware
        };
        return Task.Run(() => _store.CreateAsync(request, cancellationToken), cancellationToken);
    }

    private async Task<JoinStart> FailJoinAsync(DeviceKeyError? error, DeviceKeyInfo? device, DeviceKeyInfo? request)
    {
        await DeleteAsync(device?.Id).ConfigureAwait(false);
        await DeleteAsync(request?.Id).ConfigureAwait(false);
        return new JoinStart.DeviceKeyFailed(error ?? new DeviceKeyError(DeviceKeyErrorCategory.InvalidRequest, "The device key store failed without saying why."));
    }

    private async Task DeleteAsync(DeviceKeyId? id)
    {
        if (id is null)
        {
            return;
        }
        try
        {
            await _store.DeleteAsync(id, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Deleting is idempotent; a key left behind stays in the level's scope, where the store's listing shows it.
        }
    }
}
