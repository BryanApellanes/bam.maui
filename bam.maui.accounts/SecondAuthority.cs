namespace Bam.Maui.Accounts;

/// <summary>The kinds of second authority a profile can get at creation (bam.maui#36, Q5 a and Q16 a).</summary>
public enum SecondAuthorityKind
{
    /// <summary>Another phone, tablet or computer, added with <see cref="DevicePairing"/>.</summary>
    SecondDevice = 1,

    /// <summary>A passkey that can recover the account.</summary>
    RecoveryPasskey = 2,

    /// <summary>A hardware security key, such as a YubiKey.</summary>
    HardwareKey = 3
}

/// <summary>One second-authority choice and whether it works yet.</summary>
/// <param name="Kind">The kind.</param>
/// <param name="Label">What to show.</param>
/// <param name="IsAvailable">Whether choosing it works now.</param>
/// <param name="Note">Shown with a choice that isn't available, or null.</param>
public sealed record SecondAuthorityOption(SecondAuthorityKind Kind, string Label, bool IsAvailable, string? Note);

/// <summary>
/// The second-authority step at creation: the choices in order, and the warning shown when the owner skips it. Until
/// bam.protocol#253 makes recovery work, only a second device is available; the passkey and hardware key are listed as
/// coming soon, because enrolling them would give a backup that can't yet recover anything.
/// </summary>
public static class SecondAuthority
{
    /// <summary>Shown when the owner skips the step.</summary>
    public const string SkipWarning = "Without a second device or key, losing this one locks you out of your profile for good. Nobody, including us, can get you back in. You can add one later from the Account tab.";

    /// <summary>The choices, the available one first.</summary>
    public static IReadOnlyList<SecondAuthorityOption> Options { get; } = new[]
    {
        new SecondAuthorityOption(SecondAuthorityKind.SecondDevice, "Add another phone, tablet or computer", true, null),
        new SecondAuthorityOption(SecondAuthorityKind.RecoveryPasskey, "Add a recovery passkey", false, "Available soon"),
        new SecondAuthorityOption(SecondAuthorityKind.HardwareKey, "Add a security key, such as a YubiKey", false, "Available soon")
    };
}
