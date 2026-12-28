using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Bam.DependencyInjection;
using Bam.Encryption.DeviceKeys;
using Bam.Maui.Accounts;
using Bam.Maui.Tests.TestClasses;
using Bam.Protocol.Accounts;
using Bam.Test;

namespace Bam.Maui.Tests.Unit;

/// <summary>
/// The secure value store for command lines and servers (bam.maui#169): values sealed at rest in one folder, which keep a
/// profile across a restart, open only under their own key, and are never replaced by a half-written file.
/// </summary>
[UnitTestMenu("FileSecureValueStore Should", Selector = "fsvs")]
public class FileSecureValueStoreShould : UnitTestMenuContainer
{
    public FileSecureValueStoreShould(ServiceRegistry serviceRegistry) : base(serviceRegistry) { }

    [UnitTest]
    public void KeepAProfileAcrossARestart()
    {
        When.A<FileSecureValueStoreShould>("saves a profile through the vault, then reads it with a new store and vault over the same folder", () => this, _ =>
        {
            string folder = NewFolder();
            try
            {
                InMemoryAtRestKeySource keys = new InMemoryAtRestKeySource();
                FileSecureValueStore first = new FileSecureValueStore(folder, keys);
                bool created = first.CreateKeyIfMissing();
                bool createdAgain = first.CreateKeyIfMissing();
                using HardwareLikeStore deviceKeys = new HardwareLikeStore();
                AccountProfile profile = ((AccountCreation.Created)AccountKit.Service(deviceKeys, ProcessModes.Dev).CreateAsync(DeviceKind.Phone).GetAwaiter().GetResult()).Profile;
                InMemoryAppFileStore files = new InMemoryAppFileStore();
                Vault(first, files, deviceKeys).SaveAsync(profile).GetAwaiter().GetResult();
                ProfileLoad loaded = Vault(new FileSecureValueStore(folder, keys), files, deviceKeys).LoadAsync(profile.AccountId).GetAwaiter().GetResult();
                bool plaintextOnDisk = Directory.EnumerateFiles(folder).Any(file => Encoding.UTF8.GetString(File.ReadAllBytes(file)).Contains(profile.AccountId, StringComparison.Ordinal));
                return new RestartOutcome(created, createdAgain, loaded, profile.AccountId, plaintextOnDisk);
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        })
        .TheTest
        .ShouldPass<RestartOutcome>((because, outcome) =>
        {
            because.ItsTrue("the key is made once", outcome.Created && !outcome.CreatedAgain);
            because.ItsTrue("the profile loads after a restart: " + outcome.Loaded, outcome.Loaded is ProfileLoad.Found found && found.Profile.AccountId == outcome.AccountId);
            because.ItsTrue("and nothing on disk shows it in the clear", !outcome.PlaintextOnDisk);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void OpenOnlyUnderItsOwnKey()
    {
        When.A<FileSecureValueStoreShould>("removes a value, moves a sealed file to another key's name, and runs without its key", () => this, _ =>
        {
            string folder = NewFolder();
            try
            {
                InMemoryAtRestKeySource keys = new InMemoryAtRestKeySource();
                FileSecureValueStore store = new FileSecureValueStore(folder, keys);
                store.CreateKeyIfMissing();
                store.SetAsync("a", "first").GetAwaiter().GetResult();
                store.SetAsync("b", "second").GetAwaiter().GetResult();
                bool removed = store.RemoveAsync("a").GetAwaiter().GetResult();
                bool removedAgain = store.RemoveAsync("a").GetAwaiter().GetResult();
                string? afterRemove = store.GetAsync("a").GetAwaiter().GetResult();
                File.Copy(Path.Combine(folder, FileSecureValueStore.FileNameOf("b")), Path.Combine(folder, FileSecureValueStore.FileNameOf("c")));
                string movedOpened = Attempt(() => store.GetAsync("c").GetAwaiter().GetResult());
                string? stillThere = store.GetAsync("b").GetAwaiter().GetResult();
                FileSecureValueStore otherKey = new FileSecureValueStore(folder, keys, "another-key");
                otherKey.CreateKeyIfMissing();
                string otherKeyOpened = Attempt(() => otherKey.GetAsync("b").GetAwaiter().GetResult());
                FileSecureValueStore keyless = new FileSecureValueStore(folder, new InMemoryAtRestKeySource());
                string keylessSet = Attempt(() => { keyless.SetAsync("d", "x").GetAwaiter().GetResult(); return "set"; });
                string keylessGet = Attempt(() => keyless.GetAsync("b").GetAwaiter().GetResult());
                string badKey = Attempt(() => { store.SetAsync("bad\uD800key", "x").GetAwaiter().GetResult(); return "set"; });
                return new KeyOutcome(removed, removedAgain, afterRemove, movedOpened, stillThere, otherKeyOpened, keylessSet,
                    File.Exists(Path.Combine(folder, FileSecureValueStore.FileNameOf("d"))), keylessGet, badKey);
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        })
        .TheTest
        .ShouldPass<KeyOutcome>((because, outcome) =>
        {
            because.ItsTrue("a removed value is gone, and a second remove says so", outcome.Removed && !outcome.RemovedAgain && outcome.AfterRemove is null);
            because.ItsTrue("a sealed file moved to another key's name doesn't open: " + outcome.MovedOpened, outcome.MovedOpened.StartsWith("refused", StringComparison.Ordinal));
            because.ItsTrue("and the original still does", outcome.StillThere == "second");
            because.ItsTrue("a value doesn't open under another key: " + outcome.OtherKeyOpened, outcome.OtherKeyOpened.StartsWith("refused", StringComparison.Ordinal));
            because.ItsTrue("a store without its key refuses to write, and writes nothing: " + outcome.KeylessSet,
                outcome.KeylessSet.StartsWith("refused", StringComparison.Ordinal) && !outcome.KeylessFileWritten);
            because.ItsTrue("and refuses to read a value that is there, saying the key is missing: " + outcome.KeylessGet,
                outcome.KeylessGet.StartsWith("refused", StringComparison.Ordinal) && outcome.KeylessGet.Contains("is missing", StringComparison.Ordinal));
            because.ItsTrue("a key that isn't valid text is refused, so two keys never share a file: " + outcome.BadKey, outcome.BadKey.StartsWith("refused", StringComparison.Ordinal));
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void NeverReplaceAGoodFileWithAHalfWrittenOne()
    {
        When.A<FileSecureValueStoreShould>("stops a write before it replaces the file, and finds a stopped write's leftover", () => this, _ =>
        {
            string folder = NewFolder();
            try
            {
                InMemoryAtRestKeySource keys = new InMemoryAtRestKeySource();
                FileSecureValueStore store = new FileSecureValueStore(folder, keys);
                store.CreateKeyIfMissing();
                store.SetAsync("profile", "good").GetAwaiter().GetResult();
                store.BeforeReplace = _ => throw new IOException("stopped");
                string stopped = Attempt(() => { store.SetAsync("profile", "half").GetAwaiter().GetResult(); return "set"; });
                store.BeforeReplace = null;
                string? afterStop = store.GetAsync("profile").GetAwaiter().GetResult();
                int leftoversAfterStop = Directory.EnumerateFiles(folder, ".*").Count();
                string leftover = Path.Combine(folder, "." + FileSecureValueStore.FileNameOf("profile") + "." + Guid.NewGuid().ToString("N") + ".writing");
                File.WriteAllBytes(leftover, new byte[] { 1, 2, 3 });
                string? withLeftover = store.GetAsync("profile").GetAwaiter().GetResult();
                store.RemoveAsync("profile").GetAwaiter().GetResult();
                return new HalfOutcome(stopped, afterStop, leftoversAfterStop, withLeftover, File.Exists(leftover));
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        })
        .TheTest
        .ShouldPass<HalfOutcome>((because, outcome) =>
        {
            because.ItsTrue("a write stopped before the replace fails: " + outcome.Stopped, outcome.Stopped.StartsWith("refused", StringComparison.Ordinal));
            because.ItsTrue("and the good value is still there, with no temporary file left", outcome.AfterStop == "good" && outcome.LeftoversAfterStop == 0);
            because.ItsTrue("a stopped write's leftover doesn't change what is read", outcome.WithLeftover == "good");
            because.ItsTrue("and removing the value clears the leftover", !outcome.LeftoverAfterRemove);
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    [UnitTest]
    public void KeepItsFolderToItsOwner()
    {
        When.A<FileSecureValueStoreShould>("makes its folder, and makes it again after it was removed", () => this, _ =>
        {
            string folder = NewFolder();
            try
            {
                InMemoryAtRestKeySource keys = new InMemoryAtRestKeySource();
                FileSecureValueStore store = new FileSecureValueStore(folder, keys);
                store.CreateKeyIfMissing();
                store.SetAsync("a", "x").GetAwaiter().GetResult();
                string first = OwnerOnly(folder);
                Directory.Delete(folder, true);
                store.SetAsync("b", "y").GetAwaiter().GetResult();
                return new FolderOutcome(first, OwnerOnly(Path.Combine(folder, FileSecureValueStore.FileNameOf("b"))), OwnerOnly(folder));
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        })
        .TheTest
        .ShouldPass<FolderOutcome>((because, outcome) =>
        {
            because.ItsTrue("the folder is its owner's only: " + outcome.Folder, outcome.Folder == "owner only");
            because.ItsTrue("and so is a file in it: " + outcome.File, outcome.File == "owner only");
            because.ItsTrue("a folder removed between writes comes back owner only: " + outcome.Remade, outcome.Remade == "owner only");
        })
        .SoBeHappy()
        .UnlessItFailed();
    }

    private static string NewFolder() => Path.Combine(Path.GetTempPath(), "bam-maui-secure-" + Guid.NewGuid().ToString("N"));

    private static ProfileVault Vault(ISecureValueStore store, InMemoryAppFileStore files, HardwareLikeStore keys)
        => new ProfileVault(store, files, keys, AccountKit.Verifier(ProcessModes.Dev), new AccountKeyServiceOptions { Level = ProcessModes.Dev });

    private static string Attempt(Func<string?> action)
    {
        try
        {
            return "opened: " + action();
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or ArgumentException)
        {
            return "refused: " + ex.GetType().Name + ": " + ex.Message;
        }
    }

    // Who can reach the path: only its owner, or what else.
    private static string OwnerOnly(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            using WindowsIdentity me = WindowsIdentity.GetCurrent();
            FileSystemSecurity security = Directory.Exists(path) ? new DirectoryInfo(path).GetAccessControl() : new FileInfo(path).GetAccessControl();
            List<string> others = security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
                .Where(rule => rule.AccessControlType == AccessControlType.Allow && !rule.IdentityReference.Equals(me.User))
                .Select(rule => rule.IdentityReference.Value).ToList();
            return others.Count == 0 ? "owner only" : "also " + string.Join(",", others);
        }
        UnixFileMode mode = File.GetUnixFileMode(path);
        UnixFileMode groupOrOther = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;
        bool fileUnderOwnerOnlyFolder = File.Exists(path) && (File.GetUnixFileMode(Path.GetDirectoryName(path)!) & groupOrOther) == 0;
        return (mode & groupOrOther) == 0 || fileUnderOwnerOnlyFolder ? "owner only" : "mode " + mode;
    }

    private sealed record RestartOutcome(bool Created, bool CreatedAgain, ProfileLoad Loaded, string AccountId, bool PlaintextOnDisk);

    private sealed record KeyOutcome(bool Removed, bool RemovedAgain, string? AfterRemove, string MovedOpened, string? StillThere, string OtherKeyOpened, string KeylessSet,
        bool KeylessFileWritten, string KeylessGet, string BadKey);

    private sealed record HalfOutcome(string Stopped, string? AfterStop, int LeftoversAfterStop, string? WithLeftover, bool LeftoverAfterRemove);

    private sealed record FolderOutcome(string Folder, string File, string Remade);
}
