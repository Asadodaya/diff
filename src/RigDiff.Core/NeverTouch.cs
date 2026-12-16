namespace RigDiff.Core;

/// <summary>
/// What Buff never offers to change, whatever it looks like (founder's rules, Dec 10, 2026; CLAUDE.md):
/// nobody may be banned because of Buff, so anti-cheat is untouchable; Windows' own parts and security software
/// are never touched either. Every Buff finding is checked here first; when in doubt, it's protected.
/// </summary>
public static class NeverTouch
{
    /// <summary>Anti-cheat programs, services and drivers (file or service names, without ".exe"/".sys").</summary>
    private static readonly string[] AntiCheat =
    [
        "vgc", "vgk", "vgtray", "Riot Vanguard",                    // Riot Vanguard (Valorant, League of Legends)
        "EasyAntiCheat", "EasyAntiCheat_EOS", "EasyAntiCheat_Setup", // Easy Anti-Cheat
        "BEService", "BEService_x64", "BattlEye", "BEDaisy",         // BattlEye
        "FACEIT", "FACEITService", "faceit",                          // FACEIT
        "EAAntiCheat.GameService", "EAAntiCheatService",             // EA Javelin
        "PnkBstrA", "PnkBstrB", "PnkBstrK",                          // PunkBuster
        "npggsvc", "GameGuard",                                      // nProtect GameGuard
        "xhunter1", "mhyprot", "mhyprot2", "mhyprot3",               // Wellbia XIGNCODE, miHoYo
        "atvi-randgrid_sr", "atvi-randgrid_msstore",                 // Activision Ricochet
        "ESEADriver2", "ESEAClient",                                  // ESEA
    ];

    /// <summary>Drivers and services games need (Xbox / Game Pass / Gaming Services, controllers).</summary>
    private static readonly string[] GameParts =
    [
        "gameflt", "xvdd", "GamingServices", "GamingServicesNet", "xboxgip", "xboxwirelessaccessorydriver", "synthgpdriver",
        "xboxsyntheticdeviceext", "xusb22", "XblAuthManager", "XblGameSave", "XboxGipSvc", "XboxNetApiSvc",
    ];

    /// <summary>Security software and Windows' own protection.</summary>
    private static readonly string[] Security =
    [
        "MsMpEng", "WinDefend", "MpDefenderCoreService", "NisSrv", "SecurityHealthService", "SecurityHealthSystray",
        "Sense", "wscsvc", "mpssvc", "WdNisSvc", "WdFilter", "WdBoot",
    ];

    /// <summary>Publishers whose software counts as security software (never touched).</summary>
    private static readonly string[] SecurityPublishers =
        ["Malwarebytes", "ESET", "Kaspersky", "Bitdefender", "Norton", "Gen Digital", "McAfee", "Avast", "AVG", "Sophos", "Trend Micro", "F-Secure", "Webroot"];

    /// <param name="name">A display name, service name or start-up entry name.</param>
    /// <param name="program">The program's file name (e.g. "vgc.exe") or full path, if known.</param>
    /// <param name="publisher">The program's maker (from the file's details), if known.</param>
    /// <returns>Why it's protected, in plain words, or null if Buff may offer to change it.</returns>
    public static string? Why(string? name, string? program, string? publisher)
    {
        string file = program is null ? "" : Path.GetFileNameWithoutExtension(program);
        bool Match(string[] list) => list.Any(x =>
            file.Equals(x, StringComparison.OrdinalIgnoreCase)
            || (name is not null && (name.Equals(x, StringComparison.OrdinalIgnoreCase)
                                     || (x.Length >= 6 && name.Contains(x, StringComparison.OrdinalIgnoreCase)))));
        if (Match(AntiCheat)) return "anti-cheat (never touched, so nobody gets banned)";
        if (Match(GameParts) || (publisher is not null && publisher.Contains("Xbox", StringComparison.OrdinalIgnoreCase))) return "needed by games";
        if (Match(Security)) return "security software";
        if (publisher is not null && SecurityPublishers.Any(p => publisher.Contains(p, StringComparison.OrdinalIgnoreCase)))
            return "security software";
        if (publisher is not null && publisher.Contains("Microsoft", StringComparison.OrdinalIgnoreCase)) return "part of Windows or Microsoft's own software";
        if (program is not null && Path.IsPathRooted(program))
        {
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (program.Contains(@"\DriverStore\", StringComparison.OrdinalIgnoreCase)) return "part of a driver (changed only together with its driver)";
            if (program.StartsWith(windows + "\\", StringComparison.OrdinalIgnoreCase)) return "part of Windows";
        }
        return null;
    }

    /// <summary>True if anti-cheat (used where only that matters, e.g. information lines).</summary>
    public static bool IsAntiCheat(string? name, string? program) =>
        Why(name, program, null) is string w && w.StartsWith("anti-cheat", StringComparison.Ordinal);
}
