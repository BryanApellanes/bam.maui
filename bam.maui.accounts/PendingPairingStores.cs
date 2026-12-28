using System.Security.Cryptography;
using System.Text.Json;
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

    /// <summary>Every unresolved join, oldest first. A record that can't be read is left out and left in place.</summary>
    /// <returns>The records.</returns>
    Task<IReadOnlyList<PendingJoinRecord>> ListAsync();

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
    /// <param name="record">The record; its id comes from <see cref="PendingPairingIds.New"/>.</param>
    /// <param name="chain">The chain this device signed with the new device on it.</param>
    /// <returns>A task.</returns>
    Task SaveAsync(PendingAddRecord record, AccountKeyChain chain);

    /// <summary>Saves the record alone, for a change to what was sent; the stored chain stays.</summary>
    /// <param name="record">The record.</param>
    /// <returns>A task.</returns>
    Task UpdateAsync(PendingAddRecord record);

    /// <summary>Every unresolved add, oldest first, each with its chain when the chain's file can be read.</summary>
    /// <returns>The adds.</returns>
    Task<IReadOnlyList<PendingAdd>> ListAsync();

    /// <summary>Removes one record and its chain.</summary>
    /// <param name="id">Its id.</param>
    /// <returns>Whether it was there.</returns>
    Task<bool> RemoveAsync(string id);
}

/// <summary>Ids for pending pairing records: 32 lowercase hex characters, safe as a file name.</summary>
public static class PendingPairingIds
{
    /// <summary>A new random id.</summary>
    /// <returns>The id.</returns>
    public static string New() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    /// <summary>Whether the text is an id this makes.</summary>
    /// <param name="id">The text.</param>
    /// <returns>Whether it is.</returns>
    public static bool IsValid(string? id) => id is { Length: 32 } && id.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');

    internal static string Checked(string id) => IsValid(id) ? id : throw new ArgumentException("The id isn't a pending pairing id.", nameof(id));
}

/// <summary>
/// The secure-store side shared by both stores: one small JSON record per id, and an index of ids. A record is written
/// before its id is listed and unlisted before it is removed, so a stop in between leaves a record nothing lists, which
/// a later save of that id or a removal clears, never an index entry with no record behind it that hides another.
/// </summary>
public abstract class PendingPairingStore<TRecord> where TRecord : class
{
    private readonly SemaphoreSlim _lock = new SemaphoreSlim(1, 1);
    private readonly string _prefix;

    /// <summary>Makes the store.</summary>
    /// <param name="store">The secure store the profile vault uses.</param>
    /// <param name="prefix">The key prefix, such as <c>bam.accounts.pairing.join</c>.</param>
    protected PendingPairingStore(ISecureValueStore store, string prefix)
    {
        ArgumentNullException.ThrowIfNull(store);
        Store = store;
        _prefix = prefix;
    }

    /// <summary>The secure store.</summary>
    protected ISecureValueStore Store { get; }

    /// <summary>Runs an action under the store's lock.</summary>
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

    /// <summary>Writes one record, then lists its id. Call under the lock.</summary>
    /// <param name="id">The id.</param>
    /// <param name="record">The record.</param>
    /// <returns>A task.</returns>
    protected async Task WriteAsync(string id, TRecord record)
    {
        await Store.SetAsync(RecordKey(id), JsonSerializer.Serialize(record)).ConfigureAwait(false);
        List<string> ids = await ReadIndexAsync().ConfigureAwait(false);
        if (!ids.Contains(id, StringComparer.Ordinal))
        {
            ids.Add(id);
            await Store.SetAsync(IndexKey, JsonSerializer.Serialize(ids)).ConfigureAwait(false);
        }
    }

    /// <summary>Whether a record with this id is saved. Call under the lock.</summary>
    /// <param name="id">The id.</param>
    /// <returns>Whether it is.</returns>
    protected async Task<bool> ExistsAsync(string id) => await Store.GetAsync(RecordKey(id)).ConfigureAwait(false) is not null;

    /// <summary>Every listed record that can be read, oldest first, with its id. Call under the lock.</summary>
    /// <returns>The records.</returns>
    protected async Task<IReadOnlyList<(string Id, TRecord Record)>> ReadAllAsync()
    {
        List<(string Id, TRecord Record)> records = new List<(string Id, TRecord Record)>();
        foreach (string id in await ReadIndexAsync().ConfigureAwait(false))
        {
            string? json = await Store.GetAsync(RecordKey(id)).ConfigureAwait(false);
            if (json is null)
            {
                continue;
            }
            TRecord? record;
            try
            {
                record = JsonSerializer.Deserialize<TRecord>(json);
            }
            catch (JsonException)
            {
                // Left in place: an unreadable record is never dropped by reading it.
                continue;
            }
            if (record is not null)
            {
                records.Add((id, record));
            }
        }
        return records;
    }

    /// <summary>Unlists the id, then removes its record. Call under the lock.</summary>
    /// <param name="id">The id.</param>
    /// <returns>Whether a record was there.</returns>
    protected async Task<bool> DeleteAsync(string id)
    {
        List<string> ids = await ReadIndexAsync().ConfigureAwait(false);
        if (ids.Remove(id))
        {
            await Store.SetAsync(IndexKey, JsonSerializer.Serialize(ids)).ConfigureAwait(false);
        }
        return await Store.RemoveAsync(RecordKey(id)).ConfigureAwait(false);
    }

    private string IndexKey => _prefix + "s";

    private string RecordKey(string id) => _prefix + "." + id;

    private async Task<List<string>> ReadIndexAsync()
    {
        string? json = await Store.GetAsync(IndexKey).ConfigureAwait(false);
        if (json is null)
        {
            return new List<string>();
        }
        try
        {
            return (JsonSerializer.Deserialize<List<string>>(json) ?? new List<string>()).Where(PendingPairingIds.IsValid).Distinct(StringComparer.Ordinal).ToList();
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("The pending pairing index can't be read; nothing was changed.");
        }
    }
}

/// <summary>An <see cref="IPendingJoinStore"/> in the profile vault's secure store, under <c>bam.accounts.pairing.join</c>.</summary>
public sealed class PendingJoinStore : PendingPairingStore<PendingJoinRecord>, IPendingJoinStore
{
    /// <summary>Makes the store.</summary>
    /// <param name="store">The secure store the profile vault uses.</param>
    public PendingJoinStore(ISecureValueStore store) : base(store, "bam.accounts.pairing.join")
    {
    }

    /// <inheritdoc />
    public Task SaveAsync(PendingJoinRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        string id = PendingPairingIds.Checked(record.Id);
        return LockedAsync(async () =>
        {
            await WriteAsync(id, record).ConfigureAwait(false);
            return true;
        });
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<PendingJoinRecord>> ListAsync() => LockedAsync(async () =>
    {
        IReadOnlyList<(string Id, PendingJoinRecord Record)> all = await ReadAllAsync().ConfigureAwait(false);
        IReadOnlyList<PendingJoinRecord> records = all.Where(entry => entry.Record.Id == entry.Id).Select(entry => entry.Record).OrderBy(record => record.CreatedUtc).ToList();
        return records;
    });

    /// <inheritdoc />
    public Task<bool> RemoveAsync(string id)
    {
        string checkedId = PendingPairingIds.Checked(id);
        return LockedAsync(() => DeleteAsync(checkedId));
    }
}

/// <summary>
/// An <see cref="IPendingAddStore"/>: the record in the profile vault's secure store, under <c>bam.accounts.pairing.add</c>,
/// and the signed chain in the app file store as <c>pairing-add-&lt;id&gt;.chain</c>, as the vault keeps a profile's chain.
/// The chain file is written before the record, so a record never names a chain that isn't there yet.
/// </summary>
public sealed class PendingAddStore : PendingPairingStore<PendingAddRecord>, IPendingAddStore
{
    private readonly IAppFileStore _files;

    /// <summary>Makes the store.</summary>
    /// <param name="store">The secure store the profile vault uses.</param>
    /// <param name="files">The app file store the profile vault uses.</param>
    public PendingAddStore(ISecureValueStore store, IAppFileStore files) : base(store, "bam.accounts.pairing.add")
    {
        ArgumentNullException.ThrowIfNull(files);
        _files = files;
    }

    /// <inheritdoc />
    public Task SaveAsync(PendingAddRecord record, AccountKeyChain chain)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(chain);
        string id = PendingPairingIds.Checked(record.Id);
        byte[] file = JsonSerializer.SerializeToUtf8Bytes(chain.Envelopes.Select(Convert.ToBase64String).ToList());
        return LockedAsync(async () =>
        {
            await _files.WriteAsync(ChainName(id), file).ConfigureAwait(false);
            await WriteAsync(id, record).ConfigureAwait(false);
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
            if (!await ExistsAsync(id).ConfigureAwait(false))
            {
                throw new InvalidOperationException("No add is saved with that id; save it with its chain first.");
            }
            await WriteAsync(id, record).ConfigureAwait(false);
            return true;
        });
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<PendingAdd>> ListAsync() => LockedAsync(async () =>
    {
        List<PendingAdd> adds = new List<PendingAdd>();
        foreach ((string id, PendingAddRecord record) in await ReadAllAsync().ConfigureAwait(false))
        {
            if (record.Id != id)
            {
                continue;
            }
            adds.Add(new PendingAdd(record, await ReadChainAsync(id).ConfigureAwait(false)));
        }
        IReadOnlyList<PendingAdd> ordered = adds.OrderBy(add => add.Record.CreatedUtc).ToList();
        return ordered;
    });

    /// <inheritdoc />
    public Task<bool> RemoveAsync(string id)
    {
        string checkedId = PendingPairingIds.Checked(id);
        return LockedAsync(async () =>
        {
            bool removed = await DeleteAsync(checkedId).ConfigureAwait(false);
            await _files.DeleteAsync(ChainName(checkedId)).ConfigureAwait(false);
            return removed;
        });
    }

    private static string ChainName(string id) => AppFileName.Checked("pairing-add-" + id + ".chain");

    private async Task<AccountKeyChain?> ReadChainAsync(string id)
    {
        byte[]? file = await _files.ReadAsync(ChainName(id)).ConfigureAwait(false);
        if (file is null)
        {
            return null;
        }
        try
        {
            List<string>? envelopes = JsonSerializer.Deserialize<List<string>>(file);
            if (envelopes is null || envelopes.Count == 0)
            {
                return null;
            }
            return new AccountKeyChain(envelopes.Select(Convert.FromBase64String).ToList());
        }
        catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException)
        {
            return null;
        }
    }
}
