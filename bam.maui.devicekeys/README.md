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
- A key the OS removed (a new fingerprint for `BiometryCurrentSet`, the lock screen turned off) signs as `KeyInvalidated`: make a new one.
- Android: per-use authentication needs Android 11; StrongBox needs Android 9 and the hardware. Attestation (`android-key`) when the request carries a challenge.
- Apple: the Secure Enclave doesn't attest, and the simulator has no Secure Enclave (`IsSupported` is false there).
- There is no export path, by design.

The platform calls sit behind `INativeKeyPlatform`; every rule lives in `NativeDeviceKeyStore` and is tested over a fake (`NativeDeviceKeyStoreShould`).
