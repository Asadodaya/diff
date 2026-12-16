namespace RigDiff.Core;

/// <summary>What one app's or driver's updates changed together: drive writes of its own programs, bytes a day.</summary>
/// <param name="Key">Points back to the newest of those updates, for the screens.</param>
/// <param name="BytesPerDay">More (+) or less (−) a day than before the first of them; null when it couldn't be measured.</param>
public sealed record UpdateMove(string Key, string Name, int Updates, double? BytesPerDay);

/// <summary>Everything the PC score is worked out from. "Usual" is always this PC's own history, never other PCs.</summary>
/// <param name="LimitsLowered">Hardware limits found lowered with an update and still lower now: what, and by how many percent.</param>
/// <param name="RestUsual">Drive writes of everything that isn't one of the updates' own programs, to check what is said about the rest.</param>
/// <param name="MemoryUsual">Null until there are enough days of records.</param>
public sealed record PcScoreInput(
    double? WritesUsual, double? WritesNow,
    IReadOnlyList<UpdateMove> Updates,
    IReadOnlyList<string> NewAtStartup,
    IReadOnlyList<(string What, double Percent)> LimitsLowered,
    IReadOnlyList<(string Drive, double PercentFull)> Drives,
    double? MemoryUsual = null, double? MemoryNow = null,
    double? ProcessorUsual = null, double? ProcessorNow = null,
    string? MemoryKnownFrom = null,
    double? RestUsual = null, double? RestNow = null);

/// <summary>One line of "what moved your score".</summary>
/// <param name="Kind">"update", "others", "startup", "rest", "limits", "space", "memory" or "processor".</param>
public sealed record ScoreMove(string Kind, string? Key, string Name, string Detail, double Points);

/// <param name="State">"ok", "cost" or "waiting".</param>
public sealed record ScoreArea(string Name, string Detail, string State);

public sealed record PcScoreResult(double Score, string Headline, string Summary, IReadOnlyList<ScoreArea> Areas, IReadOnlyList<ScoreMove> Moves);

/// <summary>
/// One score for the whole PC, out of 100, and how far each update moved it (founder's yes, Dec 14, 2026).
/// 100 = the PC runs as it usually does, against its own history.
/// - Drive writes: every 1% above the PC's usual costs half a point. Writing less only wins back points lost there.
/// - Start-up: each new program that starts with Windows costs 1 point (Diff counts itself).
/// - Memory and processor: the same half-point rule, once there are about 10 days of records.
/// - Hardware limits: half a point for every 1% an update lowered one. Drive space: 1 point for every 1% above 90% full.
///   (The founder approved that these cost points; the amounts are drafts.)
/// States what was measured; what can't be tied to an update's own programs goes under "Everything else", never blamed.
/// </summary>
public static class PcScore
{
    public const double PointsPerPercent = 0.5, PointsPerStartup = 1, FullFrom = 90, PointsPerFullPercent = 1;
    private const int UpdatesShown = 5;

    /// <summary>Null when the PC's usual drive writes aren't known yet: no score is better than a made-up one.</summary>
    public static PcScoreResult? Work(PcScoreInput p)
    {
        if (p.WritesUsual is not > 0 || p.WritesNow is not double now) return null;
        double usual = p.WritesUsual.Value;
        double Points(double bytes) => Round(-bytes / usual * 100 * PointsPerPercent);

        // --- Drive writes: the updates' own programs, then everything else as what's left.
        var measured = p.Updates.Where(u => u.BytesPerDay is not null).OrderByDescending(u => Math.Abs(u.BytesPerDay!.Value)).ToList();
        var shown = measured.Where(u => Points(u.BytesPerDay!.Value) != 0).Take(UpdatesShown).ToList();
        var writes = shown.Select(u => new ScoreMove("update", u.Key, u.Name,
            $"{Count(u.Updates, "update")}, {Change(u.BytesPerDay!.Value)} a day", Points(u.BytesPerDay!.Value))).ToList();
        int otherCount = p.Updates.Except(shown).Sum(u => u.Updates), otherMeasured = measured.Except(shown).Sum(u => u.Updates);
        if (otherCount > 0)
            writes.Add(new ScoreMove("others", null, $"{Count(otherCount, "other update")}",
                otherMeasured == 0 ? "None could be measured" : $"{otherMeasured} could be measured", Points(measured.Except(shown).Sum(u => u.BytesPerDay!.Value))));

        double raw = Points(now - usual), area = Math.Min(0, raw);
        double rest = Round(raw - writes.Sum(m => m.Points));
        // An update's programs are averaged since the update; the PC's total compares typical days. So what's left is only
        // described as "wrote less" or "more" when the other programs' own figures say the same.
        bool less = rest > 0 && p.RestNow < p.RestUsual, more = rest < 0 && p.RestNow > p.RestUsual;
        string restSays = less ? "The rest of the PC wrote less than usual" : more ? "The rest of the PC wrote more than usual" : "What's left after the lines above";
        // Writing less only wins back what was lost: take the surplus off the gains, the rest of the PC first.
        double surplus = Round(Math.Max(0, raw));
        double Trim(double gain) { double cut = Math.Min(Math.Max(0, gain), surplus); surplus = Round(surplus - cut); return Round(gain - cut); }
        rest = Trim(rest);
        for (int i = writes.Count - 1; i >= 0 && surplus > 0; i--) writes[i] = writes[i] with { Points = Trim(writes[i].Points) };

        var moves = new List<ScoreMove>(writes);
        if (p.NewAtStartup.Count > 0)
            moves.Add(new ScoreMove("startup", null, "New at start-up", string.Join(", ", p.NewAtStartup), -p.NewAtStartup.Count * PointsPerStartup));
        foreach (var (what, percent) in p.LimitsLowered.Where(l => l.Percent > 0))
            moves.Add(new ScoreMove("limits", null, "Hardware limit lowered", what, Round(-percent * PointsPerPercent)));
        var full = p.Drives.Where(d => d.PercentFull > FullFrom).ToList();
        foreach (var d in full)
            moves.Add(new ScoreMove("space", null, $"Drive {d.Drive} is nearly full", $"{d.PercentFull:0}% full", Round(-(d.PercentFull - FullFrom) * PointsPerFullPercent)));
        double? memory = Over(p.MemoryUsual, p.MemoryNow), processor = Over(p.ProcessorUsual, p.ProcessorNow);
        if (memory > 0) moves.Add(new ScoreMove("memory", null, "Memory", $"{memory:0}% more in use than usual", Round(-memory.Value * PointsPerPercent)));
        if (processor > 0) moves.Add(new ScoreMove("processor", null, "Processor", $"{processor:0}% more in use than usual", Round(-processor.Value * PointsPerPercent)));
        moves.Add(new ScoreMove("rest", null, "Everything else", restSays, rest));
        moves.RemoveAll(m => m.Points == 0 && m.Kind is not ("others" or "rest"));

        double score = Math.Max(0, Round(100 + moves.Sum(m => m.Points)));

        // --- The areas, one short fact each.
        double percentOver = (now / usual - 1) * 100;
        ScoreArea Used(string name, double? over) => over is not double o
            ? new(name, p.MemoryKnownFrom is null ? "Usual not known yet" : $"Usual known from {p.MemoryKnownFrom}", "waiting")
            : new(name, o >= 1 ? $"{o:0}% more than usual" : o <= -1 ? $"{-o:0}% less than usual" : "As usual", Round(-o * PointsPerPercent) < 0 ? "cost" : "ok");
        var fullest = p.Drives.OrderByDescending(d => d.PercentFull).FirstOrDefault();
        var areas = new List<ScoreArea>
        {
            new("Drive writes", percentOver >= 1 ? $"{percentOver:0}% more than usual" : percentOver <= -1 ? $"{-percentOver:0}% less than usual" : "As usual", area < 0 ? "cost" : "ok"),
            new("Start-up", p.NewAtStartup.Count == 0 ? "Nothing new" : Count(p.NewAtStartup.Count, "new program"), p.NewAtStartup.Count > 0 ? "cost" : "ok"),
            new("Hardware limits", p.LimitsLowered.Count == 0 ? "None lowered" : $"{p.LimitsLowered.Count} lowered", p.LimitsLowered.Count > 0 ? "cost" : "ok"),
            p.Drives.Count == 0 ? new("Drive space", "Not read yet", "waiting") : new("Drive space", $"{fullest.Drive} is {fullest.PercentFull:0}% full", full.Count > 0 ? "cost" : "ok"),
            Used("Memory", memory),
            Used("Processor", processor),
        };

        double byUpdates = Round(moves.Where(m => m.Kind is "update" or "others").Sum(m => m.Points));
        string summary = byUpdates < 0 ? $"30 days of updates cost it {-byUpdates:0.0} points."
            : byUpdates > 0 ? $"30 days of updates won back {byUpdates:0.0} points." : "30 days of updates didn't move it.";
        if (rest > 0 && less) summary += " The rest of the PC wrote less than usual and made up for " + (byUpdates < 0 && rest >= -byUpdates ? "that." : "part of what was lost.");
        else if (rest < 0 && more) summary += $" The rest of the PC wrote more than usual, which cost {-rest:0.0}.";
        string headline = score >= 95 ? "Your PC runs about as it usually does"
            : score >= 85 ? "Your PC works a little harder than usual"
            : "Your PC works harder than usual";
        return new PcScoreResult(score, headline, summary, areas, moves);
    }

    private static double Round(double v) => Math.Round(v, 1, MidpointRounding.AwayFromZero) + 0.0;

    private static double? Over(double? usual, double? now) => usual is > 0 && now is double n ? (n / usual.Value - 1) * 100 : null;

    private static string Count(int n, string one) => $"{n} {one}{(n == 1 ? "" : "s")}";

    private static string Change(double bytes) => $"{Format.Size((long)Math.Abs(bytes))} {(bytes < 0 ? "less" : "more")}";
}
