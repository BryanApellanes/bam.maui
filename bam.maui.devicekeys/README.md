# Bam.Maui.DeviceKeys

Signing keys that live in the device's hardware and never leave it: the Android Keystore (StrongBox, then the TEE) and the Apple Secure Enclave. It implements bam.encryption's `IDeviceKeyStore`, so code written against that contract works the same on a phone, on Windows (`WindowsTpmDeviceKeyStore`) and in tests (`InMemoryDeviceKeyStore`).

```csharp
IDeviceKeyStore? store = NativeDeviceKeyStore.ForThisDevice();   // null where the platform has none

DeviceKeyResult<DeviceKeyInfo> created = await store.CreateAsync(new DeviceKeyCreateRequest
{
    Scope = "radix",
    Access = DeviceKeyAccess.BiometryOrDevicePasscode,   // ask for a fingerprint, face or PIN on every use
    MinimumProtection = DeviceKeyProtection.Hardware
});
DeviceKeyResult<DeviceKeySignature> signed = await store.SignAsync(created.Value!.Id, challenge, "Sign in to the admin page");
```

- Keys are P-256; signatures are DER ECDSA over SHA-256, checked before they are returned.
- `DeviceKeyInfo.Fingerprint` and `PublicKeySpki` come from `CanonicalSpki`, so the same key gives the same fingerprint on every platform.
- A key the OS removed or disabled signs and reads as `KeyInvalidated`: delete it and make a new one. The store keeps a small non-secret note that it made each key, so it can tell a removed key from one that never existed. A failure to look a key up is an error (`PlatformFailure`, or `UserVerificationFailed` when the keychain needs the device unlocked), never `KeyInvalidated`, on Apple and on Android 12+. On Android 6-11 the Keystore also answers "no key" when its service can't be reached. There, for a key the store made, a "no key" answer gets a second lookup on a freshly loaded keystore. If the keystore still lists the alias after both, it is `PlatformFailure` (bam.maui#49). A load that throws counts as "no key" only when the service's error says the key isn't found, was invalidated, or can't be decrypted because the user's master key is gone (`UNINITIALIZED`, which a readable key never gives). Android 11 reports a key it invalidated when the lock screen was cleared as that last one (seen on the API 30 emulator). Every other load error, such as a system error or a locked keystore, stays `PlatformFailure`. One case can't be told apart: an outage lists no keys rather than failing, so a service that is down for both lookups and the listing reads as `KeyInvalidated`. On Android 7-11 a delete that throws is retried once on a freshly loaded keystore, and only a second delete that succeeds counts as done; on Android 6, where a quiet retry proves nothing, the first error is reported. Where invalidation has been checked:
  - Android, lock screen removed: checked on an API 35 emulator.
  - Android, a new fingerprint under `BiometryCurrentSet`: checked on an API 35 emulator (bam.maui#49). A `Biometry` key survives the same enrolment and signs with the new fingerprint. Android's `KeyInfo` reports a `Biometry` key as bound to the current set, so the store notes which keys it bound to the current set and reads their access from that note. A key with no note reads as `Biometry`, the weaker claim.
  - Apple, passcode removed: the key item goes, the note stays, so `KeyInvalidated`; not yet run on a device.
  - **Apple, a biometric change under `BiometryCurrentSet`: not detected yet.** The key can't sign, but the error may come back as `PlatformFailure` or `UserVerificationFailed` rather than `KeyInvalidated`. bam.maui#49 tracks it, with the other device-only checks.
- `UserPresence` is refused with `NotSupported`: neither platform has a presence-only check for a key. Ask for `BiometryOrDevicePasscode` for a prompt on every platform.
- Android: the store needs Android 6; per-use authentication needs Android 11; StrongBox needs Android 9 and the hardware. Attestation (`android-key`) when the request carries a challenge. The library declares `USE_BIOMETRIC` itself.
- Apple: the Secure Enclave doesn't attest, so a challenge is ignored and `Attestation` is null, as the contract says. The simulator has no Secure Enclave (`IsSupported` is false there). An iOS app must set `NSFaceIDUsageDescription` in `Info.plist` for Face ID to be offered.
- Create a key off the UI thread: generation can take a second or more on StrongBox. Signing can be called from any thread; it shows the system prompt where the key needs one, and cancelling the token dismisses it.
- There is no export path, by design.

The platform calls sit behind `INativeKeyPlatform`; every rule lives in `NativeDeviceKeyStore` and is tested over a fake (`NativeDeviceKeyStoreShould`).
