namespace Bam.Maui.Sample;

/// <summary>
/// The sample's application: one window, opening on the passkey sign-in screen, titled with the level's app name so a
/// dev or test window can't be mistaken for prod.
/// </summary>
public sealed class SampleApp : Microsoft.Maui.Controls.Application
{
    private readonly SampleNavigator _navigator;
    private readonly string _title;

    /// <summary>Creates the application.</summary>
    /// <param name="navigator">The sample's navigation.</param>
    /// <param name="settings">The level's settings, which name the app.</param>
    public SampleApp(SampleNavigator navigator, SampleSettings settings)
    {
        _navigator = navigator ?? throw new ArgumentNullException(nameof(navigator));
        _title = WindowTitle(settings);
    }

    /// <summary>The window title: the app name from the level's branding, such as "Passkey Sample (dev)".</summary>
    /// <param name="settings">The level's settings.</param>
    /// <returns>The title.</returns>
    public static string WindowTitle(SampleSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.ToConfiguration().Branding.ApplicationName;
    }

    /// <inheritdoc />
    protected override Window CreateWindow(IActivationState? activationState)
    {
        return new Window(_navigator.StartPage()) { Title = _title };
    }
}
