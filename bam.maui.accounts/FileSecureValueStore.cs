using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Bam.Encryption;

namespace Bam.Maui.Accounts;

/// <summary>
/// An <see cref="ISecureValueStore"/> for a machine with no phone keystore: a command line or a server (bam.maui#169).
/// Each value is sealed with <see cref="AtRestValue"/> under a key from the host's <see cref="IAtRestKeySource"/> and
/// written as one file through a <see cref="DirectoryAppFileStore"/>, so a write replaces the file whole or not at all.
/// </summary>
/// <remarks>
/// <para>A file is named by a hash of its key, so keys never become paths. The key is also the sealed value's associated
/// data, so a file copied or renamed to another key's name doesn't open.</para>
/// <para>The folder is made readable by its owner only: mode 0700 on Linux and macOS, and on Windows an access list that
/// grants the current user alone, with inherited entries removed.</para>
/// <para>The key is never created here (bam.encryption#30): call <see cref="CreateKeyIfMissing"/> once when the host sets
/// up, and a lost key then shows as an error on every read and write instead of a silently empty store.</para>
/// <para>Limits: use one instance per folder, in one process; files are locked per process, not across processes. Give
/// each store its own key name. A sealed file is bound to its key, not to a version, so an older copy of a value, or a
/// removed one, opens again if someone with write access to the folder puts it back; the folder being owner only is what
/// stands against that.</para>
/// </remarks>
public sealed class FileSecureValueStore : ISecureValueStore
{
    /// <summary>The at-rest key name used when none is given.</summary>
    public const string DefaultKeyName = "bam.maui.secure-values";

    private const string FileSuffix = ".value";
    private const string AssociatedDataPrefix = "bam.maui.secure-value.v1:";

    // Throws on text that isn't valid UTF-16 (an unpaired surrogate), so two different keys never share a file.
    private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly string _directory;
    private readonly DirectoryAppFileStore _files;
    private readonly IAtRestKeySource _keys;
    private readonly string _keyName;
    private readonly object _folderLock = new object();

    /// <summary>Creates the store; the folder is made, owner only, when it's first used.</summary>
    /// <param name="directory">The folder, as a full path; one the host keeps for this store alone.</param>
    /// <param name="keys">Where the sealing key comes from.</param>
    /// <param name="keyName">The key's name in <paramref name="keys"/>.</param>
    public FileSecureValueStore(string directory, IAtRestKeySource keys, string keyName = DefaultKeyName)
    {
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentException.ThrowIfNullOrWhiteSpace(keyName);
        _files = new DirectoryAppFileStore(directory);
        _directory = Path.GetFullPath(directory);
        _keys = keys;
        _keyName = keyName;
    }

    // For tests: runs after a sealed value is written to its temporary file and before it replaces the stored file.
    internal Action<string>? BeforeReplace
    {
        get => _files.BeforeReplace;
        set => _files.BeforeReplace = value;
    }

    /// <summary>Creates the sealing key when the key source has none, as the host's setup step.</summary>
    /// <returns>True when a key was created; false when one was already there.</returns>
    public bool CreateKeyIfMissing() => _keys.CreateKey(_keyName);

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">The sealing key is missing, or the file doesn't open with it.</exception>
    public async Task<string?> GetAsync(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        EnsureFolder();
        using AeadKey aead = Key();
        byte[]? sealedValue = await _files.ReadAsync(FileNameOf(key)).ConfigureAwait(false);
        if (sealedValue is null)
        {
            return null;
        }
        AtRestOpenResult opened = AtRestValue.Open(aead, sealedValue, AssociatedData(key));
        if (!opened.Succeeded || opened.Plaintext is null)
        {
            // Never null here: a value that is there but won't open isn't "no value", and a caller must not overwrite it.
            throw new InvalidOperationException("A stored value didn't open (" + opened.Status + ").");
        }
        return Encoding.UTF8.GetString(opened.Plaintext);
    }

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">The sealing key is missing.</exception>
    public async Task SetAsync(string key, string value)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);
        EnsureFolder();
        byte[] sealedValue;
        using (AeadKey aead = Key())
        {
            sealedValue = AtRestValue.Seal(aead, StrictUtf8.GetBytes(value), AssociatedData(key));
        }
        await _files.WriteAsync(FileNameOf(key), sealedValue).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<bool> RemoveAsync(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        EnsureFolder();
        return _files.DeleteAsync(FileNameOf(key));
    }

    /// <summary>The file a key is stored in: a hash, so any key is a plain, fixed-length name.</summary>
    /// <param name="key">The key.</param>
    /// <returns>The file name.</returns>
    internal static string FileNameOf(string key) => Convert.ToHexStringLower(SHA256.HashData(KeyBytes(key))) + FileSuffix;

    private static byte[] AssociatedData(string key) => StrictUtf8.GetBytes(AssociatedDataPrefix + key);

    private static byte[] KeyBytes(string key)
    {
        try
        {
            return StrictUtf8.GetBytes(key);
        }
        catch (EncoderFallbackException ex)
        {
            throw new ArgumentException("The key isn't valid text.", nameof(key), ex);
        }
    }

    private AeadKey Key() => _keys.GetKey(_keyName)
        ?? throw new InvalidOperationException("The secure value store's key \"" + _keyName + "\" is missing. Create it once when the host is set up.");

    // Makes the folder owner only before any file goes in it, every time it's missing (it may have been removed since), and
    // narrows an existing one on first use. Reads the protection back, so a folder that can't be restricted is an error.
    private bool _folderChecked;

    private void EnsureFolder()
    {
        lock (_folderLock)
        {
            if (_folderChecked && Directory.Exists(_directory))
            {
                return;
            }
            if (OperatingSystem.IsWindows())
            {
                DirectoryInfo folder = new DirectoryInfo(_directory);
                if (!folder.Exists)
                {
                    // Created with its access list in one call, so it's never open to others, even briefly.
                    folder.Create(OwnerOnlySecurity());
                }
                else
                {
                    folder.SetAccessControl(OwnerOnlySecurity());
                }
                if (!IsOwnerOnly(new DirectoryInfo(_directory)))
                {
                    throw new InvalidOperationException("The secure value folder couldn't be made readable by its owner only.");
                }
            }
            else
            {
                const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
                Directory.CreateDirectory(_directory, OwnerOnly);
                File.SetUnixFileMode(_directory, OwnerOnly);
                if (File.GetUnixFileMode(_directory) != OwnerOnly)
                {
                    throw new InvalidOperationException("The secure value folder couldn't be made readable by its owner only.");
                }
            }
            _folderChecked = true;
        }
    }

    [SupportedOSPlatform("windows")]
    private static DirectorySecurity OwnerOnlySecurity()
    {
        SecurityIdentifier owner = CurrentUser();
        DirectorySecurity security = new DirectorySecurity();
        security.SetOwner(owner);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(owner, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        return security;
    }

    [SupportedOSPlatform("windows")]
    private static bool IsOwnerOnly(DirectoryInfo folder)
    {
        SecurityIdentifier owner = CurrentUser();
        DirectorySecurity security = folder.GetAccessControl();
        return security.AreAccessRulesProtected && security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
            .All(rule => rule.AccessControlType == AccessControlType.Deny || rule.IdentityReference.Equals(owner));
    }

    [SupportedOSPlatform("windows")]
    private static SecurityIdentifier CurrentUser()
    {
        using WindowsIdentity me = WindowsIdentity.GetCurrent();
        return me.User ?? throw new InvalidOperationException("The current Windows user has no security id.");
    }
}
