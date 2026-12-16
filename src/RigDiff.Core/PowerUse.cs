using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Xml;
using System.Xml.Linq;

namespace RigDiff.Core;

/// <summary>A graphics card's power draw right now, from NVIDIA's own tool. Busy: the card's own load, 0-100%.</summary>
public sealed record GpuPowerReading(string Name, double Watts, int Busy);

/// <summary>The battery right now: plugged in or not, charge in percent, and how fast it empties (milliwatts) where Windows reports it.</summary>
public sealed record BatteryNow(bool PluggedIn, int? Percent, int? DischargeMW, long? RemainingMWh);

/// <summary>Light readings the service takes every 10 minutes (never while a game runs).</summary>
public static class PowerReadings
{
    /// <summary>Below this load the graphics card counts as idle (desktop, browsing, video).</summary>
    public const int IdleBusy = 15;

    /// <summary>Memory in use by the whole PC right now, in bytes (what Task Manager shows as "In use").</summary>
    public static long? MemoryInUse()
    {
        var m = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        return GlobalMemoryStatusEx(ref m) ? (long)(m.TotalPhys - m.AvailPhys) : null;
    }

    /// <summary>NVIDIA graphics cards' power draw now (nvidia-smi, installed with the driver). Empty if none.</summary>
    public static IReadOnlyList<GpuPowerReading> Gpus()
    {
        string? smi = GpuLimitsReader.ToolPath();
        if (smi is null) return [];
        try
        {
            using var p = Process.Start(new ProcessStartInfo(smi, "--query-gpu=name,power.draw,utilization.gpu --format=csv,noheader,nounits")
            { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!;
            string output = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(10000)) { p.Kill(); return []; }
            var list = new List<GpuPowerReading>();
            foreach (string line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var f = line.Split(',', StringSplitOptions.TrimEntries);
                if (f.Length >= 3 && double.TryParse(f[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double w)
                    && int.TryParse(f[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int busy))
                    list.Add(new GpuPowerReading(f[0], w, busy));
            }
            return list;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { return []; }
    }

    /// <summary>The battery now; null on PCs without one. The rate comes from Windows' battery driver (root\wmi BatteryStatus).</summary>
    public static BatteryNow? Battery()
    {
        if (!PowerSettings.HasBattery()) return null;
        bool plugged = !PowerSettings.OnBattery();
        int? percent = PowerSettings.BatteryPercent();
        int? rate = null; long? remaining = null;
        try
        {
            Type? locatorType = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
            if (locatorType is not null)
            {
                dynamic locator = Activator.CreateInstance(locatorType)!;
                dynamic service = locator.ConnectServer(".", @"root\wmi");
                dynamic rows = service.ExecQuery("SELECT DischargeRate, RemainingCapacity FROM BatteryStatus");
                int count = rows.Count;
                for (int i = 0; i < count; i++)
                {
                    dynamic row = rows.ItemIndex(i);
                    if (long.TryParse(Convert.ToString(row.Properties_.Item("DischargeRate").Value, CultureInfo.InvariantCulture), out long d) && d > 0) rate = (rate ?? 0) + (int)d;
                    if (long.TryParse(Convert.ToString(row.Properties_.Item("RemainingCapacity").Value, CultureInfo.InvariantCulture), out long r) && r > 0) remaining = (remaining ?? 0) + r;
                }
            }
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException or InvalidCastException
                                      or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
        return new BatteryNow(plugged, percent, plugged ? null : rate, remaining);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);
}

/// <summary>One day (or, further back, one week) of battery use as Windows recorded it.</summary>
/// <param name="ActiveDc">Time in use on battery; ActiveDcMWh: battery energy used in that time.</param>
/// <param name="SleepDc">Time asleep (modern standby) on battery; SleepDcMWh: battery energy used asleep.</param>
public sealed record BatteryDay(DateTime Start, DateTime End, long DesignMWh, long FullMWh, int Cycles,
    TimeSpan ActiveDc, long ActiveDcMWh, TimeSpan SleepDc, long SleepDcMWh)
{
    /// <summary>Average battery power used while in use on battery, in milliwatts; null without enough time.</summary>
    public double? ActiveMW => ActiveDc.TotalMinutes >= 30 && ActiveDcMWh > 0 ? ActiveDcMWh / ActiveDc.TotalHours : null;
    public double? SleepMW => SleepDc.TotalMinutes >= 60 && SleepDcMWh > 0 ? SleepDcMWh / SleepDc.TotalHours : null;
}

/// <summary>One period from Windows' recent battery use: in use or asleep, plugged in or not, and the charge at its start.</summary>
public sealed record BatteryUse(DateTime Start, TimeSpan Duration, bool PluggedIn, string State, long ChargeMWh, long FullMWh);

/// <summary>One battery: how much it holds now vs when new, and how many times it was charged.</summary>
public sealed record BatteryPack(long DesignMWh, long FullMWh, int? Cycles, string? Chemistry)
{
    /// <summary>How much of its original capacity is left, in percent.</summary>
    public double? HealthPercent => DesignMWh > 0 && FullMWh > 0 ? FullMWh * 100.0 / DesignMWh : null;
}

/// <summary>What Windows' battery report says (laptops and tablets). Nothing that identifies the PC or battery is kept.</summary>
public sealed record BatteryReport(IReadOnlyList<BatteryPack> Packs, IReadOnlyList<BatteryDay> Days, IReadOnlyList<BatteryUse> Recent);

/// <summary>
/// Windows' battery report (powercfg /batteryreport), read as data: daily battery use on battery and asleep, the
/// battery's capacity over months, and its recent use. Windows keeps this history from before Diff was installed, so
/// updates can be compared at once. The report also holds the PC's name and the battery's serial number: those are never read or kept;
/// the temporary file is deleted at once.
/// </summary>
public static class BatteryReports
{
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/battery/2012";

    /// <summary>Runs Windows' battery report for the last <paramref name="days"/> days; null on PCs without a battery.</summary>
    public static BatteryReport? Read(int days = 30)
    {
        if (!PowerSettings.HasBattery()) return null;
        string file = Path.Combine(Path.GetTempPath(), $"RigDiff-battery-{Guid.NewGuid():N}.xml");
        try
        {
            using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "powercfg.exe"),
                $"/batteryreport /xml /duration {days} /output \"{file}\"")
            { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!;
            p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(30000)) { p.Kill(); return null; }
            if (!File.Exists(file)) return null;
            return Parse(XDocument.Load(file));
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or XmlException)
        {
            return null;
        }
        finally { try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    /// <summary>The parts of the report Diff uses (tests use this with sample reports).</summary>
    public static BatteryReport Parse(XDocument doc)
    {
        var root = doc.Root!;
        var packs = root.Element(Ns + "Batteries")?.Elements(Ns + "Battery").Select(b => new BatteryPack(
            Long(b.Element(Ns + "DesignCapacity")?.Value), Long(b.Element(Ns + "FullChargeCapacity")?.Value),
            b.Element(Ns + "CycleCount")?.Value is string c && int.TryParse(c, out int n) && n > 0 ? n : null,
            b.Element(Ns + "Chemistry")?.Value)).Where(b => b.DesignMWh > 0).ToList() ?? [];

        var days = root.Element(Ns + "History")?.Elements(Ns + "HistoryEntry").Select(h => new BatteryDay(
            Time(h, "LocalStartDate"), Time(h, "LocalEndDate"),
            Long((string?)h.Attribute("DesignCapacity")), Long((string?)h.Attribute("FullChargeCapacity")),
            (int)Long((string?)h.Attribute("CycleCount")),
            Span(h, "ActiveDcTime"), Long((string?)h.Attribute("ActiveDcEnergy")),
            Span(h, "CsDcTime"), Long((string?)h.Attribute("CsDcEnergy")))).ToList() ?? [];

        var recent = root.Element(Ns + "RecentUsage")?.Elements(Ns + "UsageEntry").Select(u => new BatteryUse(
            Time(u, "LocalTimestamp"), TimeSpan.FromTicks(Long((string?)u.Attribute("Duration"))),
            (string?)u.Attribute("Ac") == "1", (string?)u.Attribute("EntryType") ?? "",
            Long((string?)u.Attribute("ChargeCapacity")), Long((string?)u.Attribute("FullChargeCapacity")))).ToList() ?? [];

        return new BatteryReport(packs, days, recent);
    }

    /// <summary>
    /// Battery used during each sleep on battery (classic sleep, where Windows' daily figures don't count it):
    /// the charge when it went to sleep vs when it woke. Only sleeps of an hour or more.
    /// </summary>
    public static IReadOnlyList<(DateTime Start, TimeSpan Length, long UsedMWh)> SleepsOnBattery(IReadOnlyList<BatteryUse> recent)
    {
        var list = new List<(DateTime, TimeSpan, long)>();
        for (int i = 0; i + 1 < recent.Count; i++)
        {
            var s = recent[i];
            if (s.State != "Suspend" || s.PluggedIn || recent[i + 1].PluggedIn || s.Duration < TimeSpan.FromHours(1)) continue;
            long used = s.ChargeMWh - recent[i + 1].ChargeMWh;
            if (used >= 0 && s.ChargeMWh > 0) list.Add((s.Start, s.Duration, used));
        }
        return list;
    }

    private static long Long(string? s) => long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long v) ? v : 0;
    private static DateTime Time(XElement e, string name) =>
        DateTime.TryParse((string?)e.Attribute(name), CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : DateTime.MinValue;
    private static TimeSpan Span(XElement e, string name)
    {
        try { return (string?)e.Attribute(name) is string s ? XmlConvert.ToTimeSpan(s) : TimeSpan.Zero; }
        catch (FormatException) { return TimeSpan.Zero; }
    }
}

/// <summary>The PC woke from sleep: when it went to sleep, when it woke, and what woke it (as Windows recorded it).</summary>
public sealed record WakeUp(DateTime SleptAt, DateTime WokeAt, string Source);

/// <summary>Sleep and wake-ups, from Windows' own event log. Read-only.</summary>
public static class SleepHistory
{
    /// <summary>Each wake from sleep since <paramref name="since"/>, oldest first.</summary>
    public static IReadOnlyList<WakeUp> Read(DateTime since)
    {
        var list = new List<WakeUp>();
        string time = since.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        var query = new EventLogQuery("System", PathType.LogName,
            $"*[System[Provider[@Name='Microsoft-Windows-Power-Troubleshooter'] and EventID=1 and TimeCreated[@SystemTime>='{time}']]]");
        try
        {
            using var reader = new EventLogReader(query);
            for (EventRecord? e = reader.ReadEvent(); e is not null; e = reader.ReadEvent())
                using (e)
                {
                    var data = XDocument.Parse(e.ToXml()).Descendants().Where(d => d.Name.LocalName == "Data")
                        .ToDictionary(d => (string?)d.Attribute("Name") ?? "", d => d.Value);
                    if (!DateTime.TryParse(data.GetValueOrDefault("SleepTime"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var slept)
                        || !DateTime.TryParse(data.GetValueOrDefault("WakeTime"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var woke))
                        continue;
                    list.Add(new WakeUp(slept.ToLocalTime(), woke.ToLocalTime(), Source(data.GetValueOrDefault("WakeSourceText"), data.GetValueOrDefault("WakeTimerOwner"))));
                }
        }
        catch (EventLogException) { }
        return list;
    }

    /// <summary>What woke the PC in plain words; a program by its file name only, never a folder.</summary>
    public static string Source(string? text, string? timerOwner)
    {
        string? owner = string.IsNullOrWhiteSpace(timerOwner) ? null : Path.GetFileName(timerOwner.Trim().Split(' ')[0].TrimEnd(')'));
        if (!string.IsNullOrWhiteSpace(owner)) return Privacy.Scrub($"A timer set by {owner}");
        if (string.IsNullOrWhiteSpace(text) || text.Trim().Equals("Unknown", StringComparison.OrdinalIgnoreCase)) return "Not recorded by Windows";
        string t = text.Trim();
        if (t.StartsWith("Device -", StringComparison.OrdinalIgnoreCase)) t = t["Device -".Length..].Trim();
        return Privacy.Scrub(t.Contains('\\') ? Path.GetFileName(t) : t);
    }
}
