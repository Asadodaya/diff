using System.Globalization;
using System.Text.RegularExpressions;

namespace RigDiff.Core;

/// <summary>One part of an update's score, out of 5 (null = not measured yet).</summary>
/// <param name="Detail">In plain words, with numbers, e.g. "2.3x more than before (59 MB vs 25 MB an hour)".</param>
public sealed record ScorePart(string Name, double? Score, string Detail);

/// <summary>An update's score out of 10, from its parts.</summary>
/// <param name="Stage">"Early" during the 7-day watch, "Final" after it.</param>
/// <param name="Level">"ok", "watch" or "bad".</param>
/// <param name="Reason">Why it's flagged, in plain words (null when nothing stands out).</param>
public sealed record UpdateScore(double? Score, string Stage, string Level, IReadOnlyList<ScorePart> Parts, string? Reason)
{
    /// <summary>Flagged updates go on the Suspect list (founder: a bad driver must be highlighted, not averaged away).</summary>
    public bool Suspect => Level is "watch" or "bad";
}

/// <summary>
/// Step 5 scoring, founder's rules (Dec 10, 2026):
/// - each part is scored out of 5 against the PC's own history (before the update / previous updates of the same kind);
///   5 = as good or better, lower = worse: an update that takes more memory, drive writes or space isn't efficient;
/// - the update is rated out of 10 from its parts (average, doubled);
/// - a bad part pulls the whole score down hard: any part at 1 or below caps the update at 4 ("Problem found"),
///   any part at 2.5 or below caps it at 7 ("Worth watching") (Claude's proposal for "affected more", accepted);
///   a score below 7 is also "Worth watching", so it's highlighted, not passed as OK;
/// - early score from day 1, final score when the 7-day watch ends;
/// - security updates are scored too, with a "Security fix" label (never "don't install").
/// The bands below are drafts to tune with real data.
/// </summary>
public static partial class Scoring
{
    public const int WatchDays = 7;
    public const double BadPart = 1, WatchPart = 2.5;
    public const double BadCap = 4, WatchCap = 7;

    /// <summary>Drive writes of the update's own apps, per hour they ran, after vs before.</summary>
    public static ScorePart DriveWrites(IReadOnlyList<AppBeforeAfter> related, string? earlyWarning)
    {
        if (earlyWarning is not null) return new ScorePart("Drive writes", 1, earlyWarning);
        var measured = related.Where(r => r.BeforeHours > 0 && r.AfterHours > 0).ToList();
        if (measured.Count == 0) return new ScorePart("Drive writes", null, "Not measured yet: needs a few hours of Windows' records after the update.");
        // The worst of the update's own programs decides (a bad one isn't averaged away by quiet ones).
        return measured
            .Select(r => (r, p: Ratio("Drive writes", r.BeforePerHour, r.AfterPerHour, 20 * Format.MB, 100 * Format.MB,
                $"{Format.Size((long)r.AfterPerHour)} vs {Format.Size((long)r.BeforePerHour)} an hour before")))
            .OrderBy(x => x.p.Score).ThenByDescending(x => x.r.AfterPerHour)
            .Select(x => x.p with { Detail = $"{x.r.App}: {x.p.Detail}" })
            .First();
    }

    /// <summary>Memory of the update's own apps (RigDiff's own daily records), after vs before.</summary>
    public static ScorePart Memory(double? before, double? after)
    {
        if (before is not double b || after is not double a) return new ScorePart("Memory", null, "Not measured yet: needs a few days of RigDiff's records before and after.");
        return Ratio("Memory", b, a, 100 * Format.MB, 1024 * Format.MB, $"{Format.Size((long)a)} vs {Format.Size((long)b)} before");
    }

    /// <summary>Processor share of the update's own apps (RigDiff's own daily records), after vs before.</summary>
    public static ScorePart Processor(double? before, double? after)
    {
        if (before is not double b || after is not double a) return new ScorePart("Processor", null, "Not measured yet: needs a few days of RigDiff's records before and after.");
        return Ratio("Processor", b, a, 2, 10, $"{a:0.#}% vs {b:0.#}% before");
    }

    /// <summary>Drive space the update used, compared with previous updates of the same kind when known.</summary>
    public static ScorePart Space(double? usedBytes, IReadOnlyList<double> previousOfSameKind, bool sharedWithOthers)
    {
        if (sharedWithOthers) return new ScorePart("Space used", null, "Installed together with other updates, so the space can't be split between them.");
        if (usedBytes is not double used) return new ScorePart("Space used", null, "No change in drive space recorded.");
        if (used <= 1024 * Format.MB) return new ScorePart("Space used", 5, $"{Format.Size((long)Math.Max(0, used))}");
        if (previousOfSameKind.Count >= 2)
        {
            double usual = previousOfSameKind.OrderBy(v => v).ElementAt(previousOfSameKind.Count / 2);
            double t = usual > 0 ? used / usual : 99;
            double s = t <= 1.5 ? 5 : t <= 3 ? 4 : t <= 5 ? 3 : 2;
            return new ScorePart("Space used", s, $"{Format.Size((long)used)}; similar updates usually take {Format.Size((long)usual)}");
        }
        double score = used <= 5 * 1024 * Format.MB ? 4 : used <= 10 * 1024 * Format.MB ? 3 : used <= 20 * 1024 * Format.MB ? 2 : 1;
        return new ScorePart("Space used", score, Format.Size((long)used));
    }

    /// <summary>Hardware limits (graphics card power, memory speed, BIOS settings) lowered by the update.</summary>
    public static ScorePart HardwareLimits(IReadOnlyList<string> lowered) =>
        lowered.Count > 0
            ? new ScorePart("Hardware limits", 1, string.Join(" ", lowered))
            : new ScorePart("Hardware limits", 5, "Nothing lowered");

    /// <summary>New background work: start-up items added, services switched to start automatically.</summary>
    public static ScorePart Background(int added, bool recorded) =>
        !recorded ? new ScorePart("Background", null, "Not recorded: RigDiff wasn't watching yet.")
        : new ScorePart("Background", added == 0 ? 5 : added <= 2 ? 4 : 3,
            added == 0 ? "Nothing new starts with Windows" : $"{added} new thing{(added == 1 ? "" : "s")} start{(added == 1 ? "s" : "")} with Windows");

    /// <summary>"5 = as good or better; lower = worse." Small amounts never count as a problem.</summary>
    private static ScorePart Ratio(string name, double before, double after, double minWorth, double minBad, string amounts)
    {
        if (after < minWorth) return new ScorePart(name, 5, $"Too little to matter ({amounts})");
        if (before <= 0) return new ScorePart(name, 3, $"New: {amounts}");
        double t = after / before;
        double s = t <= 1.25 ? 5 : t <= 2 ? 4 : t <= 5 ? 3 : t <= 10 ? 2 : 1;
        if (s <= BadPart && after < minBad) s = 2;     // "problem" only when it's also a lot
        string change = t >= 1.25 ? $"{X(t)} more" : t <= 0.8 ? $"{X(1 / t)} less" : "about the same";
        return new ScorePart(name, s, $"{change} ({amounts})");
    }

    private static string X(double t) => (t >= 10 ? t.ToString("0", CultureInfo.InvariantCulture) : t.ToString("0.#", CultureInfo.InvariantCulture)) + "x";

    /// <summary>The update's score out of 10 from its parts, with the founder's caps.</summary>
    public static UpdateScore Combine(IReadOnlyList<ScorePart> parts, DateTime installed, bool securityFix)
    {
        int day = Math.Max(1, (int)Math.Ceiling((DateTime.Now - installed).TotalDays));
        string stage = day > WatchDays ? "Final" : "Early";
        var measured = parts.Where(p => p.Score is not null).ToList();
        // A score needs something real measured: drive writes, memory, processor or space.
        if (!measured.Any(p => p.Name is "Drive writes" or "Memory" or "Processor" or "Space used"))
            return new UpdateScore(null, stage, "none", parts, null);

        double score = Math.Round(measured.Average(p => p.Score!.Value) * 2, 1);
        var worst = measured.OrderBy(p => p.Score).First();
        string level = "ok";
        string? reason = null;
        if (worst.Score <= BadPart) { score = Math.Min(score, BadCap); level = "bad"; reason = $"{worst.Name}: {worst.Detail}"; }
        else if (worst.Score <= WatchPart) { score = Math.Min(score, WatchCap); level = "watch"; reason = $"{worst.Name}: {worst.Detail}"; }
        else if (score < WatchCap) { level = "watch"; reason = $"Not efficient: {worst.Name.ToLowerInvariant()} {worst.Detail}"; }
        else if (worst.Score < 4) reason = $"Not efficient: {worst.Name.ToLowerInvariant()} {worst.Detail}";
        else if (worst.Score < 5) reason = $"A little worse: {worst.Name.ToLowerInvariant()} {worst.Detail}";
        if (securityFix && level != "ok") reason += " It's a security fix: wait a week or install it, don't skip it.";
        return new UpdateScore(score, stage, level, parts, reason);
    }

    /// <summary>"Drive C: 5.07 GB more used (now ...)" → bytes (negative for "less used"); null if not that sentence.</summary>
    public static double? SpaceFromSentence(string sentence)
    {
        var m = SpaceRegex().Match(sentence);
        if (!m.Success) return null;
        double n = double.Parse(m.Groups[1].Value.Replace(",", ""), CultureInfo.InvariantCulture);
        double unit = m.Groups[2].Value switch { "KB" => 1024, "MB" => Format.MB, "GB" => 1024 * Format.MB, "TB" => 1024d * 1024 * Format.MB, _ => 1 };
        return (m.Groups[3].Value == "more" ? 1 : -1) * n * unit;
    }

    [GeneratedRegex(@"^Drive \S+ ([\d.,]+) (KB|MB|GB|TB) (more|less) used")]
    private static partial Regex SpaceRegex();

    /// <summary>Windows security fixes and Defender updates get the "Security fix" label.</summary>
    public static bool IsSecurityFix(UpdateEvent u) =>
        u.Kind == UpdateKind.Windows && (u.Name.Contains("Security", StringComparison.OrdinalIgnoreCase)
                                         || u.Name.Contains("Malicious Software Removal", StringComparison.OrdinalIgnoreCase)
                                         || u.Name.Contains("Defender", StringComparison.OrdinalIgnoreCase));
}
