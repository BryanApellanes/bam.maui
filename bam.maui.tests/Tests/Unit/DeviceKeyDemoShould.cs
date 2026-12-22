using Bam.DependencyInjection;
using Bam.Encryption.DeviceKeys;
using Bam.Maui.DeviceKeys;
using Bam.Maui.Sample;
using Bam.Maui.Tests.TestClasses;
using Bam.Test;

namespace Bam.Maui.Tests.Unit;

/// <summary>The sample's device-key demo over real stores (bam.maui#27).</summary>
[UnitTestMenu("Device Key Demo Should", Selector = "dkdm")]
public class DeviceKeyDemoShould : UnitTestMenuContainer
{
    public DeviceKeyDemoShould(ServiceRegistry serviceRegistry) : base(serviceRegistry) { }

    [UnitTest]
    public void MakeSignCheckAndDeleteAKeyInTheHardwareStore()
    {
        After.Setup(reg => reg.Set(new FakeNativeKeyPlatform()))
        .When<FakeNativeKeyPlatform>("runs the demo over the native store", (platform, reg) =>
        {
            DeviceKeyDemo demo = new DeviceKeyDemo(new NativeDeviceKeyStore(platform, TimeProvider.System));
            Wait(demo.LoadAsync());
            string before = demo.Status;
            Wait(demo.CreateAsync());
            string created = demo.Status;
            DeviceKeyAccess access = platform.Generated[0].Policy.Access;
            bool signed = Wait(demo.SignAsync());
            string signedStatus = demo.Status;
            string prompt = platform.LastPrompt ?? string.Empty;

            DeviceKeyDemo reopened = new DeviceKeyDemo(new NativeDeviceKeyStore(platform, TimeProvider.System));
            Wait(reopened.LoadAsync());
            bool reopenedHasKey = reopened.Key?.Fingerprint == demo.Key?.Fingerprint;

            platform.SignatureOverride = Wait(new NativeDeviceKeyStore(platform, TimeProvider.System).SignAsync(new DeviceKeyId(DeviceKeyDemo.Scope, DeviceKeyDemo.Alias), new byte[] { 1 })).Value!.Der;
            bool wrongVerified = Wait(demo.SignAsync());
            platform.SignatureOverride = null;

            platform.Failures["sign"] = new NativeKeyException(NativeKeyFailure.KeyInvalidated, "gone");
            Wait(demo.SignAsync());
            string invalidated = demo.Status;
            bool keyDropped = demo.Key is null;
            platform.Failures.Remove("sign");
            // The disabled key still held the alias; the demo cleared it, so a new key can be made.
            Wait(demo.CreateAsync());
            bool remade = demo.Key is not null && demo.Status.StartsWith("Key made", StringComparison.Ordinal);

            Wait(reopened.DeleteAsync());

            // The OS removes the key while the page is closed: opening it again clears the key and lets a new one be made.
            DeviceKeyDemo earlier = new DeviceKeyDemo(new NativeDeviceKeyStore(platform, TimeProvider.System));
            Wait(earlier.LoadAsync());
            Wait(earlier.CreateAsync());
            platform.Drop(NativeKeyAlias.For(new DeviceKeyId(DeviceKeyDemo.Scope, DeviceKeyDemo.Alias)));
            DeviceKeyDemo after = new DeviceKeyDemo(new NativeDeviceKeyStore(platform, TimeProvider.System));
            Wait(after.LoadAsync());
            string loadStatus = after.Status;
            Wait(after.CreateAsync());
            bool remadeAfterLoad = after.Key is not null;
            return new DemoOutcome(before, created, access, signed, signedStatus, prompt, reopenedHasKey, wrongVerified, invalidated, keyDropped && remade, reopened.Key is null, reopened.Status, loadStatus, remadeAfterLoad);
        })
        .TheTest
        .ShouldPass<DemoOutcome>((because, outcome) =>
        {
            because.ItsTrue("it offers StrongBox before a key exists: " + outcome.Before, outcome.Before.Contains("StrongBox", StringComparison.Ordinal));
            because.ItsTrue("the key asks for biometry or the passcode", outcome.Access == DeviceKeyAccess.BiometryOrDevicePasscode);
            because.ItsTrue("it says where the key lives: " + outcome.Created, outcome.Created == "Key made in a separate secure chip (StrongBox).");
            because.ItsTrue("the signature checks out against the public key", outcome.Signed && outcome.SignedStatus.StartsWith("Signed, and", StringComparison.Ordinal));
            because.ItsTrue("the system prompt says what is being signed", outcome.Prompt == "Sign the sample's challenge");
            because.ItsTrue("the key is found again on a fresh page", outcome.ReopenedHasKey);
            because.ItsTrue("a signature over something else doesn't check out", !outcome.WrongVerified);
            because.ItsTrue("an invalidated key says to make a new one, is dropped, and a new one can be made", outcome.Invalidated.Contains("Make a new one", StringComparison.Ordinal) && outcome.KeyDropped);
            because.ItsTrue("delete removes it", outcome.Deleted && outcome.DeletedStatus == "Key deleted.");
            because.ItsTrue("a key removed while the page was closed is reported and cleared: " + outcome.LoadStatus, outcome.LoadStatus.Contains("Make a new one", StringComparison.Ordinal) && outcome.RemadeAfterLoad);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void FallBackToAnUngatedKeyAndExplainADeviceWithNone()
    {
        After.Setup(reg => reg.Set(new FakeNativeKeyPlatform { SupportedAccess = new[] { DeviceKeyAccess.None } }))
        .When<FakeNativeKeyPlatform>("runs the demo over hardware with no user authentication, then over none", (platform, reg) =>
        {
            DeviceKeyDemo demo = new DeviceKeyDemo(new NativeDeviceKeyStore(platform, TimeProvider.System));
            Wait(demo.LoadAsync());
            Wait(demo.CreateAsync());
            DeviceKeyAccess? access = demo.Key?.Access;
            int attempts = platform.Generated.Count;
            bool signed = Wait(demo.SignAsync());

            DeviceKeyDemo none = new DeviceKeyDemo(null);
            Wait(none.LoadAsync());
            Wait(none.CreateAsync());
            bool noneSigned = Wait(none.SignAsync());

            DeviceKeyDemo unsupported = new DeviceKeyDemo(new NativeDeviceKeyStore(new FakeNativeKeyPlatform { HasHardware = false }, TimeProvider.System));
            Wait(unsupported.LoadAsync());
            return new FallbackOutcome(access, attempts, signed, none.IsSupported, none.Status, noneSigned, none.Key is null, unsupported.IsSupported, unsupported.Status);
        })
        .TheTest
        .ShouldPass<FallbackOutcome>((because, outcome) =>
        {
            because.ItsTrue("a store that can't gate keys still makes one", outcome.Access == DeviceKeyAccess.None && outcome.Attempts == 1 && outcome.Signed);
            because.ItsTrue("no store means nothing to do", !outcome.NoneSupported && outcome.NoneStatus == "This device has no key store." && !outcome.NoneSigned && outcome.NoneKeyless);
            because.ItsTrue("no hardware says why: " + outcome.UnsupportedStatus, !outcome.UnsupportedSupported && outcome.UnsupportedStatus.Contains("no hardware", StringComparison.Ordinal));
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    private static TResult Wait<TResult>(Task<TResult> task) => task.GetAwaiter().GetResult();

    private static void Wait(Task task) => task.GetAwaiter().GetResult();

    private sealed record DemoOutcome(string Before, string Created, DeviceKeyAccess Access, bool Signed, string SignedStatus, string Prompt, bool ReopenedHasKey, bool WrongVerified,
        string Invalidated, bool KeyDropped, bool Deleted, string DeletedStatus, string LoadStatus, bool RemadeAfterLoad);

    private sealed record FallbackOutcome(DeviceKeyAccess? Access, int Attempts, bool Signed, bool NoneSupported, string NoneStatus, bool NoneSigned, bool NoneKeyless, bool UnsupportedSupported, string UnsupportedStatus);
}
