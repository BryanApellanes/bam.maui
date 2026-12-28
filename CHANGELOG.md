# Changelog

## Unreleased

### The new device's side of relay pairing (bam.maui#157, part 2 of 3)
- New `JoinConversation`: runs a join over an `IJoinTransport`. It shows the account's short name and then the code (`JoinShown`), stores the join before posting the reveal, asks "Does your other device say it added this one?" once a verified chain lists this device, saves the profile before marking "yes", and sends the confirmation. `ResumeAsync` picks up a stored join after a restart (a saved profile listing this device counts as "yes"); `UseChainTextAsync` takes the chain as text when the relay couldn't carry it; `CancelAsync` and `DeleteKeysAsync` follow the design's rules for who may delete the new keys. Results are `JoinStep` cases.
- Every wait and send is bounded by `JoinConversationOptions.WaitLimit` (the pairing window by default), and a send the server didn't answer is sent again unchanged. A confirmation the server refuses for good (`DeviceLinkDenied`, `PairingWindowClosed`) finishes without a passkey instead of being retried.

### Stored joins and adds, and removing a device (bam.maui#157, part 1 of 3)
- New `IPendingJoinStore` / `PendingJoinStore`: the new device's unfinished joins (`PendingJoinRecord`: the link, the invite, the challenge, the key ids and fingerprints, the reveal, the code, when the person said "yes" and when this device saw it was added), kept in the profile vault's secure store so a join can resume after a restart. `ToPendingJoin` gives the join back as `DevicePairing` takes it; `ToString` never shows the link secret, the reveal or the code.
- New `IPendingAddStore` / `PendingAddStore`: the existing device's unfinished adds (`PendingAddRecord`: the link id, the new device's fingerprint, whether `Added` and the chain were sent, when `Paired` was first read, and when "Remove" was tapped). The signed chain goes in the app file store, and the record names it by length and head hash: a file that isn't that chain is never returned. `UpdateAsync` changes the record and keeps the chain, its anchor and the account.
- Both stores are built like `ProfileVault` over the same storage. Keys and chain file names carry the level, so dev, test and prod builds keep apart. One lock is shared by every instance over a secure store. The index of ids has a backup copy, and an index whose copies are both damaged is rebuilt from the ids still backed by a record. A save lists the id before writing the record; a removal deletes the record, then the chain, then the index entry, so no record is ever left that nothing lists. A save that stops before its record leaves no new chain file, and a replacing save that stops keeps the old chain. Listing the adds clears chain files that no record names.
- Each record has its own random id (`PendingPairingIds`), so a second join or add never overwrites an unresolved one. A record that is damaged or from a newer app is listed by `ListUnreadableAsync`, never overwritten, and can be removed.
- New `AccountDeviceRemoval.RemoveAsync`: signs `remove-device` (retired) for another device the chain lists, with this device's prompt. It refuses this device itself, and refuses when it can't read this device's key, before any prompt. A device the chain no longer lists gives `NotListed` and signs nothing.

### Pairing transports, the chain message and the account short name (bam.maui#156)
- New in bam.maui.accounts: `IInviteTransport` (existing device) and `IJoinTransport` (new device), the carrier for the four pairing messages, the chain and the ends. They carry text and don't parse it.
- `RelayPairingTransport` posts and polls the account server's per-link mailbox under `account/devices/link/pair/`. It reads again every `RelayPairingOptions.PollInterval` (3 seconds) through "not yet", a dropped or stalled connection, a rate limit, a call over `RelayPairingOptions.Timeout` (30 seconds) and a gateway's 502, 503 or 504. It stops on the text, an end, a refusal or the caller's token. An end is final. The transport counts the new device as added once an answer carries `addedUtc`, once the `Added` or `Chain` text is read, or once the existing device has posted either and the server took it, and it remembers that. A post answered with an end wasn't stored, so it doesn't count. A cancel during a call is a cancellation, never `Unreachable`. `Unreachable` on a send means the outcome is unknown, and re-sending the same text is safe. `RelayPairingOptions` values must be positive. The link secret goes only on the new device's calls. `RelayPairingLink.ToString` never shows it, and no exception holds it or any message text.
- `TextPairingTransport` carries the same messages as text the app shows and asks for: face to face, and the fallback for a chain the relay can't take.
- `PairingEnd` says why a pairing ended (`PairingEndReason`), which side ended it (`PairingSide`), and whether that came after the existing device added the new one. `PairingTransportException.Code` gives a server refusal's code, or the transport's own `Unreachable`, `InvalidResponse` or `PairingTooLarge`.
- `ChainMessage` writes the account key chain as `bam-chain.1.` text. `FitsSlot` says whether it fits the relay's 48 KB chain slot, and `TryParse` reads up to 1 MB.
- `AccountShortName.Format` gives the account name people compare: the first 20 hex characters of the account id, in five groups of four.

### Device links have a purpose, and approvals say whether they are a pairing (bam.maui#155)
- New `DeviceLinkPurpose` (`Passkey`, the default, and `Pair`) on `DeviceLinkRequest`, `DeviceLinkTicket` (as the server echoed it) and `DeviceLinkPreview`. A missing or unknown value reads as `Passkey`, so a server that doesn't know the field never yields a pairing.
- `RequestLinkAsync` stops with `PairingDisabled` when a pairing request isn't answered with the `Pair` echo, and refuses a pairing opened for an ordinary request.
- New `IDeviceLinkClient.ApproveAsync(string code, DeviceLinkPreview preview, bool pairing, CancellationToken)`. It refuses, before the passkey prompt, with `DeviceLinkPurposeMismatch` when `pairing` doesn't match the preview's purpose. The existing `ApproveAsync(code, linkId)` sends `pairing: false`.
- New `IDeviceLinkBackend.BeginApprovalAsync(string code, bool pairing, CancellationToken)` and `DeviceLinkApproval.Pairing`; `CompleteApprovalAsync` sends the flag again. `HttpDeviceLinkBackend` sends `purpose` (pairings only) and `pairing` (both approval calls) and reads `purpose` back; see docs/backend-contract.md.
- Both new interface members have defaults for existing implementations, which refuse a pairing with `PairingDisabled` and approve ordinary links as before.
- The approve screen (`ApproveDeviceViewModel`) approves ordinary links only and says a pairing code "is for a different kind of request". New `PasskeyText` entries: `PairingUnavailableTitle`, `PairingUnavailableMessage`, `LinkPurposeMismatchMessage`.
- The approve screen refuses a pairing code as soon as it is checked, so it never asks "Let this device sign in?" for one, and Back returns to the code field. Every refusal from the new members takes its message from `PasskeyMessages`, so an app that rewords or localizes them sees its own words. `PairingDisabled` is in the contract's error table and the README.

### The move panel warns when its passkey is this session's; a removal of a passkey already gone isn't made again (bam.maui#153)
- When the passkey the move panel would remove is the one this session signed in with, the panel says removing it signs you out here. New on `PasskeyManagementViewModel`: `HandoverWarning` and `HasHandoverWarning`, with the text `PasskeyText.RemoveCurrentMessage`.
- After a recent sign-in, an open move panel follows its refreshed row, and the move panel and recovery panel open on the row as the list has it now.
- If the list refreshed after a recent sign-in no longer has the passkey being removed, the removal isn't made again; the screen says the passkeys changed while it was open, and Back shows the refreshed list. An open move or recovery panel's heirs are refreshed too, keeping the person's choice.
- New on `PasskeyFlowViewModel`: protected `Refuse(PasskeyError)`, which shows a refusal without Try again, as a refusal of typed input does.

### The recovery panel warns when the lost passkey is this session's (bam.maui#151)
- When "This device is lost" names the passkey this session signed in with, the recovery panel says removing it signs you out here, as the removal question does. Starting the recovery and "Remove without moving" both take that passkey out of sign-in.
- New on `PasskeyManagementViewModel`: `RecoveryWarning` and `HasRecoveryWarning`. The panel's text is `PasskeyText.RemoveCurrentMessage`, so an app that changed it changes both places.
- After a recent sign-in, an open recovery panel follows its refreshed row, so the warning matches the session.

### A recent sign-in before removing a passkey can't use that passkey (bam.maui#148)

- When a server asks for a recent sign-in before a removal, the confirmation names the passkey being removed (`{"removingCredentialId":"<id>"}` on `passkey/reauthentication/begin`), and the server leaves it out of the prompt (bam.useraccounts#205). Before, the person could confirm with the very passkey they were removing, and the retried removal then signed them out with no warning.
- This covers removing, removing without moving the account key, handing it over, and recovering it with a lost passkey named. If the passkey is the account's only one, the server says so (`LastPasskey`) before any prompt, and the screen shows "the last passkey" message.
- After any confirmation the list is fetched again, so "You signed in with this one" follows the passkey the session was renewed with, even when the retried call is then cancelled.
- Against a server without bam.useraccounts#205: if the passkey being removed has just become the session's, the removal isn't made again; the screen asks again, with the warning that removing it signs the person out.
- If the list can't be fetched after a confirmation, a removal isn't made again, and until a list loads no removal is asked about or made from the old rows: Remove loads the list first.
- New, with defaults for existing implementations: `IPasskeyBackend.BeginReauthenticationAsync(string?, CancellationToken)`, `IPasskeyClient.ConfirmRecentSignInAsync(string?, CancellationToken)`, and, for custom screens, `PasskeyFlowViewModel.RunRemovalAsync`, `RecentSignInConfirmedAsync` and `RecentSignInFailed`.

### Device linking names the account before the new device makes its passkey (bam.maui#145)

- Once approved, the new device's screen says which account it will join, from the creation options' `user.name` ("This device will join the account {0}. Go on only if that's your account.", `PasskeyText.LinkJoiningAccount`), as the web page does. "That's not my account" (`LinkNotMyAccount`, `LinkThisDeviceViewModel.NotMyAccountCommand`) stops without making a passkey and goes back to the name field. Options that name no readable account (missing, text that isn't valid, or two `name` members) fail as `InvalidServerResponse`; Try again claims the same link again, as for an approval with no options.
- The approving screen no longer puts the device's name inside its question. It asks "Let this device sign in to your account?" (`ApproveDeviceHeading`), then shows "It calls itself" (`ApproveDeviceCallsItself`) with the device's name and platform in a box of its own (`ApproveDeviceViewModel.PreviewName`, "Pixel 9 (Android)" as on the web page), or "It didn't say what it is." (`ApproveDeviceNoName`) when it sent neither. The line below says only when it asked (`ApproveDeviceAskedAt`). A name or platform that holds a sentence can't read as the app's words. The warning stays below.
- **Upgrading with your own text:** `ApproveDeviceQuestion` and `ApproveDeviceDetail` are obsolete and no longer shown. An app that customised or translated them should set `ApproveDeviceHeading`, `ApproveDeviceCallsItself`, `ApproveDeviceNoName` and `ApproveDeviceAskedAt` (it now shows for every device, not only one with no platform), and also the new `LinkJoiningAccount` (keep its `{0}`) and `LinkNotMyAccount`; until then those show in English.
- Nothing on the wire changes.

### Adding or removing a passkey asks for a recent sign-in when the server wants one (bam.maui#144)

- A server may refuse adding or removing a passkey until the person has signed in with a passkey recently (bam.useraccounts#193). Its 403 `RecentSignInRequired` used to read as `ServerVerificationFailed`, with no way forward but signing in again. It is now its own category, `PasskeyErrorCategory.RecentSignInRequired`.
- The passkey screens then say "Confirm it's you with your passkey to continue." (`PasskeyText.ConfirmingRecentSignIn`), ask for a passkey, and make the same call again, once. A second refusal is shown, with its own message (`PasskeyMessages.RecentSignInRequired`, "Sign in again with your passkey, then try again."), and isn't asked again. A dismissed prompt ends quietly.
- `IPasskeyClient.ConfirmRecentSignInAsync` does the confirming, for an app with its own screens: `IPasskeyBackend.BeginReauthenticationAsync` (`POST passkey/reauthentication/begin`), the system prompt with the server's options as sent, then `CompleteAuthenticationAsync`, which renews the session. Both new members have defaults, so a client or backend written before them still builds; see [the backend contract](docs/backend-contract.md#a-recent-sign-in).
- The new category comes after `Unknown`, so no existing value changes number.

### Android 6-11: a Keystore outage no longer reads as a removed key (bam.maui#49)

- Before Android 12, `KeyStore.getKey` answers null when the Keystore service can't be reached, as well as when there is no key, so a healthy key the store made could read as `KeyInvalidated`. A null for a noted key is now checked again with a second lookup on a freshly loaded keystore, and a key the keystore still lists after both is `PlatformFailure` (`LegacyKeyLookup`). An outage lists no keys rather than failing, so one that spans both lookups and the listing still reads as `KeyInvalidated`. Android 11 reports a key it invalidated when the lock screen was cleared as an `UnrecoverableKeyException` whose cause is the service's error, which used to read as `PlatformFailure`. Below Android 12, a load error now counts as "no key" only when that error says the key isn't found, was invalidated, or has no master key to decrypt it (`UNINITIALIZED`, what the API 30 emulator gives after the lock screen is cleared; a readable key never gives it) (`LegacyKeystoreErrors`). Any other error, such as a system error or a locked keystore, stays `PlatformFailure`. The failure message names the error's code.
- Android 11 also throws `KeyStoreException` when deleting such a key, and throws the same way when the service fails. On Android 7-11 a delete that throws is now retried once on a freshly loaded keystore (`LegacyKeyDelete`): only a second delete that succeeds counts as done, and a second error is reported. Android 6 gets no retry, because its `deleteEntry` returns quietly both for a missing entry and for a failing service. A deleted entry the OS had invalidated now reports that it existed.
- The `currentset.` note is cleared before a key is made, so a crash mid-create leaves the weaker answer (`Biometry`).
- The emulator job also runs the device-key probe on API 30.

### CI checks fingerprint-gated keys on the emulator (bam.maui#49)

- The sample's probe steps can name a fingerprint key: `create:biometry` (any enrolled fingerprint) or `create:currentset` (the fingerprints enrolled when it was made), and likewise for `status`, `sign` and `delete`.
- `build/fingerprint-probe.sh` enrols a fingerprint, signs with both keys by a touch, enrols a second fingerprint, and checks that the `Biometry` key still signs while the `BiometryCurrentSet` key reports `KeyInvalidated`. The emulator job runs it, and `build/fingerprint-probe.test.sh` checks its verdicts against a stub adb.
- The probe scripts' shared helpers moved to `build/probe-lib.sh`.
- **Fix, Android:** a `Biometry` key read back as `BiometryCurrentSet`. `KeyInfo.isInvalidatedByBiometricEnrollment` answers true for a key made with `setInvalidatedByBiometricEnrollment(false)`, though the key survives a new enrolment (the emulator run showed both). The store now notes each key it binds to the enrolled set and reads a biometric-only key's access from that note, so a missing note reads as the weaker `Biometry`. A `BiometryCurrentSet` key made before this version reads back as `Biometry`, but is still invalidated by a new enrolment.

### The attestation status fetch is bounded and checked (bam.maui#140)

- `GoogleAttestationStatusSource` reads at most 4 MB of Google's status list, whether or not the answer says its length, and stops reading past that.
- It takes the list only from `https://android.googleapis.com`, checking the address the answer finally came from, because a host's `HttpClient` may follow redirects.
- A verifier that gives up on its own timeout makes `AddDeviceAsync` return `DeviceAddition.CheckUnavailable`, as a failed fetch does. Nothing is signed and the same code can be tried again. Before, that exception escaped `AddDeviceAsync`.

### Pairing checks a joining device's key attestation (bam.maui#116)

- **Why:** a joining device used to say how its keys were held, and the chain recorded that as it was said.
- **The joining device:** creates its device key with an attestation challenge made from the invite's account, level and nonce (`IJoinAttestationVerifier.JoinChallengeFor`). It carries the platform's attestation in `JoinRequest.Attestation`, inside the signed payload and the commitment. The join payload is now `bam.maui.join.v2`.
- **The existing device:** checks the attestation before its own prompt, with bam.encryption's Android verifier (`AndroidJoinAttestationVerifier`).
  - One that doesn't verify ends the join: "This device couldn't prove its keys are in secure hardware: …".
  - The chain records the protection proved, not the one claimed.
  - `DeviceAddition.Added.Hardware` says `Verified`.
- **A device with no attestation** (Windows and Apple for now) still joins as `Unverified`, and the existing device's prompt adds "Its hardware can't be checked." A helper made with `requireAttestation: true` refuses it instead. Nothing tells an Android device from one that can't attest, so an Android device that leaves its attestation out is treated the same way.
- **Revocation:** Google's status list is required by default. `GoogleAttestationStatusSource` fetches it from `https://android.googleapis.com/attestation/status`, keeps it 12 hours, and falls back to a copy under a day old when a fetch fails. With no source, every Android attestation is refused, so a host that pairs Android devices passes one to `DevicePairing`.
- **Size:** a real Android chain is 4–6 KB of DER, which makes a join request 8–11 KB of text and a reveal 11–15 KB. `JoinRequest` text may now be up to 24 KB, and a reveal up to about 33 KB. That's more than one QR code holds. Carrying it is the transport's job (bam.maui#117's relay, or a multi-part QR code).
- **A check that can't be made** (Google's list couldn't be fetched) returns `DeviceAddition.CheckUnavailable`: nothing is signed, the invite stays open, and the same code can be tried again. Code that switches on `DeviceAddition` has a new case.
- **An unattested StrongBox claim** is recorded as `Hardware`; only a verified attestation records more.
- **Android's signing prompt** now has the fixed title "Confirm it's you" and shows the reason as its description, which wraps. This applies to every signing prompt in `bam.maui.devicekeys`, not only pairing.

### A reusable app shell, `bam.maui.hosting` (bam.maui#30)

- **What it is:** the parts of an app's start-up that aren't about passkeys, so a second app (the social app, bam.maui#136) starts the same way as the sample:
  - `BundledSettings` reads an app's settings strictly: unknown members, repeated keys, trailing commas and numeric enums are refused, and errors name the member, never a value. An app's settings class implements `IAppSettings` (its app name and a `Validate` check).
  - `build/Bam.Maui.Level.props` picks dev, test or prod (Debug dev, Release prod, `-p:BamAppLevel` to choose) and embeds that level's settings file under one name.
  - `BamApp` is a one-window app titled with the level's app name, opening on its navigator's start page, or on another page first when an app overrides `FirstPage` (the sample's fixture screens).
  - `AppNavigation` replaces the window's root or pushes a page on top of it, and throws `AppWindowClosedException` when there's no window.
  - `BamMauiApp.Create` reads and checks the settings, makes the `ServiceRegistry` and the navigation host, registers them with MAUI, then runs the app's own registrations.
- **The sample runs on it.** Nothing changes for someone using it: the same window titles, start page, Account item and fixtures. `SampleWindowClosedException` is now the shell's `AppWindowClosedException`. `-p:BamSampleLevel` still works.
- **Not in the shell:** passkeys, accounts and device keys, which each app wires up itself, and theming, which waits for `bam.theme` (bamtk#549).

### The sample app has an Account tab (bam.maui#119)

- **Where:** an **Account** item in the sign-in page's toolbar, with no sign-in needed: a profile is this device's keys, not a session. It's there when the settings name an `accountLevel`. Dev and test do; prod leaves it out until adding a second device ships.
- **What it does:** lists the profiles saved on this device at that level, creates one with the device's own prompt, and deletes one on a separate second tap within 5 seconds. Deleting removes the record, then both keys it names.
- **What it won't do:**
  - **Profiles that can still be recovered** aren't offered for delete, and the tab never saves them. That's one whose history file can be fetched again (`ChainNeeded`), and one whose keys stopped working (`KeysUnusable`, which the library says to recover, not delete). A delete reads the profile again first.
  - **Protection** is never shown as verified.
  - **One operation at a time.** A page opened during one shows that it's working, and shows the result when it ends.
  - **Create** isn't offered where it can't work, such as Windows' TPM store, which can't prompt. The tab shows the reason instead.
- **The lockout warning follows the profiles:** it shows while this device is a listed profile's only device, after a restart too, and goes once the profile is deleted.
- **Failures:**
  - A create is called created only when the profile reads back. A save that fails, or a write the store drops, deletes the new keys and the chain file.
  - A vault that fails after removing a record still gets the keys deleted.
  - A damaged record's keys can't be found, and the tab says they may remain.
- **Storage:** `MauiSecureValueStore` puts `ISecureValueStore` over MAUI's `SecureStorage`. It reads every write back, because MAUI's Android store can drop one and report success. `RemoveAsync` says whether there was a value. Chain files go in `DirectoryAppFileStore` under the app-data folder's `accounts` directory.
- **Nothing is backed up or transferred:** Android's manifest now has data extraction rules that exclude every domain from cloud backup and device-to-device transfer, since `allowBackup="false"` alone doesn't stop transfers on some Android 12+ devices. The sample README's "Account profiles" section tells integrators what to do.
- **`AccountKeyService.Unsupported(capabilities)`** is public, so a screen can check before offering Create.

### Account chains move out of the secure store (bam.maui#36)

- **Why:** the secure store (MAUI's `SecureStorage`) is meant for small values, but a profile record carried its whole chain: about 1 KB at genesis, and up to 1,024 entries.
- **The record (version 2)** now holds the key ids, the label, and the chain's length and head hash. The chain, which is public and signed, is a file in a new `IAppFileStore`, named for the account and for that chain (`bam.accounts.<level>.chain.<account hash>.<length>.<head hash>`).
- **The record is the one commit point.** A save writes the new chain's file, then the record, then removes the account's other chain files. A stop at any step loads the old profile or the new one, whether or not the new chain extends the old (a fork, or a shorter chain). A clean-up that fails doesn't fail the save; a later save or delete removes the leftover.
- **Loading:** the file the record names must hold exactly that chain, and it must verify. With every link intact, the file is the chain the record names, so a chain for another account or level means the record is wrong: `Unreadable`. With a link broken, an entry below the head was changed, and that's the file's fault. When the file is missing, damaged (even below the head), or holds another chain (rolled back or replaced, or app files lost on an iOS reinstall), the load is the new `ProfileLoad.ChainNeeded`. It carries the account, both key ids, the label, and the length and head. It's only returned when the record's own fields check out; otherwise the load is `Unreadable`. A file store that fails is `Unavailable`.
- **Recovering:** `ProfileVault.SaveRecoveredAsync(needed, pulled)` saves a chain pulled from elsewhere only if it reaches the saved anchor (`ChainNeeded.Admits`: at least that length, ending in that head there), so a stale or hostile source can't move the device back to an older chain. It also refuses when the saved record (chain length and head, label, key ids) changed since the load. `Admits` doesn't verify the chain; the save does. Never recover through `SaveAsync`, which takes any chain that verifies.
- **Loads, saves and deletes over one secure store are serialized,** so a load never meets a save halfway. A delete removes the record, then the account's chain files; a file that can't be removed is left for a later delete or save. Version 1 records, with the chain inside, still load, and their next save writes version 2.
- **`DirectoryAppFileStore`** keeps files in one folder: on a device, a folder in MAUI's `FileSystem.AppDataDirectory`.
  - Each write goes to a temporary file in the same folder that then replaces the file, so a stop leaves the old content whole. Temporary names start with `.`, which no stored name can, so they never show in a listing or meet a stored name. A delete removes only that name's temporary files left by a stopped write.
  - Reads, writes and deletes of one file are serialized within the process (Windows refuses a replace or delete on an open file), and reads share the file with other processes.
  - **`AppFileName`** accepts only names that mean the same file everywhere: lowercase ASCII letters, digits, `.`, `-` and `_`; not starting or ending with `.`; and not a Windows device name.
- **`InMemoryAppFileStore`** is for tests. `IAppFileStore.ListAsync(prefix)` lists names.
- **Breaking (preview):** `ProfileVault`'s constructor takes the file store after the secure store. Pair one file store with one secure store.

### Adding a second device as a second authority (bam.maui#36)

- **`DevicePairing` (Q5 a), four text messages the caller carries (a QR code each way, face to face):**
  1. The existing device makes a `DeviceInvite`: the account, its level, a nonce, and an expiry of five minutes by default, at most 30. It isn't secret.
  2. The new device runs `JoinAsync`. It makes hardware-backed device and request keys in the level's scope, signs a `JoinRequest` with the new device key behind its owner's prompt, and sends only a `JoinCommitment` to it.
  3. The existing device runs `AcceptCommitment`, which records the commitment and answers with a random `JoinChallenge`.
  4. The new device runs `Reveal`, which sends the `JoinReveal` and shows a six-digit code. The owner types that code into the existing device.
- **The code (`JoinCode`)** is a hash of the committed request, the new device's secret and the existing device's challenge. Someone who sees every message can't make a request with the same code: they are committed before they see the challenge. A request swapped in at the reveal fails the commitment and cancels the invite.
- **`AddDeviceAsync` checks, all before its prompt:**
  - an open invite;
  - the reveal against the commitment;
  - the code (spaces and dashes ignored, and digits from any script accepted);
  - account and level;
  - a signature over every field;
  - two different keys;
  - hardware protection;
  - keys not already on the chain.

  Then it appends `add-device` with a neutral label numbered after the devices already there ("Phone 2").
- **One challenge per join:** a join answers one challenge, on the instance that started it. The same challenge again gets the same code, so a QR code read twice still works. A different one ends the join, so a middleman can't pick a challenge that makes the owner's code match its own request.
- **Invites:** each is single-use, held by the `DevicePairing` that issued it, and takes one commitment. The same commitment twice gets the same challenge. A different second commitment cancels it, unless the owner is already approving (then it's only refused). A bad reveal also cancels it, as do, three wrong codes, or a used or expired invite. A cancelled prompt or a store failure leaves it open, and it's released however the add ends. Keep one `DevicePairing` per app process.
- **Finishing:** the new device reads the new chain with `CompleteJoin` (`Joined`, `NotYet` or `Rejected`) and saves its own profile. `CancelJoinAsync` deletes the keys of a join that won't finish, but keeps them once the chain it's given lists the device. Every failed join deletes what it made.
- **Clock skew:** the new device allows its clock to run up to two minutes fast when it checks an invite's expiry.
- **Not covered yet:** the protection a device claims isn't attested (bam.maui#116), and pairing through a relay is bam.maui#117.
- **`SecondAuthority`:** the choices for the creation step, and the warning shown on skip. A second device works now; a recovery passkey and a security key are "Available soon" until bam.protocol#253.

### Keeping account profiles between runs (bam.maui#36)

Added
- `IProfileVault` and `ProfileVault`: save, list, load and forget this device's account profiles. A profile holds the account id, level, device label, the store ids of its keys, and the chain. Each level keeps its own records and index under `bam.accounts.<level>.`, so a dev build and a prod build on one device keep apart, as their keys do.
- **Loading and saving make the same checks:**
  - the chain verifies with the level's verifier and belongs to the account and level;
  - both key ids are valid, different, and in the level's key scope;
  - the device key is in the device key store and is a current device on the chain;
  - the request key is the one the chain lists for that device.

  A record that fails is `ProfileLoad.Unreadable` and is left in place. A profile that fails can't be saved, so a good record is never replaced by one that won't load.
- **Distinct load results:**
  - a store failure is `ProfileLoad.Unavailable` (try again);
  - a record from a newer app is `ProfileLoad.SavedByNewerVersion` (keep it; the version is read before anything else, and a save won't overwrite it);
  - a key the OS removed is `ProfileLoad.KeysUnusable`, which carries the account id and verified chain (recover, don't delete);
  - none of these is reported as bad data.
- **Index:**
  - The index has a backup copy (`index.backup`).
  - A missing or damaged index is rebuilt from the backup, the account ids still readable in every damaged copy (all kept under `index.damaged`), and the level's device keys (an account created here has its genesis key's fingerprint as its id), keeping only ids with a saved record.
  - `ProfileList.State` says when the index was rebuilt. A rebuild without a readable backup can miss an account this device joined later, if its id isn't readable in a damaged copy.
  - When the copies are unusable and the key listing fails, the state is `Incomplete`, nothing is rewritten, and a save throws, so the index never shrinks unseen.
  - Index updates are serialized per secure store; register one `ISecureValueStore` per underlying storage.
- Forgetting a profile leaves its device keys alone, scrubs its id from the kept damaged copies, and a rebuilt index doesn't bring the profile back. Deleting the keys is the "delete my profile" step, which comes later.
- `ISecureValueStore` is the seam the vault stores through, with `InMemorySecureValueStore` for tests. The MAUI `SecureStorage` adapter comes with the account screens.

Changed
- **Pushes:**
  - Each push target now starts on its own task, so a target that blocks before returning can't hold up the caller or the targets after it.
  - The wait has its own timer. When a push times out or the caller cancels, the target's token is cancelled on the thread pool, so a cancellation callback that throws or blocks can't end the process or hold the push.
  - A push whose token is already cancelled doesn't reach the target. An answer that arrives just as the timer fires counts as the answer.
- `PushTimeout` must be at most `AccountKeyServiceOptions.MaxPushTimeout` (about 24.8 days).

### Creating an account profile in the app (bam.maui#36)

Added
- New project `bam.maui.accounts` (`Bam.Maui.Accounts`, net10.0), separate from the passkeys library so a passkey-only app doesn't take bam.protocol.
- `AccountKeyService.CreateAsync(kind, promptReason)` creates two hardware keys in the level's own scope (`acct.dev`, `acct.test`, `acct.prod`). One asks for a biometric or the passcode and signs chain entries; the other signs requests without a prompt. It signs the genesis entry with one prompt through bam.protocol's `AccountKeyChainAppender` (bam.protocol#276). The keys are created off the caller's thread.
- The genesis entry carries the level (`AccountKeyServiceOptions.Level`, required) and a neutral device label from `NeutralDeviceLabel` ("Phone 1"), so no friendly name reaches the chain.
- Creation returns an `AccountCreation` case and never throws, even when the store throws. When it fails, it deletes any key it made. A device without hardware keys, or without both a prompting and a prompt-free key, is `Unsupported` before any key is made.
- Creation pushes nothing. The app saves the profile, then calls `PushAsync` with the genesis envelope, which sends to every `IChainPushTarget` at once. Each target has a timeout (`PushTimeout`, 15 s by default), and one target failing, hanging or answering nothing doesn't stop or hold up the rest. The push targets themselves (linked domains, the key repository) come later, because where the chain's home is is still open.

### The nuget package packs from inputs its tag names (bam.maui#111)

Changed
- `nuget.yml`'s pack job checks bamtk out at `build/release-bamtk.commit`, the sample release's pin. It installs the pinned toolchain with `build/install-dotnet-verified.ps1`, and restores from a committed `bam.maui/packages.release.lock.json` in locked mode (`build/pack-nuget.sh --locked`). Before, it packed bamtk's tip with the newest 10.0 SDK and resolved packages freely.
- The toolchain pins moved from the top of `sample.yml` to `build/release-toolchain.pins`, which `build/load-release-toolchain.sh` checks and loads in each job that installs it.
- `build/release-lock.sh` takes the lock files to guard. The library's lock file is used only when `BamMauiPackageLock=true`, so ordinary builds, the tests and the sample never touch it.
- Every pull request's build job also packs the library that way, as a dry run, after building the sample against the pin.

### The release pins bamtk with bam.encryption#80, and its branch checks can't be shadowed by a tag (bam.maui#106, bam.maui#107)

Changed
- `build/release-bamtk.commit` moves to bamtk `9fe5cc57` (bamtk#502). That commit includes bam.encryption#80, so a release ships device-key messages without the scope, and bam.maui#105's build and emulator jobs passed on it. The package set is unchanged, so the lock file is too.
- The release job's "tag is on main" check, the nuget workflow's two such checks, and `build/checkout-bamtk-pin.sh` compare against `refs/remotes/origin/main` and `refs/remotes/origin/bamtk`. A tag named `origin/main` or `origin/bamtk` would otherwise have been read in place of the branch. The pin script's test now covers a shadowing tag, and the old script fails it.

### The sample's release builds a framework and package set its tag names (bam.maui#102)

Changed
- The release job checks bamtk out at the commit in `build/release-bamtk.commit`, not bamtk's tip, so the framework built beside the signing key is fixed by the tagged commit. New `build/checkout-bamtk-pin.sh` refuses a pin that isn't a full commit id or isn't on bamtk's `bamtk` branch, and has its own test. On a release tag the emulator smoke test builds the pinned commit too.
- Release builds of the sample restore from a committed `packages.release.lock.json`, generated with the release's pinned SDK. The release job restores in locked mode and fails if a listed package's version or content hash would change. New `build/release-lock.sh` fails it as well if the file is missing or the build changed it, since locked mode writes a new one when there's none. Debug builds don't read the file. The runtime and Windows SDK packs aren't in it; the pinned SDK fixes their versions.
- The release toolchain pins moved to `RELEASE_*` values at the top of `sample.yml`, shared with the build job.
- Every pull request's build job ends by installing the release's toolchain and building the sample in Release for Android and Windows, against the pinned bamtk with the lock file in locked mode.

### Android Keystore failures don't repeat the OS's own text (bam.maui#103)

Changed
- `AndroidKeystorePlatform` reports the exception's type name, not its message, when key creation, key loading or a permission check fails. A failure's message becomes the `DeviceKeyError.Message` a caller may log, and Keystore text can quote the native key name, which embeds the scope (bam.encryption#79). Callers lose that detail: `NativeKeyException` is internal and only its message reaches them, so the OS text is now seen only under a debugger. A test parses every `NativeKeyException` construction in the adapters' source, requires each one to be read, and fails if an argument uses an exception's message or description properties, or `ex` itself other than `ex.GetType().Name` or the trailing inner exception. A message built in a local variable first isn't seen.

### The sample's release job runs only a toolchain it has checked (bam.maui#89)

Changed
- The `release` job installs .NET with `build/install-dotnet-verified.ps1`, because it holds the signing key afterwards.
  - It downloads the SDK zip from Microsoft's release URL and checks it against a pinned SHA-512 before reading any of it. The hash pins the exact bytes, so `dotnet-install.ps1` isn't used: it unpacks before anything could check the archive, and it doesn't keep entries inside its target folder.
  - The zip is unpacked with `ZipFile.ExtractToDirectory`, which refuses an entry that would land outside the install folder.
  - SDK 10.0.405 and MAUI workload set 10.0.405.2 are installed by exact version, and the job fails if anything else got installed.

### Device-key failures name the key's alias, never its scope (bam.encryption#79)

Changed
- `NativeDeviceKeyStore`'s `AlreadyExists` and `KeyInvalidated` messages name the alias only ("A key 'phone' already exists in this scope."). A scope can be an account or derived handle, so it must not reach a log; bam.encryption makes the same change for its own stores and `DeviceKeyId.ToString()`.

### Sign-in results, passkey records and link requests no longer print their fields (bam.maui#98)

Changed
- `PasskeySignIn`, `PasskeyCredential`, `DeviceLinkRequest` and `DeviceLinkPreview` print their type name only, so a handle, display name, credential id, passkey name, device name or link id can't reach a log through string formatting. A device name is often the device's own ("Ada's Pixel"), and the link flow also uses it as the new passkey's name. All four join the redaction sweep (21 types). Code that relied on the generated text, such as a debugger's default view, now shows the type name.

### Every redacted ToString is pinned by a test (bam.maui#96)

Changed
- A test sweeps the 17 types that must print their type name only, so that secrets, challenges, ceremony ids and personal data never reach a log through string formatting: the ceremony, key-set and device-link records, the WebAuthn payloads, and the native WebAuthn requests. A second test checks that a `PasskeyProfile` prints neither its email nor its display name. Every string field is filled with a marker first, so an override that prints a field only when it is set fails too. Three of the 17 overrides (`PasskeyProfile`, `WebAuthnRequestOptions` and `WebAuthnRegistrationResponse`) had no test before.

### A test keeps the link secret out of formatted text (bam.maui#46)

Changed
- `DeviceLinkTicket`, `DeviceLinkApproval` and an approved `DeviceLinkClaim` are pinned by a test never to print the link secret, id, code, address or WebAuthn options, directly or in an interpolated string. The overrides already shipped with device linking (bam.maui#40); nothing pinned them.

### A platform app never gets the net10.0 build silently (bam.maui#91)

Added
- An android, ios, maccatalyst or windows app that gets the platform-free `net10.0` build of the library fails to build, instead of running with no native passkey authenticator and no device-key store. The package checks apps that install it (`BAMMAUI005`): it carries an empty `buildTransitive` folder for each platform it was packed with, so only an app given the `net10.0` asset imports the check. An app referencing the libraries by project imports `build/BamMauiPlatformReference.targets` (`BAMMAUI004`); the sample does. Windows is checked only in a MAUI app (a WPF or WinForms host may construct `WindowsPasskeyAuthenticator` from `net10.0`), and `BamMauiAllowPlatformFreeBuild=true` opts an app out. `build/pack-nuget.sh` refuses a package whose `buildTransitive` folders don't mirror its `lib` folders. Seen when the sample was built for Android on Linux.

### Stacked marks capped; name fixtures in the sample (bam.maui#74)

Changed
- The screens keep at most 8 combining marks (non-spacing, enclosing or spacing) in a row on one character of a server's text (a passkey's name and device, the signed-in name, a device link's device name, platform and warning) and drop the rest. On Windows each mark past what the font stacks drew as its own dotted circle, so a name of one letter and 127 marks wrapped a passkey row and ran off the edge of the approval question. Android stacks them in place and wasn't affected. Vietnamese, Hebrew with points and cantillation, Tibetan and Devanagari are unchanged.

Added
- Dev and test builds of the sample open on the passkey list or approval screen with fixture names (`--es fixture <key>` on Android, `--fixture <key>` on Windows), to check how names render without a backend. See the sample README.

### A scriptable device-key probe in the sample (bam.maui#86)

Added
- Dev and test builds of the sample run one device-key step per `am start --es probe <step>` (`status`, `create`, `sign`, `delete`) without signing in, and write one `probe <step> <outcome> <detail>` line to logcat under `BamProbe`. Steps queue and run one at a time, in the order sent, for the CI emulator job (bam.maui#48). Prod builds don't contain it. See the sample README.

### No old code while the next one loads (bam.maui#84)

Fixed
- On the link-this-device screen, cancelling a wait and asking for a new code showed the cancelled request's code until the new one arrived, because the old ticket was kept. Starting a request now drops the previous ticket, so nothing shows until the new code is in.

### Package id (nuget prefix decision)

Changed
- The nuget.org package is `BamToolkit.Maui.Passkeys`, not `bam.maui`: nuget.org can't reserve `Bam.*` for the owner, so packages use the `BamToolkit.` prefix. Nothing was published as `bam.maui`. The namespace is still `Bam.Maui.Passkeys`, and the package now depends on `BamToolkit.Base`.

### A device-link code the person can type (bam.maui#81)

Changed
- The link-this-device screen shows `DeviceLinkTicket.UserCode` only when it is ASCII letters, digits and `-`, at most 32 characters, whatever the `IDeviceLinkBackend`. Any other code (a bidi control, a look-alike letter, a space, an underscore, too long, empty) ends the request as `InvalidServerResponse`, so no code that can't be read out or typed is ever shown. `HttpDeviceLinkBackend` refuses such a code the same way.

Added
- `DeviceLinkCode.IsShowable` and `DeviceLinkCode.MaxLength` (32), the shared rule.

### An account endpoint on a plain DNS host (bam.maui#80)

Fixed
- `PasskeyHttpBackendOptions.AccountEndpoint` is refused at startup, with an `ArgumentException` naming it, when its host isn't a DNS name: an IPv6 address with a zone id that ends in the relying party's name, a look-alike label that can't be mapped to punycode, a character that normalizes to punctuation (U+037E), or a label that starts with `-` or `_` or is over 63 characters. Before, a zone-id endpoint (`https://[2001:db8::1%25.example.com]/account/`) passed the relying-party check and resolved to the bare IPv6 address `https://[2001:db8::1]/account/`, so the session cookie and ceremonies would have gone off the relying party; hosts such as U+037E failed with a `UriFormatException` instead of naming the option. An internationalized subdomain is still accepted and checked in its punycode spelling. The host rule is shared with `DeviceLinkAddress` (bam.maui#76).

### The approval address, whatever the backend (bam.maui#76)

Changed
- The link-this-device screen checks `DeviceLinkTicket.VerificationUri` itself, so a custom `IDeviceLinkBackend` can't put another site's address on screen. It shows the address only when it is https, on the relying party id or a subdomain of it, with a plain DNS host of letters, digits, `-`, `.` and `_` (no look-alike or right-to-left labels, no IPv6 zone ids; an `xn--` host is kept), no user info, and at most 2,048 characters before and after normalizing. Otherwise the screen shows the code alone. The HTTP backend keeps its stricter rule: the account endpoint's own host and port.
- `PasskeyText.WithIsolatedName` cleans the name itself (cleaning twice changes nothing), so a bidi control in a name can't close the isolate early, whoever calls it.
- `DisplayText` (internal) moved to `Passkeys/Configuration`, next to `PasskeyText`.

Added
- `DeviceLinkAddress`, the shared check: `OnSiteOrNull` (account endpoint host and port) and `OnRelyingPartyOrNull` (relying party or subdomain), with `MaxLength` 2,048.
- `PasskeyError.Message` documents that the screens show it as is, so a custom `IPasskeyClient` that builds its own errors must keep it display-safe.

### Names on screen (bam.maui#71)

Changed
- The screens clean server-supplied names again with the `DisplayText` rule, so a custom `IPasskeyBackend` or `IDeviceLinkBackend` gets the same treatment as the HTTP ones. This covers the passkey rows' name and device, and the device-link preview's device name, platform and warning.
- `PasskeyText.WithIsolatedName` puts a name into a sentence between FIRST STRONG ISOLATE and POP DIRECTIONAL ISOLATE. The approval question, the approved title, the preview's platform line and the pending-recovery message use it, so a right-to-left name can't reorder the sentence's own words.
- `DisplayText` keeps an emoji flag's tags only when they are 1 to 31 lowercase tag letters or digits followed by the cancel tag.

Added
- `PasskeyText.UnnamedDevice` ("A new device") for a preview with no device name, and `PasskeyText.ApproveDeviceAskedAt` ("Asked at {0}") for one with no platform. Before, these read "Let  sign in to your account?" and ", asked at 10:42".

### Unreadable server text is a bad answer (bam.maui#72)

Fixed
- A server string holding an escaped lone surrogate made `JsonElement.GetString()` throw `InvalidOperationException`, which surfaced as `Unknown`. Each response and each set of WebAuthn options is now checked right after parsing: every member name and string value must read as text (`JsonText.AllReadable`, internal), and string reads go through `JsonText.TryRead`. This covers dates and member names as well as string values. In a response it's `InvalidServerResponse`; in WebAuthn options it's `InvalidOptions`; in a refusal, an unreadable member, error code or eligibility date is ignored on its own wherever it sits (`JsonText.TryGetLastMember`, internal), so a readable code and date still count and the category comes from the status and the code. A valid surrogate pair reads as before.

### One cleaning rule for server text on screen (bam.maui#69)

Changed
- A passkey's `name` and `device`, the sign-in's `displayName`, and a device link preview's `deviceName`, `platform` and `warning` are cleaned before they reach `PasskeyCredential`, `PasskeySignIn` and `DeviceLinkPreview`. The cleaning:
  - turns control characters and line or paragraph separators into a space;
  - drops bidi overrides, zero-width spaces and other format characters, but keeps joiners between two kept characters (emoji sequences, Persian and Indic spelling), emoji flag tags, and the visible Arabic number signs;
  - collapses whitespace and trims;
  - treats a value with nothing visible left (only marks, or only blank-looking letters) as absent.

  The device-link approval screen therefore shows the device name without a bidi override reordering its characters. Combining marks, look-alike letters and identifiers are untouched.
- A whitespace-only `PasskeyCredential.Device` shows no device line (since bam.maui#68), and the HTTP backend now never returns one.
- `PasskeyCredential.BackedUp`'s doc says the screen states it as current, so a custom `IPasskeyBackend` that can't keep it current should leave it null.

### Synced or one device (bam.maui#66)

Added
- `HttpPasskeyBackend` reads each listed passkey's optional `device` (at most 128 characters) and `backedUp`, so `PasskeyCredential.Device` and `BackedUp` are filled when the server sends them. A malformed one fails the response like any other field.
- The management rows show `PasskeyText.SyncedPasskey` or `PasskeyText.DeviceBoundPasskey` when the backend reports `backedUp` (`PasskeyItem.BackupText`, `HasBackupText`).

### Docs for integrators (bam.maui#32)

Added
- `docs/getting-started.md`, `docs/branding.md`, `docs/backend-contract.md` and `docs/troubleshooting.md`, linked from a new root `README.md`, which is the pages site's index.

Fixed
- `bam.maui/README.md`: the HTTP backend table gains the key-set recovery routes, `ceremonyId` on the two completes, and the recovery fields on `GET passkeys`. The refusal table lists every code the client maps. The management rows quote the real `PasskeyText` defaults and say a device shows only from a custom backend (bam.maui#66). The theme note names the four resources `PasskeyTheme` rewrites.
- `bam.maui.sample/README.md`: the settings table has `askForInviteCode`.
- `HttpPasskeyBackend.RequestHeaderName`'s summary says the header goes on every request, GET included.

### A Windows cancel that lands before the prompt opens is reported as a cancel (bam.maui#8)

Fixed
- `WindowsPasskeyAuthenticator`: when the caller's token has fired by the time the Windows WebAuthn call returns, the result is `UserCancelled`, whatever the call returned. A cancel that lands between the token check and the blocking call cancels an operation that hasn't started yet, so the prompt may still open and finish. Before, a passkey created or a sign-in signed after the cancel came back as a success. Whether Windows honours a cancel issued in advance still needs a check at a Windows Hello prompt, which #8 keeps open.

### Two sign-in hold edges (bam.maui#24)

Fixed
- After a stopped "Cancel the move", the sign-in screen returns to its recovery notice and `TryAgainCommand` can no longer run there. It used to stay executable on the notice and during Continue's hand-over, so running it told the app twice. More generally, a quiet failure that returns somewhere other than the form forgets the last attempt.
- A reply that says `signedOut: true` clears the cookie jar as soon as that is read, before anything else in it is checked: removing a passkey, completing a handover and completing a key-set recovery. A reply that ends the session but has a malformed `nextUrl`, or (for recovery) no `effectiveUtc`, no longer leaves the old session cookie to be sent again.

### An undefined theme mode is refused (bam.maui#29)

Fixed
- `PasskeyBranding.Validate` throws `ArgumentException` naming `PasskeyBranding.ThemeMode` when it isn't `System`, `Light` or `Dark` (for example `(PasskeyThemeMode)7`), as it already does for colours. Before, `PasskeyTheme` treated such a value like an unknown mode.

### A nuget.org package from a tag (bam.maui#33)

Added
- `.github/workflows/nuget.yml`: a tag push `maui-vX.Y.Z` or `maui-vX.Y.Z-preview.N` packs `bam.maui` on Windows and checks it. Once the owner approves the run in the `nuget` environment, it pushes exactly the package that was checked (handed over through the Actions cache and verified by SHA-256; the publishing job builds nothing) to nuget.org with trusted publishing (a short-lived key from GitHub's OIDC token; no key is stored). Run by hand, on any ref, it only packs and checks.
- `build/pack-nuget.sh`: packs and checks a package. The checks: the version form; `lib/net10.0` plus a folder for each of android, ios, maccatalyst and windows; the README; a `BamToolkit.Base` dependency; and, for every one of the owner's own dependencies (`BamToolkit.*`, or an older `bam.*` ID), that nuget.org has it at the version asked for, owned by the expected account (`BAM_NUGET_OWNER`, default `bryanapellanes`), built from the commit this package compiled against. So the package can't go out before `BamToolkit.Base` (bam.base#78), or against a `BamToolkit.Base` it wasn't tested with. The sample build runs it on every pull request.
- Package metadata on `bam.maui`: id `BamToolkit.Maui.Passkeys` (first `bam.maui`; see "Package id" above), title `Bam.Maui.Passkeys`, MIT, the repository, README and CHANGELOG. A local pack is versioned `0.1.0-dev`.

### Packing without the platform targets is refused (bam.maui#15)

Changed
- `dotnet pack` of `bam.maui` or `bam.maui.devicekeys` fails with `BAMMAUI002` unless `TargetFrameworks` holds all four platform targets (android, ios, maccatalyst, windows), so a package can't ship that leaves some apps on `lib/net10.0` (they would report passkeys unsupported). The check looks at the outcome, so it catches every way there: `bamtk.sln`, `-p:BamPlatformTargets=false`, a `Directory.Build.rsp`, an exported `BamMauiPlatformTargets=false`, a macOS host (no Windows target) or a Linux host. Packages are packed on Windows. A global `-p:BamAllowPartialPack=true` lets a deliberate partial pack through with warning `BAMMAUI003`; an exported one is ignored.
- `BAMMAUI001` is no longer raised for an ignored `BamPlatformTargets=true`, which is the default anyway.
- Docs: `-p:BamPlatformTargets=false` is for test-only builds. It reaches every project a build references, so passing it to an app's solution gives the app the `net10.0` bam.maui with no warning; a `Directory.Build.rsp` holding it counts as a global; an exported `BamMauiPlatformTargets` is honoured.

### The device-link address must be the account site's own (bam.maui#53)

Changed
- `HttpDeviceLinkBackend` also drops a `verificationUri` with user info (`https://other.example@account.example/…`, which would read as another site on the link screen) or on another port of the account host.

### The device-link address is capped (bam.maui#51)

Changed
- `HttpDeviceLinkBackend` drops a `verificationUri` longer than 2048 characters, as it drops one on another site or over http, so the link screen never lays out an absurd address. The preview's device name, platform and warning now use the shared `OptionalString(..., maxLength)` check, whose error names the field.

### Device keys in the phone's hardware (bam.maui#27)

Added
- **New package `Bam.Maui.DeviceKeys` (`bam.maui.devicekeys`):** `NativeDeviceKeyStore`, an `IDeviceKeyStore` (bam.encryption) over the Android Keystore and the Apple Secure Enclave. `NativeDeviceKeyStore.ForThisDevice()` gives the device's store, or null where there is none (Windows has `WindowsTpmDeviceKeyStore`). `Bam.Maui.Passkeys` is unchanged.
- **Android:** P-256 keys in StrongBox first, then the TEE, never below the request's `MinimumProtection`; a key the platform reports weaker than asked is deleted, not handed out. Per-use authentication through `setUserAuthenticationParameters` and BiometricPrompt (Android 11+; older devices support `DeviceKeyAccess.None` only). `Biometry` survives a new fingerprint and `BiometryCurrentSet` doesn't. Key attestation (`android-key`) over the caller's challenge. The access policy is read back from the key's `KeyInfo`, and the library declares `USE_BIOMETRIC`.
- **Apple:** P-256 keys in the Secure Enclave with `SecAccessControl` flags for each access policy. The Secure Enclave doesn't attest, so an attestation challenge is ignored and `Attestation` is null (the contract). A `None` key doesn't need a passcode to exist. The simulator reports no hardware.
- **Both:** aliases scoped by `DeviceKeyId.Scope`; idempotent delete; one key per alias when two creates race; a key the OS removed or disabled is `KeyInvalidated` (a non-secret note records that the store made it; on Android it lives under `NoBackupFilesDir`, so a backup never restores it without its key), except an Apple key disabled by a biometric change under `BiometryCurrentSet`, which isn't detected yet (bam.maui#49); a failed lookup is an error, never "no key", on Apple and Android 12+ (Android 6-11 can't tell the two apart, bam.maui#49); `UserPresence` is refused (the contract); a signature finished after the caller cancelled is not returned; platform exceptions come back as results, never thrown; every signature is checked to be DER P-256 before it's returned; fingerprints come from bam.encryption's `CanonicalSpki`. There is no export path.
- **Sample:** a "Device key" page (make a key, see its fingerprint and where it lives, sign a tagged challenge and check it against the public key, delete it).

### Names from the server are capped (bam.maui#11)

Changed
- **`HttpPasskeyBackend`:** a `displayName` (sign-in and registration) or a passkey's `name` longer than 256 characters is refused as `InvalidServerResponse`, as an over-long `handle` always was. A pending recovery's `removes` id is capped like every other credential id (1400). Names of exactly 256 characters are kept whole. Nothing is truncated: a server that sends such a name is broken or hostile, and the screens never lay it out.

### Device linking: the screens (bam.maui#40, part 2b)

Added
- **`LinkThisDeviceViewModel` / `LinkThisDeviceView` / `LinkThisDevicePage`:** the new device's side. Name the device, get a code, wait while it shows, then "Create a passkey" and sign in. The passkey prompt follows the person's tap, never the approval by itself.
- **`ApproveDeviceViewModel` / `ApproveDeviceView` / `ApproveDevicePage`:** the signed-in device's side. Type the code, see which device asks and the site's warning, then Approve with a passkey or Deny. Approve is offered only once a preview is on screen, and editing the code clears it.
- **Entry points:** "Sign in with another device" on sign-in and "Link a device" on management, behind the new `PasskeyExperience.OfferDeviceLinking` (default true). New `IPasskeyNavigator` members `DeviceLinkRequestedAsync` and `DeviceApprovalRequestedAsync`, with defaults so older navigators still compile. `PasskeyFlow` gains `LinkDevice` and `ApproveDevice`.
- **Wording:** `PasskeyRecovery` words each link refusal for the side that sees it, and offers no Try again for a request that has ended. New `PasskeyText` members for both screens.
- **Hiding:** `IDeviceLinkClient.IsAvailable` (default true) is false with no link backend, and for the rest of the process once any link call ends in `DeviceLinkDisabled`. The entry points bind to it, so they hide (story #40). `PasskeySignInViewModel` and `PasskeyManagementViewModel` take an optional `IDeviceLinkClient` for it; `AddPasskeyUi` passes it.
- **Sample:** a "Link a device" button on the signed-in page, "Sign in with another device" on sign-in, and a "Move passkeys between password managers" link to the platform's passkey guidance (Apple, Google or Microsoft).

Changed (breaking)
- **`IDeviceLinkClient.ApproveAsync(code, linkId)`:** takes the previewed request's id, and fails before the passkey prompt (`DeviceLinkCodeInvalid`) when the server's approval is for another request (bam.maui#42 security review). Part 2a has not shipped in a release, so no app calls the old shape.
- **README:** a custom `IPasskeyBackend` for a ceremony-keyed server should override the three ceremony-id members (bam.maui#43).

### Registration sends back its ceremony id (bam.maui#43)

Changed
- **`HttpPasskeyBackend`:** sign-up and adding a passkey read the `ceremonyId` the begin returns, and send it back in the completion. bam.useraccounts#23 refuses a registration completion without it, so a stranger can't finish someone else's sign-up. The id is optional on the way in, so the app works against servers from before and after #23.
- **`IPasskeyBackend`:** three new members, each with a default so an existing backend still compiles and works: `CompleteRegistrationAsync(challenge, request, response)`, `BeginAdditionalRegistrationChallengeAsync()` and `CompleteAdditionalRegistrationAsync(challenge, response, name)`. `PasskeyClient` calls them.
- **`PasskeyRegistrationChallenge`** gains `CeremonyId`; new `PasskeyAdditionalRegistrationChallenge`. Neither prints its ceremony id.

### Device linking: the client (bam.maui#40, part 2a)

Added
- **`IDeviceLinkClient` / `DeviceLinkClient`:** link a new device to an account with a passkey approval from one that's signed in. On the new device: `RequestLinkAsync` (shows a code), `WaitForApprovalAsync` (claims on the server's interval until approved or refused, with a final claim at the expiry; a dropped connection, a 502–504 or a rate limit doesn't end the wait), and `FinishLinkAsync` (makes this device's own passkey and signs in). On the signed-in device: `PreviewAsync`, `ApproveAsync` (with a passkey) and `DenyAsync`. Finish, approve and deny follow the send rule from bam.maui#35: once sent, the result is what the server did.
- **`IDeviceLinkBackend` / `HttpDeviceLinkBackend`:** the `/account/devices/link/…` routes from bam.useraccounts#70. It sends through the app's `HttpPasskeyBackend`, so both share one client and session cookie. A bare 404 on a link route means the server doesn't link devices and is reported as `DeviceLinkDisabled` (`FeatureDisabled`); refusals carry their code (`DeviceLinkCodeInvalid`, `DeviceLinkExpired`, `DeviceLinkDenied`, `DeviceLinkLocked`, `DeviceLinkUsed`, `DeviceLinkApprovalRefused`).
- **Registration:** `AddPasskeyClient` / `AddBamPasskeys` bind `IDeviceLinkClient`. When it is resolved, it uses a bound `IDeviceLinkBackend`, or else an `HttpDeviceLinkBackend` over the bound `HttpPasskeyBackend`. With neither, every link call reports `DeviceLinkDisabled`.

Changed
- **`PasskeyClient`:** its run-and-report wrapper and capability probe moved to an internal `PasskeyOperationRunner` that both clients use, so the order "report a sent failure before reading a cancel" lives in one place. No behaviour change.

### A closed sign-up says so (bam.maui#38)

Changed
- **`PasskeyRecovery`:** a sign-up the backend refuses as `SignUpClosed` shows "Sign-up is closed" and offers Sign in instead; one refused as `InviteRequired` shows "Invite code needed". Before, both read "Couldn't create the passkey" and blamed the passkey (the owner hit this on whoiam.is, whose sign-up is owner-only). New `PasskeyText` members: `SignUpClosedTitle`, `SignUpClosedMessage`, `InviteRequiredTitle`, `InviteCodeNeededMessage`, `InviteRequiredMessage`.

Added
- **Sample:** `askForInviteCode` in the sample's settings, for a level whose sign-up is by invite.

### A late cancel no longer hides what the server did (bam.maui#35)

Changed
- **`PasskeyClient`:** the caller's token cancels an operation only until its state-changing request is sent: a ceremony's completion, a passkey removal or rename, sign-out, a profile write, or a recovery cancel. From then on the result is what the server did, success included. Before, a cancel that landed mid-request reported `UserCancelled` even when the account was created, the passkey added or removed, or the session ended. The backend's own timeout (`PasskeyHttpBackendOptions.Timeout`) still bounds the wait.

### Installable sample app (bam.maui#23)

Added
- **`bam.maui.sample`:** a MAUI app on `Bam.Maui.Passkeys` for Android (API 28 and later) and Windows. It covers sign-up, sign-in, passkey management, account-key moves and lost-device recovery, on a real device.
  - Its brand comes only from a settings file per deployment level: the relying-party id, the account endpoint, `PasskeyBranding` and `askForEmail`. Unknown keys are refused.
  - The levels are `samplesettings.dev.json` (`dev.whoiam.is`), `samplesettings.test.json` (`test.whoiam.is`) and `samplesettings.prod.json` (`whoiam.is` through `https://www.whoiam.is/account/`). `-p:BamSampleLevel` picks one; Debug builds default to dev and Release to prod. dev and test packages carry a `.dev` or `.test` suffix.
  - The signed-in page shows only the name and handle the backend sent.
  - Android backup is off.
- **`build/init-framework.sh`:** checks out the framework submodules bam.maui builds against, run from the bamtk root.
- **The `sample` workflow:**
  - A read-only build job runs the tests and builds both apps on every pull request to main. It has no secrets, and it reads the public framework over https.
  - A `sample-v*` tag on a commit that's on `main` also runs the release job. That job alone holds the write token and the signing key, from the `sample-release` environment, and a release without the key is refused.
  - It publishes a signed APK and a self-contained Windows zip, with the bamtk commit and SHA-256s in the release notes.
- **Tests:** `SampleAppShould` (pksa) covers each level's settings, a brand on its own domain, refused settings (duplicate keys and theme modes too), moving between the screens (including sign-out when the server fails, and no window), and the signed-in text.
- Settings refuse a key given twice, and read `themeMode` by name.
- A failed sign-out still returns to sign-in, since the client has already forgotten the session. Manage passkeys can't be pushed twice by a quick double tap.

### Key-set recovery (bam.maui#20, against bam.useraccounts#27)

Added
- `IPasskeyClient.RecoverKeySetAsync(heirId, lostId?)`: recovers the account's key set when the passkey that holds it is lost. The backend issues assertion options for the heir only, the system prompt runs them, and the backend starts a recovery that takes effect after its waiting period (`PasskeyRecoveryStarted.EffectiveUtc`). The heir is always named, since the backend's default (this session's passkey) may be the lost one. Gated on `EnableManagement`; refuses a missing heir, or a heir that is the lost passkey, before asking anyone.
- `IPasskeyClient.CancelKeySetRecoveryAsync(recoveryId)` and `GetPasskeyListAsync()`, which returns `PasskeyList`: the passkeys, `PendingRecovery` and `KeySetRecoverable`.
- `IPasskeyBackend.BeginKeySetRecoveryAsync`, `CompleteKeySetRecoveryAsync`, `CancelKeySetRecoveryAsync` and `GetPasskeyListAsync`, with `PasskeyRecoveryChallenge`, `PasskeyRecoveryStarted` and `PasskeyPendingRecovery`. `HttpPasskeyBackend` posts `keyset/recovery/begin`, `.../complete` and `keyset/recovery/{id}/cancel`, reads `pendingRecovery` and `keySetRecoverable` from the list, refuses a recovery id that isn't base64url before putting it in a path, maps `RemovesRequired`, `HeirTooNew`, `RecoveryPending` and `NoKeySet` to `InvalidOptions`, and clears its cookie jar when a recovery ends the session.
- `PasskeyError.EligibleUtc` and `PasskeyException.EligibleUtc`: when a `HeirTooNew` refusal says from when the heir can take over. Anything else in the field is dropped, not an error.
- The management screen: "This device is lost" on the account-key row and in the move panel, a "Recover your account key" panel (`ShowsRecovery`, `RecoveryRemoves`, `StartRecoveryCommand`, `RemoveLostWithoutMovingCommand`, `CloseRecoveryCommand`), the waiting-recovery notice (`ShowsPendingRecovery`, `PendingRecoveryText`, `CancelRecoveryCommand`), and the offer when no passkey holds the key (`ShowsRecoverable`, `OpenRecoveryCommand`). Each refusal is worded on `PasskeyText`; one that shows the list changed reloads it on Back. A handover refused with `RecoveryPending` says a move is waiting.
- 9 unit tests: suites `pkkr` and `pkrs`.

Review round 1 (bam.maui#22), and bam.useraccounts#27's review changes
- `PasskeySignIn.PendingRecovery`: the backend now reports a waiting recovery on every sign-in. `HttpPasskeyBackend` reads it with the same checks as the list's; a malformed one fails the answer rather than being dropped, since dropping it would hide a recovery the person may not have started.
- The sign-in screen holds a sign-in that reports one: it shows when the key moves, with "Cancel the move" (when the app manages passkeys; otherwise it says where to cancel) and Continue, before calling `SignedInAsync`. A recovery that's already gone says so, and Back returns to the notice (`ShowsPendingRecovery`, `ShowsSigningIn`, `PendingRecoveryText`, `CancelRecoveryCommand`, `ContinueSignedInCommand`).
- The management notice names a heir that isn't in the list as "a passkey that isn't in your list" (`PasskeyText.UnlistedHeir`), not as an ordinary unnamed passkey.
- The default `IPasskeyClient.GetPasskeyListAsync` turns a success with no list into an invalid-response failure instead of throwing.
- Tests pin that a heir's name is never read as a template placeholder, and that a rate-limited cancel is `RateLimited`.
- 4 more unit tests: suite `pksr`.

Review round 2 (bam.maui#22): a held sign-in lasts exactly as long as its notice
- Stopping "Cancel the move" while it runs goes back to the notice, not the form (new `PasskeyFlowViewModel.QuietState`, where a quiet failure returns; the sign-in screen uses its `DismissedState`). Before this, the form came back with the hold still set, and a later failure's Back and Continue could hand the app that earlier sign-in, even after someone else had signed in.
- No new sign-in starts while one is held, and each sign-in replaces the hold with its own answer.
- `LoadAsync` while the notice shows (the page appearing again) keeps it, instead of dropping the person on the form, signed in without the app knowing.
- A successful cancel hands the app a sign-in with `PendingRecovery` null, and shows "opening your account" while the app takes over.
- 1 more unit test (`KeepAHeldSignInOnlyAsLongAsItsNotice`). The rate-limit test body now uses the server's `RateLimited` code.
- Round 3: while Continue hands over, the screen shows "opening your account" and the notice's commands can't run, so the app is told once. A navigation failure keeps the hold, so Back returns to the notice. Taking a hold forgets the sign-in's retry, so Try again on the notice starts nothing (new protected `PasskeyFlowViewModel.ForgetLastAttempt`). 1 more unit test (`TellTheAppOnceWhileContinueHandsOver`).

Removal records (bam.useraccounts#27 security fix S3; decision on bam.protocol#85)
- A recovery that names no lost passkey works only when the server recorded that a removed passkey held the key. A key set left from before removals were recorded is refused with `NoKeySet`. The screen now says the key is held somewhere other than the person's passkeys and can't be moved from here, with support only for someone who lost what holds it (`PasskeyText.KeySetUnrecoverableMessage`, matching bam.useraccounts#27's `RecoveryUnrecoverableNote` at 12f56c3; a white-label app can point it at its own support) instead of "your passkeys changed". Back reloads the list. `NoKeySet` on a recovery that does name a lost passkey still means the list changed.
- `PasskeyList.KeySetUnrecoverable` (wire `keySetUnrecoverable`, omitted when false; missing reads as false): the person has a key set no passkey holds, and recovery can't move it. That's information, not a fault: another device's key or one support set up gives the same answer. The management screen shows the same heading as the recovery offer, with `KeySetUnrecoverableMessage` and nothing to press (`ShowsUnrecoverable`). A list that claims both is read as recoverable, and a waiting recovery comes first.
- The waiting-recovery notices end "cancel it and remove that passkey" (on sign-in: "the passkey it moves to"), because cancelling alone doesn't stop someone who holds the heir.
- 1 more unit test (`SayAKeyWithNoRemovalRecordCantBeRecovered`). `NoKeySet` is added to the refusal table, and the list-reader tests cover `keySetUnrecoverable`.

Changed (breaking for other implementations of the interfaces)
- `IPasskeyBackend` and `IPasskeyClient` have the recovery members above. `GetPasskeyListAsync` is a default interface method on both, wrapping the old list with no recovery state.
- The management screen loads with `GetPasskeyListAsync`.
- `PasskeyText.RemoveWithoutMovingMessage` points at "This device is lost" first.

### Key-set handover (bam.maui#7, against bam.useraccounts#20)

Added
- `IPasskeyClient.HandOverKeySetAsync(id, heirId?)`: moves the account's key set off the passkey that holds it to another of the account's passkeys, then removes it. The backend issues assertion options for the passkey being removed, the system prompt runs them, and the backend verifies before anything changes. Gated on `EnableManagement`; refuses an heir that is the passkey being removed before asking anyone.
- `IPasskeyClient.DeletePasskeyAsync(id, PasskeyKeySetRemoval)` and the matching `IPasskeyBackend` member. `KeepKeySet` removes the key-set passkey without moving the key set, for a lost device.
- `IPasskeyBackend.BeginKeySetHandoverAsync` and `CompleteKeySetHandoverAsync`, and `PasskeyHandoverChallenge`. `HttpPasskeyBackend` posts `passkeys/{id}/handover/begin` and `.../complete`, sends `?keySet=keep`, maps the new refusal codes (`KeySetHandoverRequired`, `LastCredential`, `InvalidHeir`, `NotKeySet`, `RotationUnavailable`, `KeySetChanged`, `HeirGone` to `InvalidOptions`; `HandoverExpired` to `ExpiredChallenge`; `ProofRefused` to `ServerVerificationFailed`), and clears its cookie jar when a handover ends the session.
- The management screen tags the key-set passkey "Account key" and notes it in the removal confirmation. When the backend asks for a handover it opens a "Move your account key" panel (`ShowsHandover`, `HeirChoices`, `SelectedHeir`, `MoveAccountKeyCommand`, `RemoveWithoutMovingCommand`, `CancelHandoverCommand`). Each refusal is worded on `PasskeyText`; one that shows the list changed reloads it on Back.
- `PasskeyFlowViewModel.AfterBackAsync`, a hook that runs after Back leaves an error screen.
- 9 unit tests (101 in all): suites `pkks` and `pkak`.

Review round 1 (bam.maui#21)
- "Remove without moving" now says the removed passkey's key still counts as the account key until it is replaced, rather than implying nothing holds it.
- A removal without moving that is refused because the list changed (`LastPasskey`, `NotFound`) reloads the list on Back instead of returning to a panel that can't succeed.
- When the session's own passkey is the one going, no heir is chosen in advance unless only one is left; Move stays off until the person picks.
- The heir picker no longer announces "Move it to" twice to a screen reader.
- A test pins that Rename, Remove of another row and Refresh close the panel.

Changed (breaking for other implementations of the interfaces)
- `IPasskeyBackend` and `IPasskeyClient` have the new members above. The old `DeletePasskeyAsync(id)` stays, as a default interface method that calls the new overload with `PasskeyKeySetRemoval.Default`.

Not yet
- The lost-device recovery: done in bam.maui#20, above.

### Phase 5: passkey management (bam.maui#18)

Added
- `PasskeyManagementView`, `PasskeyManagementPage` and `PasskeyManagementViewModel`. They list the account's passkeys (name, added, last used, the session's own, and the device only when the backend sends one), add another with an optional name, rename inline, remove after a confirmation that warns about the session's own passkey, and offer Refresh and Sign out. An account with none gets an empty state. The last passkey's Remove is off.
- `IPasskeyClient.RenamePasskeyAsync`, `SignOutAsync` and `SaveProfileAsync`, with the matching `IPasskeyBackend` members. `HttpPasskeyBackend` posts `passkeys/{id}/name`, `signout` and `profile`.
- `PasskeySignOut` (`SignedOut`, `NextUrl`) and `PasskeyProfile` (`DisplayName`, `Email`).
- `PasskeySignIn.ProfileCreated`, read from `registration/complete`'s `profileCreated` (true when absent). When it is false the registration success screen offers to save the profile (`NeedsProfile`, `ShowsProfileStep`, `SaveProfileCommand`). Continue still works without saving.
- `PasskeyCredential.IsCurrent` and `IsRegisteredKeySet`, from the list's `current` and `registeredKeySet`.
- `IPasskeyNavigator.SignedOutAsync`, a default interface method that calls `SignInRequestedAsync`.
- `PasskeyFlow.Management` and `PasskeyFlow.Profile`, their failure headings, and `PasskeyRecoveryAction.SignInAgain`, offered when the session has gone (`NotSignedIn`) in those flows.
- The sign-in screen shows a signed-in panel ("You're signed in to {app}", a spinner) while the app's `SignedInAsync` runs. Closes bam.maui#17.
- The screen strings for all of this on `PasskeyText`.
- 16 unit tests (90 in all): suites `pkhm`, `pkcm`, `pkmv`, `pkho`, and one more in `pkrc`.

Changed (breaking for other implementations of the interfaces)
- `IPasskeyClient.AddPasskeyAsync` takes an optional name and returns the new passkey's id.
- `IPasskeyClient.DeletePasskeyAsync` and `IPasskeyBackend.DeletePasskeyAsync` return `PasskeySignOut`, because removing the passkey a session signed in with ends that session.
- `IPasskeyBackend.CompleteAdditionalRegistrationAsync` takes the name and returns the id.
- `IPasskeyBackend` has `RenamePasskeyAsync`, `SignOutAsync` and `SaveProfileAsync`.
- The registration screen's `DoneCommand` runs only on the success screen.

Fixed
- A sign-out, or removing the session's passkey, clears the cookie jar `HttpPasskeyBackend.Create` made, so the old session cookie isn't sent again. A host's own `HttpClient` has to do this itself (the README says so).

Review round 1 (bam.maui#19)
- Sign-out clears the cookie jar however the call ends: offline, a timeout, a 5xx, or an answer without `signedOut`. Before, a failed sign-out left a valid session on the device.
- The management screen clears the account before it calls the app's `SignedOutAsync`, and shows "You're signed out" with a spinner while that runs (`ShowsSigningOut`, `SignedOutTitle`, `SigningOutText`, `PasskeyText.SignedOutTitle` and `SigningOut`). The screen was blank during the hand-off, and when the navigator threw, Back brought back the ended session's list.
- A session found gone on the management screen (a failure that offers "Sign in again") takes the list off the screen.
- The README says the management page needs `EnableManagement`. With it off, the app signs out through `IPasskeyClient.SignOutAsync`.
- 2 more unit tests (92 in all).

Review round 2 (bam.maui#19)
- A sign-out that fails signs out on the device anyway. The management screen clears the account before it calls sign-out, and on a failed result calls `SignedOutAsync` with `SignedOut` true and no next URL. The failure is logged by category. Before, the cookie was gone, but Back brought the list back and the app still thought the person was signed in. `IPasskeyClient.SignOutAsync` and `IPasskeyBackend.SignOutAsync` now say the session ends locally however the call ends.
- The list leaves the screen on any `NotSignedIn` failure, keyed on the error (`PasskeyFlowViewModel.LastError`), not on whether "Sign in again" is offered. An app that doesn't sign in with passkeys kept the list and the open editor.
- `PasskeyFlowViewModel.LastError` and `Logger` are protected members for derived screens.
- The sign-out and lost-session tests cover both (92 in all).

Decisions
- Adding, renaming and removing stay behind `EnableManagement`. Sign-out and saving the profile don't: a signed-in person can always leave, and finish an account they already have.
- The server's `ProfileNotSaved` maps to `Unknown`: the request was fine, so there is nothing for the user to change.
- No device details are made up. The row shows a device only when the backend sends one, and bam.useraccounts doesn't today.
- Removal reloads the list after it works, instead of editing it locally, so the screen shows what the server holds.
- `registeredKeySet` is read and kept on the model but not shown; nothing on screen needs it yet.

Outstanding
- The management screen compiles for every target but hasn't been rendered on a device.
- Registration's `ceremonyId` (bam.useraccounts#23) isn't sent yet.

### Phase 4: white-label screens (bam.maui#10)

Added
- `PasskeySignInView` and `PasskeyRegistrationView`, with ready-made `PasskeySignInPage` and `PasskeyRegistrationPage`, built in C# on a shared `PasskeyScreenLayout` (brand and content, one column on narrow windows, side by side from 840 wide) and `PasskeyStatusView` (progress, cancel, and the failure screen).
- `PasskeySignInViewModel` and `PasskeyRegistrationViewModel` over `IPasskeyClient`, sharing `PasskeyFlowViewModel` (`Ready`, `Working`, `Succeeded`, `Failed`, cancel and try again) and `PasskeyCommand`.
- `PasskeyRecovery`, which maps a failed ceremony to a heading, the message, a hint and the ways out (`PasskeyRecoveryPlan`, `PasskeyRecoveryAction`). A cancellation is quiet: the form stays and shows a note.
- `IPasskeyNavigator`, the app's side of leaving a flow.
- `PasskeyTheme` and `PasskeyResourceKeys`: the brand as a `ResourceDictionary`, light and dark, following the device when `ThemeMode` is `System`, with black or white text on the primary colour by WCAG contrast.
- `PasskeyText` (every on-screen string, validated) and `PasskeyExperience` (`SignInMode`, `AlternativeSignInLabel`, `OfferRegistration`, `AskForEmail`, `AskForInviteCode`), both on `PasskeyConfiguration`.
- `AddPasskeyUi` and `AddBamPasskeyUi`.
- 17 unit tests (65 at the first review): suites `pkrc`, `pksi`, `pkrv`, `pkth`, plus screen-text and screen-registration tests in `pkcf` and `pkrg`.

Review round 1 (bam.maui#16)
- Every failure screen ends with Back (`PasskeyRecoveryAction.Back`, `BackCommand`, `PasskeyText.Back`), which returns to the form with the fields kept. No failure screen is a dead end, and a test checks every category, flow and configuration for it.
- `PasskeyRecovery.For` takes `typedInput`. A failure caused by what the user typed (`InvalidOptions`, `NoCredentials`, and a refused sign-up in registration) no longer offers Try again, which sent the same username or fields again. The user goes Back and changes them.
- Sign-in goes back to the form once the app's `SignedInAsync` returns, and when the page appears again. A cached page shown after sign-out was blank. Registration clears its fields after Done.
- A failure in the app's `IPasskeyNavigator` is caught, logged by exception type, and shown as an `Unknown` failure whose Try again repeats the call. It used to escape `async void` and crash the app, or leave a blank success screen. Back from a failed Done returns to the success screen, because the account exists. The screens take an optional `ILogger`, which `AddPasskeyUi` passes when the registry has one.
- `ShowsForm` is removed (no view used it). `Dismiss` refreshes the commands.
- `IPasskeyClient` says that `PasskeyError.Message` is shown to the user as it is, so another implementation must take it from configured text.
- 6 more unit tests (71 in all).

Review round 2 (bam.maui#16)
- The device check's failure screen no longer offers Back (`PasskeyRecovery.For(..., replacesForm: true)`). Back went to a form whose passkey buttons were off with nothing saying why, and the device-setup re-check was lost. The screen now keeps the reason up, and its Try again still checks again.
- A navigation that works from an error screen that offers Back clears the error, and `Dismiss` drops the error's Try again. A retried "Create account" that worked used to leave the screen on "something went wrong".
- 1 more unit test, and the probe, recovery and links tests follow Back and the links through (72 in all).

Review round 3 (bam.maui#16)
- The device check's failure is the sign-in screen's state, not a one-off flag. While it stands, `Dismiss` (Back, and the clear after a working link) returns to the device-check screen with its reason and its re-check. Back from a link the app couldn't follow used to land on the dead form. `RestoreForm` ends it when a check succeeds.
- A link that finishes after a newer error appeared no longer clears that error.
- The README recommends `AlternativeSignInLabel` for devices that can't do passkeys.
- The blank sign-in screen while `SignedInAsync` runs is bam.maui#17, for Phase 5.
- 1 more unit test (73 in all).

Review round 4 (bam.maui#16)
- A unit test pins the "leave a newer error alone" guard: a slow link that finishes after a second link failed leaves the second error up (74 in all).

Fixed (nit from the bam.maui#9 review)
- A transport failure while the caller's own token is cancelled is reported as a cancellation, not `NetworkFailure`. Some handlers fail the body read with an `IOException` instead of an `OperationCanceledException` when the request is aborted.

Decisions
- Views are built in C#, not XAML, so the library has no XAML compilation step in any target.
- The flow, recovery and navigation live in view models that don't touch MAUI controls, so they are tested without a device. An app can bind its own XAML to them.
- The library assumes no navigation framework. `IPasskeyNavigator` lets Shell, `NavigationPage` and `Window.Page` apps each do their own thing.
- Registration success is shown only after the backend's complete call returns; the success screen's Continue is what calls `SignedInAsync`.
- The profile step (`POST /account/profile` when `profileCreated` is false, bam.useraccounts#22) is left to Phase 5 with account management. `profileCreated` isn't on the `IPasskeyBackend` seam yet.

Outstanding
- The views compile for every target but haven't been rendered on a device. The view-model tests cover what the screens do.
- Screen-reader and dynamic-type behaviour need checking on each platform.

### Builds without the MAUI workload (bam.maui#12)

Changed
- `UseMaui` and `SingleProject` are set only when a platform target is in `TargetFrameworks`. A `net10.0`-only build (inside `bamtk.sln`, with `-p:BamPlatformTargets=false`, or any build on Linux) restores on an SDK with no workloads.
- `-p:BamPlatformTargets=false` turns the platform targets off, as building inside `bamtk.sln` does. bamtest passes it to the test projects it builds (bamtest#3).
- Only a global `BamPlatformTargets` (`-p:` or a parent build's properties) counts. A value from the environment, in any letter case, or from a props file is ignored, with warning `BAMMAUI001`. An exported variable would reach an app's build too and silently give it the `net10.0` build, which has no native authenticator. An explicit `-p:` wins even when the variable is also exported. The warning runs as an initial target, so it shows before the SDK's workload check and during restore.

### Phase 3: HTTP backend (bam.maui#6)

Added
- `HttpPasskeyBackend`, an `IPasskeyBackend` over the bam account endpoints (`bam.useraccounts.web`), with `PasskeyHttpBackendOptions` and `AddHttpPasskeyBackend`.
- `PasskeySessionCookieJar`, which keeps the session cookie in front of the platform's HTTP handler.
- `PasskeyErrorCategory.NotSignedIn` and `RateLimited`, with messages.
- `PasskeyException.BackendCode` and `PasskeyError.BackendCode`; the normalizer carries the code across.
- 9 unit tests (48 in all): suite `pkhb`.

Review round 1 (bam.maui#9)
- `PasskeyHttpBackendOptions.Timeout` now bounds the whole exchange, body read included, for the backend's own client and for a host's `HttpClient`; a timeout is `NetworkFailure`.
- An empty or non-object success body on `GET passkeys` (and for the optional members of any response) is `InvalidServerResponse`, not an unhandled exception.
- The platform handler's settings (redirects off, cookies off) are pinned by a test; the README says a host's own `HttpClient` must not follow redirects.

Review round 2 (bam.maui#9)
- A connection that fails before the response (`HttpRequestException`) or drops mid-body (`IOException`, including `HttpIOException`) is `NetworkFailure`. The response is disposed. The transport exception is kept as the inner exception, and its text is not quoted.

Decisions
- BCL `HttpClient`. bamtk's `bam.protocol.client` speaks the signed bam protocol, not a cookie-session JSON API, so it doesn't fit here.
- The session cookie is kept by the library's own `DelegatingHandler`, not by the platform handler's cookie support, which differs between Android, Apple and Windows.
- The endpoint's code, not its message, decides the category. Sign-up refusals share `InvalidOptions` and are told apart by `BackendCode`, rather than one category each.
- The account endpoint must be the relying party or a subdomain of it.

Outstanding
- Not run against a live host yet.
- Not on the seam yet: rename, sign-out, the handle availability check, `profileCreated`, and the delete response's `signedOut`. These come with phases 4 and 5. Moving the key set when the key-set passkey is removed is bam.maui#7.

### Phase 2: native authenticators (bam.maui#4)

Added
- `AndroidPasskeyAuthenticator` (Credential Manager, Android 14+), `ApplePasskeyAuthenticator` (AuthenticationServices, iOS and Mac Catalyst 16+) and `WindowsPasskeyAuthenticator` (`webauthn.dll`).
- `PlatformPasskeyAuthenticator`, their shared base. It refuses options that are malformed or name a relying party other than the configured one before any platform is called.
- `WebAuthnCreationRequest` and `WebAuthnAssertionRequest`, the parsed options; `WebAuthnResponseJson` and `WebAuthnClientData`, which write standard WebAuthn JSON for Apple and Windows.
- `AndroidPasskeyErrors`, `ApplePasskeyErrors` and `WindowsPasskeyErrors`, which map each platform's failures onto `PasskeyErrorCategory`.
- `PasskeyErrorCategory.CredentialAlreadyRegistered` and its message, for a device that already holds a passkey from the exclude list.
- `PasskeyPlatform.CreateAuthenticator`. `AddPasskeyClient` binds its result when the host has not bound an authenticator.
- `bam.maui` and `bam.maui.tests` are in `bamtk.sln`.
- Platform setup and manual verification steps in the README.
- 17 unit tests (39 in all): suites `pkwj`, `pkwn`, `pkpe`, `pkpc`.

Changed
- Inside `bamtk.sln` the library builds `net10.0` only; `-p:BamMauiPlatformTargets` overrides.
- A cancelled operation's log line now names the exception type and its cause, so a real failure that lost a race with the caller's cancellation can still be found.
- `RelyingPartyId` refuses a last label that is `0x` plus hex digits; URL parsers read it as a number.
- The capability-probe test gives each probe its own client and a live token.

Review round 1
- Android: the caller's token ends a ceremony by itself (`PlatformCeremony`). Credential Manager does not have to call back once its signal is cancelled, so the ceremony no longer waits for a callback; a token that already fired never reaches Credential Manager.
- Android: errors are mapped by instance-of checks against the bound public exception and DOM error classes (`AndroidCredentialError`, `AndroidDomError`), not by Java class name. `getType()` was considered and rejected: androidx marks it `@RestrictTo(LIBRARY_GROUP)` and the binding flags it `XAOBS001`.
- Apple: the caller's token ends the wait the same way, and a token that fired before the sheet appeared shows no sheet.
- Options with a duplicate member are refused as `InvalidOptions`. Android forwards the raw JSON, and a provider that kept the first of two `rpId` members would act on a relying party the check never saw.
- An empty `pubKeyCredParams` means ES256 and RS256, as WebAuthn says, instead of being refused.
- Windows asks for no attestation when the options ask for `enterprise` or an unknown value, instead of leaving the choice to Windows.

Decisions
- A platform timeout is `ExpiredChallenge`, never `UserCancelled`.
- Android errors are mapped by `Java.Lang.Class.IsInstance` against the bound exception classes, because the binding passes the callback's error as a plain Java object and a C# type test does not compile. It uses only public API, and the classes it names are the ones the binding already needs at run time.
- The Windows authenticator states the origin `https://<rp id>`. Windows does not verify it.
- `Xamarin.AndroidX.Credentials` is pinned to 1.5.0.3, the newest version whose AndroidX dependencies agree with MAUI 10.0.20.

Outstanding
- No ceremony has been run on a device. The README lists the steps.
- Apple: `excludeCredentials` is not passed (the binding does not expose it for platform passkeys) and security keys are not offered.
- Android below API 34 (Phase 6).
- HTTP backend and views (phases 3 to 5).

### Phase 1: passkey foundation (bam.maui#2)

Added
- `Bam.Maui.Passkeys`: `IPasskeyClient`, `IPasskeyAuthenticator`, `IPasskeyBackend` and the orchestrating `PasskeyClient`.
- Models: WebAuthn JSON wrappers, registration request, challenges, `PasskeySignIn`, `PasskeyCredential`, `PasskeyCapabilities`, `PasskeyStatus`, `PasskeyResult`.
- Errors: `PasskeyErrorCategory`, `PasskeyError`, `PasskeyException`, `PasskeyErrorNormalizer`.
- Configuration: `PasskeyConfiguration`, `PasskeyFeatures`, `PasskeyBranding`, `PasskeyMessages`, each with validation.
- `UnsupportedPasskeyAuthenticator`, the default until a platform authenticator is registered.
- Registration: `ServiceRegistry.AddPasskeyClient` and `IServiceCollection.AddBamPasskeys`.
- `bam.maui.tests` (bam.test): 22 unit tests.

Changed
- Minimum iOS and Mac Catalyst versions raised to 15.0, the minimum MAUI 10 supports.
- Platform targets are skipped on Linux.

Removed
- The scaffold `Class1` and `PlatformClass1` files, and the unused `Microsoft.Maui.Controls.Compatibility` reference.

Review round 1
- A cancellation is `UserCancelled` only when the caller cancelled or the authenticator reported it; a backend cancellation with the caller's token live is `NetworkFailure`.
- A capability probe cancelled by the caller rethrows instead of reporting "not supported".
- `RelyingPartyId` must be a lowercase DNS host name; colours are matched to the end of the string.
- `PasskeyRegistrationRequest` and `PasskeyAuthenticationChallenge` print only their type name.
- Log content is pinned by tests; a logger that throws can't break a result; the inner exception's type name is logged.
- Needs bam.base#42 (`Logger.BlockUntilEventQueueIsEmpty`) for the log tests.

Review round 2
- A probe the caller cancelled is cancelled whatever the authenticator threw; the token decides, not the exception type.
- Once the caller cancels, the operation reports `UserCancelled` even when the failure looks like a timeout.
- A stray cancellation from a probe is logged as a failed probe.
- `RelyingPartyId` refuses IP addresses and all-digit names.
- A plain `net10.0` target, and a `bam.base` reference resolved through `$(BamFrameworkRoot)`.

Decisions
- Platform integrations are the library's own, behind `IPasskeyAuthenticator`. MAUI's Essentials passkey API needs .NET 11; bamtk is on .NET 10.
- WebAuthn data is carried as standard JSON, not parsed into typed fields, so the backend's HTTP contract is the only contract and the app doesn't reference bam.useraccounts.
- Colours in `PasskeyBranding` are hex strings so configuration has no UI dependency.

Outstanding at the end of Phase 1
- No platform authenticator, HTTP backend or views (phases 2 to 5).
- `bam.maui` was not in `bamtk.sln`.
