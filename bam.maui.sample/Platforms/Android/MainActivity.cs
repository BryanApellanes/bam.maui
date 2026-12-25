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
    // device-key step without signing in and writes its line to logcat under DeviceKeyProbe.LogTag.  The step runs
    // once the activity is resumed, because the signing prompt needs a resumed activity to show over.
    private string? _pendingProbe;

    /// <inheritdoc />
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        _pendingProbe = savedInstanceState is null ? Intent?.GetStringExtra(DeviceKeyProbe.Extra) : null;
    }

    /// <inheritdoc />
    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        _pendingProbe = intent?.GetStringExtra(DeviceKeyProbe.Extra);
    }

    /// <inheritdoc />
    protected override void OnPostResume()
    {
        base.OnPostResume();
        string? step = _pendingProbe;
        _pendingProbe = null;
        if (step is not null)
        {
            DeviceKeyProbe probe = new DeviceKeyProbe(DeviceKeyDemo.ForThisDevice(), line => Android.Util.Log.Info(DeviceKeyProbe.LogTag, line));
            _ = probe.RunAsync(step);
        }
    }
#endif
}
