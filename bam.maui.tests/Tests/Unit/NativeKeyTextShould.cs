using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Bam.DependencyInjection;
using Bam.Test;

namespace Bam.Maui.Tests.Unit;

/// <summary>
/// The native key adapters never put an OS exception's own text in a NativeKeyException (bam.maui#103).  That message
/// becomes the DeviceKeyError.Message a caller logs, and OS text can quote the native key name, which embeds the scope (an
/// account or derived handle).  The adapters run only on a device, so this reads their source.
/// </summary>
[UnitTestMenu("NativeKeyText Should", Selector = "nktx")]
public class NativeKeyTextShould : UnitTestMenuContainer
{
    public NativeKeyTextShould(ServiceRegistry serviceRegistry) : base(serviceRegistry) { }

    [UnitTest]
    public void KeepOsExceptionTextOutOfNativeKeyExceptions()
    {
        After.Setup(reg => reg.Set(new SourceRoot(DeviceKeysSource())))
        .When<SourceRoot>("reads every NativeKeyException the device-key adapters construct", (root, reg) =>
        {
            List<string> leaks = new List<string>();
            int expected = 0;
            int read = 0;
            foreach (string file in Directory.EnumerateFiles(root.Path, "*.cs", SearchOption.AllDirectories))
            {
                if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
                {
                    continue;
                }

                string text = File.ReadAllText(file);
                expected += Regex.Matches(text, Regex.Escape(Construction)).Count;
                int at = text.IndexOf(Construction, StringComparison.Ordinal);
                while (at >= 0)
                {
                    List<string>? arguments = Arguments(text, at + Construction.Length);
                    if (arguments is not null)
                    {
                        read++;
                        string? leak = Leak(arguments);
                        if (leak is not null)
                        {
                            leaks.Add($"{Path.GetFileName(file)}: {leak}");
                        }
                    }

                    at = text.IndexOf(Construction, at + Construction.Length, StringComparison.Ordinal);
                }
            }

            return new TextOutcome(expected, read, leaks);
        })
        .TheTest
        .ShouldPass<TextOutcome>((because, outcome) =>
        {
            because.ItsTrue($"the adapters' constructions were found ({outcome.Expected})", outcome.Expected > 20);
            because.ItsTrue($"every construction was read ({outcome.Read} of {outcome.Expected})", outcome.Read == outcome.Expected);
            because.ItsTrue($"none passes an exception's own text: {string.Join(" | ", outcome.Leaks)}", outcome.Leaks.Count == 0);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void CatchTheUsualWaysOfPuttingTheTextBack()
    {
        After.Setup(reg => reg.Set(new SourceRoot(string.Empty)))
        .When<SourceRoot>("reads constructions that leak and ones that don't", (root, reg) =>
        {
            string[] leaking =
            {
                "new NativeKeyException(f, \"x: \" + ex.Message, ex);",
                "new NativeKeyException(f, \"x: \" + ex.LocalizedMessage, ex);",
                "new NativeKeyException(f, \"x: \" + ex, ex);",
                "new NativeKeyException(f, $\"x: {ex}\", ex);",
                "new NativeKeyException(f, \"x: \" + ex.ToString(), ex);",
                "new NativeKeyException(f, \"x: \" + ex.Cause, ex);",
                "new NativeKeyException(f, \"a; b, (c): \" + ex.Message, ex);",
                "new NativeKeyException(f, \"x: \" + error.LocalizedDescription);",
            };
            string[] safe =
            {
                "new NativeKeyException(f, \"x: \" + ex.GetType().Name, ex);",
                "new NativeKeyException(f, \"a; b, (c) \\\"q\\\": fixed\", ex);",
                "new NativeKeyException(NativeKeyFailure.Other, \"fixed\");",
            };
            List<string> missed = leaking.Where(c => Leak(Arguments(c, Construction.Length) ?? new List<string>()) is null).ToList();
            List<string> flagged = safe.Where(c => Arguments(c, Construction.Length) is null || Leak(Arguments(c, Construction.Length)!) is not null).ToList();
            return new SampleOutcome(missed, flagged);
        })
        .TheTest
        .ShouldPass<SampleOutcome>((because, outcome) =>
        {
            because.ItsTrue($"every leaking form is caught: {string.Join(" | ", outcome.Missed)}", outcome.Missed.Count == 0);
            because.ItsTrue($"no safe form is flagged: {string.Join(" | ", outcome.Flagged)}", outcome.Flagged.Count == 0);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    private const string Construction = "new NativeKeyException(";

    // A message built in a local variable first isn't seen; that is this source scan's limit.
    private static string? Leak(List<string> arguments)
    {
        for (int i = 0; i < arguments.Count; i++)
        {
            string argument = arguments[i].Trim();
            // The trailing inner exception is allowed: it isn't copied into the message.
            if (i == arguments.Count - 1 && i > 1 && argument == "ex")
            {
                continue;
            }

            if (Regex.IsMatch(argument, @"\.(Message|LocalizedMessage|Description|LocalizedDescription)\b")
                || Regex.IsMatch(argument, @"\bex\b(?!\.GetType\(\)\.Name)"))
            {
                return argument;
            }
        }

        return null;
    }

    // The top-level arguments of the call whose opening parenthesis ends at start, or null if it isn't closed.  Strings
    // (plain, interpolated and verbatim) and nested brackets are skipped, so a ';', ',' or ')' inside them doesn't count.
    private static List<string>? Arguments(string text, int start)
    {
        List<string> arguments = new List<string>();
        int depth = 0;
        int begin = start;
        int i = start;
        while (i < text.Length)
        {
            char c = text[i];
            if (c == '"')
            {
                bool verbatim = i > 0 && (text[i - 1] == '@' || (text[i - 1] == '$' && i > 1 && text[i - 2] == '@'));
                i++;
                while (i < text.Length)
                {
                    if (verbatim && text[i] == '"' && i + 1 < text.Length && text[i + 1] == '"') { i += 2; continue; }
                    if (!verbatim && text[i] == '\\') { i += 2; continue; }
                    if (text[i] == '"') { break; }
                    i++;
                }
            }
            else if (c == '\'')
            {
                i++;
                while (i < text.Length && text[i] != '\'')
                {
                    i += text[i] == '\\' ? 2 : 1;
                }
            }
            else if (c == '(' || c == '[' || c == '{')
            {
                depth++;
            }
            else if (c == ')' || c == ']' || c == '}')
            {
                if (depth == 0)
                {
                    arguments.Add(text.Substring(begin, i - begin));
                    return arguments;
                }

                depth--;
            }
            else if (c == ',' && depth == 0)
            {
                arguments.Add(text.Substring(begin, i - begin));
                begin = i + 1;
            }

            i++;
        }

        return null;
    }

    // bam.maui.devicekeys, found from this file's own path (the tests run from the build output folder).
    private static string DeviceKeysSource([CallerFilePath] string thisFile = "")
    {
        DirectoryInfo? directory = new FileInfo(thisFile).Directory;
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "bam.maui.devicekeys")))
        {
            directory = directory.Parent;
        }

        return directory is null ? string.Empty : Path.Combine(directory.FullName, "bam.maui.devicekeys");
    }

    private sealed record SourceRoot(string Path);

    private sealed record TextOutcome(int Expected, int Read, List<string> Leaks);

    private sealed record SampleOutcome(List<string> Missed, List<string> Flagged);
}
