# Troubleshooting

Find the symptom, then the cause and the fix. Every failure the library reports has a `PasskeyErrorCategory`; branch on `result.Error.Category` in code, and look at `result.Error.BackendCode` when the server refused something. The message on screen comes from `PasskeyMessages`, except for a few that come from `PasskeyText` (the cancel note, "Sign-up is closed", "Invite code needed" and the last-passkey message) (see [Branding](branding.md#passkeymessages)), so the wording below is the default.

No ceremony has been run on a device yet (see [Manual verification](../bam.maui/README.md#manual-verification) and bam.maui#1). The causes below come from the library's code and its platform error maps. Where a cause depends on how a platform behaves, it says so.

## Before any prompt: the device can't do passkeys

The sign-in page checks the device each time it appears, with `GetCapabilitiesAsync`. A device that can't run a ceremony gets an "unavailable" or "device setup" screen in place of the sign-in buttons. Every ceremony method checks the same way first and returns the matching category without calling the server.

| `PasskeyAvailability` | Category | Heading and message |
|---|---|---|
| `NotSupported` | `UnsupportedOperatingSystem` | Passkeys aren't available. Passkeys aren't available on this device. |
| `UnsupportedOperatingSystem` | `UnsupportedOperatingSystem` | The same |
| `DeviceSecurityNotConfigured` | `DeviceSecurityNotConfigured` | This device needs setting up. Set up a screen lock on this device to use passkeys. |
| `MissingCredentialProvider` | `MissingCredentialProvider` | This device needs setting up. Set up a password manager on this device to use passkeys. |

### "Passkeys aren't available" on Android

**Cause:** the device runs Android 13 or earlier. Passkeys need Android 14 (API 34); below that, the Android authenticator reports `UnsupportedOperatingSystem`. Support for Android 9 to 13 comes after 1.0 (bam.maui#64).

**Fix:** use a device on Android 14 or later. If your app has another way to sign in, set `PasskeyExperience.AlternativeSignInLabel` so the unavailable screen offers it. The device check's screen has no Back, because the sign-in form behind it can't work, so without that label it offers no way forward.

### "Passkeys aren't available" on iOS or Mac Catalyst

**Cause:** the OS is older than 16.

**Fix:** update the device, or offer another way in as above.

### "Passkeys aren't available" on Windows

**Cause:** `webauthn.dll` is missing or reports no API version, so Windows is older than 10 1903. A ceremony that finds the DLL or one of its entry points missing reports `UnsupportedOperatingSystem` too.

**Fix:** update Windows.

### "Passkeys aren't available" everywhere, or on a plain .NET host

**Cause:** the app got the plain `net10.0` build of bam.maui, whose authenticator (`UnsupportedPasskeyAuthenticator`) reports `NotSupported` and refuses every ceremony. That happens on a platform bam.maui doesn't target (Linux, Tizen, a plain `net10.0` host), and when an app build was passed `-p:BamPlatformTargets=false` or `-p:BamMauiPlatformTargets=false`, directly or from a `Directory.Build.rsp`, or when `BamMauiPlatformTargets=false` is exported in the environment. Unlike `BamPlatformTargets`, that one is honoured from the environment, with no warning.

**Fix:** build the app without those switches; see [Build warnings and errors](#build-warnings-and-errors). A `net10.0` host on Windows that has a window can construct `WindowsPasskeyAuthenticator` itself and bind it as `IPasskeyAuthenticator`.

### "This device needs setting up": no screen lock

**Cause:** `DeviceSecurityNotConfigured`. On Android the keyguard reports the device isn't secure; on iOS and Mac Catalyst the device can't evaluate owner authentication (no passcode). Windows doesn't ask, since a security key works without Windows Hello.

**Fix:** set a screen lock, PIN or passcode, then tap Try again; the screen checks the device again.

### "This device needs setting up": no password manager (Android)

**Cause:** `MissingCredentialProvider`. Android can't say before a ceremony whether a credential provider is set up, so this shows when creating a passkey fails with Credential Manager's provider-configuration or no-create-option exception. Signing in on such a device usually comes back as `NoCredentials` instead.

**Fix:** turn on Google Password Manager or another provider with passkeys, in the device's settings.

### Windows without Windows Hello

This isn't a failure. Passkeys are still `Available`, through a security key or a phone nearby, but `SupportsDiscoverableCredentials` is false. Username-less sign-in may not find a passkey on the device itself; offer username-first sign-in (`PasskeySignInMode.Choice`, the default, or `UsernameFirst`).

## The prompt doesn't appear, or fails at once

### `InvalidOptions` and no system prompt

**Cause:** the server's options name a relying party other than `PasskeyConfiguration.RelyingPartyId`, leave it out, are malformed, or repeat a member. The authenticator refuses them before calling the platform.

**Fix:** make `RelyingPartyId` exactly the RP id the server uses: a bare lowercase host name such as `example.com`, not `www.example.com` unless that is the server's RP id.

### `PlatformFailure` right after tapping, on any platform

**Cause:** there was no window or activity to show the prompt over. On Windows the library uses the app's first MAUI window; on Android the current activity.

**Fix:** start ceremonies from a page that's on screen, not during start-up or from the background.

### Android: the ceremony fails although the device is set up

**Likely cause:** the domain doesn't vouch for the app. Check, in order:

1. `https://<rp id>/.well-known/assetlinks.json` is served, names your package, and lists both relations (`delegate_permission/common.handle_all_urls` and `delegate_permission/common.get_login_creds`).
2. Its SHA-256 fingerprint is the certificate this build was signed with. Debug and release builds use different certificates; a release build without your signing key is debug-signed, and Android won't offer passkeys for the domain. An app installed from Google Play with Play App Signing carries Google's app signing key, not your upload key, so list the SHA-256 from Play Console (App integrity, App signing). A debug build belongs on a development relying party only: never list the debug certificate's fingerprint or origin on production (see [Getting started](getting-started.md), Android step 3).
3. The server allows the app's origin, `android:apk-key-hash:` plus the unpadded base64url SHA-256 of that certificate (`PasskeyOptions.AllowedAppOrigins` in bam.useraccounts). If the origin is missing, the ceremony runs but the server refuses it; see `ServerVerificationFailed` below.

Credential Manager's DOM `SecurityError` and `NotAllowedError` map to `PlatformFailure`. Which error Android raises for each of these mistakes hasn't been checked on a device.

### iOS or Mac Catalyst: `PlatformFailure` from the sheet

**Likely cause:** the app isn't associated with the relying party. The Apple error map files everything except "cancelled" and "excluded credential" under `PlatformFailure`, and its documentation names this case.

**Fix:** the Associated Domains entitlement lists `webcredentials:<rp id>`, and `https://<rp id>/.well-known/apple-app-site-association` lists `<Team ID>.<bundle id>` under `webcredentials`. Apple fetches the file through its CDN, so a fix can take a while to reach devices.

## The prompt appears, then something goes wrong

### The person dismissed the prompt

`UserCancelled`, and `result.WasCancelled` is true. It isn't an error: the screens keep the form and show "No problem. Try again whenever you're ready." Return the person to where they were.

Only a definite dismissal counts: Credential Manager's cancellation exceptions on Android, `ASAuthorizationError` 1001 on Apple, `NTE_USER_CANCELLED` or `ERROR_CANCELLED` on Windows, or the caller's own token. A cancel that lands after the completion was sent doesn't count; the result is then what the server did.

### "No passkey for this account was found on this device" (`NoCredentials`)

**Cause:** the device holds no passkey for that account and relying party. Android reports `NoCredentialException`; Windows reports `NTE_NOT_FOUND` or `NTE_DEVICE_NOT_FOUND` when signing in. Apple doesn't report it; the system shows its own sheet.

**Fix:** sign in on the device that has the passkey, link this device from one that's signed in ("Sign in with another device"), or create an account. The sign-in failure screen offers "Create an account" when registration is on.

### "This device already has a passkey for this account" (`CredentialAlreadyRegistered`)

**Cause:** creating a passkey matched one in the server's exclude list: DOM `InvalidStateError` on Android, `ASAuthorizationError` 1006 on Apple, `NTE_EXISTS` on Windows. On Apple the exclude list isn't passed yet, so the server refuses the duplicate instead.

**Fix:** sign in with the existing passkey. The failure screen offers "Sign in instead".

### "That took too long" (`ExpiredChallenge`)

**Cause:** the platform's own timeout (DOM `TimeoutError` on Android, `ERROR_TIMEOUT` on Windows), or the server's `HandoverExpired` or `DeviceLinkExpired`.

**Fix:** try again and finish the prompt sooner.

### "Something went wrong with the passkey on this device" (`PlatformFailure`)

**Cause:** anything the platform reported that the maps don't name, including an authenticator that returned nothing. On Windows that includes a full security key (`NTE_TOKEN_KEYSET_STORAGE_FULL`).

**Fix:** try again. If it repeats, check the association setup above.

## The server refused or didn't answer

### "You're offline" (`NetworkFailure`)

**Cause:** the server couldn't be reached, the connection dropped, it answered 502, 503 or 504, or the call ran past `PasskeyHttpBackendOptions.Timeout` (30 s by default).

**Fix:** check the connection and the account endpoint address. Try again is offered.

### "The server sent an unexpected response" (`InvalidServerResponse`)

**Cause:** the server's answer isn't the contract: a redirect, a bare 404 or 405, a 5xx other than 502 to 504, a body that isn't a JSON object, a missing or over-long member, or a body over `MaxResponseBytes` (256 KB by default). A sign-in or sign-up with no `handle` is one too.

**Fix:** check the account endpoint base. The default is `https://<rp id>/account/`; a site that answers on `www` needs `AccountEndpoint` set to `https://www.<rp id>/account/`, since a redirect from the bare domain is refused. Compare the server's replies with [The backend contract](backend-contract.md).

### "The passkey couldn't be verified" (`ServerVerificationFailed`)

**Cause:** the server refused the ceremony (`ProofRefused`, `SignInFailed`, `SignUpFailed`, `PasskeyNotAdded`, `RequestRefused`, or another 4xx). A common reason is an origin the server doesn't allow: the Android app's `android:apk-key-hash:` origin, or `https://<rp id>` for iOS, Mac Catalyst and Windows (`PasskeyOptions.AllowedOrigins` in bam.useraccounts, usually already the site's own origin).

**Fix:** check the server's allowed origins and its logs. `result.Error.BackendCode` names the refusal.

### "Sign-up is closed" or "Invite code needed"

**Cause:** the server refused sign-up as `SignUpClosed` or `InviteRequired`.

**Fix:** for an invite-only server, set `PasskeyExperience.AskForInviteCode` so the registration screen asks for the code. Without it, the screen says the app can't take one.

### "That request couldn't be completed" (`InvalidOptions`) from the server

**Cause:** the server refused what was asked: `BadRequest`, `InvalidHandle`, `HandleTaken`, `EmailRequired`, a passkey that's the last one (`LastPasskey`, `LastCredential`), a key-set state that changed, and similar codes. The screens read `BackendCode` to word the common ones. A credential or recovery id that isn't base64url is refused the same way before anything is sent.

**Fix:** read `BackendCode`. For `EmailRequired`, set `AskForEmail`. For `HandleTaken`, pick another username.

### "Sign in again to continue" (`NotSignedIn`)

**Cause:** a management call found no session: it expired, the person signed out elsewhere, or the server got no cookie (401 or `NotSignedIn`). With your own `HttpClient`, check that it keeps cookies.

**Fix:** sign in again. The management screen offers "Sign in again".

### "Sign in again with your passkey, then try again" (`RecentSignInRequired`)

**Cause:** the server wants a recent passkey sign-in before adding or removing a passkey (bam.useraccounts#193), and refused even after the screen confirmed with a passkey and tried once more. Or the client can't confirm: an `IPasskeyClient` or `IPasskeyBackend` of your own that doesn't override `ConfirmRecentSignInAsync` or `BeginReauthenticationAsync`.

**Fix:** try again, or sign in again. With your own backend, implement `BeginReauthenticationAsync` (see the backend contract, "A recent sign-in").

### "Too many attempts" (`RateLimited`)

**Cause:** the server answered 429 or `RateLimited`.

**Fix:** wait and try again.

### "This isn't available in this app" (`FeatureDisabled`)

**Cause:** the operation is switched off in `PasskeyFeatures` (for example management with `EnableManagement` off, or username-less sign-in with `EnableUsernameLessAuthentication` off), or the server doesn't link devices (`DeviceLinkDisabled`: a bare 404 on a link route, or no link backend bound).

**Fix:** turn the feature on, or don't offer it. For device linking, set `OfferDeviceLinking` to false against a server without it.

### "Something went wrong" (`Unknown`)

**Cause:** an exception the library doesn't recognize, the server's `ProfileNotSaved`, or your `IPasskeyNavigator` threw. The screens log the exception's type (never its text) through a bound `Bam.Logging.ILogger`.

**Fix:** bind an `ILogger` on the registry to see the type, and check your navigator.

## The app fails at start-up

| Exception | Cause | Fix |
|---|---|---|
| `ArgumentException` naming `PasskeyConfiguration.RelyingPartyId` | Blank, or not a bare lowercase host name (a scheme, port, path, uppercase letter, trailing dot or IP address) | Use the host name only, such as `example.com` |
| `ArgumentException` naming `PasskeyBranding`, `PasskeyText`, `PasskeyMessages` or `PasskeyExperience` | A colour that isn't hex, a blank name or string, a negative radius, an undefined mode | See [Branding](branding.md) |
| `ArgumentException` naming `PasskeyFeatures` | Every feature off, or username-less sign-in on with authentication off | Turn on at least one; turn off `EnableUsernameLessAuthentication` with `EnableAuthentication` |
| `ArgumentException` naming `PasskeyHttpBackendOptions` | `AccountEndpoint` not https, with user info, a query or a fragment, on another domain, or on a host that isn't a DNS name (an IP address, an IPv6 zone id, a look-alike label, a label starting with `-` or `_`); `Timeout` or `MaxResponseBytes` not positive | Put the endpoint on the RP id or a subdomain, over https |
| `InvalidOperationException`: "No IPasskeyBackend is registered" | `IPasskeyClient` was resolved before a backend was bound | Call `AddHttpPasskeyBackend`, or bind your own `IPasskeyBackend`, first |
| `InvalidOperationException`: "Call AddPasskeyClient before AddPasskeyUi" | `AddBamPasskeyUi` ran before `AddBamPasskeys` | Swap the two calls |

## "Link a device" fails with Try again

**Cause:** your `IPasskeyNavigator` doesn't implement `DeviceApprovalRequestedAsync`. Its default throws `NotSupportedException`, which the screen reports so the button never silently does nothing. The default `DeviceLinkRequestedAsync` shows sign-in again.

**Fix:** implement both (show `ApproveDevicePage` and `LinkThisDevicePage`), or set `PasskeyExperience.OfferDeviceLinking` to false.

## Build warnings and errors

These come from [build/BamMauiPlatformTargets.props](https://github.com/BryanApellanes/bam.maui/blob/main/build/BamMauiPlatformTargets.props) and the .NET SDK.

### BAMMAUI001 (warning)

`BamPlatformTargets='...' does not come from the command line ... and is ignored`

**Cause:** `BamPlatformTargets` is set in the environment (in any letter case) or by a props file. Only a global property counts, so bam.maui ignores it and builds its platform targets as usual. That's deliberate: an exported variable would reach every build in the shell, an app's included.

**Fix:** unset the variable. For a test-only `net10.0` build, pass `-p:BamPlatformTargets=false` on the command line.

### BAMMAUI002 (error, on pack)

`... would be packed without its <platforms> target(s) ...`

**Cause:** `dotnet pack` was about to make a package missing one of the four platform targets (android, ios, maccatalyst, windows). Apps on the missing platforms would get the `net10.0` build and no native authenticator. It happens inside `bamtk.sln`, with `-p:BamPlatformTargets=false` or `BamMauiPlatformTargets=false`, from a `Directory.Build.rsp`, and on any host but Windows (macOS has no Windows target; Linux has none of the four).

**Fix:** pack on Windows with the MAUI workload, outside `bamtk.sln`, without those switches.

### BAMMAUI003 (warning, on pack)

**Cause:** the same partial package, let through on purpose with `-p:BamAllowPartialPack=true` on the command line. An exported `BamAllowPartialPack` is ignored.

**Fix:** don't publish that package.

### BAMMAUI004 (error, in an app that references bam.maui by project)

`<app> (net10.0-android) would get the platform-free net10.0 build of bam.maui and bam.maui.devicekeys ...`

**Cause:** the app imports `build/BamMauiPlatformReference.targets` (the sample does), and a library it references by project didn't build the app's platform. The app would then have no native passkey authenticator and `NativeDeviceKeyStore.ForThisDevice()` would return null. It happens on Linux, where only `net10.0` is built unless asked; with `-p:BamPlatformTargets=false` or `-p:BamMauiPlatformTargets=false` on an app build; and for a Windows app below `windows10.0.19041.0`.

**Fix:** on Linux, pass `-p:BamMauiAndroidOnLinux=true` for an Android app (Apple targets need macOS or Windows). Drop those switches from app builds, and target `windows10.0.19041.0` or later.

Windows is checked only in a MAUI app (`UseMaui`): a WPF or WinForms host may construct `WindowsPasskeyAuthenticator` from the `net10.0` build itself, so it isn't refused. An app that means to use the `net10.0` build sets the property `BamMauiAllowPlatformFreeBuild` to `true`; both checks honour it.

### BAMMAUI005 (error, in an app that installs the package)

`<app> (...) got the platform-free net10.0 build of BamToolkit.Maui.Passkeys ...`

**Cause:** NuGet gave a platform app the package's `net10.0` asset, which has no native authenticator. With a published package that's a MAUI Windows app below `windows10.0.19041.0`, or an app built with an older platform workload than the package's; with a partial package (`BAMMAUI003`) it's any app on a missing platform. A `net10.0` app or library, such as a test project, is never refused, and neither is a Windows app that isn't MAUI (see BAMMAUI004).

**Fix:** target `windows10.0.19041.0` or later, update the platform workload, or use a package packed with every platform. To use the `net10.0` build on purpose, set `BamMauiAllowPlatformFreeBuild` to `true`.

### NETSDK1147

`To build this project, the following workloads must be installed: ...`

**Cause:** a platform target (android, ios, maccatalyst or windows) is being built or restored without the MAUI workload.

**Fix:** `dotnet workload install maui`. A `net10.0`-only build doesn't need it: that's a build inside `bamtk.sln`, one with `-p:BamPlatformTargets=false` (test projects only), or any build on Linux. Never use those for an app.

## See also

- [Errors](../bam.maui/README.md#errors) and [Screens](../bam.maui/README.md#screens) in the library reference: the full platform error maps and what each failure screen offers.
- [Platform setup](../bam.maui/README.md#platform-setup).
