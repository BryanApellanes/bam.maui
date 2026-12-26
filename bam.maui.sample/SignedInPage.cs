using Bam.Maui.Hosting;
using Bam.Maui.Passkeys;

namespace Bam.Maui.Sample;

/// <summary>
/// The sample's signed-in page: who is signed in (only what the backend sent), a way to manage passkeys, and sign-out.
/// It wears the same theme as the passkey screens, so the brand comes from one place.
/// </summary>
public sealed class SignedInPage : ContentPage
{
    private readonly IPasskeyClient _client;
    private readonly SampleNavigator _navigator;
    private readonly Button _manage;
    private readonly Button _signOut;
    private readonly Button _link;
    private readonly Button _deviceKey;
    private readonly PasskeyTheme _theme;

    /// <summary>Creates the page.</summary>
    /// <param name="signIn">The signed-in account, as the backend reported it.</param>
    /// <param name="client">The passkey client, for sign-out.</param>
    /// <param name="navigator">The sample's navigation.</param>
    /// <param name="theme">The passkey screens' theme.</param>
    public SignedInPage(PasskeySignIn signIn, IPasskeyClient client, SampleNavigator navigator, PasskeyTheme theme)
    {
        ArgumentNullException.ThrowIfNull(signIn);
        _theme = theme ?? throw new ArgumentNullException(nameof(theme));
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _navigator = navigator ?? throw new ArgumentNullException(nameof(navigator));
        Resources.MergedDictionaries.Add(theme.Resources);
        this.SetDynamicResource(BackgroundColorProperty, PasskeyResourceKeys.Background);
        Title = "Signed in";

        Label who = new Label { Text = Describe(signIn), FontSize = 20 };
        who.SetDynamicResource(Label.TextColorProperty, PasskeyResourceKeys.Text);
        _manage = new Button { Text = "Manage passkeys" };
        _manage.SetDynamicResource(Button.BackgroundColorProperty, PasskeyResourceKeys.Primary);
        _manage.SetDynamicResource(Button.TextColorProperty, PasskeyResourceKeys.OnPrimary);
        _manage.Clicked += async (_, _) => await WhileWindowOpenAsync(ManagePasskeysAsync);
        _signOut = new Button { Text = "Sign out" };
        _signOut.SetDynamicResource(Button.BackgroundColorProperty, PasskeyResourceKeys.Secondary);
        _signOut.SetDynamicResource(Button.TextColorProperty, PasskeyResourceKeys.OnPrimary);
        _signOut.Clicked += async (_, _) => await WhileWindowOpenAsync(SignOutAsync);

        _link = new Button { Text = "Link a device" };
        _link.SetDynamicResource(Button.BackgroundColorProperty, PasskeyResourceKeys.Secondary);
        _link.SetDynamicResource(Button.TextColorProperty, PasskeyResourceKeys.OnPrimary);
        _link.Clicked += async (_, _) => await WhileWindowOpenAsync(LinkDeviceAsync);

        Button help = new Button { Text = SampleHelp.MovePasskeysLabel, BackgroundColor = Colors.Transparent };
        help.SetDynamicResource(Button.TextColorProperty, PasskeyResourceKeys.Primary);
        help.Clicked += async (_, _) => await OpenGuidanceAsync();

        _deviceKey = new Button { Text = "Device key" };
        _deviceKey.SetDynamicResource(BackgroundColorProperty, PasskeyResourceKeys.Primary);
        _deviceKey.SetDynamicResource(Button.TextColorProperty, PasskeyResourceKeys.OnPrimary);
        _deviceKey.Clicked += async (_, _) => await ShowDeviceKeyAsync();

        Content = new VerticalStackLayout { Padding = 24, Spacing = 16, Children = { who, _manage, _link, _deviceKey, _signOut, help } };
    }

    /// <summary>The line naming the account: the display name when the backend sent one, and the handle.</summary>
    /// <param name="signIn">The signed-in account.</param>
    /// <returns>The text shown.</returns>
    public static string Describe(PasskeySignIn signIn)
    {
        ArgumentNullException.ThrowIfNull(signIn);
        return string.IsNullOrWhiteSpace(signIn.DisplayName)
            ? "Signed in as " + signIn.Handle
            : "Signed in as " + signIn.DisplayName + " (" + signIn.Handle + ")";
    }

    /// <summary>
    /// Runs a button's move, and lets it end quietly if the window closed first: on a slow sign-out the user can press
    /// Back and close the app before the reply comes, and there's nothing left to show.  The click handlers are
    /// <c>async void</c>, so anything thrown there would end the process.  Any other failure still surfaces.
    /// </summary>
    /// <param name="move">The move to run.</param>
    /// <returns>True when the move finished; false when the window had closed.</returns>
    public static async Task<bool> WhileWindowOpenAsync(Func<Task> move)
    {
        ArgumentNullException.ThrowIfNull(move);
        try
        {
            await move();
            return true;
        }
        catch (AppWindowClosedException)
        {
            return false;
        }
    }

    /// <summary>
    /// Opens passkey management on top of this page.  The button is off while the page is being pushed, so a quick
    /// second tap doesn't push a second management page.
    /// </summary>
    /// <returns>A task that completes when the page is shown.</returns>
    public async Task ManagePasskeysAsync()
    {
        if (!_manage.IsEnabled)
        {
            return;
        }
        _manage.IsEnabled = false;
        try
        {
            await _navigator.ManagePasskeysAsync(this);
        }
        finally
        {
            _manage.IsEnabled = true;
        }
    }

    /// <inheritdoc />
    protected override void OnAppearing()
    {
        base.OnAppearing();
        // Follows the library's entry points: hidden once the server is known not to link devices.
        _link.IsVisible = _navigator.LinkingAvailable;
    }

    /// <summary>Opens the platform's passkey guidance in the browser; a device with no browser leaves the page as it is.</summary>
    /// <returns>A task that completes when the browser has been asked.</returns>
    public static async Task OpenGuidanceAsync()
    {
        try
        {
            await Launcher.Default.OpenAsync(SampleHelp.PasskeyGuidance(DeviceInfo.Current.Platform));
        }
        catch (Exception)
        {
            // Nothing can open a link here (FeatureNotSupportedException, or Android's ActivityNotFoundException when no
            // app handles https). The click handler is async void, so nothing may escape it; the sample has nothing
            // else to offer.
        }
    }

    /// <summary>Opens the device-key demo (bam.maui#27).  The button is off while the page is pushed.</summary>
    /// <returns>A task that completes when the page is shown.</returns>
    public async Task ShowDeviceKeyAsync()
    {
        if (!_deviceKey.IsEnabled)
        {
            return;
        }
        _deviceKey.IsEnabled = false;
        try
        {
            await Navigation.PushAsync(new DeviceKeyPage(new DeviceKeyDemo(DeviceKeyDemo.ForThisDevice()), _theme));
        }
        finally
        {
            _deviceKey.IsEnabled = true;
        }
    }

    /// <summary>Opens the screen that approves another device (bam.maui#40).</summary>
    /// <returns>A task that completes when the screen is shown.</returns>
    public async Task LinkDeviceAsync()
    {
        if (!_link.IsEnabled)
        {
            return;
        }
        _link.IsEnabled = false;
        try
        {
            await _navigator.DeviceApprovalRequestedAsync();
        }
        finally
        {
            _link.IsEnabled = true;
        }
    }

    /// <summary>
    /// Signs out and returns to sign-in, whatever the server answered: the client forgets the session either way, so a
    /// failed sign-out leaves this device signed out too, as the library's management screen treats it.
    /// </summary>
    /// <returns>A task that completes when the sign-in screen is shown.</returns>
    public async Task SignOutAsync()
    {
        _signOut.IsEnabled = false;
        try
        {
            PasskeyResult<PasskeySignOut> result = await _client.SignOutAsync();
            PasskeySignOut signOut = result.Succeeded && result.Value is not null ? result.Value : new PasskeySignOut { SignedOut = true };
            await _navigator.SignedOutAsync(signOut);
        }
        finally
        {
            // Back on, in case the move itself failed and this page is still showing.
            _signOut.IsEnabled = true;
        }
    }
}
