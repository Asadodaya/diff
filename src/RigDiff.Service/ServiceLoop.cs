using System.Diagnostics;
using System.Text.Json;
using RigDiff.Core;

namespace RigDiff.Service;

/// <summary>The service's state, saved so 'rigdiff service status' can show it.</summary>
/// <param name="State">In plain words, e.g. "Running" or "Paused: RDR2.exe is using 96% of the graphics card".</param>
/// <param name="OwnProcessorPercent">RigDiff's own average share of the whole processor since it started.</param>
/// <param name="OwnMemoryMB">RigDiff's own memory now (Task Manager's measure).</param>
public sealed record ServiceStatus(
    DateTime Started,
    DateTime LastCheck,
    string State,
    int Checks,
    int GamePauses,
    double OwnProcessorPercent,
    double OwnMemoryMB);

/// <summary>Where the service keeps its files: C:\ProgramData\RigDiff (on this PC only).</summary>
public static class ServicePaths
{
    public const string ServiceName = "RigDiff";

    public static string DataFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "RigDiff");

    public static string StatusFile => Path.Combine(DataFolder, "service-status.json");
    public static string LogFile => Path.Combine(DataFolder, "service.log");
}

/// <summary>
/// What the background service does, step 4a: a light check every minute, a complete pause while a game runs
/// (founder's rule: nothing while gaming), and a record of its own usage (founder's limits: under 1% processor,
/// at most 100 MB of memory in the background). Watching for updates and early warnings come in 4c and 4d.
/// </summary>
public sealed class ServiceLoop(Action<string> log, string? databasePath = null)
{
    public static readonly TimeSpan CheckEvery = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan StatusEvery = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan SyncEvery = TimeSpan.FromMinutes(15);     // safety net if Windows' notices are missed
    public static readonly TimeSpan SettleAfterInstall = TimeSpan.FromMinutes(5); // let installers finish first
    public static readonly TimeSpan DailySnapshot = TimeSpan.FromHours(24);

    private Database? _db;
    private DateTime _lastSync = DateTime.MinValue;
    private DateTime? _pendingAfterSince;   // new updates seen since this time; "after" snapshot still to take
    private DateTime _lastUserRefresh = DateTime.MinValue;
    private readonly EarlyWarningWatch _earlyWarning = new();
    public static readonly TimeSpan Housekeeping = TimeSpan.FromHours(24);
    // First housekeeping 15 minutes after start (not during the start-up work), then once a day.
    private DateTime _lastHousekeeping = DateTime.Now - Housekeeping + TimeSpan.FromMinutes(15);
    private DateTime _lastRestoreRead = DateTime.MinValue; // the newest Windows restore point, noted for the app
    private Baseline? _baseline;
    private DateTime _baselineLoaded = DateTime.MinValue;
    private CancellationToken _stop;
    // Check now (founder, Dec 16, 2026): one watch at a time, shared by every update asked about. The measuring runs
    // on its own thread, the rest in this loop; _watchLock guards _watching and _later.
    private sealed class Watched(SpeedUpResult result, UpdateEvent update, IReadOnlyCollection<string> fromRecords)
    {
        public SpeedUpResult Result = result;
        public readonly UpdateEvent Update = update;
        public readonly IReadOnlyCollection<string> FromRecords = fromRecords;
    }
    private readonly List<Watched> _watching = [];
    private readonly List<long> _later = [];
    private readonly object _watchLock = new();
    private DateTime _watchStarted;
    private Task<(MeasurementResult Measured, string? Stopped)>? _speedUpRun;
    private bool _watchReady;

    public void Run(CancellationToken stop, TimeSpan? runFor = null)
    {
        var started = DateTime.Now;
        var clock = Stopwatch.StartNew();
        var self = Process.GetCurrentProcess();
        int checks = 0, pauses = 0;
        TimeSpan? lastStatus = null; // when the status was last written (null = not yet)
        string state = "Running";

        _stop = stop;
        log($"RigDiff service started (version {typeof(ServiceLoop).Assembly.GetName().Version}).");
        RefreshUser();
        // Only Windows and administrators may change Diff's records (security check, Dec 15, 2026).
        if (UserContext.RunningAsLocalSystem)
            try { foreach (string done in SecureFolder.Lock()) log(done); }
            catch (Exception e) { log($"Could not protect the data folder: {e.Message}"); }

        // Local database (step 4b). If it can't be opened, the service keeps running without it and says so.
        try
        {
            _db = new Database(databasePath);
            // Useful from the first minute: store the update history Windows already has (no findings for old history).
            DateTime? lastSnapshot = _db.LatestSnapshotTime();
            var added = _db.AddUpdates(UpdateTimeline.Get(DateTime.Now.Date.AddDays(-30)).Updates);
            log($"Database ready ({_db.FilePath}): {_db.CountUpdates()} updates recorded ({added.Count} new).");
            // Updates installed at the restart that just happened (after the newest snapshot) are handled like any
            // new update: recorded as findings, watched, and compared with the snapshot from before them.
            if (lastSnapshot is DateTime ls)
                HandleNewUpdates(added.Where(u => u.HasTime && u.When > ls && u.When > DateTime.Now.AddHours(-24)).ToList());
            // After a restart Windows records some updates a few seconds after RigDiff starts (seen 10 Dec 2026:
            // KB5135566 logged 9 s after the first check), so look again 3 minutes after start, not 15.
            _lastSync = DateTime.Now - SyncEvery + TimeSpan.FromMinutes(3);
            ImportGameSessionsFromLog();
            // Footprint (step 8): a restart doesn't repeat the daily read of Windows' history (a ~46 MB temporary
            // copy); it waits until a day after the last one.
            if (_db?.LastHistoryRead is DateTime lastRead && DateTime.Now - lastRead < Housekeeping)
                _lastHousekeeping = lastRead;
        }
        catch (Exception e)
        {
            log($"Could not open the database: {e.Message}. Continuing without it.");
            _db?.Dispose();
            _db = null;
        }

        // A BIOS update happens outside Windows, so it's only visible after a restart: if the BIOS differs from the
        // newest snapshot, take an "after" snapshot (the comparison then records what the update changed).
        try
        {
            string? before = _db?.LatestSnapshot()?.Firmware?.BiosVersion;
            string? now = FirmwareReader.Read().BiosVersion;
            if (before is not null && now is not null && before != now)
            {
                _pendingAfterSince = DateTime.Now;
                log($"The BIOS changed since the last snapshot ({before} -> {now}); recording what changed.");
            }
        }
        catch (Exception e) { log($"Could not check the BIOS version: {e.Message}"); }

        // Windows tells RigDiff when something is installed (step 4c), so it doesn't have to keep checking.
        using var watcher = new UpdateWatcher();
        foreach (string problem in watcher.Problems) log($"Can't watch {problem}");

        while (!stop.IsCancellationRequested && (runFor is null || clock.Elapsed < runFor))
        {
            checks++;

            // Nothing while a game runs: wait (no repeated checking) until it closes, then let the PC settle.
            if (GameDetector.Detect() is { } game)
            {
                pauses++;
                state = $"Paused: {game.Name} {game.Reason}";
                var gameStarted = DateTime.Now;
                // Nothing is written while the game runs (not even the log or the status file, footprint test
                // Dec 10, 2026): everything about the pause is saved after the game closes.
                // Diff's gaming score (founder, Dec 11, 2026): only for a game the person said yes to, and for a game with
                // anti-cheat only after a separate yes. The one exception to "nothing while a game runs", by their choice. Frames are counted from outside the game and kept in memory until it closes.
                var (measure, whyNot) = (false, "");
                FrameMeter? meter = null;
                try
                {
                    var choices = GamingChoices.Load();
                    bool antiCheat = GamingChoices.HasAntiCheat(game.Name, GamingChoices.GamePaths().GetValueOrDefault(game.Name));
                    (measure, whyNot) = choices.Allowed(game.Name, antiCheat);
                    if (measure) meter = new FrameMeter(game.ProcessId);
                }
                catch (Exception e) { (measure, whyNot) = (false, $"couldn't start: {e.Message}"); meter?.Dispose(); meter = null; }
                OwnMemory.Release(); // while the game runs, RigDiff keeps as little memory as it can (founder's rule)
                bool closed = GameDetector.WaitUntilClosed(game, stop);
                FrameStats? frames = null;
                if (meter is not null)
                {
                    try { frames = meter.Finish(); } catch (Exception e) { whyNot = $"couldn't finish: {e.Message}"; }
                    meter.Dispose();
                }
                log($"{state} at {gameStarted:HH:mm:ss}; waited until it closed, " + (meter is not null
                    ? $"counting its frames from outside the game (gaming score){(frames is null ? ": too few frames to say anything" : $": {frames.AverageFps:0} FPS on average, 1% low {frames.Low1Fps:0}")}."
                    : $"measuring and writing nothing (gaming score: {whyNot})."));
                WriteStatus(started, state, checks, pauses, self, _db);
                RecordGameSession(gameStarted, DateTime.Now, game.Name, game.Reason);
                if (frames is not null)
                    try { _db?.AddGameFrames(gameStarted, game.Name, frames); }
                    catch (Microsoft.Data.Sqlite.SqliteException e) { log($"Could not record the frames: {e.Message}"); }
                if (!closed) break;
                log($"{game.Name} closed. Resuming in 30 seconds.");
                if (stop.WaitHandle.WaitOne(TimeSpan.FromSeconds(30))) break;
                state = "Running";
                lastStatus = null; // write a fresh status after a pause
            }

            try
            {
                if (DateTime.Now - _lastUserRefresh >= SyncEvery) RefreshUser();
                var activity = watcher.LastActivity;
                bool installSettled = activity is DateTime a && a > _lastSync && DateTime.Now - a >= SettleAfterInstall;
                if (installSettled || DateTime.Now - _lastSync >= SyncEvery) SyncUpdates();
                bool stillInstalling = activity is DateTime b && DateTime.Now - b < SettleAfterInstall;
                if (_pendingAfterSince is not null && !stillInstalling) AfterUpdateSnapshot();
                if (_db?.LatestSnapshotTime() is not DateTime latest || DateTime.Now - latest >= DailySnapshot) TakeSnapshot("daily");
                CheckEarlyWarning();
                CheckSpeedUp();
                if (DateTime.Now - _lastHousekeeping >= Housekeeping) { DailyHousekeeping(); OwnMemory.Release(); }
#if BUFF
                if (DateTime.Now - _lastRestoreRead >= TimeSpan.FromMinutes(30)) { RestorePoints.Refresh(); _lastRestoreRead = DateTime.Now; }
#endif
            }
            catch (Exception e)
            {
                log($"Problem while checking for updates: {e.Message}");
            }

            if (lastStatus is null || clock.Elapsed - lastStatus >= StatusEvery)
            {
                WriteStatus(started, state, checks, pauses, self, _db);
                lastStatus = clock.Elapsed;
            }

            stop.WaitHandle.WaitOne(CheckEvery);
        }
        WriteStatus(started, "Stopped", checks, pauses, self, _db);
        lock (_watchLock)
            foreach (var w in _watching)
                try { SpeedUp.Save(w.Result with { State = "stopped", Finished = DateTime.Now, Headline = Interrupted, Note = StartAgain }); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        _db?.Dispose();
        log("RigDiff service stopped.");
    }

    /// <summary>As Windows' own account, read the signed-in person's apps and settings (see UserContext).</summary>
    private void RefreshUser()
    {
        _lastUserRefresh = DateTime.Now;
        if (!UserContext.RunningAsLocalSystem) return; // run by a person: their own data is already the default
        var signedIn = UserContext.ForSignedInUser();
        bool had = UserContext.Current.IsSignedInUser;
        if (signedIn is not null)
        {
            UserContext.Current = signedIn;
            if (!had) log("Reading the signed-in person's apps and settings.");
        }
        else
        {
            UserContext.Current = UserContext.ForThisProcess();
            if (had) log("Nobody is signed in: per-user apps and settings are skipped until someone signs in.");
        }
    }

    /// <summary>When a game ran, with the graphics driver and BIOS from the newest snapshot before it (no new reading).</summary>
    private void RecordGameSession(DateTime from, DateTime to, string game, string? reason)
    {
        if (_db is null) return;
        try
        {
            var snap = _db.LatestSnapshot(before: from) ?? _db.LatestSnapshot();
            _db.AddGameSession(new Database.GameSession(from, to, game, reason,
                snap?.GpuLimits?.FirstOrDefault()?.DriverVersion, snap?.Firmware?.BiosVersion));
        }
        catch (Microsoft.Data.Sqlite.SqliteException e) { log($"Could not record the game session: {e.Message}"); }
    }

    /// <summary>
    /// Once (step 6d): game sessions from before they were stored, from the service's own log
    /// ("Paused: X ..." then "X closed."), so the Gaming screen is useful from the first day.
    /// </summary>
    private void ImportGameSessionsFromLog()
    {
        if (_db is null || _db.CountGameSessions() > 0 || !File.Exists(ServicePaths.LogFile)) return;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        (DateTime At, string Game, string Reason)? open = null;
        int imported = 0;
        foreach (string line in File.ReadLines(ServicePaths.LogFile))
        {
            if (line.Length < 21 || !DateTime.TryParseExact(line[..19], "yyyy-MM-dd HH:mm:ss", inv, System.Globalization.DateTimeStyles.None, out var at)) continue;
            string text = line[21..];
            if (text.StartsWith("Paused: ", StringComparison.Ordinal))
            {
                string rest = text["Paused: ".Length..];
                int space = rest.IndexOf(' ');
                if (space <= 0) continue;
                string reason = rest[(space + 1)..].Replace(". Waiting until it closes.", "");
                // Since Dec 10, 2026 the line is written after the game: "... at HH:mm:ss; waited until it closed, ...".
                var m = System.Text.RegularExpressions.Regex.Match(reason, @" at (\d\d:\d\d:\d\d); waited");
                var from = at;
                if (m.Success && TimeSpan.TryParse(m.Groups[1].Value, inv, out var t))
                {
                    from = at.Date + t;
                    if (from > at) from = from.AddDays(-1);
                    reason = reason[..m.Index];
                }
                open = (from, rest[..space], reason);
            }
            else if (open is { } o && (text.StartsWith(o.Game + " closed.", StringComparison.Ordinal) || text.StartsWith("RigDiff service stopped.", StringComparison.Ordinal)))
            {
                RecordGameSession(o.At, at, o.Game, o.Reason);
                imported++;
                open = null;
            }
        }
        if (imported > 0) log($"Recorded {imported} earlier game session(s) from the service log.");
    }

    /// <summary>Stores updates not seen before; each new one becomes a finding; an "after" snapshot follows.</summary>
    private void SyncUpdates()
    {
        _lastSync = DateTime.Now;
        if (_db is null) return;
        HandleNewUpdates(_db.AddUpdates(UpdateTimeline.Get(DateTime.Now.Date.AddDays(-2)).Updates));
    }

    private void HandleNewUpdates(IReadOnlyList<UpdateEvent> fresh)
    {
        if (_db is null || fresh.Count == 0) return;
        foreach (var u in fresh)
        {
            string sentence = $"New update: {UpdateText.KindLabel(u.Kind)}: {UpdateText.Describe(u)}";
            _db.AddFinding(u.Succeeded ? "Info" : "Worth watching", "Updates", sentence);
            log(sentence);
        }
        var installed = fresh.Where(u => u.Succeeded).ToList();
        if (installed.Count > 0)
        {
            _earlyWarning.Start(installed);
            log($"Watching closely for 2 hours (early warning) after {installed.Count} new update(s).");
            // Founder, Dec 16, 2026: each new update gets a first look after 10 minutes and an early answer after 2 hours.
            var ids = _db.UpdatesSince(DateTime.Now.Date.AddDays(-2)).Where(s => AutoWatch(s) && installed.Any(u => SameUpdate(u, s.Update)))
                .Select(s => s.Id).ToList();
            if (ids.Count > 0) StartOrJoin(ids);
            var earliest = installed.Min(u => u.HasTime ? u.When : u.When.Date);
            _pendingAfterSince = _pendingAfterSince is DateTime p && p < earliest ? p : earliest;
        }
    }

    private static bool SameUpdate(UpdateEvent a, UpdateEvent b) =>
        a.Name == b.Name && a.ToVersion == b.ToVersion && a.Kind == b.Kind && Math.Abs((a.When - b.When).TotalMinutes) < 1;

    /// <summary>After new updates: snapshot now, compare with the newest one from before them, store what changed.</summary>
    private void AfterUpdateSnapshot()
    {
        if (_db is null || _pendingAfterSince is not DateTime since) return;
        if (!CanSnapshot()) return;
        var before = _db.LatestSnapshot(before: since);
        var after = Inventory.Take();
        _db.AddSnapshot(after, "after-update");
        _pendingAfterSince = null;
        if (before is null)
        {
            log("Took an 'after update' snapshot (no earlier snapshot to compare with yet).");
            return;
        }
        var cmp = SnapshotDiff.Compare(before, after);
        foreach (var c in cmp.Changes)
        {
            // An update lowering a hardware limit is the founder's main concern: never just "info".
            string level = c.Area is "Hardware limits" or "BIOS" && c.Change == "Lowered" ? "Worth watching" : "Info";
            _db.AddFinding(level, c.Area, c.Sentence);
        }
        log($"After the update(s): compared with the snapshot from {before.Taken:d MMM HH:mm}: {cmp.Changes.Count} change(s) recorded.");
    }

    /// <summary>Early warning (step 4d): during the 2 hours after new updates, severe problems become findings.</summary>
    private void CheckEarlyWarning()
    {
        if (!_earlyWarning.Active && _earlyWarning.Until is null) return;
        // Each app's usual, from Windows' history (refreshed at most once a day; the service has the rights to read it).
        if (_baseline is null || DateTime.Now - _baselineLoaded >= TimeSpan.FromHours(6))
        {
            _baseline = BaselineStore.GetOrRefresh(out _);
            _baselineLoaded = DateTime.Now;
        }
        foreach (var hit in _earlyWarning.Check(_baseline, () => UpdateHistory.StillInstalling(DateTime.Now.AddDays(-2))))
        {
            _db?.AddFinding("Problem found", "Early warning", hit.Sentence);
            log(hit.Sentence);
        }
    }

    /// <summary>
    /// Waits, doing nothing, until the game closes (true), or until the person asks to keep measuring through it (false).
    /// Their ask arrives in the request file; Windows reports the change, so nothing is checked over and over.
    /// </summary>
    private static bool WaitOutGame(RunningGame game, Func<IReadOnlyCollection<long>> ids, CancellationToken stop)
    {
        var since = DateTime.Now;
        bool mayKeepGoing = !GamingChoices.HasAntiCheat(game.Name, GamingChoices.GamePaths().GetValueOrDefault(game.Name));
        using var keep = new CancellationTokenSource();
        using var either = CancellationTokenSource.CreateLinkedTokenSource(stop, keep.Token);
        void Check()
        {
            var watched = ids();
            if (mayKeepGoing && SpeedUp.Pending().Any(r => r.KeepGoing && watched.Contains(r.UpdateId) && r.Asked >= since.AddSeconds(-60)))
                try { keep.Cancel(); } catch (ObjectDisposedException) { }
        }
        FileSystemWatcher? watcher = null;
        if (mayKeepGoing)
        {
            try
            {
                watcher = new FileSystemWatcher(Path.GetDirectoryName(SpeedUp.RequestFile)!, Path.GetFileName(SpeedUp.RequestFile))
                    { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size };
                watcher.Changed += (_, _) => Check();
                watcher.EnableRaisingEvents = true;
            }
            catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { watcher = null; }
            Check();
        }
        try { return GameDetector.WaitUntilClosed(game, either.Token); }
        finally { watcher?.Dispose(); }
    }

    private const string StartAgain = "The 7-day result still follows.";
    // A watch interrupted by the service stopping (the PC shut down or slept) starts again when it comes back.
    private const string Interrupted = "Stopped: Diff's background service stopped. It starts again by itself.";

    /// <summary>
    /// Check now (founder, Dec 16, 2026): start or join the watch for each update asked about; after 10 minutes of
    /// measuring, a first look for each; when the 2 hours are over (and no game runs), read Windows' records once more,
    /// work out the before and after, and save each update's early answer.
    /// </summary>
    private void CheckSpeedUp()
    {
        if (_db is null) return;
        if (!_watchReady)
        {
            _watchReady = true;
            // A watch that was running when the service last stopped starts again from the beginning (founder, Dec 16:
            // every new update is watched by itself, so nobody would press a button to restart it); so does one for an
            // update that came in just before the service stopped and was never watched.
            var results = SpeedUp.Load();
            var again = results.Where(r => r.State is "running" or "waiting"
                    || (r.State == "stopped" && r.Headline is Interrupted or "Stopped: Diff's background service stopped" && DateTime.Now - r.Started < TimeSpan.FromHours(12))).Select(r => r.UpdateId)
                .Concat(_db.UpdatesSince(DateTime.Now.Date.AddDays(-1))
                    .Where(s => AutoWatch(s) && DateTime.Now - s.SeenAt < SpeedUp.Length && results.All(r => r.UpdateId != s.Id)).Select(s => s.Id))
                .Distinct().ToList();
            if (again.Count > 0) StartOrJoin(again);
        }
        if (SpeedUp.Take() is { Count: > 0 } asks) StartOrJoin(asks.Select(a => a.UpdateId).Distinct().ToList());
        if (_speedUpRun is { IsCompleted: true } run) FinishWatch(run);
    }

    /// <summary>Watched by itself: installed, and seen by Diff within 6 hours of installing (not from before Diff ran).</summary>
    private static bool AutoWatch(Database.StoredUpdate s) => s.Update.Succeeded && s.SeenAt - s.Update.When <= TimeSpan.FromHours(6);

    private IReadOnlyCollection<long> WatchedIds() { lock (_watchLock) return _watching.Select(w => w.Result.UpdateId).ToList(); }

    private void StartOrJoin(List<long> ids)
    {
        var recent = _db!.UpdatesSince(DateTime.Now.Date.AddDays(-Scoring.WatchDays - 1));
        var now = DateTime.Now;
        foreach (long id in ids)
        {
            var s = recent.FirstOrDefault(x => x.Id == id);
            if (s is null || !s.Update.Succeeded) { log($"Asked to watch an update Diff isn't checking (id {id}); nothing started."); continue; }
            string name = Format.NameWithoutVersion(s.Update.Name, s.Update.ToVersion);
            lock (_watchLock)
            {
                if (_watching.Any(w => w.Result.UpdateId == id) || _later.Contains(id)) continue;
                // Installed after the running watch began: what was measured before it came can't count for it, so it waits.
                if (_speedUpRun is not null && s.Update.When > _watchStarted)
                {
                    _later.Add(id);
                    SpeedUp.Save(new SpeedUpResult(id, "waiting", now, _watching[0].Result.Until + SpeedUp.Length));
                    log($"First 2 hours: {name} starts when the check running now ends.");
                    continue;
                }
                var result = _speedUpRun is null ? new SpeedUpResult(id, "running", now, now + SpeedUp.Length)
                    : new SpeedUpResult(id, "running", _watchStarted, _watching[0].Result.Until);
                _watching.Add(new Watched(result, s.Update, _db.ImpactFor(id).Where(i => i.Related).Select(i => i.App.App).ToList()));
                SpeedUp.Save(result);
            }
            log(_speedUpRun is null ? $"First 2 hours: watching {name} closely." : $"First 2 hours: {name} joins the check running now.");
        }
        if (_speedUpRun is not null || WatchedIds().Count == 0) return;

        _watchStarted = DateTime.Now;
        var stop = _stop;
        _speedUpRun = Task.Run(() =>
        {
            // Founder, Dec 15, 2026: a game pauses the check, which carries on after it closes. Nothing is measured
            // or written meanwhile. The person may choose to keep measuring (games without anti-cheat only).
            var soFar = TimeSpan.Zero;
            var pause = new MeasurePause
            {
                Look = GameDetector.Detect, // every 30 seconds, the service's own look (a service can't see the screen)
                Wait = game => WaitOutGame(game, WatchedIds, stop),
                Changed = game =>
                {
                    if (game is not null) return;
                    lock (_watchLock)
                        foreach (var w in _watching)
                        {
                            w.Result = w.Result with { Until = DateTime.Now + (SpeedUp.Length - soFar) };
                            try { SpeedUp.Save(w.Result); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                        }
                },
            };
            var measured = Measurement.Run(SpeedUp.Length, t => soFar = t, stop, null, pause,
                t => t >= SpeedUp.FirstLookAfter && NeedsFirstLook(), FirstLooks);
            return (measured, Measurement.PauseNote(measured));
        });
    }

    private bool NeedsFirstLook() { lock (_watchLock) return _watching.Any(w => w.Result.FirstAt is null); }

    /// <summary>The first look for each watched update that has none yet (an update that joined late gets its own).</summary>
    private void FirstLooks(MeasurementResult measured)
    {
        lock (_watchLock)
            foreach (var w in _watching.Where(w => w.Result.FirstAt is null))
            {
                w.Result = SpeedUp.FirstLook(w.Result, measured, SpeedUp.OwnApps(w.Update, w.FromRecords, measured), _baseline);
                try { SpeedUp.Save(w.Result); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                log($"First 2 hours: first look for {Format.NameWithoutVersion(w.Update.Name, w.Update.ToVersion)}: {w.Result.FirstHeadline}");
            }
    }

    private void FinishWatch(Task<(MeasurementResult Measured, string? Stopped)> run)
    {
        List<Watched> done;
        lock (_watchLock) { done = [.. _watching]; _watching.Clear(); }
        _speedUpRun = null;
        if (run.IsFaulted)
        {
            log($"First 2 hours: couldn't finish: {run.Exception?.GetBaseException().Message}");
            foreach (var w in done)
                SpeedUp.Save(w.Result with { State = "stopped", Finished = DateTime.Now, Headline = "The check couldn't finish", Note = StartAgain });
        }
        else
        {
            var (measured, stopped) = run.Result;
            // Founder, Dec 16, 2026: no extra copy of Windows' records for these (drive writes stay small); the before
            // and after comes with the daily read.
            _baseline ??= BaselineStore.Load();
            foreach (var w in done)
            {
                var fromRecords = _db!.ImpactFor(w.Result.UpdateId).Where(i => i.Related).Select(i => i.App.App);
                var answer = SpeedUp.Answer(w.Result, measured, SpeedUp.OwnApps(w.Update, fromRecords, measured), _baseline, stopped);
                SpeedUp.Save(answer);
                string name = Format.NameWithoutVersion(w.Update.Name, w.Update.ToVersion);
                string level = answer.Level switch { "bad" => "Problem found", "watch" => "Worth watching", _ => "Info" };
                _db.AddFinding(level, "Speed up", $"Early answer for {name}: {answer.Headline}");
                log($"First 2 hours done for {name}: {answer.Headline}");
            }
        }
        // Updates installed after that watch began start their own now.
        List<long> later;
        lock (_watchLock) { later = [.. _later]; _later.Clear(); }
        if (later.Count > 0) StartOrJoin(later);
    }

    /// <summary>
    /// Once a day (step 4e): refresh each app's usual from Windows' history (one ~46 MB temporary copy, the
    /// founder's once-a-day decision) and remove old data so the database stays small.
    /// </summary>
    private void DailyHousekeeping()
    {
        _lastHousekeeping = DateTime.Now;
        if (SrumReader.IsAdmin && _db is not null) _db.LastHistoryRead = DateTime.Now;
        // One read of Windows' history a day (founder's decision) serves both each app's usual and each update's
        // before/after (step 6b). Without admin rights (a person running it in a window), only the saved usual is used.
        if (SrumReader.IsAdmin)
        {
            try
            {
                var history = SrumReader.Read(DateTime.Now.Date.AddDays(-BaselineStore.HistoryDays));
                _baseline = BaselineStore.UpdateFrom(history);
                log($"Read Windows' history ({history.TimeTaken.TotalSeconds:0.0} s, temporary copy of {Format.Size(history.CopySizeBytes)} deleted); each app's usual refreshed.");
                SaveUpdateImpacts(history);
                _db?.SaveAppWeeks(AppWeek.Build(history, DateTime.Now.Date));
            }
            catch (Exception e)
            {
                log($"Could not read Windows' history today: {e.Message}");
                _baseline = BaselineStore.Load();
            }
        }
        else
        {
            _baseline = BaselineStore.GetOrRefresh(out string note);
            log(note);
        }
        _baselineLoaded = DateTime.Now;
        if (_db is null) return;
        PowerHistoryRead();
        var removed = _db.Tidy();
        log($"Daily tidy-up: removed {removed.OwnUsage} old usage records, {removed.Snapshots} old snapshots, " +
            $"{removed.Findings} old findings. Database: {Format.Size(_db.FileSizeBytes())}.");
    }

    /// <summary>
    /// Once a day: wake-ups from Windows' event log, and on laptops Windows' battery report (daily battery use in use and
    /// asleep, capacity). Both are Windows' own history, so updates from before Diff was installed can be compared too.
    /// </summary>
    private void PowerHistoryRead()
    {
        try
        {
            var since = _db!.WakeUps(DateTime.Now.AddDays(-400)).Select(w => w.WokeAt).DefaultIfEmpty(DateTime.Now.AddDays(-90)).Max();
            var wakes = SleepHistory.Read(since);
            _db.AddWakeUps(wakes);
            var battery = BatteryReports.Read(30);
            if (battery is not null) _db.SaveBatteryDays(battery.Days);
            log($"Power: {wakes.Count} new wake-ups recorded" + (battery is null ? "; no battery." : $"; battery report read ({battery.Days.Count} periods, file deleted)."));
        }
        catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException or UnauthorizedAccessException)
        {
            log($"Power: couldn't read today's power history: {e.Message}");
        }
    }

    /// <summary>
    /// Before vs after for each update of the last 14 days (with a known time), from the history just read:
    /// its own apps per hour they ran, 7 days before vs since. Stored for the app; recomputed daily with more hours.
    /// </summary>
    private void SaveUpdateImpacts(SrumHistory history)
    {
        if (_db is null) return;
        var stored = _db.UpdatesSince(DateTime.Now.Date.AddDays(-14)).Where(s => s.Update.HasTime && s.Update.Succeeded).ToList();
        var all = stored.Select(s => s.Update).ToList();
        int saved = 0;
        foreach (var s in stored)
        {
            var impact = UpdateImpact.Analyze(s.Update, history, all);
            if (impact.HoursOfDataAfter < 1.5) continue; // too recent for Windows' records
            _db.SaveImpact(s.Id, impact);
            saved++;
        }
        log($"Before/after worked out for {saved} update(s) from Windows' history.");
    }

    private void TakeSnapshot(string reason)
    {
        if (_db is null || !CanSnapshot()) return;
        _db.AddSnapshot(Inventory.Take(), reason);
        log($"Took a {reason} snapshot.");
    }

    /// <summary>
    /// Snapshots only when the per-user parts can be read (someone is signed in, or a person runs RigDiff);
    /// otherwise per-user apps would wrongly look "removed".
    /// </summary>
    private static bool CanSnapshot() => !UserContext.RunningAsLocalSystem || UserContext.Current.IsSignedInUser;

    // For RigDiff's own usage per period (not since start: the first seconds after starting are busier).
    private static TimeSpan _lastCpu = TimeSpan.Zero;
    private static DateTime _lastCpuAt = DateTime.MinValue;
    private static ulong _lastBytes;

    /// <summary>Saves the status file; adds RigDiff's own usage for the last period (5+ minutes) to the database.</summary>
    private static void WriteStatus(DateTime started, string state, int checks, int pauses, Process self, Database? db)
    {
        self.Refresh();
        var now = DateTime.Now;
        double seconds = Math.Max(1, (now - started).TotalSeconds);
        double cpuSinceStart = self.TotalProcessorTime.TotalSeconds / seconds / Environment.ProcessorCount * 100;
        var snapshot = ProcessSnapshot.Take();
        var mine = snapshot.GetValueOrDefault(Environment.ProcessId);
        RecordApps(snapshot, now, state, db);
        long memory = mine?.MemoryBytes ?? self.WorkingSet64;
        ulong bytesNow = mine?.BytesWritten ?? 0;
        double memoryMB = Math.Round(memory / 1024d / 1024d, 1);

        var status = new ServiceStatus(started, now, state, checks, pauses, Math.Round(cpuSinceStart, 3), memoryMB);
        try
        {
            Directory.CreateDirectory(ServicePaths.DataFolder);
            File.WriteAllText(ServicePaths.StatusFile, JsonSerializer.Serialize(status));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }

        // Long-term record of RigDiff's own usage (proof it stays within the founder's limits): per period of
        // at least 5 minutes, starting after the first one (start-up work isn't representative).
        if (_lastCpuAt != DateTime.MinValue && now - _lastCpuAt >= TimeSpan.FromMinutes(5))
        {
            double periodCpu = (self.TotalProcessorTime - _lastCpu).TotalSeconds / (now - _lastCpuAt).TotalSeconds
                               / Environment.ProcessorCount * 100;
            long written = bytesNow >= _lastBytes ? (long)(bytesNow - _lastBytes) : 0;
            try { db?.AddOwnUsage(Math.Round(periodCpu, 3), memoryMB, state, written); }
            catch (Microsoft.Data.Sqlite.SqliteException) { }
        }
        if (_lastCpuAt == DateTime.MinValue || now - _lastCpuAt >= TimeSpan.FromMinutes(5))
        {
            _lastCpu = self.TotalProcessorTime;
            _lastCpuAt = now;
            _lastBytes = bytesNow;
        }
    }

    // Each app's memory and processor per day (step 6c), from the same look as RigDiff's own usage: no extra work.
    private static readonly AppDayRecorder _appDays = new();

    private static void RecordApps(Dictionary<int, ProcessSnapshot.Sample> snapshot, DateTime now, string state, Database? db)
    {
        try
        {
            IReadOnlyList<AppDay> finished;
            if (state == "Running") { finished = _appDays.Add(snapshot, now); RecordPower(now, db); }
            else if (state == "Stopped") finished = _appDays.TakeDay();
            else { _appDays.Forget(); return; } // paused for a game: nothing recorded
            if (finished.Count > 0) db?.AddAppDays(finished);
        }
        catch (Microsoft.Data.Sqlite.SqliteException) { }
    }

    /// <summary>
    /// Memory in use by the whole PC and the graphics card's power draw (NVIDIA's own tool), every 10 minutes while no
    /// game runs: a few bytes a day. "Idle" readings are those where the card was less than 15% busy.
    /// </summary>
    private static void RecordPower(DateTime now, Database? db)
    {
        if (db is null) return;
        try
        {
            if (PowerReadings.MemoryInUse() is long used) db.AddPowerSample(now, "memory_in_use", used);
            var gpu = PowerReadings.Gpus().FirstOrDefault();
            if (gpu is not null)
            {
                db.AddPowerSample(now, "gpu_w", gpu.Watts);
                if (gpu.Busy < PowerReadings.IdleBusy) db.AddPowerSample(now, "gpu_idle_w", gpu.Watts);
            }
        }
        catch (Microsoft.Data.Sqlite.SqliteException) { }
    }

    public static ServiceStatus? ReadStatus()
    {
        try { return JsonSerializer.Deserialize<ServiceStatus>(File.ReadAllText(ServicePaths.StatusFile)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
}

/// <summary>A small log in C:\ProgramData\RigDiff\service.log; kept under 1 MB (the older half is set aside).</summary>
public static class ServiceLog
{
    private const long MaxBytes = 1024 * 1024;
    private static readonly object Gate = new();

    public static void Write(string message)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(ServicePaths.DataFolder);
                var file = new FileInfo(ServicePaths.LogFile);
                if (file.Exists && file.Length > MaxBytes)
                    File.Move(file.FullName, file.FullName + ".old", overwrite: true);
                File.AppendAllText(ServicePaths.LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}{Environment.NewLine}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
