using Bam.DependencyInjection;

namespace Bam.Maui.Hosting;

/// <summary>
/// What an app's registrations get from <see cref="BamMauiApp"/>: its checked settings, the framework registry, the
/// navigation host, and MAUI's builder for anything MAUI resolves (the app class and its constructor's arguments).
/// </summary>
/// <typeparam name="TSettings">The app's settings class.</typeparam>
public sealed class AppStartup<TSettings>
    where TSettings : class, IAppSettings
{
    internal AppStartup(TSettings settings, ServiceRegistry registry, AppNavigation navigation, MauiAppBuilder builder)
    {
        Settings = settings;
        Registry = registry;
        Navigation = navigation;
        Builder = builder;
    }

    /// <summary>The level's settings, already checked.</summary>
    public TSettings Settings { get; }

    /// <summary>The framework registry, holding the settings and the navigation host.</summary>
    public ServiceRegistry Registry { get; }

    /// <summary>The navigation host over the app's window.</summary>
    public AppNavigation Navigation { get; }

    /// <summary>MAUI's builder.</summary>
    public MauiAppBuilder Builder { get; }

    /// <summary>MAUI's services.</summary>
    public IServiceCollection Services => Builder.Services;
}
