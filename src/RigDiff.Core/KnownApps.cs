using Microsoft.Win32;

namespace RigDiff.Core;

/// <summary>
/// Apps RigDiff always reports separately when they're installed, whatever their numbers.
///
/// Discord (founder's decision, Dec 2, 2026): it uses hardware acceleration (the graphics card)
/// and its memory use has been a public concern, so users who have it should always see it.
/// </summary>
public static class KnownApps
{
    /// <summary>Discord's process names: the normal app and its test versions.</summary>
    public static IReadOnlyList<string> DiscordProcesses { get; } = ["Discord.exe", "DiscordPTB.exe", "DiscordCanary.exe"];

    /// <summary>Discord versions installed for this Windows user (their process names). Read-only.</summary>
    public static IReadOnlyList<string> InstalledDiscord()
    {
        var found = new List<string>();
        string localAppData = UserContext.Current.LocalAppData;
        foreach (var (folder, process) in new[] { ("Discord", "Discord.exe"), ("DiscordPTB", "DiscordPTB.exe"), ("DiscordCanary", "DiscordCanary.exe") })
        {
            // Discord installs per user: %LOCALAPPDATA%\Discord\Update.exe, and an "Uninstall" entry in the user's registry.
            bool installed = File.Exists(Path.Combine(localAppData, folder, "Update.exe"));
            if (!installed)
            {
                try
                {
                    using var key = UserContext.Current.User.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\Uninstall\{folder}");
                    installed = key is not null;
                }
                catch (System.Security.SecurityException) { }
            }
            if (installed) found.Add(process);
        }
        return found;
    }
}
