using Bam.DependencyInjection;
using Bam.Encryption.DeviceKeys;
using Bam.Maui.DeviceKeys;
using Bam.Maui.Sample;
using Bam.Maui.Tests.TestClasses;
using Bam.Test;

namespace Bam.Maui.Tests.Unit;

/// <summary>The sample's scriptable device-key probe for the CI emulator job (bam.maui#86), over the native store.</summary>
[UnitTestMenu("Device Key Probe Should", Selector = "dkpr")]
public class DeviceKeyProbeShould : UnitTestMenuContainer
{
    public DeviceKeyProbeShould(ServiceRegistry serviceRegistry) : base(serviceRegistry) { }

    [UnitTest]
    public void WriteOneLinePerStepForAJobToRead()
    {
        After.Setup(reg => reg.Set(new FakeNativeKeyPlatform()))
        .When<FakeNativeKeyPlatform>("runs status, create, sign, a cancelled sign, an invalidated sign and delete", (platform, reg) =>
        {
            List<string> written = new List<string>();
            DeviceKeyProbe probe = new DeviceKeyProbe(new NativeDeviceKeyStore(platform, TimeProvider.System), written.Add);
            List<string> returned = new List<string>
            {
                Wait(probe.RunAsync("status")),
                Wait(probe.RunAsync(" CREATE ")),
                Wait(probe.RunAsync("status")),
                Wait(probe.RunAsync("sign"))
            };
            string prompt = platform.LastPrompt ?? string.Empty;
            platform.Failures["sign"] = new NativeKeyException(NativeKeyFailure.Cancelled, "dismissed");
            returned.Add(Wait(probe.RunAsync("sign")));
            platform.Failures["sign"] = new NativeKeyException(NativeKeyFailure.KeyInvalidated, "lock screen cleared");
            returned.Add(Wait(probe.RunAsync("sign")));
            platform.Failures.Remove("sign");
            bool keptAfterInvalidated = !platform.Calls.Contains("delete");
            platform.SignatureOverride = new byte[] { 0x30, 0x06, 0x02, 0x01, 0x01, 0x02, 0x01, 0x01 };
            returned.Add(Wait(probe.RunAsync("sign")));
            platform.SignatureOverride = null;
            returned.Add(Wait(probe.RunAsync("delete")));
            returned.Add(Wait(probe.RunAsync("delete")));
            returned.Add(Wait(probe.RunAsync("sign")));
            return new ProbeOutcome(returned, written, prompt, keptAfterInvalidated, platform.Generated.Count > 0 && platform.Generated[0].Challenge is { Length: 32 });
        })
        .TheTest
        .ShouldPass<ProbeOutcome>((because, outcome) =>
        {
            List<string> lines = outcome.Returned;
            because.ItsTrue("every line returned is the line written, in order", lines.SequenceEqual(outcome.Written));
            because.ItsTrue("every line is 'probe <step> <outcome> <detail>'", lines.All(line => line.StartsWith("probe ", StringComparison.Ordinal) && line.Split(' ').Length >= 4));
            because.ItsTrue($"status before a key: {lines[0]}", lines[0].StartsWith("probe status ok best=StrongBox attestation=true", StringComparison.Ordinal) && lines[0].EndsWith(" key=absent", StringComparison.Ordinal));
            because.ItsTrue($"create reports protection, access and the attestation, made with a fresh challenge: {lines[1]}",
                lines[1].StartsWith("probe create ok protection=StrongBox access=BiometryOrDevicePasscode attestation=android-key certificates=2 fingerprint=", StringComparison.Ordinal)
                && outcome.AttestationChallenged);
            because.ItsTrue($"status after: {lines[2]}", lines[2].EndsWith(" key=present", StringComparison.Ordinal));
            because.ItsTrue($"sign asks the person and checks the signature: {lines[3]}", lines[3] == "probe sign ok verified=true" && outcome.Prompt.Length > 0);
            because.ItsTrue($"a dismissed prompt is cancelled: {lines[4]}", lines[4] == "probe sign cancelled category=Cancelled");
            because.ItsTrue($"a removed key is invalidated: {lines[5]}", lines[5] == "probe sign invalidated category=KeyInvalidated");
            because.ItsTrue("and the probe leaves deleting it to the job", outcome.KeptAfterInvalidated);
            because.ItsTrue($"a signature that doesn't verify fails: {lines[6]}", lines[6] == "probe sign fail verified=false");
            because.ItsTrue($"delete, then delete again: {lines[7]} / {lines[8]}", lines[7] == "probe delete ok existed=true" && lines[8] == "probe delete ok existed=false");
            because.ItsTrue($"sign with no key fails: {lines[9]}", lines[9] == "probe sign fail category=KeyNotFound");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void AlwaysWriteALineEvenWhenItCantRun()
    {
        After.Setup(reg => reg.Set(new FakeNativeKeyPlatform()))
        .When<FakeNativeKeyPlatform>("asks for unknown steps, runs on a device with no store or no hardware, and meets a platform exception", (platform, reg) =>
        {
            List<string> written = new List<string>();
            DeviceKeyProbe probe = new DeviceKeyProbe(new NativeDeviceKeyStore(platform, TimeProvider.System), written.Add);
            string unknown = Wait(probe.RunAsync("attest me now"));
            string missing = Wait(probe.RunAsync(null));
            string noStore = Wait(new DeviceKeyProbe(null, written.Add).RunAsync("create"));
            Wait(probe.RunAsync("create"));
            platform.RawFailures["sign"] = new InvalidOperationException("boom");
            string thrown = Wait(probe.RunAsync("sign"));
            platform.RawFailures.Remove("sign");
            platform.HasHardware = false;
            string unsupported = Wait(probe.RunAsync("status"));
            return new EdgeOutcome(unknown, missing, noStore, thrown, unsupported, written.Count);
        })
        .TheTest
        .ShouldPass<EdgeOutcome>((because, outcome) =>
        {
            because.ItsTrue($"an unknown step names the steps, as one token: {outcome.Unknown}", outcome.Unknown == "probe attest_me_now fail unknown-step steps=status,create,sign,delete");
            because.ItsTrue($"no step at all: {outcome.Missing}", outcome.Missing == "probe none fail unknown-step steps=status,create,sign,delete");
            because.ItsTrue($"no key store: {outcome.NoStore}", outcome.NoStore == "probe create fail no-key-store");
            because.ItsTrue($"a platform exception still writes a failed line: {outcome.Thrown}", outcome.Thrown.StartsWith("probe sign fail ", StringComparison.Ordinal));
            because.ItsTrue($"a device without hardware says why: {outcome.Unsupported}", outcome.Unsupported.StartsWith("probe status fail unsupported reason=", StringComparison.Ordinal)
                && !outcome.Unsupported.Substring("probe status fail unsupported reason=".Length).Contains(' '));
            because.ItsTrue("every run wrote exactly one line", outcome.Written == 6);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    private static TResult Wait<TResult>(Task<TResult> task) => task.GetAwaiter().GetResult();

    private sealed record ProbeOutcome(List<string> Returned, List<string> Written, string Prompt, bool KeptAfterInvalidated, bool AttestationChallenged);

    private sealed record EdgeOutcome(string Unknown, string Missing, string NoStore, string Thrown, string Unsupported, int Written);
}
