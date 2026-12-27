using System.Security.Cryptography;
using System.Text;
using Bam.Encryption.DeviceKeys;

namespace Bam.Maui.Sample;

/// <summary>
/// A scriptable run of the sample's device-key steps for the CI emulator job (bam.maui#86, bam.maui#48): one step per
/// trigger, one line per step, <c>probe &lt;step&gt; &lt;outcome&gt; &lt;detail&gt;</c>, so a job that drives the
/// device's prompt with adb can read what happened from logcat.  It uses the demo's key (<see cref="DeviceKeyDemo"/>)
/// and needs no sign-in.  Only dev and test builds reach it: MainActivity starts it under <c>BAM_SAMPLE_PROBE</c>,
/// which a prod build doesn't define.
/// </summary>
/// <remarks>
/// Outcomes are <c>ok</c>, <c>fail</c>, <c>cancelled</c> (the person dismissed the prompt) and <c>invalidated</c> (the
/// device removed the key, as it does when the lock screen is cleared).  Details are space-separated
/// <c>key=value</c> pairs with no spaces inside a value.  Nothing secret is written: the fingerprint is of the public
/// key.  Unlike the demo, a step never deletes the key behind the job's back; the job runs <c>delete</c> itself.
/// </remarks>
public sealed class DeviceKeyProbe
{
    /// <summary>The logcat tag every line is written under.</summary>
    public const string LogTag = "BamProbe";

    /// <summary>The intent extra that names the step.</summary>
    public const string Extra = "probe";

    /// <summary>The steps, in the order a job usually runs them.</summary>
    public static readonly IReadOnlyList<string> Steps = new[] { "status", "create", "sign", "delete" };

    /// <summary>
    /// The keys a step can name after a colon, as <c>create:currentset</c> (bam.maui#49).  With none, a step uses the
    /// demo's key, gated by biometry or the device passcode where the device can.  <c>biometry</c> is a key gated by any
    /// enrolled biometric (<see cref="DeviceKeyAccess.Biometry"/>), which survives a new enrolment;
    /// <c>currentset</c> is gated by the biometrics enrolled when it was made (<see cref="DeviceKeyAccess.BiometryCurrentSet"/>),
    /// which the device invalidates when one is added.  Both need a biometric enrolled before <c>create</c>.
    /// </summary>
    public static readonly IReadOnlyList<string> Keys = new[] { "biometry", "currentset" };

    private readonly Func<IDeviceKeyStore?> _openStore;
    private readonly Action<string> _write;
    private IDeviceKeyStore? _store;
    private bool _opened;

    /// <summary>Creates the probe over a store.</summary>
    /// <param name="store">The device's key store, or null on a device with none.</param>
    /// <param name="write">Where each line goes: logcat on Android, a list in tests.</param>
    public DeviceKeyProbe(IDeviceKeyStore? store, Action<string> write) : this(() => store, write)
    {
    }

    /// <summary>Creates the probe over a store it opens at its first step, so a failure opening it is a line too.</summary>
    /// <param name="openStore">Opens the device's key store; returns null on a device with none.</param>
    /// <param name="write">Where each line goes: logcat on Android, a list in tests.</param>
    public DeviceKeyProbe(Func<IDeviceKeyStore?> openStore, Action<string> write)
    {
        ArgumentNullException.ThrowIfNull(openStore);
        ArgumentNullException.ThrowIfNull(write);
        _openStore = openStore;
        _write = write;
    }

    /// <summary>Runs one step and writes its line.</summary>
    /// <param name="step">The step's name, as given to the intent extra.</param>
    /// <returns>The line written.</returns>
    public async Task<string> RunAsync(string? step)
    {
        string name = (step ?? string.Empty).Trim().ToLowerInvariant();
        string line;
        try
        {
            line = await RunStepAsync(name);
        }
        catch (Exception ex)
        {
            // A job reading logcat must always get a line, never a silent crash.
            line = Line(name, "fail", "exception=" + Token(ex.GetType().Name));
        }
        _write(line);
        return line;
    }

    private async Task<string> RunStepAsync(string name)
    {
        int colon = name.IndexOf(':');
        string step = colon < 0 ? name : name.Substring(0, colon);
        string key = colon < 0 ? string.Empty : name.Substring(colon + 1);
        if (!Steps.Contains(step))
        {
            return Line(name.Length == 0 ? "none" : Token(name), "fail", "unknown-step steps=" + string.Join(",", Steps));
        }
        if (key.Length > 0 && !Keys.Contains(key))
        {
            return Line(Token(name), "fail", "unknown-key keys=" + string.Join(",", Keys));
        }
        ProbeKey probeKey = ProbeKey.For(key);
        if (!_opened)
        {
            _store = _openStore();
            _opened = true;
        }
        if (_store is null)
        {
            return Line(probeKey.Step(step), "fail", "no-key-store");
        }
        DeviceKeyCapabilities capabilities = await _store.GetCapabilitiesAsync();
        if (!capabilities.IsSupported)
        {
            return Line(probeKey.Step(step), "fail", "unsupported reason=" + Token(capabilities.Reason ?? "none"));
        }
        return step switch
        {
            "status" => await StatusAsync(capabilities, probeKey),
            "create" => await CreateAsync(capabilities, probeKey),
            "sign" => await SignAsync(probeKey),
            _ => await DeleteAsync(probeKey)
        };
    }

    private async Task<string> StatusAsync(DeviceKeyCapabilities capabilities, ProbeKey probeKey)
    {
        string step = probeKey.Step("status");
        DeviceKeyResult<DeviceKeyInfo> found = await _store!.GetAsync(probeKey.Id);
        string key;
        if (found.Succeeded && found.Value is not null)
        {
            key = "present";
        }
        else if (found.Error?.Category == DeviceKeyErrorCategory.KeyNotFound)
        {
            key = "absent";
        }
        else if (found.Error?.Category == DeviceKeyErrorCategory.KeyInvalidated)
        {
            key = "invalidated";
        }
        else
        {
            // A keystore that fails isn't "no key": a job checking key=absent after delete must not pass on it.
            return Failed(step, found.Error);
        }
        return Line(step, "ok", "best=" + capabilities.Protection + " attestation=" + capabilities.SupportsAttestation.ToString().ToLowerInvariant()
            + " access=" + string.Join(",", capabilities.SupportedAccess) + " key=" + key);
    }

    private async Task<string> CreateAsync(DeviceKeyCapabilities capabilities, ProbeKey probeKey)
    {
        string step = probeKey.Step("create");
        // The demo's key is gated per use where the device can (Android 11 and later); the lowest protection is
        // accepted, so the line reports what the device gives rather than failing on an emulator's software keystore.
        DeviceKeyAccess access = probeKey.Access
            ?? (capabilities.SupportedAccess.Contains(DeviceKeyAccess.BiometryOrDevicePasscode) ? DeviceKeyAccess.BiometryOrDevicePasscode : DeviceKeyAccess.None);
        DeviceKeyResult<DeviceKeyInfo> created = await _store!.CreateAsync(new DeviceKeyCreateRequest
        {
            Scope = probeKey.Id.Scope,
            Alias = probeKey.Id.Alias,
            Access = access,
            MinimumProtection = DeviceKeyProtection.Software,
            AttestationChallenge = capabilities.SupportsAttestation ? RandomNumberGenerator.GetBytes(32) : null
        });
        if (!created.Succeeded || created.Value is null)
        {
            return Failed(step, created.Error);
        }
        // The store attests only when it makes the key, so the attestation is reported here; an emulator's chain
        // roots in a software attestation key, so a job checks protection, never StrongBox.
        DeviceKeyAttestation? attestation = created.Value.Attestation;
        string attested = attestation is null || attestation.Certificates.Count == 0
            ? "attestation=none"
            : "attestation=" + Token(attestation.Format) + " certificates=" + attestation.Certificates.Count;
        return Line(step, "ok", "protection=" + created.Value.Protection + " access=" + created.Value.Access + " " + attested
            + " fingerprint=" + Token(created.Value.Fingerprint));
    }

    private async Task<string> SignAsync(ProbeKey probeKey)
    {
        string step = probeKey.Step("sign");
        DeviceKeyResult<DeviceKeyInfo> found = await _store!.GetAsync(probeKey.Id);
        if (!found.Succeeded || found.Value is null)
        {
            return Failed(step, found.Error);
        }
        byte[] challenge = Encoding.UTF8.GetBytes(DeviceKeyDemo.ChallengeTag + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)));
        DeviceKeyResult<DeviceKeySignature> signed = await _store.SignAsync(probeKey.Id, challenge, "Sign the probe's challenge");
        if (!signed.Succeeded || signed.Value is null)
        {
            return Failed(step, signed.Error);
        }
        // The signature is checked here, so "sign ok" means it verified against the key's public key.
        return DeviceKeyDemo.Verifies(found.Value.PublicKeySpki, challenge, signed.Value.Der)
            ? Line(step, "ok", "verified=true")
            : Line(step, "fail", "verified=false");
    }

    private async Task<string> DeleteAsync(ProbeKey probeKey)
    {
        string step = probeKey.Step("delete");
        DeviceKeyResult<bool> deleted = await _store!.DeleteAsync(probeKey.Id);
        return deleted.Succeeded ? Line(step, "ok", "existed=" + deleted.Value.ToString().ToLowerInvariant()) : Failed(step, deleted.Error);
    }

    /// <summary>The key a step works on: the demo's, or one of <see cref="Keys"/>, each under its own alias.</summary>
    private sealed record ProbeKey(string Name, DeviceKeyId Id, DeviceKeyAccess? Access)
    {
        public static ProbeKey For(string name) => name switch
        {
            "biometry" => new ProbeKey(name, new DeviceKeyId(DeviceKeyDemo.Scope, DeviceKeyDemo.Alias + ".biometry"), DeviceKeyAccess.Biometry),
            "currentset" => new ProbeKey(name, new DeviceKeyId(DeviceKeyDemo.Scope, DeviceKeyDemo.Alias + ".currentset"), DeviceKeyAccess.BiometryCurrentSet),
            _ => new ProbeKey(string.Empty, new DeviceKeyId(DeviceKeyDemo.Scope, DeviceKeyDemo.Alias), null),
        };

        public string Step(string step) => Name.Length == 0 ? step : step + ":" + Name;
    }

    private static string Failed(string step, DeviceKeyError? error)
    {
        string outcome = Outcome(error);
        string detail = "category=" + (error?.Category.ToString() ?? "none");
        // A platform failure names what failed, so a CI log can tell one from another (bam.maui#49). The store's messages
        // carry only exception type names, never OS text (bam.maui#103), so the detail holds no key name or scope.
        if (error is { Category: DeviceKeyErrorCategory.PlatformFailure })
        {
            detail += " detail=" + Token(error.Message ?? string.Empty);
        }
        return Line(step, outcome, detail);
    }

    private static string Outcome(DeviceKeyError? error)
    {
        return error?.Category switch
        {
            DeviceKeyErrorCategory.Cancelled => "cancelled",
            DeviceKeyErrorCategory.KeyInvalidated => "invalidated",
            _ => "fail"
        };
    }

    private static string Line(string step, string outcome, string detail)
    {
        return "probe " + step + " " + outcome + " " + detail;
    }

    // Keeps a value to one token: no whitespace or control characters, and short.
    internal static string Token(string value)
    {
        StringBuilder token = new StringBuilder();
        foreach (char character in value)
        {
            if (token.Length == 64)
            {
                break;
            }
            token.Append(char.IsWhiteSpace(character) || char.IsControl(character) ? '_' : character);
        }
        return token.Length == 0 ? "none" : token.ToString();
    }
}
