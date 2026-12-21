namespace Bam.Maui.Passkeys;

/// <summary>
/// The app's navigation, called by the library's screens when the user leaves a flow.  The library assumes no
/// navigation framework: an app using Shell routes here, one using a NavigationPage pushes or pops, one that swaps
/// <c>Window.Page</c> does that.  Each call comes on the thread the screen's command ran on (the UI thread).
/// </summary>
public interface IPasskeyNavigator
{
    /// <summary>The account is signed in: the backend verified the ceremony.  Move to the signed-in part of the app.</summary>
    /// <param name="signIn">The signed-in account.</param>
    /// <param name="flow">Whether this came from sign-in or from creating the account.</param>
    /// <returns>A task that completes when navigation is done.</returns>
    Task SignedInAsync(PasskeySignIn signIn, PasskeyFlow flow);

    /// <summary>The user chose the app's other way to sign in (<see cref="PasskeyExperience.AlternativeSignInLabel"/>).</summary>
    /// <returns>A task that completes when navigation is done.</returns>
    Task AlternativeSignInRequestedAsync();

    /// <summary>The user wants to create an account.  Show the registration screen.</summary>
    /// <returns>A task that completes when navigation is done.</returns>
    Task RegistrationRequestedAsync();

    /// <summary>The user wants to sign in to an existing account.  Show the sign-in screen.</summary>
    /// <returns>A task that completes when navigation is done.</returns>
    Task SignInRequestedAsync();

    /// <summary>
    /// The session ended: the user signed out, or removed the passkey this session was opened with.  Move to the
    /// signed-out part of the app.  Without an override this shows the sign-in screen.
    /// </summary>
    /// <param name="signOut">What the backend said; <see cref="PasskeySignOut.NextUrl"/> is a path on the relying party's site or null.</param>
    /// <returns>A task that completes when navigation is done.</returns>
    Task SignedOutAsync(PasskeySignOut signOut) => SignInRequestedAsync();

    /// <summary>
    /// The person chose "Sign in with another device": show <see cref="LinkThisDevicePage"/>.  The default shows sign-in
    /// again, so an app written before device linking still compiles; turn off
    /// <see cref="PasskeyExperience.OfferDeviceLinking"/> or implement this.
    /// </summary>
    /// <returns>A task that completes when the screen is shown.</returns>
    Task DeviceLinkRequestedAsync() => SignInRequestedAsync();

    /// <summary>
    /// The person chose "Link a device" while signed in: show <see cref="ApproveDevicePage"/>.  The default throws
    /// <see cref="NotSupportedException"/>, which the screen reports as a failure with Try again, so the button never
    /// silently does nothing.
    /// </summary>
    /// <returns>A task that completes when the screen is shown.</returns>
    Task DeviceApprovalRequestedAsync() => Task.FromException(new NotSupportedException("This app's IPasskeyNavigator doesn't implement DeviceApprovalRequestedAsync; implement it or turn off PasskeyExperience.OfferDeviceLinking."));
}
