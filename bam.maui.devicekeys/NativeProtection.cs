using Bam.Encryption.DeviceKeys;

namespace Bam.Maui.DeviceKeys;

/// <summary>
/// The order a native store tries protection levels in, and the check made on the key it got.  Android generates in
/// StrongBox first when the device has one, then in its default secure hardware (the TEE); what it actually got is read
/// back from the key, and a key below the request's minimum is deleted and the create refused, never kept.  Pure.
/// </summary>
internal static class NativeProtection
{
    /// <summary>Whether each attempt asks for StrongBox, in the order to try them.</summary>
    /// <param name="minimum">The request's minimum.</param>
    /// <param name="hasStrongBox">Whether the device reports a StrongBox.</param>
    /// <returns>The attempts; empty when the minimum can't be met at all.</returns>
    internal static IReadOnlyList<bool> Attempts(DeviceKeyProtection minimum, bool hasStrongBox)
    {
        if (minimum == DeviceKeyProtection.StrongBox)
        {
            return hasStrongBox ? new[] { true } : Array.Empty<bool>();
        }
        return hasStrongBox ? new[] { true, false } : new[] { false };
    }

    /// <summary>Whether a key's actual protection meets the minimum.</summary>
    /// <param name="actual">What the platform reports for the key.</param>
    /// <param name="minimum">The request's minimum.</param>
    /// <returns>True when it does.</returns>
    internal static bool Meets(DeviceKeyProtection actual, DeviceKeyProtection minimum)
    {
        return actual >= minimum;
    }
}
