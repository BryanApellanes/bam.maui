namespace Bam.Maui.Passkeys;

/// <summary>
/// The app's own check that an approval matches what the person previewed (bam.maui#155): a pairing approval only for a
/// <see cref="DeviceLinkPurpose.Pair"/> link, and an ordinary approval only for a <see cref="DeviceLinkPurpose.Passkey"/>
/// one.  The server checks the same both ways; checking here too stops before the passkey prompt.
/// <para>
/// The refusal is an exception, so whoever turns it into a <see cref="PasskeyError"/> takes the message from
/// <see cref="PasskeyMessages"/>: the text here is for logs only.
/// </para>
/// </summary>
internal static class DeviceLinkPurposeCheck
{
    /// <summary>The refusal for an approval that doesn't match its preview, or null when it matches.</summary>
    /// <param name="preview">What the person saw.</param>
    /// <param name="pairing">Whether the approval is for a pairing.</param>
    /// <returns>A <c>DeviceLinkPurposeMismatch</c> refusal, a refusal for a missing preview, or null.</returns>
    internal static PasskeyException? Refusal(DeviceLinkPreview? preview, bool pairing)
    {
        if (preview is null || string.IsNullOrWhiteSpace(preview.LinkId))
        {
            return new PasskeyException(PasskeyErrorCategory.InvalidOptions, "Approving needs the previewed request.");
        }
        bool isPair = preview.Purpose == DeviceLinkPurpose.Pair;
        if (isPair != pairing)
        {
            return new PasskeyException(PasskeyErrorCategory.InvalidOptions,
                pairing ? "The code is for an ordinary device link, not a pairing." : "The code is for a pairing, not an ordinary device link.",
                null, HttpPasskeyBackend.BackendCodes.DeviceLinkPurposeMismatch);
        }
        return null;
    }

    /// <summary>
    /// A refusal as an error with the default message for its category, for implementations that have no
    /// <see cref="PasskeyErrorNormalizer"/> of their own (the interface defaults).
    /// </summary>
    /// <param name="refusal">The refusal.</param>
    /// <returns>The error.</returns>
    internal static PasskeyError ToError(PasskeyException refusal)
    {
        return new PasskeyError(refusal.Category, new PasskeyMessages().For(refusal.Category), refusal.BackendCode);
    }
}
