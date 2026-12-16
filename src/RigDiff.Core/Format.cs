namespace RigDiff.Core;

/// <summary>Shared wording helpers so every part of RigDiff shows numbers the same way.</summary>
public static class Format
{
    public const double KB = 1024, MB = 1024 * KB, GB = 1024 * MB;

    /// <summary>
    /// Some apps put their version in their name ("NVIDIA Graphics Driver 621.40"). Returns the name without it
    /// ("NVIDIA Graphics Driver"), so versions aren't shown twice and an update isn't mistaken for a different app.
    /// </summary>
    public static string NameWithoutVersion(string name, string? version)
    {
        if (string.IsNullOrEmpty(version)) return name;
        int at = name.IndexOf(version, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return name;
        string without = (name[..at] + name[(at + version.Length)..]).Replace("  ", " ").Trim(' ', '-', '(', ')');
        return without.Length > 0 ? without : name;
    }

    /// <summary>Same style as ssd-check.ps1: GB with 2 decimals, MB with 1, KB with none.</summary>
    /// <summary>A length of time in words: "50 seconds", "12 minutes", "1 hour 30 minutes".</summary>
    public static string Duration(TimeSpan t)
    {
        if (t.TotalMinutes < 1) return $"{Math.Max(1, (int)Math.Round(t.TotalSeconds))} seconds";
        int minutes = (int)Math.Round(t.TotalMinutes);
        if (minutes < 60) return minutes == 1 ? "1 minute" : $"{minutes} minutes";
        int h = minutes / 60, m = minutes % 60;
        string hours = h == 1 ? "1 hour" : $"{h} hours";
        return m == 0 ? hours : $"{hours} {m} minute{(m == 1 ? "" : "s")}";
    }

    public static string Size(double bytes) =>
        bytes >= GB ? $"{bytes / GB:N2} GB"
        : bytes >= MB ? $"{bytes / MB:N1} MB"
        : bytes > 0 && bytes < 512 ? "<1 KB" // something, but less than would round to 1 KB
        : $"{bytes / KB:N0} KB";
}
