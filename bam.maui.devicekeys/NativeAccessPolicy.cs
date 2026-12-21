using Bam.Encryption.DeviceKeys;

namespace Bam.Maui.DeviceKeys;

/// <summary>
/// What a <see cref="DeviceKeyAccess"/> asks of the platform, in terms both native stores translate: Android's
/// <c>setUserAuthenticationParameters</c> and <c>setInvalidatedByBiometricEnrollment</c>, Apple's
/// <c>SecAccessControl</c> flags.  Pure, so the mapping is tested without a device.
/// </summary>
/// <param name="Access">The policy this describes.</param>
/// <param name="RequiresUserAuthentication">Whether every use of the key needs the person.</param>
/// <param name="AllowsBiometry">Whether a biometric satisfies it.</param>
/// <param name="AllowsDevicePasscode">Whether the device passcode, PIN or pattern satisfies it.</param>
/// <param name="BoundToBiometricSet">Whether adding or removing a biometric makes the key unusable.</param>
internal sealed record NativeAccessPolicy(DeviceKeyAccess Access, bool RequiresUserAuthentication, bool AllowsBiometry, bool AllowsDevicePasscode, bool BoundToBiometricSet)
{
    /// <summary>The policies both native stores enforce.</summary>
    /// <remarks>
    /// <see cref="DeviceKeyAccess.UserPresence"/> is enforced as biometry or passcode: neither platform has a
    /// presence-only check for a key, and asking for verification is at least as strong as asking for presence.
    /// </remarks>
    internal static IReadOnlyList<DeviceKeyAccess> Supported { get; } = Array.AsReadOnly(new[]
    {
        DeviceKeyAccess.None,
        DeviceKeyAccess.UserPresence,
        DeviceKeyAccess.Biometry,
        DeviceKeyAccess.BiometryOrDevicePasscode,
        DeviceKeyAccess.BiometryCurrentSet,
        DeviceKeyAccess.DevicePasscode,
    });

    /// <summary>The platform terms for a policy.</summary>
    /// <param name="access">The policy.</param>
    /// <returns>Its terms.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The policy isn't one this library knows.</exception>
    internal static NativeAccessPolicy For(DeviceKeyAccess access)
    {
        return access switch
        {
            DeviceKeyAccess.None => new NativeAccessPolicy(access, false, false, false, false),
            DeviceKeyAccess.UserPresence => new NativeAccessPolicy(access, true, true, true, false),
            DeviceKeyAccess.Biometry => new NativeAccessPolicy(access, true, true, false, false),
            DeviceKeyAccess.BiometryOrDevicePasscode => new NativeAccessPolicy(access, true, true, true, false),
            DeviceKeyAccess.BiometryCurrentSet => new NativeAccessPolicy(access, true, true, false, true),
            DeviceKeyAccess.DevicePasscode => new NativeAccessPolicy(access, true, false, true, false),
            _ => throw new ArgumentOutOfRangeException(nameof(access), access, "Not an access policy.")
        };
    }
}
