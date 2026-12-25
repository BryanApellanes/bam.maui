using Bam.Maui.Passkeys;

namespace Bam.Maui.Sample.Fixtures;

/// <summary>
/// The dev and test builds' fixture screens (bam.maui#74): the real passkey list and device-approval screens, fed
/// fixture names instead of a backend, so how a name renders can be checked and screenshotted on any device.
/// <list type="bullet">
/// <item><c>list</c>: the passkey list, one row per name in <see cref="FixtureNames"/>.</item>
/// <item><c>approve-&lt;name key&gt;</c>, such as <c>approve-rtl-hebrew</c>: the approval screen asking about a device
/// with that name.  Tap Approve to see the approved title.</item>
/// </list>
/// Android: <c>adb shell am start -n &lt;package&gt;/&lt;activity&gt; --es fixture list</c>.  Windows: run the app with
/// <c>--fixture list</c>.
/// </summary>
public static class SampleFixtures
{
    /// <summary>The intent extra (Android) that names a fixture screen.</summary>
    public const string Extra = "fixture";

    /// <summary>The command-line switch (Windows) that names a fixture screen.</summary>
    public const string Switch = "--fixture";

    /// <summary>The code the approval fixture fills in and checks.</summary>
    public const string Code = "FIXTURE1";

    private const string ApprovePrefix = "approve-";

    /// <summary>The fixture screen the app was started with, if any; the window opens on it.</summary>
    public static string? Requested { get; set; }

    /// <summary>The fixture named after <see cref="Switch"/> in a command line.</summary>
    /// <param name="arguments">The command line's arguments.</param>
    /// <returns>The fixture's key, or null when there is none.</returns>
    public static string? FromArguments(IReadOnlyList<string>? arguments)
    {
        if (arguments is null)
        {
            return null;
        }
        for (int i = 0; i < arguments.Count; i++)
        {
            string argument = arguments[i];
            if (string.Equals(argument, Switch, StringComparison.Ordinal))
            {
                return i + 1 < arguments.Count ? arguments[i + 1] : null;
            }
            if (argument.StartsWith(Switch + "=", StringComparison.Ordinal))
            {
                return argument.Substring(Switch.Length + 1);
            }
        }
        return null;
    }

    /// <summary>Whether a key names a fixture screen.</summary>
    /// <param name="key">The key.</param>
    /// <returns>True for <c>list</c> and for <c>approve-</c> followed by a fixture name's key.</returns>
    public static bool IsKnown(string? key)
    {
        return string.Equals(key, "list", StringComparison.Ordinal) || ApprovalName(key) is not null;
    }

    /// <summary>The device name an approval fixture asks about.</summary>
    /// <param name="key">The fixture's key.</param>
    /// <returns>The name, or null when the key isn't an approval fixture.</returns>
    public static string? ApprovalName(string? key)
    {
        return key is not null && key.StartsWith(ApprovePrefix, StringComparison.Ordinal) ? FixtureNames.Find(key.Substring(ApprovePrefix.Length)) : null;
    }

    /// <summary>Builds a fixture screen.</summary>
    /// <param name="key">The fixture's key; see <see cref="IsKnown"/>.</param>
    /// <param name="configuration">The level's passkey configuration, for the screens' wording and branding.</param>
    /// <param name="navigator">The sample's navigation.</param>
    /// <returns>The screen in a navigation page, or null for an unknown key.</returns>
    public static Page? Page(string? key, PasskeyConfiguration configuration, IPasskeyNavigator navigator)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(navigator);
        PasskeyTheme theme = new PasskeyTheme(configuration.Branding);
        FixturePasskeyClient client = new FixturePasskeyClient();
        if (string.Equals(key, "list", StringComparison.Ordinal))
        {
            PasskeyManagementViewModel list = new PasskeyManagementViewModel(client, configuration, navigator);
            return new NavigationPage(new PasskeyManagementPage(new PasskeyManagementView(list, theme)));
        }
        if (ApprovalName(key) is not string deviceName)
        {
            return null;
        }
        ApproveDeviceViewModel approval = new ApproveDeviceViewModel(client, new FixtureDeviceLinkClient(deviceName), configuration, navigator);
        ApproveDevicePage page = new ApproveDevicePage(new ApproveDeviceView(approval, theme));
        page.Appearing += CheckCodeOnce;
        return new NavigationPage(page);

        void CheckCodeOnce(object? sender, EventArgs e)
        {
            page.Appearing -= CheckCodeOnce;
            approval.Code = Code;
            _ = approval.CheckCodeCommand.ExecuteAsync();
        }
    }
}
