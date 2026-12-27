using System.Reflection;

namespace Bam.Maui.Passkeys;

/// <summary>
/// Every piece of text the library's screens show apart from error messages (those are <see cref="PasskeyMessages"/>).
/// Replace members to reword or localize. <c>{0}</c> in a member marked "takes the app name" is replaced with
/// <see cref="PasskeyBranding.ApplicationName"/>.
/// </summary>
public sealed class PasskeyText
{
    /// <summary>The sign-in heading. Takes the app name.</summary>
    public string SignInTitle { get; set; } = "Sign in to {0}";

    /// <summary>The line under the sign-in heading.</summary>
    public string Welcome { get; set; } = "Welcome back. Use the passkey saved on this device.";

    /// <summary>The main sign-in button.</summary>
    public string SignInWithPasskey { get; set; } = "Sign in with a passkey";

    /// <summary>The label of the username field.</summary>
    public string UsernameLabel { get; set; } = "Username";

    /// <summary>The hint inside an empty username field.</summary>
    public string UsernamePlaceholder { get; set; } = "Your username";

    /// <summary>The note above the username field in <see cref="PasskeySignInMode.Choice"/> mode.</summary>
    public string UsernameChoiceHint { get; set; } = "Passkey not offered? Enter your username.";

    /// <summary>The button that signs in the entered username.</summary>
    public string Continue { get; set; } = "Continue";

    /// <summary>The sign-in screen's link to registration.</summary>
    public string CreateAccountPrompt { get; set; } = "New here? Create an account";

    /// <summary>The registration heading. Takes the app name.</summary>
    public string RegistrationTitle { get; set; } = "Create your {0} account";

    /// <summary>What a passkey is, shown on the registration screen.</summary>
    public string PasskeyExplanation { get; set; } = "A passkey replaces your password. It's saved on this device, and you unlock it the same way you unlock the device.";

    /// <summary>The benefits listed on the registration screen, one line each.</summary>
    public IReadOnlyList<string> PasskeyBenefits { get; set; } = new[]
    {
        "Nothing to remember or type.",
        "It can't be phished or reused on another site.",
        "It syncs to your other devices through your password manager."
    };

    /// <summary>The label of the display name field.</summary>
    public string DisplayNameLabel { get; set; } = "Name";

    /// <summary>The label of the email field.</summary>
    public string EmailLabel { get; set; } = "Email";

    /// <summary>The label of the invite code field.</summary>
    public string InviteCodeLabel { get; set; } = "Invite code";

    /// <summary>The button that creates the account and its passkey.</summary>
    public string CreatePasskey { get; set; } = "Create a passkey";

    /// <summary>The registration screen's link back to sign-in.</summary>
    public string SignInPrompt { get; set; } = "Already have an account? Sign in";

    /// <summary>Shown while a ceremony runs and the system prompt is up.</summary>
    public string Working { get; set; } = "Follow the prompt on your device.";

    /// <summary>
    /// Shown while the system prompt is up to confirm a recent sign-in, which the backend asked for before adding or
    /// removing a passkey.
    /// </summary>
    public string ConfirmingRecentSignIn { get; set; } = "Confirm it's you with your passkey to continue.";

    /// <summary>The button that stops a ceremony in progress.</summary>
    public string Cancel { get; set; } = "Cancel";

    /// <summary>The success heading after signing in. Takes the app name.</summary>
    public string SignedInTitle { get; set; } = "You're signed in to {0}";

    /// <summary>The success heading after creating an account. Takes the app name.</summary>
    public string RegisteredTitle { get; set; } = "Your {0} account is ready";

    /// <summary>The line under a registration success heading.</summary>
    public string RegisteredDetail { get; set; } = "Your passkey is saved. Next time, sign in with it.";

    /// <summary>The button that leaves a success screen.</summary>
    public string Done { get; set; } = "Continue";

    /// <summary>The heading of an error screen when sign-in failed.</summary>
    public string SignInFailedTitle { get; set; } = "Couldn't sign in";

    /// <summary>The heading of an error screen when registration failed.</summary>
    public string RegistrationFailedTitle { get; set; } = "Couldn't create the passkey";

    /// <summary>The heading of an error screen when the backend isn't taking sign-ups (bam.maui#38).</summary>
    public string SignUpClosedTitle { get; set; } = "Sign-up is closed";

    /// <summary>The message when the backend isn't taking sign-ups: the passkey wasn't the problem.</summary>
    public string SignUpClosedMessage { get; set; } = "This service isn't taking new accounts right now. If you already have one, sign in.";

    /// <summary>The heading of an error screen when sign-up needs an invite code (bam.maui#38).</summary>
    public string InviteRequiredTitle { get; set; } = "Invite code needed";

    /// <summary>
    /// The message when sign-up needs an invite code and the form asks for one.  The backend refuses a missing code and a
    /// wrong one alike, so the text must be true for both.
    /// </summary>
    public string InviteCodeNeededMessage { get; set; } = "Sign-up here needs a valid invite code. Go back to enter or check it.";

    /// <summary>The message when sign-up needs an invite code and this app doesn't ask for one.</summary>
    public string InviteRequiredMessage { get; set; } = "Sign-up here needs an invite code, and this app can't take one.";

    /// <summary>The heading of an error screen when the device can't use passkeys.</summary>
    public string UnavailableTitle { get; set; } = "Passkeys aren't available";

    /// <summary>The heading of an error screen when the device needs setting up first.</summary>
    public string DeviceSetupTitle { get; set; } = "This device needs setting up";

    /// <summary>The heading of an error screen when the network failed.</summary>
    public string NetworkTitle { get; set; } = "You're offline";

    /// <summary>The note shown after the user dismissed the system prompt. Not an error.</summary>
    public string Cancelled { get; set; } = "No problem. Try again whenever you're ready.";

    /// <summary>The recovery button that runs the ceremony again.</summary>
    public string TryAgain { get; set; } = "Try again";

    /// <summary>The failure screen's way back to the form.</summary>
    public string Back { get; set; } = "Back";

    /// <summary>The recovery note telling the user what to set up, for a device that needs it.</summary>
    public string DeviceSetupHint { get; set; } = "Open your device settings, then come back and try again.";

    /// <summary>The recovery button from a failed registration to sign-in.</summary>
    public string SignInInstead { get; set; } = "Sign in instead";

    /// <summary>The recovery button from a failed sign-in to registration.</summary>
    public string CreateAccountInstead { get; set; } = "Create an account";

    /// <summary>The recovery button when the session has ended.</summary>
    public string SignInAgain { get; set; } = "Sign in again";

    /// <summary>The progress line for a call that puts up no system prompt (listing, renaming, removing, signing out, saving the profile).</summary>
    public string Updating { get; set; } = "Just a moment.";

    /// <summary>The management heading.</summary>
    public string ManagementTitle { get; set; } = "Your passkeys";

    /// <summary>The line under the management heading. Takes the app name.</summary>
    public string ManagementIntro { get; set; } = "These are the passkeys you can sign in to {0} with.";

    /// <summary>The heading of the empty state, when the account has no passkeys.</summary>
    public string NoPasskeysTitle { get; set; } = "No passkeys yet";

    /// <summary>The empty state's explanation.</summary>
    public string NoPasskeysMessage { get; set; } = "Add a passkey to sign in with this device instead of a password.";

    /// <summary>The button that adds another passkey.</summary>
    public string AddPasskey { get; set; } = "Add a passkey";

    /// <summary>The label of the field naming a passkey, when adding or renaming one.</summary>
    public string PasskeyNameLabel { get; set; } = "Passkey name (optional)";

    /// <summary>The hint inside an empty passkey name field.</summary>
    public string PasskeyNamePlaceholder { get; set; } = "For example, My phone";

    /// <summary>What a passkey without a name is called in the list.</summary>
    public string UnnamedPasskey { get; set; } = "Passkey";

    /// <summary>When a passkey was added. <c>{0}</c> is the date.</summary>
    public string AddedOn { get; set; } = "Added {0}";

    /// <summary>When a passkey last signed in. <c>{0}</c> is the date.</summary>
    public string LastUsedOn { get; set; } = "Last used {0}";

    /// <summary>The tag on the passkey this session was opened with.</summary>
    public string CurrentPasskey { get; set; } = "You signed in with this one";

    /// <summary>The line on a passkey the backend reports as backed up (synced by a password manager to the person's other devices).</summary>
    public string SyncedPasskey { get; set; } = "Synced by your password manager";

    /// <summary>The line on a passkey the backend reports as not backed up: it lives on one device and is lost with it.</summary>
    public string DeviceBoundPasskey { get; set; } = "Saved on one device only";

    /// <summary>The button that renames a passkey.</summary>
    public string Rename { get; set; } = "Rename";

    /// <summary>The button that saves a passkey's new name, or a profile.</summary>
    public string Save { get; set; } = "Save";

    /// <summary>The button that removes a passkey.</summary>
    public string Remove { get; set; } = "Remove";

    /// <summary>The heading of the removal confirmation.</summary>
    public string RemoveTitle { get; set; } = "Remove this passkey?";

    /// <summary>What removing a passkey does.</summary>
    public string RemoveMessage { get; set; } = "You won't be able to sign in with it any more. Your password manager may keep it until you delete it there.";

    /// <summary>The extra line when the passkey is the one this session was opened with.</summary>
    public string RemoveCurrentMessage { get; set; } = "You signed in with this passkey, so removing it signs you out here.";

    /// <summary>The button that keeps the passkey and closes the removal confirmation.</summary>
    public string Keep { get; set; } = "Keep it";

    /// <summary>Shown when the server refuses to remove the account's only passkey.</summary>
    public string LastPasskeyMessage { get; set; } = "This is your only passkey. Add another one before you remove it.";

    /// <summary>The tag on the passkey that holds the account key (the account's registered key set).</summary>
    public string AccountKeyPasskey { get; set; } = "Account key";

    /// <summary>The removal confirmation's extra line for the passkey that holds the account key.</summary>
    public string RemoveAccountKeyMessage { get; set; } = "This passkey holds your account key.";

    /// <summary>The heading of the panel that moves the account key before its passkey is removed.</summary>
    public string MoveAccountKeyTitle { get; set; } = "Move your account key";

    /// <summary>What moving the account key does.</summary>
    public string MoveAccountKeyMessage { get; set; } = "Choose another of your passkeys to hold your account key. Then confirm with the passkey you're removing.";

    /// <summary>The label of the choice of passkey to move the account key to.</summary>
    public string MoveAccountKeyTo { get; set; } = "Move it to";

    /// <summary>The button that moves the account key and removes the passkey.</summary>
    public string MoveAccountKey { get; set; } = "Move key and remove";

    /// <summary>The button that removes the passkey without moving the account key.</summary>
    public string RemoveWithoutMoving { get; set; } = "Remove without moving";

    /// <summary>What removing without moving does, shown beside <see cref="RemoveWithoutMoving"/>.</summary>
    public string RemoveWithoutMovingMessage { get; set; } = "If you no longer have the device, choose \"This device is lost\" to recover your account key instead. Remove it without moving only if you can't recover the key: you can't sign in with it after that, but its key still counts as your account key until it is replaced.";

    /// <summary>Shown when the server refuses the passkey chosen to hold the account key.</summary>
    public string AccountKeyHeirRefusedMessage { get; set; } = "That passkey can't hold your account key. Choose another one.";

    /// <summary>Shown when the account's passkeys changed while the account key was being moved; Back loads the list again.</summary>
    public string PasskeysChangedMessage { get; set; } = "Your passkeys changed while this was open. Check the list and try again.";

    /// <summary>The action on the account-key passkey, and in the move panel, that starts a lost-device recovery.</summary>
    public string LostDevice { get; set; } = "This device is lost";

    /// <summary>The heading of the panel that recovers the account key, and the button that opens it when no passkey holds the key.</summary>
    public string RecoverAccountKey { get; set; } = "Recover your account key";

    /// <summary>What recovering the account key does.</summary>
    public string RecoveryMessage { get; set; } = "Choose a passkey on this device to take over your account key, then confirm with it. The key moves after a waiting period, and you can cancel it until then.";

    /// <summary>The recovery panel's extra line when a lost passkey is named: it stops signing in at once.</summary>
    public string RecoveryLostMessage { get; set; } = "The lost passkey stops signing in as soon as you confirm.";

    /// <summary>The button that starts the recovery.</summary>
    public string StartRecovery { get; set; } = "Recover the key";

    /// <summary>The heading shown when no passkey holds the account key and a recovery can start.</summary>
    public string KeySetRecoverableTitle { get; set; } = "No passkey holds your account key";

    /// <summary>What the person can do when no passkey holds the account key.</summary>
    public string KeySetRecoverableMessage { get; set; } = "Choose one of your passkeys to take it over. The key moves after a waiting period, so there is time to cancel it if you didn't ask for it.";

    /// <summary>
    /// Shown when no passkey holds the account key and recovery can't move it (<see cref="PasskeyList.KeySetUnrecoverable"/>),
    /// and when such a recovery is refused.  It isn't a fault: the key may be held by another device or by a key support set up.
    /// Only someone who lost what holds it needs support, so a white-label app can name its own support channel here.
    /// </summary>
    public string KeySetUnrecoverableMessage { get; set; } = "Your account key is held somewhere other than your passkeys, such as another device or a key support set up, so it can't be moved from here. If you've lost what holds it, contact support.";

    /// <summary>The heading of the notice about a recovery that is waiting.</summary>
    public string PendingRecoveryTitle { get; set; } = "Your account key is moving";

    /// <summary>The notice about a waiting recovery.  <c>{0}</c> is the passkey it moves to, <c>{1}</c> when.</summary>
    public string PendingRecoveryMessage { get; set; } = "Your account key moves to {0} on {1}. Until then you can cancel it here or on any device you're signed in on. If you didn't start this, cancel it and remove that passkey.";

    /// <summary>The sign-in screen's notice about a waiting recovery.  <c>{0}</c> is when the key moves.</summary>
    public string SignInPendingRecoveryMessage { get; set; } = "Your account key is set to move to another of your passkeys on {0}. If you didn't start this, cancel it and remove the passkey it moves to.";

    /// <summary>The sign-in notice's extra line when this app doesn't manage passkeys, so it can't cancel the move itself.</summary>
    public string SignInPendingRecoveryElsewhereMessage { get; set; } = "If you didn't start this, cancel it where you manage your passkeys, and remove the passkey it moves to.";

    /// <summary>The button on the sign-in notice that goes on into the app.</summary>
    public string ContinueSignedIn { get; set; } = "Continue";

    /// <summary>Shown when the recovery to cancel is no longer waiting; Back returns to the notice.</summary>
    public string RecoveryGoneMessage { get; set; } = "That move is no longer waiting. Check your passkeys once you're in.";

    /// <summary>
    /// Stands in for the passkey a waiting recovery moves to when it isn't in the list, so it doesn't read like an
    /// ordinary unnamed passkey.
    /// </summary>
    public string UnlistedHeir { get; set; } = "a passkey that isn't in your list";

    /// <summary>The button that cancels a waiting recovery.</summary>
    public string CancelRecovery { get; set; } = "Cancel the move";

    /// <summary>Shown when the chosen passkey is too new to take over the account key.  <c>{0}</c> is when it can.</summary>
    public string RecoveryHeirTooNewMessage { get; set; } = "That passkey is too new to take over your account key. It can from {0}. Choose another one.";

    /// <summary>Shown when the chosen passkey is too new to take over the account key and the backend didn't say when it can.</summary>
    public string RecoveryHeirTooNewLaterMessage { get; set; } = "That passkey is too new to take over your account key yet. Choose another one.";

    /// <summary>Shown when a move of the account key is already waiting; Back loads the list again.</summary>
    public string RecoveryPendingMessage { get; set; } = "A move of your account key is already waiting. Check the list.";

    /// <summary>Shown when this app's backend can't recover the account key; Back loads the list again.</summary>
    public string RecoveryUnavailableMessage { get; set; } = "Your account key can't be recovered here.";

    /// <summary>The button that loads the list again.</summary>
    public string Refresh { get; set; } = "Refresh";

    /// <summary>The button that ends the session.</summary>
    public string SignOut { get; set; } = "Sign out";

    /// <summary>The heading of an error screen when listing or changing passkeys failed.</summary>
    public string ManagementFailedTitle { get; set; } = "Couldn't update your passkeys";

    /// <summary>The heading of an error screen when saving the profile failed.</summary>
    public string ProfileFailedTitle { get; set; } = "Couldn't save your details";

    /// <summary>Shown on the registration success screen when sign-up couldn't save the name and email.</summary>
    public string ProfileNotSavedMessage { get; set; } = "Your account is ready, but your name and email weren't saved. Save them now?";

    /// <summary>Shown on the sign-in screen while the app takes over after sign-in.</summary>
    public string SigningIn { get; set; } = "Opening your account.";

    /// <summary>The heading on the management screen while the app takes over after sign-out.</summary>
    public string SignedOutTitle { get; set; } = "You're signed out";

    /// <summary>Shown under <see cref="SignedOutTitle"/>.</summary>
    public string SigningOut { get; set; } = "Closing your account.";

    /// <summary>The sign-in screen's link to the new-device side of device linking.</summary>
    public string SignInWithAnotherDevice { get; set; } = "Sign in with another device";

    /// <summary>The management screen's link to approving another device.</summary>
    public string LinkDeviceEntry { get; set; } = "Link a device";

    /// <summary>The new-device screen's heading.</summary>
    public string LinkDeviceTitle { get; set; } = "Sign in with another device";

    /// <summary>Under <see cref="LinkDeviceTitle"/>.  <c>{0}</c> is the app's name.</summary>
    public string LinkDeviceIntro { get; set; } = "Use a device where you're signed in to {0} to let this one in. Then you'll make a passkey for this device.";

    /// <summary>The label of the new device's name field.</summary>
    public string DeviceNameLabel { get; set; } = "This device's name";

    /// <summary>The placeholder of the new device's name field.</summary>
    public string DeviceNamePlaceholder { get; set; } = "For example, Pixel 9";

    /// <summary>The button that asks for a link code.</summary>
    public string GetLinkCode { get; set; } = "Get a code";

    /// <summary>Shown while the code is requested.</summary>
    public string LinkRequesting { get; set; } = "Getting a code.";

    /// <summary>The heading over the code the person types on the other device.</summary>
    public string LinkCodeTitle { get; set; } = "Enter this code on your other device";

    /// <summary>Under the code.</summary>
    public string LinkCodeInstructions { get; set; } = "On a device where you're signed in, open your passkeys, choose Link a device, and enter this code.";

    /// <summary>Under the code when the server named where to approve.  <c>{0}</c> is the address.</summary>
    public string LinkCodeAddress { get; set; } = "Or go to {0}";

    /// <summary>Under the code.  <c>{0}</c> is when it expires, in local time.</summary>
    public string LinkCodeExpires { get; set; } = "The code works until {0}.";

    /// <summary>Shown while waiting for the approval.</summary>
    public string LinkWaiting { get; set; } = "Waiting for your other device.";

    /// <summary>The heading once the other device approved.</summary>
    public string LinkApprovedTitle { get; set; } = "Approved";

    /// <summary>Under <see cref="LinkApprovedTitle"/>.</summary>
    public string LinkApprovedMessage { get; set; } = "Now make a passkey for this device.";

    /// <summary>
    /// Once approved, before the passkey is made: which account this device joins.  <c>{0}</c> is the account's name from
    /// the server's options; a replacement must keep it, or the screen names no account.
    /// </summary>
    public string LinkJoiningAccount { get; set; } = "This device will join the account {0}. Go on only if that's your account.";

    /// <summary>The button that stops before the passkey is made, when the account isn't the person's own.</summary>
    public string LinkNotMyAccount { get; set; } = "That's not my account";

    /// <summary>The heading of an error screen on the new-device side.</summary>
    public string LinkDeviceFailedTitle { get; set; } = "Couldn't link this device";

    /// <summary>The approving screen's heading.</summary>
    public string ApproveDeviceTitle { get; set; } = "Link a device";

    /// <summary>Under <see cref="ApproveDeviceTitle"/>.</summary>
    public string ApproveDeviceIntro { get; set; } = "Enter the code shown on the device you want to sign in.";

    /// <summary>The label of the code field.</summary>
    public string LinkCodeLabel { get; set; } = "Code";

    /// <summary>The placeholder of the code field.</summary>
    public string LinkCodePlaceholder { get; set; } = "ABCD-EFGH";

    /// <summary>The button that looks up the code.</summary>
    public string CheckLinkCode { get; set; } = "Check the code";

    /// <summary>Not shown since bam.maui#145: the preview's heading no longer carries the device's name (see <see cref="ApproveDeviceHeading"/>).</summary>
    [Obsolete("The preview no longer puts the device's name in its question. Set ApproveDeviceHeading, ApproveDeviceCallsItself and ApproveDeviceNoName instead.")]
    public string ApproveDeviceQuestion { get; set; } = "Let {0} sign in to your account?";

    /// <summary>
    /// The heading of the preview.  It carries no name: the name the device gave itself, which no one has checked, shows
    /// apart from the app's words, after <see cref="ApproveDeviceCallsItself"/>.
    /// </summary>
    public string ApproveDeviceHeading { get; set; } = "Let this device sign in to your account?";

    /// <summary>Beside the device's name in the preview, presenting it as the device's own claim.</summary>
    public string ApproveDeviceCallsItself { get; set; } = "It calls itself";

    /// <summary>In the preview in place of the claim, when the new device sent neither a name nor a platform.</summary>
    public string ApproveDeviceNoName { get; set; } = "It didn't say what it is.";

    /// <summary>Not shown since bam.maui#145: the platform is the device's own claim, so it shows with the name (see <see cref="ApproveDeviceCallsItself"/>).</summary>
    [Obsolete("The platform now shows with the device's name, apart from the app's words. Set ApproveDeviceAskedAt instead.")]
    public string ApproveDeviceDetail { get; set; } = "{0}, asked at {1}";

    /// <summary>Under the preview's claim.  <c>{0}</c> is when the device asked, in local time.</summary>
    public string ApproveDeviceAskedAt { get; set; } = "Asked at {0}";

    /// <summary>What the preview calls a device that sent no name.</summary>
    public string UnnamedDevice { get; set; } = "A new device";

    /// <summary>The preview's warning when the server sent none.</summary>
    public string ApproveDeviceWarning { get; set; } = "Only approve a device you're holding. Anyone you approve can sign in to your account.";

    /// <summary>The button that approves with a passkey.</summary>
    public string ApproveDevice { get; set; } = "Approve with a passkey";

    /// <summary>The button that refuses the request.</summary>
    public string DenyDevice { get; set; } = "Deny";

    /// <summary>The heading after approving.  <c>{0}</c> is the device's name.</summary>
    public string DeviceApprovedTitle { get; set; } = "{0} can finish signing in";

    /// <summary>The heading after denying.</summary>
    public string DeviceDeniedTitle { get; set; } = "Request denied";

    /// <summary>The button that resets the approving screen.</summary>
    public string LinkAnotherDevice { get; set; } = "Link another device";

    /// <summary>The heading of an error screen on the approving side.</summary>
    public string ApproveDeviceFailedTitle { get; set; } = "Couldn't link the device";

    /// <summary>The heading when the server doesn't link devices.</summary>
    public string LinkUnavailableTitle { get; set; } = "Linking isn't available";

    /// <summary>Shown when the server doesn't link devices.</summary>
    public string LinkUnavailableMessage { get; set; } = "This service doesn't link devices yet.";

    /// <summary>The heading when the account server can't pair devices (bam.maui#155).</summary>
    public string PairingUnavailableTitle { get; set; } = "Pairing isn't available";

    /// <summary>Shown when the account server can't pair devices; ordinary device links may still work.</summary>
    public string PairingUnavailableMessage { get; set; } = "This account server can't pair devices yet.";

    /// <summary>Approving side: the code is for another kind of request than this screen approves (bam.maui#155).</summary>
    public string LinkPurposeMismatchMessage { get; set; } = "This code is for a different kind of request. Use it on the screen that asked for it.";

    /// <summary>Approving side: the code matches no waiting request.</summary>
    public string LinkCodeWrongMessage { get; set; } = "That code isn't right, or it expired. Check the code on the other device.";

    /// <summary>New-device side: the request is no longer on the server.</summary>
    public string LinkRequestGoneMessage { get; set; } = "This request is no longer valid. Start again.";

    /// <summary>The request expired.</summary>
    public string LinkExpiredMessage { get; set; } = "The code expired. Start again for a new one.";

    /// <summary>New-device side: the other device denied the request.</summary>
    public string LinkDeniedMessage { get; set; } = "Your other device denied the request.";

    /// <summary>Too many wrong codes were tried.</summary>
    public string LinkLockedMessage { get; set; } = "Too many wrong codes were tried, so this request is locked. Start again on the new device.";

    /// <summary>The request was already used.</summary>
    public string LinkUsedMessage { get; set; } = "This request was already used.";

    /// <summary>The passkey couldn't approve.</summary>
    public string LinkApprovalRefusedMessage { get; set; } = "That passkey couldn't approve it. Use a passkey for this account.";

    /// <summary>Puts the app name into a member that takes it.</summary>
    /// <param name="template">The member's text.</param>
    /// <param name="applicationName">The brand's app name.</param>
    /// <returns>The text with <c>{0}</c> replaced; any other brace is left as it is.</returns>
    public static string WithName(string template, string applicationName)
    {
        ArgumentNullException.ThrowIfNull(template);
        // Not string.Format: a translation with a stray brace must not throw on screen.
        return template.Replace("{0}", applicationName ?? string.Empty, StringComparison.Ordinal);
    }

    /// <summary>
    /// Puts a name that came from a server or another device (a device's name, a passkey's name) into
    /// <paramref name="template"/> in place of <c>{0}</c>, wrapped in FIRST STRONG ISOLATE and POP DIRECTIONAL ISOLATE
    /// (U+2068, U+2069), so a right-to-left name can't reorder the template's own words and punctuation (bam.maui#71).
    /// The name is cleaned here too (cleaning twice changes nothing), so a bidi control in it can never close the isolate early.
    /// </summary>
    /// <param name="template">The text with <c>{0}</c> where the name goes.</param>
    /// <param name="name">The name; callers clean it already, and fall back to their own text when nothing is left.  That
    /// fallback is cleaned too, so a translation's own bidi marks (LRM, RLM) in it are dropped; inside the isolate they aren't needed.</param>
    /// <returns>The text with the isolated name.</returns>
    public static string WithIsolatedName(string template, string name)
    {
        return WithName(template, "\u2068" + (DisplayText.Clean(name) ?? string.Empty) + "\u2069");
    }

    /// <summary>Checks every member has text.</summary>
    /// <exception cref="ArgumentException">A member is null or blank; the message names it.</exception>
    public void Validate()
    {
        foreach (PropertyInfo property in typeof(PasskeyText).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.PropertyType == typeof(string))
            {
                if (string.IsNullOrWhiteSpace((string?)property.GetValue(this)))
                {
                    throw new ArgumentException($"PasskeyText.{property.Name} must have text.");
                }
            }
        }
        if (PasskeyBenefits is null || PasskeyBenefits.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException("PasskeyText.PasskeyBenefits must be a list of non-blank lines (it may be empty).");
        }
    }
}
