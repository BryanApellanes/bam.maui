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

    private readonly AccountTab _tab;
    private readonly Label _status;
    private readonly Label _warning;
    private readonly Button _create;
    private readonly VerticalStackLayout _rows;
    private bool _busy;

    /// <summary>Creates the page.</summary>
    /// <param name="tab">The tab's logic.</param>
    /// <param name="theme">The sample's theme.</param>
    public AccountPage(AccountTab tab, PasskeyTheme theme)
    {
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

    /// <summary>Reads the profiles when the page appears.</summary>
    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await ShowAsync();
    }

    /// <summary>Reads the profiles and shows them.</summary>
    /// <returns>A task that completes when they're shown.</returns>
    public Task ShowAsync() => RunAsync(_tab.RefreshAsync);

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

    private void Refresh()
    {
        _status.Text = _busy ? "Working…" : _tab.Status;
        _warning.Text = _tab.Warning ?? string.Empty;
        _warning.IsVisible = _tab.Warning is not null;
        _create.IsVisible = _tab.CanCreate;
        _create.IsEnabled = !_busy;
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
            Button delete = new Button { Text = DeleteText, IsEnabled = !_busy, AutomationId = "AccountDelete" };
            delete.SetDynamicResource(BackgroundColorProperty, PasskeyResourceKeys.Secondary);
            delete.SetDynamicResource(Button.TextColorProperty, PasskeyResourceKeys.OnPrimary);
            // A second tap confirms, so a stray tap never deletes and no dialog is needed.
            delete.Clicked += async (_, _) =>
            {
                if (delete.Text != ConfirmDeleteText)
                {
                    delete.Text = ConfirmDeleteText;
                    return;
                }
                await RunAsync(() => _tab.DeleteAsync(row.AccountId));
            };
            view.Children.Add(delete);
        }
        return view;
    }
}
