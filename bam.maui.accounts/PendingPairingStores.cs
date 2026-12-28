using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bam.Protocol.Accounts;

namespace Bam.Maui.Accounts;

/// <summary>
/// Keeps the new device's unfinished joins across restarts (bam.maui#157). Several can be kept: a second join never
/// overwrites an unresolved first one.
/// </summary>
public interface IPendingJoinStore
{
    /// <summary>Saves the record, replacing the one with the same id.</summary>
    /// <param name="record">The record; its id comes from <see cref="PendingPairingIds.New"/>.</param>
    /// <returns>A task.</returns>
    Task SaveAsync(PendingJoinRecord record);

    /// <summary>Every unresolved join this store can read, oldest first.</summary>
    /// <returns>The records.</returns>
    Task<IReadOnlyList<PendingJoinRecord>> ListAsync();

    /// <summary>The ids of saved joins that can't be read (damaged, or written by a newer app). Remove clears one.</summary>
    /// <returns>The ids.</returns>
    Task<IReadOnlyList<string>> ListUnreadableAsync();

    /// <summary>Removes one record.</summary>
    /// <param name="id">Its id.</param>
    /// <returns>Whether it was there.</returns>
    Task<bool> RemoveAsync(string id);
}

/// <summary>
/// Keeps the existing device's unfinished adds across restarts (bam.maui#157). Several can be kept: a second add never
/// overwrites an unresolved first one.
/// </summary>
public interface IPendingAddStore
{
    /// <summary>Saves the record and the signed chain, replacing the record with the same id.</summary>
    /// <param name="record">The record; its id comes from <see cref="PendingPairingIds.New"/>. The store sets its chain length and head.</param>
    /// <param name="chain">The chain this device signed with the new device on it.</param>
    /// <returns>A task.</returns>
    Task SaveAsync(PendingAddRecord record, AccountKeyChain chain);

    /// <summary>Saves the record alone, for a change to what was sent; the stored chain, and the length and head that name it, stay.</summary>
    /// <param name="record">The record.</param>
    /// <returns>A task.</returns>
    Task UpdateAsync(PendingAddRecord record);

    /// <summary>
    /// Every unresolved add this store can read, oldest first, each with its chain. The chain is null when its file is
    /// missing, can't be read, or isn't the chain the record names.
    /// </summary>
    /// <returns>The adds.</returns>
    Task<IReadOnlyList<PendingAdd>> ListAsync();

    /// <summary>The ids of saved adds that can't be read (damaged, or written by a newer app). Remove clears one.</summary>
    /// <returns>The ids.</returns>
    Task<IReadOnlyList<string>> ListUnreadableAsync();

    /// <summary>Removes one record and its chain.</summary>
    /// <param name="id">Its id.</param>
    /// <returns>Whether it was there.</returns>
    Task<bool> RemoveAsync(string id);
}

/// <summary>Ids for pending pairing records: 32 lowercase hex characters, safe as a file name.</summary>
public static class PendingPairingIds
{
    private static readonly Regex Embedded = new Regex("[0-9a-f]{32}", RegexOptions.CultureInvariant);

    /// <summary>A new random id.</summary>
    /// <returns>The id.</returns>
    public static string New() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    /// <summary>Whether the text is an id this makes.</summary>
    /// <param name="id">The text.</param>
    /// <returns>Whether it is.</returns>
    public static bool IsValid(string? id) => id is { Length: 32 } && id.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');

    internal static string Checked(string id) => IsValid(id) ? id : throw new ArgumentException("The id isn't a pending pairing id.", nameof(id));

    // Every id-shaped run in damaged index text, so a damaged index can still be recovered from.
    internal static IEnumerable<string> Within(string? text) => text is null ? Enumerable.Empty<string>() : Embedded.Matches(text).Select(match => match.Value);
}

/// <summary>
/// The secure-store side shared by both stores, built as <see cref="ProfileVault"/> is over the same storage:
/// <list type="bullet">
/// <item>Keys carry the level (<c>bam.accounts.&lt;level&gt;.pairing...</c>), so dev, test and prod builds on one device keep apart.</item>
/// <item>One lock per secure store, shared by every instance over it.</item>
/// <item>An index of ids in two copies. A save lists the id before it writes the record, and a removal deletes the record
/// before it unlists the id, so a stop leaves at most a listed id with nothing behind it, never a record nothing lists.</item>
/// <item>An index whose copies are both unreadable is rebuilt from the ids that appear in them and still have a record.</item>
/// </list>
/// </summary>
public abstract class PendingPairingStore<TRecord> where TRecord : class
{
    /// <summary>The record version this app writes.</summary>
    public const int CurrentVersion = 1;

    private static readonly ConditionalWeakTable<ISecureValueStore, SemaphoreSlim> Locks = new ConditionalWeakTable<ISecureValueStore, SemaphoreSlim>();

    private readonly SemaphoreSlim _lock;
    private readonly string _prefix;

    /// <summary>Makes the store.</summary>
    /// <param name="store">The secure store the profile vault uses.</param>
    /// <param name="level">The level this build runs at.</param>
    /// <param name="kind">What the store keeps: <c>join</c> or <c>add</c>.</param>
    protected PendingPairingStore(ISecureValueStore store, ProcessModes level, string kind)
    {
        ArgumentNullException.ThrowIfNull(store);
        Store = store;
        Level = level;
        _prefix = "bam.accounts." + level.ToString().ToLowerInvariant() + ".pairing." + kind;
        _lock = Locks.GetValue(store, _ => new SemaphoreSlim(1, 1));
    }

    /// <summary>The secure store.</summary>
    protected ISecureValueStore Store { get; }

    /// <summary>The level this build runs at.</summary>
    protected ProcessModes Level { get; }

    /// <summary>Runs an action under the lock shared by every store over this secure store.</summary>
    /// <param name="action">The action.</param>
    /// <returns>Its result.</returns>
    protected async Task<T> LockedAsync<T>(Func<Task<T>> action)
    {
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            return await action().ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Lists the id, repairing the index if needed. Call under the lock, before writing the record.</summary>
    /// <param name="id">The id.</param>
    /// <returns>A task.</returns>
    protected async Task ListIdAsync(string id)
    {
        IndexRead index = await ReadIndexAsync().ConfigureAwait(false);
        if (!index.Ids.Contains(id, StringComparer.Ordinal) || index.Repaired)
        {
            await WriteIndexAsync(index.Ids.Append(id).Distinct(StringComparer.Ordinal)).ConfigureAwait(false);
        }
    }

    /// <summary>Unlists the id, repairing the index if needed. Call under the lock, after removing the record.</summary>
    /// <param name="id">The id.</param>
    /// <returns>A task.</returns>
    protected async Task UnlistIdAsync(string id)
    {
        IndexRead index = await ReadIndexAsync().ConfigureAwait(false);
        if (index.Ids.Contains(id, StringComparer.Ordinal) || index.Repaired)
        {
            await WriteIndexAsync(index.Ids.Where(listed => !string.Equals(listed, id, StringComparison.Ordinal))).ConfigureAwait(false);
        }
    }

    /// <summary>Writes one record. Call under the lock, after <see cref="ListIdAsync"/>.</summary>
    /// <param name="id">The id.</param>
    /// <param name="record">The record.</param>
    /// <returns>A task.</returns>
    protected Task WriteRecordAsync(string id, TRecord record) => Store.SetAsync(RecordKey(id), JsonSerializer.Serialize(record));

    /// <summary>Removes one record, leaving its id listed. Call under the lock, before <see cref="UnlistIdAsync"/>.</summary>
    /// <param name="id">The id.</param>
    /// <returns>Whether a record was there.</returns>
    protected Task<bool> RemoveRecordAsync(string id) => Store.RemoveAsync(RecordKey(id));

    /// <summary>The value stored under the id, and the record when it can be read. Call under the lock.</summary>
    /// <param name="id">The id.</param>
    /// <returns>What is stored.</returns>
    protected async Task<StoredRecord> ReadRecordAsync(string id)
    {
        string? json = await Store.GetAsync(RecordKey(id)).ConfigureAwait(false);
        if (json is null)
        {
            return new StoredRecord(false, null);
        }
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || (document.RootElement.TryGetProperty("Version", out JsonElement version) && (version.ValueKind != JsonValueKind.Number || version.GetInt32() > CurrentVersion)))
            {
                // A newer app's record, or not a record: neither read nor overwritten.
                return new StoredRecord(true, null);
            }
            return new StoredRecord(true, JsonSerializer.Deserialize<TRecord>(json));
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException)
        {
            return new StoredRecord(true, null);
        }
    }

    /// <summary>Refuses to replace a record this app can't read. Call under the lock, before writing.</summary>
    /// <param name="id">The id.</param>
    /// <returns>A task.</returns>
    protected async Task RefuseUnreadableAsync(string id)
    {
        StoredRecord stored = await ReadRecordAsync(id).ConfigureAwait(false);
        if (stored.Exists && stored.Record is null)
        {
            throw new InvalidOperationException("A saved record with that id can't be read (damaged, or written by a newer app); nothing was changed.");
        }
    }

    /// <summary>Every listed id that has a stored value, in index order; unreadable ones have a null record. Call under the lock.</summary>
    /// <returns>The ids and records.</returns>
    protected async Task<IReadOnlyList<(string Id, TRecord? Record)>> ReadAllAsync()
    {
        IndexRead index = await ReadIndexAsync().ConfigureAwait(false);
        if (index.Repaired)
        {
            await WriteIndexAsync(index.Ids).ConfigureAwait(false);
        }
        List<(string Id, TRecord? Record)> records = new List<(string Id, TRecord? Record)>();
        foreach (string id in index.Ids)
        {
            StoredRecord stored = await ReadRecordAsync(id).ConfigureAwait(false);
            if (stored.Exists)
            {
                records.Add((id, stored.Record));
            }
        }
        return records;
    }

    private string IndexKey => _prefix + "s";

    private string BackupIndexKey => _prefix + "s.backup";

    private string DamagedIndexKey => _prefix + "s.damaged";

    private string RecordKey(string id) => _prefix + "." + id;

    private async Task WriteIndexAsync(IEnumerable<string> ids)
    {
        string json = JsonSerializer.Serialize(ids.ToList());
        // The backup first: a stop between the two leaves the backup current and the primary one step behind.
        await Store.SetAsync(BackupIndexKey, json).ConfigureAwait(false);
        await Store.SetAsync(IndexKey, json).ConfigureAwait(false);
    }

    private async Task<IndexRead> ReadIndexAsync()
    {
        string? primary = await Store.GetAsync(IndexKey).ConfigureAwait(false);
        string? backup = await Store.GetAsync(BackupIndexKey).ConfigureAwait(false);
        if (primary is null && backup is null)
        {
            return new IndexRead(new List<string>(), false);
        }
        List<string>? read = Parse(primary);
        if (read is not null)
        {
            return new IndexRead(read, false);
        }
        read = Parse(backup);
        if (read is not null)
        {
            return new IndexRead(read, true);
        }
        // Both copies damaged: keep the damaged text, so nothing in it is lost, and every id in it still backed by a
        // record, in the order they appeared.
        string damaged = (primary ?? string.Empty) + "\n" + (backup ?? string.Empty);
        if (!string.Equals(await Store.GetAsync(DamagedIndexKey).ConfigureAwait(false), damaged, StringComparison.Ordinal))
        {
            await Store.SetAsync(DamagedIndexKey, damaged).ConfigureAwait(false);
        }
        List<string> recovered = new List<string>();
        foreach (string id in PendingPairingIds.Within(primary).Concat(PendingPairingIds.Within(backup)).Distinct(StringComparer.Ordinal))
        {
            if (await Store.GetAsync(RecordKey(id)).ConfigureAwait(false) is not null)
            {
                recovered.Add(id);
            }
        }
        return new IndexRead(recovered, true);
    }

    // A readable index is a JSON array of strings. Anything else, null included, is unreadable.
    private static List<string>? Parse(string? json)
    {
        if (json is null)
        {
            return null;
        }
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array || document.RootElement.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String))
            {
                return null;
            }
            return document.RootElement.EnumerateArray().Select(item => item.GetString()!).Where(PendingPairingIds.IsValid).Distinct(StringComparer.Ordinal).ToList();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>What is stored under an id: whether anything is, and the record when it can be read.</summary>
    /// <param name="Exists">Whether a value is stored.</param>
    /// <param name="Record">The record, or null when it can't be read.</param>
    protected sealed record StoredRecord(bool Exists, TRecord? Record);

    private sealed record IndexRead(List<string> Ids, bool Repaired);
}

/// <summary>An <see cref="IPendingJoinStore"/> in the profile vault's secure store, under <c>bam.accounts.&lt;level&gt;.pairing.join</c>.</summary>
public sealed class PendingJoinStore : PendingPairingStore<PendingJoinRecord>, IPendingJoinStore
{
    /// <summary>Makes the store.</summary>
    /// <param name="store">The secure store the profile vault uses.</param>
    /// <param name="level">The level this build runs at.</param>
    public PendingJoinStore(ISecureValueStore store, ProcessModes level) : base(store, level, "join")
    {
    }

    /// <inheritdoc />
    public Task SaveAsync(PendingJoinRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        string id = PendingPairingIds.Checked(record.Id);
        return LockedAsync(async () =>
        {
            await RefuseUnreadableAsync(id).ConfigureAwait(false);
            await ListIdAsync(id).ConfigureAwait(false);
            await WriteRecordAsync(id, record with { Version = CurrentVersion }).ConfigureAwait(false);
            return true;
        });
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<PendingJoinRecord>> ListAsync() => LockedAsync(async () =>
    {
        IReadOnlyList<(string Id, PendingJoinRecord? Record)> all = await ReadAllAsync().ConfigureAwait(false);
        IReadOnlyList<PendingJoinRecord> records = all.Where(entry => entry.Record is not null && entry.Record.Id == entry.Id)
            .Select(entry => entry.Record!).OrderBy(record => record.CreatedUtc).ToList();
        return records;
    });

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> ListUnreadableAsync() => LockedAsync(async () =>
    {
        IReadOnlyList<string> ids = (await ReadAllAsync().ConfigureAwait(false)).Where(entry => entry.Record is null || entry.Record.Id != entry.Id).Select(entry => entry.Id).ToList();
        return ids;
    });

    /// <inheritdoc />
    public Task<bool> RemoveAsync(string id)
    {
        string checkedId = PendingPairingIds.Checked(id);
        return LockedAsync(async () =>
        {
            // The record, then the index entry.
            bool removed = await RemoveRecordAsync(checkedId).ConfigureAwait(false);
            await UnlistIdAsync(checkedId).ConfigureAwait(false);
            return removed;
        });
    }
}

/// <summary>
/// An <see cref="IPendingAddStore"/>: the record in the profile vault's secure store, under
/// <c>bam.accounts.&lt;level&gt;.pairing.add</c>, and the signed chain in the app file store, as the vault keeps a profile's
/// chain. The record names its chain by length and head hash, and a file that isn't that chain is never returned. Each
/// chain file is named for its record and its chain, so replacing an add never overwrites the chain the old record names.
/// </summary>
public sealed class PendingAddStore : PendingPairingStore<PendingAddRecord>, IPendingAddStore
{
    private readonly IAppFileStore _files;

    /// <summary>Makes the store.</summary>
    /// <param name="store">The secure store the profile vault uses.</param>
    /// <param name="files">The app file store the profile vault uses.</param>
    /// <param name="level">The level this build runs at.</param>
    public PendingAddStore(ISecureValueStore store, IAppFileStore files, ProcessModes level) : base(store, level, "add")
    {
        ArgumentNullException.ThrowIfNull(files);
        _files = files;
    }

    /// <inheritdoc />
    public Task SaveAsync(PendingAddRecord record, AccountKeyChain chain)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(chain);
        if (chain.NextSeq == 0)
        {
            throw new ArgumentException("The chain is empty.", nameof(chain));
        }
        string id = PendingPairingIds.Checked(record.Id);
        PendingAddRecord anchored = record with { Version = CurrentVersion, ChainLength = chain.NextSeq, ChainHead = chain.NextPrev };
        string chainName = ChainName(id, anchored.ChainLength, anchored.ChainHead);
        byte[] file = JsonSerializer.SerializeToUtf8Bytes(chain.Envelopes.Select(Convert.ToBase64String).ToList());
        return LockedAsync(async () =>
        {
            await RefuseUnreadableAsync(id).ConfigureAwait(false);
            StoredRecord before = await ReadRecordAsync(id).ConfigureAwait(false);
            string? previousName = before.Record is null ? null : ChainName(id, before.Record.ChainLength, before.Record.ChainHead);
            // The index, then the new chain's file, then the record, then the old file. Until the record is written it
            // names the old chain's file, which is untouched.
            await ListIdAsync(id).ConfigureAwait(false);
            await _files.WriteAsync(chainName, file).ConfigureAwait(false);
            try
            {
                await WriteRecordAsync(id, anchored).ConfigureAwait(false);
            }
            catch
            {
                // Nothing names the new file: drop it, and keep the old record's chain.
                if (!string.Equals(previousName, chainName, StringComparison.Ordinal))
                {
                    await DeleteQuietlyAsync(chainName).ConfigureAwait(false);
                }
                throw;
            }
            await RemoveChainFilesAsync(id, chainName).ConfigureAwait(false);
            return true;
        });
    }

    /// <inheritdoc />
    public Task UpdateAsync(PendingAddRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        string id = PendingPairingIds.Checked(record.Id);
        return LockedAsync(async () =>
        {
            StoredRecord stored = await ReadRecordAsync(id).ConfigureAwait(false);
            if (!stored.Exists)
            {
                throw new InvalidOperationException("No add is saved with that id; save it with its chain first.");
            }
            if (stored.Record is null)
            {
                throw new InvalidOperationException("The saved add with that id can't be read (damaged, or written by a newer app); nothing was changed.");
            }
            // The chain stays as saved, and so do the fields that name it, the account it is for and when it was made.
            PendingAddRecord kept = record with
            {
                Version = CurrentVersion,
                AccountId = stored.Record.AccountId,
                ChainLength = stored.Record.ChainLength,
                ChainHead = stored.Record.ChainHead,
                CreatedUtc = stored.Record.CreatedUtc
            };
            await ListIdAsync(id).ConfigureAwait(false);
            await WriteRecordAsync(id, kept).ConfigureAwait(false);
            return true;
        });
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<PendingAdd>> ListAsync() => LockedAsync(async () =>
    {
        List<PendingAdd> adds = new List<PendingAdd>();
        foreach ((string id, PendingAddRecord? record) in await ReadAllAsync().ConfigureAwait(false))
        {
            if (record is null || record.Id != id)
            {
                continue;
            }
            adds.Add(new PendingAdd(record, await ReadChainAsync(id, record).ConfigureAwait(false)));
        }
        await SweepChainFilesAsync().ConfigureAwait(false);
        IReadOnlyList<PendingAdd> ordered = adds.OrderBy(add => add.Record.CreatedUtc).ToList();
        return ordered;
    });

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> ListUnreadableAsync() => LockedAsync(async () =>
    {
        IReadOnlyList<string> ids = (await ReadAllAsync().ConfigureAwait(false)).Where(entry => entry.Record is null || entry.Record.Id != entry.Id).Select(entry => entry.Id).ToList();
        return ids;
    });

    /// <inheritdoc />
    public Task<bool> RemoveAsync(string id)
    {
        string checkedId = PendingPairingIds.Checked(id);
        return LockedAsync(async () =>
        {
            // The record, then its chain files, then the index entry: a stop leaves files no record names, which the next
            // list clears, or a listed id with nothing behind it, which lists as nothing.
            bool removed = await RemoveRecordAsync(checkedId).ConfigureAwait(false);
            await RemoveChainFilesAsync(checkedId, null).ConfigureAwait(false);
            await UnlistIdAsync(checkedId).ConfigureAwait(false);
            return removed;
        });
    }

    private string LevelPrefix => "pairing-add-" + Level.ToString().ToLowerInvariant() + "-";

    private string ChainPrefix(string id) => LevelPrefix + id + "-";

    // Clears chain files nothing names: ones whose id has no record (left when the app stopped between writing a chain
    // file and its record) and old chains of a readable record. Files of a record that can't be read are kept.
    private async Task SweepChainFilesAsync()
    {
        IReadOnlyList<string> names;
        try
        {
            names = await _files.ListAsync(LevelPrefix).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }
        foreach (string id in names.Where(name => name.Length > LevelPrefix.Length + 32).Select(name => name.Substring(LevelPrefix.Length, 32))
            .Where(PendingPairingIds.IsValid).Distinct(StringComparer.Ordinal).ToList())
        {
            StoredRecord stored = await ReadRecordAsync(id).ConfigureAwait(false);
            if (!stored.Exists)
            {
                await RemoveChainFilesAsync(id, null).ConfigureAwait(false);
            }
            else if (stored.Record is not null)
            {
                await RemoveChainFilesAsync(id, ChainName(id, stored.Record.ChainLength, stored.Record.ChainHead)).ConfigureAwait(false);
            }
        }
    }

    // Named for the record and its chain: the length and the first 16 hex characters of the head's SHA-256.
    private string ChainName(string id, long length, string head)
        => AppFileName.Checked(ChainPrefix(id) + length + "-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(head ?? string.Empty)))[..16] + ".chain");

    private async Task RemoveChainFilesAsync(string id, string? keep)
    {
        IReadOnlyList<string> names;
        try
        {
            names = await _files.ListAsync(ChainPrefix(id)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }
        foreach (string name in names.Where(name => !string.Equals(name, keep, StringComparison.Ordinal)))
        {
            await DeleteQuietlyAsync(name).ConfigureAwait(false);
        }
    }

    private async Task DeleteQuietlyAsync(string name)
    {
        try
        {
            await _files.DeleteAsync(name).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left for the next list to clear.
        }
    }

    private async Task<AccountKeyChain?> ReadChainAsync(string id, PendingAddRecord record)
    {
        if (record.ChainLength <= 0 || string.IsNullOrEmpty(record.ChainHead))
        {
            return null;
        }
        byte[]? file = await _files.ReadAsync(ChainName(id, record.ChainLength, record.ChainHead)).ConfigureAwait(false);
        if (file is null)
        {
            return null;
        }
        try
        {
            List<string>? envelopes = JsonSerializer.Deserialize<List<string>>(file);
            if (envelopes is null || envelopes.Count == 0 || envelopes.Any(envelope => envelope is null))
            {
                return null;
            }
            AccountKeyChain chain = new AccountKeyChain(envelopes.Select(Convert.FromBase64String).ToList());
            // Only the chain the record names: a replaced or rolled-back file is not this add's chain.
            return chain.NextSeq == record.ChainLength && string.Equals(chain.NextPrev, record.ChainHead, StringComparison.Ordinal) ? chain : null;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException)
        {
            return null;
        }
    }
}
