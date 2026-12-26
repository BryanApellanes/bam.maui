namespace Bam.Maui.Accounts;

/// <summary>
/// Files only this app reads, kept by the platform in the app's own data folder and not encrypted by this seam. It holds
/// what is public but too big for <see cref="ISecureValueStore"/>: <see cref="ProfileVault"/> keeps each account's
/// signed chain here and only the chain's length and head hash in the secure store, so a chain file that's replaced or
/// rolled back is caught. <see cref="DirectoryAppFileStore"/> backs it on a device (over MAUI's
/// <c>FileSystem.AppDataDirectory</c>); <see cref="InMemoryAppFileStore"/> backs tests.
/// </summary>
public interface IAppFileStore
{
    /// <summary>The file's content, or null when there is no file.</summary>
    /// <param name="name">The file's name: ASCII letters, digits, '.', '-' and '_', at most 160 characters, not starting with '.'.</param>
    /// <returns>The content, or null.</returns>
    Task<byte[]?> ReadAsync(string name);

    /// <summary>Replaces the file's content in one step: a reader sees the old content or the new, never part of either.</summary>
    /// <param name="name">The file's name, as for <see cref="ReadAsync"/>.</param>
    /// <param name="content">The content.</param>
    /// <returns>A task that completes when the content is stored.</returns>
    Task WriteAsync(string name, byte[] content);

    /// <summary>Removes the file.</summary>
    /// <param name="name">The file's name, as for <see cref="ReadAsync"/>.</param>
    /// <returns>Whether there was a file to remove.</returns>
    Task<bool> DeleteAsync(string name);
}

/// <summary>The file names an <see cref="IAppFileStore"/> accepts.</summary>
public static class AppFileName
{
    /// <summary>The longest name accepted.</summary>
    public const int MaxLength = 160;

    /// <summary>Whether <paramref name="name"/> is a plain file name: ASCII letters, digits, '.', '-' and '_', not starting with '.', so it can't leave the folder or hide.</summary>
    /// <param name="name">The name.</param>
    /// <returns>Whether it's accepted.</returns>
    public static bool IsValid(string? name)
        => !string.IsNullOrEmpty(name) && name.Length <= MaxLength && name[0] != '.'
            && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');

    internal static string Checked(string name)
        => IsValid(name) ? name : throw new ArgumentException("The file name isn't a plain file name.", nameof(name));
}
