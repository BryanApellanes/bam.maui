using Bam.DependencyInjection;
using Bam.Maui.Accounts;
using Bam.Maui.Passkeys;

namespace Bam.Maui.Sample;

/// <summary>Builds the sample app: settings, then the passkey client and screens, then the navigation between them.</summary>
public static class MauiProgram
{
    /// <summary>Creates the app.</summary>
    /// <returns>The MAUI app.</returns>
    public static MauiApp CreateMauiApp()
    {
        SampleSettings settings = SampleSettings.ReadBundled();
        PasskeyConfiguration configuration = settings.ToConfiguration();

        ServiceRegistry registry = new ServiceRegistry();
        registry.AddHttpPasskeyBackend(configuration, settings.ToBackendOptions());
        SampleNavigator navigator = new SampleNavigator(registry, CurrentWindow, AccountPageFactory(settings, registry));

        MauiAppBuilder builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<SampleApp>();
        builder.Services.AddBamPasskeys(registry, configuration);
        builder.Services.AddBamPasskeyUi(registry, navigator);
        builder.Services.AddSingleton(navigator);
        builder.Services.AddSingleton(settings);
        return builder.Build();
    }

    // The Account tab over this device's stores (bam.maui#119), or null when the settings name no level. One tab for the
    // app's life, so its one-operation-at-a-time rule holds across visits.
    private static Func<Page>? AccountPageFactory(SampleSettings settings, ServiceRegistry registry)
    {
        if (settings.AccountLevel is not ProcessModes level)
        {
            return null;
        }
        Lazy<AccountTab> tab = new Lazy<AccountTab>(() => SampleAccounts.Tab(
            level,
            new MauiSecureValueStore(SecureStorage.Default),
            new DirectoryAppFileStore(Path.Combine(FileSystem.AppDataDirectory, SampleAccounts.FolderName)),
            DeviceKeyDemo.ForThisDevice(),
            ThisDeviceKind()));
        return () => new AccountPage(tab.Value, registry.Get<PasskeyTheme>());
    }

    private static DeviceKind ThisDeviceKind()
    {
        DeviceIdiom idiom = DeviceInfo.Current.Idiom;
        if (idiom == DeviceIdiom.Phone)
        {
            return DeviceKind.Phone;
        }
        if (idiom == DeviceIdiom.Tablet)
        {
            return DeviceKind.Tablet;
        }
        return idiom == DeviceIdiom.Desktop ? DeviceKind.Computer : DeviceKind.Device;
    }

    private static Window? CurrentWindow()
    {
        // Bam.Application is also a namespace, so MAUI's Application is named in full.
        IReadOnlyList<Window>? windows = Microsoft.Maui.Controls.Application.Current?.Windows;
        return windows is { Count: > 0 } ? windows[0] : null;
    }
}
