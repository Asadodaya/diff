using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace RigDiff.Core;

/// <summary>A driver installed on a device.</summary>
/// <param name="Version">Version as Windows stores it, e.g. "32.0.16.2140".</param>
/// <param name="FriendlyVersion">Version people know, e.g. "621.40" for NVIDIA graphics. Null if not applicable.</param>
/// <param name="PreviousVersion">The version installed on this device before, if Windows recorded it.</param>
public sealed record DriverChange(
    DateTime When,
    string DeviceName,
    string Provider,
    string Version,
    string? FriendlyVersion,
    string? PreviousVersion,
    string? PreviousFriendlyVersion,
    bool Succeeded);

/// <summary>
/// Reads driver installs from Windows' own driver-install log, C:\Windows\INF\setupapi.dev.log.
/// Each install is a section like:
///   >>>  [Device Install (DiInstallDevice) - PCI\VEN_10DE&amp;DEV_1E84...]
///   >>>  Section start 2026/11/26 00:37:21.104
///        inf:      Provider: NVIDIA
///        inf:      Driver Version: 11/21/2026,32.0.16.2140
///   &lt;&lt;&lt;  [Exit status: SUCCESS]
/// Read-only.
/// </summary>
public static partial class DriverHistory
{
    public static string LogPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF", "setupapi.dev.log");

    private sealed record Install(DateTime When, string DeviceId, string? Provider, string? Version, bool Succeeded);

    public static IReadOnlyList<DriverChange> GetDriverChanges(DateTime since)
    {
        var installs = new List<Install>();
        foreach (string file in LogFilesCovering(since))
        {
            // Windows may be writing to the current log, so open it with sharing allowed.
            // Read line by line so only one line is in memory at a time.
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var text = new StreamReader(stream);
            installs.AddRange(ParseInstalls(ReadLines(text)));
        }
        installs.Sort((a, b) => a.When.CompareTo(b.When)); // oldest first

        var changes = new List<DriverChange>();
        foreach (var install in installs)
        {
            if (install.When < since || install.Version is null) continue;

            // The most recent earlier install on the same device that has a version.
            var previous = installs.LastOrDefault(p =>
                p.When < install.When && p.Version is not null && p.Succeeded &&
                p.DeviceId.Equals(install.DeviceId, StringComparison.OrdinalIgnoreCase));

            string name = DeviceName(install.DeviceId) ?? install.Provider ?? install.DeviceId;
            bool isNvidiaGraphics = install.DeviceId.StartsWith(@"PCI\VEN_10DE", StringComparison.OrdinalIgnoreCase)
                                    && name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
                                    && (name.Contains("GeForce") || name.Contains("RTX") || name.Contains("GTX") || name.Contains("Quadro"));

            changes.Add(new DriverChange(
                install.When, name, install.Provider ?? "unknown maker", install.Version,
                isNvidiaGraphics ? NvidiaVersion.FromWindowsVersion(install.Version) : null,
                previous?.Version,
                isNvidiaGraphics && previous?.Version is not null ? NvidiaVersion.FromWindowsVersion(previous.Version) : null,
                install.Succeeded));
        }

        changes.Sort((a, b) => b.When.CompareTo(a.When)); // newest first
        return changes;
    }

    /// <summary>
    /// When the log gets big, Windows renames it to setupapi.dev.YYYYMMDD_HHMMSS.log and starts a new one.
    /// Returns the files that cover the period since <paramref name="since"/>, plus the one before it
    /// (so we can tell which version a driver had before).
    /// </summary>
    private static IEnumerable<string> LogFilesCovering(DateTime since)
    {
        string folder = Path.GetDirectoryName(LogPath)!;
        if (!Directory.Exists(folder)) return [];

        var archives = Directory.GetFiles(folder, "setupapi.dev.*.log")
            .Select(f => new FileInfo(f))
            .OrderBy(f => f.LastWriteTime)
            .ToList();

        var chosen = archives.Where(f => f.LastWriteTime >= since).Select(f => f.FullName).ToList();
        var lastBefore = archives.LastOrDefault(f => f.LastWriteTime < since);
        if (lastBefore is not null) chosen.Insert(0, lastBefore.FullName);
        if (File.Exists(LogPath)) chosen.Add(LogPath);
        return chosen;
    }

    private static IEnumerable<string> ReadLines(StreamReader reader)
    {
        while (reader.ReadLine() is { } line) yield return line;
    }

    /// <summary>Walks the log once, line by line, collecting each device-install section.</summary>
    private static List<Install> ParseInstalls(IEnumerable<string> lines)
    {
        var result = new List<Install>();
        string previous = "";

        // The section being read right now (null when we're outside a device-install section).
        DateTime when = default;
        string? deviceId = null, provider = null, version = null;

        void Finish(bool succeeded)
        {
            if (deviceId is not null) result.Add(new Install(when, deviceId, provider, version, succeeded));
            deviceId = provider = version = null;
        }

        foreach (string line in lines)
        {
            var start = SectionStartRegex().Match(line);
            if (start.Success)
            {
                Finish(succeeded: false); // the previous section never reported an end
                var header = DeviceInstallHeaderRegex().Match(previous);
                if (header.Success && DateTime.TryParseExact(start.Groups[1].Value, "yyyy/MM/dd HH:mm:ss",
                        CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var t))
                {
                    when = t;
                    deviceId = header.Groups[1].Value.Trim();
                }
            }
            else if (deviceId is not null)
            {
                if (provider is null && ProviderRegex().Match(line) is { Success: true } p) provider = p.Groups[1].Value.Trim();
                if (version is null && VersionRegex().Match(line) is { Success: true } v) version = v.Groups[1].Value.Trim();
                if (line.StartsWith("<<<  [Exit status:"))
                    Finish(line.Contains("SUCCESS", StringComparison.OrdinalIgnoreCase));
            }
            previous = line;
        }
        Finish(succeeded: false);
        return result;
    }

    /// <summary>The device's name as Device Manager shows it, from the registry.</summary>
    private static string? DeviceName(string deviceId)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\" + deviceId);
            string? raw = key?.GetValue("FriendlyName") as string ?? key?.GetValue("DeviceDesc") as string;
            if (raw is null) return null;
            // Values can look like "@oem56.inf,%nvidia_dev%;NVIDIA GeForce RTX 2070 SUPER": keep the part after ';'.
            int semicolon = raw.LastIndexOf(';');
            return semicolon >= 0 ? raw[(semicolon + 1)..] : raw;
        }
        catch (System.Security.SecurityException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    [GeneratedRegex(@"^>>>\s+Section start (\d{4}/\d\d/\d\d \d\d:\d\d:\d\d)")]
    private static partial Regex SectionStartRegex();

    // Installs onto a real device; the part after " - " is the device ID.
    [GeneratedRegex(@"^>>>\s+\[Device Install \((?:DiInstallDevice|Hardware initiated|Install Windows Update driver|UpdateDriverForPlugAndPlayDevices)[^)]*\) - ([^\]]+)\]")]
    private static partial Regex DeviceInstallHeaderRegex();

    [GeneratedRegex(@"inf:\s+Provider:\s+(.+)$")]
    private static partial Regex ProviderRegex();

    // "Driver Version: 11/21/2026,32.0.16.2140" -> "32.0.16.2140"
    [GeneratedRegex(@"Driver Version:\s+[^,]*,\s*(\S+)")]
    private static partial Regex VersionRegex();
}
