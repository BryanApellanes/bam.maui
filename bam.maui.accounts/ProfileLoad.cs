namespace Bam.Maui.Accounts;

/// <summary>What loading a saved profile found. Never thrown: match on the case.</summary>
public abstract record ProfileLoad
{
    private ProfileLoad()
    {
    }

    /// <summary>The profile, with a chain that verifies for its account and level.</summary>
    /// <param name="Profile">The profile.</param>
    public sealed record Found(AccountProfile Profile) : ProfileLoad;

    /// <summary>Nothing is saved for that account at this level.</summary>
    public sealed record NotFound : ProfileLoad;

    /// <summary>
    /// Something is saved but can't be trusted: it doesn't parse, its chain doesn't verify, or the chain is for another
    /// account or level. The record is left in place for the app to show or delete.
    /// </summary>
    /// <param name="Reason">Why, for logs; it names no stored value.</param>
    public sealed record Unreadable(string Reason) : ProfileLoad;
}
