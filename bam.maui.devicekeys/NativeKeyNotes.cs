using System.Security.Cryptography;
using System.Text;

namespace Bam.Maui.DeviceKeys;

/// <summary>
/// The native stores' small non-secret notes about their keys ("this store made it", "it went into StrongBox"), one empty
/// file per note under a root folder.  A file is named by the SHA-256 hex of its note key, so every valid key name fits
/// in a file name; nothing reads the names back.  Clearing a note that was never written, or one whose folder doesn't
/// exist yet, does nothing.  A write that fails throws, so a store never believes a note it doesn't have.
/// </summary>
internal sealed class NativeKeyNotes
{
    private readonly string _folder;

    /// <summary>Notes kept under <paramref name="root"/>, in a <c>bam.devicekeys</c> folder made on the first write.</summary>
    /// <param name="root">The root folder; on Android, <c>Context.NoBackupFilesDir</c>.</param>
    internal NativeKeyNotes(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _folder = Path.Combine(root, "bam.devicekeys");
    }

    /// <summary>Whether the note is there.</summary>
    /// <param name="key">The note key.</param>
    /// <returns>True when the note was written and not cleared.</returns>
    internal bool Has(string key)
    {
        return File.Exists(PathOf(key));
    }

    /// <summary>Writes or clears the note.</summary>
    /// <param name="key">The note key.</param>
    /// <param name="value">True to write it, false to clear it.</param>
    internal void Set(string key, bool value)
    {
        string path = PathOf(key);
        if (value)
        {
            Directory.CreateDirectory(_folder);
            File.WriteAllBytes(path, Array.Empty<byte>());
        }
        else if (Directory.Exists(_folder))
        {
            File.Delete(path);
        }
    }

    private string PathOf(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return Path.Combine(_folder, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))));
    }
}
