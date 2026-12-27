using System.Collections.ObjectModel;
using System.Globalization;
using Bam.Logging;

namespace Bam.Maui.Passkeys;

/// <summary>
/// The passkey management screen: the signed-in account's passkeys, adding another (the system prompt creates it),
/// renaming one, removing one after asking, and signing out.  An account with no passkeys sees the empty state.  A
/// list that couldn't load is never shown as empty: the failure takes its place, with "try again".
/// <para>
/// Removing a passkey or signing out that ends the session calls <see cref="IPasskeyNavigator.SignedOutAsync"/> and
/// clears the screen.  A session that has already ended (<see cref="PasskeyErrorCategory.NotSignedIn"/>) offers
/// "sign in again".
/// </para>
/// <para>
/// The passkey that holds the account key (the key set) is tagged.  When the backend won't remove it until the key has
/// moved, the move panel opens: the person picks another passkey to hold the key and confirms with the one being removed
/// (<see cref="IPasskeyClient.HandOverKeySetAsync"/>), or removes it without moving the key.
/// </para>
/// <para>
/// For a lost device, "This device is lost" (on the account-key row and in the move panel) opens the recovery panel: the
/// person picks a passkey on this device to take over the key and confirms with it (<see cref="IPasskeyClient.RecoverKeySetAsync"/>).
/// The lost passkey stops signing in at once and the key moves after the backend's waiting period.  When no passkey holds
/// the key (<see cref="PasskeyList.KeySetRecoverable"/>) the screen offers the same recovery on its own.  A waiting recovery
/// shows a notice with its date and a Cancel, on every device the person is signed in on.
/// </para>
/// </summary>
public sealed class PasskeyManagementViewModel : PasskeyFlowViewModel
{
    private readonly IDeviceLinkClient? _links;

    private bool _loaded;
    private string _newPasskeyName = string.Empty;
    private PasskeyItem? _editing;
    private string _editName = string.Empty;
    private PasskeyItem? _pendingRemoval;
    private bool _signingOut;
    private PasskeyItem? _pendingHandover;
    private PasskeyItem? _selectedHeir;
    private bool _reloadOnBack;
    // The session was renewed by a recent sign-in, but the list couldn't be fetched afterwards, so its "You signed in with
    // this one" may be wrong (bam.maui#148).  Until a list loads, no removal is asked about or made from these rows.
    private bool _listStale;
    private string? _removeAfterLoad;
    private PasskeyPendingRecovery? _pendingRecovery;
    private bool _keySetRecoverable;
    private bool _keySetUnrecoverable;
    private bool _recoveryOpen;
    private PasskeyItem? _recoveryRemoves;

    /// <summary>Creates the view model.</summary>
    /// <param name="client">The passkey client.</param>
    /// <param name="configuration">The app's configuration.</param>
    /// <param name="navigator">The app's navigation.</param>
    /// <param name="logger">Where a failure in the app's navigation is logged, or null.</param>
    /// <param name="links">
    /// The device-link client, whose <see cref="IDeviceLinkClient.IsAvailable"/> hides the device-linking entry point
    /// when the server doesn't link devices; null to go by <see cref="PasskeyExperience.OfferDeviceLinking"/> alone.
    /// </param>
    public PasskeyManagementViewModel(IPasskeyClient client, PasskeyConfiguration configuration, IPasskeyNavigator navigator, ILogger? logger = null, IDeviceLinkClient? links = null)
        : base(client, configuration, navigator, logger)
    {
        _links = links;
        AddCommand = new PasskeyCommand(AddAsync, () => IsReady && _loaded);
        RefreshCommand = new PasskeyCommand(LoadAsync, () => State != PasskeyViewState.Working);
        SignOutCommand = new PasskeyCommand(SignOutAsync, () => State != PasskeyViewState.Working);
        ApproveDeviceCommand = new PasskeyCommand(() => NavigateAsync(() => Navigator.DeviceApprovalRequestedAsync()), () => OffersDeviceLinking && State != PasskeyViewState.Working);
        SaveNameCommand = new PasskeyCommand(SaveNameAsync, () => IsReady && _editing is not null);
        CancelEditCommand = new PasskeyCommand(CancelEditAsync, () => _editing is not null);
        ConfirmRemoveCommand = new PasskeyCommand(ConfirmRemoveAsync, () => IsReady && _pendingRemoval is not null && _pendingRemoval.CanRemove);
        KeepCommand = new PasskeyCommand(KeepAsync, () => _pendingRemoval is not null);
        MoveAccountKeyCommand = new PasskeyCommand(MoveAccountKeyAsync, () => IsReady && _pendingHandover is not null && _selectedHeir is not null);
        RemoveWithoutMovingCommand = new PasskeyCommand(RemoveWithoutMovingAsync, () => IsReady && _pendingHandover is not null);
        CancelHandoverCommand = new PasskeyCommand(CancelHandoverAsync, () => _pendingHandover is not null);
        LostDeviceCommand = new PasskeyCommand(LostDeviceAsync, () => IsReady && _pendingHandover is not null && _pendingRecovery is null);
        OpenRecoveryCommand = new PasskeyCommand(() => OpenRecoveryAsync(null), () => IsReady && _loaded && _keySetRecoverable && _pendingRecovery is null);
        StartRecoveryCommand = new PasskeyCommand(StartRecoveryAsync, () => IsReady && _recoveryOpen && _selectedHeir is not null);
        RemoveLostWithoutMovingCommand = new PasskeyCommand(RemoveLostWithoutMovingAsync, () => IsReady && _recoveryOpen && _recoveryRemoves is not null);
        CloseRecoveryCommand = new PasskeyCommand(CloseRecoveryAsync, () => _recoveryOpen);
        CancelRecoveryCommand = new PasskeyCommand(CancelRecoveryAsync, () => IsReady && _pendingRecovery is not null);
    }

    /// <inheritdoc />
    public override PasskeyFlow Flow => PasskeyFlow.Management;

    /// <summary>The heading.</summary>
    public string Title => Text.ManagementTitle;

    /// <summary>The line under the heading, with the app name.</summary>
    public string Intro => PasskeyText.WithName(Text.ManagementIntro, ApplicationName);

    /// <summary>The account's passkeys, oldest first, as the backend lists them.  Empty until the list has loaded.</summary>
    public ObservableCollection<PasskeyItem> Passkeys { get; } = new ObservableCollection<PasskeyItem>();

    /// <summary>Whether the list has loaded since the screen last appeared or changed.</summary>
    public bool IsLoaded
    {
        get => _loaded;
        private set
        {
            if (Set(ref _loaded, value))
            {
                RaiseShows();
            }
        }
    }

    /// <summary>Whether the list shows: loaded, with at least one passkey, and the screen waits for the user.</summary>
    public bool ShowsList => IsReady && IsLoaded && Passkeys.Count > 0;

    /// <summary>Whether the empty state shows: loaded, with no passkeys.</summary>
    public bool ShowsEmptyState => IsReady && IsLoaded && Passkeys.Count == 0;

    /// <summary>Whether adding a passkey is offered: the list has loaded and nothing else is open.</summary>
    public bool ShowsAdd => IsReady && IsLoaded && _editing is null && _pendingRemoval is null && _pendingHandover is null && !_recoveryOpen;

    /// <summary>The name to give the next passkey added, or blank for none.</summary>
    public string NewPasskeyName
    {
        get => _newPasskeyName;
        set => Set(ref _newPasskeyName, value ?? string.Empty);
    }

    /// <summary>The passkey being renamed, or null.</summary>
    public PasskeyItem? Editing
    {
        get => _editing;
        private set
        {
            if (Set(ref _editing, value))
            {
                RaiseShows();
                RaiseCommands();
            }
        }
    }

    /// <summary>Whether the rename panel shows.</summary>
    public bool ShowsEditor => IsReady && _editing is not null;

    /// <summary>The new name typed in the rename panel; blank clears the name.</summary>
    public string EditName
    {
        get => _editName;
        set => Set(ref _editName, value ?? string.Empty);
    }

    /// <summary>The passkey the removal confirmation asks about, or null.</summary>
    public PasskeyItem? PendingRemoval
    {
        get => _pendingRemoval;
        private set
        {
            if (Set(ref _pendingRemoval, value))
            {
                OnPropertyChanged(nameof(RemovalWarning));
                OnPropertyChanged(nameof(HasRemovalWarning));
                OnPropertyChanged(nameof(RemovalAccountKeyNote));
                OnPropertyChanged(nameof(HasRemovalAccountKeyNote));
                RaiseShows();
                RaiseCommands();
            }
        }
    }

    /// <summary>Whether the removal confirmation shows.</summary>
    public bool ShowsRemoval => IsReady && _pendingRemoval is not null;

    /// <summary>The removal confirmation's extra line for the passkey this session was opened with, or empty.</summary>
    public string RemovalWarning => _pendingRemoval is { IsCurrent: true } ? Text.RemoveCurrentMessage : string.Empty;

    /// <summary>Whether <see cref="RemovalWarning"/> has text.</summary>
    public bool HasRemovalWarning => RemovalWarning.Length > 0;

    /// <summary>The removal confirmation's extra line for the passkey that holds the account key, or empty.</summary>
    public string RemovalAccountKeyNote => _pendingRemoval is { IsAccountKey: true } ? Text.RemoveAccountKeyMessage : string.Empty;

    /// <summary>Whether <see cref="RemovalAccountKeyNote"/> has text.</summary>
    public bool HasRemovalAccountKeyNote => RemovalAccountKeyNote.Length > 0;

    /// <summary>
    /// The passkey whose account key the move panel asks about, or null.  The panel opens when the backend refuses to
    /// remove the passkey that holds the account key until the key has moved (bam.useraccounts#20).
    /// </summary>
    public PasskeyItem? PendingHandover
    {
        get => _pendingHandover;
        private set
        {
            if (Set(ref _pendingHandover, value))
            {
                OnPropertyChanged(nameof(HandoverWarning));
                OnPropertyChanged(nameof(HasHandoverWarning));
                RaiseShows();
                RaiseCommands();
            }
        }
    }

    /// <summary>Whether the move panel shows.</summary>
    public bool ShowsHandover => IsReady && _pendingHandover is not null;

    /// <summary>
    /// The move panel's extra line when its passkey is the one this session was opened with, or empty: moving the key and
    /// removing without moving both remove it, which signs the person out here.
    /// </summary>
    public string HandoverWarning => _pendingHandover is { IsCurrent: true } ? Text.RemoveCurrentMessage : string.Empty;

    /// <summary>Whether <see cref="HandoverWarning"/> has text.</summary>
    public bool HasHandoverWarning => HandoverWarning.Length > 0;

    /// <summary>The passkeys the account key can move to, in the move panel or the recovery panel: every listed one except the one being removed.</summary>
    public ObservableCollection<PasskeyItem> HeirChoices { get; } = new ObservableCollection<PasskeyItem>();

    /// <summary>
    /// The passkey the account key moves to.  It starts as the one this session signed in with when that one stays, or
    /// the only other passkey; otherwise it starts empty and Move is off until the person chooses.
    /// </summary>
    public PasskeyItem? SelectedHeir
    {
        get => _selectedHeir;
        set
        {
            if (Set(ref _selectedHeir, value))
            {
                MoveAccountKeyCommand?.RaiseCanExecuteChanged();
                StartRecoveryCommand?.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>Moves the account key to <see cref="SelectedHeir"/> and removes the passkey: the system prompt asks for the passkey being removed.</summary>
    public PasskeyCommand MoveAccountKeyCommand { get; }

    /// <summary>Removes the passkey without moving the account key: its key still counts as the account key until it is replaced.</summary>
    public PasskeyCommand RemoveWithoutMovingCommand { get; }

    /// <summary>Closes the move panel without removing anything.</summary>
    public PasskeyCommand CancelHandoverCommand { get; }

    /// <summary>From the move panel: the passkey's device is lost, so open the recovery panel for it instead.</summary>
    public PasskeyCommand LostDeviceCommand { get; }

    /// <summary>Opens the recovery panel when no passkey holds the account key (<see cref="ShowsRecoverable"/>).</summary>
    public PasskeyCommand OpenRecoveryCommand { get; }

    /// <summary>Starts the recovery to <see cref="SelectedHeir"/>: the system prompt asks for that passkey.</summary>
    public PasskeyCommand StartRecoveryCommand { get; }

    /// <summary>From the recovery panel: removes the lost passkey without moving the account key.</summary>
    public PasskeyCommand RemoveLostWithoutMovingCommand { get; }

    /// <summary>Closes the recovery panel without starting anything.</summary>
    public PasskeyCommand CloseRecoveryCommand { get; }

    /// <summary>Cancels the waiting recovery (<see cref="PendingRecovery"/>).</summary>
    public PasskeyCommand CancelRecoveryCommand { get; }

    /// <summary>The waiting lost-device recovery the backend reported, or null.</summary>
    public PasskeyPendingRecovery? PendingRecovery => _pendingRecovery;

    /// <summary>Whether the notice about a waiting recovery shows.</summary>
    public bool ShowsPendingRecovery => IsReady && IsLoaded && _pendingRecovery is not null;

    /// <summary>The notice about a waiting recovery: the passkey the key moves to and when, or empty.</summary>
    public string PendingRecoveryText
    {
        get
        {
            if (_pendingRecovery is not { } pending)
            {
                return string.Empty;
            }
            string heir = Passkeys.FirstOrDefault(item => string.Equals(item.CredentialId, pending.HeirCredentialId, StringComparison.Ordinal))?.Title ?? Text.UnlistedHeir;
            // {1} first: the date has no braces, and the passkey's name, which the person chose, is never scanned again.
            return PasskeyText.WithIsolatedName(Text.PendingRecoveryMessage.Replace("{1}", MomentText(pending.EffectiveUtc), StringComparison.Ordinal), heir);
        }
    }

    /// <summary>Whether the screen offers a recovery because no passkey holds the account key.</summary>
    public bool ShowsRecoverable => IsReady && IsLoaded && _keySetRecoverable && _pendingRecovery is null && !_recoveryOpen && _pendingHandover is null;

    /// <summary>
    /// Whether the screen says the account key can't be recovered here (<see cref="PasskeyList.KeySetUnrecoverable"/>).  A list
    /// that claims both is read as recoverable: offering the recovery costs nothing, and the server refuses it if it must.
    /// </summary>
    public bool ShowsUnrecoverable => IsReady && IsLoaded && _keySetUnrecoverable && !_keySetRecoverable && _pendingRecovery is null && !_recoveryOpen && _pendingHandover is null;

    /// <summary>Whether the recovery panel shows.</summary>
    public bool ShowsRecovery => IsReady && _recoveryOpen;

    /// <summary>The lost passkey the recovery panel takes out of sign-in, or null when no passkey holds the key.</summary>
    public PasskeyItem? RecoveryRemoves => _recoveryRemoves;

    /// <summary>Whether the recovery panel names a lost passkey (and so offers removing it without moving the key).</summary>
    public bool HasRecoveryRemoves => _recoveryRemoves is not null;

    /// <summary>
    /// The recovery panel's extra line when the lost passkey is the one this session was opened with, or empty: starting the
    /// recovery and removing it without moving the key both take it out of sign-in, which signs the person out here.
    /// </summary>
    public string RecoveryWarning => _recoveryOpen && _recoveryRemoves is { IsCurrent: true } ? Text.RemoveCurrentMessage : string.Empty;

    /// <summary>Whether <see cref="RecoveryWarning"/> has text.</summary>
    public bool HasRecoveryWarning => RecoveryWarning.Length > 0;

    /// <summary>Adds a passkey: the system prompt creates it, then the list loads again.</summary>
    public PasskeyCommand AddCommand { get; }

    /// <summary>Loads the list again.</summary>
    public PasskeyCommand RefreshCommand { get; }

    /// <summary>Ends the session.</summary>
    public PasskeyCommand SignOutCommand { get; }

    /// <summary>True when the screen offers "Link a device" (<see cref="PasskeyExperience.OfferDeviceLinking"/>).</summary>
    public bool OffersDeviceLinking => Configuration.Experience.OfferDeviceLinking && Configuration.Features.EnableManagement && (_links?.IsAvailable ?? true);

    /// <summary>Asks the app to show <see cref="ApproveDevicePage"/> (<see cref="IPasskeyNavigator.DeviceApprovalRequestedAsync"/>).</summary>
    public PasskeyCommand ApproveDeviceCommand { get; }

    /// <summary>Saves the rename panel's name.</summary>
    public PasskeyCommand SaveNameCommand { get; }

    /// <summary>Closes the rename panel without renaming.</summary>
    public PasskeyCommand CancelEditCommand { get; }

    /// <summary>Removes the passkey the confirmation asks about.</summary>
    public PasskeyCommand ConfirmRemoveCommand { get; }

    /// <summary>Closes the removal confirmation without removing.</summary>
    public PasskeyCommand KeepCommand { get; }

    /// <summary>
    /// Lists the passkeys.  Call it when the screen appears.  A list that couldn't load takes the place of the screen,
    /// with no Back (an empty list there would be a lie) and a "try again" that loads again.
    /// </summary>
    /// <returns>A task that completes when the list has loaded or failed.</returns>
    public Task LoadAsync()
    {
        return RunAsync(token => Client.GetPasskeyListAsync(token), ShowAsync, workingText: Text.Updating, replacesForm: true);
    }

    /// <summary>Whether the signed-out panel shows: the session has ended and the app's <see cref="IPasskeyNavigator.SignedOutAsync"/> is running.</summary>
    public bool ShowsSigningOut => _signingOut && HasSucceeded;

    /// <summary>Shown while the app's <see cref="IPasskeyNavigator.SignedOutAsync"/> runs.</summary>
    public string SignedOutTitle => Text.SignedOutTitle;

    /// <summary>The line under <see cref="SignedOutTitle"/>.</summary>
    public string SigningOutText => Text.SigningOut;

    /// <inheritdoc />
    protected override void OnStateChanged()
    {
        // A session found gone takes the account off the screen, so Back doesn't bring back a list nothing can act on.
        // It is keyed on the error, not on the plan's buttons: an app that doesn't sign in with passkeys gets "try again"
        // instead of "sign in again" for the same lost session.
        if (State == PasskeyViewState.Failed && LastError is { Category: PasskeyErrorCategory.NotSignedIn })
        {
            ClearAccount();
        }
        RaiseShows();
    }

    /// <inheritdoc />
    protected override void RaiseCommands()
    {
        base.RaiseCommands();
        AddCommand?.RaiseCanExecuteChanged();
        ApproveDeviceCommand?.RaiseCanExecuteChanged();
        // A link call elsewhere may have found the server doesn't link devices since this screen was built.
        OnPropertyChanged(nameof(OffersDeviceLinking));
        RefreshCommand?.RaiseCanExecuteChanged();
        SignOutCommand?.RaiseCanExecuteChanged();
        SaveNameCommand?.RaiseCanExecuteChanged();
        CancelEditCommand?.RaiseCanExecuteChanged();
        ConfirmRemoveCommand?.RaiseCanExecuteChanged();
        KeepCommand?.RaiseCanExecuteChanged();
        MoveAccountKeyCommand?.RaiseCanExecuteChanged();
        RemoveWithoutMovingCommand?.RaiseCanExecuteChanged();
        CancelHandoverCommand?.RaiseCanExecuteChanged();
        LostDeviceCommand?.RaiseCanExecuteChanged();
        OpenRecoveryCommand?.RaiseCanExecuteChanged();
        StartRecoveryCommand?.RaiseCanExecuteChanged();
        RemoveLostWithoutMovingCommand?.RaiseCanExecuteChanged();
        CloseRecoveryCommand?.RaiseCanExecuteChanged();
        CancelRecoveryCommand?.RaiseCanExecuteChanged();
        foreach (PasskeyItem item in Passkeys)
        {
            item.RenameCommand.RaiseCanExecuteChanged();
            item.RemoveCommand.RaiseCanExecuteChanged();
            item.LostCommand.RaiseCanExecuteChanged();
        }
    }

    private Task ShowAsync(PasskeyList list)
    {
        RestoreForm();
        FillPasskeys(list.Passkeys);
        Editing = null;
        PendingRemoval = null;
        CloseHandover();
        CloseRecovery();
        _pendingRecovery = list.PendingRecovery;
        _keySetRecoverable = list.KeySetRecoverable;
        _keySetUnrecoverable = list.KeySetUnrecoverable;
        OnPropertyChanged(nameof(PendingRecovery));
        OnPropertyChanged(nameof(PendingRecoveryText));
        _reloadOnBack = false;
        _listStale = false;
        IsLoaded = true;
        Reset();
        RaiseShows();
        string? removeAfterLoad = _removeAfterLoad;
        _removeAfterLoad = null;
        if (removeAfterLoad is not null && Find(removeAfterLoad) is { CanRemove: true } removing)
        {
            OpenRemoval(removing);
        }
        return Task.CompletedTask;
    }

    private void FillPasskeys(IReadOnlyList<PasskeyCredential> credentials)
    {
        Passkeys.Clear();
        bool canRemove = credentials.Count > 1;
        foreach (PasskeyCredential credential in credentials)
        {
            Passkeys.Add(new PasskeyItem(credential, Text, canRemove, BeginRename, BeginRemoval, BeginLost, () => IsReady, () => _pendingRecovery is null));
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// The confirmation renewed the session, perhaps with another passkey, so the list is fetched again and "You signed in
    /// with this one" moves with it before the refused call is made again (bam.maui#148), along with any waiting recovery.
    /// Open panels stay; they find passkeys by id.  A backend that doesn't take the removed passkey's id lets the person
    /// confirm with it, so for a removal:
    /// <list type="bullet">
    /// <item>if that passkey has just become this session's, the call isn't made again: the removal is asked again, with
    /// the warning that it signs the person out;</item>
    /// <item>if the list can't be fetched, there's no telling, so the call isn't made again either: the list's failure
    /// shows, and its "try again" loads the list.</item>
    /// </list>
    /// </remarks>
    protected override async Task<bool> RecentSignInConfirmedAsync(string? removingCredentialId, CancellationToken cancellationToken)
    {
        bool wasCurrent = removingCredentialId is not null && Find(removingCredentialId) is { IsCurrent: true };
        // Marked before the fetch, so a fetch that fails, is cancelled or throws leaves it set; only a loaded list clears it.
        _listStale = true;
        PasskeyResult<PasskeyList> list = await Client.GetPasskeyListAsync(cancellationToken);
        if (!list.Succeeded || list.Value is null)
        {
            Logger?.Warning("Passkey {0} screen: the list couldn't be fetched after a recent sign-in ({1}).", Flow.ToString(), list.Error?.Category.ToString() ?? "no list");
            if (removingCredentialId is null)
            {
                return true;
            }
            CloseHandover();
            CloseRecovery();
            PasskeyError error = list.Error ?? new PasskeyError(PasskeyErrorCategory.InvalidServerResponse, Configuration.Messages.For(PasskeyErrorCategory.InvalidServerResponse));
            if (!error.IsCancellation)
            {
                // A cancellation isn't kept as the failure that replaced the form; the screen is left ready instead.
                Fail(error, LoadAsync, true);
            }
            return false;
        }
        _listStale = false;
        string? asking = _pendingRemoval?.CredentialId;
        string? lost = _recoveryOpen ? _recoveryRemoves?.CredentialId : null;
        string? moving = _pendingHandover?.CredentialId;
        FillPasskeys(list.Value.Passkeys);
        if (moving is not null)
        {
            // An open move panel follows its row too, so its warning matches the refreshed session.
            // A gone row is handled by the gone check below, as the panel is only open during its own removal.
            if (Find(moving) is { } freshMoving)
            {
                PendingHandover = freshMoving;
                RefillHeirs(freshMoving);
            }
        }
        if (asking is not null)
        {
            // An open removal question follows its row, so its warning matches the refreshed session.
            PendingRemoval = Find(asking);
        }
        if (lost is not null)
        {
            // So does an open recovery panel's lost passkey; one that is gone closes the panel.
            if (Find(lost) is { } fresh)
            {
                _recoveryRemoves = fresh;
                RaiseRecoveryRemoves();
                RefillHeirs(fresh);
            }
            else
            {
                CloseRecovery();
            }
        }
        _pendingRecovery = list.Value.PendingRecovery;
        _keySetRecoverable = list.Value.KeySetRecoverable;
        _keySetUnrecoverable = list.Value.KeySetUnrecoverable;
        OnPropertyChanged(nameof(PendingRecovery));
        OnPropertyChanged(nameof(PendingRecoveryText));
        RaiseShows();
        if (removingCredentialId is not null && Find(removingCredentialId) is null)
        {
            // Gone from the refreshed list (changed elsewhere meanwhile): making the call again would only be refused.  Say so,
            // as the server's own "changed" refusals do, since a move or a recovery the person asked for didn't happen; Back
            // goes to the list, which is already the refreshed one.
            CloseHandover();
            CloseRecovery();
            PendingRemoval = null;
            _reloadOnBack = false;
            Refuse(new PasskeyError(PasskeyErrorCategory.InvalidOptions, Text.PasskeysChangedMessage));
            return false;
        }
        if (removingCredentialId is not null && !wasCurrent && Find(removingCredentialId) is { IsCurrent: true } removing)
        {
            OpenRemoval(removing);
            return false;
        }
        return true;
    }

    private PasskeyItem? Find(string credentialId)
    {
        return Passkeys.FirstOrDefault(passkey => string.Equals(passkey.CredentialId, credentialId, StringComparison.Ordinal));
    }

    /// <inheritdoc />
    /// <remarks>
    /// A backend refuses the confirmation with <c>LastPasskey</c> when the passkey being removed is the account's only one.
    /// The list is out of date then, as for the removal's own <c>LastPasskey</c>, so Back goes to a fresh list.
    /// </remarks>
    protected override PasskeyError RecentSignInFailed(PasskeyError error)
    {
        if (error.BackendCode != HttpPasskeyBackend.BackendCodes.LastPasskey)
        {
            return error;
        }
        _reloadOnBack = true;
        return new PasskeyError(error.Category, Text.LastPasskeyMessage, error.BackendCode);
    }

    private Task AddAsync()
    {
        string? name = string.IsNullOrWhiteSpace(NewPasskeyName) ? null : NewPasskeyName.Trim();
        return RunAsync(token => Client.AddPasskeyAsync(name, token), _ =>
        {
            NewPasskeyName = string.Empty;
            return LoadAsync();
        });
    }

    private Task SaveNameAsync()
    {
        PasskeyItem? item = _editing;
        if (item is null)
        {
            return Task.CompletedTask;
        }
        string? name = string.IsNullOrWhiteSpace(EditName) ? null : EditName.Trim();
        // The panel stays open until the rename works, so a refused name can be changed after Back.
        return RunAsync(async token => Typed(await Client.RenamePasskeyAsync(item.CredentialId, name, token)), _ => LoadAsync(), typedInput: true, workingText: Text.Updating);
    }

    private Task ConfirmRemoveAsync()
    {
        if (_listStale)
        {
            return ReloadStaleAsync();
        }
        PasskeyItem? item = _pendingRemoval;
        if (item is null)
        {
            return Task.CompletedTask;
        }
        PendingRemoval = null;
        return RunRemovalAsync(item.CredentialId, async token => Removal(await Client.DeletePasskeyAsync(item.CredentialId, PasskeyKeySetRemoval.Default, token)), removal =>
        {
            return removal.SignOut is null ? OpenHandoverAsync(item) : RemovedAsync(removal.SignOut);
        }, typedInput: true, workingText: Text.Updating);
    }

    private Task RemovedAsync(PasskeySignOut signOut)
    {
        return signOut.SignedOut ? SignedOutAsync(signOut) : LoadAsync();
    }

    // The backend asked for the account key to move first: a refusal that opens the move panel, not an error screen.
    private PasskeyResult<RemovalOutcome> Removal(PasskeyResult<PasskeySignOut> result)
    {
        if (result.Error is { BackendCode: HttpPasskeyBackend.BackendCodes.KeySetHandoverRequired })
        {
            return PasskeyResult<RemovalOutcome>.Success(new RemovalOutcome(null));
        }
        PasskeyResult<PasskeySignOut> worded = WithRemovalWording(result);
        return worded.Succeeded ? PasskeyResult<RemovalOutcome>.Success(new RemovalOutcome(worded.Value!)) : PasskeyResult<RemovalOutcome>.Failure(worded.Error!);
    }

    private Task OpenHandoverAsync(PasskeyItem item)
    {
        // The row as the list has it now, which a recent sign-in may have refreshed after the removal began.
        item = Find(item.CredentialId) ?? item;
        Editing = null;
        CloseRecovery();
        FillHeirs(item);
        PendingHandover = item;
        Reset();
        RaiseShows();
        return Task.CompletedTask;
    }

    // Every listed passkey except the one going.  This session's passkey when it stays, or the only other one; otherwise
    // the person chooses, and Move (or Recover) stays off until they do, rather than the key going to whichever passkey
    // happens to be listed first.
    private void FillHeirs(PasskeyItem? except)
    {
        HeirChoices.Clear();
        foreach (PasskeyItem passkey in Passkeys)
        {
            if (except is null || !string.Equals(passkey.CredentialId, except.CredentialId, StringComparison.Ordinal))
            {
                HeirChoices.Add(passkey);
            }
        }
        SelectedHeir = HeirChoices.FirstOrDefault(passkey => passkey.IsCurrent) ?? (HeirChoices.Count == 1 ? HeirChoices[0] : null);
    }

    // The heirs as the refreshed list has them, keeping the person's choice when it is still there.  A call already running
    // keeps the heir it was started with, so a choice that is gone is refused by the server (HeirGone), never moved to.
    private void RefillHeirs(PasskeyItem except)
    {
        string? chosen = _selectedHeir?.CredentialId;
        FillHeirs(except);
        if (chosen is not null && HeirChoices.FirstOrDefault(passkey => string.Equals(passkey.CredentialId, chosen, StringComparison.Ordinal)) is { } kept)
        {
            SelectedHeir = kept;
        }
    }

    private void BeginLost(PasskeyItem item)
    {
        OpenRecovery(item);
    }

    private Task LostDeviceAsync()
    {
        PasskeyItem? item = _pendingHandover;
        if (item is not null)
        {
            OpenRecovery(item);
        }
        return Task.CompletedTask;
    }

    private Task OpenRecoveryAsync(PasskeyItem? removes)
    {
        OpenRecovery(removes);
        return Task.CompletedTask;
    }

    private void OpenRecovery(PasskeyItem? removes)
    {
        // The row as the list has it now: the move panel can hold one from before a recent sign-in refreshed the list.
        removes = removes is null ? null : Find(removes.CredentialId) ?? removes;
        Editing = null;
        PendingRemoval = null;
        CloseHandover();
        FillHeirs(removes);
        _recoveryRemoves = removes;
        _recoveryOpen = true;
        RaiseRecoveryRemoves();
        Reset();
        RaiseShows();
        RaiseCommands();
    }

    // The heir is always named: the backend's default is this session's passkey, which may be the lost one.  The panel
    // stays open until the recovery starts, so a heir that is too new can be swapped after Back.
    private Task StartRecoveryAsync()
    {
        if (_listStale)
        {
            return ReloadStaleAsync();
        }
        PasskeyItem? heir = _selectedHeir;
        if (!_recoveryOpen || heir is null)
        {
            return Task.CompletedTask;
        }
        string? removes = _recoveryRemoves?.CredentialId;
        Func<CancellationToken, Task<PasskeyResult<PasskeyRecoveryStarted>>> recover = async token => WithRecoveryWording(await Client.RecoverKeySetAsync(heir.CredentialId, removes, token), removes is null);
        Func<PasskeyRecoveryStarted, Task> started = recovery => recovery.SignOut.SignedOut ? SignedOutAsync(recovery.SignOut) : LoadAsync();
        // The lost passkey stops signing in, so the confirmation doesn't accept it either.
        return removes is null ? RunAsync(recover, started, typedInput: true) : RunRemovalAsync(removes, recover, started, typedInput: true);
    }

    private Task RemoveLostWithoutMovingAsync()
    {
        if (_listStale)
        {
            return ReloadStaleAsync();
        }
        PasskeyItem? item = _recoveryRemoves;
        if (!_recoveryOpen || item is null)
        {
            return Task.CompletedTask;
        }
        return RunRemovalAsync(item.CredentialId, async token => WithKeepWording(await Client.DeletePasskeyAsync(item.CredentialId, PasskeyKeySetRemoval.KeepKeySet, token)), RemovedAsync, typedInput: true, workingText: Text.Updating);
    }

    private void RaiseRecoveryRemoves()
    {
        OnPropertyChanged(nameof(RecoveryRemoves));
        OnPropertyChanged(nameof(HasRecoveryRemoves));
        OnPropertyChanged(nameof(RecoveryWarning));
        OnPropertyChanged(nameof(HasRecoveryWarning));
    }

    private Task CloseRecoveryAsync()
    {
        CloseRecovery();
        return Task.CompletedTask;
    }

    private void CloseRecovery()
    {
        if (!_recoveryOpen && _recoveryRemoves is null)
        {
            return;
        }
        _recoveryOpen = false;
        _recoveryRemoves = null;
        SelectedHeir = null;
        HeirChoices.Clear();
        RaiseRecoveryRemoves();
        RaiseShows();
        RaiseCommands();
    }

    // Cancelling a recovery someone else started is the point of the notice, so it asks nothing first.  A recovery that
    // is already gone (it moved, or another device cancelled it) loads the list again on Back.
    private Task CancelRecoveryAsync()
    {
        PasskeyPendingRecovery? pending = _pendingRecovery;
        if (pending is null)
        {
            return Task.CompletedTask;
        }
        return RunAsync(async token =>
        {
            PasskeyResult<bool> cancelled = Typed(await Client.CancelKeySetRecoveryAsync(pending.RecoveryId, token));
            return cancelled.Error is { BackendCode: HttpPasskeyBackend.BackendCodes.NotFound } ? Reworded(cancelled, Text.PasskeysChangedMessage, true) : cancelled;
        }, _ => LoadAsync(), typedInput: true, workingText: Text.Updating);
    }

    // A refused recovery says why in the app's words.  A refused or too-new heir goes back to the panel to choose another;
    // a recovery that can't start because things changed (or can't start here at all) loads the list again on Back.  With no
    // lost passkey named, NoKeySet means the server has no record that a passkey held the key, so recovery can't take it over
    // (bam.protocol#85, S3): the person needs support, not a reload.
    private PasskeyResult<PasskeyRecoveryStarted> WithRecoveryWording(PasskeyResult<PasskeyRecoveryStarted> result, bool orphaned)
    {
        if (result.Error is not { BackendCode: not null } error)
        {
            return result;
        }
        switch (error.BackendCode)
        {
            case HttpPasskeyBackend.BackendCodes.InvalidHeir:
                return Reworded(result, Text.AccountKeyHeirRefusedMessage, false);
            case HttpPasskeyBackend.BackendCodes.HeirTooNew:
                return Reworded(result, error.EligibleUtc is DateTime eligible ? PasskeyText.WithName(Text.RecoveryHeirTooNewMessage, MomentText(eligible)) : Text.RecoveryHeirTooNewLaterMessage, false);
            case HttpPasskeyBackend.BackendCodes.RecoveryPending:
                return Reworded(result, Text.RecoveryPendingMessage, true);
            case HttpPasskeyBackend.BackendCodes.RotationUnavailable:
                return Reworded(result, Text.RecoveryUnavailableMessage, true);
            case HttpPasskeyBackend.BackendCodes.LastCredential:
            case HttpPasskeyBackend.BackendCodes.LastPasskey:
                return Reworded(result, Text.LastPasskeyMessage, true);
            case HttpPasskeyBackend.BackendCodes.NoKeySet when orphaned:
                return Reworded(result, Text.KeySetUnrecoverableMessage, true);
            case HttpPasskeyBackend.BackendCodes.NotFound:
            case HttpPasskeyBackend.BackendCodes.NotKeySet:
            case HttpPasskeyBackend.BackendCodes.RemovesRequired:
            case HttpPasskeyBackend.BackendCodes.NoKeySet:
            case HttpPasskeyBackend.BackendCodes.KeySetChanged:
            case HttpPasskeyBackend.BackendCodes.HeirGone:
                return Reworded(result, Text.PasskeysChangedMessage, true);
        }
        return result;
    }

    // The same failure in the app's words; reloadOnBack when it showed the list is out of date.
    private PasskeyResult<TValue> Reworded<TValue>(PasskeyResult<TValue> result, string message, bool reloadOnBack)
    {
        PasskeyError error = result.Error!;
        if (reloadOnBack)
        {
            _reloadOnBack = true;
        }
        return PasskeyResult<TValue>.Failure(new PasskeyError(error.Category, message, error.BackendCode, error.EligibleUtc));
    }

    private static string MomentText(DateTime utc)
    {
        DateTime asUtc = utc.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(utc, DateTimeKind.Utc) : utc;
        return asUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
    }

    // The heir is always named, even when it is this session's passkey: the backend's default would be the passkey being
    // removed when this session signed in with it.  The panel stays open until the move works, so Back returns to it.
    private Task MoveAccountKeyAsync()
    {
        if (_listStale)
        {
            return ReloadStaleAsync();
        }
        PasskeyItem? item = _pendingHandover;
        PasskeyItem? heir = _selectedHeir;
        if (item is null || heir is null)
        {
            return Task.CompletedTask;
        }
        return RunRemovalAsync(item.CredentialId, async token => WithHandoverWording(await Client.HandOverKeySetAsync(item.CredentialId, heir.CredentialId, token)), RemovedAsync, typedInput: true);
    }

    private Task RemoveWithoutMovingAsync()
    {
        if (_listStale)
        {
            return ReloadStaleAsync();
        }
        PasskeyItem? item = _pendingHandover;
        if (item is null)
        {
            return Task.CompletedTask;
        }
        return RunRemovalAsync(item.CredentialId, async token => WithKeepWording(await Client.DeletePasskeyAsync(item.CredentialId, PasskeyKeySetRemoval.KeepKeySet, token)), RemovedAsync, typedInput: true, workingText: Text.Updating);
    }

    // The panel opened because this passkey could be removed once the key moved, so a refusal now means the list changed
    // after it opened (a passkey removed elsewhere, or this one): Back goes to a fresh list, as for a refused move.
    private PasskeyResult<PasskeySignOut> WithKeepWording(PasskeyResult<PasskeySignOut> result)
    {
        if (result.Error is { BackendCode: HttpPasskeyBackend.BackendCodes.LastPasskey or HttpPasskeyBackend.BackendCodes.NotFound })
        {
            _reloadOnBack = true;
        }
        return WithRemovalWording(result);
    }

    private Task CancelHandoverAsync()
    {
        CloseHandover();
        return Task.CompletedTask;
    }

    private void CloseHandover()
    {
        PendingHandover = null;
        SelectedHeir = null;
        HeirChoices.Clear();
    }

    /// <inheritdoc />
    protected override Task AfterBackAsync()
    {
        _removeAfterLoad = null;
        if (!_reloadOnBack)
        {
            return Task.CompletedTask;
        }
        // The failure showed the list is out of date: Back goes to a fresh list, not to a panel about passkeys that changed.
        _reloadOnBack = false;
        CloseHandover();
        CloseRecovery();
        return LoadAsync();
    }

    // A refused handover says what changed in the app's words.  A refused heir goes back to the panel to choose another;
    // a list that changed underneath (a passkey removed elsewhere, the key set moved) is loaded again on Back.
    private PasskeyResult<PasskeySignOut> WithHandoverWording(PasskeyResult<PasskeySignOut> result)
    {
        if (result.Error is not { BackendCode: not null } error)
        {
            return result;
        }
        string? message = null;
        switch (error.BackendCode)
        {
            case HttpPasskeyBackend.BackendCodes.InvalidHeir:
                message = Text.AccountKeyHeirRefusedMessage;
                break;
            case HttpPasskeyBackend.BackendCodes.RecoveryPending:
                // A lost-device recovery is waiting; the list shows it, with its Cancel.
                message = Text.RecoveryPendingMessage;
                _reloadOnBack = true;
                break;
            case HttpPasskeyBackend.BackendCodes.LastCredential:
            case HttpPasskeyBackend.BackendCodes.LastPasskey:
                message = Text.LastPasskeyMessage;
                _reloadOnBack = true;
                break;
            case HttpPasskeyBackend.BackendCodes.NotFound:
            case HttpPasskeyBackend.BackendCodes.NotKeySet:
            case HttpPasskeyBackend.BackendCodes.RotationUnavailable:
            case HttpPasskeyBackend.BackendCodes.KeySetChanged:
            case HttpPasskeyBackend.BackendCodes.HeirGone:
                message = Text.PasskeysChangedMessage;
                _reloadOnBack = true;
                break;
        }
        return message is null ? result : PasskeyResult<PasskeySignOut>.Failure(new PasskeyError(error.Category, message, error.BackendCode));
    }

    // The person asked to leave, and the client forgets the session however the call ends (IPasskeyClient.SignOutAsync),
    // so a failed or cancelled sign-out still signs out here: the account leaves the screen and the app is told, with no
    // next URL because the server didn't give one.
    private Task SignOutAsync()
    {
        ClearAccount();
        return RunAsync(async token =>
        {
            PasskeyResult<PasskeySignOut> result = await Client.SignOutAsync(token);
            if (result.Succeeded)
            {
                return result;
            }
            Logger?.Warning("Passkey {0} screen: sign-out failed ({1}); signed out on this device.", Flow.ToString(), result.Error!.Category.ToString());
            return PasskeyResult<PasskeySignOut>.Success(new PasskeySignOut { SignedOut = true, NextUrl = null });
        }, SignedOutAsync, workingText: Text.Updating);
    }

    // The session is over: nothing of the account stays on a screen the app may show again, so it is cleared before the
    // app's navigation runs.  If that navigation throws, Back from its failure finds an empty screen, not the old list.
    // While it runs the screen is Succeeded and shows SignedOutTitle.
    private async Task SignedOutAsync(PasskeySignOut signOut)
    {
        ClearAccount();
        _signingOut = true;
        OnPropertyChanged(nameof(ShowsSigningOut));
        try
        {
            await Navigator.SignedOutAsync(signOut);
        }
        finally
        {
            _signingOut = false;
            OnPropertyChanged(nameof(ShowsSigningOut));
        }
        Reset();
    }

    private void ClearAccount()
    {
        _removeAfterLoad = null;
        Passkeys.Clear();
        NewPasskeyName = string.Empty;
        EditName = string.Empty;
        Editing = null;
        PendingRemoval = null;
        CloseHandover();
        CloseRecovery();
        _pendingRecovery = null;
        _keySetRecoverable = false;
        _keySetUnrecoverable = false;
        OnPropertyChanged(nameof(PendingRecovery));
        OnPropertyChanged(nameof(PendingRecoveryText));
        _reloadOnBack = false;
        IsLoaded = false;
        RaiseShows();
    }

    private void BeginRename(PasskeyItem item)
    {
        PendingRemoval = null;
        CloseHandover();
        CloseRecovery();
        // Cleaned like the row: a custom backend may send a name with a bidi override or a line break, and saving it unchanged
        // would send that back (bam.maui#71).
        EditName = DisplayText.Clean(item.Name) ?? string.Empty;
        Editing = item;
    }

    // From rows that may be out of date, the list loads first, and the removal is asked about from the fresh rows.  The
    // held removal belongs to that one load and is dropped when it ends, however it ends, so a later load (a try again, a
    // refresh, an add) never asks about it; after a failed load the person taps Remove again.
    private async Task BeginRemoval(PasskeyItem item)
    {
        if (!_listStale)
        {
            OpenRemoval(item);
            return;
        }
        _removeAfterLoad = item.CredentialId;
        await ReloadStaleAsync();
        _removeAfterLoad = null;
    }

    private Task ReloadStaleAsync()
    {
        PendingRemoval = null;
        CloseHandover();
        CloseRecovery();
        return LoadAsync();
    }

    private void OpenRemoval(PasskeyItem item)
    {
        Editing = null;
        CloseHandover();
        CloseRecovery();
        PendingRemoval = item;
    }

    private Task CancelEditAsync()
    {
        Editing = null;
        EditName = string.Empty;
        return Task.CompletedTask;
    }

    private Task KeepAsync()
    {
        PendingRemoval = null;
        return Task.CompletedTask;
    }

    // The server refuses to remove the last passkey with its own code; the screen says so in the app's words.
    private PasskeyResult<PasskeySignOut> WithRemovalWording(PasskeyResult<PasskeySignOut> result)
    {
        if (result.Error is { BackendCode: HttpPasskeyBackend.BackendCodes.LastPasskey } error)
        {
            return PasskeyResult<PasskeySignOut>.Failure(new PasskeyError(error.Category, Text.LastPasskeyMessage, error.BackendCode));
        }
        return result;
    }

    private static PasskeyResult<bool> Typed(PasskeyResult result)
    {
        return result.Error is null ? PasskeyResult<bool>.Success(true) : PasskeyResult<bool>.Failure(result.Error);
    }

    private void RaiseShows()
    {
        OnPropertyChanged(nameof(ShowsList));
        OnPropertyChanged(nameof(ShowsEmptyState));
        OnPropertyChanged(nameof(ShowsAdd));
        OnPropertyChanged(nameof(ShowsEditor));
        OnPropertyChanged(nameof(ShowsRemoval));
        OnPropertyChanged(nameof(ShowsHandover));
        OnPropertyChanged(nameof(ShowsPendingRecovery));
        OnPropertyChanged(nameof(ShowsRecoverable));
        OnPropertyChanged(nameof(ShowsUnrecoverable));
        OnPropertyChanged(nameof(ShowsRecovery));
        OnPropertyChanged(nameof(ShowsSigningOut));
    }

    // What a removal did: the sign-out it reported, or null when the backend asked for the account key to move first.
    private sealed record RemovalOutcome(PasskeySignOut? SignOut);
}

/// <summary>One row of the management list: what the backend reported about a passkey, as the screen shows it.</summary>
public sealed class PasskeyItem
{
    internal PasskeyItem(PasskeyCredential credential, PasskeyText text, bool canRemove, Action<PasskeyItem> rename, Func<PasskeyItem, Task> remove, Action<PasskeyItem> lost, Func<bool> ready, Func<bool> canRecover)
    {
        ArgumentNullException.ThrowIfNull(credential);
        ArgumentNullException.ThrowIfNull(text);
        Credential = credential;
        CanRemove = canRemove;
        // Cleaned here too, not only in HttpPasskeyBackend: a custom IPasskeyBackend may not have (bam.maui#71).
        Title = DisplayText.Clean(credential.Name) ?? text.UnnamedPasskey;
        AddedText = credential.CreatedUtc is DateTime created ? PasskeyText.WithName(text.AddedOn, DateText(created)) : string.Empty;
        LastUsedText = credential.LastUsedUtc is DateTime used ? PasskeyText.WithName(text.LastUsedOn, DateText(used)) : string.Empty;
        DeviceText = DisplayText.Clean(credential.Device) ?? string.Empty;
        BackupText = credential.BackedUp switch
        {
            true => text.SyncedPasskey,
            false => text.DeviceBoundPasskey,
            null => string.Empty
        };
        CurrentText = credential.IsCurrent == true ? text.CurrentPasskey : string.Empty;
        AccountKeyText = credential.IsRegisteredKeySet == true ? text.AccountKeyPasskey : string.Empty;
        RenameCommand = new PasskeyCommand(() =>
        {
            rename(this);
            return Task.CompletedTask;
        }, ready);
        RemoveCommand = new PasskeyCommand(() => remove(this), () => CanRemove && ready());
        LostCommand = new PasskeyCommand(() =>
        {
            lost(this);
            return Task.CompletedTask;
        }, () => OffersLost && ready() && canRecover());
    }

    /// <summary>The passkey as the backend reported it.</summary>
    public PasskeyCredential Credential { get; }

    /// <summary>The credential id.</summary>
    public string CredentialId => Credential.CredentialId;

    /// <summary>The name the person gave it, or null.</summary>
    public string? Name => Credential.Name;

    /// <summary>The name, or <see cref="PasskeyText.UnnamedPasskey"/>.</summary>
    public string Title { get; }

    /// <summary>When it was added, in the device's culture, or empty when the backend didn't say.</summary>
    public string AddedText { get; }

    /// <summary>Whether <see cref="AddedText"/> has text.</summary>
    public bool HasAddedText => AddedText.Length > 0;

    /// <summary>When it last signed in, or empty when the backend didn't say.</summary>
    public string LastUsedText { get; }

    /// <summary>Whether <see cref="LastUsedText"/> has text.</summary>
    public bool HasLastUsedText => LastUsedText.Length > 0;

    /// <summary>The device or provider, or empty: shown only when the backend reported one, never guessed.</summary>
    public string DeviceText { get; }

    /// <summary>Whether <see cref="DeviceText"/> has text.</summary>
    public bool HasDeviceText => DeviceText.Length > 0;

    /// <summary>
    /// <see cref="PasskeyText.SyncedPasskey"/> or <see cref="PasskeyText.DeviceBoundPasskey"/> from <see cref="PasskeyCredential.BackedUp"/>,
    /// or empty when the backend didn't say.
    /// </summary>
    public string BackupText { get; }

    /// <summary>Whether <see cref="BackupText"/> has text.</summary>
    public bool HasBackupText => BackupText.Length > 0;

    /// <summary>The tag on the passkey this session was opened with, or empty.</summary>
    public string CurrentText { get; }

    /// <summary>Whether the session was opened with this passkey.</summary>
    public bool IsCurrent => Credential.IsCurrent == true;

    /// <summary>The tag on the passkey that holds the account key (<see cref="PasskeyCredential.IsRegisteredKeySet"/>), or empty.</summary>
    public string AccountKeyText { get; }

    /// <summary>Whether this passkey holds the account key; shown only when the backend reported it.</summary>
    public bool IsAccountKey => Credential.IsRegisteredKeySet == true;

    /// <summary>Whether it can be removed: not when it is the account's only passkey.</summary>
    public bool CanRemove { get; }

    /// <summary>Opens the rename panel for this passkey.</summary>
    public PasskeyCommand RenameCommand { get; }

    /// <summary>Opens the removal confirmation for this passkey.</summary>
    public PasskeyCommand RemoveCommand { get; }

    /// <summary>Whether the row offers "This device is lost": it holds the account key and another passkey could take it over.</summary>
    public bool OffersLost => IsAccountKey && CanRemove;

    /// <summary>Opens the recovery panel for this passkey, whose device is lost.</summary>
    public PasskeyCommand LostCommand { get; }

    private static string DateText(DateTime utc)
    {
        DateTime asUtc = utc.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(utc, DateTimeKind.Utc) : utc;
        return asUtc.ToLocalTime().ToString("d", CultureInfo.CurrentCulture);
    }
}
