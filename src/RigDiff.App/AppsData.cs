using System.Globalization;
using RigDiff.Core;

namespace RigDiff.App;

/// <summary>
/// The Apps screen (step 6c): each app's usual vs this week.
/// Drive writes and internet: Windows' own records (worked out once a day by the service).
/// Memory and processor: RigDiff's own looks every 10 minutes (not while a game runs); "usual" needs a few days.
/// Diff only describes; it suggests nothing it would do itself (founder: Diff only suggests).
/// </summary>
internal static class AppsData
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private const double MB = 1024 * 1024, GB = 1024 * MB;
    private const int MinUsualDays = 3;
    private const int ListSize = 20;

    /// <summary>Draft thresholds, for the founder to decide (step 5): at least this much counts as worth watching / a problem.</summary>
    private sealed record Kind(string Key, string Name, string Category, double WatchMin, double BadMin, Func<double, string> Text);

    private static readonly Kind Writes = new("writes", "Drive writes a day", "Drive", 500 * MB, 5 * GB, v => Format.Size((long)v));
    private static readonly Kind Sent = new("sent", "Data sent online a day", "Internet", 500 * MB, 5 * GB, v => Format.Size((long)v));
    private static readonly Kind Memory = new("memory", "Memory", "Memory", 500 * MB, 2 * GB, v => Format.Size((long)v));
    private static readonly Kind Cpu = new("processor", "Processor", "Processor", 5, 20, v => v < 1 ? "under 1%" : $"{v:0}%");

    private sealed record Metric(Kind Kind, double? Usual, double? Now, bool NowIsLive)
    {
        public double? Times => Usual is > 0 && Now is not null ? Now / Usual : null;

        public string Level =>
            Now is null ? "none"
            : Usual is null or 0 ? (!NowIsLive && Now >= Kind.BadMin ? "watch" : "same") // no history: flag only a big measured week
            : Times >= 10 && Now >= Kind.BadMin ? "bad"
            : Times >= 2 && Now >= Kind.WatchMin ? "watch"
            : "same";

        public int Severity => Level switch { "bad" => 2, "watch" => 1, _ => 0 };
        public double Weight => (Now ?? 0) / Kind.WatchMin;
    }

    public static object Build(Database db, AppIcons icons)
    {
        var today = DateTime.Now.Date;
        var weekStart = today.AddDays(-7);
        var (weeksAt, weeks) = db.AppWeeks();
        var days = db.AppDaysSince(today.AddDays(-30)).Where(d => d.Day < today).ToList();
        var live = LiveMemory();
        var updates = db.UpdatesSince(today.AddDays(-14));
        int cores = Environment.ProcessorCount;

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        names.UnionWith(weeks.Select(w => w.App));
        names.UnionWith(days.Select(d => d.App));
        names.UnionWith(live.Keys);

        var apps = new List<(int Severity, double Weight, Func<object> Json)>(); // only the apps shown are worked out (and their icons read)
        foreach (string app in names)
        {
            var w = weeks.FirstOrDefault(x => x.App.Equals(app, StringComparison.OrdinalIgnoreCase));
            var mine = days.Where(d => d.App.Equals(app, StringComparison.OrdinalIgnoreCase)).ToList();
            var older = mine.Where(d => d.Day < weekStart).ToList();
            var recent = mine.Where(d => d.Day >= weekStart).ToList();
            double CpuShare(AppDay d) => d.SampledSeconds > 0 ? d.ProcessorSeconds / d.SampledSeconds / cores * 100 : 0;

            var metrics = new List<Metric>();
            if (w is not null)
            {
                metrics.Add(new Metric(Writes, w.UsualDays >= MinUsualDays ? w.UsualWrittenPerDay : null, w.WeekDays > 0 ? w.WeekWrittenPerDay : null, false));
                if (w.UsualSentPerDay > 0 || w.WeekSentPerDay > 0)
                    metrics.Add(new Metric(Sent, w.UsualDays >= MinUsualDays ? w.UsualSentPerDay : null, w.WeekDays > 0 ? w.WeekSentPerDay : null, false));
            }
            double? usualMemory = older.Count >= MinUsualDays ? Median(older.Select(d => (double)d.MemoryMedian)) : null;
            double? weekMemory = recent.Count > 0 ? Median(recent.Select(d => (double)d.MemoryMedian)) : null;
            bool memoryLive = weekMemory is null && live.ContainsKey(app);
            if (usualMemory is not null || weekMemory is not null || memoryLive)
                metrics.Add(new Metric(Memory, usualMemory, weekMemory ?? (memoryLive ? live[app] : null), memoryLive));
            if (mine.Any(d => d.SampledSeconds > 0))
                metrics.Add(new Metric(Cpu,
                    older.Count(d => d.SampledSeconds > 0) >= MinUsualDays ? Median(older.Where(d => d.SampledSeconds > 0).Select(CpuShare)) : null,
                    recent.Any(d => d.SampledSeconds > 0) ? Median(recent.Where(d => d.SampledSeconds > 0).Select(CpuShare)) : null, false));
            metrics.RemoveAll(m => m.Now is null && m.Usual is null);
            if (metrics.Count == 0) continue;

            var main = metrics.OrderByDescending(m => m.Severity).ThenByDescending(m => m.Severity > 0 ? m.Times ?? 0 : m.Weight).First();
            string? description = mine.Select(d => d.Description).FirstOrDefault(d => d is not null);
            string name = description is { Length: > 0 } && !description.Equals(app, StringComparison.OrdinalIgnoreCase) ? description : app;
            int ranDays = Math.Max(w?.WeekDays ?? 0, recent.Count);
            string level = main.Level;
            string tag = level switch { "bad" => "Heavy", "watch" => "Moderate", _ => "Fine" };
            double max = main.Kind == Memory && TotalMemory() is > 0 and var total ? total : Math.Max(main.Usual ?? 0, main.Now ?? 0) * 1.1;

            apps.Add((main.Severity, main.Weight, () => new
            {
                name,
                exe = app,
                icon = icons.ForProgram(app),
                // The Windows-style table: memory on each of the last 5 days, memory now, and the main thing that stands out.
                days = Enumerable.Range(1, 5).Select(i => today.AddDays(i - 6)).Select(day => new
                {
                    day = day.ToString("d MMM", Inv),
                    mb = mine.FirstOrDefault(d => d.Day == day) is { } one ? one.MemoryMedian / MB : (double?)null,
                }).ToList(),
                // Windows' records name Store apps by package (no .exe): their memory is under the program's own name.
                memoryNow = live.TryGetValue(app, out double liveNow) ? Format.Size((long)liveNow) : app.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? "Not running" : null,
                writesUsual = metrics.FirstOrDefault(m => m.Kind == Writes)?.Usual is double wu ? Writes.Text(wu) : null,
                writesNow = metrics.FirstOrDefault(m => m.Kind == Writes)?.Now is double wn ? Writes.Text(wn) : null,
                chip = main.Severity == 0 ? (main.Usual is > 0 ? "Usual" : "No usual yet")
                    : main.Times is double ct ? (ct >= 1000 ? "1000×+ more" : $"{(ct >= 10 ? $"{ct:0}" : $"{ct:0.#}")}× more") : "A lot",
                chipAbout = main.Severity == 0 ? "" : main.Kind.Key switch { "writes" => "drive writes", "sent" => "sent online", "memory" => "memory", _ => "processor" },
                headline = Headline(name, main),
                detail = (name == app ? "" : app + " · ") + (ranDays > 0 ? $"ran on {ranDays} of the last 7 days" : "didn't run in the last 7 days"),
                key = KeyText(main),
                tag,
                level = level == "same" ? "none" : level,
                cats = metrics.Where(m => m.Severity > 0 || m == main).Select(m => m.Kind.Category).Distinct().ToList(),
                verdict = Verdict(name, main),
                // Only for an app that stands out: what it is, what it usually does, how it affects you, what to do.
                explain = main.Severity == 0 ? null : AppExplain.For(app, name, SafePath(icons, app),
                    metrics.Select(m => new AppExplain.Measure(m.Kind.Key, m.Kind.Name, m.Usual is double mu ? m.Kind.Text(mu) : null,
                        m.Now is double mn ? m.Kind.Text(mn) : null, m.Level)).ToList(), ranDays, Verdict(name, main), updates),
                metric = main.Kind.Name,
                usual = main.Usual is double u ? main.Kind.Text(u) : "Not known yet",
                now = main.Now is double n ? main.Kind.Text(n) : "Didn't run",
                nowLabel = main.NowIsLive ? "Right now" : "This week",
                u = main.Usual ?? 0,
                n = main.Now ?? 0,
                known = main.Usual is not null,
                max = Math.Max(max, 1),
                scale = Scale(main, max),
                metrics = metrics.Where(m => m != main).Select(m => new
                {
                    name = m.Kind.Name,
                    before = m.Usual is double mu ? m.Kind.Text(mu) : "not known yet",
                    after = m.Now is double mn ? m.Kind.Text(mn) + (m.NowIsLive ? " now" : "") : "didn't run",
                    u = m.Usual ?? 0,
                    n = m.Now ?? 0,
                    known = m.Usual is not null,
                    level = m.Level == "same" ? "none" : m.Level,
                }).ToList(),
            }));
        }

        var list = apps.OrderByDescending(a => a.Severity).ThenByDescending(a => a.Weight).Take(ListSize).Select(a => a.Json()).ToList();
        // Memory right now, biggest first (Windows' own parts left out), for the Home screen.
        string[] parts = ["System", "Registry", "Memory Compression", "Secure System", "svchost.exe", "dwm.exe", "explorer.exe"];
        var top = live.Where(p => !parts.Contains(p.Key, StringComparer.OrdinalIgnoreCase)).OrderByDescending(p => p.Value).Take(3).Select(p => new
        {
            name = days.Where(d => d.App.Equals(p.Key, StringComparison.OrdinalIgnoreCase)).Select(d => d.Description).FirstOrDefault(d => d is not null)
                ?? Path.GetFileNameWithoutExtension(p.Key),
            icon = icons.ForProgram(p.Key),
            bytes = p.Value,
            text = Format.Size((long)p.Value),
        }).ToList();
        int memoryDays = days.Select(d => d.Day).Distinct().Count();
        return new
        {
            list,
            top,
            filters = new[] { "All", "Drive", "Memory", "Processor", "Internet" },
            note = (weeksAt is DateTime at
                       ? $"Drive writes and internet: Windows' own records, per day each app ran (usual = 7 to 30 days ago), worked out {at.ToString("d MMM 'at' HH:mm", Inv)}. "
                       : "Drive writes and internet: worked out once a day from Windows' own records; the first results appear within a day. ") +
                   (memoryDays >= MinUsualDays + 7
                       ? "Memory and processor: RigDiff's own looks every 10 minutes (never while you game)."
                       : $"Memory and processor: RigDiff's own looks every 10 minutes (never while you game); {memoryDays} day{(memoryDays == 1 ? "" : "s")} recorded so far, so their usual shows after about {Math.Max(1, MinUsualDays + 7 - memoryDays)} more days."),
        };
    }

    /// <summary>The Apps screen's title when this app stands out most.</summary>
    private static string? Headline(string name, Metric m) => m.Severity == 0 ? null
        : m.Times is not double t ? $"{name} stands out this week"
        : m.Kind.Key switch
        {
            "writes" => $"{name} is writing {(t >= 10 ? "far " : "")}more to your drives than usual",
            "sent" => $"{name} is sending {(t >= 10 ? "far " : "")}more online than usual",
            "memory" => $"{name} is using {(t >= 10 ? "far " : "")}more memory than usual",
            _ => $"{name} is using {(t >= 10 ? "far " : "")}more of the processor than usual",
        };

    private static string KeyText(Metric m) => m.Now is not double n ? "Didn't run this week" : m.Kind.Key switch
    {
        "writes" => $"{Format.Size((long)n)} a day written",
        "sent" => $"{Format.Size((long)n)} a day sent online",
        "memory" => $"{Format.Size((long)n)} memory{(m.NowIsLive ? " now" : "")}",
        _ => $"{m.Kind.Text(n)} of the processor",
    };

    private static string Verdict(string name, Metric m)
    {
        if (m.Now is not double n) return $"{name} didn't run in the last 7 days.";
        string amount = m.Kind.Key switch
        {
            "writes" => $"writes {Format.Size((long)n)} a day to your drives this week",
            "sent" => $"sends {Format.Size((long)n)} a day online this week",
            "memory" => m.NowIsLive ? $"is using {Format.Size((long)n)} of memory right now" : $"uses {Format.Size((long)n)} of memory this week",
            _ => $"uses {m.Kind.Text(n)} of the processor this week",
        };
        if (m.Usual is not double u || u == 0)
            return m.Severity > 0 ? $"{name} {amount}. It ran on fewer than {MinUsualDays} days before this week, so there's no usual to compare with." : $"{name} {amount}. There isn't enough history for a usual yet.";
        double t = n / u;
        string times = t >= 10 ? $"{t:0}" : $"{t:0.#}";
        return m.Severity > 0 ? $"{name} {amount}: {times}× its usual ({m.Kind.Text(u)})."
            : t >= 1.5 ? $"{name} {amount}, a little more than usual ({m.Kind.Text(u)})."
            : t <= 0.67 ? $"{name} {amount}, less than usual ({m.Kind.Text(u)})."
            : $"{name} is behaving as usual.";
    }

    private static string Scale(Metric m, double max) => m.Kind.Key switch
    {
        "memory" when TotalMemory() is > 0 and var total => $"Scale: all {Format.Size((long)total)} of memory in your PC",
        "processor" => "Share of the whole processor while it ran",
        _ => "Per day it ran. Usually = its typical day 7 to 30 days ago",
    };

    private static string? SafePath(AppIcons icons, string exe)
    {
        if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
        try { return icons.ProgramPath(exe); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
    }

    private static double TotalMemory() => GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;

    /// <summary>Memory each program uses right now (all its processes together), read without administrator rights.</summary>
    private static Dictionary<string, double> LiveMemory()
    {
        try
        {
            return ProcessSnapshot.Take().Values.Where(s => s.ProcessId > 4 && s.Name.Length > 0)
                .GroupBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => (double)g.Sum(s => s.MemoryBytes), StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception) { return new(StringComparer.OrdinalIgnoreCase); }
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.OrderBy(v => v).ToList();
        return sorted.Count == 0 ? 0 : sorted[sorted.Count / 2];
    }
}
