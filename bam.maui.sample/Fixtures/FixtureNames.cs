using System.Text;

namespace Bam.Maui.Sample.Fixtures;

/// <summary>
/// The names the dev and test builds' fixture screens show (bam.maui#74): a letter under a stack of combining marks,
/// right-to-left device names, and scripts whose marks must stay intact.  Each has a key for choosing it.
/// </summary>
public static class FixtureNames
{
    private static readonly char[] StackedMarks = { '̶', '́', '҉' };

    /// <summary>Every fixture name, by key, in the order the passkey list shows them.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> All { get; } = new List<KeyValuePair<string, string>>
    {
        new KeyValuePair<string, string>("marks-20", Stacked(20)),
        new KeyValuePair<string, string>("marks-60", Stacked(60)),
        new KeyValuePair<string, string>("marks-127", Stacked(127)),
        new KeyValuePair<string, string>("marks-spacing", WithSpacingMarks(14)),
        new KeyValuePair<string, string>("rtl-hebrew", "הטלפון של דנה"),
        new KeyValuePair<string, string>("rtl-arabic", "هاتف سارة"),
        new KeyValuePair<string, string>("vietnamese", "Điện thoại của Hương".Normalize(NormalizationForm.FormD)),
        new KeyValuePair<string, string>("hebrew-niqqud", "בְּרֵאשִׁ֖ית"),
        new KeyValuePair<string, string>("devanagari", "राहुल का फ़ोन"),
    };

    /// <summary>The name for a key.</summary>
    /// <param name="key">A key from <see cref="All"/>.</param>
    /// <returns>The name, or null for an unknown key.</returns>
    public static string? Find(string? key)
    {
        foreach (KeyValuePair<string, string> name in All)
        {
            if (string.Equals(name.Key, key, StringComparison.Ordinal))
            {
                return name.Value;
            }
        }
        return null;
    }

    /// <summary>"Z" followed by <paramref name="runs"/> runs of 8 U+0301 and a spacing mark U+0903: marks that a count
    /// reset by a spacing mark would let through.</summary>
    /// <param name="runs">How many runs.</param>
    /// <returns>The name.</returns>
    public static string WithSpacingMarks(int runs)
    {
        StringBuilder name = new StringBuilder("Z", 1 + runs * 9);
        for (int i = 0; i < runs; i++)
        {
            name.Append('\u0301', 8).Append('\u0903');
        }
        return name.ToString();
    }

    /// <summary>"Z" followed by <paramref name="marks"/> combining marks, cycling through U+0336, U+0301 and U+0489.</summary>
    /// <param name="marks">How many marks to stack.</param>
    /// <returns>The name.</returns>
    public static string Stacked(int marks)
    {
        StringBuilder name = new StringBuilder("Z", marks + 1);
        for (int i = 0; i < marks; i++)
        {
            name.Append(StackedMarks[i % StackedMarks.Length]);
        }
        return name.ToString();
    }
}
