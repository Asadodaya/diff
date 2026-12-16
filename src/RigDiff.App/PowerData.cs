using System.Globalization;
using RigDiff.Core;

namespace RigDiff.App;

/// <summary>
/// Memory and power (founder, Dec 15, 2026: "everything related to battery and power consumption"): the Power screen,
/// and each update's before and after for memory, graphics card power at idle, battery use and wake-ups.
/// Facts only, as measured: what changed, by how much, since when. Never why.
/// </summary>
internal sealed class PowerData
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private const double GB = 1024d * 1024 * 1024;

    /// <summary>One before/after line. Dir: "up", "down" or "same"; null values mean "not measured".</summary>
    public sealed record Line(string What, string Before, string After, string Change, string Dir, string Note);

    private readonly List<(DateTime Day, string What, int Samples, double Average)> _days;
    private readonly IReadOnlyList<BatteryDay> _battery;
    private readonly IReadOnlyList<WakeUp> _wakes;
    private readonly IReadOnlyList<AppDay> _appDays;
    private readonly DateTime _firstWakeRecord;

    private PowerData(Database db)
    {
        _days = db.PowerDays(DateTime.Now.AddDays(-400)).ToList();
        _battery = db.BatteryDays(DateTime.Now.AddDays(-400));
        _wakes = db.WakeUps(DateTime.Now.AddDays(-400));
        _appDays = db.AppDaysSince(DateTime.Now.AddDays(-60));
        // Wake-ups are read from Windows' event log back to 90 days before the first read.
        _firstWakeRecord = _days.Count > 0 ? _days.Min(d => d.Day).AddDays(-90) : DateTime.Now.Date;
    }

    public static PowerData Load(Database db) => new(db);

    // --- One update's before and after ------------------------------------------------------------------------------

    /// <summary>
    /// The 7 days before the update vs the days since (up to 7), the update's own day left out of both. Shown only
    /// with at least 2 days before and 1 after. Other updates in the same days can also explain a change.
    /// </summary>
    public object ForUpdate(UpdateEvent u, IReadOnlyCollection<string> ownApps, int othersNear)
    {
        DateTime d = u.When.Date;
        bool Before(DateTime day) => day >= d.AddDays(-7) && day < d;
        bool After(DateTime day) => day > d && day <= d.AddDays(7) && day < DateTime.Now.Date.AddDays(1);
        var lines = new List<Line>();
        var missing = new List<string>();

        void Daily(string what, string label, string missingLabel, Func<double, string> say, string note)
        {
            var b = _days.Where(x => x.What == what && Before(x.Day) && x.Samples >= 3).Select(x => x.Average).ToList();
            var a = _days.Where(x => x.What == what && After(x.Day) && x.Samples >= 3).Select(x => x.Average).ToList();
            if (b.Count >= 2 && a.Count >= 1) lines.Add(Compare(label, b.Average(), a.Average(), say, note));
            else missing.Add(missingLabel);
        }

        // Every app's typical memory added up, per day: Diff's own records, kept since step 6c (Dec 2026).
        var allB = MemoryByDay().Where(x => Before(x.Day)).Select(x => x.Bytes).ToList();
        var allA = MemoryByDay().Where(x => After(x.Day)).Select(x => x.Bytes).ToList();
        if (allB.Count >= 2 && allA.Count >= 1)
            lines.Add(Compare("Memory used by all apps", Median(allB), Median(allA), v => $"{v / GB:0.0} GB",
                "Every app's typical memory added up, per day, from Diff's looks every 10 minutes while no game ran."));
        else missing.Add("memory used by all apps");

        // The update's own apps: the same daily records as its score.
        var mine = _appDays.Where(x => ownApps.Contains(x.App, StringComparer.OrdinalIgnoreCase)).ToList();
        var ob = mine.Where(x => Before(x.Day)).GroupBy(x => x.Day).Select(g => (double)g.Sum(x => x.MemoryMedian)).ToList();
        var oa = mine.Where(x => After(x.Day)).GroupBy(x => x.Day).Select(g => (double)g.Sum(x => x.MemoryMedian)).ToList();
        if (ownApps.Count > 0)
        {
            if (ob.Count >= 2 && oa.Count >= 1)
                lines.Add(Compare("Memory, its own apps", Median(ob), Median(oa), v => Format.Size(v), string.Join(", ", ownApps.Take(3)) + (ownApps.Count > 3 ? " and others" : "") + "."));
            else missing.Add("memory of its own apps");
        }

        Daily("gpu_idle_w", "Graphics card power at idle", "graphics card power at idle", v => $"{v:0} W", "Its power draw when it was less than 15% busy (desktop, browsing, videos), from NVIDIA's own tool.");

        // Laptops: Windows' own battery history, so this works for updates from before Diff was installed too.
        if (_battery.Count > 0)
        {
            var days = _battery.Where(x => x.End - x.Start <= TimeSpan.FromDays(1.1)).ToList();
            var bd = days.Where(x => Before(x.Start.Date)).ToList();
            var ad = days.Where(x => After(x.Start.Date)).ToList();
            double? Rate(List<BatteryDay> l, bool asleep)
            {
                double hours = l.Sum(x => (asleep ? x.SleepDc : x.ActiveDc).TotalHours);
                double used = l.Sum(x => (double)(asleep ? x.SleepDcMWh : x.ActiveDcMWh));
                return hours >= (asleep ? 2 : 1) && used > 0 ? used / hours : null;
            }
            long full = _battery.Where(x => x.FullMWh > 0).Select(x => x.FullMWh).LastOrDefault();
            string Battery(double mw) => full > 0 ? $"{mw / 1000:0.0} W ({mw / full * 100:0.#}% of a full battery an hour)" : $"{mw / 1000:0.0} W";
            if (Rate(bd, false) is double b1 && Rate(ad, false) is double a1)
                lines.Add(Compare("Battery use while in use", b1, a1, Battery, "Windows' own battery history, time on battery only."));
            else missing.Add("battery use while in use");
            if (Rate(bd, true) is double b2 && Rate(ad, true) is double a2)
                lines.Add(Compare("Battery use while asleep", b2, a2, Battery, "Windows' own battery history, time asleep on battery only."));
            else missing.Add("battery use while asleep");
        }

        // Wake-ups from sleep a day (only where Diff has the event log for the whole period).
        if (d.AddDays(-7) >= _firstWakeRecord && _wakes.Count > 0)
        {
            int daysAfter = Math.Min(7, (int)(DateTime.Now.Date - d).TotalDays);
            if (daysAfter >= 1)
            {
                double wb = _wakes.Count(w => Before(w.WokeAt.Date)) / 7.0;
                double wa = _wakes.Count(w => After(w.WokeAt.Date)) / (double)daysAfter;
                if (wb > 0 || wa > 0)
                    lines.Add(Compare("Wake-ups from sleep a day", wb, wa, v => v.ToString("0.#", Inv), "From Windows' event log."));
            }
        }

        return new
        {
            lines,
            missing = missing.Count == 0 ? null : $"Not measured for this update yet: {string.Join(", ", missing)}. Needs at least 2 days before and 1 day after.",
            // Whole-PC figures can't be pinned on one update: say what else happened in the same days.
            others = othersNear == 0 ? "No other updates were installed in the same days."
                : $"{othersNear} other update{(othersNear == 1 ? " was" : "s were")} installed in the same days (7 before to 7 after), and how the PC was used also counts. Whole-PC figures can come from any of them.",
        };
    }

    private static Line Compare(string what, double before, double after, Func<double, string> say, string note)
    {
        double change = before > 0 ? (after - before) / before * 100 : 0;
        string dir = before <= 0 ? (after > 0 ? "up" : "same") : Math.Abs(change) < 5 ? "same" : change > 0 ? "up" : "down";
        string text = dir == "same" ? "About the same"
            : before <= 0 ? "New since this update"
            : $"{Math.Abs(change):0}% {(change > 0 ? "more" : "less")} since this update";
        return new Line(what, say(before), say(after), text, dir, note);
    }

    private static double Median(List<double> v) { v.Sort(); return v[v.Count / 2]; }

    /// <summary>Every app's typical memory added up, per day (days with at least an hour of looks).</summary>
    private IEnumerable<(DateTime Day, double Bytes)> MemoryByDay() =>
        _appDays.GroupBy(x => x.Day).Where(g => g.Max(x => x.Samples) >= 6).OrderBy(g => g.Key).Select(g => (g.Key, (double)g.Sum(x => x.MemoryMedian)));

    // --- The Power screen ---------------------------------------------------------------------------------------------

    public object Build(Database db, IReadOnlyList<Database.StoredUpdate> stored)
    {
        var since = DateTime.Now.Date.AddDays(-29);
        object? Series(string what, Func<double, double> scale) => _days.Where(x => x.What == what && x.Day >= since)
            .Select(x => new { day = x.Day.ToString("yyyy-MM-dd", Inv), label = x.Day.ToString("d MMM", Inv), value = Math.Round(scale(x.Average), 1), samples = x.Samples }).ToList();

        // Graphics card: now, and every day's average at idle, with the graphics driver installs marked.
        GpuPowerReading? gpuNow = null;
        try { gpuNow = PowerReadings.Gpus().FirstOrDefault(); } catch (Exception e) when (e is InvalidOperationException) { }
        string[] graphics = gpuNow is null ? ["GeForce", "Radeon", "Arc", "Graphics", "Display"] : [gpuNow.Name, "Display"];
        var drivers = stored.Where(s => s.Update.Kind == UpdateKind.Driver && s.Update.When >= since && s.Update.Succeeded
                && graphics.Any(g => s.Update.Name.Contains(g, StringComparison.OrdinalIgnoreCase)))
            .Select(s => new { day = s.Update.When.ToString("yyyy-MM-dd", Inv), label = s.Update.When.ToString("d MMM", Inv), version = s.Update.ToVersion ?? "", id = s.Id }).ToList();
        var idle = _days.Where(x => x.What == "gpu_idle_w" && x.Day >= since).ToList();
        var gpu = gpuNow is null && idle.Count == 0 ? null : new
        {
            name = gpuNow?.Name,
            now = gpuNow is null ? null : $"{gpuNow.Watts:0} W",
            busy = gpuNow?.Busy,
            idleAverage = idle.Count == 0 ? null : $"{idle.Average(x => x.Average):0} W",
            days = Series("gpu_idle_w", v => v),
            drivers,
        };

        var memory = MemoryByDay().Where(x => x.Day >= since).Select(x => new
        {
            day = x.Day.ToString("yyyy-MM-dd", Inv), label = x.Day.ToString("d MMM", Inv), value = Math.Round(x.Bytes / GB, 1),
        }).ToList();

        // Battery (laptops).
        object? battery = null;
        var report = PowerSettings.HasBattery() ? _battery : [];
        if (PowerSettings.HasBattery())
        {
            var last = report.Where(x => x.FullMWh > 0).LastOrDefault();
            var first = report.Where(x => x.FullMWh > 0).FirstOrDefault();
            var daily = report.Where(x => x.End - x.Start <= TimeSpan.FromDays(1.1) && x.Start >= since).Select(x => new
            {
                day = x.Start.ToString("yyyy-MM-dd", Inv),
                label = x.Start.ToString("d MMM", Inv),
                inUse = x.ActiveMW is double a ? Math.Round(a / 1000, 1) : (double?)null,
                inUseHours = Math.Round(x.ActiveDc.TotalHours, 1),
                asleep = x.SleepMW is double s ? Math.Round(s / 1000, 2) : (double?)null,
                asleepHours = Math.Round(x.SleepDc.TotalHours, 1),
            }).ToList();
            battery = new
            {
                health = last is null || last.DesignMWh <= 0 ? null : $"{last.FullMWh * 100.0 / last.DesignMWh:0}%",
                full = last is null ? null : $"{last.FullMWh / 1000.0:0.#} Wh",
                design = last is null ? null : $"{last.DesignMWh / 1000.0:0.#} Wh",
                cycles = last?.Cycles > 0 ? last.Cycles : (int?)null,
                capacityChange = first is not null && last is not null && first != last && first.FullMWh > 0
                    ? $"Held {first.FullMWh / 1000.0:0.#} Wh on {first.Start:d MMM yyyy}; {last.FullMWh / 1000.0:0.#} Wh now." : null,
                days = daily,
                note = report.Count == 0 ? "Diff reads Windows' battery report once a day; the first read is still to come." : null,
            };
        }

        // Sleep and wake-ups (last 30 days).
        var wakes = _wakes.Where(w => w.WokeAt >= since).ToList();
        var sleep = new
        {
            count = wakes.Count,
            days = wakes.GroupBy(w => w.WokeAt.Date).OrderBy(g => g.Key).Select(g => new { day = g.Key.ToString("yyyy-MM-dd", Inv), label = g.Key.ToString("d MMM", Inv), value = g.Count() }).ToList(),
            sources = wakes.GroupBy(w => w.Source).OrderByDescending(g => g.Count()).Select(g => new { source = g.Key, count = g.Count() }).ToList(),
            nights = wakes.Count(w => w.WokeAt.Hour is >= 0 and < 6),
        };

        // Settings now, read live (read-only), and what changed in the last 90 days.
        PowerInfo? now = null;
        try { now = PowerSettings.Read(); } catch (Exception e) when (e is InvalidOperationException or DllNotFoundException) { }
        var changes = db.FindingsBetween(DateTime.Now.AddDays(-90), DateTime.Now.AddMinutes(1))
            .Where(f => f.Area == "Power settings").OrderByDescending(f => f.At)
            .Select(f => new { date = f.At.ToString("d MMM", Inv), sentence = f.Sentence }).ToList();

        return new
        {
            hasBattery = now?.HasBattery ?? PowerSettings.HasBattery(),
            gpu,
            memory,
            battery,
            sleep,
            settings = now is null ? null : new
            {
                plan = now.Plan,
                mode = now.Mode,
                rows = now.Values.Select(v => new
                {
                    name = v.Name,
                    value = (v.Ac is int a ? PowerSettings.Say(v, a) : "?") + (v.Dc is int b ? $" plugged in, {PowerSettings.Say(v, b)} on battery" : ""),
                }).ToList(),
                hibernate = now.Hibernate is bool h ? (h ? "On" : "Off") : null,
                fastStartup = now.FastStartup is bool f ? (f ? "On" : "Off") : null,
                wakeDevices = now.WakeDevices,
            },
            changes,
            note = "Diff only reads these; it never changes a power setting. Readings are taken every 10 minutes while no game runs.",
        };
    }
}
