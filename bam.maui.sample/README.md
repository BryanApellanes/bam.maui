# Passkey Sample

A small app built on `Bam.Maui.Passkeys` to show the white-label passkey screens on a real device:
- sign up and sign in;
- passkey management: add, rename, remove, move the account key;
- lost-device recovery.

Its brand comes from one settings file per deployment level: the sign-in domain, the account endpoint, the name and the colours. A second brand is a second settings file, not a code change.

## Install
- **Android 14 (API 34) or later for passkeys.** The app also installs on Android 9 to 13 (API 28 to 33) and shows passkeys as unavailable there (bam.maui#64 is the follow-up):
  1. Download `passkey-sample-<version>.apk` from the repository's Releases page. For the test or dev level, take `passkey-sample-<version>-test.apk` or `-dev.apk`; all three install side by side.
  2. Check it against the SHA-256 in the release notes.
  3. Open it on the phone and allow installs from that source.
- **Windows 10 or 11:**
  1. Download `passkey-sample-<version>-windows-x64.zip`.
  2. Check it against the SHA-256 in the release notes before you run anything in it. The zip isn't code-signed. The hash sits on the same Release, so it catches a bad download, not a replaced Release.
  3. Unzip it anywhere. It's self-contained: no .NET install is needed.
  4. Run `bam.maui.sample.exe`. The Windows build is prod only.

  Passkeys use Windows Hello.
- **iOS and Mac Catalyst** aren't built yet: they need an Apple developer account.

## What each screen shows
| Screen | How to get there | Web twin |
|---|---|---|
| Sign in | The app opens on it | whoiam.is `/account/signin` |
| Create an account | Sign in → "Create an account" | whoiam.is `/account/signup` |
| Signed in | After sign-in or sign-up: the name and handle the server sent | whoiam.is `/account` |
| Passkeys | Signed in → "Manage passkeys": add, rename, remove, move the account key, start or cancel a recovery | whoiam.is `/account` |
| Recovery notice | Sign in while a recovery is waiting | whoiam.is `/account` banner |
| Account (dev and test builds, Android) | The **Account** item in the sign-in page's toolbar; no sign-in needed | none yet (bam.maui#119) |

## Levels and settings
Each deployment level is its own relying party, so a passkey made on one level never signs in on another (bam.useraccounts#37). The build picks a level's settings file and package id:

| Level | Settings file | Sign-in domain | Account endpoint | Package |
|---|---|---|---|---|
| dev (Debug builds) | `samplesettings.dev.json` | `dev.whoiam.is` | `https://dev.whoiam.is/account/` | `net.bamapps.passkeysample.dev` |
| test | `samplesettings.test.json` | `test.whoiam.is` | `https://test.whoiam.is/account/` | `net.bamapps.passkeysample.test` |
| prod (Release builds) | `samplesettings.prod.json` | `whoiam.is` | `https://www.whoiam.is/account/` | `net.bamapps.passkeysample` |

- Build another level with `-p:BamSampleLevel=dev|test|prod`.
- dev and test carry a package suffix, so all three install side by side.
- Each level's domain serves its own `assetlinks.json`.

Unknown keys in a settings file are refused, so a typo fails at start-up instead of being ignored.

| Key | Default | Meaning |
|---|---|---|
| `relyingPartyId` | `whoiam.is` | The sign-in domain. Passkeys belong to it, and it must serve this app's `assetlinks.json` |
| `accountEndpoint` | `https://<relyingPartyId>/account/` | Where the account endpoints are; must be https on that domain or a subdomain |
| `askForEmail` | `false` | Whether sign-up asks for an email address |
| `askForInviteCode` | `false` | Whether sign-up asks for an invite code, for a level whose sign-up is by invite (bam.maui#38) |
| `accountLevel` | none | `Dev` or `Test`: the level whose account profiles the Account tab holds. Left out, there's no Account tab. The prod file leaves it out until adding a second device ships |
| `branding` | Passkey Sample, blue | Any `PasskeyBranding` member: `applicationName`, `primaryColor`, `secondaryColor`, `backgroundColor`, `textColor` and the rest |

## Account profiles (bam.maui#119)
The Account tab creates an account profile on the device's own hardware keys, keeps it across restarts, and deletes it.
- **Where profiles live:** each record is in MAUI's `SecureStorage` (`MauiSecureValueStore`), and each account's signed chain is a file under the app-data folder's `accounts` directory (`DirectoryAppFileStore`).
- **Which devices can create one:** one with hardware-backed keys that can ask for a biometric or the passcode. That's Android with a lock screen. On Windows the TPM store can't prompt, so the tab says why instead of offering Create.
- **Nothing is backed up or transferred.** A profile names keys that can't leave the device, so a copy elsewhere would be useless and confusing. The manifest sets `allowBackup="false"`, and `Platforms/Android/Resources/xml` holds rules that exclude every domain from cloud backup and device-to-device transfer. Without those rules, some Android 12+ devices still transfer data.
- **For integrators:** if your app turns backup on, exclude the secure store's preferences file and the `accounts` folder from both `<cloud-backup>` and `<device-transfer>`. When MAUI can't decrypt its preferences, it clears them, and the profiles they held are gone from that device.

## Device-key probe (dev and test builds)

The CI emulator job (bam.maui#48) runs the device-key steps without signing in. Each `am start` runs one step and writes one line to logcat under the tag `BamProbe`: `probe <step> <outcome> <detail>`. The outcome is `ok`, `fail`, `cancelled` or `invalidated`. Prod builds have no probe: `DeviceKeyProbe.cs`, `DeviceKeyProbeQueue.cs` and the `MainActivity` hook are compiled only when `BamSampleLevel` isn't `prod`. Steps queue and run one at a time, in the order sent: a `delete` sent while a `sign` waits at the prompt runs after it. A step starts only while the app's window has focus, so a step sent while the device is locked waits until it's unlocked, rather than logging `cancelled` with no prompt shown. Every step writes its line once it runs.

The dev and test APKs are published on every `sample-v*` release, so the probe ships outside CI too. Its launcher activity is exported, so any app on a device with a dev or test build installed can start a step. All a step can do is create, use or delete the sample's own demo keys, or raise their signing prompt. Nothing goes back to the caller.

```sh
pkg=net.bamapps.passkeysample.dev
activity=$(adb shell cmd package resolve-activity --brief $pkg | tail -1)   # MAUI hashes the activity name
adb shell locksettings set-pin 1234            # an auth-bound key needs a lock screen
adb shell svc power stayon true                # a screen that locks dismisses the prompt
adb shell am start -n $activity --es probe create
adb logcat -d -s BamProbe:I
```

| Step | Lines it writes |
|---|---|
| `status` | `ok best=<protection> attestation=<bool> access=<list> key=present\|absent\|invalidated` |
| `create` | `ok protection=<Software\|Hardware\|StrongBox> access=<access> attestation=<format\|none> certificates=<n> fingerprint=<hex>`. The store attests only when it makes a key, so the attestation is reported here. |
| `sign` | Shows the device's prompt. `ok verified=true` once the PIN is entered (the signature is checked against the public key); `cancelled` after Back; `invalidated` once the lock screen is cleared (`adb shell locksettings clear --old 1234`) |
| `delete` | `ok existed=<bool>` |

A step can name a fingerprint key after a colon, as `create:biometry` (bam.maui#49). Its lines name it the same way (`probe sign:biometry ok verified=true`).
- `biometry` is a key that any enrolled fingerprint unlocks (`DeviceKeyAccess.Biometry`), and it survives a new enrolment.
- `currentset` is bound to the fingerprints enrolled when it was made (`DeviceKeyAccess.BiometryCurrentSet`), so enrolling another invalidates it.

Both need a fingerprint enrolled before `create`. On an emulator, `adb emu finger touch <id>` is the sensor. `build/fingerprint-probe.sh` enrols two fingerprints and checks both keys; the CI emulator job runs it after `device-key-probe.sh`.

Wait for the prompt before typing the PIN or pressing Back: look for its description, `Sign the probe's challenge` (the title is the fixed `Confirm it's you`), in a fresh `uiautomator dump`. Delete `/sdcard/ui.xml` before each dump, or a failed dump leaves an old file to read. A key pressed before the prompt is up doesn't reach it. An emulator makes `Software` keys whose attestation chain roots in a software key, so check `protection`, never StrongBox. Install a Debug APK built with `-p:EmbedAssembliesIntoApk=true`; without it, Fast Deployment leaves the assemblies out and the app exits on launch.

## Name fixtures (dev and test builds)

Dev and test builds can open on the real passkey list or device-approval screen, fed fixture names instead of a backend, to check how names render (bam.maui#74). Nothing is signed in and no request is sent.

- Android: `adb shell am start -n <package>/<activity> --es fixture <key>`. Sent to a running app, it replaces the screen.
- Windows: run `bam.maui.sample.exe --fixture <key>`.

| Key | Screen |
|---|---|
| `list` | The passkey list, one row per fixture name, each also the row's device name |
| `approve-<name>` | The approval question about a device with that name; tap Approve for the approved title |

Names: `marks-20`, `marks-60` and `marks-127` (Z with that many marks, cycling U+0336, U+0301, U+0489), `marks-spacing` (Z with 14 runs of 8 U+0301 and a spacing U+0903), `rtl-hebrew`, `rtl-arabic`, `vietnamese` (decomposed), `hebrew-niqqud`, `devanagari`. The screens clean names first, so a stacked name shows at most 8 marks. Prod builds don't contain the fixtures.

## Build
The sample builds inside bamtk, where the framework libraries are sibling submodules:
```bash
dotnet build bam.maui.sample/bam.maui.sample.csproj -f net10.0-android
dotnet build bam.maui.sample/bam.maui.sample.csproj -f net10.0-windows10.0.19041.0
```

The `sample` workflow builds both on every pull request, read-only and with no secrets. A `sample-v*` tag on a commit that's on `main` runs the release job, which publishes a Release with a signed APK for each level and the Windows zip. That job alone has write access and the signing key, from the `sample-release` environment, and it waits for the owner to approve each run. The release notes give the bamtk commit and each asset's SHA-256. Before it touches the key, the job installs a pinned .NET SDK and MAUI workload set with `build/install-dotnet-verified.ps1`, which downloads the SDK zip from Microsoft's release URL, checks it against a pinned SHA-512 before reading any of it, and unpacks it only inside its install folder (bam.maui#89). To move the release to a newer toolchain, raise the SDK version, its SHA-512 and the workload set in `build/release-toolchain.pins` together, to ones the build and emulator jobs have passed with, and regenerate the lock file below with that SDK.

The framework and packages are fixed by the tagged commit too (bam.maui#102):
- **bamtk:** the job checks bamtk out at the commit in `build/release-bamtk.commit`, refusing one that isn't on bamtk's `bamtk` branch, and the framework libraries follow that commit's submodule pointers. On a release tag the emulator smoke test builds that commit too. On pull requests the build and emulator jobs build bamtk's tip, so they show early when the framework moves.
- **NuGet:** Release builds restore from `bam.maui.sample/packages.release.lock.json`, and the job fails if a package it lists would change version or content hash, or if the file is missing or changed by the build. Debug builds don't read it. The runtime and Windows SDK packs a self-contained Windows build downloads aren't in it; the pinned SDK fixes their versions.
- **Every pull request** builds the sample for Android and Windows in Release with the pinned bamtk, the lock file in locked mode and the release's own SDK and workload set, so a pin, lock file or toolchain that has fallen behind fails on the PR.
- **The nuget package** (`nuget.yml`) packs from the same inputs: the pinned bamtk, the same toolchain, and its own lock file, `bam.maui/packages.release.lock.json`, which only `build/pack-nuget.sh --locked` reads (bam.maui#111).
- **Moving them:** in one PR, set `build/release-bamtk.commit` to a bamtk commit the build and emulator jobs have passed on. Then, on Windows with the release's SDK (`build/install-dotnet-verified.ps1` installs it into a folder of its own), against that bamtk:
  - run that folder's `dotnet restore bam.maui.sample/bam.maui.sample.csproj -p:Configuration=Release`;
  - run `dotnet restore bam.maui/bam.maui.csproj -p:Configuration=Release -p:BamMauiPackageLock=true`;
  - commit both rewritten lock files.
  The same goes for a new toolchain in `build/release-toolchain.pins`. Every pull request's build job builds the sample and packs the library with these inputs, so a lock that has fallen behind fails there.

Release builds are signed with the key whose fingerprint is in the sign-in domain's `assetlinks.json`:
- **CI:** the key comes from the `sample-release` environment's secrets, not repository secrets, so only a run on a `sample-v*` tag that the owner approves can read it.
- **Local:** set `BAM_SAMPLE_KEYSTORE`, `BAM_SAMPLE_KEY_ALIAS`, `BAM_SAMPLE_KEYSTORE_PASSWORD` and `BAM_SAMPLE_KEY_PASSWORD`.
- **Without them** a Release build is debug-signed, and Android won't offer passkeys for the domain.
