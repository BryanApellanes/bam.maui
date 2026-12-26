using Bam.Encryption;
using Bam.Encryption.DeviceKeys;
using Bam.Protocol.Accounts;
using Org.BouncyCastle.Security;

namespace Bam.Maui.Accounts;

/// <summary>
/// Adds a second device to a profile as a second authority (bam.maui#36, Q5 a), so losing one device doesn't lose the
/// account. The messages between the devices are text the caller carries, by QR code face to face or through a relay:
/// <list type="number">
/// <item>Existing device: <see cref="CreateInvite"/> gives a <see cref="DeviceInvite"/> to show.</item>
/// <item>New device: <see cref="JoinAsync"/> makes hardware-backed device and request keys in the level's scope, signs a
/// <see cref="JoinRequest"/> with the new device key behind its owner's prompt, and sends only a
/// <see cref="JoinCommitment"/> to it.</item>
/// <item>Existing device: <see cref="AcceptCommitment"/> records the commitment and answers with a random
/// <see cref="JoinChallenge"/>.</item>
/// <item>New device: <see cref="Reveal"/> sends the <see cref="JoinReveal"/> and shows the six-digit code.</item>
/// <item>Existing device: the owner types that code, and <see cref="AddDeviceAsync"/> checks the reveal against the
/// commitment, the code, and the request itself, then appends <c>add-device</c> behind its own owner's prompt.</item>
/// <item>New device: <see cref="CompleteJoin"/> reads the new chain and gives the profile to save.</item>
/// </list>
/// The code comes from the committed request, the new device's secret and the existing device's challenge
/// (<see cref="JoinCode"/>), so a device that sees the real messages can't produce a request with the same code:
/// a stand-in has one chance in a million, and the owner's own device then fails to join, which they see.
/// Invites are single-use and held by this instance: one commitment per invite; an answer to an invite it didn't
/// issue, has used, or that expired is refused; a bad reveal or <see cref="MaxCodeAttempts"/> wrong codes use it up;
/// a cancelled prompt, a refusal or a store failure leaves it open. A join answers one challenge: the same one again gets
/// the same answer, a different one ends the join. A join answers only on the instance that started it. Keep one instance for the life of the app process (register
/// it as a singleton); an invite outlived by its instance is simply lost, which at five minutes costs a new QR code.
/// The new device's key attestation, when its platform gives one, is checked before the existing device's prompt
/// (bam.maui#116): one that doesn't verify ends the join, and a device that sends none can still join, but the prompt
/// says its hardware can't be checked (<see cref="JoinHardware"/>), unless the helper was made to require one.
/// The chain names the new device by <see cref="NeutralDeviceLabel"/> only. Nothing here pushes: the caller saves the
/// profile and pushes the head, as after creation. Results never throw for what the other device sent; argument
/// errors from this device's own caller do.
/// </summary>
public sealed class DevicePairing
{
    private readonly IDeviceKeyStore _store;
    private readonly AccountKeyChainAppender _appender;
    private readonly AccountKeyChainVerifier _verifier;
    private readonly AccountKeyServiceOptions _options;
    private readonly TimeProvider _time;
    private readonly IJoinAttestationVerifier _attestation;
    private readonly bool _requireAttestation;
    private readonly DetachedSignatureVerifier _signatures = new DetachedSignatureVerifier();
    private readonly Dictionary<string, IssuedInvite> _issued = new Dictionary<string, IssuedInvite>(StringComparer.Ordinal);
    private readonly object _issuedLock = new object();
    private readonly Dictionary<string, StartedJoin> _joins = new Dictionary<string, StartedJoin>(StringComparer.Ordinal);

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
    /// <param name="attestation">Checks a joining device's key attestation. When null, an <see cref="AndroidJoinAttestationVerifier"/>
    /// with no status list, which refuses every Android attestation (revocation unchecked): a host that pairs Android
    /// devices gives one with a <see cref="GoogleAttestationStatusSource"/>.</param>
    /// <param name="requireAttestation">Refuse a joining device that sends no attestation, instead of letting it join as
    /// <see cref="JoinHardware.Unverified"/>. For deployments whose devices all attest (Android only).</param>
    public DevicePairing(IDeviceKeyStore store, AccountKeyChainAppender appender, AccountKeyChainVerifier verifier, AccountKeyServiceOptions options, TimeProvider? time = null,
        IJoinAttestationVerifier? attestation = null, bool requireAttestation = false)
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
        _attestation = attestation ?? new AndroidJoinAttestationVerifier(null, null, _time);
        _requireAttestation = requireAttestation;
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
            byte[] attestationChallenge = IJoinAttestationVerifier.JoinChallengeFor(invite.AccountId, invite.Level, invite.Nonce);
            DeviceKeyResult<DeviceKeyInfo> madeDevice = await CreateKeyAsync(DeviceKeyAccess.BiometryOrDevicePasscode, attestationChallenge, cancellationToken).ConfigureAwait(false);
            device = madeDevice.Value;
            if (!madeDevice.Succeeded || device is null)
            {
                return await FailJoinAsync(madeDevice.Error, device, null).ConfigureAwait(false);
            }
            DeviceKeyResult<DeviceKeyInfo> madeRequest = await CreateKeyAsync(DeviceKeyAccess.None, null, cancellationToken).ConfigureAwait(false);
            request = madeRequest.Value;
            if (!madeRequest.Succeeded || request is null)
            {
                return await FailJoinAsync(madeRequest.Error, device, request).ConfigureAwait(false);
            }
            DeviceKeyAttestation? attested = device.Attestation is { Certificates.Count: > 0 and <= JoinRequest.MaxAttestationCertificates } ? device.Attestation : null;
            byte[] payload = JoinRequest.Payload(invite.AccountId, invite.Level, invite.Nonce, device.PublicKeySpki, request.PublicKeySpki, device.Protection, kind, attested);
            DeviceKeyResult<DeviceKeySignature> signed = await _store.SignAsync(device.Id, payload, promptReason, cancellationToken).ConfigureAwait(false);
            if (!signed.Succeeded || signed.Value is null)
            {
                return await FailJoinAsync(signed.Error, device, request).ConfigureAwait(false);
            }
            JoinRequest joinRequest = new JoinRequest(invite.AccountId, invite.Level, invite.Nonce, device.PublicKeySpki, request.PublicKeySpki, device.Protection, kind, signed.Value.Der, attested);
            AccountDeviceKey listed = new AccountDeviceKey(device.PublicKeySpki, request.PublicKeySpki, string.Empty, device.Protection);
            byte[] secret = System.Security.Cryptography.RandomNumberGenerator.GetBytes(JoinCode.RandomBytes);
            PendingJoin pendingJoin = new PendingJoin(invite, kind, device.Id, request.Id, listed.DeviceFingerprint, listed.RequestFingerprint, joinRequest, secret);
            lock (_issuedLock)
            {
                _joins[listed.DeviceFingerprint] = new StartedJoin();
            }
            start = new JoinStart.Started(new JoinCommitment(invite.Nonce, JoinCode.Commit(joinRequest, secret)), pendingJoin);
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

    /// <summary>Message 1 arrives at the existing device: records the commitment and answers with a random challenge.</summary>
    /// <param name="profile">This device's profile.</param>
    /// <param name="commitment">The new device's commitment.</param>
    /// <returns>The challenge to send, or why not; never throws for the commitment's content.</returns>
    public CommitmentAcceptance AcceptCommitment(AccountProfile profile, JoinCommitment commitment)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(commitment);
        if (commitment.Commitment is null || commitment.Commitment.Length != 32)
        {
            return new CommitmentAcceptance.Rejected("The commitment isn't well formed.");
        }
        lock (_issuedLock)
        {
            Prune();
            if (commitment.Nonce is null || !_issued.TryGetValue(commitment.Nonce, out IssuedInvite? issued) || issued.Invite.AccountId != profile.AccountId || issued.Invite.Level != profile.Level)
            {
                return new CommitmentAcceptance.Rejected("That doesn't answer an open invite from this device. Make a new invite.");
            }
            if (issued.Commitment is not null)
            {
                if (System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(issued.Commitment, commitment.Commitment) && issued.Challenge is not null)
                {
                    // The same commitment again (a QR code read twice): the same challenge, which gives nothing away.
                    return new CommitmentAcceptance.Challenged(new JoinChallenge(commitment.Nonce, (byte[])issued.Challenge.Clone()));
                }
                if (issued.InUse)
                {
                    // The owner is already approving the first device; refuse this one without disturbing that.
                    return new CommitmentAcceptance.Rejected("Another device already answered this invite.");
                }
                // One commitment per invite: a different second one can only be someone else or a restarted join, and
                // either way the owner starts again with a new invite rather than this device choosing between them.
                _issued.Remove(commitment.Nonce);
                return new CommitmentAcceptance.Rejected("Two devices answered this invite, so it's cancelled. Make a new invite and scan it only with your new device.");
            }
            issued.Commitment = (byte[])commitment.Commitment.Clone();
            issued.Challenge = System.Security.Cryptography.RandomNumberGenerator.GetBytes(JoinCode.RandomBytes);
            return new CommitmentAcceptance.Challenged(new JoinChallenge(commitment.Nonce, (byte[])issued.Challenge.Clone()));
        }
    }

    /// <summary>Message 2 arrives at the new device: gives the reveal to send and the code to show.</summary>
    /// <param name="pending">What <see cref="JoinAsync"/> returned.</param>
    /// <param name="challenge">The existing device's challenge.</param>
    /// <returns>The reveal and code, or why not.</returns>
    public JoinRevealing Reveal(PendingJoin pending, JoinChallenge challenge)
    {
        ArgumentNullException.ThrowIfNull(pending);
        ArgumentNullException.ThrowIfNull(challenge);
        if (!string.Equals(challenge.Nonce, pending.Invite.Nonce, StringComparison.Ordinal) || challenge.Challenge is null || challenge.Challenge.Length != JoinCode.RandomBytes)
        {
            return new JoinRevealing.Rejected("That challenge isn't for this join.");
        }
        lock (_issuedLock)
        {
            if (pending.DeviceFingerprint is null || !_joins.TryGetValue(pending.DeviceFingerprint, out StartedJoin? started))
            {
                return new JoinRevealing.Rejected("This join wasn't started here, or has ended. Start again.");
            }
            if (started.Ended)
            {
                return new JoinRevealing.Rejected("This join was cancelled. Start again.");
            }
            if (started.Answered is null)
            {
                started.Answered = (byte[])challenge.Challenge.Clone();
            }
            else if (!System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(started.Answered, challenge.Challenge))
            {
                // One challenge per join, or a middleman could answer the owner's device with a challenge it chose to make
                // the codes match. A different second challenge ends the join for good.
                started.Ended = true;
                return new JoinRevealing.Rejected("A second, different challenge arrived, so this join is cancelled. Start again with a new invite.");
            }
        }
        return new JoinRevealing.Revealed(new JoinReveal(pending.Request, pending.Secret), JoinCode.For(pending.Request, pending.Secret, challenge.Challenge));
    }

    /// <summary>Message 3 arrives at the existing device: checks it and adds the new device.</summary>
    /// <param name="profile">This device's profile.</param>
    /// <param name="reveal">The new device's reveal.</param>
    /// <param name="verificationCode">The code the owner typed from the new device's screen.</param>
    /// <param name="promptReason">Shown in this device's prompt before it signs; by default it names the code.</param>
    /// <param name="cancellationToken">Cancels the step.</param>
    /// <returns>The outcome; never throws for the reveal's content.</returns>
    public async Task<DeviceAddition> AddDeviceAsync(AccountProfile profile, JoinReveal reveal, string verificationCode, string? promptReason = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(reveal);
        if (profile.Level != _options.Level)
        {
            throw new ArgumentException("The profile is for another level.", nameof(profile));
        }
        string? typed = JoinCode.Normalize(verificationCode);
        if (typed is null)
        {
            // Not six digits: a typing slip, never counted as a guess.
            return new DeviceAddition.Rejected("Type the six digits the new device shows.");
        }
        JoinRequest? request = reveal.Request;
        if (request is null || request.Nonce is null || reveal.Secret is null)
        {
            return new DeviceAddition.Rejected("The reveal isn't well formed.");
        }
        IssuedInvite? issued;
        string code;
        lock (_issuedLock)
        {
            Prune();
            if (!_issued.TryGetValue(request.Nonce, out issued) || issued.InUse || issued.Commitment is null || issued.Challenge is null)
            {
                return new DeviceAddition.Rejected("That doesn't answer an open invite from this device. Make a new invite.");
            }
            if (issued.Invite.AccountId != profile.AccountId || issued.Invite.Level != profile.Level
                || !string.Equals(request.AccountId, issued.Invite.AccountId, StringComparison.Ordinal) || request.Level != issued.Invite.Level)
            {
                _issued.Remove(request.Nonce);
                return new DeviceAddition.Rejected("That doesn't answer this profile's invite.");
            }
            byte[] committed;
            try
            {
                committed = JoinCode.Commit(request, reveal.Secret);
                code = JoinCode.For(request, reveal.Secret, issued.Challenge);
            }
            catch (Exception ex) when (ex is ArgumentException or NullReferenceException)
            {
                _issued.Remove(request.Nonce);
                return new DeviceAddition.Rejected("The reveal isn't well formed.");
            }
            if (!System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(committed, issued.Commitment))
            {
                // Not what was committed to: the device that committed isn't the one revealing, so the invite is spent.
                _issued.Remove(request.Nonce);
                return new DeviceAddition.Rejected("The new device's answer doesn't match what it first sent, so the invite is cancelled. Make a new invite.");
            }
            if (!System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(typed), System.Text.Encoding.ASCII.GetBytes(code)))
            {
                issued.WrongCodes++;
                if (issued.WrongCodes >= MaxCodeAttempts)
                {
                    _issued.Remove(request.Nonce);
                    return new DeviceAddition.Rejected("The code didn't match " + MaxCodeAttempts + " times, so the invite is used up. Make a new invite.");
                }
                return new DeviceAddition.Rejected("The code doesn't match the one on the new device.");
            }
            // Held while this request is checked and signed, so nothing else can use the invite meanwhile.
            issued.InUse = true;
        }
        DeviceAddition result = new DeviceAddition.DeviceKeyFailed(new DeviceKeyError(DeviceKeyErrorCategory.PlatformFailure, "Adding the device didn't finish."));
        try
        {
            result = await AddCheckedAsync(profile, request, promptReason ?? "Add the device showing " + code, cancellationToken).ConfigureAwait(false);
            return result;
        }
        finally
        {
            lock (_issuedLock)
            {
                if (result is DeviceAddition.Added || result is DeviceAddition.Rejected)
                {
                    // Used up: added, or answered by a request that doesn't check out.
                    _issued.Remove(request.Nonce);
                }
                else
                {
                    // The owner cancelled, signing failed, the chain refused the entry, or something threw: the invite stays
                    // open for another try. The appender reports store failures itself, so a throw here is unexpected.
                    issued.InUse = false;
                }
            }
        }
    }

    private async Task<DeviceAddition> AddCheckedAsync(AccountProfile profile, JoinRequest request, string promptReason, CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(request.Kind) || !Enum.IsDefined(request.Protection) || request.Protection < DeviceKeyProtection.Hardware)
        {
            return new DeviceAddition.Rejected("The join request's device can't hold an account's keys.");
        }
        if (request.DeviceSpki is null || request.RequestSpki is null || request.Signature is null)
        {
            return new DeviceAddition.Rejected("The join request isn't well formed.");
        }
        if (request.DeviceSpki.AsSpan().SequenceEqual(request.RequestSpki))
        {
            return new DeviceAddition.Rejected("The join request lists one key twice.");
        }
        if (!SignatureVerifies(request))
        {
            return new DeviceAddition.Rejected("The join request's signature doesn't verify.");
        }
        AccountKeyVerification saved;
        try
        {
            saved = _verifier.Verify(profile.Chain);
        }
        catch (Exception)
        {
            // Whatever a damaged saved chain makes the verifier throw: the profile needs loading again.
            return new DeviceAddition.Rejected("This device's saved chain can't be read; load the profile again.");
        }
        if (saved is not AccountKeyVerification.Verified verified
            || verified.State.AccountId != profile.AccountId || verified.State.Level != profile.Level)
        {
            return new DeviceAddition.Rejected("This device's saved chain doesn't verify; load the profile again.");
        }
        AccountKeyState state = verified.State;
        DeviceKeyProtection protection = request.Protection;
        JoinHardware hardware;
        if (request.Attestation is null)
        {
            if (_requireAttestation)
            {
                return new DeviceAddition.Rejected("This device couldn't prove its keys are in secure hardware: it sent no attestation.");
            }
            hardware = JoinHardware.Unverified;
            promptReason = WithSentence(promptReason, "Its hardware can't be checked.");
            // Only Android reports StrongBox, and Android attests: a StrongBox claim with no attestation is recorded as
            // hardware, so "strongbox" on an entry added here always means proved.
            if (protection > DeviceKeyProtection.Hardware)
            {
                protection = DeviceKeyProtection.Hardware;
            }
        }
        else
        {
            JoinAttestationVerdict verdict;
            try
            {
                verdict = await _attestation.VerifyAsync(request.Attestation, request.DeviceSpki,
                    IJoinAttestationVerifier.JoinChallengeFor(request.AccountId, request.Level, request.Nonce), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return new DeviceAddition.DeviceKeyFailed(new DeviceKeyError(DeviceKeyErrorCategory.Cancelled, "Adding the device was cancelled."));
            }
            catch (OperationCanceledException)
            {
                // The verifier's own timeout, not the caller's cancellation: nothing was checked, so the same code can be tried again.
                verdict = new JoinAttestationVerdict(false, null, "checking its attestation took too long; check this device is online and enter the code again", Retryable: true);
            }
            catch (Exception ex)
            {
                verdict = new JoinAttestationVerdict(false, null, "checking its attestation failed (" + ex.GetType().Name + ")");
            }
            if (!verdict.Verified && verdict.Retryable)
            {
                return new DeviceAddition.CheckUnavailable("This device couldn't check the new device's hardware: " + verdict.Reason + ".");
            }
            if (!verdict.Verified || verdict.Protection is null or < DeviceKeyProtection.Hardware)
            {
                return new DeviceAddition.Rejected("This device couldn't prove its keys are in secure hardware: " + (verdict.Verified ? "it proved no hardware protection" : verdict.Reason) + ".");
            }
            // The chain records what was proved here, not what the device claimed.
            protection = verdict.Protection.Value;
            hardware = JoinHardware.Verified;
        }
        AccountDeviceKey candidate = new AccountDeviceKey(request.DeviceSpki, request.RequestSpki, string.Empty, protection);
        HashSet<string> held = new HashSet<string>(state.Devices.Keys.Concat(state.Devices.Values.Select(record => record.Key.RequestFingerprint)), StringComparer.Ordinal);
        if (held.Contains(candidate.DeviceFingerprint) || held.Contains(candidate.RequestFingerprint))
        {
            // A key the chain once held and removed is refused by the appender itself.
            return new DeviceAddition.Rejected("That device's keys are already on the account.");
        }
        string label = NeutralDeviceLabel.For(request.Kind, state.Devices.Values.Select(record => record.Key.Name));
        AddDeviceOperation operation = new AddDeviceOperation(new AccountDeviceKey(request.DeviceSpki, request.RequestSpki, label, protection));
        AccountKeyAppendResult appended;
        try
        {
            appended = await _appender.AppendAsync(profile.Chain, operation, profile.DeviceKey, promptReason, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new DeviceAddition.DeviceKeyFailed(new DeviceKeyError(DeviceKeyErrorCategory.Cancelled, "Adding the device was cancelled."));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The type, not the message: a store's message can carry the native key name.
            return new DeviceAddition.DeviceKeyFailed(new DeviceKeyError(DeviceKeyErrorCategory.PlatformFailure, "The device key store failed: " + ex.GetType().Name + "."));
        }
        return appended switch
        {
            AccountKeyAppendResult.Appended added => new DeviceAddition.Added(profile with { Chain = added.Chain }, added, hardware),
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
        lock (_issuedLock)
        {
            _joins.Remove(pending.DeviceFingerprint);
        }
        await DeleteAsync(pending.DeviceKey).ConfigureAwait(false);
        await DeleteAsync(pending.RequestKey).ConfigureAwait(false);
        return true;
    }

    private void Prune()
    {
        DateTimeOffset now = _time.GetUtcNow();
        foreach (string nonce in _issued.Where(pair => pair.Value.Invite.IsExpired(now) && !pair.Value.InUse).Select(pair => pair.Key).ToList())
        {
            _issued.Remove(nonce);
        }
    }

    private sealed class StartedJoin
    {
        public byte[]? Answered { get; set; }

        public bool Ended { get; set; }
    }

    private sealed class IssuedInvite
    {
        public IssuedInvite(DeviceInvite invite) => Invite = invite;

        public DeviceInvite Invite { get; }

        public bool InUse { get; set; }

        public int WrongCodes { get; set; }

        public byte[]? Commitment { get; set; }

        public byte[]? Challenge { get; set; }
    }

    // The caller's reason, then another sentence: a full stop between them when the reason has none.
    private static string WithSentence(string reason, string sentence)
    {
        string trimmed = reason.TrimEnd();
        return trimmed + (trimmed.EndsWith('.') || trimmed.EndsWith('?') || trimmed.EndsWith('!') ? " " : ". ") + sentence;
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

    private Task<DeviceKeyResult<DeviceKeyInfo>> CreateKeyAsync(DeviceKeyAccess access, byte[]? attestationChallenge, CancellationToken cancellationToken)
    {
        DeviceKeyCreateRequest request = new DeviceKeyCreateRequest
        {
            Scope = _options.EffectiveScope,
            Access = access,
            MinimumProtection = DeviceKeyProtection.Hardware,
            AttestationChallenge = attestationChallenge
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
