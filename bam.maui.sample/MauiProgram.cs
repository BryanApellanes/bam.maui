using Bam.DependencyInjection;
using Bam.Maui.Accounts;
using Bam.Maui.Hosting;
using Bam.Maui.Passkeys;

namespace Bam.Maui.Sample;

/// <summary>Builds the sample app on the shell (bam.maui#30): the passkey client and screens, then the navigation between them.</summary>
public static class MauiProgram
{
    /// <summary>Creates the app.</summary>
    /// <returns>The MAUI app.</returns>
    public static MauiApp CreateMauiApp() => BamMauiApp.Create<SampleSettings, SampleApp>(typeof(SampleSettings).Assembly, SampleSettings.ResourceName, Register);

    // The sample's own registrations: the shell has already read and checked the settings.
    private static void Register(AppStartup<SampleSettings> startup)
    {
        SampleSettings settings = startup.Settings;
        PasskeyConfiguration configuration = settings.ToConfiguration();
        ServiceRegistry registry = startup.Registry;
        registry.AddHttpPasskeyBackend(configuration, settings.ToBackendOptions());
        SampleNavigator navigator = new SampleNavigator(registry, startup.Navigation, AccountPageFactory(settings, registry));
        startup.Services.AddBamPasskeys(registry, configuration);
        startup.Services.AddBamPasskeyUi(registry, navigator);
        startup.Services.AddSingleton(navigator);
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
}
