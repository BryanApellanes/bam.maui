using Bam.DependencyInjection;
using Bam.Maui.Passkeys;
using Bam.Test;

namespace Bam.Maui.Tests.Unit;

[UnitTestMenu("DisplayText Should", Selector = "dtxt")]
public class DisplayTextShould : UnitTestMenuContainer
{
    public DisplayTextShould(ServiceRegistry serviceRegistry) : base(serviceRegistry) { }

    [UnitTest]
    public void CleanServerTextForTheScreen()
    {
        After.Setup(reg => reg.Set(new List<string>()))
        .When<List<string>>("cleans each class of character a server could send in a name", (wrong, reg) =>
        {
            Expect(wrong, "null stays null", null, null);
            Expect(wrong, "empty is absent", "", null);
            Expect(wrong, "whitespace only is absent", " \t \u00A0 ", null);
            Expect(wrong, "a plain name is unchanged", "Pixel 8", "Pixel 8");
            Expect(wrong, "ends are trimmed", "  Pixel 8  ", "Pixel 8");
            Expect(wrong, "line feeds become one space", "Pixel\n\n\n8", "Pixel 8");
            Expect(wrong, "other control characters become a space", "Pixel\u0007\u001B8", "Pixel 8");
            Expect(wrong, "line and paragraph separators become a space", "Pixel\u20288\u2029", "Pixel 8");
            Expect(wrong, "a right-to-left override is dropped", "Ada\u202Egnp.exe", "Adagnp.exe");
            Expect(wrong, "zero-width characters are dropped", "Pi\u200Bxel\u200D 8\uFEFF", "Pixel 8");
            Expect(wrong, "a supplementary-plane format character (a tag) is dropped", "Pixel\U000E0041 8", "Pixel 8");
            Expect(wrong, "only invisible characters is absent", "\u200B\u202E\n", null);
            Expect(wrong, "letters outside Latin and emoji survive", "\u00DCn\u00EFc\u00F8d\u00E9 \u96FB\u8A71 \U0001F4F1", "\u00DCn\u00EFc\u00F8d\u00E9 \u96FB\u8A71 \U0001F4F1");
            Expect(wrong, "a zero-width joiner inside an emoji sequence is kept", "\U0001F468\u200D\U0001F469\u200D\U0001F467", "\U0001F468\u200D\U0001F469\u200D\U0001F467");
            Expect(wrong, "a zero-width non-joiner inside a Persian word is kept", "\u0645\u06CC\u200C\u062E\u0648\u0627\u0647\u0645", "\u0645\u06CC\u200C\u062E\u0648\u0627\u0647\u0645");
            Expect(wrong, "a joiner at either end or before a space is dropped", "\u200DAda\u200C Lovelace\u200D", "Ada Lovelace");
            Expect(wrong, "the tags of an emoji flag sequence are kept", "\U0001F3F4\U000E0067\U000E0062\U000E0065\U000E006E\U000E0067\U000E007F", "\U0001F3F4\U000E0067\U000E0062\U000E0065\U000E006E\U000E0067\U000E007F");
            Expect(wrong, "an Arabic number sign, which renders, is kept", "\u0600\u0661\u0662", "\u0600\u0661\u0662");
            Expect(wrong, "only combining marks is absent", "\u0301\u0336", null);
            Expect(wrong, "only blank-looking letters is absent", "\u3164 \uFFA0\u115F\u1160\u2800", null);
            Expect(wrong, "combining marks on a letter are not cleaned", "Z\u0336\u0336", "Z\u0336\u0336");
            Expect(wrong, "a joiner before a stray tag is dropped with it", "Ada\u200D\U000E0041", "Ada");
            Expect(wrong, "a joiner before a stray tag and a space is dropped", "Ada\u200C\U000E0041 Lovelace", "Ada Lovelace");
            Expect(wrong, "tags after a flag with no cancel tag are dropped", "\U0001F3F4\U000E0067\U000E0062", "\U0001F3F4");
            Expect(wrong, "a flag tag run over 32 tags is dropped", "\U0001F3F4" + string.Concat(Enumerable.Repeat("\U000E0061", 40)) + "\U000E007F", "\U0001F3F4");
            Expect(wrong, "a flag with only a cancel tag keeps no tags", "\U0001F3F4\U000E007F", "\U0001F3F4");
            Expect(wrong, "a flag tag run with a tag that is not a lowercase letter or digit is dropped", "\U0001F3F4\U000E0047\U000E0042\U000E007F", "\U0001F3F4");
            Expect(wrong, "the blank musical symbol is blank", "\U0001D159", null);
            string longest = new string('d', 128);
            Expect(wrong, "cleaning never lengthens", longest + "\n\n", longest);
            return string.Join("; ", wrong);
        })
        .TheTest
        .ShouldPass<string>((because, wrong) =>
        {
            because.ItsTrue("every case cleans as expected: " + wrong, wrong.Length == 0);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    private static void Expect(List<string> wrong, string name, string? input, string? expected)
    {
        string? actual = DisplayText.Clean(input);
        if (!string.Equals(actual, expected, StringComparison.Ordinal))
        {
            wrong.Add(name + " gave " + (actual is null ? "null" : "\"" + actual + "\""));
        }
        string? again = DisplayText.Clean(actual);
        if (!string.Equals(again, actual, StringComparison.Ordinal))
        {
            wrong.Add(name + " changed when cleaned twice");
        }
    }
}
