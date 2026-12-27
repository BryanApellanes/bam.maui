# Branding

The library's screens carry your brand: the name, logo, colours, corner radius, font, colour scheme and every word they show. Nothing in the library hardcodes a brand.

The system prompts are not part of this. The biometric sheet, the credential picker and Windows Hello belong to the operating system, and no app can style them. Your brand is on the screens around them.

Everything here lives on `PasskeyConfiguration`, which `AddBamPasskeys` (or `AddPasskeyClient`) validates when you register it. An invalid value throws `ArgumentException` at start-up, with a message that names the member.

## PasskeyBranding

```csharp
PasskeyConfiguration configuration = new PasskeyConfiguration
{
    RelyingPartyId = "example.com",
    Branding = new PasskeyBranding
    {
        ApplicationName = "Example",
        Logo = "brand_logo.png",
        PrimaryColor = "#2457C5",
        SecondaryColor = "#172B4D",
        CornerRadius = 12,
        FontFamily = "BrandSans",
        ThemeMode = PasskeyThemeMode.System
    }
};
```

| Property | Type | Default | What it does |
|---|---|---|---|
| `ApplicationName` | `string` | `"Application"` | The product name on every screen. Wherever a `PasskeyText` member has `{0}`, this goes in. Required. |
| `Logo` | `string?` | `null` | The logo, as a MAUI image source name (for example `brand_logo.png` from `Resources/Images`). Null shows no logo. |
| `PrimaryColor` | `string` | `"#2457C5"` | Primary actions. |
| `SecondaryColor` | `string` | `"#172B4D"` | Secondary actions and accents. |
| `BackgroundColor` | `string` | `"#FFFFFF"` | Page background, light scheme. |
| `TextColor` | `string` | `"#000000"` | Text, light scheme. |
| `ErrorColor` | `string` | `"#B3261E"` | Error headings and messages, light scheme. |
| `DarkBackgroundColor` | `string` | `"#121212"` | Page background, dark scheme. |
| `DarkTextColor` | `string` | `"#FFFFFF"` | Text, dark scheme. |
| `DarkErrorColor` | `string` | `"#F2B8B5"` | Error headings and messages, dark scheme. |
| `CornerRadius` | `double` | `12` | Corner radius of buttons and cards, in device-independent units. The theme rounds it to a whole number. |
| `FontFamily` | `string?` | `null` | A font alias you registered with the app (`ConfigureFonts`). Null uses the platform font. |
| `ThemeMode` | `PasskeyThemeMode` | `System` | Which colour scheme to use. See below. |

Colours are hex strings, `#RRGGBB` or `#AARRGGBB`, so the class has no UI dependency and validates anywhere.

### Validation

`PasskeyBranding.Validate()` runs as part of `PasskeyConfiguration.Validate()`, and again when `HttpPasskeyBackend` or `PasskeyTheme` is created. It throws `ArgumentException` when:

| Rule | Message |
|---|---|
| `ApplicationName` is null, empty or whitespace | `PasskeyBranding.ApplicationName is required.` |
| A colour is null or not `#RRGGBB` / `#AARRGGBB` | `PasskeyBranding.<name> '<value>' is not a hex colour (#RRGGBB or #AARRGGBB).` |
| `CornerRadius` is negative, NaN or infinite | `PasskeyBranding.CornerRadius must be zero or a positive number.` |
| `ThemeMode` isn't `System`, `Light` or `Dark` | `PasskeyBranding.ThemeMode <n> is not a theme mode (System, Light or Dark).` |

The colours checked are all eight: `PrimaryColor`, `SecondaryColor`, `BackgroundColor`, `TextColor`, `DarkBackgroundColor`, `DarkTextColor`, `ErrorColor` and `DarkErrorColor`. `Logo` and `FontFamily` aren't checked; a name that doesn't resolve shows no image or the platform font.

### ThemeMode

`PasskeyThemeMode` has three values:

- `System` (the default): follow the device's light or dark setting, and switch when the device does.
- `Light`: always the light colours.
- `Dark`: always the dark colours.

`PrimaryColor`, `SecondaryColor`, `CornerRadius` and `FontFamily` are the same in both schemes. The background, text and error colours have a light and a dark value each.

## PasskeyTheme

`PasskeyTheme` turns the branding into a MAUI `ResourceDictionary` that every screen merges and reads through `DynamicResource`. One theme is shared by all the screens of an app; `AddBamPasskeyUi` creates it and makes it injectable.

| Key (`PasskeyResourceKeys`) | Value | From |
|---|---|---|
| `Passkey.Primary` (`Primary`) | `Color` | `PrimaryColor` |
| `Passkey.OnPrimary` (`OnPrimary`) | `Color` | Black or white, whichever has the higher WCAG contrast against `PrimaryColor` |
| `Passkey.Secondary` (`Secondary`) | `Color` | `SecondaryColor` |
| `Passkey.Background` (`Background`) | `Color` | `BackgroundColor` or `DarkBackgroundColor` |
| `Passkey.Text` (`Text`) | `Color` | `TextColor` or `DarkTextColor` |
| `Passkey.MutedText` (`MutedText`) | `Color` | The text colour at 72% opacity |
| `Passkey.Error` (`Error`) | `Color` | `ErrorColor` or `DarkErrorColor` |
| `Passkey.CornerRadius` (`CornerRadius`) | `int` | `CornerRadius`, rounded |
| `Passkey.FontFamily` (`FontFamily`) | `string` | `FontFamily`; absent when it is null |

To restyle every screen past what `PasskeyBranding` offers, change an entry:

```csharp
PasskeyTheme theme = registry.Get<PasskeyTheme>();
theme.Resources[PasskeyResourceKeys.Secondary] = Color.FromArgb("#0F766E");
```

The theme rewrites `Background`, `Text`, `MutedText` and `Error` each time it applies a scheme: when the first screen loads, and whenever the device switches between light and dark under `System`. A change to those four doesn't last. Set them through `PasskeyBranding` instead.

`PasskeyTheme.OnColor(color)` and `PasskeyTheme.Luminance(color)` are public, so your own pages can pick contrasting text the same way.

If you bind your own XAML to the screens' view models (they're public), you can use the same resource keys and keep the brand consistent.

## Words on the screens

Two classes hold every string the library shows. Both have English defaults. Replace members to reword or translate; assign them from your own resources at start-up.

### PasskeyText

`PasskeyConfiguration.Text` holds the screens' wording: headings, labels, buttons, hints and the device-linking text. For example:

| Member | Default |
|---|---|
| `SignInTitle` | `Sign in to {0}` |
| `SignInWithPasskey` | `Sign in with a passkey` |
| `CreateAccountPrompt` | `New here? Create an account` |
| `RegistrationTitle` | `Create your {0} account` |
| `CreatePasskey` | `Create a passkey` |
| `Working` | `Follow the prompt on your device.` |
| `ConfirmingRecentSignIn` | `Confirm it's you with your passkey to continue.` |
| `RegisteredTitle` | `Your {0} account is ready` |
| `UnavailableTitle` | `Passkeys aren't available` |
| `DeviceSetupTitle` | `This device needs setting up` |
| `NetworkTitle` | `You're offline` |
| `ManagementTitle` | `Your passkeys` |

The full list, with a comment on each member, is in [PasskeyText.cs](https://github.com/BryanApellanes/bam.maui/blob/main/bam.maui/Passkeys/Configuration/PasskeyText.cs).

- `{0}` is the app name in most members; a member's comment says when it is something else (a device name, for example). It's replaced as plain text, not with `string.Format`, so a translation with a stray brace doesn't throw. A few members take a second value, `{1}`; their comments say what it is.
- `PasskeyBenefits` is a list of lines shown on the registration screen. It may be empty.
- `Validate()` throws `ArgumentException` (`PasskeyText.<name> must have text.`) for any string member that is null or blank, and for a `PasskeyBenefits` that is null or holds a blank line.

### PasskeyMessages

`PasskeyConfiguration.Messages` holds the one message for each failure category. It's the only text that reaches a `PasskeyError.Message`; exception text never does.

| Member | Default |
|---|---|
| `UserCancelled` | That was cancelled. |
| `NoCredentials` | No passkey for this account was found on this device. |
| `UnsupportedOperatingSystem` | Passkeys aren't available on this device. |
| `MissingCredentialProvider` | Set up a password manager on this device to use passkeys. |
| `DeviceSecurityNotConfigured` | Set up a screen lock on this device to use passkeys. |
| `NetworkFailure` | Couldn't reach the server. Check your connection and try again. |
| `InvalidServerResponse` | The server sent an unexpected response. Try again. |
| `InvalidOptions` | That request couldn't be completed. Try again. |
| `ExpiredChallenge` | That took too long. Try again. |
| `ServerVerificationFailed` | The passkey couldn't be verified. Try again or use another way to sign in. |
| `PlatformFailure` | Something went wrong with the passkey on this device. Try again. |
| `FeatureDisabled` | This isn't available in this app. |
| `CredentialAlreadyRegistered` | This device already has a passkey for this account. |
| `NotSignedIn` | Sign in again to continue. |
| `RateLimited` | Too many attempts. Wait a moment and try again. |
| `RecentSignInRequired` | Sign in again with your passkey, then try again. |
| `Unknown` | Something went wrong. Try again. |

`Validate()` throws `ArgumentException` (`PasskeyMessages.<category> must not be blank.`) for a blank one.

```csharp
PasskeyConfiguration configuration = new PasskeyConfiguration
{
    RelyingPartyId = "example.com",
    Branding = new PasskeyBranding { ApplicationName = "Exemple" },
    Text = new PasskeyText
    {
        SignInTitle = "Connexion à {0}",
        SignInWithPasskey = "Se connecter avec une clé d'accès"
    },
    Messages = new PasskeyMessages
    {
        NetworkFailure = "Impossible de joindre le serveur. Vérifiez votre connexion."
    }
};
```

The server's own error `message` is never shown. A screen that needs to tell refusals apart reads `PasskeyError.BackendCode` and shows its own text.

## What the screens offer

`PasskeyConfiguration.Experience` (`PasskeyExperience`) shapes the flows rather than the look:

| Property | Default | What it does |
|---|---|---|
| `SignInMode` | `Choice` | `UsernameLess` (one passkey button), `UsernameFirst` (username, then Continue) or `Choice` (both). Falls back to `UsernameFirst` when `PasskeyFeatures.EnableUsernameLessAuthentication` is off. |
| `AlternativeSignInLabel` | `null` | The label of your app's other way in, such as "Sign in with email". When set, every sign-in and error screen offers it and calls `AlternativeSignInRequestedAsync`. Must be null or non-blank. |
| `OfferRegistration` | `true` | Whether sign-in offers to create an account (only when `EnableRegistration` is on). |
| `AskForEmail` | `false` | Whether registration asks for an email address. |
| `AskForInviteCode` | `false` | Whether registration asks for an invite code. |
| `OfferDeviceLinking` | `true` | Whether sign-in offers "Sign in with another device" and management offers "Link a device". Needs your navigator to implement `DeviceLinkRequestedAsync` and `DeviceApprovalRequestedAsync`. |

## One brand per deployment level: the sample's approach

[bam.maui.sample](../bam.maui.sample/README.md) keeps everything brand-specific in a settings file, one per deployment level, so a second brand is a second file rather than a code change:

| Level | Settings file | Sign-in domain |
|---|---|---|
| dev (Debug builds) | `samplesettings.dev.json` | `dev.whoiam.is` |
| test | `samplesettings.test.json` | `test.whoiam.is` |
| prod (Release builds) | `samplesettings.prod.json` | `whoiam.is` |

```json
{
  "relyingPartyId": "whoiam.is",
  "accountEndpoint": "https://www.whoiam.is/account/",
  "askForEmail": false,
  "branding": {
    "applicationName": "Passkey Sample",
    "primaryColor": "#2457C5",
    "secondaryColor": "#172B4D"
  }
}
```

How it works, if you want to copy it:

- The level comes from the shell's `build/Bam.Maui.Level.props` (bam.maui#30). The sample sets `BamAppSettingsName` to `samplesettings` and imports it; `-p:BamSampleLevel=dev|test|prod` (or `-p:BamAppLevel`) picks the level, Debug defaults to dev and Release to prod, and that level's file is embedded under one name, `samplesettings.json`. The csproj also gives dev and test their own package id suffix, so all three install side by side.
- `SampleSettings` reads the file with the shell's `BundledSettings`: camelCase names, comments allowed, unknown keys and repeated keys refused, and `themeMode` read by name (`"Dark"`), never as a number. A typo fails at start-up instead of falling back to a default. Another app does the same with its own settings class and file name.
- `branding` is a `PasskeyBranding`, so any of its members can be set there. `relyingPartyId`, `askForEmail`, `askForInviteCode` and `accountEndpoint` fill in the rest of the configuration and the backend options.
- Each level is its own relying party, so a passkey made on one level never signs in on another, and each level's domain serves its own `assetlinks.json`.

The code is in [SampleSettings.cs](https://github.com/BryanApellanes/bam.maui/blob/main/bam.maui.sample/SampleSettings.cs) and [MauiProgram.cs](https://github.com/BryanApellanes/bam.maui/blob/main/bam.maui.sample/MauiProgram.cs).
