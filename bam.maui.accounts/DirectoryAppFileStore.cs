using System.Collections.Concurrent;

namespace Bam.Maui.Accounts;

/// <summary>
/// An <see cref="IAppFileStore"/> over one folder: on a device, a folder inside MAUI's <c>FileSystem.AppDataDirectory</c>,
/// which only the app can read. A write goes to a temporary file in the same folder that then replaces the file, so a
/// stop partway leaves the old content whole; a delete also removes temporary files a stopped write left for that name.
/// Reads, writes and deletes of one file are serialized within the process, so a read never meets a replace or a delete
/// (Windows refuses those on an open file). Plain names only (<see cref="AppFileName"/>), so nothing reaches outside the
/// folder.
/// </summary>
public sealed class DirectoryAppFileStore : IAppFileStore
{
    private const string TemporarySuffix = ".writing";

    private static readonly ConcurrentDictionary<string, SemaphoreSlim> FileLocks = new ConcurrentDictionary<string, SemaphoreSlim>(StringComparer.OrdinalIgnoreCase);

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

    // For tests: runs after the temporary file is complete and before it replaces the file.
    internal Action<string>? BeforeReplace { get; set; }

    /// <inheritdoc />
    public async Task<byte[]?> ReadAsync(string name)
    {
        string path = PathOf(name);
        SemaphoreSlim gate = LockOf(path);
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            // Shared for reading, writing and deleting, so another process's replace isn't refused while this reads.
            await using FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, useAsync: true);
            using MemoryStream copy = new MemoryStream();
            await stream.CopyToAsync(copy).ConfigureAwait(false);
            return copy.ToArray();
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task WriteAsync(string name, byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        string path = PathOf(name);
        SemaphoreSlim gate = LockOf(path);
        await gate.WaitAsync().ConfigureAwait(false);
        // A name of its own per write, so two processes never share a temporary file.
        string temporary = path + "." + Guid.NewGuid().ToString("N") + TemporarySuffix;
        try
        {
            Directory.CreateDirectory(_directory);
            await using (FileStream stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                await stream.WriteAsync(content).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
            }
            BeforeReplace?.Invoke(path);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
            finally
            {
                gate.Release();
            }
        }
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(string name)
    {
        string path = PathOf(name);
        SemaphoreSlim gate = LockOf(path);
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Directory.Exists(_directory))
            {
                foreach (string leftover in Directory.EnumerateFiles(_directory, Path.GetFileName(path) + ".*" + TemporarySuffix))
                {
                    File.Delete(leftover);
                }
            }
            if (!File.Exists(path))
            {
                return false;
            }
            File.Delete(path);
            return true;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> ListAsync(string prefix)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        if (!Directory.Exists(_directory))
        {
            return Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        }
        List<string> names = Directory.EnumerateFiles(_directory)
            .Select(Path.GetFileName)
            .OfType<string>()
            .Where(file => file.StartsWith(prefix, StringComparison.Ordinal) && AppFileName.IsValid(file) && !file.EndsWith(TemporarySuffix, StringComparison.Ordinal))
            .ToList();
        return Task.FromResult<IReadOnlyList<string>>(names);
    }

    private string PathOf(string name) => Path.Combine(_directory, AppFileName.Checked(name));

    private static SemaphoreSlim LockOf(string path) => FileLocks.GetOrAdd(path, _ => new SemaphoreSlim(1, 1));
}
