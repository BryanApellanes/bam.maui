using System.Text.Json;
using Bam.Encryption.DeviceKeys;
using Bam.Protocol.Accounts;

namespace Bam.Maui.Accounts;

/// <summary>
/// An <see cref="IProfileVault"/> over an <see cref="ISecureValueStore"/>. Each profile is one JSON record under
/// <c>bam.accounts.&lt;level&gt;.profile.&lt;account id&gt;</c>, and the level's index of account ids is under
/// <c>bam.accounts.&lt;level&gt;.index</c>, so a dev build and a prod build on one device keep apart, as their keys do.
/// Loading verifies the chain with the level's <see cref="AccountKeyChainVerifier"/> and checks that it belongs to the
/// saved account, so a damaged or swapped record is <see cref="ProfileLoad.Unreadable"/>, not trusted.
/// </summary>
public sealed class ProfileVault : IProfileVault
{
    private const int CurrentVersion = 1;

    private readonly ISecureValueStore _store;
    private readonly AccountKeyChainVerifier _verifier;
    private readonly ProcessModes _level;
    private readonly string _prefix;
    private readonly SemaphoreSlim _indexLock = new SemaphoreSlim(1, 1);

    /// <summary>Creates the vault.</summary>
    /// <param name="store">Where records are kept.</param>
    /// <param name="verifier">Verifies loaded chains; its level must be <paramref name="level"/>. A verifier for another
    /// level refuses every saved chain, so each load is <see cref="ProfileLoad.Unreadable"/>.</param>
    /// <param name="level">The level this vault serves.</param>
    public ProfileVault(ISecureValueStore store, AccountKeyChainVerifier verifier, ProcessModes level)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _verifier = verifier ?? throw new ArgumentNullException(nameof(verifier));
        if (!Enum.IsDefined(level))
        {
            throw new ArgumentOutOfRangeException(nameof(level), "The level isn't dev, test or prod.");
        }
        _level = level;
        _prefix = "bam.accounts." + level.ToString().ToLowerInvariant() + ".";
    }

    /// <inheritdoc />
    public async Task SaveAsync(AccountProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (profile.Level != _level)
        {
            throw new ArgumentException("The profile is for another level.", nameof(profile));
        }
        CheckAccountId(profile.AccountId);
        ProfileRecord record = new ProfileRecord(CurrentVersion, profile.AccountId, profile.Level.ToString(), profile.DeviceLabel,
            new KeyIdRecord(profile.DeviceKey.Scope, profile.DeviceKey.Alias), new KeyIdRecord(profile.RequestKey.Scope, profile.RequestKey.Alias),
            profile.Chain.Envelopes.Select(envelope => (string?)Convert.ToBase64String(envelope)).ToList());
        await _indexLock.WaitAsync().ConfigureAwait(false);
        try
        {
            // The record first, then the index: an app stopped between the two has a record the index will list on
            // the next save, never an index entry with nothing behind it.
            await _store.SetAsync(ProfileKey(profile.AccountId), JsonSerializer.Serialize(record)).ConfigureAwait(false);
            List<string> index = await ReadIndexAsync().ConfigureAwait(false);
            if (!index.Contains(profile.AccountId, StringComparer.Ordinal))
            {
                index.Add(profile.AccountId);
                await _store.SetAsync(IndexKey, JsonSerializer.Serialize(index)).ConfigureAwait(false);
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
            return new ProfileLoad.Unreadable("The secure store failed: " + ex.GetType().Name + ".");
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
        catch (JsonException)
        {
            return new ProfileLoad.Unreadable("The saved profile isn't valid JSON.");
        }
        if (record is null || record.Version != CurrentVersion || record.DeviceKey is null || record.RequestKey is null || record.Envelopes is null
            || string.IsNullOrEmpty(record.DeviceLabel) || string.IsNullOrEmpty(record.DeviceKey.Scope) || string.IsNullOrEmpty(record.DeviceKey.Alias)
            || string.IsNullOrEmpty(record.RequestKey.Scope) || string.IsNullOrEmpty(record.RequestKey.Alias))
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
        AccountKeyChain chain = new AccountKeyChain(envelopes);
        if (_verifier.Verify(chain) is not AccountKeyVerification.Verified verified)
        {
            return new ProfileLoad.Unreadable("The saved chain doesn't verify.");
        }
        if (!string.Equals(verified.State.AccountId, accountId, StringComparison.Ordinal) || verified.State.Level != _level)
        {
            return new ProfileLoad.Unreadable("The saved chain belongs to another account or level.");
        }
        return new ProfileLoad.Found(new AccountProfile(accountId, _level, new DeviceKeyId(record.DeviceKey.Scope, record.DeviceKey.Alias),
            new DeviceKeyId(record.RequestKey.Scope, record.RequestKey.Alias), record.DeviceLabel, chain));
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> ListAsync()
    {
        await _indexLock.WaitAsync().ConfigureAwait(false);
        try
        {
            return await ReadIndexAsync().ConfigureAwait(false);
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
            // The index first, then the record: the mirror of SaveAsync's order.
            List<string> index = await ReadIndexAsync().ConfigureAwait(false);
            bool listed = index.Remove(accountId);
            if (listed)
            {
                await _store.SetAsync(IndexKey, JsonSerializer.Serialize(index)).ConfigureAwait(false);
            }
            bool removed = await _store.RemoveAsync(ProfileKey(accountId)).ConfigureAwait(false);
            return listed || removed;
        }
        finally
        {
            _indexLock.Release();
        }
    }

    private string IndexKey => _prefix + "index";

    private string ProfileKey(string accountId) => _prefix + "profile." + accountId;

    // A damaged index reads as empty rather than throwing; the records stay, and the next save rebuilds the entry.
    private async Task<List<string>> ReadIndexAsync()
    {
        string? json = await _store.GetAsync(IndexKey).ConfigureAwait(false);
        if (json is null)
        {
            return new List<string>();
        }
        try
        {
            List<string?>? ids = JsonSerializer.Deserialize<List<string?>>(json);
            return ids?.Where(IsAccountId).Select(id => id!).Distinct(StringComparer.Ordinal).ToList() ?? new List<string>();
        }
        catch (JsonException)
        {
            return new List<string>();
        }
    }

    // Account ids are fingerprints; anything else could reach into another key's name.
    private static bool IsAccountId(string? accountId)
        => !string.IsNullOrEmpty(accountId) && accountId.Length <= 128 && accountId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or ':');

    private static void CheckAccountId(string accountId)
    {
        if (!IsAccountId(accountId))
        {
            throw new ArgumentException("The account id isn't a fingerprint.", nameof(accountId));
        }
    }

    private sealed record KeyIdRecord(string Scope, string Alias);

    private sealed record ProfileRecord(int Version, string AccountId, string Level, string DeviceLabel, KeyIdRecord? DeviceKey, KeyIdRecord? RequestKey, List<string?>? Envelopes);
}
