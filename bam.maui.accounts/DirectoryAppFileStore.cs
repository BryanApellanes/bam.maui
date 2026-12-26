namespace Bam.Maui.Accounts;

/// <summary>
/// An <see cref="IAppFileStore"/> over one folder: on a device, a folder inside MAUI's <c>FileSystem.AppDataDirectory</c>,
/// which only the app can read. A write goes to a temporary file in the same folder that then replaces the file, so a
/// stop partway leaves the old content whole. Plain names only (<see cref="AppFileName"/>), so nothing reaches outside
/// the folder.
/// </summary>
public sealed class DirectoryAppFileStore : IAppFileStore
{
    private const string TemporarySuffix = ".writing";

    private readonly string _directory;

    /// <summary>Creates the store; the folder is made when it's first written.</summary>
    /// <param name="directory">The folder, as a full path.</param>
    public DirectoryAppFileStore(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory))
        {
            throw new ArgumentException("The folder must be a full path.", nameof(directory));
        }
        _directory = Path.GetFullPath(directory);
    }

    /// <inheritdoc />
    public async Task<byte[]?> ReadAsync(string name)
    {
        string path = PathOf(name);
        try
        {
            return await File.ReadAllBytesAsync(path).ConfigureAwait(false);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public async Task WriteAsync(string name, byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        string path = PathOf(name);
        Directory.CreateDirectory(_directory);
        // A name of its own per write, so two writers never share a temporary file.
        string temporary = path + "." + Guid.NewGuid().ToString("N") + TemporarySuffix;
        try
        {
            await using (FileStream stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                await stream.WriteAsync(content).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    /// <inheritdoc />
    public Task<bool> DeleteAsync(string name)
    {
        string path = PathOf(name);
        if (!File.Exists(path))
        {
            return Task.FromResult(false);
        }
        File.Delete(path);
        return Task.FromResult(true);
    }

    private string PathOf(string name) => Path.Combine(_directory, AppFileName.Checked(name));
}
