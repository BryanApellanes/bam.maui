using Bam.Maui.Hosting;

namespace Bam.Maui.Sample;

/// <summary>
/// The sample's application, on the shell (<see cref="BamApp"/>): one window, opening on the passkey sign-in screen,
/// titled with the level's app name so a dev or test window can't be mistaken for prod.
/// </summary>
public sealed class SampleApp : BamApp
{
    private readonly SampleNavigator _navigator;
    private readonly SampleSettings _settings;

    /// <summary>Creates the application.</summary>
    /// <param name="navigator">The sample's navigation.</param>
    /// <param name="settings">The level's settings, which name the app.</param>
    public SampleApp(SampleNavigator navigator, SampleSettings settings)
        : base(navigator, settings)
    {
        _navigator = navigator;
        _settings = settings;
    }

    /// <summary>The window title: the app name from the level's branding, such as "Passkey Sample (dev)".</summary>
    /// <param name="settings">The level's settings.</param>
    /// <returns>The title.</returns>
    public static string WindowTitle(SampleSettings settings) => BamApp.WindowTitle(settings);

    /// <inheritdoc />
    protected override Page? FirstPage()
    {
#if BAM_SAMPLE_PROBE
        // Dev and test builds can open on a fixture screen (bam.maui#74): an intent extra on Android, --fixture on Windows.
        // Read once: an activity Android recreates in the same process opens on the app's own start page again.
        string? fixture = Fixtures.SampleFixtures.Requested ?? Fixtures.SampleFixtures.FromArguments(Environment.GetCommandLineArgs());
        Fixtures.SampleFixtures.Requested = null;
        return Fixtures.SampleFixtures.Page(fixture, _settings.ToConfiguration(), _navigator);
#else
        return null;
#endif
    }

#if BAM_SAMPLE_PROBE
    /// <summary>Replaces the window's page with a fixture screen (bam.maui#74), when the key names one.</summary>
    /// <param name="key">The fixture's key.</param>
    /// <returns>True when the screen was shown.</returns>
    public bool ShowFixture(string? key)
    {
        if (Windows.Count == 0 || Fixtures.SampleFixtures.Page(key, _settings.ToConfiguration(), _navigator) is not Page page)
        {
            return false;
        }
        Windows[0].Page = page;
        return true;
    }
#endif
}
