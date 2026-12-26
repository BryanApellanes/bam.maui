# Android key attestation test vector

One real attestation chain from an Android device, used by `JoinAttestationShould` to test `AndroidJoinAttestationVerifier`'s wiring (bam.maui#116). It's the same file bam.encryption's own verifier tests use.

- **Source:** Google's android-key-attestation project, `src/test/resources/der/algorithm_EC_SecurityLevel_TEE/cert{0..3}.der`, at https://github.com/google/android-key-attestation (branch `master`, fetched 2026-12-26). Copied from bam.encryption's `bam.encryption.tests/TestData/AndroidKeyAttestation`.
- **License:** Apache License 2.0, Copyright Google LLC. The files are unmodified copies.
- **What's in it:**
  - `cert0` is the attested key, carrying the KeyDescription;
  - `cert3` is the 2016 certificate of Google's RSA root;
  - it was made with the challenge `abc`, on a development device: unlocked, boot state Unverified, `noAuthRequired`;
  - the intermediates are valid 2018-03-21 to 2028-03-18.
