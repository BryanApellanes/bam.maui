namespace Bam.Maui.Accounts;

/// <summary>How complete a <see cref="ProfileList"/> is.</summary>
public enum ProfileListState
{
    /// <summary>The level's index was read as saved.</summary>
    Listed,

    /// <summary>The index was missing or damaged and was rebuilt from the level's device keys and saved records.</summary>
    Rebuilt,

    /// <summary>The index was damaged and couldn't be rebuilt because the device key store failed; some accounts may be missing. Try again.</summary>
    Incomplete
}

/// <summary>The account ids saved at a vault's level.</summary>
/// <param name="AccountIds">The ids, in the order they were first saved (a rebuilt list is in key-store order).</param>
/// <param name="State">How complete the list is.</param>
public sealed record ProfileList(IReadOnlyList<string> AccountIds, ProfileListState State);
