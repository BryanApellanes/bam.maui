using Bam.DependencyInjection;
using Bam.Maui.Passkeys;

namespace Bam.Maui.Sample;

/// <summary>
/// The sample's navigation: it swaps the window's root between the signed-out screens and the signed-in page, and pushes
/// passkey management on top of the signed-in page.  Pages come from the registry on each move, so each screen starts
/// fresh.
/// </summary>
public sealed class SampleNavigator : IPasskeyNavigator
{
    private readonly ServiceRegistry _registry;
    private readonly Func<Window?> _window;
    private readonly Func<Page>? _accounts;

    /// <summary>Creates the navigator.</summary>
    /// <param name="registry">The registry holding the passkey screens.</param>
    /// <param name="window">The app's window, or null before it exists.</param>
    /// <param name="accounts">Builds the Account tab (bam.maui#119), or null to leave it out.</param>
    public SampleNavigator(ServiceRegistry registry, Func<Window?> window, Func<Page>? accounts = null)
    {
        _accounts = accounts;
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _window = window ?? throw new ArgumentNullException(nameof(window));
    }

    /// <summary>The page the app opens on.</summary>
    /// <returns>The sign-in screen in a navigation page.</returns>
    public Page StartPage()
    {
        PasskeySignInPage signIn = _registry.Get<PasskeySignInPage>();
        AddAccountItem(signIn);
        return new NavigationPage(signIn);
    }

    /// <summary>Whether the sample has an Account tab.</summary>
    public bool HasAccounts => _accounts is not null;

    /// <summary>Opens the Account tab on top of <paramref name="from"/> (bam.maui#119).</summary>
    /// <param name="from">The page it's opened from.</param>
    /// <returns>A task that completes when it's shown.</returns>
    public Task ShowAccountsAsync(Page from)
    {
        ArgumentNullException.ThrowIfNull(from);
        return _accounts is null ? Task.CompletedTask : from.Navigation.PushAsync(_accounts());
    }

    /// <summary>The toolbar item's text.</summary>
    public const string AccountItemText = "Account";

    // The Account tab works without signing in: a profile is this device's keys, not a session.
    private void AddAccountItem(Page page)
    {
        if (_accounts is null || page.ToolbarItems.Any(item => item.Text == AccountItemText))
        {
            return;
        }
        ToolbarItem item = new ToolbarItem { Text = AccountItemText, AutomationId = "AccountTab" };
        item.Clicked += async (_, _) =>
        {
            try
            {
                await ShowAccountsAsync(page);
            }
            catch (Exception)
            {
                // async void: a navigation that fails leaves the user where they were.
            }
        };
        page.ToolbarItems.Add(item);
    }

    /// <inheritdoc />
    public Task SignedInAsync(PasskeySignIn signIn, PasskeyFlow flow)
    {
        SignedInPage page = new SignedInPage(signIn, _registry.Get<IPasskeyClient>(), this, _registry.Get<PasskeyTheme>());
        return ShowRootAsync(new NavigationPage(page));
    }

    /// <inheritdoc />
    public Task AlternativeSignInRequestedAsync()
    {
        // The sample sets no AlternativeSignInLabel, so the screens never offer this.
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task RegistrationRequestedAsync() => ShowRootAsync(new NavigationPage(_registry.Get<PasskeyRegistrationPage>()));

    /// <inheritdoc />
    public Task SignInRequestedAsync() => ShowRootAsync(StartPage());

    /// <inheritdoc />
    public Task SignedOutAsync(PasskeySignOut signOut) => SignInRequestedAsync();

    /// <summary>Whether the app can link devices (<see cref="IDeviceLinkClient.IsAvailable"/>).</summary>
    public bool LinkingAvailable => _registry.Get<IDeviceLinkClient>().IsAvailable;

    /// <summary>Shows the new-device side of device linking.</summary>
    /// <returns>A task that completes when the screen is shown.</returns>
    public Task DeviceLinkRequestedAsync() => ShowRootAsync(new NavigationPage(_registry.Get<LinkThisDevicePage>()));

    /// <summary>Shows the approving side of device linking on top of the current page.</summary>
    /// <returns>A task that completes when the screen is shown.</returns>
    public Task DeviceApprovalRequestedAsync()
    {
        // The approving screen is pushed on top of the signed-in page, so Back returns to it.
        Window window = _window() ?? throw new SampleWindowClosedException();
        INavigation navigation = (window.Page as NavigationPage)?.Navigation ?? throw new SampleWindowClosedException();
        return navigation.PushAsync(_registry.Get<ApproveDevicePage>());
    }

    /// <summary>Shows passkey management on top of the current page.</summary>
    /// <param name="from">The page the user is on.</param>
    /// <returns>A task that completes when the page is shown.</returns>
    public Task ManagePasskeysAsync(Page from)
    {
        ArgumentNullException.ThrowIfNull(from);
        return from.Navigation.PushAsync(_registry.Get<PasskeyManagementPage>());
    }

    private Task ShowRootAsync(Page page)
    {
        // A move with no window to make it in fails, so the library's screen reports a navigation failure instead of
        // waiting on a move that never happened.
        Window window = _window() ?? throw new SampleWindowClosedException();
        window.Page = page;
        return Task.CompletedTask;
    }
}
