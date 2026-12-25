using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;

namespace Bam.Maui.Sample;

/// <summary>The sample's Android activity.</summary>
[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop, ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
#if BAM_SAMPLE_PROBE
    // Dev and test builds only (bam.maui#86): `adb shell am start -n <package>/<activity> --es probe <step>` runs one
    // device-key step without signing in and writes its line to logcat under DeviceKeyProbe.LogTag.  Steps queue and
    // run one at a time (DeviceKeyProbeQueue), and only while this window has focus: the signing prompt can't show
    // behind the lock screen, and an activity is briefly resumed there, so resuming isn't enough.
    private static readonly DeviceKeyProbeQueue Probes = new DeviceKeyProbeQueue(
        new DeviceKeyProbe(DeviceKeyDemo.ForThisDevice, line => Android.Util.Log.Info(DeviceKeyProbe.LogTag, line)));

    /// <inheritdoc />
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        bool fresh = savedInstanceState is null && Intent is { } launch && !launch.Flags.HasFlag(ActivityFlags.LaunchedFromHistory);
        if (fresh)
        {
            // `--es fixture <key>` opens a fixture screen (bam.maui#74); the window is created during base.OnCreate.
            Fixtures.SampleFixtures.Requested = Intent!.GetStringExtra(Fixtures.SampleFixtures.Extra);
        }
        base.OnCreate(savedInstanceState);
        if (fresh)
        {
            // A task reopened from Recents comes back with its original intent; its step has already run.
            Probes.Enqueue(Intent!.GetStringExtra(DeviceKeyProbe.Extra));
        }
    }

    /// <inheritdoc />
    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        Probes.Enqueue(intent?.GetStringExtra(DeviceKeyProbe.Extra));
        if (intent?.GetStringExtra(Fixtures.SampleFixtures.Extra) is string fixture)
        {
            (Microsoft.Maui.Controls.Application.Current as SampleApp)?.ShowFixture(fixture);
        }
    }

    /// <inheritdoc />
    public override void OnWindowFocusChanged(bool hasFocus)
    {
        base.OnWindowFocusChanged(hasFocus);
        if (hasFocus)
        {
            Probes.Open();
        }
        else
        {
            Probes.Close();
        }
    }
#endif
}
