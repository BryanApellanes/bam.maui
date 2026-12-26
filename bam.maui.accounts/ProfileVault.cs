using System.Runtime.CompilerServices;
using System.Text.Json;
using Bam.Encryption.DeviceKeys;
using Bam.Protocol.Accounts;

namespace Bam.Maui.Accounts;

/// <summary>
/// An <see cref="IProfileVault"/> over an <see cref="ISecureValueStore"/> and an <see cref="IAppFileStore"/>. Each
/// profile is one small JSON record in the secure store under <c>bam.accounts.&lt;level&gt;.profile.&lt;account id&gt;</c>,
/// holding the key ids, the label, and the chain's length and head hash. The chain itself, public and signed but growing
/// with every entry, is a file named for the account and for that chain:
/// <c>bam.accounts.&lt;level&gt;.chain.&lt;account hash&gt;.&lt;length&gt;.&lt;head hash&gt;</c>. The level's
/// index of account ids is under <c>bam.accounts.&lt;level&gt;.index</c> with a backup copy at <c>index.backup</c>, so a
/// dev build and a prod build on one device keep apart, as their keys do.
/// <list type="bullet">
/// <item>A save writes the new chain's file, then the record, then removes the account's other chain files, so the
/// record is the one commit point: a stop at any step loads the old profile or the new one, whether or not the new
/// chain extends the old. The file the record names must hold exactly that chain; when it's missing or holds another,
/// the load is <see cref="ProfileLoad.ChainNeeded"/>, with what's needed to pull the chain again. Version 1 records,
/// with the chain inside, still load, and are written as version 2 at their next save.</item>
/// <item>Loads, saves and deletes over one secure store are serialized, so a load never reads a record and then a chain
/// file a save has just replaced.</item>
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
    public Task SaveAsync(AccountProfile profile) => SaveCoreAsync(profile, null);

    /// <summary>
    /// Saves a profile rebuilt after <see cref="ProfileLoad.ChainNeeded"/> with a chain pulled from elsewhere. The pulled
    /// chain must reach the saved anchor (<see cref="ProfileLoad.ChainNeeded.Admits"/>), so a stale or hostile source
    /// can't move this device back to an older chain, and the saved record must still be the one the load saw.
    /// </summary>
    /// <param name="needed">The load result.</param>
    /// <param name="pulled">The chain pulled from the account's home or another device.</param>
    /// <returns>The profile saved.</returns>
    /// <exception cref="ArgumentException">The pulled chain doesn't reach the anchor, or the profile wouldn't load.</exception>
    /// <exception cref="InvalidOperationException">The saved record changed since the load, or a store failed.</exception>
    public async Task<AccountProfile> SaveRecoveredAsync(ProfileLoad.ChainNeeded needed, AccountKeyChain pulled)
    {
        ArgumentNullException.ThrowIfNull(needed);
        ArgumentNullException.ThrowIfNull(pulled);
        if (!needed.Admits(pulled))
        {
            throw new ArgumentException("The pulled chain doesn't reach the chain this device last saved; it may be older. Pull it again from a current source.", nameof(pulled));
        }
        AccountProfile profile = new AccountProfile(needed.AccountId, _level, needed.DeviceKey, needed.RequestKey, needed.DeviceLabel, pulled);
        await SaveCoreAsync(profile, needed).ConfigureAwait(false);
        return profile;
    }

    private async Task SaveCoreAsync(AccountProfile profile, ProfileLoad.ChainNeeded? anchor)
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
            if (anchor is not null && !StillAnchoredAt(existing, anchor))
            {
                throw new InvalidOperationException("The saved profile changed since it was loaded; load it again.");
            }
            ProfileList current = await ReadOrRebuildIndexAsync().ConfigureAwait(false);
            if (current.State == ProfileListState.Incomplete)
            {
                throw new InvalidOperationException("The profile index can't be completed now (its copies are unusable and the device key store's listing failed); nothing was saved.");
            }
            // The index, then the new chain's file, then the record, then the old files. A stop after the index leaves an
            // entry that loads as NotFound, never a record nothing lists. Until the record is written it names the old
            // chain's file, which is untouched; after it, the new one. Old files are removed only after that, and one
            // that can't be is removed by a later save or delete.
            if (!current.AccountIds.Contains(profile.AccountId, StringComparer.Ordinal))
            {
                await WriteIndexAsync(current.AccountIds.Append(profile.AccountId)).ConfigureAwait(false);
            }
            string chainName = ChainName(profile.AccountId, profile.Chain.NextSeq, profile.Chain.NextPrev);
            await _files.WriteAsync(chainName, chainFile).ConfigureAwait(false);
            await _store.SetAsync(ProfileKey(profile.AccountId), JsonSerializer.Serialize(record)).ConfigureAwait(false);
            await RemoveChainFilesAsync(profile.AccountId, chainName).ConfigureAwait(false);
        }
        finally
        {
            _indexLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<ProfileLoad> LoadAsync(string accountId)
    {
        await _indexLock.WaitAsync().ConfigureAwait(false);
        try
        {
            return await LoadUnderLockAsync(accountId).ConfigureAwait(false);
        }
        finally
        {
            _indexLock.Release();
        }
    }

    private async Task<ProfileLoad> LoadUnderLockAsync(string accountId)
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
                file = await _files.ReadAsync(ChainName(accountId, record.ChainLength!.Value, record.ChainHead!)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                return new ProfileLoad.Unavailable("The app file store failed: " + ex.GetType().Name + ".");
            }
            if (file is null)
            {
                return ChainNeeded(record, accountId, "The saved chain file is missing.");
            }
            try
            {
                saved = JsonSerializer.Deserialize<List<string?>>(file);
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException or NotSupportedException)
            {
                return ChainNeeded(record, accountId, "The saved chain file isn't valid JSON.");
            }
            if (saved is null)
            {
                return ChainNeeded(record, accountId, "The saved chain file is empty.");
            }
        }
        bool inFile = record.Version == CurrentVersion;
        List<byte[]> envelopes = new List<byte[]>();
        foreach (string? envelope in saved!)
        {
            if (envelope is null)
            {
                return inFile ? ChainNeeded(record, accountId, "The saved chain has an empty entry.") : new ProfileLoad.Unreadable("The saved chain has an empty entry.");
            }
            try
            {
                envelopes.Add(Convert.FromBase64String(envelope));
            }
            catch (FormatException)
            {
                return inFile ? ChainNeeded(record, accountId, "The saved chain isn't valid base64.") : new ProfileLoad.Unreadable("The saved chain isn't valid base64.");
            }
        }
        // The file must hold exactly the chain the record names: not a longer one, a shorter one, or another.
        if (inFile && (envelopes.Count != record.ChainLength
            || !string.Equals(new AccountKeyChain(envelopes).NextPrev, record.ChainHead, StringComparison.Ordinal)))
        {
            return ChainNeeded(record, accountId, "The saved chain file doesn't hold the chain the profile names: it was replaced or rolled back.");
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
            // In a version 2 record the chain came from the file: a chain that doesn't verify there (a changed entry below
            // the head, say) is the file's fault, and the record can be repaired by pulling the chain again.
            return inFile && check.ChainFault ? ChainNeeded(record, accountId, check.Unreadable) : new ProfileLoad.Unreadable(check.Unreadable);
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
            // The account's chain files go after the record, so a stop leaves files no record names, which a later delete
            // or save of the account removes; a file that can't be removed is left for that too.
            bool removed = await _store.RemoveAsync(ProfileKey(accountId)).ConfigureAwait(false);
            removed |= await RemoveChainFilesAsync(accountId, null).ConfigureAwait(false);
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

    // Account ids may hold ':', which file names can't: files are named for hashes, and the chain inside must still name
    // the account and match the record.
    private string ChainPrefix(string accountId) => _prefix + "chain." + Hash(accountId) + ".";

    private string ChainName(string accountId, long length, string head) => ChainPrefix(accountId) + length + "." + Hash(head);

    private static string Hash(string text) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)))[..32];

    // Removes the account's chain files other than keep. Best effort: a file left now is removed by a later save or delete.
    private async Task<bool> RemoveChainFilesAsync(string accountId, string? keep)
    {
        bool removed = false;
        IReadOnlyList<string> names;
        try
        {
            names = await _files.ListAsync(ChainPrefix(accountId)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Best effort, after the commit: a store failure here mustn't report a committed save as failed.
            return false;
        }
        foreach (string name in names.Where(name => !string.Equals(name, keep, StringComparison.Ordinal)))
        {
            try
            {
                removed |= await _files.DeleteAsync(name).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Left for a later save or delete.
            }
        }
        return removed;
    }

    // Whether every entry after genesis decodes and names the hash of the envelope before it, so the head hash pins the
    // whole chain.
    private static bool LinksIntact(AccountKeyChain chain)
    {
        for (int i = 1; i < chain.Envelopes.Count; i++)
        {
            AccountKeyCodecResult<AccountKeyEnvelope> envelope = AccountKeyEnvelopeCodec.Decode(chain.Envelopes[i]);
            if (!envelope.Succeeded || envelope.Value is null)
            {
                return false;
            }
            AccountKeyCodecResult<AccountKeyEntry> entry = AccountKeyEntryCodec.Decode(envelope.Value.Payload);
            if (!entry.Succeeded || entry.Value is null || !string.Equals(entry.Value.Prev, AccountKeyEnvelopeCodec.Hash(chain.Envelopes[i - 1]), StringComparison.Ordinal))
            {
                return false;
            }
        }
        return true;
    }

    // Whether the saved record is still the one a ChainNeeded came from: version, chain length and head, label and key ids.
    private static bool StillAnchoredAt(string? existing, ProfileLoad.ChainNeeded anchor)
    {
        if (existing is null)
        {
            return false;
        }
        try
        {
            ProfileRecord? record = JsonSerializer.Deserialize<ProfileRecord>(existing);
            return record is not null && record.Version == CurrentVersion && record.ChainLength == anchor.ChainLength
                && string.Equals(record.ChainHead, anchor.ChainHead, StringComparison.Ordinal)
                && string.Equals(record.DeviceLabel, anchor.DeviceLabel, StringComparison.Ordinal)
                && record.DeviceKey is not null && record.DeviceKey.Scope == anchor.DeviceKey.Scope && record.DeviceKey.Alias == anchor.DeviceKey.Alias
                && record.RequestKey is not null && record.RequestKey.Scope == anchor.RequestKey.Scope && record.RequestKey.Alias == anchor.RequestKey.Alias;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    // ChainNeeded only for a record whose own fields would pass the checks, so the app never builds a profile from bad
    // key ids; anything else is Unreadable.
    private ProfileLoad ChainNeeded(ProfileRecord record, string accountId, string reason)
    {
        DeviceKeyId deviceKey = new DeviceKeyId(record.DeviceKey!.Scope!, record.DeviceKey.Alias!);
        DeviceKeyId requestKey = new DeviceKeyId(record.RequestKey!.Scope!, record.RequestKey.Alias!);
        if (!deviceKey.IsValid || !requestKey.IsValid || deviceKey == requestKey || string.IsNullOrWhiteSpace(record.DeviceLabel)
            || !string.Equals(deviceKey.Scope, _scope, StringComparison.Ordinal) || !string.Equals(requestKey.Scope, _scope, StringComparison.Ordinal)
            || record.ChainLength is not >= 1 || string.IsNullOrEmpty(record.ChainHead))
        {
            return new ProfileLoad.Unreadable("The saved profile's chain file is unusable and its record doesn't check out either.");
        }
        return new ProfileLoad.ChainNeeded(accountId, deviceKey, requestKey, record.DeviceLabel!, record.ChainLength.Value, record.ChainHead!, reason);
    }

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
        AccountKeyVerification verification = _verifier.Verify(chain);
        if (verification is not AccountKeyVerification.Verified verified)
        {
            // The head check pins the entries below the head only through their links. With every link intact, the file
            // is the chain the record names, so a chain for another level or account means the record is wrong, which no
            // pulled chain can repair. With a link broken, an entry below the head was changed: the file's fault, which
            // pulling the chain repairs, whatever the verifier stopped at first.
            return verification is AccountKeyVerification.Refused { Code: AccountKeyRefusal.WrongLevel or AccountKeyRefusal.WrongAccount } && LinksIntact(chain)
                ? Check.Bad("The chain is for another account or level.")
                : Check.BadChain("The chain doesn't verify.");
        }
        if (!string.Equals(verified.State.AccountId, accountId, StringComparison.Ordinal) || verified.State.Level != _level)
        {
            // Verified, so every link is intact: the file is the chain the record names, and it's another account's or
            // level's, so the record is wrong.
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

    private sealed record Check(string? Unreadable, string? Unavailable, string? KeysGone, bool ChainFault = false)
    {
        public static readonly Check Ok = new Check(null, null, null);

        public static Check Bad(string reason) => new Check(reason, null, null);

        public static Check BadChain(string reason) => new Check(reason, null, null, true);

        public static Check Down(string reason) => new Check(null, reason, null);

        public static Check Gone(string reason) => new Check(null, null, reason);
    }

    private sealed record KeyIdRecord(string? Scope, string? Alias);

    // Version 1 carries the chain (Envelopes); version 2 carries its length and head hash, with the chain in a file.
    private sealed record ProfileRecord(int Version, string? AccountId, string? Level, string? DeviceLabel, KeyIdRecord? DeviceKey, KeyIdRecord? RequestKey,
        List<string?>? Envelopes, long? ChainLength = null, string? ChainHead = null);
}
