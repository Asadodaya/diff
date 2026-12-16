using System.Globalization;
using RigDiff.Core;

namespace RigDiff.App;

/// <summary>
/// The checklist on an update's page while Diff checks it (docs/update-check-journey.md; mockup
/// docs/design/after-update.html, approved by the founder on Dec 15, 2026). Every line comes from what Diff has
/// actually recorded for this update; nothing is shown as measuring unless Diff really measures it.
/// </summary>
internal static class UpdateChecks
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <param name="State">done, measuring, waiting or none (not possible for this update).</param>
    /// <param name="Share">How far along, 0 to 1.</param>
    public sealed record Check(string Name, string State, double Share, string Note);

    /// <param name="Watching">While the first 2 hours run: until when, e.g. "07:37"; else null.</param>
    /// <param name="NotYet">What Diff doesn't measure for updates yet, said plainly.</param>
    public sealed record Result(IReadOnlyList<Check> Checks, int Done, int Total, string Next, string? Watching, string NotYet);

    public static Result? For(Database.StoredUpdate s, bool beforeWatching, IReadOnlyList<StoredFinding> findings,
        UpdateScores.Result? scored, DateTime? lastHistoryRead, DateTime now)
    {
        var u = s.Update;
        if (!u.Succeeded || scored is null) return null;
        var checks = new List<Check> { new("Update details recorded", "done", 1, "") };

        // What it changed: the snapshot after the update compared with the one before (the service, a few minutes after).
        int changes = findings.Count(f => f.Area is not "Early warning");
        if (beforeWatching) checks.Add(new("Changes on your PC listed", "none", 0, "Not possible: Diff wasn't running yet when it was installed."));
        else if (changes > 0 || now - s.SeenAt > TimeSpan.FromMinutes(15))
            checks.Add(new("Changes on your PC listed", "done", 1, changes == 0
                ? "Nothing changed: no apps, drivers, services, scheduled tasks or start-up items."
                : $"{changes} change{(changes == 1 ? "" : "s")} recorded."));
        else checks.Add(new("Changes on your PC listed", "measuring", 0.5, "Comparing with the snapshot from before the update, once installers have finished."));

        // The first 2 hours: severe problems are said at once (the service's early warning).
        var until = s.SeenAt + EarlyWarningWatch.WatchFor;
        int warnings = findings.Count(f => f.Area == "Early warning");
        string? watching = null;
        if (beforeWatching) checks.Add(new("Early warning check", "none", 0, "Not possible: Diff wasn't running yet when it was installed."));
        else if (now < until)
        {
            watching = until.ToString("HH:mm", Inv);
            checks.Add(new("Early warning check", "measuring", Share(now - s.SeenAt, EarlyWarningWatch.WatchFor),
                $"Checking closely until {watching} for anything severe." + (warnings > 0 ? $" {Times(warnings, "early warning")} so far." : "")));
        }
        else checks.Add(new("Early warning check", "done", 1, warnings == 0 ? "Nothing severe in the first 2 hours." : $"{Times(warnings, "early warning")} in the first 2 hours, listed under All the details."));

        // The score's parts, each as measured so far.
        string nextRead = lastHistoryRead is DateTime r ? $" Diff reads them once a day; next around {Next(r.AddDays(1), now)}." : "";
        foreach (var p in scored.Score.Parts)
        {
            string name = p.Name switch { "Background" => "New things at start-up", "Space used" => "Drive space used", _ => p.Name };
            if (p.Score is not null) { checks.Add(new(name, "done", 1, p.Detail)); continue; }
            if (beforeWatching || p.Detail.StartsWith("Not recorded", StringComparison.Ordinal) || p.Detail.StartsWith("Installed together", StringComparison.Ordinal))
            {
                checks.Add(new(name, "none", 0, p.Detail));
                continue;
            }
            if (p.Name == "Space used") { checks.Add(new(name, "done", 1, p.Detail)); continue; } // "No change in drive space recorded."
            if (p.Name == "Drive writes")
                checks.Add(new(name, u.HasTime ? "waiting" : "none", 0, u.HasTime
                    ? "Waiting for Windows' records of the hours after the update." + nextRead
                    : "Not possible: Windows doesn't record what time this update was installed."));
            else
            {
                // Memory and processor: Diff's own daily records, a few days before and at least one full day since.
                double days = Math.Clamp((now.Date - u.When.Date).TotalDays - 1, 0, 1);
                checks.Add(new(name, days > 0 ? "measuring" : "waiting", days > 0 ? 0.5 : 0,
                    $"Needs a full day of use since the update (from {u.When.Date.AddDays(1).ToString("d MMMM", Inv)}) and a few days of Diff's records before it."));
            }
        }

        // The final result: day 7.
        int day = Math.Max(1, (int)Math.Ceiling((now - u.When).TotalDays));
        var final = u.When.Date.AddDays(Scoring.WatchDays + 1);
        if (beforeWatching) checks.Add(new("Final result", day > Scoring.WatchDays ? "done" : "measuring", Math.Min(1, day / (double)Scoring.WatchDays), "From Windows' records only."));
        else checks.Add(day > Scoring.WatchDays
            ? new("Final result", "done", 1, $"Final since {final.ToString("d MMMM", Inv)}.")
            : new("Final result", "measuring", day / (double)(Scoring.WatchDays + 1), $"Day {day} of 7. Final on {final.ToString("d MMMM", Inv)}."));

        var counted = checks.Where(c => c.State != "none").ToList();
        int done = counted.Count(c => c.State == "done");
        string next = scored.Score.Score is not null
            ? day > Scoring.WatchDays ? "Final result" : $"Early result now · final on {final.ToString("d MMMM", Inv)}"
            : u.HasTime ? "First result once drive writes, memory or processor are measured" : "No score: Windows doesn't record what time it was installed";
        return new Result(checks, done, counted.Count, next, watching,
            "Diff doesn't measure start-up time, crashes or battery for updates yet.");
    }

    private static double Share(TimeSpan part, TimeSpan whole) => Math.Clamp(part / whole, 0, 1);

    private static string Times(int n, string what) => n == 1 ? $"1 {what}" : $"{n} {what}s";

    private static string Next(DateTime at, DateTime now) =>
        at <= now ? "now" : at.Date == now.Date ? at.ToString("HH:mm", Inv) : at.ToString("d MMMM, HH:mm", Inv);
}
