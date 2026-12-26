namespace Bam.Maui.Accounts;

/// <summary>
/// Files only this app reads, kept by the platform in the app's own data folder and not encrypted by this seam. It holds
/// what is public but too big for <see cref="ISecureValueStore"/>: <see cref="ProfileVault"/> keeps each account's
/// signed chain here and only the chain's length and head hash in the secure store, so a chain file that's replaced or
/// rolled back is caught. Each chain file is named for the chain it holds, so a save writes a new file and the secure
/// record is the only commit point. <see cref="DirectoryAppFileStore"/> backs it on a device (over MAUI's
/// <c>FileSystem.AppDataDirectory</c>); <see cref="InMemoryAppFileStore"/> backs tests.
/// </summary>
public interface IAppFileStore
{
    /// <summary>The file's content, or null when there is no file.</summary>
    /// <param name="name">The file's name, as <see cref="AppFileName.IsValid"/> accepts.</param>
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

    /// <summary>The names of the files whose names start with <paramref name="prefix"/>.</summary>
    /// <param name="prefix">The start of the names; any text.</param>
    /// <returns>The names, in no particular order.</returns>
    Task<IReadOnlyList<string>> ListAsync(string prefix);
}

/// <summary>The file names an <see cref="IAppFileStore"/> accepts.</summary>
public static class AppFileName
{
    /// <summary>The longest name accepted.</summary>
    public const int MaxLength = 160;

    private static readonly HashSet<string> Reserved = new HashSet<string>(StringComparer.Ordinal)
    {
        "con", "prn", "aux", "nul", "com0", "com1", "com2", "com3", "com4", "com5", "com6", "com7", "com8", "com9",
        "lpt0", "lpt1", "lpt2", "lpt3", "lpt4", "lpt5", "lpt6", "lpt7", "lpt8", "lpt9"
    };

    /// <summary>
    /// Whether <paramref name="name"/> is a plain file name that means the same file on every platform: lowercase ASCII
    /// letters, digits, '.', '-' and '_'; not starting or ending with '.'; and not a Windows device name such as
    /// <c>nul</c> or <c>com1.txt</c>. So it can't leave the folder, hide, or meet another name on a case-insensitive
    /// file system.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <returns>Whether it's accepted.</returns>
    public static bool IsValid(string? name)
        => !string.IsNullOrEmpty(name) && name.Length <= MaxLength && name[0] != '.' && name[^1] != '.'
            && name.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '.' or '-' or '_')
            && !Reserved.Contains(name.Split('.')[0]);

    internal static string Checked(string name)
        => IsValid(name) ? name : throw new ArgumentException("The file name isn't a plain file name.", nameof(name));
}
