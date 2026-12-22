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
    }
}
