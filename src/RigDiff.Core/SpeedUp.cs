using System.Text.Json;

namespace RigDiff.Core;

/// <summary>What the person pressed: speed up the check of this update.</summary>
/// <param name="KeepGoing">The person chose to keep measuring while their game runs (founder, Dec 15, 2026), not a new Speed up.</param>
public sealed record SpeedUpRequest(long UpdateId, DateTime Asked, bool KeepGoing = false);

/// <summary>
/// One speed-up check and its early answer.
/// </summary>
/// <param name="State">running, done or stopped.</param>
/// <param name="Level">ok, watch or bad (the update's own apps only).</param>
/// <param name="Found">Problems with the update's own apps, in plain words.</param>
/// <param name="Measured">What the update's own apps did during the check.</param>
/// <param name="Elsewhere">Problems with other apps: shown, but not counted against this update.</param>
/// <param name="FirstAt">When the first look came (after 10 minutes of measuring); null until then.</param>
public sealed record SpeedUpResult(
    long UpdateId,
    string State,
    DateTime Started,
    DateTime Until,
    DateTime? Finished = null,
    double Minutes = 0,
    string Level = "ok",
    string? Headline = null,
    IReadOnlyList<string>? Found = null,
    IReadOnlyList<string>? Measured = null,
    IReadOnlyList<string>? Elsewhere = null,
    string? Note = null,
    DateTime? FirstAt = null,
    string? FirstLevel = null,
    string? FirstHeadline = null,
    IReadOnlyList<string>? FirstFound = null);

/// <summary>
/// Speed up (founder, Dec 15, 2026): an early answer about an update in 2 hours instead of waiting for the
/// first days of results. The service watches the update's own apps closely for 2 hours, then reads Windows'
/// records once more (one ~46 MB temporary copy) so the before and after comes now instead of with the daily read.
/// The 7-day final result still follows. The app asks through one small file that people on the PC may write
/// (C:\ProgramData\RigDiff\speed-up-request.json, see SecureFolder); the service writes the results.
/// Founder, Dec 16, 2026 (later): no button; every new update is watched by itself, and no extra read of Windows'
/// records is made for it. Earlier the same day: one "Check now" per update. A first look after 10 minutes, the early answer after 2 hours,
/// the final result after 7 days. Several updates asked for together share one watch.
/// </summary>
public static class SpeedUp
{
    public static TimeSpan Length { get; set; } = TimeSpan.FromHours(2); // tests may shorten it
    /// <summary>Less measuring than this says nothing useful.</summary>
    public static readonly TimeSpan Shortest = TimeSpan.FromMinutes(15);
    /// <summary>The first look comes after this much measuring.</summary>
    public static TimeSpan FirstLookAfter { get; set; } = TimeSpan.FromMinutes(10); // tests may shorten it
    private const int MostRequests = 20;

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>Where the files live; tests point it elsewhere so they never ask the real service for anything.</summary>
    public static string Folder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "RigDiff");
    public static string RequestFile => Path.Combine(Folder, "speed-up-request.json");
    public static string ResultsFile => Path.Combine(Folder, "speed-up.json");

    /// <summary>The app: ask the service to check this update now (added to any other waiting asks).</summary>
    public static void Ask(long updateId) => Add(new SpeedUpRequest(updateId, DateTime.Now));

    /// <summary>The person chose to keep measuring the running check while their game runs. Same file as a request.</summary>
    public static void AskKeepGoing(long updateId) => Add(new SpeedUpRequest(updateId, DateTime.Now, KeepGoing: true));

    private static void Add(SpeedUpRequest ask)
    {
        var all = Pending().Where(r => r.UpdateId != ask.UpdateId || r.KeepGoing != ask.KeepGoing).Append(ask).TakeLast(MostRequests);
        File.WriteAllText(RequestFile, JsonSerializer.Serialize(all, Json));
    }

    /// <summary>Asks waiting for the service, less than an hour old. Reads the older one-ask file too.</summary>
    public static List<SpeedUpRequest> Pending()
    {
        try
        {
            string text = SecureFolder.ReadSmall(RequestFile).TrimStart();
            var all = text.StartsWith('[')
                ? JsonSerializer.Deserialize<List<SpeedUpRequest>>(text, Json) ?? []
                : [JsonSerializer.Deserialize<SpeedUpRequest>(text, Json)!];
            return all.Where(r => r is { UpdateId: > 0 } && DateTime.Now - r.Asked < TimeSpan.FromHours(1)).TakeLast(MostRequests).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { return []; }
    }

    /// <summary>The service: take the waiting asks to check updates, and clear them (asks to keep going stay).</summary>
    public static List<SpeedUpRequest> Take()
    {
        var all = Pending();
        var asks = all.Where(r => !r.KeepGoing).ToList();
        if (asks.Count > 0)
            try { File.WriteAllText(RequestFile, JsonSerializer.Serialize(all.Where(r => r.KeepGoing), Json)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return asks;
    }

    /// <summary>
    /// The update's own apps: those Windows' records tie to it, and those its name points to (e.g. "Discord" → Discord.exe).
    /// Installers don't count: they run because of any update.
    /// </summary>
    public static HashSet<string> OwnApps(UpdateEvent update, IEnumerable<string> fromRecords, MeasurementResult measured) =>
        fromRecords.Concat(measured.Apps.Select(a => a.Name).Where(a => UpdateImpact.IsRelated(update, a)))
            .Where(a => !UpdateImpact.IsInstaller(a)).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>The first look, after 10 minutes of measuring: same rules as the early answer.</summary>
    public static SpeedUpResult FirstLook(SpeedUpResult running, MeasurementResult measured, IReadOnlyCollection<string> ownApps, Baseline? baseline)
    {
        var (level, found, _) = Judge(measured, ownApps, baseline);
        return running with
        {
            FirstAt = DateTime.Now,
            FirstLevel = level,
            FirstHeadline = found.Count > 0 ? found[0] : $"Nothing alarming in the first {Hours(measured.Duration)}.",
            FirstFound = found,
        };
    }

    /// <summary>
    /// One update's share of a measurement of the whole PC (the 10-minute rig test, founder, Dec 16, 2026): only what its
    /// own apps did. Other apps' problems are never put on it.
    /// </summary>
    public static (string Level, string Headline) ShareOf(MeasurementResult measured, IReadOnlyCollection<string> ownApps, Baseline? baseline)
    {
        var (level, found, _) = Judge(measured, ownApps, baseline);
        return (level, found.Count > 0 ? found[0] : $"Nothing alarming from its apps in {Hours(measured.Duration)}.");
    }

    private static (string Level, List<string> Found, List<string> Elsewhere) Judge(MeasurementResult measured, IReadOnlyCollection<string> ownApps, Baseline? baseline)
    {
        var verdict = Verdict.Decide(measured, null, "rigdiff.exe", baseline);
        bool Own(string sentence) => ownApps.Any(a => sentence.Contains(a, StringComparison.OrdinalIgnoreCase));
        var problems = verdict.Findings.Where(f => f.Level != VerdictLevel.NothingAlarming).ToList();
        var found = problems.Where(f => Own(f.Sentence)).ToList();
        string level = found.Count == 0 ? "ok" : found.Any(f => f.Level == VerdictLevel.ProblemFound) ? "bad" : "watch";
        return (level, found.Select(f => f.Sentence).ToList(), problems.Where(f => !Own(f.Sentence)).Select(f => f.Sentence).ToList());
    }

    public static List<SpeedUpResult> Load()
    {
        try { return JsonSerializer.Deserialize<List<SpeedUpResult>>(File.ReadAllText(ResultsFile), Json) ?? []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { return []; }
    }

    /// <summary>The service: save this check's state (replacing an earlier one for the same update); keeps the last 20.</summary>
    public static void Save(SpeedUpResult result)
    {
        var all = Load().Where(r => r.UpdateId != result.UpdateId).Append(result).OrderBy(r => r.Started).TakeLast(20).ToList();
        File.WriteAllText(ResultsFile, JsonSerializer.Serialize(all, Json));
    }

    /// <summary>
    /// The early answer from 2 hours of measuring: problems with the update's own apps count against it; problems
    /// with other apps are listed apart and never blamed on it (Diff doesn't guess the cause).
    /// </summary>
    public static SpeedUpResult Answer(SpeedUpResult running, MeasurementResult measured, IReadOnlyCollection<string> ownApps,
        Baseline? baseline, string? stoppedBecause)
    {
        var (level, found, elsewhere) = Judge(measured, ownApps, baseline);

        var lines = new List<string>();
        foreach (var app in measured.Apps.Where(a => ownApps.Contains(a.Name, StringComparer.OrdinalIgnoreCase)).OrderByDescending(a => a.BytesWrittenPerHour))
        {
            string usual = baseline?.For(app.Name) is { HoursSeen: >= Verdict.MinHoursForUsual, DaysSeen: >= Verdict.MinDaysForUsual } u
                ? $" (usually {Format.Size(u.HourWritten)})" : "";
            lines.Add($"{app.Name}: about {Format.Size(app.BytesWrittenPerHour)} an hour to your drives{usual}, " +
                      $"{app.ProcessorPercent:0.##}% of the processor, {Format.Size(app.MemoryAtEnd)} of memory" +
                      (app.StillGrowing ? ", and its memory was still growing." : "."));
        }

        var notes = new List<string>();
        if (stoppedBecause is not null) notes.Add(stoppedBecause);
        if (ownApps.Count == 0)
            notes.Add("Diff couldn't tell which apps belong to this update, so nothing here counts against it.");
        bool tooShort = measured.Duration < Shortest;
        string headline = tooShort ? "Stopped too early to say anything"
            : found.Count > 0 ? found[0]
            : $"Nothing alarming in the first {Hours(measured.Duration)}.";
        return running with
        {
            State = tooShort ? "stopped" : "done",
            Finished = DateTime.Now,
            Minutes = Math.Round(measured.Duration.TotalMinutes, 1),
            Level = tooShort ? "ok" : level,
            Headline = headline,
            Found = found,
            Measured = lines,
            Elsewhere = elsewhere,
            Note = notes.Count == 0 ? null : string.Join(" ", notes),
        };
    }

    private static string Hours(TimeSpan t) => t >= TimeSpan.FromMinutes(110) ? "2 hours"
        : t >= TimeSpan.FromMinutes(55) && t < TimeSpan.FromMinutes(65) ? "hour"
        : Math.Round(t.TotalMinutes) == 1 ? "minute" : $"{t.TotalMinutes:0} minutes";
}
