namespace RigDiff.Core;

/// <summary>A severe problem seen soon after an update, in plain words.</summary>
public sealed record EarlyWarningHit(string App, double BytesPerHour, AppUsual? Usual, string Sentence);

/// <summary>
/// Early warning (docs/update-check-journey.md: H0–H2, "watching for severe problems only"). For 2 hours after
/// new updates, RigDiff reads each app's drive writes once a minute (the same light reading as the scan) and,
/// every 10 minutes, compares each app's rate with its usual on this PC.
///
/// Severe = over 1 GB an hour, or 10x the app's usual and over 100 MB an hour (the verdict's problem rules),
/// AND above the app's own busy hour (so a launcher downloading a game patch at its usual pace isn't flagged),
/// AND in two checks in a row (20 minutes), so a short burst isn't mistaken for a problem.
/// Each app is warned about once per watch. Installers and RigDiff itself are left out. States what was
/// measured and which updates came before; never blames one update.
/// </summary>
public sealed class EarlyWarningWatch
{
    public static readonly TimeSpan WatchFor = TimeSpan.FromHours(2);
    /// <summary>How often rates are worked out (10 minutes; tests may shorten it).</summary>
    public static TimeSpan EvaluateEvery { get; set; } = TimeSpan.FromMinutes(10);

    private readonly List<UpdateEvent> _updates = [];
    private readonly HashSet<string> _warned = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _severeInARow = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Checks in a row an app must be severe before a warning (2 = 20 minutes).</summary>
    public const int ChecksInARow = 2;
    private Dictionary<int, ProcessSnapshot.Sample>? _windowStart;
    private DateTime _windowStartAt;

    public DateTime? Until { get; private set; }
    public bool Active => Until is DateTime u && DateTime.Now < u;

    /// <summary>Starts (or extends) the watch because new updates were installed.</summary>
    public void Start(IEnumerable<UpdateEvent> newUpdates)
    {
        _updates.AddRange(newUpdates);
        Until = DateTime.Now + WatchFor;
        _windowStart = null; // begin a fresh measuring window
    }

    /// <summary>
    /// Called about once a minute while active. Returns warnings to record (usually none).
    /// </summary>
    /// <param name="stillInstalling">Windows updates started but not finished, asked for only when there's a warning.</param>
    public IReadOnlyList<EarlyWarningHit> Check(Baseline? baseline, Func<IReadOnlyList<WindowsUpdateEntry>>? stillInstalling = null)
    {
        if (!Active)
        {
            if (Until is not null) { Until = null; _updates.Clear(); _warned.Clear(); _severeInARow.Clear(); _windowStart = null; }
            return [];
        }

        var now = DateTime.Now;
        var sample = ProcessSnapshot.Take();
        if (_windowStart is null)
        {
            _windowStart = sample;
            _windowStartAt = now;
            return [];
        }
        if (now - _windowStartAt < EvaluateEvery) return [];

        double hours = (now - _windowStartAt).TotalHours;
        var perApp = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase);
        foreach (var after in sample.Values)
        {
            ulong written = after.BytesWritten;
            if (_windowStart.TryGetValue(after.ProcessId, out var before) && before.CreateTime == after.CreateTime)
                written = after.BytesWritten >= before.BytesWritten ? after.BytesWritten - before.BytesWritten : 0;
            perApp[after.Name] = perApp.GetValueOrDefault(after.Name) + written;
        }
        _windowStart = sample;
        _windowStartAt = now;

        // Apps that weren't severe this time start counting again.
        foreach (string app in _severeInARow.Keys.ToList())
            if (!perApp.TryGetValue(app, out ulong b) || b / hours <= Verdict.WatchWritesPerHour)
                _severeInARow.Remove(app);

        var hits = new List<EarlyWarningHit>();
        foreach (var (app, bytes) in perApp)
        {
            if (_warned.Contains(app) || app.Equals("rigdiff.exe", StringComparison.OrdinalIgnoreCase) || UpdateImpact.IsInstaller(app))
                continue;
            double perHour = bytes / hours;
            if (perHour < Verdict.WatchWritesPerHour) continue;

            var usual = baseline?.For(app) is { HoursSeen: >= Verdict.MinHoursForUsual, DaysSeen: >= Verdict.MinDaysForUsual, HourWritten: > 0 } u ? u : null;
            bool severe = (perHour > Verdict.ProblemWritesPerHour
                           || (usual is not null && perHour / usual.HourWritten >= Verdict.ProblemTimesUsual))
                          && (usual is null || perHour > usual.HourWrittenHigh);
            if (!severe) continue;
            _severeInARow[app] = _severeInARow.GetValueOrDefault(app) + 1;
            if (_severeInARow[app] < ChecksInARow) continue; // must last: not a short burst

            _warned.Add(app);
            string usualText = usual is null
                ? ""
                : $" Usually about {Format.Size(usual.HourWritten)} an hour on this PC ({perHour / usual.HourWritten:0}x more now).";
            string after = string.Join(", ", _updates.Select(x => Format.NameWithoutVersion(x.Name, x.ToVersion) +
                                                                (x.ToVersion is null ? "" : $" {x.ToVersion}")).Distinct().Take(3));
            // A Windows update still being prepared isn't in the list above (it hasn't finished), but it's often
            // the busiest thing on the PC: name it too, with when it started, so the reader sees both.
            var preparing = stillInstalling?.Invoke() ?? [];
            string preparingText = preparing.Count == 0 ? ""
                : " Windows is also still installing: " + string.Join(", ", preparing.Take(2).Select(p =>
                      $"{p.Title} (since {p.When:HH:mm}{(p.When.Date == DateTime.Today ? "" : $" on {p.When:d MMM}")})")) + ".";
            hits.Add(new EarlyWarningHit(app, perHour, usual,
                $"Early warning: {app} writes about {Format.Size(perHour)} an hour to your drives.{usualText} " +
                $"This started after: {after}.{preparingText}"));
        }
        return hits;
    }
}
