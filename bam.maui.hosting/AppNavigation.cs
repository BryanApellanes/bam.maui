namespace Bam.Maui.Hosting;

/// <summary>
/// The moves every app makes: replace the window's root page, and push a page on top of the current one. An app's own
/// navigator builds its screen-specific moves on these. Each move fails with <see cref="AppWindowClosedException"/>
/// when there's no window, rather than doing nothing.
/// </summary>
public sealed class AppNavigation
{
    private readonly Func<Window?> _window;

    /// <summary>Creates the navigation over the app's first window.</summary>
    public AppNavigation()
        : this(FirstWindow)
    {
    }

    /// <summary>Creates the navigation.</summary>
    /// <param name="window">Gives the app's window, or null when there is none.</param>
    public AppNavigation(Func<Window?> window)
    {
        _window = window ?? throw new ArgumentNullException(nameof(window));
    }

    /// <summary>The app's window.</summary>
    /// <exception cref="AppWindowClosedException">There is no window.</exception>
    public Window Window => _window() ?? throw new AppWindowClosedException();

    /// <summary>Whether the app has a window now.</summary>
    public bool HasWindow => _window() is not null;

    /// <summary>Makes <paramref name="page"/> the window's root, replacing everything shown.</summary>
    /// <param name="page">The new root.</param>
    /// <returns>A completed task.</returns>
    /// <exception cref="AppWindowClosedException">There is no window.</exception>
    public Task ShowRootAsync(Page page)
    {
        ArgumentNullException.ThrowIfNull(page);
        Window.Page = page;
        return Task.CompletedTask;
    }

    /// <summary>Pushes <paramref name="page"/> on top of the window's root navigation page, so Back returns.</summary>
    /// <param name="page">The page to show.</param>
    /// <returns>A task that completes when it's shown.</returns>
    /// <exception cref="AppWindowClosedException">There is no window.</exception>
    /// <exception cref="InvalidOperationException">The window's root isn't a navigation page: the app's wiring is wrong, so
    /// it isn't reported as a closed window, which handlers end quietly on.</exception>
    public Task PushAsync(Page page)
    {
        ArgumentNullException.ThrowIfNull(page);
        INavigation navigation = (Window.Page as NavigationPage)?.Navigation
            ?? throw new InvalidOperationException("The window's root isn't a navigation page, so there's nothing to push onto.");
        return navigation.PushAsync(page);
    }

    /// <summary>The running app's first window, or null before it exists.</summary>
    /// <returns>The window.</returns>
    public static Window? FirstWindow()
    {
        // Bam.Application is also a namespace, so MAUI's Application is named in full.
        IReadOnlyList<Window>? windows = Microsoft.Maui.Controls.Application.Current?.Windows;
        return windows is { Count: > 0 } ? windows[0] : null;
    }
}
