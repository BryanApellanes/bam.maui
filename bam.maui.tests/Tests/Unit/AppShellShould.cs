using System.Reflection;
using System.Text;
using Bam.DependencyInjection;
using Bam.Maui.Hosting;
using Bam.Test;

namespace Bam.Maui.Tests.Unit;

[UnitTestMenu("App Shell Should", Selector = "shell")]
public class AppShellShould : UnitTestMenuContainer
{
    public AppShellShould(ServiceRegistry serviceRegistry) : base(serviceRegistry) { }

    [UnitTest]
    public void ReadSettingsStrictly()
    {
        When.A<AppShellShould>("reads good settings, then settings with each kind of mistake", () => this, _ =>
        {
            TinySettings good = BundledSettings.Read<TinySettings>(Json("{\"applicationName\":\"Tiny (dev)\",\"mode\":\"Dark\"}"), "tiny.json");
            return new StrictOutcome(
                good.ApplicationName + "|" + good.Mode,
                Refusal("{\"applicationName\":\"Tiny\",\"secretKey\":\"s3cret-value\"}"),
                Refusal("{\"applicationName\":\"Tiny\",\"applicationName\":\"Other\"}"),
                Refusal("{\"applicationName\":\"Tiny\",\"mode\":1}"),
                Refusal("{\"applicationName\":\"Tiny\",}"),
                Refusal("null"),
                Missing());
        })
        .TheTest
        .ShouldPass<StrictOutcome>((because, _, outcome) =>
        {
            because.ItsTrue($"good settings read, with the enum by name ({outcome.Good})", outcome.Good == "Tiny (dev)|Dark");
            because.ItsTrue($"an unknown member is refused without its value ({outcome.Unknown})", outcome.Unknown.StartsWith("tiny.json is not valid", StringComparison.Ordinal) && outcome.Unknown.Contains("secretKey", StringComparison.Ordinal) && !outcome.Unknown.Contains("s3cret-value", StringComparison.Ordinal));
            because.ItsTrue($"a key given twice is refused ({outcome.Duplicate})", outcome.Duplicate.StartsWith("tiny.json is not valid", StringComparison.Ordinal));
            because.ItsTrue($"an enum given as a number is refused ({outcome.NumericEnum})", outcome.NumericEnum.StartsWith("tiny.json is not valid", StringComparison.Ordinal));
            because.ItsTrue($"a trailing comma is refused ({outcome.TrailingComma})", outcome.TrailingComma.StartsWith("tiny.json is not valid", StringComparison.Ordinal));
            because.ItsTrue($"an empty document is refused ({outcome.Empty})", outcome.Empty == "tiny.json is empty.");
            because.ItsTrue($"a missing resource says so ({outcome.Missing})", outcome.Missing == "InvalidOperationException: nothere.json is not embedded in the app.");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void TitleTheWindowAndOpenOnTheStartPage()
    {
        When.A<AppShellShould>("names and opens a tiny app, and one with a fixture first page", () => this, _ =>
        {
            TinyStart start = new TinyStart();
            TinyApp app = new TinyApp(start, new TinySettings { ApplicationName = "Tiny (test)" });
            FixtureApp fixture = new FixtureApp(start, new TinySettings { ApplicationName = "Tiny (dev)" });
            Window window = app.Open();
            Window fixtureWindow = fixture.Open();
            return new TitleOutcome(
                window.Title,
                window.Page is ContentPage { Title: "start" },
                fixtureWindow.Page is ContentPage { Title: "fixture" } && fixtureWindow.Title == "Tiny (dev)",
                Refused(() => BamApp.WindowTitle(new TinySettings { ApplicationName = " " })),
                Refused(() => BamApp.WindowTitle(new TinySettings { ApplicationName = "Tiny", Broken = true })));
        })
        .TheTest
        .ShouldPass<TitleOutcome>((because, _, outcome) =>
        {
            because.ItsTrue($"the window it creates is titled with the level's app name ({outcome.Title})", outcome.Title == "Tiny (test)");
            because.ItsTrue("the window opens on the start page", outcome.OpensOnStart);
            because.ItsTrue("an app can open its window on another page first, with the same title", outcome.FixtureFirst);
            because.ItsTrue($"a blank name is refused ({outcome.Blank})", outcome.Blank == "ArgumentException");
            because.ItsTrue($"settings that don't validate are refused ({outcome.Invalid})", outcome.Invalid == "ArgumentException");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void NavigateOnlyWhenThereIsAWindow()
    {
        When.A<AppShellShould>("moves with no window, then in a window, then pushes onto a page that can't take it", () => this, _ =>
        {
            AppNavigation none = new AppNavigation(() => null);
            string noRoot = Refused(() => none.ShowRootAsync(new ContentPage()).GetAwaiter().GetResult());
            string noPush = Refused(() => none.PushAsync(new ContentPage()).GetAwaiter().GetResult());

            Window window = new Window(new ContentPage());
            AppNavigation navigation = new AppNavigation(() => window);
            ContentPage home = new ContentPage { Title = "home" };
            navigation.ShowRootAsync(new NavigationPage(home)).GetAwaiter().GetResult();
            ContentPage next = new ContentPage { Title = "next" };
            navigation.PushAsync(next).GetAwaiter().GetResult();
            IReadOnlyList<Page> stack = ((NavigationPage)window.Page!).Navigation.NavigationStack;

            navigation.ShowRootAsync(new ContentPage()).GetAwaiter().GetResult();
            string plainRoot = Refused(() => navigation.PushAsync(new ContentPage()).GetAwaiter().GetResult());
            return new NavigationOutcome(none.HasWindow, noRoot, noPush, navigation.HasWindow, string.Join(",", stack.Select(page => page.Title)), plainRoot);
        })
        .TheTest
        .ShouldPass<NavigationOutcome>((because, _, outcome) =>
        {
            because.ItsTrue("with no window it says so", !outcome.NoneHasWindow);
            because.ItsTrue($"replacing the root fails ({outcome.NoRoot})", outcome.NoRoot == "AppWindowClosedException");
            because.ItsTrue($"so does pushing ({outcome.NoPush})", outcome.NoPush == "AppWindowClosedException");
            because.ItsTrue("with a window it says so", outcome.HasWindow);
            because.ItsTrue($"a push goes on top of the root, so Back returns ({outcome.Stack})", outcome.Stack == "home,next");
            because.ItsTrue($"a push onto a root that isn't a navigation page fails as a wiring mistake, not a closed window ({outcome.PlainRoot})", outcome.PlainRoot == "InvalidOperationException");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void StartASecondAppWithOnlyItsOwnParts()
    {
        When.A<AppShellShould>("prepares a tiny app on the shell, then one whose settings don't validate", () => this, _ =>
        {
            TinySettings settings = new TinySettings { ApplicationName = "Tiny (dev)" };
            AppNavigation navigation = new AppNavigation(() => null);
            int configured = 0;
            AppStartup<TinySettings> startup = BamMauiApp.Prepare<TinySettings, TinyApp>(settings, navigation, s =>
            {
                configured++;
                s.Services.AddSingleton<IAppStartPage>(new TinyStart());
            });
            List<Type> services = startup.Services.Select(descriptor => descriptor.ServiceType).ToList();
            // The built app is the second app itself, made by MAUI from the registrations.
            IApplication? application = startup.Builder.Build().Services.GetService<IApplication>();
            string built = application is TinyApp tiny ? "TinyApp|" + tiny.Title + "|" + (tiny.Open().Page as ContentPage)?.Title : application?.GetType().Name ?? "none";
            int badConfigured = 0;
            string bad = Refused(() => BamMauiApp.Prepare<TinySettings, TinyApp>(new TinySettings { ApplicationName = "Tiny", Broken = true }, navigation, _ => badConfigured++));
            return new StartupOutcome(
                configured,
                ReferenceEquals(startup.Settings, settings) && ReferenceEquals(startup.Navigation, navigation),
                ReferenceEquals(startup.Registry.Get<TinySettings>(), settings) && ReferenceEquals(startup.Registry.Get<IAppSettings>(), settings) && ReferenceEquals(startup.Registry.Get<AppNavigation>(), navigation),
                new[] { typeof(TinySettings), typeof(IAppSettings), typeof(AppNavigation), typeof(ServiceRegistry), typeof(IAppStartPage) }.All(services.Contains),
                bad,
                badConfigured,
                built);
        })
        .TheTest
        .ShouldPass<StartupOutcome>((because, _, outcome) =>
        {
            because.ItsTrue($"the app's registrations run once ({outcome.Configured})", outcome.Configured == 1);
            because.ItsTrue("they get the settings and the navigation host", outcome.GivenParts);
            because.ItsTrue("the framework registry holds the settings and the navigation host", outcome.RegistryHolds);
            because.ItsTrue("MAUI's services hold them, the registry and the app's own registration", outcome.ServicesHold);
            because.ItsTrue($"settings that don't validate stop it ({outcome.Bad})", outcome.Bad == "ArgumentException");
            because.ItsTrue("before the app's registrations run", outcome.BadConfigured == 0);
            because.ItsTrue($"the built app is the second app, titled and opening on its own start page ({outcome.Built})", outcome.Built == "TinyApp|Tiny (dev)|start");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    private static MemoryStream Json(string json) => new MemoryStream(Encoding.UTF8.GetBytes(json));

    private static string Refusal(string json)
    {
        try
        {
            BundledSettings.Read<TinySettings>(Json(json), "tiny.json");
            return "read";
        }
        catch (ArgumentException exception)
        {
            return exception.Message;
        }
    }

    private static string Missing()
    {
        try
        {
            BundledSettings.ReadBundled<TinySettings>(Assembly.GetExecutingAssembly(), "nothere.json");
            return "read";
        }
        catch (Exception exception)
        {
            return exception.GetType().Name + ": " + exception.Message;
        }
    }

    private static string Refused(Action action)
    {
        try
        {
            action();
            return "none";
        }
        catch (Exception exception)
        {
            return exception.GetType().Name;
        }
    }

    public enum TinyMode
    {
        Light,
        Dark,
    }

    private sealed class TinySettings : IAppSettings
    {
        public string ApplicationName { get; set; } = string.Empty;

        public TinyMode Mode { get; set; }

        [System.Text.Json.Serialization.JsonIgnore]
        public bool Broken { get; set; }

        public void Validate()
        {
            if (Broken)
            {
                throw new ArgumentException("broken");
            }
        }
    }

    private sealed class TinyStart : IAppStartPage
    {
        public Page StartPage() => new ContentPage { Title = "start" };
    }

    private sealed class TinyApp : BamApp
    {
        public TinyApp(IAppStartPage start, IAppSettings settings) : base(start, settings) { }

        public Window Open() => CreateWindow(null);
    }

    private sealed class FixtureApp : BamApp
    {
        public FixtureApp(IAppStartPage start, IAppSettings settings) : base(start, settings) { }

        public Window Open() => CreateWindow(null);

        protected override Page? FirstPage() => new ContentPage { Title = "fixture" };
    }

    private sealed record StrictOutcome(string Good, string Unknown, string Duplicate, string NumericEnum, string TrailingComma, string Empty, string Missing);

    private sealed record TitleOutcome(string Title, bool OpensOnStart, bool FixtureFirst, string Blank, string Invalid);

    private sealed record NavigationOutcome(bool NoneHasWindow, string NoRoot, string NoPush, bool HasWindow, string Stack, string PlainRoot);

    private sealed record StartupOutcome(int Configured, bool GivenParts, bool RegistryHolds, bool ServicesHold, string Bad, int BadConfigured, string Built);
}
