# bam.maui

bam.maui is a set of .NET MAUI building blocks for the Bam toolkit. Its main library, `Bam.Maui.Passkeys` (package `BamToolkit.Maui.Passkeys`), is a white-label passkey client: sign-up, sign-in, passkey management and device linking on Android, iOS, Mac Catalyst and Windows, over each platform's own authenticator. The operating system runs the prompt, your server verifies every ceremony, and the library handles what's in between: the calls, the errors, and branded screens around the system prompts.

## Guides

- [Getting started](docs/getting-started.md): from a new MAUI app to a working passkey sign-in.
- [Branding](docs/branding.md): name, logo, colours, dark mode, and every string the screens show.
- [The backend contract](docs/backend-contract.md): the HTTP calls the client makes, and how to plug in a server that isn't a bam host.
- [Troubleshooting](docs/troubleshooting.md): each failure by symptom, with its cause and fix.

## Reference

- [Bam.Maui.Passkeys](bam.maui/README.md): the full library reference (platform support, API, HTTP backend, errors, platform setup, screens, security).
- [Passkey sample](bam.maui.sample/README.md): an installable app built on the library, branded by one settings file per deployment level.
- [Bam.Maui.DeviceKeys](bam.maui.devicekeys/README.md): signing keys held in the device's hardware.
- `Bam.Maui.Accounts` (bam.maui.accounts): the app side of the account key chain. Creates a profile whose genesis entry, carrying the level and a neutral device label, is signed with a hardware device key, and pushes chain heads to pluggable targets (bam.maui#36, in progress).
- [Changelog](CHANGELOG.md).
