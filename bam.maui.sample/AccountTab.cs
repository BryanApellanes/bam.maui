using Bam.Encryption.DeviceKeys;
using Bam.Maui.Accounts;

namespace Bam.Maui.Sample;

/// <summary>One saved profile as the Account tab shows it.</summary>
/// <param name="AccountId">The account id.</param>
/// <param name="Title">The heading.</param>
/// <param name="Detail">What the profile holds, or what's wrong with it.</param>
/// <param name="CanDelete">Whether the tab offers to delete it. A profile whose history file can be fetched again isn't offered.</param>
public sealed record AccountRow(string AccountId, string Title, string Detail, bool CanDelete);

/// <summary>
/// The sample's Account tab (bam.maui#119), without the UI: it lists the profiles saved on this device, creates one,
/// and deletes one, each through <see cref="IProfileVault"/> and <see cref="IAccountKeyService"/>. It holds no UI so
/// the tests drive it over in-memory stores; <see cref="AccountPage"/> shows it.
/// </summary>
/// <remarks>
/// One operation runs at a time; a second one started while another runs returns at once and changes nothing. A
/// profile whose history file is lost or damaged (<see cref="ProfileLoad.ChainNeeded"/>) is shown but never saved
/// here: only <see cref="ProfileVault.SaveRecoveredAsync"/> may save it, once fetching the history is built.
/// </remarks>
public sealed class AccountTab
{
    /// <summary>The reason the device shows when it asks to use its key while creating a profile.</summary>
    public const string CreatePrompt = "Create your account profile";

    private readonly IProfileVault _vault;
    private readonly IAccountKeyService? _service;
    private readonly IDeviceKeyStore? _keys;
    private readonly DeviceKind _kind;
    private int _busy;

    /// <summary>Creates the tab.</summary>
    /// <param name="vault">Where profiles are saved.</param>
    /// <param name="service">Creates profiles, or null when the device has no key store.</param>
    /// <param name="keys">The device key store, or null when there's none.</param>
    /// <param name="kind">What kind of device this is, for its label.</param>
    public AccountTab(IProfileVault vault, IAccountKeyService? service, IDeviceKeyStore? keys, DeviceKind kind)
    {
        _vault = vault ?? throw new ArgumentNullException(nameof(vault));
        _service = service;
        _keys = keys;
        _kind = kind;
    }

    /// <summary>The saved profiles, as of the last refresh.</summary>
    public IReadOnlyList<AccountRow> Rows { get; private set; } = Array.Empty<AccountRow>();

    /// <summary>What happened last.</summary>
    public string Status { get; private set; } = string.Empty;

    /// <summary>The warning to show after a profile is created without a second device or key, or null.</summary>
    public string? Warning { get; private set; }

    /// <summary>Whether this device can create a profile.</summary>
    public bool CanCreate => _service is not null && _keys is not null;

    /// <summary>Whether an operation is running.</summary>
    public bool IsBusy => Volatile.Read(ref _busy) == 1;

    /// <summary>Reads the saved profiles again.</summary>
    /// <returns>Whether it ran; false when another operation was running.</returns>
    public Task<bool> RefreshAsync() => RunAsync(async () =>
    {
        Status = await ReadRowsAsync().ConfigureAwait(false);
    });

    /// <summary>Creates a profile on this device and saves it.</summary>
    /// <param name="cancellationToken">Cancels creating the keys.</param>
    /// <returns>Whether it ran; false when another operation was running.</returns>
    public Task<bool> CreateAsync(CancellationToken cancellationToken = default) => RunAsync(async () =>
    {
        Warning = null;
        if (_service is null || _keys is null)
        {
            Status = "This device has no key store, so it can't hold a profile.";
            return;
        }
        AccountCreation creation = await _service.CreateAsync(_kind, CreatePrompt, cancellationToken).ConfigureAwait(false);
        string outcome = creation switch
        {
            AccountCreation.Created created => await SaveCreatedAsync(created.Profile).ConfigureAwait(false),
            AccountCreation.Unsupported unsupported => unsupported.Reason,
            AccountCreation.DeviceKeyFailed { Error.Category: DeviceKeyErrorCategory.Cancelled } => "Cancelled. Nothing was created.",
            AccountCreation.DeviceKeyFailed failed => "The device's key store didn't create the keys: " + failed.Error.Message,
            AccountCreation.Refused refused => "The new profile didn't check out, so nothing was kept: " + refused.Refusal.Message,
            _ => "Nothing was created."
        };
        string list = await ReadRowsAsync().ConfigureAwait(false);
        Status = list.Length == 0 ? outcome : outcome + " " + list;
    });

    /// <summary>
    /// Deletes a profile from this device: its record, then its keys when the record named them. The account itself is
    /// unchanged elsewhere; telling its other devices and server comes later.
    /// </summary>
    /// <param name="accountId">The account id.</param>
    /// <returns>Whether it ran; false when another operation was running.</returns>
    public Task<bool> DeleteAsync(string accountId) => RunAsync(async () =>
    {
        ArgumentException.ThrowIfNullOrEmpty(accountId);
        AccountRow? row = Rows.FirstOrDefault(candidate => candidate.AccountId == accountId);
        if (row is null || !row.CanDelete)
        {
            Status = "That profile can't be deleted here.";
            return;
        }
        // Read it again: the keys to delete come from the record as it is now, and a profile that became fetchable
        // again since the list was read isn't deleted.
        ProfileLoad load = await _vault.LoadAsync(accountId).ConfigureAwait(false);
        if (load is ProfileLoad.ChainNeeded or ProfileLoad.SavedByNewerVersion or ProfileLoad.Unavailable)
        {
            Status = "That profile changed, so it wasn't deleted. " + await ReadRowsAsync().ConfigureAwait(false);
            return;
        }
        // The record goes first, so a failure part way leaves unused keys rather than a record naming deleted ones.
        await _vault.DeleteAsync(accountId).ConfigureAwait(false);
        bool keysLeft = false;
        if (load is ProfileLoad.Found found)
        {
            keysLeft = !await DeleteKeysAsync(found.Profile.DeviceKey, found.Profile.RequestKey).ConfigureAwait(false);
        }
        string list = await ReadRowsAsync().ConfigureAwait(false);
        Status = (keysLeft ? "Deleted, but the device kept one of its keys." : "Deleted.") + (list.Length == 0 ? string.Empty : " " + list);
    });

    /// <summary>Shortens an account id for display.</summary>
    /// <param name="accountId">The account id.</param>
    /// <returns>Its first 12 characters, with an ellipsis when it's longer.</returns>
    public static string Short(string accountId) => accountId.Length <= 12 ? accountId : accountId[..12] + "…";

    private async Task<bool> RunAsync(Func<Task> move)
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
        {
            return false;
        }
        try
        {
            await move().ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref _busy, 0);
        }
        return true;
    }

    private async Task<string> SaveCreatedAsync(AccountProfile profile)
    {
        try
        {
            await _vault.SaveAsync(profile).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // A save can fail after its record was written. Keep the keys unless the profile is really not there.
            ProfileLoad after = await LoadQuietlyAsync(profile.AccountId).ConfigureAwait(false);
            if (after is not ProfileLoad.NotFound)
            {
                return "The profile may not have saved completely. Check it below.";
            }
            await DeleteKeysAsync(profile.DeviceKey, profile.RequestKey).ConfigureAwait(false);
            return "The profile couldn't be saved, so nothing was kept. Try again.";
        }
        Warning = SecondAuthority.SkipWarning;
        return "Created.";
    }

    private async Task<ProfileLoad> LoadQuietlyAsync(string accountId)
    {
        try
        {
            return await _vault.LoadAsync(accountId).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            return new ProfileLoad.Unavailable(exception.Message);
        }
    }

    private async Task<bool> DeleteKeysAsync(params DeviceKeyId[] ids)
    {
        if (_keys is null)
        {
            return false;
        }
        bool all = true;
        foreach (DeviceKeyId id in ids)
        {
            try
            {
                DeviceKeyResult<bool> deleted = await _keys.DeleteAsync(id, CancellationToken.None).ConfigureAwait(false);
                all &= deleted.Succeeded;
            }
            catch (Exception)
            {
                all = false;
            }
        }
        return all;
    }

    // Reads every saved profile into Rows and returns what to add to the status about the list itself.
    private async Task<string> ReadRowsAsync()
    {
        ProfileList list;
        try
        {
            list = await _vault.ListAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            Rows = Array.Empty<AccountRow>();
            return "The saved profiles couldn't be read. Try again.";
        }
        List<AccountRow> rows = new List<AccountRow>();
        foreach (string accountId in list.AccountIds)
        {
            AccountRow? row = Describe(accountId, await LoadQuietlyAsync(accountId).ConfigureAwait(false));
            if (row is not null)
            {
                rows.Add(row);
            }
        }
        Rows = rows;
        return list.State switch
        {
            ProfileListState.Rebuilt => "The list of profiles was damaged and has been rebuilt.",
            ProfileListState.Incomplete => "Some profiles may be missing from the list. Try again.",
            _ => rows.Count == 0 ? "No profile on this device yet." : string.Empty
        };
    }

    // The row for one load, or null for a listed id with no record (a save in progress writes the index first).
    private static AccountRow? Describe(string accountId, ProfileLoad load)
    {
        string title = "Account " + Short(accountId);
        return load switch
        {
            ProfileLoad.Found found => new AccountRow(accountId, title,
                "This device: " + found.Profile.DeviceLabel + "\nLevel: " + found.Profile.Level + "\nHistory: " + Entries(found.Profile.Chain.Envelopes.Count)
                + "\nKey protection is as the device reports it; it isn't verified yet.", true),
            ProfileLoad.ChainNeeded => new AccountRow(accountId, title,
                "Its history file is missing or damaged. Keep it: the history can be fetched again from the account's other device or server once that's built.", false),
            ProfileLoad.KeysUnusable unusable => new AccountRow(accountId, title, "This device's keys for it no longer work: " + unusable.Reason, true),
            ProfileLoad.Unreadable unreadable => new AccountRow(accountId, title, "Damaged: " + unreadable.Reason, true),
            ProfileLoad.SavedByNewerVersion newer => new AccountRow(accountId, title, "Saved by a newer version of the app (format " + newer.Version + "). Update the app to use it.", false),
            ProfileLoad.Unavailable unavailable => new AccountRow(accountId, title, "Can't be read right now: " + unavailable.Reason, false),
            _ => null
        };
    }

    private static string Entries(int count) => count == 1 ? "1 entry" : count + " entries";
}
