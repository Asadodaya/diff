using RigDiff.Core;

namespace RigDiff.App;

/// <summary>
/// Gathers what Diff measured for each update and scores it with the founder's rules (RigDiff.Core.Scoring).
/// Also: how previous updates of the same kind scored, so a bad one stands out against its own history.
/// </summary>
internal sealed class UpdateScores
{
    public sealed record Result(UpdateScore Score, string? History, bool SecurityFix);

    private readonly Dictionary<long, Result> _results = [];

    public Result? For(long id) => _results.GetValueOrDefault(id);

    public UpdateScores(Database db, IReadOnlyList<Database.StoredUpdate> stored, Func<Database.StoredUpdate, IReadOnlyList<StoredFinding>> findingsFor)
    {
        var appDays = db.AppDaysSince(DateTime.Now.Date.AddDays(-45));
        var scores = new List<(Database.StoredUpdate S, string Key, UpdateScore Score, double? Space)>();
        foreach (var s in stored.Where(x => x.Update.Succeeded).OrderBy(x => x.Update.When))
        {
            var u = s.Update;
            var findings = findingsFor(s);
            bool beforeWatching = s.SeenAt - u.When > TimeSpan.FromHours(6);
            int together = stored.Count(o => o.SeenAt == s.SeenAt) - 1;
            string key = $"{u.Kind}|{u.Package ?? Format.NameWithoutVersion(u.Name, u.ToVersion)}";

            var related = db.ImpactFor(s.Id).Where(i => i.Related).Select(i => i.App).ToList();
            // An early warning counts against this update only when the app writing heavily is one of its own
            // (Diff doesn't guess the cause: an unrelated app writing a lot around the same time isn't this update's fault).
            string? warning = findings
                .Where(f => f.Area == "Early warning" && f.Level == "Problem found")
                .Select(f => f.Sentence.StartsWith("Early warning: ", StringComparison.Ordinal) ? f.Sentence["Early warning: ".Length..] : f.Sentence)
                .FirstOrDefault(w => BelongsTo(w, u, related));

            // Memory and processor of the update's own apps: RigDiff's daily records, the week before vs since.
            var names = related.Select(r => r.App).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var mine = appDays.Where(d => names.Contains(d.App)).ToList();
            var before = mine.Where(d => d.Day < u.When.Date && d.Day >= u.When.Date.AddDays(-7)).GroupBy(d => d.Day).ToList();
            var after = mine.Where(d => d.Day > u.When.Date).GroupBy(d => d.Day).ToList();
            double? Med(IEnumerable<double> v) { var l = v.OrderBy(x => x).ToList(); return l.Count == 0 ? null : l[l.Count / 2]; }
            double? memBefore = before.Count >= 2 ? Med(before.Select(g => (double)g.Sum(d => d.MemoryMedian))) : null;
            double? memAfter = after.Count >= 1 ? Med(after.Select(g => (double)g.Sum(d => d.MemoryMedian))) : null;
            double Cpu(IGrouping<DateTime, AppDay> g) => g.Sum(d => d.SampledSeconds > 0 ? d.ProcessorSeconds / d.SampledSeconds / Environment.ProcessorCount * 100 : 0);
            double? cpuBefore = before.Count >= 2 ? Med(before.Select(Cpu)) : null;
            double? cpuAfter = after.Count >= 1 ? Med(after.Select(Cpu)) : null;

            double? space = beforeWatching ? null
                : findings.Where(f => f.Area == "Drive space").Select(f => Scoring.SpaceFromSentence(f.Sentence)).Where(v => v > 0).Sum();
            if (space == 0) space = null;
            var previousSpace = scores.Where(x => x.Key == key && x.Space is not null).Select(x => x.Space!.Value).ToList();

            var lowered = findings.Where(f => f.Area is "Hardware limits" or "BIOS" && f.Level == "Worth watching").Select(f => f.Sentence).ToList();
            // Windows' own download and installer services switch between automatic and manual by themselves all the time
            // (seen on the founder's PC, Dec 2026), so they never count as an update's new background work.
            int background = findings.Count(f => !f.Sentence.Contains("(BITS)") && !f.Sentence.Contains("(TrustedInstaller)") && (
                (f.Area == "Start-up items" && f.Sentence.StartsWith("Starts with Windows now", StringComparison.Ordinal) && f.Sentence.EndsWith("switched on", StringComparison.Ordinal))
                || (f.Area == "Services" && (f.Sentence.Contains(", starts automatically") || f.Sentence.Contains(": now starts automatically")))));

            var parts = new List<ScorePart>
            {
                Scoring.DriveWrites(related, warning),
                Scoring.Memory(memBefore, memAfter),
                Scoring.Processor(cpuBefore, cpuAfter),
                Scoring.Space(space, previousSpace, together > 0),
                Scoring.Background(background, !beforeWatching),
            };
            if (u.Kind is UpdateKind.Driver or UpdateKind.Firmware or UpdateKind.Windows) parts.Add(Scoring.HardwareLimits(lowered));
            var score = Scoring.Combine(parts, u.When, Scoring.IsSecurityFix(u));

            var earlier = scores.Where(x => x.Key == key && x.Score.Score is not null).Select(x => x.Score.Score!.Value).ToList();
            string? history = earlier.Count == 0 ? null
                : $"Previous {Format.NameWithoutVersion(u.Name, u.ToVersion)} updates: {earlier.Average():0.0} on average ({earlier.Count}).";
            _results[s.Id] = new Result(score, history, Scoring.IsSecurityFix(u));
            scores.Add((s, key, score, space));
        }
    }

    /// <summary>"nvcontainer.exe writes about ..." belongs to the update if that app is one of its own.</summary>
    private static bool BelongsTo(string warning, UpdateEvent u, IReadOnlyList<AppBeforeAfter> related)
    {
        int at = warning.IndexOf(" writes about", StringComparison.Ordinal);
        if (at <= 0) return false;
        string app = warning[..at];
        string bare = app.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? app[..^4] : app;
        return related.Any(r => r.App.Equals(app, StringComparison.OrdinalIgnoreCase))
               || (bare.Length >= 4 && u.Name.Contains(bare, StringComparison.OrdinalIgnoreCase));
    }
}
