namespace Bam.Maui.Hosting;

/// <summary>
/// What the shell needs from an app's bundled settings. Each app keeps its own settings class, read with
/// <see cref="BundledSettings"/>, and implements this so the shell can name the window and check the settings at start-up.
/// </summary>
public interface IAppSettings
{
    /// <summary>The app's name for this level, such as "Passkey Sample (dev)", used as the window title.</summary>
    string ApplicationName { get; }

    /// <summary>Checks the settings, so a missing or malformed value fails at start-up instead of on first use.</summary>
    /// <exception cref="ArgumentException">A value is missing or malformed.</exception>
    void Validate();
}
