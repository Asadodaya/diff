using System.Text.Json;

namespace RigDiff.Core;

/// <summary>
/// The user's RigDiff choices, kept in a small file on this PC:
/// AppData\Local\RigDiff\settings.json (local, never synced, never sent anywhere).
/// </summary>
public sealed class Settings
{
    /// <summary>Folder the user chose for reports; null = the default (<see cref="DefaultReportFolder"/>).</summary>
    public string? ReportFolder { get; set; }

    /// <summary>The code that unlocks Buff (founder, Dec 15, 2026; checked by Buff's BuffCodes); null = none.</summary>
    public string? BuffCode { get; set; }

    /// <summary>Buff's Configure choices (founder, Dec 11, 2026): the kinds of clean-up the person switched on once.</summary>
    public BuffConfig? BuffAuto { get; set; }

    /// <summary>Apps the user always wants to see in the report, whatever their numbers; null = the default list.</summary>
    public List<string>? AlwaysShowApps { get; set; }

    /// <summary>
    /// Default extra apps to show: none. (Discord is shown separately for everyone who has it installed;
    /// see <see cref="KnownApps"/>.)
    /// </summary>
    public static IReadOnlyList<string> DefaultAlwaysShowApps { get; } = [];

    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<string> EffectiveAlwaysShowApps => AlwaysShowApps ?? (IReadOnlyList<string>)DefaultAlwaysShowApps;

    /// <summary>"discord" → "discord.exe"; keeps names that already have an extension, and Windows' own "System" / "Registry".</summary>
    public static string NormaliseAppName(string name)
    {
        string n = name.Trim().Trim('"');
        if (n.Length == 0) return n;
        if (Path.HasExtension(n) || n.Equals("System", StringComparison.OrdinalIgnoreCase) || n.Equals("Registry", StringComparison.OrdinalIgnoreCase))
            return n;
        return n + ".exe";
    }

    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RigDiff", "settings.json");

    /// <summary>
    /// Default report folder (founder's decision, 1 Dec 2026): Documents\RigDiff,
    /// unless the user chooses another folder.
    /// </summary>
    public static string DefaultReportFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "RigDiff");

    [System.Text.Json.Serialization.JsonIgnore]
    public string EffectiveReportFolder => string.IsNullOrWhiteSpace(ReportFolder) ? DefaultReportFolder : ReportFolder;

    /// <summary>Folder the user chose for the local copy; null = the default (<see cref="DefaultLocalCopyFolder"/>).</summary>
    public string? LocalCopyFolder { get; set; }

    /// <summary>
    /// Founder's decision (Dec 2, 2026): when reports go to a folder OneDrive syncs, also save a copy that stays
    /// on this PC. Default: C:\Users\&lt;name&gt;\RigDiff\Reports (OneDrive doesn't sync the user folder itself).
    /// </summary>
    public static string DefaultLocalCopyFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "RigDiff", "Reports");

    [System.Text.Json.Serialization.JsonIgnore]
    public string EffectiveLocalCopyFolder => string.IsNullOrWhiteSpace(LocalCopyFolder) ? DefaultLocalCopyFolder : LocalCopyFolder;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Why the settings file couldn't be read (null = read fine, or there is no file yet).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? LoadProblem { get; private set; }

    /// <summary>
    /// Loads the settings. No file yet means "all defaults". If the file exists but can't be read,
    /// the defaults are used and <see cref="LoadProblem"/> says why, so RigDiff can tell the user.
    /// </summary>
    public static Settings Load()
    {
        string text;
        try
        {
            text = File.ReadAllText(FilePath);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return new Settings(); // no choices saved yet
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new Settings { LoadProblem = $"{e.GetType().Name}: {e.Message}" };
        }

        try
        {
            return JsonSerializer.Deserialize<Settings>(text) ?? new Settings { LoadProblem = "the file is empty" };
        }
        catch (JsonException e)
        {
            return new Settings { LoadProblem = $"the file is damaged ({e.Message})" };
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
    }

    /// <summary>True if the folder is inside the user's OneDrive (so files there are copied to the cloud).</summary>
    public static bool IsSyncedByOneDrive(string folder)
    {
        string full = Path.GetFullPath(folder);
        foreach (string variable in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
        {
            string? root = Environment.GetEnvironmentVariable(variable);
            if (!string.IsNullOrEmpty(root) &&
                full.StartsWith(Path.GetFullPath(root).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}

/// <summary>
/// The kinds of clean-up Buff may do by itself after Configure (plug and play). Turning one on is the person's standing
/// yes for that kind; each can be turned off at any time. New heavy start-up programs are never stopped by themselves:
/// they're listed in the report with Stop and Keep (founder's option 1).
/// </summary>
public sealed class BuffConfig
{
    public bool Configured { get; set; }
    public bool Leftovers { get; set; }
    public bool UnusedApps { get; set; }
    public bool HeavyServices { get; set; }
    /// <summary>Start-up programs the person chose to keep: never listed again.</summary>
    public List<string> KeptStartup { get; set; } = [];
    /// <summary>When the person last saw Buff's report (the report shows what Buff did since).</summary>
    public DateTime? ReportSeen { get; set; }
}
