namespace Bam.Maui.Passkeys;

/// <summary>
/// Decides whether a device-link ticket's <see cref="DeviceLinkTicket.UserCode"/> may be shown on the new device
/// (bam.maui#81).  The person reads the code out or types it on the approving device, so only a code made of ASCII
/// letters, digits and '-', at most <see cref="MaxLength"/> characters, is shown: no bidi control can reorder it, no
/// look-alike letter can hide in it, and every character can be typed on any keyboard.
/// </summary>
public static class DeviceLinkCode
{
    /// <summary>The longest code shown.</summary>
    public const int MaxLength = 32;

    /// <summary>True when <paramref name="code"/> can be shown and typed as is.</summary>
    /// <param name="code">The code the backend sent, or null.</param>
    /// <returns>Whether the screen may show it.</returns>
    public static bool IsShowable(string? code)
    {
        return code is not null && code.Length > 0 && code.Length <= MaxLength
            && code.All(character => char.IsAsciiLetterOrDigit(character) || character == '-');
    }
}
