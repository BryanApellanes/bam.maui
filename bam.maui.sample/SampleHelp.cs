namespace Bam.Maui.Sample;

/// <summary>
/// Where the sample's "Move passkeys between password managers" link goes: the platform's own passkey guidance
/// (bam.maui#40).  The platforms move passkeys between managers themselves (the FIDO credential exchange), and none has
/// a page on just that yet, so the link goes to each one's passkey help.  Running as a credential provider is
/// threeheadz-tracker#78.
/// </summary>
public static class SampleHelp
{
    /// <summary>Apple's passkey guidance.</summary>
    public const string Apple = "https://support.apple.com/en-us/102195";

    /// <summary>Google's passkey guidance.</summary>
    public const string Google = "https://support.google.com/accounts/answer/13548313";

    /// <summary>Microsoft's passkey guidance.</summary>
    public const string Microsoft = "https://support.microsoft.com/en-us/windows/passkeys-in-windows-301c8944-5ea2-452b-9886-97e4d2ef4422";

    /// <summary>The link's text.</summary>
    public const string MovePasskeysLabel = "Move passkeys between password managers";

    /// <summary>The guidance for a platform.</summary>
    /// <param name="platform">The device's platform.</param>
    /// <returns>Apple's page on iOS and Mac, Microsoft's on Windows, otherwise Google's.</returns>
    public static Uri PasskeyGuidance(DevicePlatform platform)
    {
        if (platform == DevicePlatform.iOS || platform == DevicePlatform.MacCatalyst || platform == DevicePlatform.macOS)
        {
            return new Uri(Apple);
        }
        return new Uri(platform == DevicePlatform.WinUI ? Microsoft : Google);
    }
}
