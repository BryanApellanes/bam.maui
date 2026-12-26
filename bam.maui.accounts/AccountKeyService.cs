using Bam.Encryption.DeviceKeys;
using Bam.Protocol.Accounts;

namespace Bam.Maui.Accounts;

/// <summary>
/// Creates profiles and pushes chain heads (bam.maui#36), over an <see cref="IDeviceKeyStore"/> (the native stores of
/// bam.maui#27 on a device) and bam.protocol's <see cref="AccountKeyChainAppender"/> (bam.protocol#276).
/// <list type="bullet">
/// <item>The device key is hardware-backed and asks for a biometric or the passcode before every signature
/// (<see cref="DeviceKeyAccess.BiometryOrDevicePasscode"/>, which the Android and Apple stores support). The request key
/// is hardware-backed and signs without a prompt. A store without both, such as the Windows TPM store, which offers only
/// <see cref="DeviceKeyAccess.None"/>, is <see cref="AccountCreation.Unsupported"/>.</item>
/// <item>Keys go in the level's own scope (<see cref="AccountKeyServiceOptions.EffectiveScope"/>).</item>
/// <item>The genesis entry names the device by <see cref="NeutralDeviceLabel"/> only, so no friendly name reaches the
/// chain, and carries <see cref="AccountKeyServiceOptions.Level"/>.</item>
/// <item>Creation never throws, deletes the keys it made when it fails, and pushes nothing, so the caller can save the
/// profile before any target holds the account.</item>
/// </list>
/// </summary>
public sealed class AccountKeyService : IAccountKeyService
{
    private readonly IDeviceKeyStore _store;
    private readonly AccountKeyChainAppender _appender;
    private readonly IReadOnlyList<IChainPushTarget> _targets;
    private readonly AccountKeyServiceOptions _options;
    private readonly string _scope;

    /// <summary>Creates the service.</summary>
    /// <param name="store">The store that holds this device's keys.</param>
    /// <param name="appender">Signs entries with <paramref name="store"/>'s keys; its verifier's level must be <see cref="AccountKeyServiceOptions.Level"/>.</param>
    /// <param name="targets">Where new heads go; may be empty.</param>
    /// <param name="options">Settings; <see cref="AccountKeyServiceOptions.Level"/> is required.</param>
    public AccountKeyService(IDeviceKeyStore store, AccountKeyChainAppender appender, IEnumerable<IChainPushTarget> targets, AccountKeyServiceOptions options)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _appender = appender ?? throw new ArgumentNullException(nameof(appender));
        _targets = (targets ?? throw new ArgumentNullException(nameof(targets))).ToList();
        if (_targets.Any(target => target is null))
        {
            throw new ArgumentException("A push target is null.", nameof(targets));
        }
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _scope = _options.EffectiveScope;
        if (string.IsNullOrWhiteSpace(_scope))
        {
            throw new ArgumentException("The key scope is empty.", nameof(options));
        }
        if (_options.PushTimeout <= TimeSpan.Zero || _options.PushTimeout > AccountKeyServiceOptions.MaxPushTimeout)
        {
            throw new ArgumentException("The push timeout must be positive and at most " + AccountKeyServiceOptions.MaxPushTimeout + ".", nameof(options));
        }
    }

    /// <inheritdoc />
    public async Task<AccountCreation> CreateAsync(DeviceKind kind, string? promptReason = null, CancellationToken cancellationToken = default)
    {
        DeviceKeyId? deviceId = null;
        DeviceKeyId? requestId = null;
        AccountCreation creation;
        try
        {
            creation = await CreateCoreAsync(kind, promptReason, id => deviceId = id, id => requestId = id, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            creation = new AccountCreation.DeviceKeyFailed(new DeviceKeyError(DeviceKeyErrorCategory.Cancelled, "Creating the profile was cancelled."));
        }
        catch (Exception ex)
        {
            // The type, not the message: a store's message can carry the native key name, which embeds the scope.
            creation = new AccountCreation.DeviceKeyFailed(new DeviceKeyError(DeviceKeyErrorCategory.PlatformFailure, "The device key store failed: " + ex.GetType().Name + "."));
        }
        if (!creation.IsCreated)
        {
            await DeleteAsync(deviceId).ConfigureAwait(false);
            await DeleteAsync(requestId).ConfigureAwait(false);
        }
        return creation;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ChainPushOutcome>> PushAsync(string accountId, IReadOnlyList<byte[]> envelopes, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        ArgumentNullException.ThrowIfNull(envelopes);
        Task<ChainPushOutcome>[] pushes = _targets.Select(target => PushOneAsync(target, accountId, envelopes, cancellationToken)).ToArray();
        return await Task.WhenAll(pushes).ConfigureAwait(false);
    }

    // Reports each key's id as soon as it exists, so CreateAsync can delete it whatever happens next.
    private async Task<AccountCreation> CreateCoreAsync(DeviceKind kind, string? promptReason, Action<DeviceKeyId> madeDevice, Action<DeviceKeyId> madeRequest, CancellationToken cancellationToken)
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
        madeDevice(device.Value.Id);
        DeviceKeyResult<DeviceKeyInfo> request = await CreateKeyAsync(DeviceKeyAccess.None, cancellationToken).ConfigureAwait(false);
        if (!request.Succeeded || request.Value is null)
        {
            return Failed(request.Error);
        }
        madeRequest(request.Value.Id);
        string label = NeutralDeviceLabel.For(kind);
        GenesisOperation genesis = new GenesisOperation(
            new AccountDeviceKey(device.Value.PublicKeySpki, request.Value.PublicKeySpki, label, device.Value.Protection), _options.Level);
        AccountKeyAppendResult begun = await _appender.BeginAsync(genesis, device.Value.Id, promptReason, cancellationToken).ConfigureAwait(false);
        return begun switch
        {
            AccountKeyAppendResult.Appended appended => new AccountCreation.Created(
                new AccountProfile(appended.Entry.AccountId, _options.Level, device.Value.Id, request.Value.Id, label, appended.Chain), appended),
            AccountKeyAppendResult.Refused refused => new AccountCreation.Refused(refused),
            AccountKeyAppendResult.DeviceKeyFailed failed => new AccountCreation.DeviceKeyFailed(failed.Error),
            _ => Failed(null)
        };
    }

    // A finished push's own outcome. The type, not the message: a message can carry a server's text or a URL with a
    // token in it. One target failing never stops the others.
    private static ChainPushOutcome Completed(string name, Task<AccountKeyPushResult> push)
    {
        if (push.IsCompletedSuccessfully)
        {
            AccountKeyPushResult? result = push.Result;
            return result is null ? new ChainPushOutcome(name, null, "The target gave no result.") : new ChainPushOutcome(name, result, null);
        }
        if (push.IsCanceled)
        {
            return new ChainPushOutcome(name, null, "The push failed: TaskCanceledException.");
        }
        Exception failure = push.Exception?.InnerException ?? (Exception?)push.Exception ?? new InvalidOperationException();
        return new ChainPushOutcome(name, null, "The push failed: " + failure.GetType().Name + ".");
    }

    private async Task<ChainPushOutcome> PushOneAsync(IChainPushTarget target, string accountId, IReadOnlyList<byte[]> envelopes, CancellationToken cancellationToken)
    {
        string name = NameOf(target);
        if (cancellationToken.IsCancellationRequested)
        {
            return new ChainPushOutcome(name, null, "The push was cancelled.");
        }
        // The target's own source, not linked to the caller's token: cancelling it runs the target's callbacks, and they
        // must never run on the caller's thread or inside the wait's timer, where one that throws would end the process
        // and one that blocks would hold the push past its timeout.
        CancellationTokenSource targetSource = new CancellationTokenSource();
        // Task.Run so a target that blocks before returning its task can't hold up the caller or the targets after it.
        Task<AccountKeyPushResult> push = Task.Run(() => target.PushAsync(accountId, envelopes, targetSource.Token), CancellationToken.None);
        try
        {
            // Its own timer, so a target that ignores its token is still bounded: the service stops waiting, not the target.
            AccountKeyPushResult? result = await push.WaitAsync(_options.PushTimeout, cancellationToken).ConfigureAwait(false);
            return result is null
                ? new ChainPushOutcome(name, null, "The target gave no result.")
                : new ChainPushOutcome(name, result, null);
        }
        catch (Exception) when (push.IsCompleted)
        {
            // The target finished, whatever the wait threw (its own exception, or our timer or the caller's cancel
            // firing just as it finished): its own outcome stands.
            return Completed(name, push);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new ChainPushOutcome(name, null, "The push was cancelled.");
        }
        catch (TimeoutException)
        {
            return new ChainPushOutcome(name, null, "The target didn't answer in time.");
        }
        catch (Exception ex)
        {
            return new ChainPushOutcome(name, null, "The push failed: " + ex.GetType().Name + ".");
        }
        finally
        {
            if (push.IsCompleted)
            {
                targetSource.Dispose();
            }
            else
            {
                // Tell the target to stop, off this thread and without waiting; its callbacks' failures are observed here.
                _ = StopTargetAsync(targetSource, push);
            }
        }
    }

    // Cancels an abandoned push's token on the thread pool, observes whatever the callbacks or the push itself throw,
    // and disposes the source only once the callbacks have run.
    private static async Task StopTargetAsync(CancellationTokenSource source, Task push)
    {
        _ = push.ContinueWith(static task => _ = task.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        try
        {
            await Task.Run(source.Cancel).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // A target's callback threw; that's the target's failure, already reported as a timeout or a cancel.
        }
        finally
        {
            source.Dispose();
        }
    }

    // A target's name is only for results and logs: a getter that throws mustn't cost the push.
    private static string NameOf(IChainPushTarget target)
    {
        try
        {
            string? name = target.Name;
            return string.IsNullOrWhiteSpace(name) ? target.GetType().Name : name;
        }
        catch (Exception)
        {
            return target.GetType().Name;
        }
    }

    /// <summary>
    /// Why a device with these capabilities can't hold an account's keys, or null when it can. <see cref="CreateAsync"/>
    /// refuses with this reason; a screen can ask first and not offer what would fail.
    /// </summary>
    /// <param name="capabilities">The device key store's capabilities.</param>
    /// <returns>The reason, or null.</returns>
    public static string? Unsupported(DeviceKeyCapabilities capabilities)
    {
        if (!capabilities.IsSupported)
        {
            return string.IsNullOrWhiteSpace(capabilities.Reason) ? "This device can't hold device keys." : capabilities.Reason;
        }
        if (capabilities.Protection < DeviceKeyProtection.Hardware)
        {
            return "This device's keys aren't hardware-backed, so it can't hold an account's keys.";
        }
        if (!capabilities.SupportedAccess.Contains(DeviceKeyAccess.BiometryOrDevicePasscode))
        {
            return "This device can't ask for a biometric or the passcode before each signature.";
        }
        if (!capabilities.SupportedAccess.Contains(DeviceKeyAccess.None))
        {
            return "This device can't hold a key that signs requests without a prompt.";
        }
        return null;
    }

    // Off the caller's thread: a hardware store creates keys synchronously and can take a second or more
    // (NativeDeviceKeyStore), which would freeze a screen awaiting CreateAsync.
    private Task<DeviceKeyResult<DeviceKeyInfo>> CreateKeyAsync(DeviceKeyAccess access, CancellationToken cancellationToken)
    {
        DeviceKeyCreateRequest request = new DeviceKeyCreateRequest
        {
            Scope = _scope,
            Access = access,
            MinimumProtection = DeviceKeyProtection.Hardware
        };
        return Task.Run(() => _store.CreateAsync(request, cancellationToken), cancellationToken);
    }

    // Best effort and never cancelled: a key left behind by a failed creation would be an orphan nobody lists.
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
            // Deleting is idempotent; a failure here leaves the key in the level's scope, where the store's listing shows it.
        }
    }

    private static AccountCreation Failed(DeviceKeyError? error)
        => new AccountCreation.DeviceKeyFailed(error ?? new DeviceKeyError(DeviceKeyErrorCategory.InvalidRequest, "The device key store failed without saying why."));
}
