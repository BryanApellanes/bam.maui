using System.Globalization;
using System.Text;

namespace Bam.Maui.Passkeys;

/// <summary>
/// The one cleaning rule for text a server sends that the screens show as-is: a passkey's name and device, the
/// signed-in display name, and a device link's device name, platform and warning (bam.maui#69).  Labels are plain
/// text, so there is nothing to inject, but control characters can stretch a row and bidi or zero-width characters
/// can make a name read differently from its characters, which matters most where a person checks a name before
/// approving a device.  Identifiers (handles, ids, URLs) are never cleaned: they have to match exactly.  Look-alike
/// letters are not cleaned, and combining marks only lose what is past <see cref="MaxMarksPerCharacter"/> on one letter.
/// </summary>
internal static class DisplayText
{
    private const int ZeroWidthNonJoiner = 0x200C;
    private const int ZeroWidthJoiner = 0x200D;
    private const int WavingBlackFlag = 0x1F3F4;
    private const int FirstTag = 0xE0020;
    private const int CancelTag = 0xE007F;
    private const int MaxFlagTags = 32;

    /// <summary>
    /// The most combining marks (Unicode Mn, Me and Mc) kept on one character (bam.maui#74).  Windows draws each mark
    /// past the few a font stacks as its own dotted circle, so a letter carrying 127 marks becomes a line of circles that
    /// wraps a passkey row and runs off the edge of the approval question.  A spacing mark (Mc) extends the character too,
    /// so it counts and doesn't start a new run.  Writing stays within 8: Vietnamese uses 2, Hebrew with points and
    /// cantillation up to 5, an Indic syllable restarts at each consonant, and the longest Tibetan stacks (Sanskrit seed
    /// syllables) use exactly 8.
    /// </summary>
    internal const int MaxMarksPerCharacter = 8;

    /// <summary>
    /// Cleans <paramref name="text"/> for display.
    /// <list type="bullet">
    /// <item>Control characters, whitespace and line or paragraph separators become one space; the result is trimmed.</item>
    /// <item>Format characters (Unicode Cf: bidi controls, zero-width spaces, the byte-order mark, tags) are dropped,
    /// except where they are part of what is written: a zero-width joiner or non-joiner between two kept characters
    /// (emoji sequences, Persian and Indic spelling), the tags of an emoji flag sequence (U+1F3F4, then 1 to 31 tag letters or digits, U+E0061-E007A or U+E0030-E0039, and the cancel tag U+E007F), and
    /// the prepended concatenation marks that render visibly (U+0600-0605, U+06DD, U+070F, U+0890-0891, U+08E2,
    /// U+110BD, U+110CD).</item>
    /// <item>Combining marks (Unicode Mn, Me and Mc) past <see cref="MaxMarksPerCharacter"/> in a row on one character
    /// are dropped, before the format rule above, so a joiner is never kept next to a dropped mark.  A format character
    /// neither ends nor adds to the run.</item>
    /// <item>A result with nothing visible in it (only marks, or only blank-looking letters such as the Hangul fillers
    /// U+115F, U+1160, U+3164, U+FFA0, the blank braille pattern U+2800 or U+1D159) is absent.</item>
    /// </list>
    /// Cleaning only ever shortens the text, so a length limit checked on the raw value still holds.
    /// </summary>
    /// <param name="text">The text as the server sent it, or null.</param>
    /// <returns>The cleaned text, or null when it is null or nothing visible is left.</returns>
    public static string? Clean(string? text)
    {
        if (text is null)
        {
            return null;
        }
        // Marks past the cap go first, so the rest of the rules (a joiner needs a kept character after it) see only what
        // is shown, and cleaning twice gives what cleaning once did.
        List<Rune> runes = new List<Rune>(text.Length);
        int marks = 0;
        foreach (Rune rune in text.EnumerateRunes())
        {
            UnicodeCategory category = Rune.GetUnicodeCategory(rune);
            if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.SpacingCombiningMark)
            {
                if (++marks > MaxMarksPerCharacter)
                {
                    continue;
                }
            }
            else if (category != UnicodeCategory.Format)
            {
                marks = 0;
            }
            runes.Add(rune);
        }
        StringBuilder cleaned = new StringBuilder(text.Length);
        bool pendingSpace = false;
        bool visible = false;
        Rune? last = null;
        for (int index = 0; index < runes.Count; index++)
        {
            Rune rune = runes[index];
            if (IsSpace(rune))
            {
                pendingSpace = cleaned.Length > 0;
                last = null;
                continue;
            }
            if (Rune.GetUnicodeCategory(rune) == UnicodeCategory.Format && !KeepsFormat(runes, index, last))
            {
                continue;
            }
            if (pendingSpace)
            {
                cleaned.Append(' ');
                pendingSpace = false;
            }
            cleaned.Append(rune.ToString());
            visible |= IsVisible(rune);
            last = rune;
        }
        return visible ? cleaned.ToString() : null;
    }

    private static bool IsSpace(Rune rune)
    {
        return Rune.IsWhiteSpace(rune)
            || Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;
    }

    // Whether a format character at index is part of what is written: a joiner between two kept characters, a tag
    // continuing an emoji flag sequence, or a prepended concatenation mark that renders.
    private static bool KeepsFormat(List<Rune> runes, int index, Rune? last)
    {
        int value = runes[index].Value;
        if (value is ZeroWidthJoiner or ZeroWidthNonJoiner)
        {
            return last is Rune before && IsJoinable(before) && NextKept(runes, index) is Rune after
                && Rune.GetUnicodeCategory(after) != UnicodeCategory.Format;
        }
        if (value is >= FirstTag and <= CancelTag)
        {
            // Contiguous only: the rune right before must be the flag (and the run must end it) or a tag that was kept.
            return index > 0 && last is Rune before && before.Equals(runes[index - 1])
                && (before.Value is >= FirstTag and < CancelTag || (before.Value == WavingBlackFlag && EndsFlag(runes, index)));
        }
        return value is (>= 0x0600 and <= 0x0605) or 0x06DD or 0x070F or 0x0890 or 0x0891 or 0x08E2 or 0x110BD or 0x110CD;
    }

    // Whether the tags from index on form a flag sequence's tail: 1 to MaxFlagTags - 1 tag letters or digits, then the cancel tag.
    private static bool EndsFlag(List<Rune> runes, int index)
    {
        for (int next = index; next < runes.Count && next - index < MaxFlagTags; next++)
        {
            int value = runes[next].Value;
            if (value == CancelTag)
            {
                return next > index;
            }
            if (value is not ((>= 0xE0061 and <= 0xE007A) or (>= 0xE0030 and <= 0xE0039)))
            {
                return false;
            }
        }
        return false;
    }

    // The next rune after index that isn't a joiner, or null at the end or a space: what a joiner would join to.
    private static Rune? NextKept(List<Rune> runes, int index)
    {
        for (int next = index + 1; next < runes.Count; next++)
        {
            Rune rune = runes[next];
            if (IsSpace(rune))
            {
                return null;
            }
            if (rune.Value is ZeroWidthJoiner or ZeroWidthNonJoiner)
            {
                continue;
            }
            return rune;
        }
        return null;
    }

    private static bool IsJoinable(Rune rune)
    {
        return Rune.GetUnicodeCategory(rune) != UnicodeCategory.Format || rune.Value is >= FirstTag and <= CancelTag;
    }

    private static bool IsVisible(Rune rune)
    {
        if (rune.Value is 0x115F or 0x1160 or 0x3164 or 0xFFA0 or 0x2800 or 0x1D159)
        {
            return false;
        }
        return Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark
            or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.Format);
    }
}
