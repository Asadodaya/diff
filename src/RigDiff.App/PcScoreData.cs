using System.Globalization;
using RigDiff.Core;

namespace RigDiff.App;

/// <summary>Gathers this PC's own figures for the PC score (rules: RigDiff.Core.PcScore), from Diff's database only.</summary>
internal static class PcScoreData
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <param name="Groups">Each app's or driver's updates taken together, and what they moved, for the Updates screen.</param>
    public sealed record Result(object? Screen, IReadOnlyDictionary<long, object> Groups);

    private sealed class Group
    {
        public required List<Database.StoredUpdate> Updates;
        public Dictionary<string, double> Apps = new(StringComparer.OrdinalIgnoreCase); // its own programs: bytes a day, more or less
    }

    public static Result Build(Database db, IReadOnlyList<Database.StoredUpdate> stored, Func<Database.StoredUpdate, IReadOnlyList<StoredFinding>> findingsFor, UpdateScores scores)
    {
        var groups = Groups(db, stored);
        var moves = groups.Select(g => new UpdateMove(Newest(g).Id.ToString(Inv), Name(g), g.Updates.Count, g.Apps.Count == 0 ? null : g.Apps.Values.Sum())).ToList();

        // Drive writes: each app's usual day weighs by how often it ran, so a one-off doesn't count as every day.
        var weeks = db.AppWeeks().Weeks;
        int usualDays = weeks.Select(w => w.UsualDays).DefaultIfEmpty(0).Max(), weekDays = weeks.Select(w => w.WeekDays).DefaultIfEmpty(0).Max();
        bool known = usualDays >= 3 && weekDays >= 3;
        double? usual = known ? weeks.Sum(w => (double)w.UsualWrittenPerDay * w.UsualDays) / usualDays : null;
        double? now = known ? weeks.Sum(w => (double)w.WeekWrittenPerDay * w.WeekDays) / weekDays : null;

        var ofUpdates = groups.SelectMany(g => g.Apps.Keys).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var others = weeks.Where(w => !ofUpdates.Contains(w.App)).ToList();
        double? restUsual = known ? others.Sum(w => (double)w.UsualWrittenPerDay * w.UsualDays) / usualDays : null;
        double? restNow = known ? others.Sum(w => (double)w.WeekWrittenPerDay * w.WeekDays) / weekDays : null;

        // Start-up, limits and space: the newest snapshot against the oldest of the last 30 days.
        var last = db.LatestSnapshot();
        var first = db.FirstSnapshot(DateTime.Now.Date.AddDays(-30));
        var startup = new List<string>();
        var lowered = new List<(string, double)>();
        var drives = new List<(string, double)>();
        if (last is not null)
        {
            drives.AddRange(last.Drives.Where(d => d.TotalBytes > 0).Select(d => (d.Drive, d.UsedBytes * 100.0 / d.TotalBytes)));
            if (first is not null)
            {
                var had = first.Startup.Where(s => s.Enabled).Select(s => s.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                startup = last.Startup.Where(s => s.Enabled && !had.Contains(s.Name)).Select(s => s.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                // Only limits an update was found to lower, and only while they're still lower (the person's own tuning isn't an update's doing).
                bool byUpdate = stored.Where(s => s.Update.Succeeded && s.Update.Kind is UpdateKind.Driver or UpdateKind.Firmware or UpdateKind.Windows)
                    .Any(s => findingsFor(s).Any(f => f.Area == "Hardware limits" && f.Sentence.Contains("lowered from")));
                if (byUpdate)
                    foreach (var g in last.GpuLimits ?? [])
                        if ((first.GpuLimits ?? []).FirstOrDefault(x => x.Name == g.Name) is { } was && Drop(was, g) is { Percent: >= 1 } d)
                            lowered.Add((d.What, d.Percent));
            }
        }

        // Memory and processor of everything together, per full day; usual = the days before the last 7.
        var days = db.AppDaysSince(DateTime.Now.Date.AddDays(-30)).Where(d => d.Day < DateTime.Now.Date).GroupBy(d => d.Day).OrderBy(g => g.Key).ToList();
        var weekStart = DateTime.Now.Date.AddDays(-7);
        var before = days.Where(g => g.Key < weekStart).ToList();
        var since = days.Where(g => g.Key >= weekStart).ToList();
        bool enough = before.Count >= 3 && since.Count >= 3;
        double Memory(IGrouping<DateTime, AppDay> g) => g.Sum(a => (double)a.MemoryMedian);
        double Processor(IGrouping<DateTime, AppDay> g) => g.Sum(a => a.SampledSeconds > 0 ? a.ProcessorSeconds / a.SampledSeconds : 0);
        double? Mid(IEnumerable<double> v) { var l = v.OrderBy(x => x).ToList(); return enough ? l[l.Count / 2] : null; }
        string? knownFrom = enough || days.Count == 0 ? null : KnownFrom(days[0].Key).ToString("d MMM", Inv);

        var result = PcScore.Work(new PcScoreInput(usual, now, moves, startup.Select(Friendly).ToList(), lowered, drives,
            Mid(before.Select(Memory)), Mid(since.Select(Memory)), Mid(before.Select(Processor)), Mid(since.Select(Processor)), knownFrom, restUsual, restNow));
        if (result is null) return new Result(null, new Dictionary<long, object>());

        var about = new Dictionary<long, object>();
        var ranked = groups.Where(g => g.Apps.Count > 0).OrderByDescending(g => Math.Abs(g.Apps.Values.Sum())).ToList();
        for (int i = 0; i < ranked.Count; i++)
        {
            var g = ranked[i];
            double bytes = g.Apps.Values.Sum(), share = Math.Abs(bytes) / usual!.Value * 100;
            double points = Math.Round(-bytes / usual.Value * 100 * PcScore.PointsPerPercent, 1, MidpointRounding.AwayFromZero) + 0.0;
            var screen = new
            {
                together = g.Updates.Count == 1 ? "This update" : $"{(g.Updates.Count == 2 ? "Both" : $"All {g.Updates.Count}")} {Name(g)} updates together",
                detail = points == 0 ? "About the same drive writes a day as before"
                    : $"{Format.Size((long)Math.Abs(bytes))} {(bytes < 0 ? "less" : "more")} a day: {(share < 0.1 ? "under 0.1" : share.ToString("0.#", Inv))}% of what your PC usually writes",
                points,
                rank = points == 0 ? null : $"{Place(i + 1)} of the {ranked.Count} apps and drivers Diff could measure",
            };
            foreach (var u in g.Updates) about[u.Id] = screen;
        }
        // What an update's line opens: the one worth a look if there is one, else the newest.
        long Opens(string? key)
        {
            if (key is null) return 0;
            var g = groups.First(x => Newest(x).Id.ToString(Inv) == key);
            return (g.Updates.Where(u => scores.For(u.Id)?.Score.Suspect == true).OrderByDescending(u => u.Update.When).FirstOrDefault() ?? Newest(g)).Id;
        }
        return new Result(new
        {
            score = result.Score,
            headline = result.Headline,
            summary = result.Summary,
            areas = result.Areas,
            moves = result.Moves.Select(m => new { m.Kind, m.Name, m.Detail, m.Points, opens = Opens(m.Key) }).ToList(),
        }, about);
    }

    /// <summary>
    /// Successive updates of one app each compare with "since until now", so they're taken together: before the first of
    /// them against since the newest. Updates whose programs are the same (a graphics driver and its audio driver) are one group.
    /// </summary>
    private static List<Group> Groups(Database db, IReadOnlyList<Database.StoredUpdate> stored)
    {
        var groups = new List<Group>();
        var named = stored.Where(s => s.Update.Succeeded)
            .GroupBy(s => $"{s.Update.Kind}|{s.Update.Package ?? Format.NameWithoutVersion(s.Update.Name, s.Update.ToVersion)}")
            .Select(g => g.OrderBy(s => s.Update.When).ToList())
            .OrderByDescending(g => IsGraphics(g[0].Update.Name)).ThenBy(g => g[0].Update.When);
        foreach (var list in named)
        {
            var own = list.Select(s => (s, Rows: db.ImpactFor(s.Id).Where(i => i.Related && !UpdateImpact.IsInstaller(i.App.App)).ToList())).Where(x => x.Rows.Count > 0).ToList();
            var apps = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (string app in own.SelectMany(x => x.Rows.Select(r => r.App.App)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var rows = own.SelectMany(x => x.Rows.Where(r => r.App.App.Equals(app, StringComparison.OrdinalIgnoreCase))).ToList();
                var was = rows.FirstOrDefault(r => r.App.BeforeHours > 0);
                var since = rows.LastOrDefault(r => r.App.AfterHours > 0);
                if (was is null || since is null || was.HoursAfter < 12) continue; // needs a before, and half a day since
                double hoursADay = Math.Min(24, was.App.AfterHours / (was.HoursAfter / 24));
                apps[app] = (since.App.AfterPerHour - was.App.BeforePerHour) * hoursADay;
            }
            var same = apps.Count == 0 ? null : groups.FirstOrDefault(g => g.Apps.Keys.Any(apps.ContainsKey));
            if (same is null) groups.Add(new Group { Updates = list, Apps = apps });
            else
            {
                same.Updates.AddRange(list);
                foreach (var (app, bytes) in apps) same.Apps.TryAdd(app, bytes);
            }
        }
        return groups;
    }

    private static bool IsGraphics(string name) => name.Contains("GeForce", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Radeon", StringComparison.OrdinalIgnoreCase) || name.Contains("Graphics", StringComparison.OrdinalIgnoreCase);

    // The list starts with the group's own kind of update; a merged group keeps that one's name and icon.
    private static Database.StoredUpdate Newest(Group g) => g.Updates.Where(u => u.Update.Name == g.Updates[0].Update.Name).OrderByDescending(u => u.Update.When).First();

    private static string Name(Group g)
    {
        var u = Newest(g).Update;
        string name = Format.NameWithoutVersion(u.Name, u.ToVersion);
        return u.Kind == UpdateKind.Driver && !name.Contains("driver", StringComparison.OrdinalIgnoreCase) ? $"{name} driver" : name;
    }

    private static string Friendly(string startup) => startup.Equals("RigDiff notifier", StringComparison.OrdinalIgnoreCase) ? "RigDiff itself" : startup;

    /// <summary>The first day with 3 days of records before the last 7.</summary>
    private static DateTime KnownFrom(DateTime firstDay) => firstDay.AddDays(10) is var d && d > DateTime.Now.Date ? d : DateTime.Now.Date.AddDays(1);

    private static (string What, double Percent)? Drop(GpuLimits was, GpuLimits now) => new (string What, double? Was, double? Now, string Unit)[]
        {
            ("Power limit", was.PowerLimitW, now.PowerLimitW, "W"),
            ("Most power allowed", was.MaxPowerLimitW, now.MaxPowerLimitW, "W"),
            ("Graphics speed", was.MaxGraphicsClockMHz, now.MaxGraphicsClockMHz, "MHz"),
            ("Memory speed", was.MaxMemoryClockMHz, now.MaxMemoryClockMHz, "MHz"),
        }
        .Where(x => x.Was is > 0 && x.Now is not null)
        .Select(x => ((string What, double Percent)?)($"{x.What}: {x.Was:0} to {x.Now:0} {x.Unit}", (1 - x.Now!.Value / x.Was!.Value) * 100))
        .OrderByDescending(x => x!.Value.Percent).FirstOrDefault();

    private static string Place(int n) => n switch
    {
        1 => "The biggest change", 2 => "Second biggest change", 3 => "Third biggest change",
        _ => $"Number {n} by size",
    };
}
