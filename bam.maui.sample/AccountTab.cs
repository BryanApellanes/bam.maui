using Bam.Encryption.DeviceKeys;
using Bam.Maui.Accounts;

namespace Bam.Maui.Sample;

/// <summary>One saved profile as the Account tab shows it.</summary>
/// <param name="AccountId">The account id.</param>
/// <param name="Title">The heading.</param>
/// <param name="Detail">What the profile holds, or what's wrong with it.</param>
/// <param name="CanDelete">Whether the tab offers to delete it. A profile that can still be recovered isn't offered.</param>
/// <param name="AtRisk">Whether this device is the profile's only device, so losing it loses the profile.</param>
public sealed record AccountRow(string AccountId, string Title, string Detail, bool CanDelete, bool AtRisk = false);

/// <summary>
/// The sample's Account tab (bam.maui#119), without the UI: it lists the profiles saved on this device, creates one,
/// and deletes one, each through <see cref="IProfileVault"/> and <see cref="IAccountKeyService"/>. It holds no UI so
/// the tests drive it over in-memory stores; <see cref="AccountPage"/> shows it.
/// </summary>
/// <remarks>
/// <para>One operation runs at a time; a second one started while another runs returns at once and changes nothing.
/// <see cref="Changed"/> is raised when an operation ends, so a page opened meanwhile can show the result.</para>
/// <para>A profile that can still be recovered isn't offered for delete and is never saved here: one whose history file is
/// lost or damaged (<see cref="ProfileLoad.ChainNeeded"/>, which only <see cref="ProfileVault.SaveRecoveredAsync"/> may
/// save), and one whose keys stopped working (<see cref="ProfileLoad.KeysUnusable"/>, whose chain is where recovery
/// starts).</para>
/// </remarks>
public sealed class AccountTab
{
    /// <summary>The reason the device shows when it asks to use its key while creating a profile.</summary>
    public const string CreatePrompt = "Create your account profile";

    /// <summary>Added to the lockout warning while adding a device isn't built in the sample.</summary>
    public const string AddDeviceLater = "Adding a second device comes in a later version of this sample.";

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
        CreateUnavailableReason = service is null || keys is null ? NoKeyStore : null;
    }

    private const string NoKeyStore = "This device has no key store, so it can't hold a profile.";

    /// <summary>Raised when an operation ends, on the thread that ran it.</summary>
    public event EventHandler? Changed;

    /// <summary>The saved profiles, as of the last refresh.</summary>
    public IReadOnlyList<AccountRow> Rows { get; private set; } = Array.Empty<AccountRow>();

    /// <summary>What happened last.</summary>
    public string Status { get; private set; } = string.Empty;

    /// <summary>
    /// The lockout warning while a listed profile has this device as its only device, or null. It follows the profiles,
    /// so it's there after a restart and gone once the profile is deleted.
    /// </summary>
    public string? Warning => Rows.Any(row => row.AtRisk) ? SecondAuthority.SkipWarning + " " + AddDeviceLater : null;

    /// <summary>Why this device can't create a profile, or null when it can; known after the first refresh.</summary>
    public string? CreateUnavailableReason { get; private set; }

    /// <summary>Whether this device can create a profile, as far as is known.</summary>
    public bool CanCreate => CreateUnavailableReason is null;

    /// <summary>Whether an operation is running.</summary>
    public bool IsBusy => Volatile.Read(ref _busy) == 1;

    /// <summary>Reads the saved profiles again, and whether this device can create one.</summary>
    /// <returns>Whether it ran; false when another operation was running.</returns>
    public Task<bool> RefreshAsync() => RunAsync(async () =>
    {
        await CheckCanCreateAsync().ConfigureAwait(false);
        Status = await ReadRowsAsync().ConfigureAwait(false);
    });

    /// <summary>Creates a profile on this device and saves it.</summary>
    /// <param name="cancellationToken">Cancels creating the keys.</param>
    /// <returns>Whether it ran; false when another operation was running.</returns>
    public Task<bool> CreateAsync(CancellationToken cancellationToken = default) => RunAsync(async () =>
    {
        if (_service is null || _keys is null)
        {
            Status = NoKeyStore;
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
    /// Deletes a profile from this device: its record, then both keys it names. The account itself is unchanged
    /// elsewhere; telling its other devices and server comes later.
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
        // Read it again: the keys to delete come from the record as it is now, and a profile that became recoverable
        // since the list was read isn't deleted.
        ProfileLoad load = await LoadQuietlyAsync(accountId).ConfigureAwait(false);
        if (load is not (ProfileLoad.Found or ProfileLoad.Unreadable))
        {
            Status = "That profile changed, so it wasn't deleted. " + await ReadRowsAsync().ConfigureAwait(false);
            return;
        }
        DeviceKeyId[] keys = load is ProfileLoad.Found found ? new[] { found.Profile.DeviceKey, found.Profile.RequestKey } : Array.Empty<DeviceKeyId>();
        string outcome = await DeleteRecordAndKeysAsync(accountId, keys).ConfigureAwait(false);
        string list = await ReadRowsAsync().ConfigureAwait(false);
        Status = list.Length == 0 ? outcome : outcome + " " + list;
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
            Changed?.Invoke(this, EventArgs.Empty);
        }
        return true;
    }

    private async Task CheckCanCreateAsync()
    {
        if (_service is null || _keys is null)
        {
            return;
        }
        try
        {
            CreateUnavailableReason = AccountKeyService.Unsupported(await _keys.GetCapabilitiesAsync().ConfigureAwait(false));
        }
        catch (Exception)
        {
            // Unknown: leave create offered, and let CreateAsync report what the store says.
            CreateUnavailableReason = null;
        }
    }

    private async Task<string> SaveCreatedAsync(AccountProfile profile)
    {
        bool threw = false;
        try
        {
            await _vault.SaveAsync(profile).ConfigureAwait(false);
        }
        catch (Exception)
        {
            threw = true;
        }
        // Read it back: a secure store can drop a write and report success, and a save can throw after its record was
        // written. Only a profile that isn't there loses its keys.
        ProfileLoad after = await LoadQuietlyAsync(profile.AccountId).ConfigureAwait(false);
        if (after is ProfileLoad.Found)
        {
            return threw ? "Created, though the save reported a problem. Check the profile below." : "Created.";
        }
        if (after is not ProfileLoad.NotFound)
        {
            return "The profile may not have saved completely. Check it below.";
        }
        string outcome = await DeleteRecordAndKeysAsync(profile.AccountId, new[] { profile.DeviceKey, profile.RequestKey }).ConfigureAwait(false);
        return outcome.StartsWith("Deleted.", StringComparison.Ordinal)
            ? "The profile couldn't be saved, so nothing was kept. Try again."
            : "The profile couldn't be saved. " + outcome;
    }

    // Removes the record, then each key, so a stop part way leaves unused keys rather than a record naming deleted ones.
    // A record removal that fails after the record is gone still deletes the keys.
    private async Task<string> DeleteRecordAndKeysAsync(string accountId, DeviceKeyId[] keys)
    {
        try
        {
            await _vault.DeleteAsync(accountId).ConfigureAwait(false);
        }
        catch (Exception)
        {
            if (await LoadQuietlyAsync(accountId).ConfigureAwait(false) is not ProfileLoad.NotFound)
            {
                return "It couldn't be deleted. Try again.";
            }
        }
        if (keys.Length == 0)
        {
            return "Deleted. Its record was damaged, so its keys couldn't be found and may still be on this device.";
        }
        int left = 0;
        foreach (DeviceKeyId id in keys)
        {
            left += await DeleteKeyAsync(id).ConfigureAwait(false) ? 0 : 1;
        }
        return left == 0 ? "Deleted." : "Deleted, but the device kept " + (left == 1 ? "one of its keys." : "both of its keys.");
    }

    private async Task<bool> DeleteKeyAsync(DeviceKeyId id)
    {
        if (_keys is null)
        {
            return false;
        }
        try
        {
            DeviceKeyResult<bool> deleted = await _keys.DeleteAsync(id, CancellationToken.None).ConfigureAwait(false);
            if (deleted.Succeeded)
            {
                return true;
            }
            // A key already gone is deleted as far as this device is concerned.
            DeviceKeyResult<DeviceKeyInfo> still = await _keys.GetAsync(id, CancellationToken.None).ConfigureAwait(false);
            return still.Error?.Category == DeviceKeyErrorCategory.KeyNotFound;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private async Task<ProfileLoad> LoadQuietlyAsync(string accountId)
    {
        try
        {
            return await _vault.LoadAsync(accountId).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            // The type only: a message can carry a stored value.
            return new ProfileLoad.Unavailable(exception.GetType().Name);
        }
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
            // A chain of one entry is genesis alone: this device is the account's only device.
            ProfileLoad.Found found => new AccountRow(accountId, title,
                "This device: " + found.Profile.DeviceLabel + "\nLevel: " + found.Profile.Level + "\nHistory: " + Entries(found.Profile.Chain.Envelopes.Count)
                + "\nKey protection is as the device reports it; it isn't verified yet."
                + (found.Profile.Chain.Envelopes.Count == 1 ? "\nThis is the account's only device: deleting it here loses the account for good." : string.Empty),
                true, found.Profile.Chain.Envelopes.Count == 1),
            ProfileLoad.ChainNeeded => new AccountRow(accountId, title,
                "Its history file is missing or damaged. Keep it: the history can be fetched again from the account's other device or server once that's built.", false),
            ProfileLoad.KeysUnusable unusable => new AccountRow(accountId, title,
                "This device's keys for it no longer work (" + unusable.Reason + "). Keep it: its history is where recovering the account or re-adding this device starts, once that's built.", false),
            ProfileLoad.Unreadable unreadable => new AccountRow(accountId, title, "Damaged: " + unreadable.Reason, true),
            ProfileLoad.SavedByNewerVersion newer => new AccountRow(accountId, title, "Saved by a newer version of the app (format " + newer.Version + "). Update the app to use it.", false),
            ProfileLoad.Unavailable unavailable => new AccountRow(accountId, title, "Can't be read right now: " + unavailable.Reason, false),
            _ => null
        };
    }

    private static string Entries(int count) => count == 1 ? "1 entry" : count + " entries";
}
