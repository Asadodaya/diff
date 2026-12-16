using System.Globalization;
using RigDiff.Core;

namespace RigDiff.App;

/// <summary>
/// The quick scan in the app (docs/update-check-journey.md, Quick scan): 10 minutes of measuring drive writes, memory
/// and processor per app, the same measuring as "rigdiff scan". The PC stays fully usable. A game pauses it (founder's
/// rule: nothing while a game runs) and it carries on after the game closes; for a game without anti-cheat the person
/// may choose to keep measuring (founder, Dec 15, 2026). Read-only. The result is kept in memory until Diff closes.
/// </summary>
internal sealed class AppScan
{
    public static TimeSpan Length { get; set; } = TimeSpan.FromMinutes(10);
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private readonly Action<string> _send; // posts a JSON message to the screens (on the window's thread)
    private CancellationTokenSource? _stop;
    private CancellationTokenSource? _keepGoing; // the person chose to keep measuring during the game
    private object _state = new { kind = "scan", state = "idle" };

    public AppScan(Action<string> send) => _send = send;

    public bool Running => _stop is not null;

    public string State => System.Text.Json.JsonSerializer.Serialize(_state);

    public void Start()
    {
        if (Running) return;
        var stop = _stop = new CancellationTokenSource();
        var keepGoing = _keepGoing = new CancellationTokenSource();
        var started = DateTime.Now;
        Say(new { kind = "scan", state = "running", minute = 0.0, of = Length.TotalMinutes });
        Task.Run(() =>
        {
            int checks = 0;
            double minute = 0;
            var pause = new MeasurePause
            {
                // Every 5 seconds a full-screen app, every 30 seconds Windows' own list of games.
                Look = () => GameDetector.FullScreenApp() ?? (++checks % 6 == 0 ? GameDetector.Detect() : null),
                LookEveryTicks = 1,
                Wait = game =>
                {
                    using var either = CancellationTokenSource.CreateLinkedTokenSource(stop.Token, keepGoing.Token);
                    return GameDetector.WaitUntilClosed(game, either.Token);
                },
                Changed = game =>
                {
                    if (game is null) return; // measuring again: the next minute report says so
                    bool mayKeepGoing = !GamingChoices.HasAntiCheat(game.Name, GamingChoices.GamePaths().GetValueOrDefault(game.Name));
                    Say(new { kind = "scan", state = "paused", game = GamingData.Pretty(game.Name), keepGoing = mayKeepGoing, minute, of = Length.TotalMinutes });
                },
            };
            object result;
            try
            {
                var measured = Measurement.Run(Length, t => { minute = Math.Round(t.TotalMinutes, 1); Say(new { kind = "scan", state = "running", minute, of = Length.TotalMinutes }); },
                    stop.Token, null, pause);
                var baseline = BaselineStore.Load();
                var verdict = Verdict.Decide(measured, ReadHealth(), "rigdiff-app.exe", baseline);
                // Each watched update's own share goes to its "Now" (a test stopped before 5 minutes says too little).
                if (measured.Duration >= TimeSpan.FromMinutes(5) && File.Exists(Database.DefaultPath))
                    try { using var db = new Database(readOnly: true); RigTest.Save(RigTest.Shares(db, measured, DateTime.Now, baseline)); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException) { }
                var notes = verdict.Notes.ToList();
                if (Measurement.PauseNote(measured) is { } paused) notes.Insert(0, paused);
                if (stop.IsCancellationRequested) notes.Insert(0, $"Stopped after {measured.Duration.TotalMinutes:0.0} minutes. These results cover only that time.");
                result = new
                {
                    kind = "scan",
                    state = "done",
                    at = started.ToString("d MMMM, HH:mm", Inv),
                    minutes = Math.Round(measured.Duration.TotalMinutes, 1),
                    level = verdict.Level switch { VerdictLevel.ProblemFound => "bad", VerdictLevel.WorthWatching => "watch", _ => "ok" },
                    title = verdict.Title,
                    findings = verdict.Findings.Select(f => new { level = f.Level switch { VerdictLevel.ProblemFound => "bad", VerdictLevel.WorthWatching => "watch", _ => "ok" }, sentence = f.Sentence }).ToList(),
                    lines = Lines(measured),
                    notes,
                };
            }
            catch (Exception e)
            {
                result = new { kind = "scan", state = "idle", message = $"The quick scan couldn't finish: {e.Message}" };
            }
            _stop = null;
            _keepGoing = null;
            stop.Dispose();
            keepGoing.Dispose();
            OwnMemory.Release(); // back to the app's usual memory after measuring
            Say(result);
        });
    }

    public void Stop() => _stop?.Cancel();

    /// <summary>The person chose to keep measuring while their game runs (only offered for games without anti-cheat).</summary>
    public void KeepGoing()
    {
        try { _keepGoing?.Cancel(); } catch (ObjectDisposedException) { }
    }

    private void Say(object state)
    {
        _state = state;
        _send(System.Text.Json.JsonSerializer.Serialize(state));
    }

    private static DriveHealthResult? ReadHealth()
    {
        try { return DriveHealth.Read(); }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or UnauthorizedAccessException or InvalidOperationException) { return null; }
    }

    /// <summary>The plain summary lines under the verdict: what was measured, in totals.</summary>
    private static List<string> Lines(MeasurementResult m)
    {
        var lines = new List<string>();
        var others = m.Apps.Where(a => !a.Name.Equals("rigdiff-app.exe", StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var d in m.Drives)
            lines.Add($"{(d.Drive.Letters.Length > 0 ? d.Drive.Letters : d.Drive.Model)} ({d.Drive.Kind}): about {Format.Size(d.BytesPerHour)} an hour written.");
        var writer = others.OrderByDescending(a => a.BytesWrittenPerHour).FirstOrDefault();
        if (writer is not null && writer.BytesWrittenPerHour >= Format.MB)
            lines.Add($"Writes most: {writer.Name}, about {Format.Size(writer.BytesWrittenPerHour)} an hour.");
        var memory = others.OrderByDescending(a => a.MemoryAtEnd).FirstOrDefault();
        if (memory is not null) lines.Add($"Uses most memory: {memory.Name}, {Format.Size(memory.MemoryAtEnd)}.");
        double cpu = others.Sum(a => a.ProcessorPercent);
        var busiest = others.OrderByDescending(a => a.ProcessorPercent).FirstOrDefault();
        lines.Add(cpu < 3 ? $"Processor: {cpu:0.#}% busy in total. Nothing is keeping it busy."
            : $"Processor: {cpu:0}% busy in total; most by {busiest!.Name} ({busiest.ProcessorPercent:0.#}%).");
        if (m.GpuOverallPercent is double gpu) lines.Add($"Graphics card: {gpu:0}% busy.");
        lines.AddRange(ScanPowerText.Lines(m.Power, m.Duration));
        lines.Add($"Diff itself used {m.OwnProcessorSeconds / Math.Max(1, m.Duration.TotalSeconds) / Environment.ProcessorCount * 100:0.###}% of the processor while measuring.");
        return lines;
    }
}
