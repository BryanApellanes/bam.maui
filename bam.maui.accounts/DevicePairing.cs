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
/// <item>The new device shows <see cref="PendingJoin.VerificationCode"/>. The owner types it into the existing device,
/// which checks the request and adds the new device with <see cref="AddDeviceAsync"/>, behind its own owner's prompt.
/// The new device then reads the new chain with <see cref="CompleteJoin"/> and saves its own profile.</item>
/// </list>
/// Invites are single-use and held by this instance: <see cref="AddDeviceAsync"/> finds the invite by the request's
/// nonce, refuses one it didn't issue, has used, or that expired, and uses it up on success or after
/// <see cref="MaxCodeAttempts"/> wrong codes. Keep one instance for the life of the app process; an invite outlived by
/// its instance is simply lost, which at five minutes costs a new QR code.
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
    private readonly Dictionary<string, IssuedInvite> _issued = new Dictionary<string, IssuedInvite>(StringComparer.Ordinal);
    private readonly object _issuedLock = new object();

    /// <summary>Wrong codes an invite takes before it's used up.</summary>
    public const int MaxCodeAttempts = 3;

    /// <summary>How far ahead the new device's clock may run before it calls a good invite expired; the existing device enforces expiry exactly.</summary>
    public static readonly TimeSpan JoinClockSkew = TimeSpan.FromMinutes(2);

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
        DeviceInvite invite = DeviceInvite.Create(profile, _time.GetUtcNow(), lifetime);
        lock (_issuedLock)
        {
            Prune();
            _issued[invite.Nonce] = new IssuedInvite(invite);
        }
        return invite;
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
        if (!ProfileVault.IsAccountId(invite.AccountId) || !DeviceInvite.IsNonce(invite.Nonce))
        {
            return new JoinStart.InviteRejected("The invite isn't well formed.");
        }
        if (invite.IsExpired(_time.GetUtcNow() - JoinClockSkew))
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
            start = new JoinStart.Started(joinRequest, new PendingJoin(invite, kind, device.Id, request.Id, listed.DeviceFingerprint, listed.RequestFingerprint,
                joinRequest.VerificationCode));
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

    /// <summary>Step 3, on the existing device: checks the join request against the invite it answers and adds the new device.</summary>
    /// <param name="profile">This device's profile.</param>
    /// <param name="request">The join request read from the new device.</param>
    /// <param name="verificationCode">The code the owner typed, as the new device shows it.</param>
    /// <param name="promptReason">Shown in this device's prompt before it signs; by default it names the code.</param>
    /// <param name="cancellationToken">Cancels the step.</param>
    /// <returns>The outcome; never throws for the request's content.</returns>
    public async Task<DeviceAddition> AddDeviceAsync(AccountProfile profile, JoinRequest request, string verificationCode, string? promptReason = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(request);
        if (profile.Level != _options.Level)
        {
            throw new ArgumentException("The profile is for another level.", nameof(profile));
        }
        IssuedInvite? issued;
        lock (_issuedLock)
        {
            Prune();
            if (request.Nonce is null || !_issued.TryGetValue(request.Nonce, out issued) || issued.InUse)
            {
                return new DeviceAddition.Rejected("The join request doesn't answer an open invite from this device. Make a new invite.");
            }
            if (issued.Invite.AccountId != profile.AccountId || issued.Invite.Level != profile.Level
                || !string.Equals(request.AccountId, issued.Invite.AccountId, StringComparison.Ordinal) || request.Level != issued.Invite.Level)
            {
                return new DeviceAddition.Rejected("The join request doesn't answer this profile's invite.");
            }
            if (!CodeMatches(request, verificationCode))
            {
                issued.WrongCodes++;
                if (issued.WrongCodes >= MaxCodeAttempts)
                {
                    _issued.Remove(request.Nonce);
                    return new DeviceAddition.Rejected("The code didn't match " + MaxCodeAttempts + " times, so the invite is used up. Make a new invite.");
                }
                return new DeviceAddition.Rejected("The code doesn't match the one on the new device.");
            }
            // Held while this request is checked and signed, so a second request can't use the same invite meanwhile.
            issued.InUse = true;
        }
        DeviceAddition result = await AddCheckedAsync(profile, request, promptReason ?? "Add the device showing " + request.VerificationCode, cancellationToken).ConfigureAwait(false);
        lock (_issuedLock)
        {
            if (result is DeviceAddition.Added || result is DeviceAddition.Rejected)
            {
                // Used up: added, or answered by a request that doesn't check out.
                _issued.Remove(request.Nonce);
            }
            else
            {
                // The owner cancelled or the signature failed: the invite stays open for another try.
                issued.InUse = false;
            }
        }
        return result;
    }

    private async Task<DeviceAddition> AddCheckedAsync(AccountProfile profile, JoinRequest request, string promptReason, CancellationToken cancellationToken)
    {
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

    /// <summary>
    /// Gives up a join that won't finish: deletes the keys <see cref="JoinAsync"/> made. Once the device is on the
    /// chain those keys are an authority over the account, and deleting them loses that device for good; pass the
    /// latest chain you have, and the keys are kept when it lists this device.
    /// </summary>
    /// <param name="pending">What <see cref="JoinAsync"/> returned.</param>
    /// <param name="latest">The latest chain seen for the account, or null.</param>
    /// <returns>True when the keys were deleted; false when <paramref name="latest"/> shows the device joined.</returns>
    public async Task<bool> CancelJoinAsync(PendingJoin pending, AccountKeyChain? latest = null)
    {
        ArgumentNullException.ThrowIfNull(pending);
        if (latest is not null && CompleteJoin(pending, latest) is JoinCompletion.Joined)
        {
            return false;
        }
        await DeleteAsync(pending.DeviceKey).ConfigureAwait(false);
        await DeleteAsync(pending.RequestKey).ConfigureAwait(false);
        return true;
    }

    private static bool CodeMatches(JoinRequest request, string? typed)
    {
        if (typed is null || request.DeviceSpki is null || request.RequestSpki is null)
        {
            return false;
        }
        string expected;
        try
        {
            expected = request.VerificationCode;
        }
        catch (Exception ex) when (ex is ArgumentException or NullReferenceException)
        {
            return false;
        }
        string cleaned = new string(typed.Where(c => !char.IsWhiteSpace(c) && c != '-').ToArray());
        return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.ASCII.GetBytes(cleaned), System.Text.Encoding.ASCII.GetBytes(expected));
    }

    private void Prune()
    {
        DateTimeOffset now = _time.GetUtcNow();
        foreach (string nonce in _issued.Where(pair => pair.Value.Invite.IsExpired(now) && !pair.Value.InUse).Select(pair => pair.Key).ToList())
        {
            _issued.Remove(nonce);
        }
    }

    private sealed class IssuedInvite
    {
        public IssuedInvite(DeviceInvite invite) => Invite = invite;

        public DeviceInvite Invite { get; }

        public bool InUse { get; set; }

        public int WrongCodes { get; set; }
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
