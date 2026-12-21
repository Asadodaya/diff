using System.Globalization;
using System.Text.Json;
using RigDiff.Core;

namespace RigDiff.App;

/// <summary>
/// Everything the screens show, gathered from RigDiff's local database (read-only) and the PC itself.
/// Plain words are made here, in C#, so the screens only lay them out.
/// </summary>
internal static class AppData
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static string BuildJson()
    {
        // The product's name on screen is Diff (founder, Dec 7, 2026); older sentences in the database still say RigDiff.
        try { return JsonSerializer.Serialize(Build(), Json).Replace("RigDiff", "Diff"); }
        catch (Exception e) { return JsonSerializer.Serialize(new { error = $"Could not read Diff's data: {e.Message}" }, Json); }
    }

    private static object Build()
    {
        if (!File.Exists(Database.DefaultPath))
            return new { error = "No data yet. RigDiff's background service collects it: run 'rigdiff service install' as administrator." };

        using var db = new Database(readOnly: true);
        var stored = db.UpdatesSince(DateTime.Now.Date.AddDays(-30));
        // The update's findings are recorded after RigDiff first saw it, until the next batch of updates arrived.
        var batchStarts = stored.Select(s => s.SeenAt).Distinct().OrderBy(t => t).ToList();

        IReadOnlyList<StoredFinding> FindingsFor(Database.StoredUpdate s)
        {
            var next = batchStarts.FirstOrDefault(t => t > s.SeenAt);
            var windowEnd = next == default ? s.SeenAt.AddHours(6) : (next < s.SeenAt.AddHours(6) ? next : s.SeenAt.AddHours(6));
            // Speed up answers belong to the update they were asked for (shown with it), not to whatever came before them.
            return db.FindingsBetween(s.SeenAt, windowEnd).Where(f => f.Area is not ("Updates" or "Speed up")).ToList();
        }
        var scores = new UpdateScores(db, stored, FindingsFor);
        var pc = PcScoreData.Build(db, stored, FindingsFor, scores);
        var icons = new AppIcons();
        var lastRead = db.LastHistoryRead;
        var baseline = BaselineStore.Load();
        var speedUps = SpeedUp.Load();
        var rigTest = RigTest.Load();
        var asked = SpeedUp.Pending();
        var speeding = speedUps.FirstOrDefault(r => r.State == "running");
        bool keptGoing = asked.Any(k => k.KeepGoing && speedUps.Any(r => r.State == "running" && r.UpdateId == k.UpdateId));
        // While a Speed up runs, a game pauses it in the service (which writes nothing then); the screen looks for itself.
        var gameNow = speeding is not null ? GameDetector.Detect() : null;
        var power = PowerData.Load(db);

        var updates = new List<object>();
        foreach (var s in stored)
        {
            var u = s.Update;
            var findings = FindingsFor(s);
            int together = stored.Count(o => o.SeenAt == s.SeenAt) - 1;
            bool beforeWatching = s.SeenAt - u.When > TimeSpan.FromHours(6); // already installed when RigDiff first looked

            var impact = db.ImpactFor(s.Id);
            var rows = impact.Select(i => Row(i.App, i.Related)).ToList();
            var worst = impact.Where(i => i.Related).Select(i => (i, Rate(i.App))).OrderByDescending(x => x.Item2 == "bad" ? 2 : x.Item2 == "watch" ? 1 : 0).FirstOrDefault();
            string? impactLevel = worst.i is not null && worst.Item2 is "bad" or "watch" ? worst.Item2 : null;
            string? impactSentence = impactLevel is null ? null : ImpactSentence(worst.i!.App);

            string level, verdict;
            // Early warnings show in their own box; they count against this update only through its score
            // (when the app writing heavily is one of the update's own), never by timing alone.
            var problem = findings.FirstOrDefault(f => f.Level == "Problem found" && f.Area != "Early warning");
            var watch = findings.FirstOrDefault(f => f.Level == "Worth watching" && f.Area != "Early warning");
            if (!u.Succeeded) { level = "watch"; verdict = "This update failed to install."; }
            else if (problem is not null) { level = "bad"; verdict = problem.Sentence; }
            else if (watch is not null) { level = "watch"; verdict = watch.Sentence; }
            else if (impactLevel is not null) { level = impactLevel; verdict = impactSentence!; }
            else if (beforeWatching && impact.Count > 0) { level = "none"; verdict = "Installed before Diff was running. Windows' own records give a before and after."; }
            else if (beforeWatching) { level = "none"; verdict = "Installed before Diff was running, so there's no before and after for it yet."; }
            else { level = "ok"; verdict = "Nothing alarming so far."; }

            // Step 5: the score. A flagged part is highlighted even when nothing else stood out (founder, Dec 10).
            var sc = scores.For(s.Id);
            int Rank(string l) => l == "bad" ? 2 : l == "watch" ? 1 : 0;
            if (sc is { Score.Reason: string why } && Rank(sc.Score.Level) > Rank(level)) { level = sc.Score.Level; verdict = why; }

            int day = Math.Max(1, (int)Math.Ceiling((DateTime.Now - u.When).TotalDays));
            string checking = !u.Succeeded ? "Didn't install"
                : beforeWatching ? "Not checked"
                : day > 7 ? (sc?.Score.Score is double final ? $"Final result: {final.ToString("0.#", Inv)} out of 10, after 7 days of normal use" : "Checked for 7 days")
                : $"Checking: day {day} of up to 7";

            string changed = !u.Succeeded ? "Nothing: it didn't install."
                : beforeWatching
                ? "Not recorded: Diff wasn't running yet."
                : findings.Count == 0
                    ? "Nothing recorded: no apps, drivers, services, scheduled tasks or start-up items changed."
                    : "";

            var story = UpdateStory.For(u, impact.Where(i => i.Related).Select(i => i.App).ToList(), sc, level, verdict, beforeWatching);
            string? replacedBy = ReplacedBy(u, stored);
            var suggestion = Suggestions.For(u, level, sc?.Score.Score, sc?.Score.Stage, sc?.Score.Reason ?? (level is "bad" or "watch" ? verdict : null),
                sc?.SecurityFix == true, replacedBy);
            // An early spike that has come down again: nothing to do now; the steps stay at hand in case it climbs.
            if (story.CameDown && suggestion is { Action: "go-back" or "wait" })
                suggestion = suggestion with
                {
                    Headline = "Nothing for now, as it's coming down",
                    Why = suggestion.Action == "go-back" && u.FromVersion is not null ? $"If it climbs again, go back to {u.FromVersion}." : "Diff keeps checking it.",
                    Action = "watch",
                };

            updates.Add(new
            {
                id = s.Id,
                day = u.When.ToString("yyyy-MM-dd", Inv),
                dayText = u.When.ToString("d MMMM", Inv),
                cat = u.Kind switch { UpdateKind.StoreApp => "store", UpdateKind.DesktopApp => "desktop", UpdateKind.Windows => "windows", _ => "driver" },
                failed = !u.Succeeded,
                replaced = replacedBy is not null,
                icon = icons.ForUpdate(u),
                story,
                kind = UpdateText.KindLabel(u.Kind),
                name = Format.NameWithoutVersion(u.Name, u.ToVersion),
                versions = u.FromVersion is not null && u.ToVersion is not null && u.FromVersion != u.ToVersion
                    ? $"{u.FromVersion} → {u.ToVersion}"
                    : u.ToVersion ?? "",
                when = u.HasTime ? u.When.ToString("d MMM, HH:mm", Inv) : u.When.ToString("d MMM", Inv),
                whenLong = u.HasTime ? u.When.ToString("d MMM yyyy 'at' HH:mm", Inv) : u.When.ToString("d MMM yyyy", Inv),
                describe = UpdateText.Describe(u),
                score = sc?.Score.Score,
                scoreStage = sc?.Score.Stage,
                scoreLevel = sc?.Score.Level,
                scoreReason = sc?.Score.Reason,
                scoreHistory = sc?.History,
                whole = pc.Groups.GetValueOrDefault(s.Id),
                suspect = sc?.Score.Suspect == true,
                security = sc?.SecurityFix == true,
                parts = sc?.Score.Parts.Select(p => new { p.Name, p.Score, p.Detail }).ToList(),
                power = u.Succeeded ? power.ForUpdate(u, impact.Where(i => i.Related && !UpdateImpact.IsInstaller(i.App.App)).Select(i => i.App.App).ToList(),
                    stored.Count(o => o.Id != s.Id && o.Update.Succeeded && Math.Abs((o.Update.When - u.When).TotalDays) <= 7)) : null,
                suggestion,
                level,
                verdict,
                checking,
                checks = UpdateChecks.For(s, beforeWatching, findings, sc, lastRead, DateTime.Now),
                explain = UpdateExplain.For(u, level, verdict, sc?.Score.Suspect == true, impact.Where(i => i.Related).Select(i => i.App).ToList(),
                    suggestion, stored, baseline),
                speedUp = SpeedUpData(s, u, beforeWatching, day, level, speedUps, asked, keptGoing, gameNow, lastRead, rigTest.FirstOrDefault(r => r.UpdateId == s.Id)),
                beforeWatching,
                together,
                changed,
                changes = findings.Where(f => f.Area != "Early warning").Select(f => new { f.Area, f.Sentence, f.Level }).ToList(),
                warnings = findings.Where(f => f.Area == "Early warning").Select(f => f.Sentence).ToList(),
                beforeAfter = rows.Where(r => r.Related).ToList(),
                elsewhere = rows.Where(r => !r.Related).ToList(),
                beforeAfterNote = !u.Succeeded ? "It didn't install, so there's no before and after."
                    : impact.Count == 0
                    ? (u.HasTime
                        ? "Worked out once a day from Windows' own records. This update's before and after will show here within a day."
                        : "Windows doesn't record the time of this update, so there's no before and after for it.")
                    : $"From Windows' own records: per hour each app ran, in the 7 days before the update and since " +
                      $"({impact[0].HoursAfter:0} hours of records, worked out {impact[0].ComputedAt.ToString("d MMM 'at' HH:mm", Inv)})." +
                      (stored.Any(o => o.Update.When > u.When && o.Update.HasTime) ? " Updates installed since can also play a part." : ""),
            });
        }

        var status = RigDiff.Service.ServiceLoop.ReadStatus();
        return Wrap(updates, pc.Screen, db, status, icons, power, stored);
    }

    /// <summary>
    /// Check now (founder, Dec 16, 2026): one button per update, and answers that get surer over time: a first look
    /// after 10 minutes, the early answer after 2 hours, the final result after 7 days of normal use. Without Check now,
    /// only the 7-day check runs. Null once the final result is in, or when the update can't be checked.
    /// </summary>
    private static object? SpeedUpData(Database.StoredUpdate s, UpdateEvent u, bool beforeWatching, int day, string level,
        List<SpeedUpResult> results, List<SpeedUpRequest> asked, bool keptGoing, RunningGame? gameNow, DateTime? lastRead, RigTestShare? test)
    {
        if (beforeWatching || !u.Succeeded || day > Scoring.WatchDays) return null;
        var final = u.When.Date.AddDays(Scoring.WatchDays + 1).ToString("d MMMM", Inv);
        var mine = results.LastOrDefault(r => r.UpdateId == s.Id);
        bool running = mine?.State == "running";
        string state = asked.Any(a => !a.KeepGoing && a.UpdateId == s.Id) && !running ? "asked" : mine?.State ?? "ready";
        var firstDue = mine is null ? (DateTime?)null : mine.Started + SpeedUp.FirstLookAfter;
        return new
        {
            today = level == "ok" ? $"Day {day} of 7: nothing alarming so far. Each day of normal use makes the result more certain."
                : $"Day {day} of 7. Each day of normal use makes the result more certain.",
            day,
            final,
            state,
            started = mine?.Started.ToString("HH:mm", Inv),
            firstDue = running && mine!.FirstAt is null && firstDue > DateTime.Now ? firstDue.Value.ToString("HH:mm", Inv) : null,
            firstAt = mine?.FirstAt?.ToString("HH:mm", Inv),
            firstLevel = mine?.FirstLevel,
            firstHeadline = mine?.FirstHeadline,
            firstFound = mine?.FirstFound,
            until = mine?.State is "running" or "waiting" ? mine.Until.ToString("HH:mm", Inv) : null,
            // "Now" shows the newest of the first look, the early answer and the latest rig test (times in milliseconds since 1970).
            firstAtMs = mine?.FirstAt is DateTime fa ? new DateTimeOffset(fa).ToUnixTimeMilliseconds() : (long?)null,
            doneMs = mine is { State: "done", Finished: DateTime fin } ? new DateTimeOffset(fin).ToUnixTimeMilliseconds() : (long?)null,
            test = test is null ? null : new { at = test.At.ToString("HH:mm", Inv), atMs = new DateTimeOffset(test.At).ToUnixTimeMilliseconds(), level = test.Level, headline = test.Headline },
            // For countdowns on screen.
            untilMs = mine?.State is "running" or "waiting" ? new DateTimeOffset(mine.Until).ToUnixTimeMilliseconds() : (long?)null,
            firstDueMs = running && mine!.FirstAt is null ? new DateTimeOffset(mine.Started + SpeedUp.FirstLookAfter).ToUnixTimeMilliseconds() : (long?)null,
            // The next read of Windows' records (once a day), when the before and after is worked out again.
            nextReportMs = lastRead is DateTime read ? new DateTimeOffset(read.AddDays(1)).ToUnixTimeMilliseconds() : (long?)null,
            paused = running && gameNow is not null && !keptGoing ? GamingData.Pretty(gameNow.Name) : null,
            keepGoing = running && gameNow is not null && !GamingChoices.HasAntiCheat(gameNow.Name, GamingChoices.GamePaths().GetValueOrDefault(gameNow.Name)),
            at = mine?.Finished?.ToString("d MMMM, HH:mm", Inv),
            level = mine?.Level,
            headline = mine?.Headline,
            found = mine?.Found,
            measured = mine?.Measured,
            elsewhere = mine?.Elsewhere,
            note = mine?.Note,
        };
    }

    /// <summary>A newer version of the same app or driver installed after this update, if any ("version 18.57950.1.0").</summary>
    private static string? ReplacedBy(UpdateEvent u, IReadOnlyList<Database.StoredUpdate> stored)
    {
        if (u.Kind is UpdateKind.Windows || u.ToVersion is null) return null;
        string name = Format.NameWithoutVersion(u.Name, u.ToVersion);
        var newer = stored.Select(s => s.Update)
            .Where(o => o.Succeeded && o.Kind == u.Kind && o.When > u.When && o.ToVersion is not null && o.ToVersion != u.ToVersion
                        && Format.NameWithoutVersion(o.Name, o.ToVersion) == name)
            .OrderByDescending(o => o.When).FirstOrDefault();
        return newer is null ? null : $"version {newer.ToVersion}";
    }

    /// <summary>One line of the "Before and after" table. Draft rules, for the founder to decide (step 5 scoring).</summary>
    private sealed record BeforeAfterRow(string App, bool Related, string Measure, string Before, string After, string Change, string Level);

    private const double Mb = 1024 * 1024;

    // Draft: 10x more and at least 100 MB an hour = bad; 2x more and at least 20 MB an hour = worth watching;
    // half or less = better; otherwise about the same.
    private static string Rate(AppBeforeAfter a) =>
        a.Times is null ? (a.AfterPerHour >= UpdateImpact.ChangeMinPerHour ? "watch" : "none")
        : a.Times >= 10 && a.AfterPerHour >= 100 * Mb ? "bad"
        : a.Times >= UpdateImpact.ChangeTimes && a.AfterPerHour >= UpdateImpact.ChangeMinPerHour ? "watch"
        : a.Times <= 1 / UpdateImpact.ChangeTimes && a.BeforePerHour >= UpdateImpact.ChangeMinPerHour ? "ok"
        : "same";

    private static string X(double times) => times.ToString(times >= 10 ? "0" : "0.#", Inv);

    private static string Hours(int h) => h == 1 ? "ran 1 hour" : $"ran {h} hours";

    private static BeforeAfterRow Row(AppBeforeAfter a, bool related)
    {
        string change = a.Times is null ? (a.AfterHours > 0 ? "New since the update" : "–")
            : a.Times >= 1.5 ? $"{X(a.Times.Value)}× more"
            : a.Times <= 1 / 1.5 ? $"{X(1 / a.Times.Value)}× less"
            : "About the same";
        return new BeforeAfterRow(a.App, related, "Drive writes an hour",
            a.BeforeHours == 0 ? "Didn't run" : $"{Format.Size(a.BeforePerHour)} · {Hours(a.BeforeHours)}",
            a.AfterHours == 0 ? "Hasn't run" : $"{Format.Size(a.AfterPerHour)} · {Hours(a.AfterHours)}",
            change, Rate(a));
    }

    private static string ImpactSentence(AppBeforeAfter a) => a.Times is null
        ? $"{a.App} writes {Format.Size(a.AfterPerHour)} an hour to your drives since this update. It didn't run in the 7 days before."
        : $"{a.App} writes {Format.Size(a.AfterPerHour)} an hour to your drives since this update: {X(a.Times!.Value)}× more than the 7 days before ({Format.Size(a.BeforePerHour)}).";

    private static object Wrap(List<object> updates, object? pc, Database db, RigDiff.Service.ServiceStatus? status, AppIcons icons,
        PowerData? power = null, IReadOnlyList<Database.StoredUpdate>? stored = null)
    {
        var week = db.OwnUsageSince(DateTime.Now.AddDays(-7));
        var apps = AppsData.Build(db, icons);
        return new
        {
            today = DateTime.Now.ToString("yyyy-MM-dd", Inv),
            generated = DateTime.Now.ToString("d MMM yyyy, HH:mm", Inv),
            version = Application.ProductVersion.Split('+')[0], // shown under the theme switch (founder, Dec 21, 2026)
            pc,
            updates,
            apps,
            gaming = GamingData.Build(db),
            hardware = HardwareData.Build(db),
            power = power is null ? null : power.Build(db, stored ?? []),
            icons = icons.Used,
            service = new
            {
                running = status is not null && DateTime.Now - status.LastCheck < TimeSpan.FromMinutes(15) && status.State != "Stopped",
                state = status?.State ?? "Not installed",
                processor = week.Rows > 0 ? $"{week.AvgProcessorPercent:0.###}%" : null,
                memory = week.Rows > 0 ? $"{week.MaxMemoryMB:0} MB" : null,
                updatesRecorded = db.CountUpdates(),
            },
        };
    }
}
