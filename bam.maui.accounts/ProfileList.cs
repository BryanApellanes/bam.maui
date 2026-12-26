namespace Bam.Maui.Accounts;

/// <summary>How complete a <see cref="ProfileList"/> is.</summary>
public enum ProfileListState
{
    /// <summary>The level's index was read as saved.</summary>
    Listed,

    /// <summary>
    /// The index was missing or damaged and was rebuilt from its backup copy, the account ids still readable in damaged
    /// copies, and the level's device keys (an account created on this device has its genesis key's fingerprint as its
    /// id), keeping only ids that still have a saved record. Complete when the backup was readable; otherwise it can
    /// miss an account this device joined later whose id isn't readable in a damaged copy.
    /// </summary>
    Rebuilt,

    /// <summary>
    /// The index and its backup are both unusable and the device key store's listing failed, so accounts may be
    /// missing. The ids found in damaged copies are listed, nothing was rewritten, and a save throws rather than write a shorter index. Try again.
    /// </summary>
    Incomplete
}

/// <summary>The account ids saved at a vault's level.</summary>
/// <param name="AccountIds">The ids, in the order they were first saved (a rebuilt list: the backup's order, then ids found in damaged copies, then by device key).</param>
/// <param name="State">How complete the list is.</param>
public sealed record ProfileList(IReadOnlyList<string> AccountIds, ProfileListState State);
