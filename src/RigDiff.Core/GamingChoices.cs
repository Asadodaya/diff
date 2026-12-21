using System.Text.Json;
using Microsoft.Win32;

namespace RigDiff.Core;

/// <summary>
/// The person's choices for Diff's gaming score (founder, Dec 11, 2026: part of Diff, not Buff), shared between the app (which asks)
/// and the service (which measures): C:\ProgramData\RigDiff\gaming-choices.json. Ask per game: a game is measured
/// only after a yes for that game. A game with anti-cheat is never measured, whatever the choices say (founder, Dec 22, 2026):
/// there's no switch for it. Offline and campaign games may be; if an anti-cheat that starts with Windows (Riot Vanguard,
/// FACEIT) runs on the PC, only after a separate yes with a plain warning.
/// </summary>
public sealed class GamingChoices
{
    public const string On = "on", Off = "off", OnWithAntiCheat = "on-anticheat";

    /// <summary>Per game program name (e.g. VALORANT-Win64-Shipping.exe): "on", "off" or "on-anticheat" (yes, knowing another game's anti-cheat runs on this PC).</summary>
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
    /// May this game be measured now? Never with anti-cheat; otherwise after a yes for this game, and if an anti-cheat
    /// that starts with Windows is running, the separate yes for that. Says why not, in plain words.
    /// </summary>
    public (bool Measure, string Why) Allowed(string game) => Allowed(game, HasOwnAntiCheat(game), AlwaysOnRunning() is not null);

    /// <summary>The rule itself, apart from what's running on this PC (so it can be tested).</summary>
    public (bool Measure, string Why) Allowed(string game, bool ownAntiCheat, bool alwaysOnRunning)
    {
        if (ownAntiCheat) return (false, "it has anti-cheat, or Diff can't tell; such games are never measured");
        string choice = Games.GetValueOrDefault(game) ?? "";
        if (choice == Off || choice == "") return (false, choice == "" ? "not asked yet" : "switched off for this game");
        if (alwaysOnRunning && choice != OnWithAntiCheat) return (false, "an anti-cheat program runs on this PC and the game wasn't turned on for that");
        return (true, "");
    }

    // --- Anti-cheat: is this game protected by one? (conservative: when unsure, yes) ------------------------

    private static readonly string[] AntiCheatMarks =
        ["EasyAntiCheat", "EasyAntiCheat_EOS", "BattlEye", "BEService", "PnkBstrA", "PunkBuster", "GameGuard", "XIGNCODE",
         "EAAntiCheat", "AntiCheat", "Anti-Cheat", "BEClient", "randgrid", "Vanguard", "nProtect", "mhyprot", "Ricochet"];

    /// <summary>
    /// Online games with anti-cheat that leaves nothing recognisable in the game's folder (Valve's VAC, Blizzard, Roblox,
    /// Ricochet and others), plus the best known of the rest, by program name without ".exe". Not a complete list: the
    /// folder check and the running programs come on top, and the person is asked too.
    /// </summary>
    private static readonly HashSet<string> OnlineGames = new(StringComparer.OrdinalIgnoreCase)
    {
        "cs2", "csgo", "dota2", "hl2", "tf", "tf_win64", "left4dead2", "deadlock", "project8",
        "Overwatch", "Wow", "WowClassic", "Diablo IV",
        "cod", "cod22-cod", "cod23-cod", "cod24-cod", "cod25-cod", "cod26-cod", "ModernWarfare", "BlackOpsColdWar", "Vanguard",
        "RobloxPlayerBeta", "League of Legends", "LeagueClient", "FortniteClient-Win64-Shipping", "r5apex", "r5apex_dx12",
        "RainbowSix", "RainbowSix_DX11", "RainbowSix_Vulkan", "TslGame", "RustClient", "EscapeFromTarkov", "EscapeFromTarkovArena",
        "GenshinImpact", "YuanShen", "StarRail", "ZenlessZoneZero", "destiny2", "HuntGame", "DayZ_x64", "arma3_x64",
        "RocketLeague", "Marvel-Win64-Shipping", "Discovery", "GTA5", "GTA5_Enhanced", "FiveM", "faceit",
        "bf1", "bfv", "BF2042", "bf6", "FC24", "FC25", "FC26", "FC27",
    };

    /// <summary>Any sign of anti-cheat: the game's own, or any anti-cheat program running now. (For measurements that would go on during a game.)</summary>
    public static bool HasAntiCheat(string game) => AntiCheatRunning() is not null || HasOwnAntiCheat(game);

    /// <summary>
    /// The game itself has anti-cheat: a known online game, a sign of it in any folder Windows has seen this game in, or an
    /// anti-cheat that only runs together with its game is running now. Can't tell counts as yes.
    /// </summary>
    public static bool HasOwnAntiCheat(string game)
    {
        if (RunningAntiCheat().Any(name => !IsAlwaysOn(name))) return true;
        var paths = GamePaths(game);
        return paths.Count == 0 || paths.Any(path => InFolder(game, path));
    }

    /// <summary>
    /// Signs in the game's name or folder (and up to three folders above it, but not the folder all games share).
    /// Folders are looked at by name only; nothing is opened.
    /// </summary>
    public static bool InFolder(string game, string? exePath)
    {
        if (OnlineGames.Contains(Path.GetFileNameWithoutExtension(game))) return true;
        if (exePath is null) return true; // can't tell: treat as protected
        if (exePath.Contains("Riot Games", StringComparison.OrdinalIgnoreCase) || game.StartsWith("VALORANT", StringComparison.OrdinalIgnoreCase)) return true;
        try
        {
            var dir = new DirectoryInfo(Path.GetDirectoryName(exePath)!);
            if (!dir.Exists) return true; // moved or on a drive that's off: can't tell
            for (int up = 0; up < 4 && dir is not null; up++, dir = dir.Parent)
            {
                if (up > 0 && (dir.Parent is null || SharedFolders.Contains(dir.Name))) break;
                foreach (var entry in dir.EnumerateFileSystemInfos())
                    if (AntiCheatMarks.Any(m => entry.Name.Contains(m, StringComparison.OrdinalIgnoreCase))) return true;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return true; }
        return false;
    }

    /// <summary>The anti-cheat program running now, if any (by program name only), e.g. "vgtray.exe".</summary>
    public static string? AntiCheatRunning() =>
        RunningAntiCheat().FirstOrDefault();

    /// <summary>An anti-cheat that starts with Windows and stays on, whatever is played (Riot Vanguard's tray program, FACEIT), if running.</summary>
    public static string? AlwaysOnRunning() => RunningAntiCheat().FirstOrDefault(IsAlwaysOn);

    private static List<string> RunningAntiCheat() =>
        ProcessSnapshot.Take().Values.Select(p => p.Name).Where(name => NeverTouch.IsAntiCheat(null, name)).ToList();

    private static bool IsAlwaysOn(string name) =>
        name.StartsWith("vgtray", StringComparison.OrdinalIgnoreCase) || name.StartsWith("faceit", StringComparison.OrdinalIgnoreCase);

    /// <summary>Folders many programs share: a sign there says nothing about this game.</summary>
    private static readonly HashSet<string> SharedFolders = new(StringComparer.OrdinalIgnoreCase)
        { "common", "steamapps", "Program Files", "Program Files (x86)" };

    /// <summary>Everywhere Windows has seen this game's program (Game Bar's list), for the anti-cheat check. Two games can share a program name.</summary>
    private static List<string> GamePaths(string game)
    {
        var paths = new List<string>();
        try
        {
            using var children = UserContext.Current.User.OpenSubKey(@"System\GameConfigStore\Children");
            foreach (string child in children?.GetSubKeyNames() ?? [])
            {
                using var key = children!.OpenSubKey(child);
                if (key?.GetValue("MatchedExeFullPath") is string path && Path.GetFileName(path).Equals(game, StringComparison.OrdinalIgnoreCase))
                    paths.Add(path);
            }
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException or ArgumentException) { }
        return paths;
    }
}
