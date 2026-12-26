using Bam.Maui.Passkeys;

namespace Bam.Maui.Sample;

/// <summary>
/// The sample's Account tab (bam.maui#119): the profiles saved on this device, a button that creates one, and a delete
/// button per profile that asks for a second tap. <see cref="AccountTab"/> does the work.
/// </summary>
public sealed class AccountPage : ContentPage
{
    /// <summary>The delete button's text before its confirming tap.</summary>
    public const string DeleteText = "Delete from this device";

    /// <summary>The delete button's text waiting for its confirming tap.</summary>
    public const string ConfirmDeleteText = "Tap again to delete";

    /// <summary>How long the confirming tap is waited for, and how soon after the first it may come.</summary>
    public static readonly TimeSpan ConfirmWindow = TimeSpan.FromSeconds(5);

    /// <summary>A second tap sooner than this after the first is a double tap, not a confirmation.</summary>
    public static readonly TimeSpan DoubleTap = TimeSpan.FromMilliseconds(400);

    private readonly AccountTab _tab;
    private readonly Label _status;
    private readonly Label _warning;
    private readonly Button _create;
    private readonly VerticalStackLayout _rows;
    private bool _busy;
    private readonly Func<DateTime> _now;
    private readonly Microsoft.Maui.Dispatching.IDispatcher? _dispatcher;

    /// <summary>Creates the page.</summary>
    /// <param name="tab">The tab's logic.</param>
    /// <param name="theme">The sample's theme.</param>
    /// <param name="now">The clock for the confirming tap, or null for the system clock.</param>
    public AccountPage(AccountTab tab, PasskeyTheme theme, Func<DateTime>? now = null)
    {
        _now = now ?? (() => DateTime.UtcNow);
        // The thread that builds the page is the UI thread in the app; the tab reports from whichever thread ran the
        // operation. Null where there's no dispatcher (the unit tests), which then refresh directly.
        _dispatcher = Microsoft.Maui.Dispatching.Dispatcher.GetForCurrentThread();
        ArgumentNullException.ThrowIfNull(theme);
        _tab = tab ?? throw new ArgumentNullException(nameof(tab));
        Resources.MergedDictionaries.Add(theme.Resources);
        this.SetDynamicResource(BackgroundColorProperty, PasskeyResourceKeys.Background);
        Title = "Account";

        _status = new Label { AutomationId = "AccountStatus" };
        _status.SetDynamicResource(Label.TextColorProperty, PasskeyResourceKeys.Text);
        _warning = new Label { AutomationId = "AccountWarning", FontAttributes = FontAttributes.Bold };
        _warning.SetDynamicResource(Label.TextColorProperty, PasskeyResourceKeys.Text);
        _create = new Button { Text = "Create a profile", AutomationId = "AccountCreate" };
        _create.SetDynamicResource(BackgroundColorProperty, PasskeyResourceKeys.Primary);
        _create.SetDynamicResource(Button.TextColorProperty, PasskeyResourceKeys.OnPrimary);
        _create.Clicked += async (_, _) => await RunAsync(() => _tab.CreateAsync());
        _rows = new VerticalStackLayout { Spacing = 16 };
        Content = new ScrollView
        {
            Content = new VerticalStackLayout { Padding = 24, Spacing = 16, Children = { _status, _warning, _create, _rows } }
        };
        Refresh();
    }

    /// <summary>The rows the page shows, for tests.</summary>
    public IReadOnlyList<View> RowViews => _rows.Children.OfType<View>().ToList();

    /// <summary>Reads the profiles when the page appears, and follows the tab while it's shown.</summary>
    protected override async void OnAppearing()
    {
        base.OnAppearing();
        _tab.Changed += OnTabChanged;
        await ShowAsync();
    }

    /// <summary>Stops following the tab.</summary>
    protected override void OnDisappearing()
    {
        _tab.Changed -= OnTabChanged;
        base.OnDisappearing();
    }

    /// <summary>Reads the profiles and shows them. While another operation runs, shows that it's working; the page
    /// refreshes when it ends.</summary>
    /// <returns>A task that completes when they're shown.</returns>
    public Task ShowAsync() => RunAsync(_tab.RefreshAsync);

    /// <summary>Follows the tab without the page being shown, for tests.</summary>
    public void Follow() => _tab.Changed += OnTabChanged;

    // An operation started from another page (or before this one opened) ended: show its result.
    private void OnTabChanged(object? sender, EventArgs e)
    {
        if (_dispatcher is { IsDispatchRequired: true } dispatcher)
        {
            dispatcher.Dispatch(() => Refresh());
            return;
        }
        Refresh();
    }

    private async Task RunAsync(Func<Task<bool>> move)
    {
        if (_busy)
        {
            return;
        }
        _busy = true;
        Refresh();
        try
        {
            await move();
        }
        catch (Exception)
        {
            // The handlers are async void: nothing may escape. The tab reports its own failures as status, so this is
            // the platform failing in a way it didn't expect.
            _busy = false;
            Refresh();
            _status.Text = "Something went wrong reading or saving the profile.";
            return;
        }
        _busy = false;
        Refresh();
    }

    /// <summary>Whether the page shows itself as working, for tests.</summary>
    public bool ShowsWorking => _status.Text == "Working…";

    /// <summary>Whether the create button can be tapped, for tests.</summary>
    public bool CreateEnabled => _create.IsVisible && _create.IsEnabled;

    private void Refresh()
    {
        bool working = _busy || _tab.IsBusy;
        string? reason = _tab.CreateUnavailableReason;
        _status.Text = working ? "Working…" : _tab.Status.Length > 0 ? _tab.Status : reason ?? string.Empty;
        _warning.Text = _tab.Warning ?? string.Empty;
        _warning.IsVisible = _tab.Warning is not null;
        _create.IsVisible = _tab.CanCreate;
        _create.IsEnabled = !working;
        _rows.Children.Clear();
        foreach (AccountRow row in _tab.Rows)
        {
            _rows.Children.Add(RowView(row));
        }
    }

    private View RowView(AccountRow row)
    {
        Label title = new Label { Text = row.Title, FontAttributes = FontAttributes.Bold };
        title.SetDynamicResource(Label.TextColorProperty, PasskeyResourceKeys.Text);
        Label detail = new Label { Text = row.Detail };
        detail.SetDynamicResource(Label.TextColorProperty, PasskeyResourceKeys.Text);
        VerticalStackLayout view = new VerticalStackLayout { Spacing = 8, Children = { title, detail } };
        if (row.CanDelete)
        {
            Button delete = new Button { Text = DeleteText, IsEnabled = !(_busy || _tab.IsBusy), AutomationId = "AccountDelete" };
            DateTime? firstTap = null;
            delete.SetDynamicResource(BackgroundColorProperty, PasskeyResourceKeys.Secondary);
            delete.SetDynamicResource(Button.TextColorProperty, PasskeyResourceKeys.OnPrimary);
            // A second, separate tap within the window confirms, so a stray tap or a double tap never deletes and no dialog
            // is needed. Too late and it asks again.
            delete.Clicked += async (_, _) =>
            {
                DateTime now = _now();
                TimeSpan since = firstTap is DateTime first ? now - first : TimeSpan.MaxValue;
                if (since < DoubleTap)
                {
                    return;
                }
                if (since > ConfirmWindow)
                {
                    firstTap = now;
                    delete.Text = row.AtRisk ? ConfirmDeleteText + " (it can't be undone)" : ConfirmDeleteText;
                    return;
                }
                await RunAsync(() => _tab.DeleteAsync(row.AccountId));
            };
            view.Children.Add(delete);
        }
        return view;
    }
}
