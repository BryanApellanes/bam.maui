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
            int constructed = 0;
            foreach (string file in Directory.EnumerateFiles(root.Path, "*.cs", SearchOption.AllDirectories))
            {
                if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") || file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
                {
                    continue;
                }

                string text = File.ReadAllText(file);
                // Each construction up to the end of its statement, so a message split across lines is still read.
                foreach (Match construction in Regex.Matches(text, @"new NativeKeyException\((?<arguments>[^;]*)\)\s*;", RegexOptions.Singleline))
                {
                    constructed++;
                    if (Regex.IsMatch(construction.Groups["arguments"].Value, @"\.(Message|LocalizedDescription|Description)\b"))
                    {
                        leaks.Add($"{Path.GetFileName(file)}: {construction.Value.Replace(Environment.NewLine, " ")}");
                    }
                }
            }

            return new TextOutcome(constructed, leaks);
        })
        .TheTest
        .ShouldPass<TextOutcome>((because, outcome) =>
        {
            because.ItsTrue($"the adapters' constructions were found ({outcome.Constructed})", outcome.Constructed > 20);
            because.ItsTrue($"none passes an exception's own text: {string.Join(" | ", outcome.Leaks)}", outcome.Leaks.Count == 0);
        })
        .SoBeHappy()
        .UnlessItFailed();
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

    private sealed record TextOutcome(int Constructed, List<string> Leaks);
}
