using Bam.Encryption.DeviceKeys;
using Bam.Protocol.Accounts;

namespace Bam.Maui.Accounts;

/// <summary>
/// An account as this device holds it: the chain and the store keys that act for it here. The profile vault that keeps
/// it between runs comes in a later change (bam.maui#36, <c>IProfileVault</c>).
/// </summary>
/// <param name="AccountId">The account id: the genesis device key's fingerprint.</param>
/// <param name="Level">The level the account was made for: dev, test or prod.</param>
/// <param name="DeviceKey">The key that signs chain entries on this device; it asks for a biometric or the passcode.</param>
/// <param name="RequestKey">The key that signs requests on this device without a prompt; it can't sign chain entries.</param>
/// <param name="DeviceLabel">This device's name on the chain, such as "Phone 1".</param>
/// <param name="Chain">The chain, ending at the head this device last appended or pulled.</param>
public sealed record AccountProfile(string AccountId, ProcessModes Level, DeviceKeyId DeviceKey, DeviceKeyId RequestKey, string DeviceLabel, AccountKeyChain Chain);
