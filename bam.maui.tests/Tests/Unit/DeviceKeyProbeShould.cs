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
    public void WorkOnTheFingerprintKeysANamedStepGives()
    {
        After.Setup(reg => reg.Set(new FakeNativeKeyPlatform()))
        .When<FakeNativeKeyPlatform>("creates the demo, biometry and current-set keys, signs, invalidates one, deletes, and asks for an unknown key", (platform, reg) =>
        {
            List<string> written = new List<string>();
            DeviceKeyProbe probe = new DeviceKeyProbe(new NativeDeviceKeyStore(platform, TimeProvider.System), written.Add);
            List<string> returned = new List<string>
            {
                Wait(probe.RunAsync("create")),
                Wait(probe.RunAsync("create:biometry")),
                Wait(probe.RunAsync("Create:CurrentSet")),
                Wait(probe.RunAsync("status:biometry")),
                Wait(probe.RunAsync("sign:biometry")),
            };
            platform.Failures["sign"] = new NativeKeyException(NativeKeyFailure.KeyInvalidated, "a new fingerprint");
            returned.Add(Wait(probe.RunAsync("sign:currentset")));
            platform.Failures.Remove("sign");
            returned.Add(Wait(probe.RunAsync("delete:currentset")));
            returned.Add(Wait(probe.RunAsync("status:currentset")));
            returned.Add(Wait(probe.RunAsync("status")));
            returned.Add(Wait(probe.RunAsync("sign:face")));
            List<DeviceKeyAccess> made = platform.Generated.Select(generated => generated.Policy.Access).ToList();
            return new NamedKeysOutcome(returned, made);
        })
        .TheTest
        .ShouldPass<NamedKeysOutcome>((because, outcome) =>
        {
            List<string> lines = outcome.Returned;
            because.ItsTrue($"the demo key keeps its plain step name: {lines[0]}", lines[0].StartsWith("probe create ok ", StringComparison.Ordinal));
            because.ItsTrue($"a biometry key is gated by any enrolled biometric: {lines[1]}", lines[1].StartsWith("probe create:biometry ok protection=StrongBox access=Biometry ", StringComparison.Ordinal));
            because.ItsTrue($"a current-set key is bound to the enrolled set, the key name read in any case: {lines[2]}", lines[2].StartsWith("probe create:currentset ok protection=StrongBox access=BiometryCurrentSet ", StringComparison.Ordinal));
            because.ItsTrue($"each is its own key ({string.Join(",", outcome.MadeWith)})", outcome.MadeWith.SequenceEqual(new[] { DeviceKeyAccess.BiometryOrDevicePasscode, DeviceKeyAccess.Biometry, DeviceKeyAccess.BiometryCurrentSet }));
            because.ItsTrue($"status names its key: {lines[3]}", lines[3].StartsWith("probe status:biometry ok ", StringComparison.Ordinal) && lines[3].EndsWith(" key=present", StringComparison.Ordinal));
            because.ItsTrue($"sign names its key: {lines[4]}", lines[4] == "probe sign:biometry ok verified=true");
            because.ItsTrue($"an invalidated key says so: {lines[5]}", lines[5] == "probe sign:currentset invalidated category=KeyInvalidated");
            because.ItsTrue($"deleting one key leaves the others: {lines[6]} / {lines[7]} / {lines[8]}", lines[6] == "probe delete:currentset ok existed=true"
                && lines[7].EndsWith(" key=absent", StringComparison.Ordinal) && lines[8].EndsWith(" key=present", StringComparison.Ordinal));
            because.ItsTrue($"an unknown key names the keys: {lines[9]}", lines[9] == "probe sign:face fail unknown-key keys=biometry,currentset");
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
            string noStore = Wait(new DeviceKeyProbe((IDeviceKeyStore?)null, written.Add).RunAsync("create"));
            Wait(probe.RunAsync("create"));
            string thrown = Wait(new DeviceKeyProbe(new ThrowingStore(), written.Add).RunAsync("status"));
            string unopened = Wait(new DeviceKeyProbe(() => throw new PlatformNotSupportedException("no keystore service"), written.Add).RunAsync("create"));
            platform.Failures["find"] = new NativeKeyException(NativeKeyFailure.Other, "keystore down");
            string broken = Wait(probe.RunAsync("status"));
            platform.Failures.Remove("find");
            platform.HasHardware = false;
            string unsupported = Wait(probe.RunAsync("status"));
            return new EdgeOutcome(unknown, missing, noStore, thrown, unopened, broken, unsupported, written.Count);
        })
        .TheTest
        .ShouldPass<EdgeOutcome>((because, outcome) =>
        {
            because.ItsTrue($"an unknown step names the steps, as one token: {outcome.Unknown}", outcome.Unknown == "probe attest_me_now fail unknown-step steps=status,create,sign,delete");
            because.ItsTrue($"no step at all: {outcome.Missing}", outcome.Missing == "probe none fail unknown-step steps=status,create,sign,delete");
            because.ItsTrue($"no key store: {outcome.NoStore}", outcome.NoStore == "probe create fail no-key-store");
            because.ItsTrue($"a store that throws still writes a line: {outcome.Thrown}", outcome.Thrown == "probe status fail exception=InvalidOperationException");
            because.ItsTrue($"so does one that can't be opened: {outcome.Unopened}", outcome.Unopened == "probe create fail exception=PlatformNotSupportedException");
            because.ItsTrue($"a keystore that fails isn't a missing key: {outcome.Broken}", outcome.Broken.StartsWith("probe status fail category=", StringComparison.Ordinal)
                && !outcome.Broken.Contains("key=absent", StringComparison.Ordinal));
            because.ItsTrue($"a device without hardware says why: {outcome.Unsupported}", outcome.Unsupported.StartsWith("probe status fail unsupported reason=", StringComparison.Ordinal)
                && !outcome.Unsupported.Substring("probe status fail unsupported reason=".Length).Contains(' '));
            because.ItsTrue($"every run wrote exactly one line ({outcome.Written})", outcome.Written == 8);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void RunStepsOneAtATimeInTheOrderTheyArrive()
    {
        After.Setup(reg => reg.Set(new FakeNativeKeyPlatform()))
        .When<FakeNativeKeyPlatform>("queues steps before the activity resumes, then sends a delete while a sign waits at the prompt", (platform, reg) =>
        {
            List<string> lines = new List<string>();
            PromptHeldStore store = new PromptHeldStore(new NativeDeviceKeyStore(platform, TimeProvider.System));
            DeviceKeyProbeQueue queue = new DeviceKeyProbeQueue(new DeviceKeyProbe(store, line =>
            {
                lock (lines)
                {
                    lines.Add(line);
                }
            }));
            queue.Enqueue("create");
            bool plainLaunch = queue.Enqueue(null);
            queue.Enqueue("sign");
            List<string> beforeStart = Snapshot(lines);
            queue.Open();
            queue.Open();
            store.PromptShown.Task.Wait(TimeSpan.FromSeconds(10));
            queue.Enqueue("delete");
            queue.Enqueue("status");
            Thread.Sleep(300);
            bool deleteDuringPrompt;
            lock (store.Calls)
            {
                deleteDuringPrompt = store.Calls.Contains("delete");
            }
            store.Prompt.SetResult();
            queue.IdleAsync().Wait(TimeSpan.FromSeconds(10));
            return new QueueOutcome(beforeStart, plainLaunch, deleteDuringPrompt, Snapshot(lines), store.Calls);
        })
        .TheTest
        .ShouldPass<QueueOutcome>((because, outcome) =>
        {
            because.ItsTrue("nothing runs before the activity can show a prompt", outcome.BeforeStart.Count == 0);
            because.ItsFalse("a plain launch adds no step", outcome.PlainLaunchAdded);
            because.ItsFalse("a delete sent during the prompt waits for the sign to finish", outcome.DeleteRanDuringPrompt);
            because.ItsTrue($"every step writes one line, in the order sent: {string.Join(" | ", outcome.Lines)}", outcome.Lines.Count == 4
                && outcome.Lines[0].StartsWith("probe create ok", StringComparison.Ordinal) && outcome.Lines[1] == "probe sign ok verified=true"
                && outcome.Lines[2] == "probe delete ok existed=true" && outcome.Lines[3].EndsWith(" key=absent", StringComparison.Ordinal));
            because.ItsTrue($"and the store saw them in that order: {string.Join(",", outcome.Calls)}", outcome.Calls.SequenceEqual(new[] { "create", "sign", "delete" }));
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void StartNoStepWhileTheAppCantShowAPrompt()
    {
        After.Setup(reg => reg.Set(new FakeNativeKeyPlatform()))
        .When<FakeNativeKeyPlatform>("opens the gate, closes it as the device locks, sends a step, then opens it again", (platform, reg) =>
        {
            List<string> lines = new List<string>();
            DeviceKeyProbeQueue queue = new DeviceKeyProbeQueue(new DeviceKeyProbe(new NativeDeviceKeyStore(platform, TimeProvider.System), line =>
            {
                lock (lines)
                {
                    lines.Add(line);
                }
            }));
            bool closedAtFirst = !queue.IsOpen;
            queue.Open();
            queue.Enqueue("status");
            queue.IdleAsync().Wait(TimeSpan.FromSeconds(10));
            int whileOpen = Snapshot(lines).Count;
            queue.Close();
            queue.Enqueue("create");
            Thread.Sleep(300);
            int whileClosed = Snapshot(lines).Count;
            bool generatedWhileClosed = platform.Generated.Count > 0;
            queue.Close();
            queue.Open();
            queue.IdleAsync().Wait(TimeSpan.FromSeconds(10));
            return new GateOutcome(closedAtFirst, whileOpen, whileClosed, generatedWhileClosed, Snapshot(lines));
        })
        .TheTest
        .ShouldPass<GateOutcome>((because, outcome) =>
        {
            because.ItsTrue("the gate starts closed", outcome.ClosedAtFirst);
            because.ItsTrue("a step sent while it's open runs", outcome.WhileOpen == 1);
            because.ItsTrue("a step sent after it closes doesn't start", outcome.WhileClosed == 1 && !outcome.GeneratedWhileClosed);
            because.ItsTrue($"and runs once it opens again: {string.Join(" | ", outcome.Lines)}", outcome.Lines.Count == 2 && outcome.Lines[1].StartsWith("probe create ok", StringComparison.Ordinal));
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    private static List<string> Snapshot(List<string> lines)
    {
        lock (lines)
        {
            return new List<string>(lines);
        }
    }

    private static TResult Wait<TResult>(Task<TResult> task) => task.GetAwaiter().GetResult();

    private sealed record ProbeOutcome(List<string> Returned, List<string> Written, string Prompt, bool KeptAfterInvalidated, bool AttestationChallenged);

    private sealed record NamedKeysOutcome(List<string> Returned, List<DeviceKeyAccess> MadeWith);

    private sealed record EdgeOutcome(string Unknown, string Missing, string NoStore, string Thrown, string Unopened, string Broken, string Unsupported, int Written);

    private sealed record GateOutcome(bool ClosedAtFirst, int WhileOpen, int WhileClosed, bool GeneratedWhileClosed, List<string> Lines);

    private sealed record QueueOutcome(List<string> BeforeStart, bool PlainLaunchAdded, bool DeleteRanDuringPrompt, List<string> Lines, List<string> Calls);

    // Every call throws, as a store whose platform layer leaks an exception would.
    private sealed class ThrowingStore : IDeviceKeyStore
    {
        public Task<DeviceKeyCapabilities> GetCapabilitiesAsync(CancellationToken cancellationToken = default) => throw new InvalidOperationException("boom");

        public Task<DeviceKeyResult<DeviceKeyInfo>> CreateAsync(DeviceKeyCreateRequest request, CancellationToken cancellationToken = default) => throw new InvalidOperationException("boom");

        public Task<DeviceKeyResult<DeviceKeySignature>> SignAsync(DeviceKeyId id, byte[] data, string? promptReason = null, CancellationToken cancellationToken = default) => throw new InvalidOperationException("boom");

        public Task<DeviceKeyResult<DeviceKeyInfo>> GetAsync(DeviceKeyId id, CancellationToken cancellationToken = default) => throw new InvalidOperationException("boom");

        public Task<DeviceKeyResult<IReadOnlyList<DeviceKeyInfo>>> ListAsync(string scope, CancellationToken cancellationToken = default) => throw new InvalidOperationException("boom");

        public Task<DeviceKeyResult<bool>> DeleteAsync(DeviceKeyId id, CancellationToken cancellationToken = default) => throw new InvalidOperationException("boom");
    }

    // Holds every signature at the "prompt" until the test lets it go, and records each call.
    private sealed class PromptHeldStore : IDeviceKeyStore
    {
        private readonly IDeviceKeyStore _inner;

        public PromptHeldStore(IDeviceKeyStore inner)
        {
            _inner = inner;
        }

        public TaskCompletionSource Prompt { get; } = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource PromptShown { get; } = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<string> Calls { get; } = new List<string>();

        public Task<DeviceKeyCapabilities> GetCapabilitiesAsync(CancellationToken cancellationToken = default) => _inner.GetCapabilitiesAsync(cancellationToken);

        public Task<DeviceKeyResult<DeviceKeyInfo>> CreateAsync(DeviceKeyCreateRequest request, CancellationToken cancellationToken = default)
        {
            Record("create");
            return _inner.CreateAsync(request, cancellationToken);
        }

        public async Task<DeviceKeyResult<DeviceKeySignature>> SignAsync(DeviceKeyId id, byte[] data, string? promptReason = null, CancellationToken cancellationToken = default)
        {
            Record("sign");
            PromptShown.TrySetResult();
            await Prompt.Task;
            return await _inner.SignAsync(id, data, promptReason, cancellationToken);
        }

        public Task<DeviceKeyResult<DeviceKeyInfo>> GetAsync(DeviceKeyId id, CancellationToken cancellationToken = default) => _inner.GetAsync(id, cancellationToken);

        public Task<DeviceKeyResult<IReadOnlyList<DeviceKeyInfo>>> ListAsync(string scope, CancellationToken cancellationToken = default) => _inner.ListAsync(scope, cancellationToken);

        public Task<DeviceKeyResult<bool>> DeleteAsync(DeviceKeyId id, CancellationToken cancellationToken = default)
        {
            Record("delete");
            return _inner.DeleteAsync(id, cancellationToken);
        }

        private void Record(string call)
        {
            lock (Calls)
            {
                Calls.Add(call);
            }
        }
    }
}
