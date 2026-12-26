using System.Runtime.CompilerServices;
using System.Text.Json;
using Bam.Encryption.DeviceKeys;
using Bam.Protocol.Accounts;

namespace Bam.Maui.Accounts;

/// <summary>
/// An <see cref="IProfileVault"/> over an <see cref="ISecureValueStore"/>. Each profile is one JSON record under
/// <c>bam.accounts.&lt;level&gt;.profile.&lt;account id&gt;</c>, and the level's index of account ids is under
/// <c>bam.accounts.&lt;level&gt;.index</c>, so a dev build and a prod build on one device keep apart, as their keys do.
/// <list type="bullet">
/// <item>Loading and saving make the same checks: the chain verifies with the level's verifier and belongs to the
/// account and level; both key ids are valid, different, and in the level's key scope; the device key is in the device
/// key store and is a current device on the chain; the request key is the one the chain lists for that device. So a
/// damaged or swapped record isn't trusted, and a save never replaces a good record with one that won't load.</item>
/// <item>An account id is its genesis device key's fingerprint, so a missing or damaged index is rebuilt from the
/// level's device keys and the records saved for them. A damaged index's text is kept under <c>index.damaged</c>
/// and is never overwritten by a shorter list it couldn't rebuild.</item>
/// <item>Index updates are serialized per secure store, so several vaults over one store don't lose entries.</item>
/// </list>
/// </summary>
public sealed class ProfileVault : IProfileVault
{
    /// <summary>The record version this vault writes.</summary>
    public const int CurrentVersion = 1;

    private static readonly ConditionalWeakTable<ISecureValueStore, SemaphoreSlim> Locks = new ConditionalWeakTable<ISecureValueStore, SemaphoreSlim>();

    private readonly ISecureValueStore _store;
    private readonly IDeviceKeyStore _keys;
    private readonly AccountKeyChainVerifier _verifier;
    private readonly ProcessModes _level;
    private readonly string _scope;
    private readonly string _prefix;
    private readonly SemaphoreSlim _indexLock;

    /// <summary>Creates the vault.</summary>
    /// <param name="store">Where records are kept.</param>
    /// <param name="keys">The device key store the profiles' keys are in; read to check keys and rebuild the index, never written.</param>
    /// <param name="verifier">Verifies chains; its level must be the options' level. A verifier for another level refuses every chain.</param>
    /// <param name="options">The same options the <see cref="AccountKeyService"/> uses, for the level and the key scope.</param>
    public ProfileVault(ISecureValueStore store, IDeviceKeyStore keys, AccountKeyChainVerifier verifier, AccountKeyServiceOptions options)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _keys = keys ?? throw new ArgumentNullException(nameof(keys));
        _verifier = verifier ?? throw new ArgumentNullException(nameof(verifier));
        ArgumentNullException.ThrowIfNull(options);
        if (!Enum.IsDefined(options.Level))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "The level isn't dev, test or prod.");
        }
        _level = options.Level;
        _scope = options.EffectiveScope;
        if (!DeviceKeyId.IsValidName(_scope))
        {
            throw new ArgumentException("The key scope isn't a valid device key scope.", nameof(options));
        }
        _prefix = "bam.accounts." + _level.ToString().ToLowerInvariant() + ".";
        _indexLock = Locks.GetValue(store, _ => new SemaphoreSlim(1, 1));
    }

    /// <inheritdoc />
    public async Task SaveAsync(AccountProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (profile.Level != _level)
        {
            throw new ArgumentException("The profile is for another level.", nameof(profile));
        }
        if (!IsAccountId(profile.AccountId))
        {
            throw new ArgumentException("The account id isn't a fingerprint.", nameof(profile));
        }
        Check check = await CheckAsync(profile.AccountId, profile.DeviceLabel, profile.DeviceKey, profile.RequestKey, profile.Chain).ConfigureAwait(false);
        if (check.Unavailable is not null)
        {
            throw new InvalidOperationException(check.Unavailable);
        }
        if (check.Unreadable is not null)
        {
            throw new ArgumentException("The profile wouldn't load: " + check.Unreadable, nameof(profile));
        }
        ProfileRecord record = new ProfileRecord(CurrentVersion, profile.AccountId, profile.Level.ToString(), profile.DeviceLabel,
            new KeyIdRecord(profile.DeviceKey.Scope, profile.DeviceKey.Alias), new KeyIdRecord(profile.RequestKey.Scope, profile.RequestKey.Alias),
            profile.Chain.Envelopes.Select(envelope => (string?)Convert.ToBase64String(envelope)).ToList());
        await _indexLock.WaitAsync().ConfigureAwait(false);
        try
        {
            // The record first, then the index. A stop between the two leaves a record the index doesn't list, which the
            // next rebuild finds through the account's device key.
            await _store.SetAsync(ProfileKey(profile.AccountId), JsonSerializer.Serialize(record)).ConfigureAwait(false);
            ProfileList current = await ReadOrRebuildIndexAsync().ConfigureAwait(false);
            if (current.State == ProfileListState.Incomplete)
            {
                throw new InvalidOperationException("The profile index is damaged and the device key store couldn't be read to rebuild it; the profile is saved but not listed.");
            }
            if (!current.AccountIds.Contains(profile.AccountId, StringComparer.Ordinal))
            {
                await WriteIndexAsync(current.AccountIds.Append(profile.AccountId)).ConfigureAwait(false);
            }
        }
        finally
        {
            _indexLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<ProfileLoad> LoadAsync(string accountId)
    {
        if (!IsAccountId(accountId))
        {
            return new ProfileLoad.NotFound();
        }
        string? json;
        try
        {
            json = await _store.GetAsync(ProfileKey(accountId)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return new ProfileLoad.Unavailable("The secure store failed: " + ex.GetType().Name + ".");
        }
        if (json is null)
        {
            return new ProfileLoad.NotFound();
        }
        ProfileRecord? record;
        try
        {
            record = JsonSerializer.Deserialize<ProfileRecord>(json);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or NotSupportedException)
        {
            return new ProfileLoad.Unreadable("The saved profile isn't valid JSON.");
        }
        if (record is not null && record.Version > CurrentVersion)
        {
            return new ProfileLoad.SavedByNewerVersion(record.Version);
        }
        if (record is null || record.Version != CurrentVersion || record.DeviceKey is null || record.RequestKey is null || record.Envelopes is null
            || record.DeviceLabel is null || record.DeviceKey.Scope is null || record.DeviceKey.Alias is null || record.RequestKey.Scope is null || record.RequestKey.Alias is null)
        {
            return new ProfileLoad.Unreadable("The saved profile is missing a field or has an unknown version.");
        }
        if (!string.Equals(record.AccountId, accountId, StringComparison.Ordinal) || !string.Equals(record.Level, _level.ToString(), StringComparison.Ordinal))
        {
            return new ProfileLoad.Unreadable("The saved profile names another account or level.");
        }
        List<byte[]> envelopes = new List<byte[]>();
        foreach (string? envelope in record.Envelopes)
        {
            if (envelope is null)
            {
                return new ProfileLoad.Unreadable("The saved chain has an empty entry.");
            }
            try
            {
                envelopes.Add(Convert.FromBase64String(envelope));
            }
            catch (FormatException)
            {
                return new ProfileLoad.Unreadable("The saved chain isn't valid base64.");
            }
        }
        DeviceKeyId deviceKey = new DeviceKeyId(record.DeviceKey.Scope, record.DeviceKey.Alias);
        DeviceKeyId requestKey = new DeviceKeyId(record.RequestKey.Scope, record.RequestKey.Alias);
        AccountKeyChain chain = new AccountKeyChain(envelopes);
        Check check = await CheckAsync(accountId, record.DeviceLabel, deviceKey, requestKey, chain).ConfigureAwait(false);
        if (check.Unavailable is not null)
        {
            return new ProfileLoad.Unavailable(check.Unavailable);
        }
        if (check.Unreadable is not null)
        {
            return new ProfileLoad.Unreadable(check.Unreadable);
        }
        return new ProfileLoad.Found(new AccountProfile(accountId, _level, deviceKey, requestKey, record.DeviceLabel, chain));
    }

    /// <inheritdoc />
    public async Task<ProfileList> ListAsync()
    {
        await _indexLock.WaitAsync().ConfigureAwait(false);
        try
        {
            return await ReadOrRebuildIndexAsync().ConfigureAwait(false);
        }
        finally
        {
            _indexLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(string accountId)
    {
        if (!IsAccountId(accountId))
        {
            return false;
        }
        await _indexLock.WaitAsync().ConfigureAwait(false);
        try
        {
            // The record first, then the index: a stop between the two leaves an index entry with nothing behind it,
            // which loads as NotFound, rather than a record nothing lists. A rebuild wouldn't list it either: forgetting a
            // profile is meant to stick even though its keys stay.
            bool removed = await _store.RemoveAsync(ProfileKey(accountId)).ConfigureAwait(false);
            ProfileList current = await ReadOrRebuildIndexAsync().ConfigureAwait(false);
            bool listed = current.AccountIds.Contains(accountId, StringComparer.Ordinal);
            if (listed && current.State != ProfileListState.Incomplete)
            {
                await WriteIndexAsync(current.AccountIds.Where(id => !string.Equals(id, accountId, StringComparison.Ordinal))).ConfigureAwait(false);
            }
            return removed || listed;
        }
        finally
        {
            _indexLock.Release();
        }
    }

    private string IndexKey => _prefix + "index";

    private string DamagedIndexKey => _prefix + "index.damaged";

    private string ProfileKey(string accountId) => _prefix + "profile." + accountId;

    // The checks a record must pass to load, and a profile to be saved. Unavailable when a store fails, so a passing
    // failure never reads as a bad record.
    private async Task<Check> CheckAsync(string accountId, string label, DeviceKeyId deviceKey, DeviceKeyId requestKey, AccountKeyChain chain)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return Check.Bad("The profile has no device label.");
        }
        if (!deviceKey.IsValid || !requestKey.IsValid)
        {
            return Check.Bad("A key id isn't a valid device key id.");
        }
        if (deviceKey == requestKey)
        {
            return Check.Bad("The device key and the request key are the same key.");
        }
        if (!string.Equals(deviceKey.Scope, _scope, StringComparison.Ordinal) || !string.Equals(requestKey.Scope, _scope, StringComparison.Ordinal))
        {
            return Check.Bad("A key is outside this level's key scope.");
        }
        if (_verifier.Verify(chain) is not AccountKeyVerification.Verified verified)
        {
            return Check.Bad("The chain doesn't verify.");
        }
        if (!string.Equals(verified.State.AccountId, accountId, StringComparison.Ordinal) || verified.State.Level != _level)
        {
            return Check.Bad("The chain belongs to another account or level.");
        }
        DeviceKeyResult<DeviceKeyInfo> device;
        DeviceKeyResult<DeviceKeyInfo> request;
        try
        {
            device = await _keys.GetAsync(deviceKey).ConfigureAwait(false);
            request = await _keys.GetAsync(requestKey).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return Check.Down("The device key store failed: " + ex.GetType().Name + ".");
        }
        Check? missing = Missing(device) ?? Missing(request);
        if (missing is not null)
        {
            return missing;
        }
        if (!verified.State.Devices.TryGetValue(device.Value!.Fingerprint, out AccountDeviceRecord? listed))
        {
            return Check.Bad("The device key isn't a current device on the chain.");
        }
        if (!string.Equals(listed.Key.RequestFingerprint, request.Value!.Fingerprint, StringComparison.Ordinal))
        {
            return Check.Bad("The request key isn't the one the chain lists for this device.");
        }
        return Check.Ok;
    }

    private static Check? Missing(DeviceKeyResult<DeviceKeyInfo> result)
    {
        if (result.Succeeded && result.Value is not null)
        {
            return null;
        }
        return result.Error?.Category is DeviceKeyErrorCategory.KeyNotFound or DeviceKeyErrorCategory.KeyInvalidated
            ? Check.Bad("A key the profile names isn't usable on this device.")
            : Check.Down("The device key store failed: " + (result.Error?.Category.ToString() ?? "no error") + ".");
    }

    // Reads the index; rebuilds it from the level's device keys when it's missing or damaged. Call under the lock.
    private async Task<ProfileList> ReadOrRebuildIndexAsync()
    {
        string? json = await _store.GetAsync(IndexKey).ConfigureAwait(false);
        bool damaged = false;
        if (json is not null)
        {
            try
            {
                List<string?>? ids = JsonSerializer.Deserialize<List<string?>>(json);
                if (ids is not null && ids.All(IsAccountId))
                {
                    return new ProfileList(ids.Select(id => id!).Distinct(StringComparer.Ordinal).ToList(), ProfileListState.Listed);
                }
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException or NotSupportedException)
            {
            }
            damaged = true;
            if (await _store.GetAsync(DamagedIndexKey).ConfigureAwait(false) is null)
            {
                await _store.SetAsync(DamagedIndexKey, json).ConfigureAwait(false);
            }
        }
        DeviceKeyResult<IReadOnlyList<DeviceKeyInfo>> keys;
        try
        {
            keys = await _keys.ListAsync(_scope).ConfigureAwait(false);
        }
        catch (Exception)
        {
            keys = DeviceKeyResult<IReadOnlyList<DeviceKeyInfo>>.Failure(DeviceKeyErrorCategory.PlatformFailure, "threw");
        }
        if (!keys.Succeeded || keys.Value is null)
        {
            return new ProfileList(Array.Empty<string>(), damaged ? ProfileListState.Incomplete : ProfileListState.Listed);
        }
        List<string> found = new List<string>();
        foreach (DeviceKeyInfo key in keys.Value)
        {
            if (IsAccountId(key.Fingerprint) && !found.Contains(key.Fingerprint, StringComparer.Ordinal)
                && await _store.GetAsync(ProfileKey(key.Fingerprint)).ConfigureAwait(false) is not null)
            {
                found.Add(key.Fingerprint);
            }
        }
        if (found.Count == 0 && !damaged)
        {
            return new ProfileList(found, ProfileListState.Listed);
        }
        await WriteIndexAsync(found).ConfigureAwait(false);
        return new ProfileList(found, ProfileListState.Rebuilt);
    }

    private Task WriteIndexAsync(IEnumerable<string> ids) => _store.SetAsync(IndexKey, JsonSerializer.Serialize(ids.ToList()));

    // Account ids are fingerprints; anything else could reach into another key's name.
    private static bool IsAccountId(string? accountId)
        => !string.IsNullOrEmpty(accountId) && accountId.Length <= 128 && accountId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or ':');

    private sealed record Check(string? Unreadable, string? Unavailable)
    {
        public static readonly Check Ok = new Check(null, null);

        public static Check Bad(string reason) => new Check(reason, null);

        public static Check Down(string reason) => new Check(null, reason);
    }

    private sealed record KeyIdRecord(string? Scope, string? Alias);

    private sealed record ProfileRecord(int Version, string? AccountId, string? Level, string? DeviceLabel, KeyIdRecord? DeviceKey, KeyIdRecord? RequestKey, List<string?>? Envelopes);
}
