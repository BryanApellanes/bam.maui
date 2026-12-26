using System.Runtime.CompilerServices;
using System.Text.Json;
using Bam.Encryption.DeviceKeys;
using Bam.Protocol.Accounts;

namespace Bam.Maui.Accounts;

/// <summary>
/// An <see cref="IProfileVault"/> over an <see cref="ISecureValueStore"/> and an <see cref="IAppFileStore"/>. Each
/// profile is one small JSON record in the secure store under <c>bam.accounts.&lt;level&gt;.profile.&lt;account id&gt;</c>,
/// holding the key ids, the label, and the chain's length and head hash. The chain itself, public and signed but growing
/// with every entry, is a file named <c>bam.accounts.&lt;level&gt;.chain.&lt;hash of the account id&gt;</c>. The level's
/// index of account ids is under <c>bam.accounts.&lt;level&gt;.index</c> with a backup copy at <c>index.backup</c>, so a
/// dev build and a prod build on one device keep apart, as their keys do.
/// <list type="bullet">
/// <item>The chain file must start with the chain the record describes: the same length or longer (a stop between
/// writing the file and the record), with the head hash matching at the recorded length. A file that's shorter or
/// different, because it was rolled back or replaced, is <see cref="ProfileLoad.Unreadable"/>. Version 1 records, with
/// the chain inside, still load, and are written as version 2 at their next save.</item>
/// <item>Loading and saving make the same checks: the chain verifies with the level's verifier and belongs to the
/// account and level; both key ids are valid, different, and in the level's key scope; the device key is in the device
/// key store and is a current device on the chain; the request key is the one the chain lists for that device. A key
/// the OS removed is <see cref="ProfileLoad.KeysUnusable"/>, not bad data. A save never replaces a good record with one
/// that won't load, nor a newer app's record.</item>
/// <item>A missing or damaged index is rebuilt from its backup, the ids readable in every damaged copy (each is kept
/// under <c>index.damaged</c>), and the level's device keys, keeping only ids with a saved record; see
/// <see cref="ProfileListState"/> for what that can miss. When it can't be completed, nothing is rewritten and a save
/// throws, so the index never shrinks unseen.</item>
/// <item>Index updates are serialized per secure store, so several vaults over one store don't lose entries.</item>
/// </list>
/// </summary>
public sealed class ProfileVault : IProfileVault
{
    /// <summary>The record version this vault writes.</summary>
    public const int CurrentVersion = 2;

    private const int InlineChainVersion = 1;

    private const int MaxDamagedCopies = 16;

    private const int MaxHexScan = 1024 * 72;

    private static readonly ConditionalWeakTable<ISecureValueStore, SemaphoreSlim> Locks = new ConditionalWeakTable<ISecureValueStore, SemaphoreSlim>();

    private static readonly System.Text.RegularExpressions.Regex HexId = new System.Text.RegularExpressions.Regex("(?=([0-9a-f]{64}))", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static readonly System.Text.RegularExpressions.Regex IdLike = new System.Text.RegularExpressions.Regex("[A-Za-z0-9_:-]{16,128}", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private readonly ISecureValueStore _store;
    private readonly IAppFileStore _files;
    private readonly IDeviceKeyStore _keys;
    private readonly AccountKeyChainVerifier _verifier;
    private readonly ProcessModes _level;
    private readonly string _scope;
    private readonly string _prefix;
    private readonly SemaphoreSlim _indexLock;

    /// <summary>Creates the vault.</summary>
    /// <param name="store">Where records are kept.</param>
    /// <param name="files">Where chains are kept. Pair one file store with one secure store: a record and its chain file are read together.</param>
    /// <param name="keys">The device key store the profiles' keys are in; read to check keys and rebuild the index, never written.</param>
    /// <param name="verifier">Verifies chains; its level must be the options' level. A verifier for another level refuses every chain.</param>
    /// <param name="options">The same options the <see cref="AccountKeyService"/> uses, for the level and the key scope.</param>
    public ProfileVault(ISecureValueStore store, IAppFileStore files, IDeviceKeyStore keys, AccountKeyChainVerifier verifier, AccountKeyServiceOptions options)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _files = files ?? throw new ArgumentNullException(nameof(files));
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
        if (check.Unreadable is not null || check.KeysGone is not null)
        {
            throw new ArgumentException("The profile wouldn't load: " + (check.Unreadable ?? check.KeysGone), nameof(profile));
        }
        ProfileRecord record = new ProfileRecord(CurrentVersion, profile.AccountId, profile.Level.ToString(), profile.DeviceLabel,
            new KeyIdRecord(profile.DeviceKey.Scope, profile.DeviceKey.Alias), new KeyIdRecord(profile.RequestKey.Scope, profile.RequestKey.Alias),
            null, profile.Chain.NextSeq, profile.Chain.NextPrev);
        byte[] chainFile = JsonSerializer.SerializeToUtf8Bytes(profile.Chain.Envelopes.Select(envelope => (string?)Convert.ToBase64String(envelope)).ToList());
        await _indexLock.WaitAsync().ConfigureAwait(false);
        try
        {
            string? existing = await _store.GetAsync(ProfileKey(profile.AccountId)).ConfigureAwait(false);
            if (existing is not null && VersionOf(existing) is int version && version > CurrentVersion)
            {
                throw new InvalidOperationException("A newer version of the app saved this profile; this version won't overwrite it.");
            }
            ProfileList current = await ReadOrRebuildIndexAsync().ConfigureAwait(false);
            if (current.State == ProfileListState.Incomplete)
            {
                throw new InvalidOperationException("The profile index can't be completed now (its copies are unusable and the device key store's listing failed); nothing was saved.");
            }
            // The index, then the chain file, then the record: a stop after the index leaves an entry that loads as
            // NotFound, never a record nothing lists; a stop after the chain file leaves a chain that starts with the
            // one the old record describes, which loads.
            if (!current.AccountIds.Contains(profile.AccountId, StringComparer.Ordinal))
            {
                await WriteIndexAsync(current.AccountIds.Append(profile.AccountId)).ConfigureAwait(false);
            }
            await _files.WriteAsync(ChainName(profile.AccountId), chainFile).ConfigureAwait(false);
            await _store.SetAsync(ProfileKey(profile.AccountId), JsonSerializer.Serialize(record)).ConfigureAwait(false);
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
        // The version on its own first: a newer record may change a field's type, which mustn't read as damage.
        if (VersionOf(json) is int version && version > CurrentVersion)
        {
            return new ProfileLoad.SavedByNewerVersion(version);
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
        if (record is null || (record.Version != CurrentVersion && record.Version != InlineChainVersion) || record.DeviceKey is null || record.RequestKey is null
            || (record.Version == InlineChainVersion ? record.Envelopes is null : record.ChainLength is null || record.ChainHead is null)
            || record.DeviceLabel is null || record.DeviceKey.Scope is null || record.DeviceKey.Alias is null || record.RequestKey.Scope is null || record.RequestKey.Alias is null)
        {
            return new ProfileLoad.Unreadable("The saved profile is missing a field or has an unknown version.");
        }
        if (!string.Equals(record.AccountId, accountId, StringComparison.Ordinal) || !string.Equals(record.Level, _level.ToString(), StringComparison.Ordinal))
        {
            return new ProfileLoad.Unreadable("The saved profile names another account or level.");
        }
        List<string?>? saved = record.Envelopes;
        if (record.Version == CurrentVersion)
        {
            byte[]? file;
            try
            {
                file = await _files.ReadAsync(ChainName(accountId)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                return new ProfileLoad.Unavailable("The app file store failed: " + ex.GetType().Name + ".");
            }
            if (file is null)
            {
                return new ProfileLoad.Unreadable("The saved chain file is missing.");
            }
            try
            {
                saved = JsonSerializer.Deserialize<List<string?>>(file);
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException or NotSupportedException)
            {
                return new ProfileLoad.Unreadable("The saved chain file isn't valid JSON.");
            }
            if (saved is null)
            {
                return new ProfileLoad.Unreadable("The saved chain file is empty.");
            }
        }
        List<byte[]> envelopes = new List<byte[]>();
        foreach (string? envelope in saved!)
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
        if (record.Version == CurrentVersion)
        {
            // The file may run ahead of the record (a stop between the two writes), never behind it or apart from it.
            long length = record.ChainLength!.Value;
            if (length < 1 || length > envelopes.Count
                || !string.Equals(new AccountKeyChain(envelopes.Take((int)length)).NextPrev, record.ChainHead, StringComparison.Ordinal))
            {
                return new ProfileLoad.Unreadable("The saved chain doesn't match the profile: it was replaced or rolled back.");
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
        if (check.KeysGone is not null)
        {
            return new ProfileLoad.KeysUnusable(accountId, chain, check.KeysGone);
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
            // which loads as NotFound. A rebuild keeps only ids with a record, so a forgotten profile doesn't come back,
            // and the id is scrubbed from the kept damaged copies too.
            bool removed = await _store.RemoveAsync(ProfileKey(accountId)).ConfigureAwait(false);
            removed |= await _files.DeleteAsync(ChainName(accountId)).ConfigureAwait(false);
            ProfileList current = await ReadOrRebuildIndexAsync().ConfigureAwait(false);
            bool listed = current.AccountIds.Contains(accountId, StringComparer.Ordinal);
            if (listed && current.State != ProfileListState.Incomplete)
            {
                await WriteIndexAsync(current.AccountIds.Where(id => !string.Equals(id, accountId, StringComparison.Ordinal))).ConfigureAwait(false);
            }
            List<string> damaged = await ReadDamagedAsync().ConfigureAwait(false);
            if (damaged.Any(text => text.Contains(accountId, StringComparison.Ordinal)))
            {
                await _store.SetAsync(DamagedIndexKey, JsonSerializer.Serialize(damaged.Select(text => text.Replace(accountId, string.Empty, StringComparison.Ordinal)).ToList())).ConfigureAwait(false);
            }
            return removed || listed;
        }
        finally
        {
            _indexLock.Release();
        }
    }

    private string IndexKey => _prefix + "index";

    private string BackupIndexKey => _prefix + "index.backup";

    private string DamagedIndexKey => _prefix + "index.damaged";

    private string ProfileKey(string accountId) => _prefix + "profile." + accountId;

    // Account ids may hold ':', which file names can't: the file is named for the id's hash, and the chain inside must
    // still name the account.
    private string ChainName(string accountId)
        => _prefix + "chain." + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(accountId)));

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
            ? Check.Gone("A key the profile names is gone from this device or was invalidated (" + result.Error.Category + ").")
            : Check.Down("The device key store failed: " + (result.Error?.Category.ToString() ?? "no error") + ".");
    }

    // Reads the index; rebuilds it when it's missing or damaged. Call under the lock.
    private async Task<ProfileList> ReadOrRebuildIndexAsync()
    {
        string? primaryText = await _store.GetAsync(IndexKey).ConfigureAwait(false);
        List<string>? primary = ParseIndex(primaryText);
        if (primary is not null)
        {
            return new ProfileList(primary, ProfileListState.Listed);
        }
        string? backupText = await _store.GetAsync(BackupIndexKey).ConfigureAwait(false);
        List<string>? backup = ParseIndex(backupText);
        List<string> damaged = await ReadDamagedAsync().ConfigureAwait(false);
        bool damagedNow = false;
        foreach (string? text in new[] { primaryText, backup is null ? backupText : null })
        {
            if (text is not null && !damaged.Contains(text, StringComparer.Ordinal))
            {
                damaged.Add(text);
                damagedNow = true;
            }
        }
        if (damagedNow)
        {
            await _store.SetAsync(DamagedIndexKey, JsonSerializer.Serialize(damaged.TakeLast(MaxDamagedCopies).ToList())).ConfigureAwait(false);
        }

        List<string> candidates = new List<string>(backup ?? new List<string>());
        candidates.AddRange(damaged.SelectMany(text => IdLike.Matches(text).Select(match => match.Value)));
        // Ids are hex fingerprints, so overlapping hex windows also find one whose neighbours ran into it (a changed
        // quote, or "\u0022" in a serialized copy).
        // Bounded: each window costs a store read, so only the first MaxHexScan characters of a copy get this search
        // (enough for a full index of 1,024 ids).
        candidates.AddRange(damaged.SelectMany(text => HexId.Matches(text.Length > MaxHexScan ? text[..MaxHexScan] : text).Select(match => match.Groups[1].Value)));
        bool listedKeys = false;
        try
        {
            DeviceKeyResult<IReadOnlyList<DeviceKeyInfo>> keys = await _keys.ListAsync(_scope).ConfigureAwait(false);
            if (keys.Succeeded && keys.Value is not null)
            {
                candidates.AddRange(keys.Value.Select(key => key.Fingerprint));
                listedKeys = true;
            }
        }
        catch (Exception)
        {
            // A listing that throws counts as one that failed.
        }
        List<string> found = new List<string>();
        foreach (string id in candidates.Where(IsAccountId).Distinct(StringComparer.Ordinal))
        {
            if (await _store.GetAsync(ProfileKey(id)).ConfigureAwait(false) is not null)
            {
                found.Add(id);
            }
        }
        if (backup is null && !listedKeys)
        {
            // What could be found is shown, but nothing is written: the list may be short.
            return new ProfileList(found, ProfileListState.Incomplete);
        }
        if (found.Count == 0 && primaryText is null && backupText is null)
        {
            // A new device: nothing saved yet, nothing to rebuild.
            return new ProfileList(found, ProfileListState.Listed);
        }
        await WriteIndexAsync(found).ConfigureAwait(false);
        return new ProfileList(found, ProfileListState.Rebuilt);
    }

    private static List<string>? ParseIndex(string? json)
    {
        if (json is null)
        {
            return null;
        }
        try
        {
            List<string?>? ids = JsonSerializer.Deserialize<List<string?>>(json);
            return ids is not null && ids.All(IsAccountId) ? ids.Select(id => id!).Distinct(StringComparer.Ordinal).ToList() : null;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private async Task<List<string>> ReadDamagedAsync()
    {
        string? json = await _store.GetAsync(DamagedIndexKey).ConfigureAwait(false);
        if (json is null)
        {
            return new List<string>();
        }
        try
        {
            return JsonSerializer.Deserialize<List<string?>>(json)?.Where(text => text is not null).Select(text => text!).ToList() ?? new List<string>();
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or NotSupportedException)
        {
            // The kept copies are themselves damaged: keep that text as one more copy.
            return new List<string> { json };
        }
    }

    // The record's version, read on its own so a newer record's other fields can't make it look damaged.
    private static int? VersionOf(string json)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("Version", out JsonElement version)
                || version.ValueKind != JsonValueKind.Number)
            {
                return null;
            }
            if (version.TryGetInt32(out int value))
            {
                return value;
            }
            // A number that isn't an int (2.5, 99999999999): newer if it's above ours, so it's kept, not overwritten.
            return version.TryGetDouble(out double number) && number > CurrentVersion ? (int)Math.Min(Math.Ceiling(number), int.MaxValue) : null;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    // The backup first, then the primary: a stop between the two leaves the primary as it was, still readable.
    private async Task WriteIndexAsync(IEnumerable<string> ids)
    {
        string json = JsonSerializer.Serialize(ids.ToList());
        await _store.SetAsync(BackupIndexKey, json).ConfigureAwait(false);
        await _store.SetAsync(IndexKey, json).ConfigureAwait(false);
    }

    // Account ids are fingerprints; anything else could reach into another key's name.
    internal static bool IsAccountId(string? accountId)
        => !string.IsNullOrEmpty(accountId) && accountId.Length <= 128 && accountId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or ':');

    private sealed record Check(string? Unreadable, string? Unavailable, string? KeysGone)
    {
        public static readonly Check Ok = new Check(null, null, null);

        public static Check Bad(string reason) => new Check(reason, null, null);

        public static Check Down(string reason) => new Check(null, reason, null);

        public static Check Gone(string reason) => new Check(null, null, reason);
    }

    private sealed record KeyIdRecord(string? Scope, string? Alias);

    // Version 1 carries the chain (Envelopes); version 2 carries its length and head hash, with the chain in a file.
    private sealed record ProfileRecord(int Version, string? AccountId, string? Level, string? DeviceLabel, KeyIdRecord? DeviceKey, KeyIdRecord? RequestKey,
        List<string?>? Envelopes, long? ChainLength = null, string? ChainHead = null);
}
