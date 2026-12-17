using System.Text.Json;
using Microsoft.Win32;

namespace RigDiff.Core;

/// <summary>
/// The person's choices for Diff's gaming score (founder, Dec 11, 2026: part of Diff, not Buff), shared between the app (which asks)
/// and the service (which measures): C:\ProgramData\RigDiff\gaming-choices.json. Ask per game: a game is measured
/// only after a yes for that game; a game with anti-cheat only after a second, separate yes with a plain warning.
/// </summary>
public sealed class GamingChoices
{
    public const string On = "on", Off = "off", OnWithAntiCheat = "on-anticheat";

    /// <summary>Per game program name (e.g. VALORANT-Win64-Shipping.exe): "on", "off" or "on-anticheat".</summary>
    public Dictionary<string, string> Games { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "RigDiff", "gaming-choices.json");

    public static GamingChoices Load()
    {
        try
        {
            var c = JsonSerializer.Deserialize<GamingChoices>(SecureFolder.ReadSmall(FilePath)) ?? new GamingChoices();
            c.Games = new Dictionary<string, string>(c.Games, StringComparer.OrdinalIgnoreCase);
            return c;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new GamingChoices(); }
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>
    /// May this game be measured now? A yes for this game, and if it has anti-cheat (or any anti-cheat
    /// program is running) the separate anti-cheat yes. Says why not, in plain words.
    /// </summary>
    public (bool Measure, string Why) Allowed(string game, bool hasAntiCheat)
    {
        string choice = Games.GetValueOrDefault(game) ?? "";
        if (choice == Off || choice == "") return (false, choice == "" ? "not asked yet" : "switched off for this game");
        if (hasAntiCheat && choice != OnWithAntiCheat) return (false, "it has anti-cheat and wasn't turned on for that");
        return (true, "");
    }

    // --- Anti-cheat: is this game protected by one? (conservative: when unsure, yes) ------------------------

    private static readonly string[] AntiCheatMarks =
        ["EasyAntiCheat", "EasyAntiCheat_EOS", "BattlEye", "BEService", "PnkBstrA", "PunkBuster", "GameGuard", "XIGNCODE",
         "EAAntiCheat", "AntiCheat", "Vanguard", "nProtect", "mhyprot", "Ricochet"];

    /// <summary>
    /// True if the game's folder (or up to three folders above it) has an anti-cheat's files, the game is a Riot
    /// game, or an anti-cheat program is running now. Folders are looked at by name only; nothing is opened.
    /// </summary>
    public static bool HasAntiCheat(string game, string? exePath) => AntiCheatRunning() is not null || InFolder(game, exePath);

    /// <summary>The game itself has anti-cheat (its folder, or a Riot game); unknown counts as yes.</summary>
    public static bool InFolder(string game, string? exePath)
    {
        if (exePath is null) return true; // can't tell: treat as protected
        if (exePath.Contains("Riot Games", StringComparison.OrdinalIgnoreCase) || game.StartsWith("VALORANT", StringComparison.OrdinalIgnoreCase)) return true;
        try
        {
            var dir = new DirectoryInfo(Path.GetDirectoryName(exePath)!);
            for (int up = 0; up < 4 && dir is not null; up++, dir = dir.Parent)
                foreach (var entry in dir.EnumerateFileSystemInfos())
                    if (AntiCheatMarks.Any(m => entry.Name.Contains(m, StringComparison.OrdinalIgnoreCase))) return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return true; }
        return false;
    }

    /// <summary>The anti-cheat program running now, if any (by program name only), e.g. "vgtray.exe".</summary>
    public static string? AntiCheatRunning() =>
        ProcessSnapshot.Take().Values.FirstOrDefault(p => NeverTouch.IsAntiCheat(null, p.Name))?.Name;

    /// <summary>Where Windows says each recognised game's program is (Game Bar's list), for the anti-cheat check.</summary>
    public static Dictionary<string, string> GamePaths()
    {
        var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var children = UserContext.Current.User.OpenSubKey(@"System\GameConfigStore\Children");
            foreach (string child in children?.GetSubKeyNames() ?? [])
            {
                using var key = children!.OpenSubKey(child);
                if (key?.GetValue("MatchedExeFullPath") is string path && Path.GetFileName(path) is { Length: > 0 } exe)
                    paths.TryAdd(exe, path);
            }
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        return paths;
    }
}
