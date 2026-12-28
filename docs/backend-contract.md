# The backend contract

The app never verifies a passkey. The server issues every challenge, checks every ceremony and holds the session. `Bam.Maui.Passkeys` reaches the server through one interface, `IPasskeyBackend`, and ships one implementation of it, `HttpPasskeyBackend`.

This page describes the HTTP contract `HttpPasskeyBackend` speaks: what it sends and what it requires back. The reference server is bam.useraccounts (BryanApellanes/bam.useraccounts). Server behaviour beyond what the client checks isn't covered here; see that repository. To use a server with a different API, see [A server that isn't a bam host](#a-server-that-isnt-a-bam-host).

## Endpoint base and requests

Every path below is relative to the account endpoint base, `PasskeyHttpBackendOptions.AccountEndpoint`. The default is `https://<relying party id>/account/`. The base must:

- be an absolute `https` URI;
- carry no user info, query or fragment;
- have the relying party id or a subdomain of it as its host.

`AddHttpPasskeyBackend` (and `HttpPasskeyBackend.Create`) throw `ArgumentException` when it doesn't. A trailing `/` is added if it's missing.

Every request carries:

- `X-Bam-Account: bam.maui` (`HttpPasskeyBackend.RequestHeaderName` and `RequestHeaderValue`);
- `Accept: application/json`;
- with a body, `Content-Type: application/json; charset=utf-8`, and the body is always a JSON object (`{}` when there is nothing to send).

No `Origin` header is sent. Per [bam.maui/README.md](../bam.maui/README.md#http-backend), that and `X-Bam-Account` are how the bam endpoints recognize a native client. If you write your own server: the header is a guard against cross-site requests from browsers, which can't add it without a preflight. It proves nothing about who the caller is; authenticate with the session cookie and the WebAuthn ceremony.

WebAuthn data passes through untouched. Each `options` object the server returns goes to the platform authenticator byte for byte, and the authenticator's response JSON is sent back as `credential` unchanged. Below, "creation options" and "request options" mean the standard WebAuthn `PublicKeyCredentialCreationOptions` and `PublicKeyCredentialRequestOptions` JSON. The authenticator refuses options whose `rp.id` (creation) or `rpId` (request) is missing or isn't the configured `RelyingPartyId`.

## Responses

A success (2xx) is read as follows:

- An empty body is allowed only on calls that read nothing back (rename, profile, cancel a recovery, approve and deny a device link).
- A non-empty body must be a JSON object. If the response has a `Content-Type`, its media type must end in `json`.
- Members marked required below must be present and of the right type; a required string must also be non-blank. Optional members may be absent or `null`. A member that is present but of the wrong type, or longer than its limit, fails the whole response.
- Dates are ISO 8601 strings. A date without an offset is read as UTC.
- Members the client doesn't list are ignored.

Any failure to meet these is `InvalidServerResponse`.

A refusal (any non-2xx status) is read from its body when that body is a JSON object with an `error` string of 1 to 64 ASCII letters or digits. That code becomes `PasskeyError.BackendCode` and decides the category; without one, the status does. The server's `message` member is never read or shown.

| `error` code | Category |
|---|---|
| `NotSignedIn` | `NotSignedIn` |
| `RateLimited` | `RateLimited` |
| `RecentSignInRequired` | `RecentSignInRequired` (see [a recent sign-in](#a-recent-sign-in)) |
| `BadRequest`, `InvalidHandle`, `HandleTaken`, `EmailRequired`, `InviteRequired`, `NotFound`, `LastPasskey`, `LastCredential`, `KeySetHandoverRequired`, `InvalidHeir`, `NotKeySet`, `RotationUnavailable`, `KeySetChanged`, `HeirGone`, `RemovesRequired`, `HeirTooNew`, `RecoveryPending`, `NoKeySet` | `InvalidOptions` |
| `DeviceLinkCodeInvalid`, `DeviceLinkDenied`, `DeviceLinkLocked`, `DeviceLinkUsed`, `DeviceLinkPending` | `InvalidOptions` |
| `HandoverExpired`, `DeviceLinkExpired` | `ExpiredChallenge` |
| `ProofRefused`, `RequestRefused`, `SignInFailed`, `SignUpFailed`, `SignUpClosed`, `PasskeyNotAdded`, `DeviceLinkApprovalRefused` | `ServerVerificationFailed` |
| `ProfileNotSaved` | `Unknown` |
| `PairingDisabled` (the server can't pair devices, for example its mailbox is off; ordinary device links stay offered) | `FeatureDisabled` |

| Status, with no known code | Category |
|---|---|
| 3xx (always, whatever the code) | `InvalidServerResponse` |
| 400 | `InvalidOptions` |
| 401 | `NotSignedIn` |
| 404, 405 | `InvalidServerResponse` (on a device-link route, a 404 with no code is `DeviceLinkDisabled`; see below) |
| 429 | `RateLimited` |
| Another 4xx | `ServerVerificationFailed` |
| 502, 503, 504 | `NetworkFailure` |
| Another 5xx | `InvalidServerResponse` |

An unknown code falls through to the status table. A `HeirTooNew` refusal may also carry `eligibleUtc`, a date that becomes `PasskeyError.EligibleUtc` (when the chosen passkey can take over the key set); anything else in that member is ignored.

A connection that fails, or a connection dropped mid-body, is `NetworkFailure`. So is a request that runs past `PasskeyHttpBackendOptions.Timeout`.

## Size limits

| Limit | Value | Applies to |
|---|---|---|
| `PasskeyHttpBackendOptions.MaxResponseBytes` | 256 KB (262,144 bytes) by default; settable | Every response body, refusals included. Checked against `Content-Length` and while reading. |
| `PasskeyHttpBackendOptions.Timeout` | 30 s by default; settable | Each whole exchange, body included. |
| Passkeys in a list | 1,000 | `passkeys` |
| Ceremony, handover, recovery id | 1,024 characters | `ceremonyId`, `handoverId`, `recoveryId`, `pendingRecovery.id` |
| Credential id | 1,400 characters | `id`, `credentialId`, `heir`, `removes` |
| Names | 256 characters | `handle`, `displayName`, a passkey's `name` |
| `error` code | 64 characters | Longer codes are ignored, not refused |
| `nextUrl` | 2,048 characters | Longer ones are dropped |

A credential id or recovery id goes into a path only when it is unpadded base64url (`A-Z a-z 0-9 - _`). The same rule covers the credential ids sent in a body as `heir` and `removes`. Otherwise the client refuses the call with `InvalidOptions` before sending anything.

Text the screens show is cleaned after its length is checked: a passkey's `name` and `device`, the sign-in's `displayName`, and a device link preview's `deviceName`, `platform` and `warning`. The cleaning:
- turns control characters and line or paragraph separators into a space;
- drops format characters (Unicode Cf: bidi overrides and isolates, zero-width spaces, the byte-order mark, tags). It keeps the ones that are part of what is written: a zero-width joiner or non-joiner between two kept characters (emoji sequences, Persian and Indic spelling), the tags of an emoji flag sequence, and the prepended concatenation marks that render, such as the Arabic number sign;
- collapses runs of whitespace and trims;
- keeps at most 8 combining marks (Unicode Mn, Me and Mc) in a row on one character and drops the rest, before the joiner rule above. A spacing mark extends the character, so it counts. Writing stays within 8 (Vietnamese 2, Hebrew with points and cantillation up to 5, an Indic syllable restarts at each consonant, the longest Tibetan stacks exactly 8); Windows draws each mark past what a font stacks as its own dotted circle, so a letter with 127 marks would fill a row;
- treats a value with nothing visible left as absent: only combining marks, or only blank-looking characters, such as the Hangul fillers, the blank braille pattern and U+1D159.

Look-alike letters are not cleaned. The built-in screens clean these fields again (for a custom `IPasskeyBackend` or `IDeviceLinkBackend` that doesn't), and isolate a name they put into a sentence (U+2068 ... U+2069), so a right-to-left name can't reorder the sentence's own words. Identifiers (`handle`, ids, URLs) are never cleaned; they have to match exactly.

## Sign-up

### `POST passkey/registration/begin`

Request:

| Field | Required | Notes |
|---|---|---|
| `handle` | Yes | The username |
| `displayName` | Yes | |
| `email` | No | Sent only when not blank |
| `inviteCode` | No | Sent only when not blank |

Response:

| Field | Required | Notes |
|---|---|---|
| `options` | Yes | Creation options |
| `ceremonyId` | No | When present, a non-blank string of at most 1,024 characters. Servers before bam.useraccounts#23 send none. |

### `POST passkey/registration/complete`

Request: `ceremonyId` (when the begin returned one), the same `handle`, `displayName`, `email` and `inviteCode` as the begin, and `credential`.

Response: a [sign-in](#the-sign-in-object). This call is where the session cookie is expected to be set.

## Sign-in

### `POST passkey/assertion/begin`

Request: `handle`, only for username-first sign-in. Username-less sign-in sends `{}`.

Response:

| Field | Required | Notes |
|---|---|---|
| `options` | Yes | Request options |
| `ceremonyId` | Yes | At most 1,024 characters |

### `POST passkey/assertion/complete`

Request: `ceremonyId` and `credential`.

Response: a [sign-in](#the-sign-in-object).

### The sign-in object

Returned by `registration/complete`, `assertion/complete` and `devices/link/finish`.

| Field | Required | Notes |
|---|---|---|
| `handle` | Yes | Who signed in, at most 256 characters. The app takes the identity from here, never from what was typed. |
| `displayName` | No | At most 256 characters |
| `nextUrl` | No | Kept only when it is a path on the site: starts with `/`, not `//` or `/\`, no backslash or control character, at most 2,048 characters. Otherwise dropped. |
| `profileCreated` | No | `false` means the account exists but its profile wasn't written. Absent counts as `true`. |
| `pendingRecovery` | No | A waiting key-set recovery; see [the passkey list](#get-passkeys). A malformed one fails the response. |

## Managing passkeys

All of these need a signed-in session.

### A recent sign-in

A server may want a recent passkey sign-in before it adds or removes a passkey (bam.useraccounts#193). Past its limit it refuses `passkey/additional/begin` or `DELETE passkeys/{id}` with 403 and `{"error":"RecentSignInRequired"}`, and keeps the session. The passkey screens then:

1. show `PasskeyText.ConfirmingRecentSignIn` and call `IPasskeyClient.ConfirmRecentSignInAsync`, which sends `POST passkey/reauthentication/begin` with `{}`, puts up the system prompt with the server's `options` as they are sent, and sends the assertion to `POST passkey/assertion/complete` with that `ceremonyId`. The server renews the session there, and the new cookie replaces the old one;
2. make the refused call again, once. A second refusal is shown (`PasskeyMessages.RecentSignInRequired`), not asked again. A dismissed prompt ends quietly, and nothing is sent again.

The server must accept only a passkey of the session's own account at `assertion/complete` for that ceremony, and refuse any other without changing the session; the client can't check this. The bam host binds the ceremony to the session's handle and refuses another person's passkey.

`passkey/reauthentication/begin` answers as `passkey/assertion/begin` does: `options` (request options, required) and `ceremonyId` (required, at most 1,024 characters).

**Before a removal** (bam.maui#148), the body names the passkey being removed: `{"removingCredentialId":"<id>"}`. This covers removing, removing without moving the account key, handing the key over, and recovering it with a lost passkey named. The server leaves that passkey out of the passkeys the confirmation accepts, so the session can't be renewed with the passkey about to go. If it is the account's only active passkey, the server answers 409 `LastPasskey`, as the removal itself would, and the screen says so without a prompt. An id that isn't one of the session's own active passkeys is ignored. A server that doesn't know the member ignores it too, so the screens check afterwards:
- after any confirmation, they fetch the list again, so "You signed in with this one" follows the passkey the session was renewed with;
- if the passkey being removed has just become the session's, they don't make the removal again, and ask about it again with the warning that it signs the person out;
- if the passkey being removed is no longer listed, they don't make the removal again, and say the passkeys changed while the screen was open (Back shows the refreshed list);
- if the list can't be fetched, a removal isn't made again (the list's failure shows), and until a list loads, no removal is asked about or made from the old rows: tapping Remove loads the list first.

bam.useraccounts takes the member from bam.useraccounts#205. `IPasskeyBackend.BeginReauthenticationAsync(string?, CancellationToken)` and `IPasskeyClient.ConfirmRecentSignInAsync(string?, CancellationToken)` carry it, and their defaults call the versions without it.

### `POST passkey/additional/begin`

Request: `{}`. Response: `options` (creation options, required) and `ceremonyId` (optional, as for sign-up).

### `POST passkey/additional/complete`

Request: `ceremonyId` (when the begin returned one), `credential`, and `name` (only when not blank).

Response: `credentialId`, required, base64url, at most 1,400 characters.

### `GET passkeys`

No body. Response:

| Field | Required | Notes |
|---|---|---|
| `passkeys` | Yes | An array of at most 1,000 objects |
| `passkeys[].id` | Yes | The credential id, at most 1,400 characters |
| `passkeys[].name` | No | At most 256 characters |
| `passkeys[].createdUtc` | No | Date |
| `passkeys[].lastUsedUtc` | No | Date |
| `passkeys[].current` | No | `true` for the passkey this session signed in with |
| `passkeys[].registeredKeySet` | No | `true` for the passkey that holds the account's key set |
| `passkeys[].device` | No | The device or provider, at most 128 characters, shown as sent, so don't copy unchecked client text into it. bam.useraccounts doesn't send one |
| `passkeys[].backedUp` | No | The WebAuthn backup state (BS flag) from the passkey's most recent ceremony: `true` when a password manager synced it, `false` when it lived on one device. The screen states it as current, so a server that records it only at registration, and can't keep it current on each sign-in, should leave it out |
| `pendingRecovery` | No | An object, or `null` when no recovery waits |
| `pendingRecovery.id` | Yes, inside it | Base64url, at most 1,024 characters |
| `pendingRecovery.heir` | Yes, inside it | The passkey the key set moves to |
| `pendingRecovery.removes` | No | The lost passkey |
| `pendingRecovery.effectiveUtc` | Yes, inside it | Date the key set moves |
| `keySetRecoverable` | No | `true` when no passkey holds the key set and a recovery can start; absent is `false` |
| `keySetUnrecoverable` | No | `true` when the key set is held somewhere recovery can't move it from; absent is `false` |

### `POST passkeys/{id}/name`

Request: `name`, a string, or `null` to clear it (a blank name is sent as `null`). The response body isn't read.

### `DELETE passkeys/{id}`

No body. Add `?keySet=keep` to remove the passkey that holds the key set without moving the key set (`PasskeyKeySetRemoval.KeepKeySet`).

Response: a [sign-out](#the-sign-out-object).

### `POST passkeys/{id}/handover/begin`

Moves the key set off `{id}`, which is then removed. Request: `heir` (optional; omitted means the passkey this session signed in with).

Response: `options` (request options, required) and `handoverId` (required, at most 1,024 characters).

### `POST passkeys/{id}/handover/complete`

Request: `handoverId` and `credential`. Response: a [sign-out](#the-sign-out-object).

### `POST keyset/recovery/begin`

Starts a lost-device recovery. Request: `removes` (the lost passkey, optional) and `heir` (optional). Each is sent only when the caller gives one.

Response: `options` (request options, required) and `recoveryId` (required, at most 1,024 characters).

### `POST keyset/recovery/complete`

Request: `recoveryId` and `credential`. Response: a [sign-out](#the-sign-out-object), plus `effectiveUtc` (required date: when the key set moves).

### `POST keyset/recovery/{id}/cancel`

Request: `{}`. The response body isn't read.

## Session calls

### `POST signout`

Request: `{}`. Response: a [sign-out](#the-sign-out-object).

### `POST profile`

Writes the profile a sign-up couldn't (`profileCreated: false`). Request: `displayName`, and `email` when not blank. The response body isn't read.

### The sign-out object

Returned by `signout`, `DELETE passkeys/{id}`, `handover/complete` and `keyset/recovery/complete`.

| Field | Required | Notes |
|---|---|---|
| `signedOut` | Yes | `true` or `false`: whether this call ended the session |
| `nextUrl` | No | Kept only when it is a path on the site, as for a sign-in |

## Device linking

`HttpDeviceLinkBackend` sends these through the same `HttpPasskeyBackend`, so they share its client, cookies, timeout and response limit. All are `POST`. A 404 with no `error` code on any of them means the server doesn't map the route; the client reports it as `DeviceLinkDisabled` (`FeatureDisabled`) and stops offering linking for the rest of the process.

| Route | Request | Response |
|---|---|---|
| `devices/link/request` | `deviceName`, `platform` (each trimmed and cut to 128 characters); `purpose: "Pair"` only for a pairing, never sent otherwise | `linkId` (≤ 128), `linkSecret` (≤ 256), `userCode` (ASCII letters, digits and `-`, 1 to 32 characters; any other code is refused as `InvalidServerResponse`), `expiresIn` (whole seconds, 1 to 3,600), `interval` (whole seconds, 1 to 60), all required; `verificationUri` and `purpose` optional |
| `devices/link/claim` | `linkId`, `linkSecret` | `options` (creation options) once approved. A refusal with `DeviceLinkPending` means "not yet" and isn't an error. |
| `devices/link/finish` | `linkId`, `linkSecret`, `credential`, `name` (when not blank) | A [sign-in](#the-sign-in-object) |
| `devices/link/preview` | `code` (trimmed) | `linkId` (≤ 128) and `requestedUtc`, required; `deviceName`, `platform` (≤ 128 each), `warning` (≤ 1,024) and `purpose` optional |
| `devices/link/approve/begin` | `code` (trimmed), `pairing` (boolean, always sent) | `linkId` (≤ 128) and `options` (request options), both required |
| `devices/link/approve/complete` | `linkId`, `pairing` (boolean, the same as at begin), `credential` | Not read |
| `devices/link/deny` | `linkId` | Not read |

`verificationUri` is kept only when it is `https`, on the same host and port as the account endpoint, has no user info, and is at most 2,048 characters. Otherwise it's dropped.

### A link's purpose and the pairing flag (bam.maui#155)

A link is for a passkey (today's links) or for a device pairing (relay device pairing, bam.maui#117; the server half is bam.useraccounts#213).

- **`purpose`** is a JSON string, `"Passkey"` or `"Pair"`. The client reads a link as a pairing only when `purpose` is the string `Pair` (case ignored). A missing field, `"Passkey"`, a number, `null` or any other value reads as `Passkey`, so a server that doesn't know the field never yields a pairing.
- **The open response echoes the purpose.** A pairing request answered without the `Pair` echo stops on the device with `PairingDisabled` (`FeatureDisabled`); device linking itself stays offered. An ordinary request answered with `Pair` is `InvalidServerResponse`.
- **`pairing`** is sent on both approval calls and must match the link's purpose both ways: the server refuses a `Pair` link approved without it and a `Passkey` link approved with it. The app checks the same against the preview before the passkey prompt and refuses a mismatch with `DeviceLinkPurposeMismatch` (`InvalidOptions`, not on the wire).
- **`PairingDisabled`** on the wire means the server doesn't pair devices (its pairing mailbox is off). It isn't `DeviceLinkDisabled`: ordinary links keep working.

## Cookies and the session

The session is a cookie the server sets; bam.useraccounts names it `.Bam.Account`. The client doesn't read the cookie's name or value.

`HttpPasskeyBackend.Create`, which `AddHttpPasskeyBackend` uses, builds its own `HttpClient`: the platform's handler with cookies and redirects off, behind a cookie jar of the library's own. The jar is a standard `CookieContainer`, so `Secure`, domain, path and expiry rules apply. A malformed `Set-Cookie` is dropped. Because the jar sits in front of every platform's handler, the session works the same on Android, iOS, Mac Catalyst and Windows.

The jar is cleared, so the old cookie is never sent again:

- on `signout`, however the call ends: success, refusal, malformed reply, timeout or no network;
- on any `DELETE passkeys/{id}`, `handover/complete` or `keyset/recovery/complete` reply with `signedOut: true`. The jar is cleared as soon as `signedOut` is read, before the rest of the reply is checked.

You can pass your own `HttpClient` to the `HttpPasskeyBackend(HttpClient, PasskeyConfiguration, PasskeyHttpBackendOptions?)` constructor instead. That client must keep cookies itself, and it must be built with `AllowAutoRedirect = false`: the backend refuses a redirect it sees, but a client that follows redirects never shows it one. The backend doesn't clear your client's cookies; drop the session cookie yourself when `SignOutAsync` is called or a call reports `SignedOut`. The backend doesn't dispose a client you pass in.

## A server that isn't a bam host

Bind your own `IPasskeyBackend` on the registry before `IPasskeyClient` is resolved. `AddHttpPasskeyBackend` doesn't replace a backend that's already bound.

```csharp
ServiceRegistry registry = new ServiceRegistry();
registry.For<IPasskeyBackend>().Use(new MyBackend(configuration));
builder.Services.AddBamPasskeys(registry, configuration);
```

What your backend has to do:

- **Report refusals as `PasskeyException`.** Throw `new PasskeyException(category, diagnosticMessage, inner, backendCode)` with the category that fits. The diagnostic message is for logs and is never shown; keep secrets and WebAuthn payloads out of it. `backendCode` reaches `PasskeyError.BackendCode`, and the screens use some bam codes (for example `HandleTaken`, `InviteRequired`, `SignUpClosed`, `LastPasskey`, `KeySetHandoverRequired`) to pick their wording. `HttpRequestException` and timeouts that escape become `NetworkFailure`, and JSON or format exceptions become `InvalidServerResponse`.
- **Pass WebAuthn JSON through.** Return the server's options as `WebAuthnCreationOptions` or `WebAuthnRequestOptions`, and send the response wrappers' JSON to the server as it is.
- **Hold the session.** Keep the cookie or token yourself. `SignOutAsync` must forget it however the call ends, including when it throws. When a removal, handover or recovery reports `SignedOut`, forget it then too.
- **Name who signed in.** Return a `PasskeySignIn` whose `Handle` comes from the server's answer. A completion with a blank handle is treated as a failure. Keep `NextUrl` only when it's a path on your site, as `HttpPasskeyBackend` does.
- **Put your own timeout on state-changing calls.** `PasskeyClient` calls every `Complete` member, `DeletePasskeyAsync`, `RenamePasskeyAsync`, `SignOutAsync`, `SaveProfileAsync` and `CancelKeySetRecoveryAsync` with a token it never cancels, so that a late cancel can't hide what the server did. Without a timeout of your own, a server that never answers holds the screen in progress. `HttpPasskeyBackend` uses `PasskeyHttpBackendOptions.Timeout` for this.

### Ceremony ids (bam.maui#43)

A server that keys registrations by ceremony id should override the three ceremony-id members and send the challenge's `CeremonyId` back:

- `CompleteRegistrationAsync(PasskeyRegistrationChallenge challenge, PasskeyRegistrationRequest request, WebAuthnRegistrationResponse response, CancellationToken cancellationToken)`
- `BeginAdditionalRegistrationChallengeAsync(CancellationToken cancellationToken)`, returning a `PasskeyAdditionalRegistrationChallenge` with `Options` and `CeremonyId`
- `CompleteAdditionalRegistrationAsync(PasskeyAdditionalRegistrationChallenge challenge, WebAuthnRegistrationResponse response, string? name, CancellationToken cancellationToken)`

`PasskeyClient` calls these. Their defaults call the older members, which carry no ceremony id, so a backend written before them still works.

### Members with defaults

`BeginReauthenticationAsync` defaults to refusing with `FeatureDisabled`, for a server that never asks for a recent sign-in. A server that does should return the options it wants answered, with the ceremony id its `CompleteAuthenticationAsync` reads, and refuse the guarded calls with a `PasskeyException` whose category is `RecentSignInRequired`.

`BeginReauthenticationAsync(removingCredentialId, …)` defaults to the version without the id. A server that can leave the passkey being removed out of the confirmation should implement it (see "Before a removal" above); one that doesn't is still safe, because the screens check the session afterwards.

`GetPasskeyListAsync` defaults to `GetPasskeysAsync` with no key-set state, and `DeletePasskeyAsync(credentialId)` defaults to `DeletePasskeyAsync(credentialId, PasskeyKeySetRemoval.Default)`. The key-set handover and recovery members have no default; a server without key sets can refuse them with a `PasskeyException`.

### Device linking on another server

Device linking runs over `IDeviceLinkBackend`. With your own `IPasskeyBackend`, no link backend is composed for you, and every link call reports `DeviceLinkDisabled`. To link devices, bind your own `IDeviceLinkBackend` on the registry; it is used when bound, whatever the passkey backend is. Otherwise set `PasskeyExperience.OfferDeviceLinking` to false. The link screen applies the same rules to your backend's ticket as the HTTP backend does: it shows `UserCode` only when it is ASCII letters, digits and `-`, at most 32 characters (`DeviceLinkCode.IsShowable`), and otherwise ends the request as `InvalidServerResponse`; it shows `VerificationUri` only when it is an https address on the relying party or a subdomain (`DeviceLinkAddress.OnRelyingPartyOrNull`).

## See also

- [HTTP backend](../bam.maui/README.md#http-backend) and [Errors](../bam.maui/README.md#errors) in the library reference.
- [Troubleshooting](troubleshooting.md), for what each category looks like on screen.

## The pairing mailbox (bam.maui#156)
bam.maui.accounts' `RelayPairingTransport` uses these routes, all POST under `account/devices/link/pair/`, with JSON bodies, nothing in the URL, and the `X-Bam-Account` header. The server half is bam.useraccounts#213, which agreed this shape. Enum values go out as names.

| Route | Who | Body |
|---|---|---|
| `approver/post`, `approver/read` | the signed-in existing device | `linkId`, `slot`, and `text` on a post |
| `requester/post`, `requester/read` | the new device, anonymous | `linkId`, `secret`, `slot`, and `text` on a post |
| `requester/confirm` | the new device | `linkId`, `secret` |
| `approver/end`, `requester/end` | either side | `linkId` (and `secret` for the new device), `reason` |

- **Slots,** in order: `Invite`, `Commitment`, `Challenge`, `Reveal`, `Added`, `Chain`.
- **Every route returns the state:** `phase` (`Open`, `Paired` or `Ended`), `endReason`, `endedBy` (`Approver`, `Requester` or `Link`), `addedUtc`, `deniedUtc`, and `text` on reads.
  - "Not yet" is `Open` with no `text`.
  - The client accepts only names for `phase`, `endReason` and `endedBy`, and treats anything else as `InvalidResponse`.
- **Refusals** carry `error`: `DeviceLinkCodeInvalid`, `PairingDisabled`, `PairingSlotTaken`, `PairingOutOfOrder`, `PairingTooLarge`, `PairingWindowClosed`, `PairingAlreadyAdded`, `DeviceLinkDenied` or `RateLimited`.
  - The client reads again through `RateLimited` (a 429 without a code is read the same way), an unreachable server, a body that drops or stalls, a call over `RelayPairingOptions.Timeout` (30 s), and a 502, 503 or 504 without a code, which is what a gateway answers while the account server restarts.
  - Any other refusal stops the call with its code. A refusal without a usable code stops with `Http<status>`.
  - A read that finds the pairing `Paired` with no text stops with the client's own `PairingAlreadyPaired`: the slots are deleted at the confirmation, so the text can't arrive.
  - The client ignores a refusal whose `error` is one of its own codes (`Unreachable`, `InvalidResponse`, `PairingAlreadyPaired`) and goes by the status, so a refusal can't make a wait read forever.
- **A post that ends `Unreachable` has an unknown outcome.** A timeout or a 502/504 can arrive after the server stored the text. The client posts the same text again. The server answers a re-post of identical text to a slot it already holds as a success (agreed on bam.useraccounts#213). `PairingSlotTaken` means the slot holds different text. So bam.maui#157 keeps each message it sent and re-sends it unchanged, never a new one.
- **Added is known** once an answer carries `addedUtc`, or once the new device reads the `Added` or `Chain` text, or once the existing device has posted either and the server took it (a post answered with an end wasn't stored and doesn't count). Either slot is written only after `add-device` is signed. An end after that reports `AfterAdded`, even when a later answer leaves `addedUtc` out.
- **`RelayPairingOptions`** values must be positive. The transport refuses a zero or negative interval, timeout or size.
