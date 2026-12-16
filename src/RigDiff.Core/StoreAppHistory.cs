using System.Diagnostics.Eventing.Reader;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace RigDiff.Core;

/// <summary>Store app updates, plus how many app frameworks (shared parts apps use) were updated.</summary>
/// <param name="CoveredSince">Oldest record in Windows' app-install log (it only keeps a limited amount); null if empty.</param>
public sealed record StoreAppUpdates(IReadOnlyList<UpdateEvent> Apps, int FrameworkUpdates, DateTime? CoveredSince);

/// <summary>
/// Microsoft Store app installs and updates, from Windows' app-install log
/// (Microsoft-Windows-AppXDeploymentServer/Operational: 400 = finished, 401 = failed).
/// Each record names the exact package version, e.g. "Microsoft.YourPhone_1.26101.119.0_x64__8wekyb3d8bbwe",
/// so comparing versions over time shows what each app was updated from and to. Read-only.
/// </summary>
public static partial class StoreAppHistory
{
    private const string LogName = "Microsoft-Windows-AppXDeploymentServer/Operational";
    // Inside the person's "Classes" registry (see UserContext).
    private const string RepositoryKey =
        @"Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";

    private sealed record Seen(DateTime When, string FullName, string Name, string Version, string Architecture, bool Succeeded);

    public static StoreAppUpdates Get(DateTime since)
    {
        // Read every finished/failed record the log still has (older ones tell us the version before).
        var seen = new List<Seen>();
        string query = "*[System[(EventID=400 or EventID=401)]]";
        using (var reader = new EventLogReader(new EventLogQuery(LogName, PathType.LogName, query)))
        {
            for (EventRecord? record = reader.ReadEvent(); record is not null; record = reader.ReadEvent())
            {
                using (record)
                {
                    if (record.TimeCreated is not DateTime when) continue;
                    string? message = null;
                    try { message = record.FormatDescription(); } catch (EventLogException) { }
                    if (message is null || PackageRegex().Match(message) is not { Success: true } m) continue;

                    string fullName = m.Groups[1].Value.TrimEnd('.');
                    // Full name = Name_Version_Architecture_ResourceId_PublisherId.
                    // ResourceId "~" = a bundle (the app as installed from the Store); "split.*" = language/size packs (skipped).
                    string[] parts = fullName.Split('_');
                    if (parts.Length != 5) continue;
                    if (parts[3].Length > 0 && parts[3] != "~") continue;
                    string architecture = parts[3] == "~" ? "bundle" : parts[2];
                    seen.Add(new Seen(when, fullName, parts[0], parts[1], architecture, record.Id == 400));
                }
            }
        }

        // When Windows records an app as a bundle, follow the bundle's version (that's the app's version);
        // otherwise follow the app's own package. Bundles and their inner packages number versions differently.
        var bundled = seen.Where(s => s.Architecture == "bundle").Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        seen = seen.Where(s => !bundled.Contains(s.Name) || s.Architecture == "bundle").ToList();

        var apps = new List<UpdateEvent>();
        int frameworkUpdates = 0;
        // Same app, same processor type (x64 and x86 copies of an app are tracked separately).
        foreach (var family in seen.GroupBy(s => s.Name + "_" + s.Architecture, StringComparer.OrdinalIgnoreCase))
        {
            string? current = null; // last version successfully installed
            foreach (var s in family.OrderBy(s => s.When))
            {
                if (s.Version == current) continue; // same version registered again (e.g. at sign-in)
                if (!s.Succeeded)
                {
                    if (s.When >= since)
                        apps.Add(new UpdateEvent(s.When, true, UpdateKind.StoreApp, DisplayName(s), current, s.Version, false, Package: s.Name));
                    continue;
                }
                if (s.When >= since)
                {
                    if (IsFramework(s.FullName)) frameworkUpdates++;
                    else
                    {
                        // Installed and updated again within minutes (Dec 10: VS Code got 1.0.147.0, then 1.0.148.0
                        // the same minute): one line "from the first to the last", not two.
                        var previous = apps.LastOrDefault(e => e.Succeeded && e.Package == s.Name && e.ToVersion == current);
                        string? from = current;
                        bool fromUnknown = current is null;
                        if (previous is not null && s.When - previous.When <= TimeSpan.FromMinutes(10))
                        {
                            apps.Remove(previous);
                            if (previous.FromVersion is not null) (from, fromUnknown) = (previous.FromVersion, previous.FromUnknown);
                        }
                        apps.Add(new UpdateEvent(s.When, true, UpdateKind.StoreApp, DisplayName(s), from, s.Version, true,
                            FromUnknown: fromUnknown, Package: s.Name));
                    }
                }
                current = s.Version;
            }
        }
        // If both an x64 and an x86 copy moved to the same version, show it once.
        var unique = apps
            .Where(a => a.Succeeded)
            .GroupBy(a => (a.Name.ToLowerInvariant(), a.ToVersion, a.When.Date))
            .Select(g => g.OrderBy(a => a.When).First())
            .ToList();

        // The same failed install repeated (Windows retries daily): one line with the number of attempts.
        foreach (var failures in apps.Where(a => !a.Succeeded).GroupBy(a => (a.Name.ToLowerInvariant(), a.ToVersion)))
        {
            var latest = failures.OrderByDescending(a => a.When).First();
            unique.Add(latest with { Attempts = failures.Count(), FirstAttempt = failures.Min(a => a.When) });
        }
        return new StoreAppUpdates(unique.OrderByDescending(a => a.When).ToList(), frameworkUpdates,
            seen.Count > 0 ? seen.Min(s => s.When) : null);
    }

    /// <summary>The name people know for an exact package (full name with version), e.g. "Phone Link".</summary>
    internal static string DisplayNameForFullName(string fullName)
    {
        string[] parts = fullName.Split('_');
        return parts.Length == 5
            ? DisplayName(new Seen(DateTime.MinValue, fullName, parts[0], parts[1], parts[2], true))
            : fullName;
    }

    /// <summary>True for Store parts other apps use (e.g. the Visual C++ runtime).</summary>
    internal static bool IsFrameworkPackage(string fullName) => IsFramework(fullName);

    /// <summary>The name people know for a Store package name (e.g. "Microsoft.WindowsNotepad" → "Notepad").</summary>
    public static string DisplayNameFor(string packageName)
    {
        try
        {
            using var packages = UserContext.Current.Classes?.OpenSubKey(RepositoryKey);
            string? fullName = packages?.GetSubKeyNames()
                .FirstOrDefault(n => n.StartsWith(packageName + "_", StringComparison.OrdinalIgnoreCase));
            if (fullName is null) return packageName;
            string[] parts = fullName.Split('_');
            return parts.Length == 5
                ? DisplayName(new Seen(DateTime.MinValue, fullName, parts[0], parts[1], parts[2], true))
                : packageName;
        }
        catch (System.Security.SecurityException) { return packageName; }
    }

    /// <summary>The app's name as people know it (e.g. "Phone Link"); the package name if Windows has none.</summary>
    private static string DisplayName(Seen s)
    {
        try
        {
            // This exact version, or failing that any installed version of the same app (older ones get removed).
            string fullName = s.FullName;
            using var packages = UserContext.Current.Classes?.OpenSubKey(RepositoryKey);
            if (packages?.OpenSubKey(fullName) is null)
                fullName = packages?.GetSubKeyNames()
                    .FirstOrDefault(n => n.StartsWith(s.Name + "_", StringComparison.OrdinalIgnoreCase)) ?? fullName;

            using var key = packages?.OpenSubKey(fullName);
            string? raw = key?.GetValue("DisplayName") as string;
            if (string.IsNullOrWhiteSpace(raw)) return s.Name;
            s = s with { FullName = fullName };
            if (!raw.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase) && !raw.StartsWith("@{")) return raw;

            // "ms-resource:AppName" is short for "ms-resource://<Name>/Resources/AppName".
            string resource = raw.StartsWith("ms-resource://", StringComparison.OrdinalIgnoreCase) || raw.StartsWith("@{")
                ? raw
                : $"ms-resource://{s.Name}/Resources/{raw["ms-resource:".Length..]}";
            string source = resource.StartsWith("@{") ? resource : $"@{{{s.FullName}?{resource}}}";
            var text = new StringBuilder(512);
            return NativeMethods.SHLoadIndirectString(source, text, text.Capacity, IntPtr.Zero) == 0 && text.Length > 0
                ? text.ToString()
                : s.Name;
        }
        catch (System.Security.SecurityException) { return s.Name; }
    }

    /// <summary>Frameworks are shared parts many apps use (e.g. "Microsoft Visual C++ UWP Runtime"), not apps people open.</summary>
    private static bool IsFramework(string fullName)
    {
        try
        {
            using var key = UserContext.Current.Classes?.OpenSubKey($@"{RepositoryKey}\{fullName}");
            if (key?.GetValue("Framework") is int f) return f != 0;
        }
        catch (System.Security.SecurityException) { }
        // Package no longer listed (replaced by a newer version): fall back to well-known framework names.
        return fullName.StartsWith("Microsoft.VCLibs.", StringComparison.OrdinalIgnoreCase)
            || fullName.StartsWith("Microsoft.NET.Native.", StringComparison.OrdinalIgnoreCase)
            || fullName.StartsWith("Microsoft.UI.Xaml.", StringComparison.OrdinalIgnoreCase)
            || fullName.StartsWith("Microsoft.WindowsAppRuntime.", StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"on Package (\S+)")]
    private static partial Regex PackageRegex();
}
