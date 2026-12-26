using Bam.Encryption.DeviceKeys;
using Bam.Protocol.Accounts;

namespace Bam.Maui.Accounts;

/// <summary>
/// What creating a profile did. Never thrown: match on the case. When it isn't <see cref="Created"/>, the keys made for
/// it are deleted, best effort: a store that fails to delete one leaves it in the level's scope.
/// </summary>
public abstract record AccountCreation
{
    private AccountCreation()
    {
    }

    /// <summary>Whether the profile exists and its genesis entry is signed.</summary>
    public abstract bool IsCreated { get; }

    /// <summary>
    /// The genesis entry is signed and verified. Nothing has been pushed: save <see cref="Profile"/> first, then push
    /// <see cref="Genesis"/>'s envelope with <see cref="IAccountKeyService.PushAsync"/>, so an app closed mid-push still
    /// has the keys and chain of an account a target may already hold.
    /// </summary>
    /// <param name="Profile">The new profile.</param>
    /// <param name="Genesis">The appender's result for the genesis entry; <c>Genesis.Envelope</c> is what to push.</param>
    public sealed record Created(AccountProfile Profile, AccountKeyAppendResult.Appended Genesis) : AccountCreation
    {
        /// <inheritdoc />
        public override bool IsCreated => true;
    }

    /// <summary>This device can't hold an account's keys: no hardware-backed store, or no prompt on every signature.</summary>
    /// <param name="Reason">Why, for the screen.</param>
    public sealed record Unsupported(string Reason) : AccountCreation
    {
        /// <inheritdoc />
        public override bool IsCreated => false;
    }

    /// <summary>
    /// The device key store failed: the person cancelled, the OS dropped a key, and the like. A store's own error is
    /// passed through unchanged; a store that throws gives <c>Cancelled</c> when the token was cancelled, otherwise
    /// <c>PlatformFailure</c> naming the exception type only.
    /// </summary>
    /// <param name="Error">The store's error.</param>
    public sealed record DeviceKeyFailed(DeviceKeyError Error) : AccountCreation
    {
        /// <inheritdoc />
        public override bool IsCreated => false;
    }

    /// <summary>The genesis entry was refused by the chain's rules.</summary>
    /// <param name="Refusal">The appender's refusal.</param>
    public sealed record Refused(AccountKeyAppendResult.Refused Refusal) : AccountCreation
    {
        /// <inheritdoc />
        public override bool IsCreated => false;
    }
}
