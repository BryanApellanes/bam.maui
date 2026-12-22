using Bam.Encryption.DeviceKeys;

namespace Bam.Maui.DeviceKeys;

/// <summary>
/// The few calls a native key store makes into the platform (the Android Keystore, the Apple Secure Enclave).
/// <see cref="NativeDeviceKeyStore"/> holds every rule (checks, aliases, protection fallback, the DER check, error
/// categories), so this stays a thin adapter that tests replace with a fake, as <c>WindowsPasskeyAuthenticator</c>'s
/// platform calls are.  Each call reports a known failure by throwing <see cref="NativeKeyException"/>.
/// </summary>
internal interface INativeKeyPlatform
{
    /// <summary>What the device's key hardware can do.</summary>
    NativeKeyPlatformCapabilities Probe();

    /// <summary>
    /// Makes a P-256 key under <paramref name="name"/> that never leaves the hardware.  <paramref name="strongBox"/>
    /// asks for a separate secure element (Android StrongBox); a platform without one throws
    /// <see cref="NativeKeyFailure.NotAvailable"/>.
    /// </summary>
    /// <param name="name">The platform key name (<see cref="NativeKeyAlias.For"/>).</param>
    /// <param name="policy">Who must be present to use the key.</param>
    /// <param name="strongBox">Whether to ask for StrongBox.</param>
    /// <param name="attestationChallenge">The challenge to attest the key over, or null for none.</param>
    /// <param name="createdUtc">When the key is made, to record with it.</param>
    /// <returns>The new key's public half and what the platform reports about it.</returns>
    NativeKeyMaterial Generate(string name, NativeAccessPolicy policy, bool strongBox, byte[]? attestationChallenge, DateTimeOffset createdUtc);

    /// <summary>The key under <paramref name="name"/>, or null when there is none.</summary>
    NativeKeyMaterial? Find(string name);

    /// <summary>Every key name this app holds that starts with <paramref name="prefix"/>.</summary>
    IReadOnlyList<string> Names(string prefix);

    /// <summary>Signs SHA-256 of <paramref name="data"/>, asking the person when the key needs them.</summary>
    /// <param name="name">The platform key name.</param>
    /// <param name="data">What to sign.</param>
    /// <param name="promptReason">The text the system prompt shows, or null for the app's default.</param>
    /// <param name="cancellationToken">Cancels a prompt that is up.</param>
    /// <returns>The DER ECDSA signature.</returns>
    Task<byte[]> SignAsync(string name, byte[] data, string? promptReason, CancellationToken cancellationToken);

    /// <summary>Removes the key under <paramref name="name"/>; true when there was one.</summary>
    bool Delete(string name);

    /// <summary>
    /// Notes that this store made a key under <paramref name="name"/>.  The note holds nothing secret, and it must
    /// outlive the key when the OS removes it (a lock screen turned off deletes Apple's passcode-bound items and
    /// Android 14's auth-bound keys), so a key that is gone while its note stays is reported as invalidated rather than
    /// never made.
    /// </summary>
    void Remember(string name);

    /// <summary>Whether this store made a key under <paramref name="name"/> that <see cref="Forget"/> hasn't cleared.</summary>
    bool Remembers(string name);

    /// <summary>Clears the note for <paramref name="name"/>; done on delete.</summary>
    void Forget(string name);
}

/// <summary>What a device's key hardware can do.</summary>
/// <param name="HasHardware">Whether keys live in hardware at all (TEE or Secure Enclave).</param>
/// <param name="HasStrongBox">Whether a separate secure element is there too (Android StrongBox).</param>
/// <param name="SupportsAttestation">Whether the platform attests the keys it makes.</param>
/// <param name="SupportedAccess">The access policies the platform can enforce.</param>
/// <param name="Reason">Why keys aren't supported, when they aren't.</param>
internal sealed record NativeKeyPlatformCapabilities(bool HasHardware, bool HasStrongBox, bool SupportsAttestation, IReadOnlyList<DeviceKeyAccess> SupportedAccess, string? Reason = null);

/// <summary>How the platform gives a public key.</summary>
internal enum NativePublicKeyFormat
{
    /// <summary>A DER SubjectPublicKeyInfo (Android).</summary>
    Spki = 1,

    /// <summary>The 65-byte X9.63 uncompressed point (Apple's SecKeyCopyExternalRepresentation).</summary>
    UncompressedPoint = 2
}

/// <summary>A key's public half and what the platform records about it.</summary>
/// <param name="PublicKey">The public key, in <paramref name="Format"/>.</param>
/// <param name="Format">How <paramref name="PublicKey"/> is encoded.</param>
/// <param name="Protection">Where the key lives, as the platform reports it.</param>
/// <param name="Access">The access policy recorded with the key.</param>
/// <param name="CreatedUtc">When the key was made.</param>
/// <param name="AttestationCertificates">The attestation chain, leaf first, or null when there is none.</param>
internal sealed record NativeKeyMaterial(byte[] PublicKey, NativePublicKeyFormat Format, DeviceKeyProtection Protection, DeviceKeyAccess Access, DateTimeOffset CreatedUtc, IReadOnlyList<byte[]>? AttestationCertificates = null);

/// <summary>A known platform failure, with what it means for the caller.</summary>
internal sealed class NativeKeyException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="failure">What went wrong.</param>
    /// <param name="message">A diagnostic message; never shown to the person.</param>
    /// <param name="innerException">The platform's own exception, or null.</param>
    public NativeKeyException(NativeKeyFailure failure, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Failure = failure;
    }

    /// <summary>What went wrong.</summary>
    public NativeKeyFailure Failure { get; }
}
