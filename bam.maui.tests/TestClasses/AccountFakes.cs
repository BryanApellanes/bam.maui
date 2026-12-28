using Bam.Encryption;
using Bam.Encryption.DeviceKeys;
using Bam.Maui.Accounts;
using Bam.Protocol.Accounts;

namespace Bam.Maui.Tests.TestClasses;

/// <summary>
/// An in-memory store that answers as a hardware store does: it reports hardware protection and the prompt policies the
/// native stores support, keeps the access each key was made with, counts signatures and their prompt text, and can be
/// told to fail.
/// </summary>
internal sealed class HardwareLikeStore : IDeviceKeyStore, IDisposable
{
    private readonly InMemoryDeviceKeyStore _inner = new InMemoryDeviceKeyStore();
    private readonly Dictionary<DeviceKeyId, DeviceKeyAccess> _access = new Dictionary<DeviceKeyId, DeviceKeyAccess>();

    public DeviceKeyProtection Protection { get; set; } = DeviceKeyProtection.Hardware;

    public IReadOnlyList<DeviceKeyAccess> SupportedAccess { get; set; } = new[] { DeviceKeyAccess.None, DeviceKeyAccess.Biometry, DeviceKeyAccess.BiometryOrDevicePasscode };

    public int Signs { get; private set; }

    public int Creates { get; private set; }

    public List<string?> Reasons { get; } = new List<string?>();

    public List<DeviceKeyCreateRequest> Requests { get; } = new List<DeviceKeyCreateRequest>();

    public List<int> CreateThreads { get; } = new List<int>();

    public DeviceKeyError? FailSign { get; set; }

    public int? FailCreateNumber { get; set; }

    /// <summary>A step to throw at instead of answering: "capabilities", "create1", "create2", "get" or "sign".</summary>
    public string? ThrowAt { get; set; }

    /// <summary>When set, the throw cancels this source first and throws as a cancelled store does.</summary>
    public CancellationTokenSource? CancelOnThrow { get; set; }

    private void MaybeThrow(string step)
    {
        if (ThrowAt != step)
        {
            return;
        }
        if (CancelOnThrow is not null)
        {
            CancelOnThrow.Cancel();
            throw new OperationCanceledException(CancelOnThrow.Token);
        }
        throw new InvalidOperationException("native key acct.dev/secret-alias failed");
    }

    public Task<DeviceKeyCapabilities> GetCapabilitiesAsync(CancellationToken cancellationToken = default)
    {
        MaybeThrow("capabilities");
        return Task.FromResult(new DeviceKeyCapabilities { IsSupported = true, Protection = Protection, SupportedAccess = SupportedAccess });
    }

    public async Task<DeviceKeyResult<DeviceKeyInfo>> CreateAsync(DeviceKeyCreateRequest request, CancellationToken cancellationToken = default)
    {
        Creates++;
        Requests.Add(request);
        CreateThreads.Add(Environment.CurrentManagedThreadId);
        MaybeThrow("create" + Creates);
        if (FailCreateNumber == Creates)
        {
            return DeviceKeyResult<DeviceKeyInfo>.Failure(DeviceKeyErrorCategory.NotSupported, "told to fail");
        }
        DeviceKeyResult<DeviceKeyInfo> made = await _inner.CreateAsync(new DeviceKeyCreateRequest { Scope = request.Scope, Alias = request.Alias, Access = DeviceKeyAccess.None, MinimumProtection = DeviceKeyProtection.Software }, cancellationToken);
        if (!made.Succeeded || made.Value is null)
        {
            return made;
        }
        _access[made.Value.Id] = request.Access;
        DeviceKeyAttestation? attestation = Attest?.Invoke(request, made.Value.PublicKeySpki);
        if (attestation is not null)
        {
            _attestations[made.Value.Id] = attestation;
        }
        return DeviceKeyResult<DeviceKeyInfo>.Success(Describe(made.Value));
    }

    // Makes an attestation for a created key, from its create request and public key (bam.maui#116); none when null.
    public Func<DeviceKeyCreateRequest, byte[], DeviceKeyAttestation?>? Attest { get; set; }

    private readonly Dictionary<DeviceKeyId, DeviceKeyAttestation> _attestations = new Dictionary<DeviceKeyId, DeviceKeyAttestation>();

    /// <summary>Every key this store made, deleted or not.</summary>
    public IReadOnlyList<DeviceKeyId> Made => _access.Keys.ToList();

    public TaskCompletionSource<bool>? SignGate { get; set; }

    public TaskCompletionSource<bool> SignWaiting { get; } = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task<DeviceKeyResult<DeviceKeySignature>> SignAsync(DeviceKeyId id, byte[] data, string? promptReason = null, CancellationToken cancellationToken = default)
    {
        Signs++;
        Reasons.Add(promptReason);
        MaybeThrow("sign");
        if (SignGate is not null)
        {
            SignWaiting.TrySetResult(true);
            await SignGate.Task.ConfigureAwait(false);
        }
        return FailSign is null
            ? await _inner.SignAsync(id, data, promptReason, cancellationToken).ConfigureAwait(false)
            : DeviceKeyResult<DeviceKeySignature>.Failure(FailSign.Category, FailSign.Message);
    }

    public async Task<DeviceKeyResult<DeviceKeyInfo>> GetAsync(DeviceKeyId id, CancellationToken cancellationToken = default)
    {
        MaybeThrow("get");
        if (FailGet)
        {
            return DeviceKeyResult<DeviceKeyInfo>.Failure(DeviceKeyErrorCategory.PlatformFailure, "told to fail");
        }
        DeviceKeyResult<DeviceKeyInfo> found = await _inner.GetAsync(id, cancellationToken);
        return found.Succeeded && found.Value is not null ? DeviceKeyResult<DeviceKeyInfo>.Success(Describe(found.Value)) : found;
    }

    public bool FailList { get; set; }

    public bool FailGet { get; set; }

    public Task<DeviceKeyResult<IReadOnlyList<DeviceKeyInfo>>> ListAsync(string scope, CancellationToken cancellationToken = default)
        => FailList
            ? Task.FromResult(DeviceKeyResult<IReadOnlyList<DeviceKeyInfo>>.Failure(DeviceKeyErrorCategory.PlatformFailure, "told to fail"))
            : _inner.ListAsync(scope, cancellationToken);

    public Task<DeviceKeyResult<bool>> DeleteAsync(DeviceKeyId id, CancellationToken cancellationToken = default) => _inner.DeleteAsync(id, cancellationToken);

    public int Held(string scope = "acct.dev") => ListAsync(scope).GetAwaiter().GetResult().Value?.Count ?? 0;

    public DeviceKeyAccess AccessOf(DeviceKeyId id) => _access.TryGetValue(id, out DeviceKeyAccess access) ? access : DeviceKeyAccess.None;

    public void Dispose() => _inner.Dispose();

    private DeviceKeyInfo Describe(DeviceKeyInfo info) => new DeviceKeyInfo
    {
        Id = info.Id,
        PublicKeySpki = info.PublicKeySpki,
        Fingerprint = info.Fingerprint,
        CreatedUtc = info.CreatedUtc,
        Protection = Protection,
        Access = AccessOf(info.Id),
        Attestation = _attestations.TryGetValue(info.Id, out DeviceKeyAttestation? attested) ? attested : info.Attestation
    };
}

/// <summary>A push target that records what it was sent and answers as told: by verifying the pushed chain, by throwing, or with nothing.</summary>
internal sealed class RecordingPushTarget : IChainPushTarget
{
    private readonly Func<IReadOnlyList<byte[]>, AccountKeyPushResult?> _answer;

    public RecordingPushTarget(string name, Func<IReadOnlyList<byte[]>, AccountKeyPushResult?> answer)
    {
        Name = name;
        _answer = answer;
    }

    public string Name { get; }

    public List<PushCall> Calls { get; } = new List<PushCall>();

    public Task<AccountKeyPushResult> PushAsync(string accountId, IReadOnlyList<byte[]> envelopes, CancellationToken cancellationToken = default)
    {
        Calls.Add(new PushCall(accountId, envelopes));
        return Task.FromResult(_answer(envelopes)!);
    }

    /// <summary>A target that never answers and ignores the token.</summary>
    public static HangingPushTarget Hanging(string name) => new HangingPushTarget(name);

    /// <summary>A target that verifies what it's sent at <paramref name="level"/> and answers Extended when it verifies.</summary>
    public static RecordingPushTarget Verifying(string name, ProcessModes level) => new RecordingPushTarget(name, envelopes =>
        AccountKit.Verifier(level).Verify(new AccountKeyChain(envelopes)) is AccountKeyVerification.Verified verified
            ? new AccountKeyPushResult.Extended(verified.State, 0)
            : new AccountKeyPushResult.Refused(AccountKeyRefusal.MalformedEntry, 0, "didn't verify"));
}

/// <summary>A target whose push never completes and ignores cancellation.</summary>
internal sealed class HangingPushTarget : IChainPushTarget
{
    private readonly TaskCompletionSource<AccountKeyPushResult> _never = new TaskCompletionSource<AccountKeyPushResult>();

    public HangingPushTarget(string name) => Name = name;

    public string Name { get; }

    public int Calls { get; private set; }

    public Task<AccountKeyPushResult> PushAsync(string accountId, IReadOnlyList<byte[]> envelopes, CancellationToken cancellationToken = default)
    {
        Calls++;
        return _never.Task;
    }
}

/// <summary>A target that blocks its caller before returning a task.</summary>
internal sealed class BlockingPushTarget : IChainPushTarget
{
    public string Name => "blocking";

    public Task<AccountKeyPushResult> PushAsync(string accountId, IReadOnlyList<byte[]> envelopes, CancellationToken cancellationToken = default)
    {
        Thread.Sleep(3000);
        return Task.FromResult<AccountKeyPushResult>(new AccountKeyPushResult.AlreadyHeld());
    }
}

/// <summary>A target that waits on its token and records when it is cancelled.</summary>
internal sealed class TokenHonouringTarget : IChainPushTarget
{
    public string Name => "honouring";

    public TaskCompletionSource<bool> SawCancel { get; } = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task<AccountKeyPushResult> PushAsync(string accountId, IReadOnlyList<byte[]> envelopes, CancellationToken cancellationToken = default)
    {
        try
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            SawCancel.TrySetResult(true);
            throw;
        }
        return new AccountKeyPushResult.AlreadyHeld();
    }
}

/// <summary>A target that waits on its token, with a cancellation callback that throws or blocks.</summary>
internal sealed class BadCallbackTarget : IChainPushTarget
{
    private readonly bool _throws;

    public BadCallbackTarget(bool throws) => _throws = throws;

    public string Name => _throws ? "throwing-callback" : "blocking-callback";

    public TaskCompletionSource<bool> CallbackRan { get; } = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task<AccountKeyPushResult> PushAsync(string accountId, IReadOnlyList<byte[]> envelopes, CancellationToken cancellationToken = default)
    {
        cancellationToken.Register(() =>
        {
            CallbackRan.TrySetResult(true);
            if (_throws)
            {
                throw new InvalidOperationException("callback");
            }
            Thread.Sleep(3000);
        });
        await Task.Delay(Timeout.Infinite, CancellationToken.None);
        return new AccountKeyPushResult.AlreadyHeld();
    }
}

/// <summary>A secure store that throws on reads, or is slow on every call to widen races.</summary>
internal sealed class AwkwardSecureStore : ISecureValueStore
{
    private readonly InMemorySecureValueStore _inner = new InMemorySecureValueStore();

    public bool ThrowOnGet { get; set; }

    public int DelayMs { get; set; }

    public async Task<string?> GetAsync(string key)
    {
        await Pause();
        if (ThrowOnGet)
        {
            throw new IOException("keystore busy");
        }
        return await _inner.GetAsync(key);
    }

    public async Task SetAsync(string key, string value)
    {
        await Pause();
        await _inner.SetAsync(key, value);
    }

    public async Task<bool> RemoveAsync(string key)
    {
        await Pause();
        return await _inner.RemoveAsync(key);
    }

    private Task Pause() => DelayMs > 0 ? Task.Delay(DelayMs) : Task.CompletedTask;
}

/// <summary>A target whose Name getter throws.</summary>
internal sealed class BadNameTarget : IChainPushTarget
{
    public string Name => throw new InvalidOperationException("no name");

    public Task<AccountKeyPushResult> PushAsync(string accountId, IReadOnlyList<byte[]> envelopes, CancellationToken cancellationToken = default)
        => Task.FromResult<AccountKeyPushResult>(new AccountKeyPushResult.AlreadyHeld());
}

/// <summary>One push a <see cref="RecordingPushTarget"/> received.</summary>
internal sealed record PushCall(string AccountId, IReadOnlyList<byte[]> Envelopes);

/// <summary>Builds the real bam.protocol pieces the service runs on.</summary>
internal static class AccountKit
{
    public static AccountKeyChainVerifier Verifier(ProcessModes level) => new AccountKeyChainVerifier(new AccountKeyChainOptions { ExpectedLevel = level }, new DetachedSignatureVerifier());

    public static AccountKeyService Service(HardwareLikeStore store, ProcessModes level, params IChainPushTarget[] targets)
        => Service(store, level, AccountKeyServiceOptions.DefaultPushTimeout, targets);

    public static AccountKeyService Service(HardwareLikeStore store, ProcessModes level, TimeSpan pushTimeout, params IChainPushTarget[] targets)
        => new AccountKeyService(store, new AccountKeyChainAppender(Verifier(level), store), targets, new AccountKeyServiceOptions { Level = level, PushTimeout = pushTimeout });
}
