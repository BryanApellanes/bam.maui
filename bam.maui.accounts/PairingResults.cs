using Bam.Encryption.DeviceKeys;
using Bam.Protocol.Accounts;

namespace Bam.Maui.Accounts;

/// <summary>What a new device gets from <see cref="DevicePairing.JoinAsync"/>.</summary>
public abstract record JoinStart
{
    private JoinStart()
    {
    }

    /// <summary>Keys made and the request signed: send <see cref="Request"/> to the existing device and keep <see cref="Pending"/>.</summary>
    /// <param name="Request">The join request to send.</param>
    /// <param name="Pending">What to keep until the chain lists this device.</param>
    public sealed record Started(JoinRequest Request, PendingJoin Pending) : JoinStart;

    /// <summary>The invite can't be answered: expired, or for another level. Nothing was made.</summary>
    /// <param name="Reason">Why, to show.</param>
    public sealed record InviteRejected(string Reason) : JoinStart;

    /// <summary>This device can't hold an account's keys. Nothing was made.</summary>
    /// <param name="Reason">Why, to show.</param>
    public sealed record Unsupported(string Reason) : JoinStart;

    /// <summary>Making or using a key failed, or the owner cancelled the prompt. Any key made was deleted.</summary>
    /// <param name="Error">The store's error.</param>
    public sealed record DeviceKeyFailed(DeviceKeyError Error) : JoinStart;
}

/// <summary>What the existing device gets from <see cref="DevicePairing.AddDeviceAsync"/>.</summary>
public abstract record DeviceAddition
{
    private DeviceAddition()
    {
    }

    /// <summary>The new device is on the chain. Save <see cref="Profile"/>, push the new head, and send the chain to the new device.</summary>
    /// <param name="Profile">This device's profile with the new chain.</param>
    /// <param name="Appended">The add-device entry, envelope and new chain.</param>
    public sealed record Added(AccountProfile Profile, AccountKeyAppendResult.Appended Appended) : DeviceAddition;

    /// <summary>The join request doesn't answer this invite, or its signature or keys don't check out. Nothing was signed.</summary>
    /// <param name="Reason">Why, to show or log; it repeats nothing from the request.</param>
    public sealed record Rejected(string Reason) : DeviceAddition;

    /// <summary>The chain refused the entry.</summary>
    /// <param name="Refusal">The appender's refusal.</param>
    public sealed record Refused(AccountKeyAppendResult.Refused Refusal) : DeviceAddition;

    /// <summary>Signing failed, or the owner cancelled the prompt.</summary>
    /// <param name="Error">The store's error.</param>
    public sealed record DeviceKeyFailed(DeviceKeyError Error) : DeviceAddition;
}

/// <summary>What a new device gets from <see cref="DevicePairing.CompleteJoinAsync"/>.</summary>
public abstract record JoinCompletion
{
    private JoinCompletion()
    {
    }

    /// <summary>The chain lists this device. Save <see cref="Profile"/>.</summary>
    /// <param name="Profile">This device's new profile.</param>
    public sealed record Joined(AccountProfile Profile) : JoinCompletion;

    /// <summary>The chain is good but doesn't list this device yet; try again with a newer head.</summary>
    public sealed record NotYet : JoinCompletion;

    /// <summary>The chain doesn't verify, or is another account's or level's.</summary>
    /// <param name="Reason">Why, to show or log.</param>
    public sealed record Rejected(string Reason) : JoinCompletion;
}
