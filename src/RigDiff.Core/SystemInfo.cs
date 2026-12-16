using Microsoft.Win32;

namespace RigDiff.Core;

/// <summary>Windows edition and version, e.g. "Windows 11 Pro", "25H2", build "26300.1234".</summary>
public sealed record WindowsInfo(string Name, string? DisplayVersion, string Build);

/// <summary>One graphics card and its driver.</summary>
/// <param name="DriverVersion">The version as Windows stores it, e.g. "32.0.16.2140".</param>
/// <param name="FriendlyVersion">The version people know, e.g. "621.40" for NVIDIA. Null if unknown.</param>
public sealed record GraphicsCard(string Name, string Vendor, string DriverVersion, string? FriendlyVersion, string? DriverDate);

/// <summary>
/// Reads basic facts about the PC. Read-only: nothing here changes the system.
/// Uses the Windows registry (built in, no extra packages).
/// </summary>
public static class SystemInfo
{
    private const string WindowsKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";

    // Windows keeps one registry folder per display adapter under this "device class" key.
    private const string DisplayClassKey = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";

    public static WindowsInfo GetWindows()
    {
        using var key = Registry.LocalMachine.OpenSubKey(WindowsKey);
        string productName = key?.GetValue("ProductName") as string ?? "Windows";
        string? displayVersion = key?.GetValue("DisplayVersion") as string;
        string buildText = key?.GetValue("CurrentBuildNumber") as string ?? "?";
        string build = key?.GetValue("UBR") is int ubr ? $"{buildText}.{ubr}" : buildText;

        // Windows 11 still says "Windows 10" in this registry value; builds 22000 and up are Windows 11.
        if (int.TryParse(buildText, out int buildNumber) && buildNumber >= 22000)
            productName = productName.Replace("Windows 10", "Windows 11");

        return new WindowsInfo(productName, displayVersion, build);
    }

    public static IReadOnlyList<GraphicsCard> GetGraphicsCards()
    {
        var cards = new List<GraphicsCard>();
        using var classKey = Registry.LocalMachine.OpenSubKey(DisplayClassKey);
        if (classKey is null) return cards;

        foreach (string subName in classKey.GetSubKeyNames())
        {
            if (!int.TryParse(subName, out _)) continue; // only "0000", "0001", ...
            try
            {
                using var adapter = classKey.OpenSubKey(subName);
                string? name = adapter?.GetValue("DriverDesc") as string;
                string? version = adapter?.GetValue("DriverVersion") as string;
                if (name is null || version is null) continue;

                string vendor = adapter?.GetValue("ProviderName") as string ?? "";
                string? date = ReadableDate(adapter?.GetValue("DriverDate") as string);
                bool isNvidia = name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
                             || vendor.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase);

                // Skip Windows' placeholder adapters (e.g. Remote Desktop, Basic Display).
                if (vendor.Equals("Microsoft", StringComparison.OrdinalIgnoreCase) && !isNvidia) continue;

                cards.Add(new GraphicsCard(name, vendor, version,
                    isNvidia ? NvidiaVersion.FromWindowsVersion(version) : null, date));
            }
            catch (System.Security.SecurityException)
            {
                // Some adapter folders are protected; skip them.
            }
        }
        return cards;
    }

    // Windows stores driver dates as month-day-year ("11-21-2026"); show "21 Nov 2026".
    private static string? ReadableDate(string? raw)
    {
        if (raw is null) return null;
        return DateTime.TryParseExact(raw, "M-d-yyyy", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var d)
            ? d.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture)
            : raw;
    }
}

public static class NvidiaVersion
{
    /// <summary>
    /// Converts the Windows driver version to the NVIDIA version people know:
    /// "32.0.16.2140" → digits "320162140" → last five "62140" → "621.40".
    /// Same rule as tools/ssd-check.ps1. Returns null if the text doesn't fit.
    /// </summary>
    public static string? FromWindowsVersion(string windowsVersion)
    {
        string digits = new(windowsVersion.Where(char.IsDigit).ToArray());
        if (digits.Length < 5) return null;
        string last5 = digits[^5..];
        return $"{last5[..3]}.{last5[3..]}";
    }
}
