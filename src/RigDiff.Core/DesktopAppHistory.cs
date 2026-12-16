using System.Globalization;
using Microsoft.Win32;

namespace RigDiff.Core;

/// <summary>
/// Desktop apps (not from the Store) installed or updated recently. Read-only.
///
/// Source: the installed-programs list Windows shows in Settings › Apps › Installed apps
/// (the "Uninstall" registry keys). Each entry has the current version and the day it was
/// last installed or updated, but not the version before, so "updated from" is unknown here
/// until RigDiff's own snapshots (roadmap step 2b) record it.
///
/// Exception: Discord keeps the previous version's folder (app-1.0.9270, app-1.0.9271, ...),
/// so for Discord the version before is known.
/// </summary>
public static class DesktopAppHistory
{
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    public static IReadOnlyList<UpdateEvent> Get(DateTime since)
    {
        var events = new List<UpdateEvent>();
        var discordEvents = DiscordUpdates(since);
        events.AddRange(discordEvents);

        foreach (var entry in VisibleInstalledApps())
        {
            if (entry.InstallDate is not DateTime day || day < since.Date) continue;
            if (discordEvents.Count > 0 && entry.Name.StartsWith("Discord", StringComparison.OrdinalIgnoreCase)) continue;
            events.Add(new UpdateEvent(day, false, UpdateKind.DesktopApp, Privacy.Scrub(entry.Name), null, entry.Version, true, FromUnknown: true));
        }
        return events.OrderByDescending(e => e.When).ToList();
    }

    public sealed record InstalledApp(string Name, string? Version, string? Publisher, DateTime? InstallDate);

    /// <summary>The apps listed in Settings › Apps › Installed apps (hidden parts and updates left out).</summary>
    public static IReadOnlyList<InstalledApp> VisibleInstalledApps()
    {
        var apps = new Dictionary<string, InstalledApp>(StringComparer.OrdinalIgnoreCase);
        var sources = new (RegistryKey Root, RegistryView View)[]
        {
            (Registry.LocalMachine, RegistryView.Registry64), // 64-bit apps for everyone
            (Registry.LocalMachine, RegistryView.Registry32), // 32-bit apps for everyone
            (Registry.CurrentUser, RegistryView.Default),     // apps installed for this user only
        };
        foreach (var (root, view) in sources)
        {
            try
            {
                // Per-user apps: the person whose data RigDiff reads (see UserContext).
                using var baseKey = root == Registry.LocalMachine ? RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view) : null;
                using var list = (baseKey ?? UserContext.Current.User).OpenSubKey(UninstallKey);
                if (list is null) continue;
                foreach (string sub in list.GetSubKeyNames())
                {
                    using var app = list.OpenSubKey(sub);
                    if (app?.GetValue("DisplayName") is not string name || string.IsNullOrWhiteSpace(name)) continue;
                    if (app.GetValue("SystemComponent") is int hidden && hidden == 1) continue; // hidden part of another app
                    if (app.GetValue("ParentKeyName") is not null) continue;                  // sub-part of another app
                    if (app.GetValue("ReleaseType") is not null) continue;                    // an update/hotfix entry, not an app

                    DateTime? date = null;
                    if (app.GetValue("InstallDate") is string d &&
                        DateTime.TryParseExact(d.Trim(), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                        date = parsed;

                    apps.TryAdd(name.Trim(), new InstalledApp(name.Trim(), app.GetValue("DisplayVersion") as string,
                        app.GetValue("Publisher") as string, date));
                }
            }
            catch (System.Security.SecurityException) { }
            catch (UnauthorizedAccessException) { }
        }
        return apps.Values.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Discord updates itself into a new folder (app-1.0.9271) and keeps the one before (app-1.0.9270).</summary>
    private static List<UpdateEvent> DiscordUpdates(DateTime since)
    {
        var events = new List<UpdateEvent>();
        string localAppData = UserContext.Current.LocalAppData;
        foreach (var (folder, name) in new[] { ("Discord", "Discord"), ("DiscordPTB", "Discord PTB"), ("DiscordCanary", "Discord Canary") })
        {
            string root = Path.Combine(localAppData, folder);
            if (!Directory.Exists(root)) continue;
            var versions = Directory.GetDirectories(root, "app-*")
                .Select(d => (Path: d, Version: Version.TryParse(Path.GetFileName(d)[4..], out var v) ? v : null))
                .Where(x => x.Version is not null)
                .OrderBy(x => x.Version)
                .ToList();
            if (versions.Count == 0) continue;

            var newest = versions[^1];
            DateTime when = Directory.GetCreationTime(newest.Path);
            if (when < since) continue;
            string? before = versions.Count > 1 ? versions[^2].Version!.ToString() : null;
            events.Add(new UpdateEvent(when, true, UpdateKind.DesktopApp, name, before, newest.Version!.ToString(), true,
                FromUnknown: before is null));
        }
        return events;
    }
}
