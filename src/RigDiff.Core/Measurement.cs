using System.Diagnostics;

namespace RigDiff.Core;

/// <summary>What one app did during the measurement (all its processes added together, e.g. every chrome.exe).</summary>
/// <param name="BytesWritten">Bytes the app asked Windows to write during the measurement.</param>
/// <param name="ProcessorPercent">Average share of the whole processor (all cores) the app used, like Task Manager's CPU column.</param>
/// <param name="MemoryAtStart">Memory at the first check; 0 if the app wasn't running yet.</param>
/// <param name="MemoryAtEnd">Memory at the last check.</param>
/// <param name="MemoryHighest">Highest memory seen at any check.</param>
/// <param name="StillGrowing">True if memory kept going up during the measurement (see <see cref="Measurement.IsGrowing"/>).</param>
/// <param name="GpuPercent">Average graphics card use, like Task Manager's GPU column; null if this PC has no graphics card counters.</param>
/// <param name="GpuDedicatedMemory">Graphics memory on the card at the end; null if unknown.</param>
/// <param name="GpuSharedMemory">Graphics memory borrowed from main memory at the end; null if unknown.</param>
public sealed record AppActivity(
    string Name,
    ulong BytesWritten,
    double BytesWrittenPerHour,
    double ProcessorPercent,
    long MemoryAtStart,
    long MemoryAtEnd,
    long MemoryHighest,
    bool StillGrowing,
    double? GpuPercent = null,
    long? GpuDedicatedMemory = null,
    long? GpuSharedMemory = null);

/// <summary>How much actually reached one physical drive during the measurement.</summary>
public sealed record DriveWrites(PhysicalDrive Drive, long Bytes, double BytesPerHour);

/// <summary>Result of measuring the PC for a while.</summary>
/// <param name="NvidiaLogRewrites">How many 5-second checks saw NVIDIA's log files change; null if the folder isn't on this PC.</param>
/// <param name="MemoryChecks">How many times memory was checked (more checks = surer "still growing" result).</param>
/// <param name="OwnProcessorSeconds">Processor time RigDiff itself used while measuring.</param>
/// <param name="OwnMemoryBytes">Memory only RigDiff uses (Task Manager's Memory column), at the end of the measurement.</param>
/// <param name="OwnMemoryIncludingSharedBytes">The same plus Windows and .NET parts shared with other programs ("working set").</param>
public sealed record MeasurementResult(
    TimeSpan Duration,
    IReadOnlyList<AppActivity> Apps,
    IReadOnlyList<DriveWrites> Drives,
    int? NvidiaLogRewrites,
    int MemoryChecks,
    double OwnProcessorSeconds,
    long OwnMemoryBytes,
    long OwnMemoryIncludingSharedBytes,
    double? GpuOverallPercent = null,
    ScanPower? Power = null,
    MeasurePauses? Pauses = null);

/// <summary>Games the measurement paused for (nothing measured meanwhile), and a game the person chose to keep measuring through.</summary>
public sealed record MeasurePauses(IReadOnlyList<string> PausedFor, TimeSpan PausedTotal, string? KeptGoingDuring);

/// <summary>
/// Founder, Dec 15, 2026: a game pauses a measurement instead of ending it, and it carries on after the game closes.
/// <see cref="Look"/> is asked about every 30 seconds whether a game runs. <see cref="Wait"/> then blocks, doing nothing,
/// until the game closes (true) or the person chose to keep measuring (false). <see cref="Changed"/> says paused (the
/// game) or measuring again (null).
/// </summary>
public sealed class MeasurePause
{
    public required Func<RunningGame?> Look { get; init; }
    public required Func<RunningGame, bool> Wait { get; init; }
    public Action<RunningGame?>? Changed { get; init; }
    /// <summary>How long to let the PC settle after the game closes, before measuring again.</summary>
    public TimeSpan Settle { get; init; } = TimeSpan.FromSeconds(60);
    /// <summary>Ask <see cref="Look"/> every this many 5-second ticks (6 = every 30 seconds).</summary>
    public int LookEveryTicks { get; init; } = 6;
}

/// <summary>
/// Power during a measurement, from readings every 30 seconds: the graphics card's draw (NVIDIA's own tool), memory in
/// use by the whole PC at the start and end, and on laptops the battery (how fast it emptied, and its charge).
/// </summary>
public sealed record ScanPower(
    string? GpuName, double? GpuWattsAverage, double? GpuWattsHighest, int GpuReadings,
    long? MemoryInUseStart, long? MemoryInUseEnd,
    bool HasBattery, bool? PluggedInThroughout, double? BatteryWattsAverage, int BatteryReadings,
    int? BatteryPercentStart, int? BatteryPercentEnd, long? BatteryMWhStart, long? BatteryMWhEnd);

/// <summary>
/// Measures the PC over a period. Drive writes and processor time: a snapshot at the start and at
/// the end, and the difference (same as tools/ssd-check.ps1). Memory: checked every 15 seconds, to
/// see what keeps growing. The NVIDIA log file's "last changed" time: checked every 5 seconds.
/// Each check takes a few milliseconds, so RigDiff itself does almost nothing while measuring. Read-only.
/// </summary>
public static class Measurement
{
    /// <summary>
    /// NVIDIA's log folder. Up to driver 621.40 it held one file, nvlog.nvlgstg (rewritten nonstop by the
    /// 621.14/621.24 bug); from 621.47 it holds small files in nvloghdr\ and nvlogring\. Watching the whole
    /// folder works for both.
    /// </summary>
    public static string NvidiaLogFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "NVIDIA Corporation", "nvtopps", "nct");

    /// <summary>Latest time any NVIDIA log file was written; null if the folder isn't on this PC.</summary>
    private static DateTime? NvidiaLogStamp()
    {
        try
        {
            if (!Directory.Exists(NvidiaLogFolder)) return null;
            var newest = DateTime.MinValue;
            foreach (string file in Directory.EnumerateFiles(NvidiaLogFolder, "*", SearchOption.AllDirectories))
            {
                if (file.EndsWith(".lock", StringComparison.OrdinalIgnoreCase)) continue;
                var t = File.GetLastWriteTimeUtc(file);
                if (t > newest) newest = t;
            }
            return newest;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(5);
    private const int MemoryCheckEveryTicks = 3; // every 15 seconds

    /// <param name="progress">Called about every 5 seconds with the time measured so far (pauses not counted).</param>
    /// <param name="stop">Cancel to finish early; the result covers the time measured until then.</param>
    /// <param name="stopWhen">Checked every 5 seconds; returning true finishes early.</param>
    /// <param name="pause">If given, a game pauses the measuring (nothing measured meanwhile) and it carries on afterwards.</param>
    /// <param name="glimpseWhen">Checked every 5 seconds with the time measured so far; true hands <paramref name="glimpse"/>
    /// the results until now (a first look), and measuring carries on.</param>
    public static MeasurementResult Run(TimeSpan length, Action<TimeSpan>? progress, CancellationToken stop, Func<bool>? stopWhen = null, MeasurePause? pause = null,
        Func<TimeSpan, bool>? glimpseWhen = null, Action<MeasurementResult>? glimpse = null)
    {
        // Free the memory used while reading the update history before the long, quiet wait.
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);

        var self = Process.GetCurrentProcess();
        var ownProcessorAtStart = self.TotalProcessorTime;

        // Measured in pieces: one piece, or one before and one after each game. Totals add up across pieces.
        var writes = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase);
        var processor = new Dictionary<string, TimeSpan>(StringComparer.OrdinalIgnoreCase);
        var driveDeltas = new Dictionary<string, long>();
        var gpuAppSeconds = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase); // percent × seconds
        double gpuOverallSeconds = 0, gpuSeconds = 0;
        var measured = TimeSpan.Zero;

        var first = ProcessSnapshot.Take();
        var drivesBefore = PhysicalDrives.TakeWriteTotals();
        var gpuBefore = GpuUsage.Take();
        var clock = Stopwatch.StartNew();
        TimeSpan Elapsed() => measured + clock.Elapsed;

        // The last reading of every process seen in this piece, so one that closes before the piece ends (an installer,
        // an updater) still counts up to its last reading (found by the release stress test, Dec 16, 2026). Readings are 5 seconds
        // apart, so up to a closing program's last 5 seconds can be missed. Holding each program open to read its final
        // totals would be exact, but would also hold games open, which anti-cheat watches for: not done (founder's rule).
        var seen = new Dictionary<(int, long), ProcessSnapshot.Sample>();
        void Note(Dictionary<int, ProcessSnapshot.Sample> snapshot)
        {
            foreach (var s in snapshot.Values) seen[(s.ProcessId, s.CreateTime)] = s;
        }
        Note(first);

        void ClosePiece(Dictionary<int, ProcessSnapshot.Sample> last)
        {
            // Writes and processor time per app: difference for processes seen both times; processes that
            // started meanwhile count from zero (same rule as ssd-check.ps1); processes that closed meanwhile
            // count up to their last reading.
            Note(last);
            foreach (var after in seen.Values)
            {
                ulong written = after.BytesWritten;
                var cpu = after.ProcessorTime;
                if (first.TryGetValue(after.ProcessId, out var before) && before.CreateTime == after.CreateTime)
                {
                    written = after.BytesWritten >= before.BytesWritten ? after.BytesWritten - before.BytesWritten : 0;
                    cpu = after.ProcessorTime >= before.ProcessorTime ? after.ProcessorTime - before.ProcessorTime : TimeSpan.Zero;
                }
                writes[after.Name] = writes.GetValueOrDefault(after.Name) + written;
                processor[after.Name] = processor.GetValueOrDefault(after.Name) + cpu;
            }
            foreach (var (instance, totalAfter) in PhysicalDrives.TakeWriteTotals())
                driveDeltas[instance] = driveDeltas.GetValueOrDefault(instance) + (drivesBefore.TryGetValue(instance, out long totalBefore) ? Math.Max(0, totalAfter - totalBefore) : 0);
            double seconds = clock.Elapsed.TotalSeconds;
            if (gpuBefore is not null && GpuUsage.Take() is { } gpuAfter)
            {
                // Graphics card use per app: add up the app's processes (like Task Manager's app groups).
                var byPid = GpuUsage.PercentByProcess(gpuBefore, gpuAfter);
                foreach (var p in last.Values)
                    gpuAppSeconds[p.Name] = gpuAppSeconds.GetValueOrDefault(p.Name) + byPid.GetValueOrDefault(p.ProcessId) * seconds;
                gpuOverallSeconds += GpuUsage.OverallPercent(gpuBefore, gpuAfter) * seconds;
                gpuSeconds += seconds;
            }
            measured += clock.Elapsed;
            clock.Reset();
            seen.Clear();
        }
        void OpenPiece()
        {
            first = ProcessSnapshot.Take();
            Note(first);
            drivesBefore = PhysicalDrives.TakeWriteTotals();
            gpuBefore = GpuUsage.Take();
            clock.Restart();
        }

        // Memory per app at each check (one list entry per check).
        var memoryChecks = new List<Dictionary<string, long>> { MemoryByApp(first) };

        // Power, every 30 seconds (each reading ~30 ms of processor, by NVIDIA's tool and Windows).
        var gpuWatts = new List<double>();
        string? gpuName = null;
        var batteryRates = new List<int>();
        bool hasBattery = PowerSettings.HasBattery(), pluggedThroughout = true;
        var batteryStart = hasBattery ? PowerReadings.Battery() : null;
        BatteryNow? batteryEnd = batteryStart;
        long? memoryInUseStart = PowerReadings.MemoryInUse();
        void ReadPower()
        {
            if (PowerReadings.Gpus().FirstOrDefault() is { } g) { gpuName = g.Name; gpuWatts.Add(g.Watts); }
            if (!hasBattery) return;
            batteryEnd = PowerReadings.Battery();
            if (batteryEnd is { PluggedIn: false }) pluggedThroughout = false;
            if (batteryEnd?.DischargeMW is int mw) batteryRates.Add(mw);
        }
        ReadPower();

        DateTime? lastStamp = NvidiaLogStamp();
        bool nvlogExists = lastStamp is not null;
        int nvlogChanges = 0;

        var pausedFor = new List<string>();
        var pausedTotal = TimeSpan.Zero;
        string? keptGoing = null;
        bool pieceOpen = true;

        int ticks = 0;
        while (Elapsed() < length && !stop.IsCancellationRequested)
        {
            var wait = length - Elapsed();
            stop.WaitHandle.WaitOne(wait < Tick ? wait : Tick);
            ticks++;

            if (nvlogExists && NvidiaLogStamp() is DateTime stamp)
            {
                if (stamp != lastStamp) nvlogChanges++;
                lastStamp = stamp;
            }

            // Every 5 seconds a look at all processes (a few milliseconds), memory kept every 15 seconds.
            if (pieceOpen && Elapsed() < length && !stop.IsCancellationRequested)
            {
                var look = ProcessSnapshot.Take();
                Note(look);
                if (ticks % MemoryCheckEveryTicks == 0) memoryChecks.Add(MemoryByApp(look));
            }
            if (ticks % 6 == 0 && Elapsed() < length && !stop.IsCancellationRequested) ReadPower();

            progress?.Invoke(Elapsed());
            if (stopWhen?.Invoke() == true) break;

            // A first look: close this piece, hand over the results so far, and carry on in a new piece (nothing lost).
            if (glimpse is not null && pieceOpen && glimpseWhen?.Invoke(Elapsed()) == true)
            {
                var now = ProcessSnapshot.Take();
                ClosePiece(now);
                memoryChecks.Add(MemoryByApp(now));
                glimpse(Result(now, Power()));
                OpenPiece();
            }

            // A game: close this piece, do nothing until it closes (or the person says keep going), then a new piece.
            if (pause is not null && keptGoing is null && ticks % pause.LookEveryTicks == 0 && Elapsed() < length && pause.Look() is { } game)
            {
                ClosePiece(ProcessSnapshot.Take());
                pieceOpen = false;
                var pausedClock = Stopwatch.StartNew();
                pause.Changed?.Invoke(game);
                bool closed = pause.Wait(game);
                if (stop.IsCancellationRequested) { pausedTotal += pausedClock.Elapsed; pausedFor.Add(game.Name); break; }
                if (closed) stop.WaitHandle.WaitOne(pause.Settle);
                else keptGoing = game.Name;
                pausedTotal += pausedClock.Elapsed;
                if (!pausedFor.Contains(game.Name, StringComparer.OrdinalIgnoreCase)) pausedFor.Add(game.Name);
                if (stop.IsCancellationRequested) break;
                OpenPiece();
                pieceOpen = true;
                pause.Changed?.Invoke(null);
            }
        }

        ReadPower();
        var power = Power();
        var last = ProcessSnapshot.Take();
        if (pieceOpen) ClosePiece(last);
        memoryChecks.Add(MemoryByApp(last));
        return Result(last, power);

        ScanPower Power() => new(gpuName, gpuWatts.Count > 0 ? gpuWatts.Average() : null, gpuWatts.Count > 0 ? gpuWatts.Max() : null, gpuWatts.Count,
            memoryInUseStart, PowerReadings.MemoryInUse(),
            hasBattery, hasBattery ? pluggedThroughout && batteryStart?.PluggedIn != false : null,
            batteryRates.Count > 0 ? batteryRates.Average() / 1000 : null, batteryRates.Count,
            batteryStart?.Percent, batteryEnd?.Percent, batteryStart?.RemainingMWh, batteryEnd?.RemainingMWh);

        MeasurementResult Result(Dictionary<int, ProcessSnapshot.Sample> last, ScanPower power)
        {
            var gpuMemoryByPid = gpuSeconds > 0 ? GpuUsage.MemoryByProcess() : null;
            var gpuMemoryByApp = new Dictionary<string, (long Dedicated, long Shared)>(StringComparer.OrdinalIgnoreCase);
            if (gpuMemoryByPid is not null)
                foreach (var p in last.Values)
                {
                    var mem = gpuMemoryByPid.GetValueOrDefault(p.ProcessId);
                    var have = gpuMemoryByApp.GetValueOrDefault(p.Name);
                    gpuMemoryByApp[p.Name] = (have.Dedicated + mem.Dedicated, have.Shared + mem.Shared);
                }
            var duration = measured;

            double hours = Math.Max(duration.TotalHours, 1e-9);
            double processorCapacity = Math.Max(duration.TotalSeconds, 1e-9) * Environment.ProcessorCount;

            var apps = new List<AppActivity>();
            foreach (string name in writes.Keys)
            {
                var series = memoryChecks.Select(check => check.GetValueOrDefault(name)).ToList();
                apps.Add(new AppActivity(
                    name,
                    writes[name],
                    writes[name] / hours,
                    processor[name].TotalSeconds / processorCapacity * 100,
                    series[0],
                    series[^1],
                    series.Max(),
                    IsGrowing(series),
                    gpuSeconds > 0 ? Math.Min(100, gpuAppSeconds.GetValueOrDefault(name) / gpuSeconds) : null,
                    gpuMemoryByPid is null ? null : gpuMemoryByApp.GetValueOrDefault(name).Dedicated,
                    gpuMemoryByPid is null ? null : gpuMemoryByApp.GetValueOrDefault(name).Shared));
            }

            var drives = new List<DriveWrites>();
            foreach (var (instance, delta) in driveDeltas.OrderBy(d => d.Key))
                drives.Add(new DriveWrites(PhysicalDrives.Describe(instance), delta, delta / hours));

            self.Refresh();
            long ownMemory = last.TryGetValue(Environment.ProcessId, out var me) ? me.MemoryBytes : self.WorkingSet64;
            return new MeasurementResult(duration, apps, drives,
                nvlogExists ? nvlogChanges : null,
                memoryChecks.Count,
                (self.TotalProcessorTime - ownProcessorAtStart).TotalSeconds,
                ownMemory, self.WorkingSet64,
                gpuSeconds > 0 ? gpuOverallSeconds / gpuSeconds : null,
                power,
                pausedFor.Count > 0 ? new MeasurePauses(pausedFor, pausedTotal, keptGoing) : null);
        }
    }

    /// <summary>Plain words about the pauses, for a result's notes; null if there were none.</summary>
    public static string? PauseNote(MeasurementResult m)
    {
        if (m.Pauses is not { } p) return null;
        string games = string.Join(", ", p.PausedFor);
        string paused = p.KeptGoingDuring is null
            ? $"Paused for {Format.Duration(p.PausedTotal)} while {games} ran; nothing was measured then."
            : $"Paused while {games} ran, then kept measuring during {p.KeptGoingDuring} as you chose, so its activity is included.";
        return $"{paused} These results cover {Format.Duration(m.Duration)} of measuring.";
    }

    private static Dictionary<string, long> MemoryByApp(Dictionary<int, ProcessSnapshot.Sample> snapshot)
    {
        var byApp = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in snapshot.Values)
            byApp[p.Name] = byApp.GetValueOrDefault(p.Name) + p.MemoryBytes;
        return byApp;
    }

    // Draft rule (to tune with real data, like the thresholds in docs/concept.md):
    public const long GrowingMinBytes = 50L * 1024 * 1024; // grew by at least 50 MB
    public const double GrowingMinShare = 0.10;             // and by at least 10%
    public const double GrowingMinRisingShare = 0.6;        // and went up at 60% or more of the checks

    /// <summary>
    /// "Still growing" = the app was running at the first check, its memory at the last check is at least
    /// 50 MB and 10% higher than at the first, it went up at 60% or more of the checks, and the last check
    /// is its highest (it hasn't settled back down). Needs at least 4 checks (about 45 seconds).
    /// </summary>
    public static bool IsGrowing(IReadOnlyList<long> series)
    {
        if (series.Count < 4 || series[0] <= 0) return false;
        long start = series[0], end = series[^1];
        long growth = end - start;
        if (growth < GrowingMinBytes || growth < start * GrowingMinShare) return false;
        if (end < series.Max()) return false;

        int rises = 0;
        for (int i = 1; i < series.Count; i++)
            if (series[i] > series[i - 1]) rises++;
        return rises >= (series.Count - 1) * GrowingMinRisingShare;
    }
}
