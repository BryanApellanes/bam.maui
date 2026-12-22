using Bam.Maui.Passkeys;

namespace Bam.Maui.Sample;

/// <summary>
/// Shows <see cref="DeviceKeyDemo"/>: make a key in the device's hardware, see its fingerprint and where it lives, sign
/// a challenge with it (the device asks for a fingerprint, face or PIN), and delete it.
/// </summary>
public sealed class DeviceKeyPage : ContentPage
{
    private readonly DeviceKeyDemo _demo;
    private readonly Label _status;
    private readonly Label _fingerprint;
    private readonly Button _create;
    private readonly Button _sign;
    private readonly Button _delete;
    private bool _busy;

    /// <summary>Creates the page.</summary>
    /// <param name="demo">The demo it shows.</param>
    /// <param name="theme">The passkey screens' theme.</param>
    public DeviceKeyPage(DeviceKeyDemo demo, PasskeyTheme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        _demo = demo ?? throw new ArgumentNullException(nameof(demo));
        Resources.MergedDictionaries.Add(theme.Resources);
        this.SetDynamicResource(BackgroundColorProperty, PasskeyResourceKeys.Background);
        Title = "Device key";

        _status = new Label();
        _status.SetDynamicResource(Label.TextColorProperty, PasskeyResourceKeys.Text);
        _fingerprint = new Label { FontFamily = "monospace", LineBreakMode = LineBreakMode.CharacterWrap };
        _fingerprint.SetDynamicResource(Label.TextColorProperty, PasskeyResourceKeys.Text);
        _create = Action("Make a key", _demo.CreateAsync);
        _sign = Action("Sign a challenge", () => _demo.SignAsync());
        _delete = Action("Delete the key", _demo.DeleteAsync);
        Content = new ScrollView
        {
            Content = new VerticalStackLayout { Padding = 24, Spacing = 16, Children = { _status, _fingerprint, _create, _sign, _delete } }
        };
        Refresh();
    }

    /// <inheritdoc />
    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await RunAsync(_demo.LoadAsync);
    }

    private Button Action(string text, Func<Task> move)
    {
        Button button = new Button { Text = text };
        button.SetDynamicResource(BackgroundColorProperty, PasskeyResourceKeys.Primary);
        button.SetDynamicResource(Button.TextColorProperty, PasskeyResourceKeys.OnPrimary);
        button.Clicked += async (_, _) => await RunAsync(move);
        return button;
    }

    private async Task RunAsync(Func<Task> move)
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
            // The handlers are async void: nothing may escape.  The store reports its own failures as results, so this
            // is the platform failing in a way it didn't expect.
            _busy = false;
            _status.Text = "Something went wrong with the device's key store.";
            Refresh(keepStatus: true);
            return;
        }
        _busy = false;
        Refresh();
    }

    private void Refresh(bool keepStatus = false)
    {
        if (!keepStatus)
        {
            _status.Text = _busy ? "Working…" : _demo.Status;
        }
        bool hasKey = _demo.Key is not null;
        _fingerprint.Text = hasKey ? "Fingerprint\n" + _demo.Key!.Fingerprint + "\nIn " + DeviceKeyDemo.Describe(_demo.Key.Protection) : string.Empty;
        _create.IsVisible = _demo.IsSupported && !hasKey;
        _sign.IsVisible = hasKey;
        _delete.IsVisible = hasKey;
        _create.IsEnabled = _sign.IsEnabled = _delete.IsEnabled = !_busy;
    }
}
