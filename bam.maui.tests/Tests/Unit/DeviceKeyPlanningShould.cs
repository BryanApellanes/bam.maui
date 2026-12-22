using System.Formats.Asn1;
using System.Numerics;
using System.Security.Cryptography;
using Bam.DependencyInjection;
using Bam.Encryption.DeviceKeys;
using Bam.Maui.DeviceKeys;
using Bam.Test;

namespace Bam.Maui.Tests.Unit;

/// <summary>The platform-free half of the native device-key stores (bam.maui#27): names, access, protection, signatures, errors.</summary>
[UnitTestMenu("Device Key Planning Should", Selector = "dkpl")]
public class DeviceKeyPlanningShould : UnitTestMenuContainer
{
    public DeviceKeyPlanningShould(ServiceRegistry serviceRegistry) : base(serviceRegistry) { }

    [UnitTest]
    public void NameEveryKeyInItsScopeAndReadOnlyItsOwnNamesBack()
    {
        After.Setup(reg => reg.Set(new DeviceKeyId("whoiam.is", "radix-profile")))
        .When<DeviceKeyId>("names a key, reads it back, and reads back names that aren't ours", (id, reg) =>
        {
            string name = NativeKeyAlias.For(id);
            bool parsed = NativeKeyAlias.TryParse(name, out DeviceKeyId? back);
            List<string> wronglyAccepted = new List<string>();
            foreach (string foreign in new[] { "", "radix-profile", "bam.devicekey/", "bam.devicekey/whoiam.is", "bam.devicekey/whoiam.is/a/b", "bam.devicekey//a", "bam.devicekey/a/", "bam.devicekey/Upper/a", "BAM.DEVICEKEY/a/b", "other/whoiam.is/a" })
            {
                if (NativeKeyAlias.TryParse(foreign, out DeviceKeyId? _))
                {
                    wronglyAccepted.Add(foreign);
                }
            }
            bool nullRefused = !NativeKeyAlias.TryParse(null, out DeviceKeyId? _);
            bool invalidThrows = Throws<ArgumentException>(() => NativeKeyAlias.For(new DeviceKeyId("Bad Scope", "a")));
            return new AliasOutcome(name, parsed, back, string.Join(", ", wronglyAccepted), nullRefused, invalidThrows);
        })
        .TheTest
        .ShouldPass<AliasOutcome>((because, outcome) =>
        {
            because.ItsTrue("the name carries the prefix, the scope and the alias: " + outcome.Name, outcome.Name == "bam.devicekey/whoiam.is/radix-profile");
            because.ItsTrue("the name reads back to the same id", outcome.Parsed && outcome.Back == new DeviceKeyId("whoiam.is", "radix-profile"));
            because.ItsTrue("names that aren't exactly ours are never read as ours: " + outcome.WronglyAccepted, outcome.WronglyAccepted.Length == 0);
            because.ItsTrue("no name is refused", outcome.NullRefused);
            because.ItsTrue("an invalid id is never named", outcome.InvalidThrows);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void AskThePlatformForEveryAccessPolicyAtLeastAsStronglyAsRequested()
    {
        After.Setup(reg => reg.Set(NativeAccessPolicy.Supported))
        .When<IReadOnlyList<DeviceKeyAccess>>("maps every access policy to the platform's terms", (supported, reg) =>
        {
            List<string> described = new List<string>();
            foreach (DeviceKeyAccess access in supported)
            {
                NativeAccessPolicy policy = NativeAccessPolicy.For(access);
                described.Add($"{access}:{Flag(policy.RequiresUserAuthentication)}{Flag(policy.AllowsBiometry)}{Flag(policy.AllowsDevicePasscode)}{Flag(policy.BoundToBiometricSet)}");
            }
            bool unknownThrows = Throws<ArgumentOutOfRangeException>(() => NativeAccessPolicy.For((DeviceKeyAccess)99))
                && Throws<ArgumentOutOfRangeException>(() => NativeAccessPolicy.For(DeviceKeyAccess.UserPresence));
            bool allButPresence = Enum.GetValues<DeviceKeyAccess>().All(access => supported.Contains(access) == (access != DeviceKeyAccess.UserPresence));
            return new AccessOutcome(string.Join(" ", described), allButPresence, unknownThrows);
        })
        .TheTest
        .ShouldPass<AccessOutcome>((because, outcome) =>
        {
            // user authentication, biometry, passcode, bound to the biometric set
            because.ItsTrue("each policy asks for what it names: " + outcome.Described, outcome.Described ==
                "None:0000 Biometry:1100 BiometryOrDevicePasscode:1110 BiometryCurrentSet:1101 DevicePasscode:1010");
            because.ItsTrue("both native stores enforce every policy but presence, which the contract has them refuse", outcome.AllSupported);
            because.ItsTrue("presence and an unknown policy are refused, never mapped to none", outcome.UnknownThrows);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void TryStrongBoxFirstAndNeverSettleBelowTheMinimum()
    {
        After.Setup(reg => reg.Set(DeviceKeyProtection.Hardware))
        .When<DeviceKeyProtection>("plans the attempts for each minimum, with and without a StrongBox", (hardware, reg) =>
        {
            return new ProtectionOutcome(
                Attempts(DeviceKeyProtection.StrongBox, true),
                Attempts(DeviceKeyProtection.StrongBox, false),
                Attempts(hardware, true),
                Attempts(hardware, false),
                Attempts(DeviceKeyProtection.Software, false),
                NativeProtection.Meets(DeviceKeyProtection.Software, hardware),
                NativeProtection.Meets(DeviceKeyProtection.Hardware, hardware),
                NativeProtection.Meets(DeviceKeyProtection.StrongBox, hardware),
                NativeProtection.Meets(DeviceKeyProtection.Hardware, DeviceKeyProtection.StrongBox));
        })
        .TheTest
        .ShouldPass<ProtectionOutcome>((because, outcome) =>
        {
            because.ItsTrue("a StrongBox minimum tries only StrongBox: " + outcome.StrongBoxWith, outcome.StrongBoxWith == "strongbox");
            because.ItsTrue("a StrongBox minimum on a device without one tries nothing: " + outcome.StrongBoxWithout, outcome.StrongBoxWithout == "");
            because.ItsTrue("a hardware minimum tries StrongBox, then the TEE: " + outcome.HardwareWith, outcome.HardwareWith == "strongbox,default");
            because.ItsTrue("without a StrongBox it goes straight to the TEE: " + outcome.HardwareWithout, outcome.HardwareWithout == "default");
            because.ItsTrue("a software minimum still asks for hardware first: " + outcome.SoftwareWithout, outcome.SoftwareWithout == "default");
            because.ItsTrue("a software key doesn't meet a hardware minimum", !outcome.SoftwareMeetsHardware);
            because.ItsTrue("a hardware key meets a hardware minimum", outcome.HardwareMeetsHardware);
            because.ItsTrue("a StrongBox key meets a hardware minimum", outcome.StrongBoxMeetsHardware);
            because.ItsTrue("a TEE key doesn't meet a StrongBox minimum", !outcome.HardwareMeetsStrongBox);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void AcceptOnlyWellFormedP256Signatures()
    {
        After.Setup(reg => reg.Set(ECDsa.Create(ECCurve.NamedCurves.nistP256)))
        .When<ECDsa>("checks a real signature and malformed ones", (key, reg) =>
        {
            byte[] real = key.SignData(new byte[] { 1, 2, 3 }, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
            BigInteger order = BigInteger.Parse("0FFFFFFFF00000000FFFFFFFFFFFFFFFFBCE6FAADA7179E84F3B9CAC2FC632551", System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture);
            List<string> accepted = new List<string>();
            Check(accepted, "null", null);
            Check(accepted, "empty", Array.Empty<byte>());
            Check(accepted, "trailing byte", real.Concat(new byte[] { 0 }).ToArray());
            Check(accepted, "r zero", Sequence(BigInteger.Zero, BigInteger.One));
            Check(accepted, "s negative", Sequence(BigInteger.One, BigInteger.MinusOne));
            Check(accepted, "r equal to the order", Sequence(order, BigInteger.One));
            Check(accepted, "three integers", Sequence(BigInteger.One, BigInteger.One, BigInteger.One));
            Check(accepted, "non-minimal integer", new byte[] { 0x30, 0x07, 0x02, 0x02, 0x00, 0x01, 0x02, 0x01, 0x01 });
            Check(accepted, "an octet string", new byte[] { 0x04, 0x02, 0x01, 0x02 });
            Check(accepted, "raw r||s", new byte[64]);
            Check(accepted, "longer than any P-256 signature", new byte[73]);
            return new SignatureOutcome(DerEcdsaSignature.IsValidP256(real), DerEcdsaSignature.IsValidP256(Sequence(order - 1, order - 1)), string.Join(", ", accepted));
        })
        .TheTest
        .ShouldPass<SignatureOutcome>((because, outcome) =>
        {
            because.ItsTrue("a real P-256 signature passes", outcome.RealAccepted);
            because.ItsTrue("r and s of n-1 pass", outcome.EdgeAccepted);
            because.ItsTrue("nothing malformed passes: " + outcome.WronglyAccepted, outcome.WronglyAccepted.Length == 0);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void ReportWhatThePlatformSaidInTheContractsCategories()
    {
        After.Setup(reg => reg.Set(Enum.GetValues<NativeKeyFailure>()))
        .When<NativeKeyFailure[]>("maps every failure, every BiometricPrompt code and the Security framework statuses", (failures, reg) =>
        {
            string categories = string.Join(" ", failures.Select(failure => failure + ":" + NativeKeyErrors.Categorize(failure)));
            string biometric = string.Join(" ", Enumerable.Range(0, 17).Select(code => code + ":" + NativeKeyErrors.FromBiometricPromptError(code)));
            string apple = string.Join(" ", new[] { 0, -4, -128, -25291, -25293, -25299, -25300, -25308, -50 }.Select(status => status + ":" + NativeKeyErrors.FromOSStatus(status)));
            return new ErrorOutcome(categories, biometric, apple);
        })
        .TheTest
        .ShouldPass<ErrorOutcome>((because, outcome) =>
        {
            because.ItsTrue("each failure has its category: " + outcome.Categories, outcome.Categories ==
                "Other:PlatformFailure Cancelled:Cancelled AuthenticationFailed:UserVerificationFailed KeyInvalidated:KeyInvalidated KeyNotFound:KeyNotFound AlreadyExists:AlreadyExists NotAvailable:NotSupported");
            because.ItsTrue("BiometricPrompt codes: " + outcome.Biometric, outcome.Biometric ==
                "0:Other 1:NotAvailable 2:Other 3:AuthenticationFailed 4:Other 5:Cancelled 6:Other 7:AuthenticationFailed 8:Other 9:AuthenticationFailed 10:Cancelled 11:NotAvailable 12:NotAvailable 13:Cancelled 14:NotAvailable 15:NotAvailable 16:Other");
            because.ItsTrue("Security framework statuses: " + outcome.Apple, outcome.Apple ==
                "0:Other -4:NotAvailable -128:Cancelled -25291:NotAvailable -25293:AuthenticationFailed -25299:AlreadyExists -25300:KeyNotFound -25308:AuthenticationFailed -50:Other");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void TellAnInvalidatedKeyFromAFailureToLook()
    {
        After.Setup(reg => reg.Set(new[] { 0, -25300, -25308, -25293, -34018, -50 }))
        .When<int[]>("reads Android's UnrecoverableKeyException, keychain lookup statuses and LocalAuthentication codes", (statuses, reg) =>
        {
            string unrecoverable = string.Join(" ", new[]
            {
                NativeKeyErrors.FromUnrecoverableKey(true, true, "x"),
                NativeKeyErrors.FromUnrecoverableKey(false, false, "Failed to obtain information about key"),
                NativeKeyErrors.FromUnrecoverableKey(false, false, null),
                NativeKeyErrors.FromUnrecoverableKey(false, false, "Key algorithm unknown"),
                NativeKeyErrors.FromUnrecoverableKey(false, true, "Failed to obtain information about key"),
                NativeKeyErrors.FromUnrecoverableKey(false, false, "Keystore operation failed: " + NativeKeyErrors.InvalidatedMessage),
                NativeKeyErrors.FromUnrecoverableKey(true, true, NativeKeyErrors.InvalidatedMessage),
            });
            string lookup = string.Join(" ", statuses.Select(status => status + ":" + (NativeKeyErrors.FromLookupStatus(status)?.ToString() ?? "found")));
            string local = string.Join(" ", new long[] { -1, -2, -3, -4, -5, -6, -7, -8, -9, -10 }.Select(code => code + ":" + NativeKeyErrors.FromLocalAuthentication(code)));
            return new LookupOutcome(unrecoverable, lookup, local);
        })
        .TheTest
        .ShouldPass<LookupOutcome>((because, outcome) =>
        {
            because.ItsTrue("only an invalidation cause, or no cause with Android's invalidation message, is an invalidated key: " + outcome.Unrecoverable,
                outcome.Unrecoverable == "KeyInvalidated Other Other Other Other KeyInvalidated KeyInvalidated");
            because.ItsTrue("only ItemNotFound means no key; a locked or failing keychain is a failure to look: " + outcome.Lookup,
                outcome.Lookup == "0:found -25300:KeyNotFound -25308:AuthenticationFailed -25293:AuthenticationFailed -34018:Other -50:Other");
            because.ItsTrue("LocalAuthentication codes: " + outcome.Local,
                outcome.Local == "-1:AuthenticationFailed -2:Cancelled -3:Other -4:Cancelled -5:NotAvailable -6:NotAvailable -7:NotAvailable -8:AuthenticationFailed -9:Cancelled -10:Other");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void KeepNotesAsFilesThatFitAnyValidKeyName()
    {
        After.Setup(reg => reg.Set(Path.Combine(Path.GetTempPath(), "bam-notes-" + Guid.NewGuid().ToString("N"))))
        .When<string>("clears, writes, reads and clears notes in a folder that doesn't exist yet, for the longest key name", (root, reg) =>
        {
            NativeKeyNotes notes = new NativeKeyNotes(root);
            string longest = "made." + NativeKeyAlias.For(new DeviceKeyId(new string('s', 64), new string('a', 64)));
            List<string> steps = new List<string>();
            try
            {
                notes.Set("strongbox.x", false);
                steps.Add("clear-before-any:" + Directory.Exists(root));
                notes.Set(longest, true);
                notes.Set("strongbox.x", false);
                steps.Add("written:" + notes.Has(longest) + "," + notes.Has("strongbox.x"));
                steps.Add("name-length:" + Directory.GetFiles(Path.Combine(root, "bam.devicekeys")).Select(file => Path.GetFileName(file).Length).Single());
                notes.Set(longest, true);
                notes.Set(longest, false);
                notes.Set(longest, false);
                steps.Add("cleared:" + notes.Has(longest));
            }
            finally
            {
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, true);
                }
            }
            return string.Join(" ", steps);
        })
        .TheTest
        .ShouldPass<string>((because, steps) =>
        {
            because.ItsTrue("notes: " + steps, steps == "clear-before-any:False written:True,False name-length:64 cleared:False");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    private static string Flag(bool value)
    {
        return value ? "1" : "0";
    }

    private static string Attempts(DeviceKeyProtection minimum, bool hasStrongBox)
    {
        return string.Join(",", NativeProtection.Attempts(minimum, hasStrongBox).Select(strongBox => strongBox ? "strongbox" : "default"));
    }

    private static void Check(List<string> accepted, string label, byte[]? der)
    {
        if (DerEcdsaSignature.IsValidP256(der))
        {
            accepted.Add(label);
        }
    }

    private static byte[] Sequence(params BigInteger[] integers)
    {
        AsnWriter writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            foreach (BigInteger integer in integers)
            {
                writer.WriteInteger(integer);
            }
        }
        return writer.Encode();
    }

    private static bool Throws<TException>(Action action) where TException : Exception
    {
        try
        {
            action();
            return false;
        }
        catch (TException)
        {
            return true;
        }
    }

    private sealed record AliasOutcome(string Name, bool Parsed, DeviceKeyId? Back, string WronglyAccepted, bool NullRefused, bool InvalidThrows);

    private sealed record AccessOutcome(string Described, bool AllSupported, bool UnknownThrows);

    private sealed record ProtectionOutcome(string StrongBoxWith, string StrongBoxWithout, string HardwareWith, string HardwareWithout, string SoftwareWithout,
        bool SoftwareMeetsHardware, bool HardwareMeetsHardware, bool StrongBoxMeetsHardware, bool HardwareMeetsStrongBox);

    private sealed record SignatureOutcome(bool RealAccepted, bool EdgeAccepted, string WronglyAccepted);

    private sealed record ErrorOutcome(string Categories, string Biometric, string Apple);

    private sealed record LookupOutcome(string Unrecoverable, string Lookup, string Local);
}
