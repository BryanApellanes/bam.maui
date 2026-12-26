namespace Bam.Maui.Hosting;

/// <summary>
/// An app on the shell: one window, titled with the level's app name so a dev or test window can't be mistaken for
/// prod, opening on the start page its navigator gives. An app derives from it only to open somewhere else first, such
/// as a fixture screen in a dev build (<see cref="FirstPage"/>).
/// </summary>
public class BamApp : Microsoft.Maui.Controls.Application
{
    private readonly IAppStartPage _start;

    /// <summary>Creates the app.</summary>
    /// <param name="start">Gives the page each window opens on.</param>
    /// <param name="settings">The level's settings, which name the app.</param>
    public BamApp(IAppStartPage start, IAppSettings settings)
    {
        _start = start ?? throw new ArgumentNullException(nameof(start));
        Title = WindowTitle(settings);
    }

    /// <summary>The window title.</summary>
    public string Title { get; }

    /// <summary>The window title for these settings: their app name, after checking them.</summary>
    /// <param name="settings">The level's settings.</param>
    /// <returns>The title.</returns>
    /// <exception cref="ArgumentException">The settings aren't valid, or name no app.</exception>
    public static string WindowTitle(IAppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();
        if (string.IsNullOrWhiteSpace(settings.ApplicationName))
        {
            throw new ArgumentException("The settings name no application.", nameof(settings));
        }
        return settings.ApplicationName;
    }

    /// <summary>The page a new window opens on: <see cref="FirstPage"/> when it gives one, else the start page.</summary>
    /// <returns>The page.</returns>
    public Page OpeningPage() => FirstPage() ?? _start.StartPage();

    /// <summary>A page to open on instead of the start page, or null for the start page.</summary>
    /// <returns>The page, or null.</returns>
    protected virtual Page? FirstPage() => null;

    /// <inheritdoc />
    protected override Window CreateWindow(IActivationState? activationState) => new Window(OpeningPage()) { Title = Title };
}
