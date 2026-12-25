# Getting started

This page takes a new .NET MAUI app to a working passkey sign-up and sign-in with `Bam.Maui.Passkeys`. It uses the library's built-in screens and its HTTP backend, which talks to a bam host's account endpoints (bam.useraccounts). For the full reference, see [bam.maui/README.md](../bam.maui/README.md).

You need:

- .NET 10 and the MAUI workload (`dotnet workload install maui`).
- A domain you control, served over https, to be the relying party (for example `example.com`).
- A server on that domain that speaks the account endpoints. The reference server is bam.useraccounts. Another server works too if you write your own backend; see [The backend contract](backend-contract.md).

## 1. Add the package

The package id is `BamToolkit.Maui.Passkeys` (the namespace is `Bam.Maui.Passkeys`). Versions before 1.0 are previews, numbered `0.x.y-preview.N`.

The package isn't on nuget.org yet. Once it's published, add it with:

```bash
dotnet add package BamToolkit.Maui.Passkeys --prerelease
```

It depends on the `BamToolkit.Base` package, so `BamToolkit.Base` goes to nuget.org first. Neither `BamToolkit.Base` nor `BamToolkit.Maui.Passkeys` is on nuget.org yet; the first publish is tracked on bam.maui#33.

Until then, build from source inside bamtk. bam.maui references the framework as sibling submodules, so it has to sit at `submodules/bam.maui` in a bamtk checkout:

```bash
git clone --branch bamtk https://github.com/BryanApellanes/bamtk.git
cd bamtk
# The submodule URLs are SSH (git@github.com:...). Without an SSH key for GitHub, read them over https instead.
# This is global and stays set; undo it with: git config --global --unset url."https://github.com/".insteadOf
git config --global url."https://github.com/".insteadOf "git@github.com:"
git submodule update --init submodules/bam.maui
bash submodules/bam.maui/build/init-framework.sh
```

`init-framework.sh` checks out only the framework submodules bam.maui needs. Then reference the project from your app, and import the check that fails the build if a platform target would get the plain `net10.0` build (`BAMMAUI004`, bam.maui#91):

```xml
<ItemGroup>
  <ProjectReference Include="..\bamtk\submodules\bam.maui\bam.maui\bam.maui.csproj" />
</ItemGroup>
<Import Project="..\bamtk\submodules\bam.maui\build\BamMauiPlatformReference.targets" />
```

Building from your app's solution builds every platform target the host can build, so each platform gets its native authenticator: android, ios, maccatalyst and windows on a Windows host; no windows target on macOS. On Linux only `net10.0` is built unless you pass `-p:BamMauiAndroidOnLinux=true` on the command line, which adds android (the Apple workloads don't restore on Linux). Without it an Android app build on Linux fails with `BAMMAUI004` rather than shipping without native code. Don't pass `-p:BamPlatformTargets=false` to an app build: it gives the app the plain `net10.0` build, which reports passkeys as unsupported. See [Troubleshooting](troubleshooting.md#build-warnings-and-errors).

## 2. Check the minimum versions

The app installs on older versions than passkeys need. Where passkeys can't run, the library says so and the screens show "unavailable" instead of failing a ceremony.

| Platform | Passkeys from |
|---|---|
| Android | Android 14 (API 34) |
| iOS and Mac Catalyst | 16 |
| Windows | 10 1903 |

The install minimums and what each platform supports are in the [Platform support](../bam.maui/README.md#platform-support) matrix.

## 3. Set up each platform

Pick one relying party id, a bare lowercase host name such as `example.com`, with no scheme, port or path. It must be the RP id your server uses, and the domain must vouch for your app.

### Android

1. Serve `https://<rp id>/.well-known/assetlinks.json` naming your app's package and the SHA-256 fingerprint of its signing certificate, with both relations:

   ```json
   [
     {
       "relation": [
         "delegate_permission/common.handle_all_urls",
         "delegate_permission/common.get_login_creds"
       ],
       "target": {
         "namespace": "android_app",
         "package_name": "com.example.app",
         "sha256_cert_fingerprints": [ "AB:CD:...:EF" ]
       }
     }
   ]
   ```

2. Tell the server to accept your app's origin: `android:apk-key-hash:` followed by the unpadded base64url SHA-256 of the signing certificate. In bam.useraccounts that list is `PasskeyOptions.AllowedAppOrigins`. One way to get the hash from the colon-separated fingerprint that `keytool -list -v` prints:

   ```bash
   echo "AB:CD:...:EF" | tr -d ':' | xxd -r -p | base64 | tr '+/' '-_' | tr -d '='
   ```

3. Debug and release builds are signed with different certificates. Each needs its own fingerprint in `assetlinks.json` and its own origin on the server. List the debug certificate's fingerprint and its `android:apk-key-hash:` origin only on a development relying party, never on production. The debug keystore has a fixed, public password (`android`), sits unprotected on developer machines and CI runners, and gets copied around, so a production domain that vouches for it vouches for any build signed with it. Production lists release certificates only. If the app is distributed through Google Play with Play App Signing, the certificate on users' devices is Google's app signing key, not your upload key: take its SHA-256 from Play Console (App integrity, App signing) for `assetlinks.json` and the origin.
4. On the test device, set a screen lock and a password manager with passkeys turned on (Google Password Manager or another).

### iOS and Mac Catalyst

1. Add the Associated Domains entitlement with `webcredentials:<rp id>` to the app's `Entitlements.plist`:

   ```xml
   <key>com.apple.developer.associated-domains</key>
   <array>
     <string>webcredentials:example.com</string>
   </array>
   ```

2. Serve `https://<rp id>/.well-known/apple-app-site-association` with a `webcredentials` section listing `<Team ID>.<bundle id>`:

   ```json
   { "webcredentials": { "apps": [ "ABCDE12345.com.example.app" ] } }
   ```

   Apple fetches this file through its CDN, so a change can take a while to reach devices.
3. On the test device, set a passcode and turn on iCloud Keychain or another passkey provider.
4. The origin the server sees is `https://<rp id>`, so there is nothing extra to allow.

### Windows

Nothing to add: no manifest entry and no association file. The origin the server sees is `https://<rp id>`. Windows doesn't check that a desktop app belongs to the relying party, so the library checks that every set of options names the configured relying party before it calls Windows.

More detail: [Platform setup](../bam.maui/README.md#platform-setup).

## 4. Register the library in MauiProgram

Build a `PasskeyConfiguration`, bind the HTTP backend on a bam `ServiceRegistry`, then bridge both into MAUI's services:

```csharp
using Bam.DependencyInjection;
using Bam.Maui.Passkeys;

namespace Example;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        PasskeyConfiguration configuration = new PasskeyConfiguration
        {
            RelyingPartyId = "example.com",
            Branding = new PasskeyBranding
            {
                ApplicationName = "Example",
                PrimaryColor = "#2457C5"
            },
            // Device linking needs two more navigator members; turn it on once they're written.
            Experience = new PasskeyExperience { OfferDeviceLinking = false }
        };

        ServiceRegistry registry = new ServiceRegistry();
        registry.AddHttpPasskeyBackend(configuration);          // https://example.com/account/
        AppNavigator navigator = new AppNavigator(registry);

        MauiAppBuilder builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();
        builder.Services.AddBamPasskeys(registry, configuration);
        builder.Services.AddBamPasskeyUi(registry, navigator);  // after AddBamPasskeys
        builder.Services.AddSingleton(navigator);
        return builder.Build();
    }
}
```

What each call does:

- `AddHttpPasskeyBackend` binds `HttpPasskeyBackend` as the `IPasskeyBackend`, unless you bound one already. The endpoints default to `https://<rp id>/account/`. To put them elsewhere on the same site, pass `new PasskeyHttpBackendOptions { AccountEndpoint = new Uri("https://www.example.com/account/") }`; the host must be the RP id or a subdomain of it.
- `AddBamPasskeys` validates the configuration (an invalid one throws `ArgumentException` naming the bad value), binds the platform's authenticator unless you bound your own, and makes `IPasskeyClient` and `IDeviceLinkClient` injectable.
- `AddBamPasskeyUi` binds the screens and your `IPasskeyNavigator`, and makes the pages injectable.

`PasskeyFeatures` switches operations on and off. Registration, authentication, username-less sign-in and management are all on by default.

## 5. Show the built-in screens

The screens don't navigate on their own. They call your `IPasskeyNavigator` when the person leaves a flow, and you decide what that means. This one swaps the window's root page:

```csharp
using Bam.DependencyInjection;
using Bam.Maui.Passkeys;

namespace Example;

public sealed class AppNavigator : IPasskeyNavigator
{
    private readonly ServiceRegistry _registry;

    public AppNavigator(ServiceRegistry registry)
    {
        _registry = registry;
    }

    public Page StartPage() => new NavigationPage(_registry.Get<PasskeySignInPage>());

    public Task SignedInAsync(PasskeySignIn signIn, PasskeyFlow flow)
    {
        ContentPage home = new ContentPage
        {
            Title = "Home",
            Content = new Label { Text = "Signed in as " + (signIn.DisplayName ?? signIn.Handle) }
        };
        return ShowAsync(new NavigationPage(home));
    }

    public Task RegistrationRequestedAsync() => ShowAsync(new NavigationPage(_registry.Get<PasskeyRegistrationPage>()));

    public Task SignInRequestedAsync() => ShowAsync(StartPage());

    // Called only when PasskeyExperience.AlternativeSignInLabel is set.
    public Task AlternativeSignInRequestedAsync() => Task.CompletedTask;

    private static Task ShowAsync(Page page)
    {
        Window window = Microsoft.Maui.Controls.Application.Current?.Windows.FirstOrDefault()
            ?? throw new InvalidOperationException("The app has no window.");
        window.Page = page;
        return Task.CompletedTask;
    }
}
```

If a navigator call throws, the screen catches it and shows a failure with Try again, so a missing window never leaves the screen stuck.

Open the app on the sign-in page:

```csharp
namespace Example;

public sealed class App : Microsoft.Maui.Controls.Application
{
    private readonly AppNavigator _navigator;

    public App(AppNavigator navigator)
    {
        _navigator = navigator;
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        return new Window(_navigator.StartPage());
    }
}
```

If your project keeps the template's `App.xaml`, put the constructor and `CreateWindow` in `App.xaml.cs` instead.

The other screens are `PasskeyManagementPage` (list, add, rename and remove passkeys, sign out), `LinkThisDevicePage` and `ApproveDevicePage`. Each also comes as a view (`PasskeySignInView` and so on) to put in a page of your own. `SignedOutAsync`, `DeviceLinkRequestedAsync` and `DeviceApprovalRequestedAsync` have defaults; implement the last two before you turn `OfferDeviceLinking` back on. See [Screens](../bam.maui/README.md#screens).

## 6. Sign up and sign in

Run the app on a device that passes step 3.

1. The sign-in page opens. If the device can't do passkeys, it shows "Passkeys aren't available" or "This device needs setting up" instead, with the reason. [Troubleshooting](troubleshooting.md) covers each one.
2. Tap "New here? Create an account". Enter a username and a name, then tap "Create a passkey".
3. The system prompt asks you to confirm with your fingerprint, face, PIN or screen lock. The library can't style this prompt.
4. The server verifies the new passkey. Only then does the screen say "Your Example account is ready". Tap Continue, and your navigator's `SignedInAsync` runs.
5. Restart the app and tap "Sign in with a passkey". The system offers the passkey it holds for `example.com`. Choose it, and `SignedInAsync` runs again.

The same calls work without the screens. Inject `IPasskeyClient`:

```csharp
PasskeyResult<PasskeySignIn> signUp = await passkeys.RegisterPasskeyAsync(
    new PasskeyRegistrationRequest { Handle = "ada", DisplayName = "Ada" },
    cancellationToken);

PasskeyResult<PasskeySignIn> signIn = await passkeys.AuthenticateAsync(cancellationToken);
if (signIn.Succeeded)
{
    // signIn.Value.Handle is who the server says signed in
}
else if (!signIn.WasCancelled)
{
    // signIn.Error.Category to branch on, signIn.Error.Message to show
}
```

No ceremony method throws for an expected failure. Each returns a `PasskeyResult`, and a dismissed prompt is `WasCancelled`, not an error.

## Next steps

- [Branding](branding.md): colours, logo, font, dark mode and every string the screens show.
- [The backend contract](backend-contract.md): what the client sends to the server, and how to use a server that isn't a bam host.
- [Troubleshooting](troubleshooting.md): what each failure means and how to fix it.
- [Device linking](../bam.maui/README.md#device-linking): sign in on a new device by approving it from one that's signed in.
- [bam.maui.sample](../bam.maui.sample/README.md): a complete app on the library, with a settings file per deployment level.
