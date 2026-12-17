using System.Security.AccessControl;
using System.Security.Principal;

namespace RigDiff.Core;

/// <summary>
/// Protects Diff's data folder (C:\ProgramData\RigDiff). Windows lets every program create files there by default, and
/// Diff's service runs with full rights, so another program could have planted files or links for it to use. After
/// this, only Windows and administrators can change the folder; people on the PC can read it (the app shows it).
/// The exceptions are two small files the app writes for the person: the gaming score's choices and a Speed up request. Found in the
/// privacy and security check of Dec 15, 2026.
/// </summary>
public static class SecureFolder
{
    private static readonly SecurityIdentifier System = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Admins = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier Users = new(WellKnownSidType.BuiltinUsersSid, null);

    public static string DataFolder => Path.GetDirectoryName(Database.DefaultPath)!;

    /// <summary>The most a file anyone on the PC may write here can hold (the two above). Far more than they need.</summary>
    public const int MostBytes = 64 * 1024;

    /// <summary>
    /// Reads one of the two files people on the PC may write, which the service (full rights) also reads. A bigger
    /// file than these ever need is refused (IOException), so nobody can slow the service down with a huge one.
    /// Found in the security check of Dec 17, 2026.
    /// </summary>
    public static string ReadSmall(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > MostBytes) throw new IOException($"{Path.GetFileName(path)} is larger than {MostBytes / 1024} KB; ignored.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>Locks the folder and everything in it (needs administrator rights). Says what it corrected, for the log.</summary>
    /// <param name="owner">For tests only: who owns the files afterwards (normally Administrators).</param>
    public static IReadOnlyList<string> Lock(string? folder = null, SecurityIdentifier? owner = null)
    {
        var said = new List<string>();
        owner ??= Admins;
        var dir = new DirectoryInfo(folder ?? DataFolder);
        // A link instead of a folder would send the service's files somewhere else: remove the link (not what it points to).
        if (dir.Exists && IsLink(dir))
        {
            dir.Delete();
            said.Add("The data folder was a link to another place; the link was removed.");
        }
        Directory.CreateDirectory(dir.FullName);
        dir.Refresh();

        // Once before and once after protecting it, so nothing slips in between.
        string[] writable = [Path.Combine(dir.FullName, Path.GetFileName(GamingChoices.FilePath)),
                             Path.Combine(dir.FullName, Path.GetFileName(SpeedUp.RequestFile))];
        LockContents(dir, owner, writable, said);

        var now = dir.GetAccessControl();
        if (!now.AreAccessRulesProtected || !Trusted(now.GetOwner(typeof(SecurityIdentifier)), owner))
        {
            var rules = new DirectorySecurity();
            rules.SetOwner(owner);
            rules.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            const InheritanceFlags all = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            rules.AddAccessRule(new(System, FileSystemRights.FullControl, all, PropagationFlags.None, AccessControlType.Allow));
            rules.AddAccessRule(new(Admins, FileSystemRights.FullControl, all, PropagationFlags.None, AccessControlType.Allow));
            rules.AddAccessRule(new(Users, FileSystemRights.ReadAndExecute, all, PropagationFlags.None, AccessControlType.Allow));
            dir.SetAccessControl(rules);
            said.Add("Protected the data folder: only Windows and administrators can change it.");
        }

        LockContents(dir, owner, writable, said);

        // The app runs without administrator rights and saves the per-game choices and a Speed up request:
        // it may write these files, not delete them.
        foreach (string path in writable)
        {
            if (!File.Exists(path)) File.WriteAllText(path, "{}");
            var file = new FileInfo(path);
            var sec = file.GetAccessControl();
            var write = new FileSystemAccessRule(Users, FileSystemRights.Read | FileSystemRights.Write, AccessControlType.Allow);
            if (!Explicit(sec).Any(r => r.IdentityReference == Users && r.FileSystemRights.HasFlag(FileSystemRights.Write)))
            {
                sec.AddAccessRule(write);
                file.SetAccessControl(sec);
            }
        }
        return said;
    }

    private static void LockContents(DirectoryInfo dir, SecurityIdentifier owner, string[] writable, List<string> said)
    {
        foreach (var entry in dir.EnumerateFileSystemInfos().ToList())
        {
            if (IsLink(entry))
            {
                entry.Delete(); // the link only, never what it points to
                said.Add("Removed a link from the data folder.");
                continue;
            }
            if (entry is DirectoryInfo sub)
            {
                var sec = sub.GetAccessControl();
                if (Reset(sec, owner, keepChoicesRule: false)) sub.SetAccessControl(sec);
                LockContents(sub, owner, writable, said);
            }
            else if (entry is FileInfo file)
            {
                var sec = file.GetAccessControl();
                if (Reset(sec, owner, keepChoicesRule: writable.Contains(file.FullName, StringComparer.OrdinalIgnoreCase))) file.SetAccessControl(sec);
            }
        }
    }

    /// <summary>Back to just the folder's own rules, owned by administrators. True if anything had to change.</summary>
    private static bool Reset(FileSystemSecurity sec, SecurityIdentifier owner, bool keepChoicesRule)
    {
        bool changed = false;
        if (!Trusted(sec.GetOwner(typeof(SecurityIdentifier)), owner)) { sec.SetOwner(owner); changed = true; }
        if (sec.AreAccessRulesProtected) { sec.SetAccessRuleProtection(false, false); changed = true; }
        foreach (var rule in Explicit(sec))
        {
            if (keepChoicesRule && rule.IdentityReference == Users && rule.AccessControlType == AccessControlType.Allow
                && (rule.FileSystemRights & ~(FileSystemRights.Read | FileSystemRights.Write | FileSystemRights.Synchronize)) == 0) continue;
            sec.RemoveAccessRuleSpecific(rule);
            changed = true;
        }
        return changed;
    }

    private static List<FileSystemAccessRule> Explicit(FileSystemSecurity sec) =>
        sec.GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToList();

    private static bool Trusted(IdentityReference? who, SecurityIdentifier owner) => who is not null && (who == owner || who == System);

    private static bool IsLink(FileSystemInfo f) => f.Attributes.HasFlag(FileAttributes.ReparsePoint);
}
