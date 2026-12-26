using System.Reflection;
using Bam.DependencyInjection;

namespace Bam.Maui.Hosting;

/// <summary>
/// Starts an app on the shell: reads the level's bundled settings and checks them, makes the framework registry and the
/// navigation host, registers them with MAUI, runs the app's own registrations, and builds the MAUI app. An app's
/// <c>MauiProgram.CreateMauiApp</c> is one call to <see cref="Create{TSettings, TApp}"/>.
/// </summary>
public static class BamMauiApp
{
    /// <summary>Builds the app.</summary>
    /// <typeparam name="TSettings">The app's settings class.</typeparam>
    /// <typeparam name="TApp">The app class, which MAUI creates with its constructor's arguments from the services.</typeparam>
    /// <param name="assembly">The app's assembly, holding the settings.</param>
    /// <param name="settingsResource">The settings resource's name.</param>
    /// <param name="configure">The app's own registrations.</param>
    /// <returns>The MAUI app.</returns>
    /// <exception cref="InvalidOperationException">The settings aren't embedded.</exception>
    /// <exception cref="ArgumentException">The settings aren't valid.</exception>
    public static MauiApp Create<TSettings, TApp>(Assembly assembly, string settingsResource, Action<AppStartup<TSettings>> configure)
        where TSettings : class, IAppSettings
        where TApp : Microsoft.Maui.Controls.Application
    {
        TSettings settings = BundledSettings.ReadBundled<TSettings>(assembly, settingsResource);
        return Prepare<TSettings, TApp>(settings, new AppNavigation(), configure).Builder.Build();
    }

    /// <summary>Does everything <see cref="Create{TSettings, TApp}"/> does except building the app.</summary>
    /// <typeparam name="TSettings">The app's settings class.</typeparam>
    /// <typeparam name="TApp">The app class.</typeparam>
    /// <param name="settings">The level's settings.</param>
    /// <param name="navigation">The navigation host.</param>
    /// <param name="configure">The app's own registrations.</param>
    /// <returns>The start-up, with the app's registrations made.</returns>
    /// <exception cref="ArgumentException">The settings aren't valid.</exception>
    public static AppStartup<TSettings> Prepare<TSettings, TApp>(TSettings settings, AppNavigation navigation, Action<AppStartup<TSettings>> configure)
        where TSettings : class, IAppSettings
        where TApp : Microsoft.Maui.Controls.Application
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(navigation);
        ArgumentNullException.ThrowIfNull(configure);
        // Checked before anything is registered, so bad settings stop the app at its first line.
        BamApp.WindowTitle(settings);

        ServiceRegistry registry = new ServiceRegistry();
        registry.For<TSettings>().Use(settings);
        registry.For<IAppSettings>().Use(settings);
        registry.For<AppNavigation>().Use(navigation);

        MauiAppBuilder builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<TApp>();
        builder.Services.AddSingleton(settings);
        builder.Services.AddSingleton<IAppSettings>(settings);
        builder.Services.AddSingleton(navigation);
        builder.Services.AddSingleton(registry);

        AppStartup<TSettings> startup = new AppStartup<TSettings>(settings, registry, navigation, builder);
        configure(startup);
        return startup;
    }
}
