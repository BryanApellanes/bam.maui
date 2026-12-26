using Bam.Encryption.DeviceKeys;
using Bam.Protocol.Accounts;

namespace Bam.Maui.Accounts;

/// <summary>
/// Creates profiles and pushes chain heads (bam.maui#36), over an <see cref="IDeviceKeyStore"/> (the native stores of
/// bam.maui#27 on a device) and bam.protocol's <see cref="AccountKeyChainAppender"/> (bam.protocol#276).
/// <list type="bullet">
/// <item>The device key is hardware-backed and asks for a biometric or the passcode before every signature
/// (<see cref="DeviceKeyAccess.BiometryOrDevicePasscode"/>, the one prompt policy every native store supports). The
/// request key is hardware-backed and signs without a prompt.</item>
/// <item>The genesis entry names the device by <see cref="NeutralDeviceLabel"/> only, so no friendly name reaches the
/// chain, and carries <see cref="AccountKeyServiceOptions.Level"/>.</item>
/// <item>Creation never throws and leaves no key behind when it fails.</item>
/// </list>
/// </summary>
public sealed class AccountKeyService : IAccountKeyService
{
    private readonly IDeviceKeyStore _store;
    private readonly AccountKeyChainAppender _appender;
    private readonly IReadOnlyList<IChainPushTarget> _targets;
    private readonly AccountKeyServiceOptions _options;

    /// <summary>Creates the service.</summary>
    /// <param name="store">The store that holds this device's keys.</param>
    /// <param name="appender">Signs entries with <paramref name="store"/>'s keys; its verifier's level must be <see cref="AccountKeyServiceOptions.Level"/>.</param>
    /// <param name="targets">Where new heads go; may be empty.</param>
    /// <param name="options">Settings, or null for the defaults.</param>
    public AccountKeyService(IDeviceKeyStore store, AccountKeyChainAppender appender, IEnumerable<IChainPushTarget> targets, AccountKeyServiceOptions? options = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _appender = appender ?? throw new ArgumentNullException(nameof(appender));
        _targets = (targets ?? throw new ArgumentNullException(nameof(targets))).ToList();
        if (_targets.Any(target => target is null))
        {
            throw new ArgumentException("A push target is null.", nameof(targets));
        }
        _options = options ?? new AccountKeyServiceOptions();
        if (string.IsNullOrWhiteSpace(_options.Scope))
        {
            throw new ArgumentException("The key scope is empty.", nameof(options));
        }
    }

    /// <inheritdoc />
    public async Task<AccountCreation> CreateAsync(DeviceKind kind, string? promptReason = null, CancellationToken cancellationToken = default)
    {
        DeviceKeyCapabilities capabilities = await _store.GetCapabilitiesAsync(cancellationToken).ConfigureAwait(false);
        string? unsupported = Unsupported(capabilities);
        if (unsupported is not null)
        {
            return new AccountCreation.Unsupported(unsupported);
        }
        DeviceKeyResult<DeviceKeyInfo> device = await CreateKeyAsync(DeviceKeyAccess.BiometryOrDevicePasscode, cancellationToken).ConfigureAwait(false);
        if (!device.Succeeded || device.Value is null)
        {
            return Failed(device.Error);
        }
        DeviceKeyResult<DeviceKeyInfo> request = await CreateKeyAsync(DeviceKeyAccess.None, cancellationToken).ConfigureAwait(false);
        if (!request.Succeeded || request.Value is null)
        {
            await DeleteAsync(device.Value.Id).ConfigureAwait(false);
            return Failed(request.Error);
        }
        string label = NeutralDeviceLabel.For(kind);
        GenesisOperation genesis = new GenesisOperation(
            new AccountDeviceKey(device.Value.PublicKeySpki, request.Value.PublicKeySpki, label, device.Value.Protection), _options.Level);
        AccountKeyAppendResult begun;
        try
        {
            begun = await _appender.BeginAsync(genesis, device.Value.Id, promptReason, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // A store that throws on cancellation rather than answering Cancelled; the native stores answer.
            begun = new AccountKeyAppendResult.DeviceKeyFailed(new DeviceKeyError(DeviceKeyErrorCategory.Cancelled, "Creating the profile was cancelled."));
        }
        if (begun is not AccountKeyAppendResult.Appended appended)
        {
            await DeleteAsync(device.Value.Id).ConfigureAwait(false);
            await DeleteAsync(request.Value.Id).ConfigureAwait(false);
            return begun switch
            {
                AccountKeyAppendResult.Refused refused => new AccountCreation.Refused(refused),
                AccountKeyAppendResult.DeviceKeyFailed failed => new AccountCreation.DeviceKeyFailed(failed.Error),
                _ => Failed(null)
            };
        }
        AccountProfile profile = new AccountProfile(appended.Entry.AccountId, _options.Level, device.Value.Id, request.Value.Id, label, appended.Chain);
        IReadOnlyList<ChainPushOutcome> pushes = await PushAsync(profile.AccountId, new[] { appended.Envelope }, cancellationToken).ConfigureAwait(false);
        return new AccountCreation.Created(profile, appended, pushes);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ChainPushOutcome>> PushAsync(string accountId, IReadOnlyList<byte[]> envelopes, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        ArgumentNullException.ThrowIfNull(envelopes);
        Task<ChainPushOutcome>[] pushes = _targets.Select(target => PushOneAsync(target, accountId, envelopes, cancellationToken)).ToArray();
        return await Task.WhenAll(pushes).ConfigureAwait(false);
    }

    private static async Task<ChainPushOutcome> PushOneAsync(IChainPushTarget target, string accountId, IReadOnlyList<byte[]> envelopes, CancellationToken cancellationToken)
    {
        string name = string.IsNullOrWhiteSpace(target.Name) ? target.GetType().Name : target.Name;
        try
        {
            AccountKeyPushResult? result = await target.PushAsync(accountId, envelopes, cancellationToken).ConfigureAwait(false);
            return result is null
                ? new ChainPushOutcome(name, null, "The target gave no result.")
                : new ChainPushOutcome(name, result, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new ChainPushOutcome(name, null, "The push was cancelled.");
        }
        catch (Exception ex)
        {
            // One target failing never stops the others. The type, not the message: a message can carry a server's
            // text or a URL with a token in it.
            return new ChainPushOutcome(name, null, "The push failed: " + ex.GetType().Name + ".");
        }
    }

    private static string? Unsupported(DeviceKeyCapabilities capabilities)
    {
        if (!capabilities.IsSupported)
        {
            return string.IsNullOrWhiteSpace(capabilities.Reason) ? "This device can't hold device keys." : capabilities.Reason;
        }
        if (capabilities.Protection < DeviceKeyProtection.Hardware)
        {
            return "This device's keys aren't hardware-backed, so it can't hold an account's keys.";
        }
        if (!capabilities.SupportedAccess.Contains(DeviceKeyAccess.BiometryOrDevicePasscode) || !capabilities.SupportedAccess.Contains(DeviceKeyAccess.None))
        {
            return "This device can't ask for a biometric or the passcode before each signature.";
        }
        return null;
    }

    private Task<DeviceKeyResult<DeviceKeyInfo>> CreateKeyAsync(DeviceKeyAccess access, CancellationToken cancellationToken)
    {
        return _store.CreateAsync(new DeviceKeyCreateRequest
        {
            Scope = _options.Scope,
            Access = access,
            MinimumProtection = DeviceKeyProtection.Hardware
        }, cancellationToken);
    }

    // Best effort and never cancelled: a key left behind by a failed creation would be an orphan nobody lists.
    private async Task DeleteAsync(DeviceKeyId id)
    {
        try
        {
            await _store.DeleteAsync(id, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Deleting is idempotent; a failure here leaves the key, which the store's own listing still shows.
        }
    }

    private static AccountCreation Failed(DeviceKeyError? error)
        => new AccountCreation.DeviceKeyFailed(error ?? new DeviceKeyError(DeviceKeyErrorCategory.InvalidRequest, "The device key store failed without saying why."));
}
