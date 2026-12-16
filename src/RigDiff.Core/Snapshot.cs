using System.Text.Json;
using System.Text.RegularExpressions;

namespace RigDiff.Core;

/// <summary>An installed app. Kind: "Desktop" or "Store". Framework: Store parts other apps use (not opened by people).</summary>
/// <param name="Package">Store apps: the package name, which never changes (e.g. "Microsoft.Windows.Photos"),
/// while the name people see can (e.g. "Microsoft Photos" became "Windows Photo Viewer"). Null in snapshots
/// taken before Dec 10, 2026.</param>
public sealed record AppItem(string Name, string? Version, string? Publisher, string Kind, bool Framework = false, string? Package = null);

/// <summary>A device's driver.</summary>
public sealed record DriverItem(string Device, string? DeviceClass, string? Provider, string? Version, string? Date);

/// <summary>A Windows service. StartType: "Automatic", "Automatic (delayed)", "Manual", "Disabled", "Boot", "System".</summary>
public sealed record ServiceItem(string Name, string? DisplayName, string StartType, string? Program);

/// <summary>A scheduled task (something Windows runs on a timer or event).</summary>
public sealed record TaskItem(string Path, bool Enabled, string? Program);

/// <summary>Something that starts when you sign in. Where: e.g. "Run (this user)", "Startup folder (all users)".</summary>
public sealed record StartupItem(string Name, string Where, string? Program, bool Enabled);

/// <summary>A drive's size and how much of it is used.</summary>
public sealed record DriveSpace(string Drive, long TotalBytes, long UsedBytes);

/// <summary>
/// What's on the PC at one moment, so a later snapshot can show what an update changed.
///
/// Privacy: names, versions and on/off states only. No usernames, no file paths or file names of
/// the user's files, no serial numbers. Programs are recorded by their file name only
/// (e.g. "Discord.exe"), and Windows account IDs in task names are replaced with "&lt;this user&gt;".
/// Saved only on this PC (see <see cref="SnapshotStore"/>).
/// </summary>
public sealed record Snapshot(
    int FormatVersion,
    DateTime Taken,
    string WindowsBuild,
    IReadOnlyList<AppItem> Apps,
    IReadOnlyList<DriverItem> Drivers,
    IReadOnlyList<ServiceItem> Services,
    IReadOnlyList<TaskItem> Tasks,
    IReadOnlyList<StartupItem> Startup,
    IReadOnlyList<DriveSpace> Drives,
    IReadOnlyList<string> Problems,
    bool? TakenAsAdmin = null,
    IReadOnlyList<GpuLimits>? GpuLimits = null,
    FirmwareInfo? Firmware = null,
    PowerInfo? Power = null)
{
    public const int CurrentFormat = 1;
}

/// <summary>Removes anything that could identify the user from a name before it's stored.</summary>
public static partial class Privacy
{
    public static string Scrub(string text) => Scrub(text, Names());

    /// <summary>The same, for the given people's names (tests use this with made-up names).</summary>
    public static string Scrub(string text, IEnumerable<string> names)
    {
        string result = AccountIdRegex().Replace(text, "<this user>");
        result = UserFolderRegex().Replace(result, "<user>");
        foreach (string name in names)
        {
            // A short name only as a whole word, so "Al" doesn't change "Realtek".
            string pattern = name.Length >= 5 ? Regex.Escape(name) : $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(name)}(?![\p{{L}}\p{{N}}])";
            result = Regex.Replace(result, pattern, "<user>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
        return result;
    }

    /// <summary>A snapshot with every name in it cleaned (for snapshots stored before Dec 15, 2026).</summary>
    public static Snapshot Scrub(Snapshot s, IEnumerable<string> names)
    {
        var who = names.ToList();
        string T(string t) => Scrub(t, who);
        string? N(string? t) => t is null ? null : Scrub(t, who);
        return s with
        {
            Apps = s.Apps.Select(a => a with { Name = T(a.Name) }).ToList(),
            Drivers = s.Drivers.Select(d => d with { Device = T(d.Device) }).ToList(),
            Services = s.Services.Select(v => v with { Name = T(v.Name), DisplayName = N(v.DisplayName), Program = N(v.Program) }).ToList(),
            Tasks = s.Tasks.Select(t => t with { Path = T(t.Path), Program = N(t.Program) }).ToList(),
            Startup = s.Startup.Select(i => i with { Name = T(i.Name), Program = N(i.Program) }).ToList(),
        };
    }

    // Names that say nothing about who someone is, and are common words in programs' names.
    private static readonly HashSet<string> Ordinary = new(StringComparer.OrdinalIgnoreCase)
        { "user", "users", "admin", "administrator", "owner", "pc", "public", "default", "windows", "microsoft", "system", "gaming", "games", "game" };

    private static (DateTime At, IReadOnlyList<string> Names) _names = (DateTime.MinValue, []);

    /// <summary>
    /// The names of everyone with an account on this PC (their user folders' names), kept in memory only. Not just
    /// whoever runs Diff: the service runs as Windows itself, so it must know the other names to remove them
    /// (until Dec 15, 2026 it didn't).
    /// </summary>
    public static IReadOnlyList<string> Names()
    {
        if (DateTime.Now - _names.At < TimeSpan.FromMinutes(15)) return _names.Names;
        var found = new List<string> { Environment.UserName };
        try
        {
            using var list = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
            foreach (string sid in list?.GetSubKeyNames() ?? [])
            {
                if (!sid.StartsWith("S-1-5-21-", StringComparison.Ordinal) && !sid.StartsWith("S-1-12-1-", StringComparison.Ordinal)) continue;
                using var profile = list!.OpenSubKey(sid);
                string folder = Path.GetFileName((profile?.GetValue("ProfileImagePath") as string ?? "").TrimEnd('\\'));
                found.Add(folder);
                if (folder.IndexOf('.') is > 0 and var dot) found.Add(folder[..dot]); // "name.COMPUTER"
            }
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        if (UserContext.SignedInName is string s) found.Add(s);
        var names = found.Where(n => n.Length >= 2 && !n.EndsWith('$') && !Ordinary.Contains(n))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(n => n.Length).ToList();
        _names = (DateTime.Now, names);
        return names;
    }

    /// <summary>"C:\Program Files\Discord\Discord.exe" --flag → "Discord.exe". Null if there's no program.</summary>
    public static string? ProgramName(string? commandLine)
    {
        string? path = ProgramPath(commandLine);
        if (path is null) return null;
        string name = Path.GetFileName(path);
        return name.Length > 0 ? Scrub(name) : null;
    }

    /// <summary>
    /// The program a command line starts, as a full path (environment variables expanded). For live checks only
    /// (Buff): never stored, because a path can contain the user's name.
    /// </summary>
    public static string? ProgramPath(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine)) return null;
        string text = Environment.ExpandEnvironmentVariables(commandLine.Trim());
        string path;
        if (text.StartsWith('"'))
        {
            int end = text.IndexOf('"', 1);
            path = end > 0 ? text[1..end] : text.Trim('"');
        }
        else
        {
            var m = ExeRegex().Match(text);
            path = m.Success ? m.Value : text.Split(' ')[0];
        }
        path = path.Trim();
        return path.Length > 0 ? path : null;
    }

    [GeneratedRegex(@"S-1-(5-21|12-1)(-\d+){3,4}")]
    private static partial Regex AccountIdRegex();

    // Whatever follows "\Users\" is a person's folder (except Windows' shared one).
    [GeneratedRegex(@"(?<=\\Users\\)(?!Public(\\|$)|<user>)[^\\]+", RegexOptions.IgnoreCase)]
    private static partial Regex UserFolderRegex();

    [GeneratedRegex(@"^.*?\.(exe|dll|cmd|bat|ps1|vbs|js|com)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ExeRegex();
}

/// <summary>
/// Where snapshots are kept: AppData\Local\RigDiff\Snapshots on this PC (never synced, never sent anywhere).
/// One small file per snapshot, e.g. snapshot-2026-12-02_091500.json.
/// </summary>
public static class SnapshotStore
{
    public static string Folder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RigDiff", "Snapshots");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Saves the snapshot and returns the file's full path.</summary>
    public static string Save(Snapshot snapshot)
    {
        Directory.CreateDirectory(Folder);
        string path = Path.Combine(Folder, $"snapshot-{snapshot.Taken:yyyy-MM-dd_HHmmss}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(snapshot, Json));
        return path;
    }

    /// <summary>All saved snapshot files, oldest first.</summary>
    public static IReadOnlyList<string> List() =>
        Directory.Exists(Folder)
            ? Directory.GetFiles(Folder, "snapshot-*.json").OrderBy(f => f, StringComparer.Ordinal).ToList()
            : [];

    public static Snapshot? Load(string path)
    {
        try { return JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(path)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
}
