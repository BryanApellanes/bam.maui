using Bam.Encryption.DeviceKeys;

namespace Bam.Maui.DeviceKeys;

/// <summary>
/// The name a device key has in the platform's key store: <c>bam.devicekey/{scope}/{alias}</c>.  Scope and alias are
/// <see cref="DeviceKeyId.IsValidName"/> names, which never contain <c>/</c>, so a name splits back into exactly one id,
/// and the stores list a scope by reading their own names back rather than keeping a second record.
/// </summary>
internal static class NativeKeyAlias
{
    /// <summary>What every name this library gives a key starts with; keys without it aren't ours and are never listed.</summary>
    internal const string Prefix = "bam.devicekey/";

    private const char Separator = '/';

    /// <summary>The platform name for an id.</summary>
    /// <param name="id">A valid id.</param>
    /// <returns>The name.</returns>
    /// <exception cref="ArgumentException">The id isn't valid.</exception>
    internal static string For(DeviceKeyId id)
    {
        ArgumentNullException.ThrowIfNull(id);
        if (!id.IsValid)
        {
            throw new ArgumentException("The key id is not valid.", nameof(id));
        }
        return Prefix + id.Scope + Separator + id.Alias;
    }

    /// <summary>The prefix every key name in <paramref name="scope"/> starts with.</summary>
    /// <param name="scope">A valid scope.</param>
    /// <returns>The prefix, ending in the separator, so one scope never matches another that starts with it.</returns>
    internal static string ScopePrefix(string scope)
    {
        if (!DeviceKeyId.IsValidName(scope))
        {
            throw new ArgumentException("The scope is not valid.", nameof(scope));
        }
        return Prefix + scope + Separator;
    }

    /// <summary>Reads an id back from a platform name.</summary>
    /// <param name="name">A name from the platform's key store.</param>
    /// <param name="id">The id, when the name is one of ours.</param>
    /// <returns>True when the name is exactly one this library would give.</returns>
    internal static bool TryParse(string? name, out DeviceKeyId? id)
    {
        id = null;
        if (name is null || !name.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }
        string[] parts = name.Substring(Prefix.Length).Split(Separator);
        if (parts.Length != 2)
        {
            return false;
        }
        DeviceKeyId parsed = new DeviceKeyId(parts[0], parts[1]);
        if (!parsed.IsValid)
        {
            return false;
        }
        id = parsed;
        return true;
    }
}
