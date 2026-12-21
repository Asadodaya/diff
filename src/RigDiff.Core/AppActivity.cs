using System.Diagnostics;

namespace RigDiff.Core;

/// <summary>
/// One app's memory and processor use on one day, from the looks RigDiff's service already takes every
/// 10 minutes (step 6c). Windows' own history has drive writes and internet per app, but not memory, so
/// RigDiff keeps this itself: a few KB a day.
/// </summary>
/// <param name="App">Program name, e.g. "Discord.exe" (all its processes together).</param>
/// <param name="Description">The program's own description (e.g. "NVIDIA Container"), if Windows gives one.</param>
/// <param name="Samples">How many looks found it running (about 10 minutes each).</param>
/// <param name="MemoryMedian">Typical memory in use while it ran.</param>
/// <param name="ProcessorSeconds">Processor time it used between looks.</param>
/// <param name="SampledSeconds">Time covered by those looks (to turn processor time into a share).</param>
public sealed record AppDay(DateTime Day, string App, string? Description, int Samples, long MemoryMedian,
    long MemoryPeak, double ProcessorSeconds, double SampledSeconds);

/// <summary>Collects each app's memory and processor use over the day, from process snapshots.</summary>
public sealed class AppDayRecorder
{
    private sealed class Acc
    {
        public readonly List<long> Memory = [];
        public double Cpu;
        public double Sampled;
    }

    private readonly Dictionary<string, Acc> _today = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string?> _descriptions = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<int, ProcessSnapshot.Sample>? _last;
    private DateTime _lastAt;

    public DateTime Day { get; private set; } = DateTime.Now.Date;

    /// <summary>Adds one look at all running programs. Returns the finished day's rows when the date changed.</summary>
    public IReadOnlyList<AppDay> Add(Dictionary<int, ProcessSnapshot.Sample> snapshot, DateTime at)
    {
        IReadOnlyList<AppDay> finished = [];
        if (at.Date != Day) { finished = TakeDay(); Day = at.Date; }

        double gap = _last is null ? 0 : (at - _lastAt).TotalSeconds;
        bool useCpu = gap is > 0 and < 3600; // after a long gap (sleep, game pause) don't guess
        foreach (var app in snapshot.Values.Where(s => s.ProcessId > 4 && s.Name.Length > 0).GroupBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (!_today.TryGetValue(app.Key, out var acc)) _today[app.Key] = acc = new Acc();
            acc.Memory.Add(app.Sum(s => s.MemoryBytes));
            if (useCpu)
            {
                foreach (var s in app)
                    if (_last!.TryGetValue(s.ProcessId, out var before) && before.CreateTime == s.CreateTime && s.ProcessorTime >= before.ProcessorTime)
                        acc.Cpu += (s.ProcessorTime - before.ProcessorTime).TotalSeconds;
                acc.Sampled += gap;
            }
            if (!_descriptions.ContainsKey(app.Key)) _descriptions[app.Key] =
                NeverTouch.IsAntiCheat(null, app.First().Name) || GameDetector.RecognizedGames().Contains(app.First().Name)
                    ? null : DescriptionOf(app.First().ProcessId); // games and anti-cheat: not even asked for their name
        }
        _last = snapshot;
        _lastAt = at;
        return finished;
    }

    /// <summary>The day so far (for saving when the service stops); clears it.</summary>
    public IReadOnlyList<AppDay> TakeDay()
    {
        var rows = _today.Select(kv => new AppDay(Day, kv.Key, _descriptions.GetValueOrDefault(kv.Key), kv.Value.Memory.Count,
            Median(kv.Value.Memory), kv.Value.Memory.Max(), Math.Round(kv.Value.Cpu, 1), Math.Round(kv.Value.Sampled))).ToList();
        _today.Clear();
        return rows;
    }

    /// <summary>After a pause (e.g. a game) the next look shouldn't count processor time across the gap.</summary>
    public void Forget() => _last = null;

    private static long Median(List<long> values)
    {
        var sorted = values.OrderBy(v => v).ToList();
        return sorted.Count == 0 ? 0 : sorted[sorted.Count / 2];
    }

    /// <summary>
    /// The program file's own description (vendor text like "NVIDIA Container"); the path itself is never kept.
    /// Uses only "query limited information" access, as Task Manager does: never reads another program's memory,
    /// so nothing that anti-cheat software watches for.
    /// </summary>
    private static string? DescriptionOf(int processId)
    {
        try
        {
            using var handle = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
            if (handle.IsInvalid) return null;
            var buffer = new System.Text.StringBuilder(1024);
            int size = buffer.Capacity;
            if (!NativeMethods.QueryFullProcessImageName(handle, 0, buffer, ref size)) return null;
            string? d = FileVersionInfo.GetVersionInfo(buffer.ToString(0, size)).FileDescription?.Trim();
            return string.IsNullOrEmpty(d) ? null : d;
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>
/// One app's usual day vs this week, from Windows' history (drive writes and internet), worked out once a day.
/// "Usual" = the middle day it ran 7 to 30 days ago; "this week" = the middle day it ran in the last 7 days.
/// </summary>
public sealed record AppWeek(string App, int UsualDays, long UsualWrittenPerDay, long UsualSentPerDay,
    int WeekDays, long WeekWrittenPerDay, long WeekSentPerDay)
{
    public static IReadOnlyList<AppWeek> Build(SrumHistory history, DateTime today)
    {
        var weekStart = today.AddDays(-7);
        var sent = history.Network.Where(n => n.When < today)
            .GroupBy(n => (App: n.App.ToLowerInvariant(), n.When.Date))
            .ToDictionary(g => g.Key, g => g.Sum(n => n.BytesSent));
        var result = new List<AppWeek>();
        foreach (var app in history.Apps.Where(a => a.When < today).GroupBy(a => a.App, StringComparer.OrdinalIgnoreCase))
        {
            string key = app.Key.ToLowerInvariant();
            var days = app.GroupBy(a => a.When.Date)
                .Select(d => (Day: d.Key, Written: d.Sum(a => a.BytesWritten), Sent: sent.GetValueOrDefault((key, d.Key))))
                .ToList();
            var usual = days.Where(d => d.Day < weekStart).ToList();
            var week = days.Where(d => d.Day >= weekStart).ToList();
            result.Add(new AppWeek(app.Key,
                usual.Count, Median(usual.Select(d => d.Written)), Median(usual.Select(d => d.Sent)),
                week.Count, Median(week.Select(d => d.Written)), Median(week.Select(d => d.Sent))));
        }
        return result;
    }

    private static long Median(IEnumerable<long> values)
    {
        var sorted = values.OrderBy(v => v).ToList();
        return sorted.Count == 0 ? 0 : sorted[sorted.Count / 2];
    }
}
