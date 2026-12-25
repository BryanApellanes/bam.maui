namespace Bam.Maui.Passkeys;

/// <summary>
/// The sign-up form an app collects before creating an account with a passkey.
/// </summary>
public sealed record PasskeyRegistrationRequest
{
    /// <summary>The account identifier the user chose.</summary>
    public string Handle { get; init; } = string.Empty;

    /// <summary>The name the authenticator shows for the account.</summary>
    public string DisplayName { get; init; } = string.Empty;

    /// <summary>The user's email address, when the backend asks for one.</summary>
    public string? Email { get; init; }

    /// <summary>An invite code, when the backend's sign-up is invite-only.</summary>
    public string? InviteCode { get; init; }

    /// <summary>Names the type only: the email is personal data and the invite code is a reusable credential, and neither belongs in a log.</summary>
    public override string ToString() => nameof(PasskeyRegistrationRequest);
}

/// <summary>
/// What the backend returns when a registration begins.
/// </summary>
public sealed record PasskeyRegistrationChallenge
{
    /// <summary>The creation options to hand to the authenticator.</summary>
    public required WebAuthnCreationOptions Options { get; init; }

    /// <summary>The handle as the backend normalized it, or null when it returned none; completion uses this spelling.</summary>
    public string? Handle { get; init; }

    /// <summary>
    /// An opaque value the backend uses to find this registration at completion, or null when the backend issued none.
    /// It works once.  bam.useraccounts#23 refuses a completion without it.
    /// </summary>
    public string? CeremonyId { get; init; }

    /// <summary>Names the type only, so the ceremony id never lands in a log through string formatting.</summary>
    /// <returns>The type name.</returns>
    public override string ToString() => nameof(PasskeyRegistrationChallenge);
}

/// <summary>
/// What the backend returns when adding a passkey to the signed-in account begins.
/// </summary>
public sealed record PasskeyAdditionalRegistrationChallenge
{
    /// <summary>The creation options to hand to the authenticator.</summary>
    public required WebAuthnCreationOptions Options { get; init; }

    /// <summary>An opaque value the backend uses to find this registration at completion, or null when it issued none.</summary>
    public string? CeremonyId { get; init; }

    /// <summary>Names the type only, so the ceremony id never lands in a log through string formatting.</summary>
    /// <returns>The type name.</returns>
    public override string ToString() => nameof(PasskeyAdditionalRegistrationChallenge);
}

/// <summary>
/// What the backend returns when a sign-in begins.
/// </summary>
public sealed record PasskeyAuthenticationChallenge
{
    /// <summary>The request options to hand to the authenticator.</summary>
    public required WebAuthnRequestOptions Options { get; init; }

    /// <summary>An opaque value the backend uses to find its pending challenge at completion, when it issues one.</summary>
    public string? CeremonyId { get; init; }

    /// <summary>Names the type only, so the ceremony id never lands in a log through string formatting.</summary>
    public override string ToString() => nameof(PasskeyAuthenticationChallenge);
}

/// <summary>
/// Who the backend says is signed in after a verified ceremony.  The app takes identity from
/// here, never from what the user typed.
/// </summary>
public sealed record PasskeySignIn
{
    /// <summary>The signed-in account's identifier.</summary>
    public string Handle { get; init; } = string.Empty;

    /// <summary>
    /// The account's display name, when the backend returned one. <see cref="HttpPasskeyBackend"/> cleans it for display
    /// (control and format characters removed, whitespace collapsed); a custom <see cref="IPasskeyBackend"/> must clean it
    /// itself before an app shows it. The built-in screens don't show it.
    /// </summary>
    public string? DisplayName { get; init; }

    /// <summary>Where the backend suggests the app go next, when it returned a suggestion.  Server-supplied: an app must check it is a relative path or on the relying party's own origin before navigating to it.</summary>
    public string? NextUrl { get; init; }

    /// <summary>
    /// False when sign-up claimed the account but the backend couldn't write its profile (name and email).  The app
    /// should offer to save it (<see cref="IPasskeyClient.SaveProfileAsync"/>); the registration screen does.  True
    /// otherwise, and whenever the backend doesn't say.
    /// </summary>
    public bool ProfileCreated { get; init; } = true;

    /// <summary>
    /// A lost-device recovery of the account's key set that is waiting, or null.  The backend reports it on every
    /// sign-in so the person can cancel a recovery they didn't start; the sign-in screen shows it before handing over.
    /// </summary>
    public PasskeyPendingRecovery? PendingRecovery { get; init; }

    /// <summary>Not the field values: the handle and display name are personal data and must not reach a log through string interpolation.</summary>
    /// <returns>The type name.</returns>
    public override string ToString() => nameof(PasskeySignIn);
}

/// <summary>
/// One passkey registered to the signed-in account.  Every field except the id is optional:
/// what the backend did not report stays null, and the UI shows nothing in its place.
/// </summary>
public sealed record PasskeyCredential
{
    /// <summary>The credential id, as the backend identifies it.</summary>
    public string CredentialId { get; init; } = string.Empty;

    /// <summary>The name given to the passkey, if any.</summary>
    public string? Name { get; init; }

    /// <summary>When the passkey was registered, if the backend reported it.</summary>
    public DateTime? CreatedUtc { get; init; }

    /// <summary>When the passkey last signed in, if the backend reported it.</summary>
    public DateTime? LastUsedUtc { get; init; }

    /// <summary>A description of the device or provider, if the backend reported one.</summary>
    public string? Device { get; init; }

    /// <summary>
    /// Whether the passkey is synced to a credential provider, if the backend reported it.  The management screen states it
    /// as current, so a custom <see cref="IPasskeyBackend"/> that can't keep it current on each sign-in should leave it null.
    /// </summary>
    public bool? BackedUp { get; init; }

    /// <summary>Whether this session was opened with the passkey, if the backend reported it.  Removing it signs this session out.</summary>
    public bool? IsCurrent { get; init; }

    /// <summary>Whether the passkey is the account's registered key set (its first passkey), if the backend reported it.</summary>
    public bool? IsRegisteredKeySet { get; init; }

    /// <summary>
    /// Not the field values: the credential id addresses the key, as <see cref="WebAuthnCredentialDescriptor"/> keeps it out of
    /// logs, and the name and device can identify the person.
    /// </summary>
    /// <returns>The type name.</returns>
    public override string ToString() => nameof(PasskeyCredential);
}

/// <summary>
/// The signed-in account's passkeys, with the state of its key set: a lost-device recovery that is waiting, and whether
/// one can start.  A backend that can't recover key sets reports neither.
/// </summary>
public sealed record PasskeyList
{
    /// <summary>The registered passkeys, oldest first.</summary>
    public IReadOnlyList<PasskeyCredential> Passkeys { get; init; } = Array.Empty<PasskeyCredential>();

    /// <summary>The waiting recovery, or null.</summary>
    public PasskeyPendingRecovery? PendingRecovery { get; init; }

    /// <summary>Whether a recovery can start because no passkey holds the key set (its passkey was removed without moving it).</summary>
    public bool KeySetRecoverable { get; init; }

    /// <summary>
    /// Whether the person has a key set that no passkey holds and that recovery can't move: it isn't a removed passkey's
    /// recorded key (another device's key, or one support set up), or this host can't recover.  Information, not a fault: only
    /// someone who lost what holds the key needs support.  Omitted on the wire when false.  Never true together with
    /// <see cref="KeySetRecoverable"/>, and false while a recovery waits or when there's no key set.
    /// </summary>
    public bool KeySetUnrecoverable { get; init; }
}

/// <summary>What a sign-out, or the removal of a passkey, did to the session.</summary>
public sealed record PasskeySignOut
{
    /// <summary>Whether the session ended.  Removing a passkey ends the session only when the session was opened with it.</summary>
    public bool SignedOut { get; init; }

    /// <summary>
    /// Where the backend suggests the app go next, or null.  Only a path on the relying party's site is kept, as for
    /// <see cref="PasskeySignIn.NextUrl"/>.
    /// </summary>
    public string? NextUrl { get; init; }
}

/// <summary>The profile written for an account whose sign-up couldn't write one (<see cref="PasskeySignIn.ProfileCreated"/>).</summary>
public sealed record PasskeyProfile
{
    /// <summary>The name to show for the account.</summary>
    public string DisplayName { get; init; } = string.Empty;

    /// <summary>The email address, or null.</summary>
    public string? Email { get; init; }

    /// <summary>Not the field values: an email address must not reach a log through string interpolation.</summary>
    /// <returns>The type name.</returns>
    public override string ToString() => nameof(PasskeyProfile);
}

/// <summary>
/// A snapshot for deciding what to show a user.
/// </summary>
public sealed record PasskeyStatus
{
    /// <summary>What the device can do.</summary>
    public required PasskeyCapabilities Capabilities { get; init; }

    /// <summary>How many passkeys the signed-in account has, or null when the backend could not be asked (management disabled, not signed in, offline).</summary>
    public int? RegisteredPasskeyCount { get; init; }

    /// <summary>Whether the account is known to have at least one passkey.</summary>
    public bool HasRegisteredPasskeys => RegisteredPasskeyCount is > 0;
}
