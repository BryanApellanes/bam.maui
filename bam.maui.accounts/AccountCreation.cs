using Bam.Encryption.DeviceKeys;
using Bam.Protocol.Accounts;

namespace Bam.Maui.Accounts;

/// <summary>
/// What creating a profile did. Never thrown: match on the case. When it isn't <see cref="Created"/>, no key made for
/// it is left in the store.
/// </summary>
public abstract record AccountCreation
{
    private AccountCreation()
    {
    }

    /// <summary>Whether the profile exists and its genesis entry is signed.</summary>
    public abstract bool IsCreated { get; }

    /// <summary>The genesis entry is signed and verified, and the pushes were attempted.</summary>
    /// <param name="Profile">The new profile.</param>
    /// <param name="Genesis">The appender's result for the genesis entry.</param>
    /// <param name="Pushes">One outcome per push target, in the targets' order.</param>
    public sealed record Created(AccountProfile Profile, AccountKeyAppendResult.Appended Genesis, IReadOnlyList<ChainPushOutcome> Pushes) : AccountCreation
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

    /// <summary>The device key store failed: the person cancelled, the OS dropped a key, and the like. Passed through unchanged.</summary>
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
