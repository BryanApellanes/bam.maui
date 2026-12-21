namespace Bam.Maui.Passkeys;

/// <summary>
/// A ready-made page around <see cref="PasskeySignInView"/>, for an app that navigates between pages.  It runs the
/// device check each time it appears.  Apps that compose their own pages use the view directly.
/// </summary>
public sealed class PasskeySignInPage : ContentPage
{
    /// <summary>Creates the page.</summary>
    /// <param name="view">The sign-in view.</param>
    public PasskeySignInPage(PasskeySignInView view)
    {
        View = view ?? throw new ArgumentNullException(nameof(view));
        Title = view.ViewModel.ApplicationName;
        Content = view;
        this.SetDynamicResource(BackgroundColorProperty, PasskeyResourceKeys.Background);
        Resources.MergedDictionaries.Add(view.Theme.Resources);
    }

    /// <summary>The sign-in view.</summary>
    public PasskeySignInView View { get; }

    /// <inheritdoc />
    protected override async void OnAppearing()
    {
        base.OnAppearing();
        try
        {
            await View.ViewModel.LoadAsync();
        }
        catch (OperationCanceledException)
        {
            // Nothing cancels this probe today; a cancelled probe says nothing about the device, so the form stays as it is.
        }
    }
}

/// <summary>
/// A ready-made page around <see cref="PasskeyManagementView"/>, for an app that navigates between pages.  It loads the
/// list each time it appears.
/// </summary>
public sealed class PasskeyManagementPage : ContentPage
{
    /// <summary>Creates the page.</summary>
    /// <param name="view">The management view.</param>
    public PasskeyManagementPage(PasskeyManagementView view)
    {
        View = view ?? throw new ArgumentNullException(nameof(view));
        Title = view.ViewModel.Title;
        Content = new ScrollView { Content = view };
        this.SetDynamicResource(BackgroundColorProperty, PasskeyResourceKeys.Background);
        Resources.MergedDictionaries.Add(view.Theme.Resources);
    }

    /// <summary>The management view.</summary>
    public PasskeyManagementView View { get; }

    /// <inheritdoc />
    protected override async void OnAppearing()
    {
        base.OnAppearing();
        // LoadAsync reports every failure on the screen; the view model never throws through here.
        await View.ViewModel.LoadAsync();
    }
}

/// <summary>A ready-made page around <see cref="PasskeyRegistrationView"/>, for an app that navigates between pages.</summary>
public sealed class PasskeyRegistrationPage : ContentPage
{
    /// <summary>Creates the page.</summary>
    /// <param name="view">The registration view.</param>
    public PasskeyRegistrationPage(PasskeyRegistrationView view)
    {
        View = view ?? throw new ArgumentNullException(nameof(view));
        Title = view.ViewModel.ApplicationName;
        Content = view;
        this.SetDynamicResource(BackgroundColorProperty, PasskeyResourceKeys.Background);
        Resources.MergedDictionaries.Add(view.Theme.Resources);
    }

    /// <summary>The registration view.</summary>
    public PasskeyRegistrationView View { get; }
}

/// <summary>
/// The new device's page for device linking.  It fills in this device's name and platform from
/// <see cref="DeviceInfo"/> when the person hasn't typed one.
/// </summary>
public sealed class LinkThisDevicePage : ContentPage
{
    /// <summary>Creates the page.</summary>
    /// <param name="view">Its view.</param>
    public LinkThisDevicePage(LinkThisDeviceView view)
    {
        View = view ?? throw new ArgumentNullException(nameof(view));
        Title = view.ViewModel.Title;
        Content = new ScrollView { Content = view };
        this.SetDynamicResource(BackgroundColorProperty, PasskeyResourceKeys.Background);
        Resources.MergedDictionaries.Add(view.Theme.Resources);
    }

    /// <summary>The view.</summary>
    public LinkThisDeviceView View { get; }

    /// <inheritdoc />
    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        View.ViewModel.StopWaiting();
    }

    /// <inheritdoc />
    protected override void OnAppearing()
    {
        base.OnAppearing();
        LinkThisDeviceViewModel viewModel = View.ViewModel;
        if (string.IsNullOrWhiteSpace(viewModel.DeviceName))
        {
            viewModel.DeviceName = DeviceInfo.Current.Name;
        }
        if (string.IsNullOrWhiteSpace(viewModel.Platform))
        {
            viewModel.Platform = DeviceInfo.Current.Platform + " " + DeviceInfo.Current.Idiom.ToString().ToLowerInvariant();
        }
    }
}

/// <summary>The signed-in device's page for device linking.</summary>
public sealed class ApproveDevicePage : ContentPage
{
    /// <summary>Creates the page.</summary>
    /// <param name="view">Its view.</param>
    public ApproveDevicePage(ApproveDeviceView view)
    {
        View = view ?? throw new ArgumentNullException(nameof(view));
        Title = view.ViewModel.Title;
        Content = new ScrollView { Content = view };
        this.SetDynamicResource(BackgroundColorProperty, PasskeyResourceKeys.Background);
        Resources.MergedDictionaries.Add(view.Theme.Resources);
    }

    /// <summary>The view.</summary>
    public ApproveDeviceView View { get; }
}
