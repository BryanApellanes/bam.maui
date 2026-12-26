using Bam.Encryption.DeviceKeys;

namespace Bam.Maui.Accounts;

/// <summary>
/// What a new device keeps between sending its <see cref="JoinRequest"/> and seeing itself on the account's chain:
/// the invite, the ids of the keys it made, and the request and secret it committed to. Finish with <see cref="DevicePairing.CompleteJoinAsync"/>, or give up
/// with <see cref="DevicePairing.CancelJoinAsync"/>, which deletes the keys.
/// </summary>
/// <param name="Invite">The invite answered.</param>
/// <param name="Kind">What this device is.</param>
/// <param name="DeviceKey">The new device key's id.</param>
/// <param name="RequestKey">The new request key's id.</param>
/// <param name="DeviceFingerprint">The device key's fingerprint, as the chain will list it.</param>
/// <param name="RequestFingerprint">The request key's fingerprint, as the chain will list it.</param>
/// <param name="Request">The signed join request, revealed only after the existing device's challenge.</param>
/// <param name="Secret">The random secret committed to with the request. Keep it on this device until the reveal.</param>
public sealed record PendingJoin(DeviceInvite Invite, DeviceKind Kind, DeviceKeyId DeviceKey, DeviceKeyId RequestKey, string DeviceFingerprint, string RequestFingerprint,
    JoinRequest Request, byte[] Secret);
