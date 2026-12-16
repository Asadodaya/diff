namespace RigDiff.Core;

/// <summary>What a drive reports about its own health.</summary>
/// <param name="Status">Windows' overall verdict: "Healthy", "Warning", "Unhealthy" or "Unknown".</param>
/// <param name="Connection">How it's connected, e.g. "NVMe", "SATA", "USB".</param>
/// <param name="LifeUsedPercent">Share of its rated life the drive says it has used (SSDs). Null if not reported or not administrator.</param>
/// <param name="TemperatureC">Temperature now, in °C.</param>
/// <param name="TemperatureMaxC">Highest temperature the drive has recorded, in °C.</param>
/// <param name="PowerOnHours">Hours the drive has been powered on in its life.</param>
public sealed record DriveHealthInfo(
    string DeviceId,
    string Name,
    string Kind,
    string Connection,
    string Status,
    int? LifeUsedPercent,
    int? TemperatureC,
    int? TemperatureMaxC,
    long? PowerOnHours);

/// <summary>Result of reading drive health.</summary>
/// <param name="CountersAvailable">False if Windows refused the detailed counters (needs administrator).</param>
public sealed record DriveHealthResult(IReadOnlyList<DriveHealthInfo> Drives, bool CountersAvailable);

/// <summary>
/// Reads drive health from Windows' storage information (WMI namespace root\Microsoft\Windows\Storage),
/// the same source as Get-PhysicalDisk and Get-StorageReliabilityCounter in tools/ssd-check.ps1.
/// Uses Windows' built-in WMI scripting component, so no extra package is needed. Read-only.
/// Never reads serial numbers.
/// </summary>
public static class DriveHealth
{
    private const string Namespace = @"root\Microsoft\Windows\Storage";

    public static DriveHealthResult Read()
    {
        Type? locatorType = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
        if (locatorType is null) return new DriveHealthResult([], false);

        dynamic locator = Activator.CreateInstance(locatorType)!;
        dynamic service = locator.ConnectServer(".", Namespace);

        // 1. The drives (available without administrator rights).
        var disks = new List<(string DeviceId, string ObjectId, string Name, string Kind, string Connection, string Status)>();
        IEnumerable<object> diskList = Items(service.ExecQuery(
            "SELECT ObjectId, DeviceId, FriendlyName, MediaType, BusType, HealthStatus FROM MSFT_PhysicalDisk"));
        foreach (object disk in diskList)
        {
            disks.Add((
                Text(disk, "DeviceId") ?? "?",
                Text(disk, "ObjectId") ?? "",
                Text(disk, "FriendlyName") ?? "Drive",
                MediaTypeName(Number(disk, "MediaType")),
                BusTypeName(Number(disk, "BusType")),
                HealthName(Number(disk, "HealthStatus"))));
        }

        // 2. Each drive's reliability counters (Windows only gives these to administrators).
        var drives = new List<DriveHealthInfo>();
        bool countersAvailable = true;
        foreach (var d in disks)
        {
            object? counter = null;
            if (countersAvailable)
            {
                try
                {
                    string objectId = d.ObjectId.Replace(@"\", @"\\").Replace("\"", "\\\"");
                    IEnumerable<object> found = Items(service.ExecQuery(
                        $"ASSOCIATORS OF {{MSFT_PhysicalDisk.ObjectId=\"{objectId}\"}} " +
                        "WHERE ResultClass = MSFT_StorageReliabilityCounter"));
                    counter = found.FirstOrDefault();
                }
                catch (System.Runtime.InteropServices.COMException)
                {
                    countersAvailable = false; // "access denied" when not running as administrator
                }
            }

            drives.Add(new DriveHealthInfo(d.DeviceId, d.Name, d.Kind, d.Connection, d.Status,
                counter is null ? null : (int?)Number(counter, "Wear"),
                counter is null ? null : PositiveOrNull(Number(counter, "Temperature")),
                counter is null ? null : PositiveOrNull(Number(counter, "TemperatureMax")),
                counter is null ? null : Number(counter, "PowerOnHours")));
        }

        // Without administrator rights Windows usually returns no counters at all, rather than an error.
        bool anyCounters = drives.Any(d => d.LifeUsedPercent is not null || d.TemperatureC is not null || d.PowerOnHours is not null);
        return new DriveHealthResult(drives.OrderBy(d => d.DeviceId).ToList(), countersAvailable && anyCounters);
    }

    /// <summary>Goes through a WMI result list by position (works with every Windows version).</summary>
    private static IEnumerable<object> Items(object objectSet)
    {
        dynamic set = objectSet;
        int count = set.Count;
        var items = new List<object>(count);
        for (int i = 0; i < count; i++)
            items.Add((object)set.ItemIndex(i));
        return items;
    }

    private static object? Value(object wmiObject, string property)
    {
        dynamic o = wmiObject;
        try { return (object?)o.Properties_.Item(property).Value; }
        catch (System.Runtime.InteropServices.COMException) { return null; }
    }

    private static string? Text(object wmiObject, string property) => Value(wmiObject, property)?.ToString();

    private static long? Number(object wmiObject, string property) =>
        Value(wmiObject, property) is { } v && long.TryParse(v.ToString(), out long n) ? n : null;

    private static int? PositiveOrNull(long? n) => n is > 0 ? (int)n : null;

    private static string MediaTypeName(long? code) => code switch { 3 => "HDD", 4 => "SSD", 5 => "SCM", _ => "drive" };

    private static string HealthName(long? code) => code switch
    {
        0 => "Healthy", 1 => "Warning", 2 => "Unhealthy", _ => "Unknown"
    };

    private static string BusTypeName(long? code) => code switch
    {
        1 => "SCSI", 3 => "ATA", 7 => "USB", 8 => "RAID", 10 => "SAS", 11 => "SATA",
        12 => "SD card", 13 => "MMC", 15 => "File-backed", 16 => "Storage Spaces", 17 => "NVMe", 18 => "SCM", 19 => "UFS",
        _ => "other"
    };
}
