using System.Globalization;
using System.Text;

namespace Bam.Maui.Passkeys;

/// <summary>
/// The one cleaning rule for text a server sends that the screens show as-is: a passkey's name and device, the
/// signed-in display name, and a device link's device name, platform and warning (bam.maui#69).  Labels are plain
/// text, so there is nothing to inject, but control characters can stretch a row and bidi or zero-width characters
/// can make a name read differently from what it is, which matters most where a person checks a name before
/// approving a device.  Identifiers (handles, ids, URLs) are never cleaned: they have to match exactly.
/// </summary>
internal static class DisplayText
{
    /// <summary>
    /// Cleans <paramref name="text"/> for display.  Control characters and line or paragraph separators become a space;
    /// format characters (Unicode Cf: bidi controls, zero-width characters, tags) are dropped; runs of whitespace
    /// collapse to one space; the result is trimmed.  Cleaning only ever shortens the text, so a length limit checked
    /// on the raw value still holds.
    /// </summary>
    /// <param name="text">The text as the server sent it, or null.</param>
    /// <returns>The cleaned text, or null when it is null or nothing visible is left.</returns>
    public static string? Clean(string? text)
    {
        if (text is null)
        {
            return null;
        }
        StringBuilder cleaned = new StringBuilder(text.Length);
        bool pendingSpace = false;
        foreach (Rune rune in text.EnumerateRunes())
        {
            UnicodeCategory category = Rune.GetUnicodeCategory(rune);
            if (category == UnicodeCategory.Format)
            {
                continue;
            }
            if (Rune.IsWhiteSpace(rune) || category is UnicodeCategory.Control or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                pendingSpace = cleaned.Length > 0;
                continue;
            }
            if (pendingSpace)
            {
                cleaned.Append(' ');
                pendingSpace = false;
            }
            cleaned.Append(rune.ToString());
        }
        return cleaned.Length == 0 ? null : cleaned.ToString();
    }
}
