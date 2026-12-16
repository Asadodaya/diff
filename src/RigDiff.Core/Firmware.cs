using System.Diagnostics.Eventing.Reader;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace RigDiff.Core;

/// <summary>
/// The motherboard's firmware (BIOS) and the settings a BIOS update often resets.
/// Null fields = not reported. No serial numbers are read.
/// </summary>
/// <param name="MemoryMTs">Speed the memory runs at now (MT/s); with several sticks, the slowest.</param>
/// <param name="MemoryRatedMTs">Speed the memory is rated for, as the sticks report it; with several, the slowest.</param>
/// <param name="VirtualizationOn">Processor virtualization (AMD SVM / Intel VT-x) switched on in the BIOS.</param>
public sealed record FirmwareInfo(
    string? Board,
    string? BiosVendor,
    string? BiosVersion,
    string? BiosDate,
    bool? SecureBootOn,
    bool? VirtualizationOn,
    int? MemoryMTs,
    int? MemoryRatedMTs)
{
    /// <summary>Memory speed now as a share of its rated speed (below 1 = running slower, e.g. XMP/EXPO switched off).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public double? MemoryShareOfRated => MemoryMTs is int m && MemoryRatedMTs is int r && r > 0 ? (double)m / r : null;
}

/// <summary>Reads the BIOS version and key settings. Read-only; registry and Windows' hardware information (WMI).</summary>
public static partial class FirmwareReader
{
    public static FirmwareInfo Read()
    {
        using var bios = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
        string? Text(string name) => (bios?.GetValue(name) as string)?.Trim();
        string? board = string.Join(" ", new[] { Text("BaseBoardManufacturer"), Text("BaseBoardProduct") }
            .Where(s => !string.IsNullOrEmpty(s)));
        board = string.IsNullOrWhiteSpace(board) ? null : board.Replace(" Technology Co., Ltd.", "").Replace(" Co., Ltd.", "");

        bool? secureBoot = null;
        using (var sb = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State"))
            if (sb?.GetValue("UEFISecureBootEnabled") is int v) secureBoot = v == 1;

        bool? virtualization = null;
        int? memNow = null, memRated = null;
        try
        {
            Type? locatorType = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
            if (locatorType is not null)
            {
                dynamic locator = Activator.CreateInstance(locatorType)!;
                dynamic wmi = locator.ConnectServer(".", @"root\cimv2");
                // Read result lists item by item (works with every Windows version; see DriveHealth).
                dynamic cpus = wmi.ExecQuery("SELECT VirtualizationFirmwareEnabled FROM Win32_Processor");
                for (int i = 0; i < (int)cpus.Count; i++)
                {
                    object? value = cpus.ItemIndex(i).Properties_.Item("VirtualizationFirmwareEnabled").Value;
                    if (value is bool b) virtualization = b;
                }
                dynamic sticks = wmi.ExecQuery("SELECT Speed, ConfiguredClockSpeed FROM Win32_PhysicalMemory");
                for (int i = 0; i < (int)sticks.Count; i++)
                {
                    dynamic stick = sticks.ItemIndex(i);
                    if (ToInt((object?)stick.Properties_.Item("ConfiguredClockSpeed").Value) is int now and > 0)
                        memNow = memNow is int a ? Math.Min(a, now) : now;
                    if (ToInt((object?)stick.Properties_.Item("Speed").Value) is int rated and > 0)
                        memRated = memRated is int r ? Math.Min(r, rated) : rated;
                }
            }
        }
        catch (System.Runtime.InteropServices.COMException) { }

        // "11/17/2026" (as the BIOS stores it) -> "17 Nov 2026"
        string? date = Text("BIOSReleaseDate");
        if (DateTime.TryParseExact(date, "MM/dd/yyyy", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var d))
            date = d.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture);

        return new FirmwareInfo(board, Text("BIOSVendor"), Text("BIOSVersion"), date,
            secureBoot, virtualization, memNow, memRated);
    }

    private static int? ToInt(object? value) => value is null ? null : int.TryParse(value.ToString(), out int i) ? i : null;

    /// <summary>
    /// BIOS updates, from Windows' security-chip (TPM) records: at each start Windows notes the firmware
    /// version (Microsoft-Windows-TPM-WMI). A change between two starts = a BIOS update; its time is the first
    /// start with the new version (the update itself happened shortly before, outside Windows).
    /// </summary>
    public static IReadOnlyList<UpdateEvent> History(DateTime since)
    {
        var seen = new List<(DateTime When, string Version)>();
        try
        {
            string query = "*[System[Provider[@Name='Microsoft-Windows-TPM-WMI']]]";
            using var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName, query));
            for (EventRecord? r = reader.ReadEvent(); r is not null; r = reader.ReadEvent())
            {
                using (r)
                {
                    if (r.TimeCreated is not DateTime when) continue;
                    string? message = null;
                    try { message = r.FormatDescription(); } catch (EventLogException) { }
                    if (message is not null && VersionRegex().Match(message) is { Success: true } m)
                        seen.Add((when, m.Groups[1].Value.Trim()));
                }
            }
        }
        catch (EventLogException) { return []; }

        string board = Read().Board ?? "motherboard";
        var updates = new List<UpdateEvent>();
        string? current = null;
        foreach (var (when, version) in seen.OrderBy(s => s.When))
        {
            if (current is not null && version != current && when >= since)
                updates.Add(new UpdateEvent(when, true, UpdateKind.Firmware, $"BIOS ({board})", current, version, true,
                    Package: $"BIOS {board}"));
            current = version;
        }
        return updates;
    }

    [GeneratedRegex(@"FirmwareVersion:\s*([^;,\r\n]+)")]
    private static partial Regex VersionRegex();
}
