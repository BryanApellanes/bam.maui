using System.Globalization;
using Bam.DependencyInjection;
using Bam.Maui.Passkeys;
using Bam.Maui.Sample.Fixtures;
using Bam.Maui.Tests.TestClasses;
using Bam.Test;

namespace Bam.Maui.Tests.Unit;

/// <summary>The sample's fixture screens for checking how names render (bam.maui#74).</summary>
[UnitTestMenu("Sample Fixtures Should", Selector = "sfix")]
public class SampleFixturesShould : UnitTestMenuContainer
{
    public SampleFixturesShould(ServiceRegistry serviceRegistry) : base(serviceRegistry) { }

    [UnitTest]
    public void StackTheMarksTheCheckAsksFor()
    {
        After.Setup(reg => { })
        .When<object>("builds the stacked names and looks up each key", (_, reg) =>
        {
            List<int> marks = new List<int>();
            List<int> lengths = new List<int>();
            bool onlyMarksAfterTheLetter = true;
            foreach (string key in new[] { "marks-20", "marks-60", "marks-127" })
            {
                string name = FixtureNames.Find(key) ?? string.Empty;
                lengths.Add(name.Length);
                marks.Add(name.Count(c => CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark));
                onlyMarksAfterTheLetter &= name.Length > 0 && name[0] == 'Z' && name.Skip(1).All(c => c is '\u0336' or '\u0301' or '\u0489');
            }
            int distinctKeys = FixtureNames.All.Select(name => name.Key).Distinct(StringComparer.Ordinal).Count();
            int longest = FixtureNames.All.Max(name => name.Value.Length);
            return new NamesOutcome(marks, lengths, onlyMarksAfterTheLetter, distinctKeys, FixtureNames.All.Count, longest, FixtureNames.Find("nope"), FixtureNames.Find(null));
        })
        .TheTest
        .ShouldPass<NamesOutcome>((because, outcome) =>
        {
            because.ItsTrue($"20, 60 and 127 marks: {string.Join(",", outcome.Marks)}", outcome.Marks.SequenceEqual(new[] { 20, 60, 127 }));
            because.ItsTrue("each is Z plus its marks", outcome.Lengths.SequenceEqual(new[] { 21, 61, 128 }) && outcome.OnlyMarksAfterTheLetter);
            because.ItsTrue("every key is distinct", outcome.DistinctKeys == outcome.Count);
            because.ItsTrue("no name is over the 128-character name limit", outcome.Longest <= 128);
            because.ItsTrue("an unknown or missing key finds nothing", outcome.Unknown is null && outcome.Missing is null);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void ReadTheFixtureFromTheCommandLine()
    {
        After.Setup(reg => { })
        .When<object>("reads --fixture in its two forms, with no value, and absent", (_, reg) =>
        {
            return new ArgumentsOutcome(
                SampleFixtures.FromArguments(new[] { "app.exe", "--fixture", "list" }),
                SampleFixtures.FromArguments(new[] { "app.exe", "--fixture=approve-rtl-hebrew" }),
                SampleFixtures.FromArguments(new[] { "app.exe", "--fixture" }),
                SampleFixtures.FromArguments(new[] { "app.exe", "--other", "list" }),
                SampleFixtures.FromArguments(null),
                SampleFixtures.ApprovalName("approve-marks-127") == FixtureNames.Find("marks-127"),
                SampleFixtures.ApprovalName("approve-nope") is null,
                SampleFixtures.ApprovalName("marks-20") is null,
                SampleFixtures.ApprovalName(null) is null);
        })
        .TheTest
        .ShouldPass<ArgumentsOutcome>((because, outcome) =>
        {
            because.ItsTrue("--fixture <key> and --fixture=<key> both name it", outcome.Spaced == "list" && outcome.Joined == "approve-rtl-hebrew");
            because.ItsTrue("no value, another switch or no arguments name nothing", outcome.NoValue is null && outcome.Other is null && outcome.None is null);
            because.ItsTrue("approve-<name> asks about that name", outcome.ApproveNamed);
            because.ItsTrue("an unknown name, a bare name key or nothing asks about none", outcome.UnknownNone && outcome.BareNone && outcome.NullNone);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void ShowEveryNameInTheRealScreens()
    {
        After.Setup(reg => { })
        .When<object>("loads the list over the fixture client, then previews and approves a right-to-left device", (_, reg) =>
        {
            PasskeyConfiguration configuration = PasskeyClientFixture.ValidConfiguration();
            PasskeyManagementViewModel list = new PasskeyManagementViewModel(new FixturePasskeyClient(), configuration, new FakePasskeyNavigator());
            list.LoadAsync().GetAwaiter().GetResult();
            List<string> titles = list.Passkeys.Select(item => item.Title).ToList();
            string hebrew = FixtureNames.Find("rtl-hebrew")!;
            ApproveDeviceViewModel approval = new ApproveDeviceViewModel(new FixturePasskeyClient(), new FixtureDeviceLinkClient(hebrew), configuration, new FakePasskeyNavigator());
            approval.Code = SampleFixtures.Code;
            approval.CheckCodeCommand.ExecuteAsync().GetAwaiter().GetResult();
            string question = approval.PreviewName;
            approval.ApproveCommand.ExecuteAsync().GetAwaiter().GetResult();
            return new ScreensOutcome(titles, FixtureNames.All.Select(name => name.Value).ToList(), question, approval.OutcomeTitle, hebrew,
                SampleFixtures.ApprovalName("approve-rtl-hebrew") == hebrew);
        })
        .TheTest
        .ShouldPass<ScreensOutcome>((because, outcome) =>
        {
            because.ItsTrue($"the list shows every fixture name as the screens clean it: {outcome.Titles.Count} rows", outcome.Titles.SequenceEqual(outcome.Names.Select(name => DisplayText.Clean(name))));
            because.ItsTrue($"so the 127-mark name shows Z and 8 marks: {outcome.Titles[2].Length}", outcome.Titles[2].Length == 1 + DisplayText.MaxMarksPerCharacter);
            because.ItsTrue($"and the spacing-mark name too: {outcome.Titles[3].Length}", outcome.Titles[3].Length == 1 + DisplayText.MaxMarksPerCharacter);
            because.ItsTrue("and the other scripts are whole", outcome.Titles.Skip(4).SequenceEqual(outcome.Names.Skip(4)));
            because.ItsTrue($"the preview shows the device name whole and isolated, with its platform: {outcome.Question}", outcome.Question == "\u2068" + outcome.Hebrew + "\u2069 (\u2068Android\u2069)");
            because.ItsTrue($"and so does the approved title: {outcome.Approved}", outcome.Approved.Contains("\u2068" + outcome.Hebrew + "\u2069", StringComparison.Ordinal));
            because.ItsTrue("approve-<key> asks about that name", outcome.ApprovalNameMatches);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    private sealed record NamesOutcome(List<int> Marks, List<int> Lengths, bool OnlyMarksAfterTheLetter, int DistinctKeys, int Count, int Longest, string? Unknown, string? Missing);

    private sealed record ArgumentsOutcome(string? Spaced, string? Joined, string? NoValue, string? Other, string? None, bool ApproveNamed, bool UnknownNone, bool BareNone, bool NullNone);

    private sealed record ScreensOutcome(List<string> Titles, List<string> Names, string Question, string Approved, string Hebrew, bool ApprovalNameMatches);
}
