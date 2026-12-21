using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace RigDiff.Core;

/// <summary>A finding saved for later (early warnings, results), in plain words.</summary>
public sealed record StoredFinding(long Id, DateTime At, string Level, string Area, string Sentence, bool Seen);

/// <summary>
/// RigDiff's local database: C:\ProgramData\RigDiff\rigdiff.db, on this PC only (founder's privacy rule).
/// Uses the SQLite built into Windows (winsqlite3.dll) through Microsoft's library.
///
/// Holds: updates RigDiff has seen, snapshots (compressed), findings, and the service's own usage over time.
/// Written by the background service; commands can read it.
/// </summary>
public sealed class Database : IDisposable
{
    private const int SchemaVersion = 10;
    private readonly SqliteConnection _connection;

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "RigDiff", "rigdiff.db");

    static Database() => SQLitePCL.Batteries_V2.Init(); // use Windows' own SQLite

    public string FilePath { get; }

    public Database(string? path = null, bool readOnly = false)
    {
        FilePath = path ?? DefaultPath;
        if (!readOnly) Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = FilePath,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
        };
        _connection = new SqliteConnection(builder.ToString());
        _connection.Open();
        if (readOnly && !Readable())
        {
            // While the service is stopped, SQLite wants to create its helper files, which the app may not (the folder is
            // protected, see SecureFolder). Nobody is writing then, so read the file as it is.
            _connection.Dispose();
            builder.DataSource = new Uri(Path.GetFullPath(FilePath)).AbsoluteUri + "?immutable=1";
            _connection = new SqliteConnection(builder.ToString());
            _connection.Open();
        }
        if (!readOnly)
        {
            Execute("PRAGMA journal_mode=WAL;");   // readers don't block the service while it writes
            Execute("PRAGMA synchronous=NORMAL;"); // fewer drive writes; still safe if the PC loses power
            CreateTables();
        }
    }

    public void Dispose() => _connection.Dispose();

    private bool Readable()
    {
        try { Scalar<long>("SELECT COUNT(*) FROM sqlite_master;"); return true; }
        catch (SqliteException e) when (e.SqliteErrorCode is 8 or 14) { return false; } // read-only folder / can't open helper files
    }

    private void CreateTables()
    {
        Execute("""
            CREATE TABLE IF NOT EXISTS info (key TEXT PRIMARY KEY, value TEXT);
            CREATE TABLE IF NOT EXISTS updates (
                id INTEGER PRIMARY KEY,
                key TEXT NOT NULL UNIQUE,      -- kind|package-or-name|to-version|time: the same update is stored once
                seen_at TEXT NOT NULL,         -- when RigDiff first saw it
                happened_at TEXT NOT NULL,
                has_time INTEGER NOT NULL,
                kind TEXT NOT NULL,
                name TEXT NOT NULL,
                from_version TEXT,
                to_version TEXT,
                succeeded INTEGER NOT NULL,
                package TEXT);
            CREATE TABLE IF NOT EXISTS snapshots (
                id INTEGER PRIMARY KEY,
                taken_at TEXT NOT NULL,
                reason TEXT NOT NULL,          -- daily, after-update, scan, manual
                as_admin INTEGER,
                data BLOB NOT NULL);           -- the snapshot as compressed JSON (~20-30 KB)
            CREATE TABLE IF NOT EXISTS findings (
                id INTEGER PRIMARY KEY,
                at TEXT NOT NULL,
                level TEXT NOT NULL,           -- Problem found, Worth watching, Nothing alarming, Info
                area TEXT NOT NULL,
                sentence TEXT NOT NULL,
                seen INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE IF NOT EXISTS own_usage (
                at TEXT NOT NULL,
                processor_percent REAL NOT NULL,
                memory_mb REAL NOT NULL,
                state TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS ix_snapshots_taken ON snapshots(taken_at);
            CREATE INDEX IF NOT EXISTS ix_findings_at ON findings(at);
            -- Version 4 (Dec 7, 2026): each update's before/after per app, from Windows' history (worked out once a day).
            CREATE TABLE IF NOT EXISTS update_impact (
                update_id INTEGER NOT NULL,
                computed_at TEXT NOT NULL,
                hours_after REAL NOT NULL,     -- hours of Windows' records after the update when worked out
                app TEXT NOT NULL,
                related INTEGER NOT NULL,      -- 1 = the update's own app; 0 = a big change elsewhere on the PC
                before_per_hour REAL NOT NULL, -- drive writes per hour it ran, 7 days before
                before_hours INTEGER NOT NULL,
                after_per_hour REAL NOT NULL,  -- since the update
                after_hours INTEGER NOT NULL,
                sent_before_per_hour REAL NOT NULL,
                sent_after_per_hour REAL NOT NULL);
            CREATE INDEX IF NOT EXISTS ix_impact_update ON update_impact(update_id);
            -- Version 5 (Dec 7, 2026): each app's memory and processor per day (RigDiff's own looks, every 10 minutes),
            -- and each app's usual day vs this week from Windows' history (replaced daily).
            CREATE TABLE IF NOT EXISTS app_days (
                day TEXT NOT NULL,
                app TEXT NOT NULL,
                description TEXT,
                samples INTEGER NOT NULL,
                memory_median INTEGER NOT NULL,
                memory_peak INTEGER NOT NULL,
                processor_seconds REAL NOT NULL,
                sampled_seconds REAL NOT NULL,
                PRIMARY KEY (day, app));
            CREATE TABLE IF NOT EXISTS app_weeks (
                app TEXT PRIMARY KEY,
                computed_at TEXT NOT NULL,
                usual_days INTEGER NOT NULL,
                usual_written_per_day INTEGER NOT NULL,
                usual_sent_per_day INTEGER NOT NULL,
                week_days INTEGER NOT NULL,
                week_written_per_day INTEGER NOT NULL,
                week_sent_per_day INTEGER NOT NULL);
            -- Version 6 (Dec 10, 2026): when each game ran (RigDiff paused for it), with the driver and BIOS at the time.
            CREATE TABLE IF NOT EXISTS game_sessions (
                started TEXT NOT NULL,
                ended TEXT NOT NULL,
                game TEXT NOT NULL,            -- program name, e.g. VALORANT-Win64-Shipping.exe
                reason TEXT,                   -- why RigDiff counted it as a game
                driver TEXT,                   -- graphics driver version at the time
                bios TEXT,
                PRIMARY KEY (started, game));
            -- Version 7 (Dec 11, 2026): the gaming score: a game session's frames, measured from outside the game.
            CREATE TABLE IF NOT EXISTS game_frames (
                started TEXT NOT NULL,          -- the game session (game_sessions.started)
                game TEXT NOT NULL,
                frames INTEGER NOT NULL,
                seconds REAL NOT NULL,
                average_fps REAL NOT NULL,
                low1_fps REAL NOT NULL,         -- slowest 1% of frames
                low01_fps REAL NOT NULL,        -- slowest 0.1%
                typical_ms REAL NOT NULL,       -- median frame time
                stutters INTEGER NOT NULL,      -- frames over 2.5x the typical frame time
                PRIMARY KEY (started, game));
            -- Version 9 (Dec 15, 2026): power and memory. Daily averages from the service's look every 10 minutes
            -- (memory_in_use bytes, gpu_w, gpu_idle_w watts), never while a game runs; each day of Windows' battery
            -- report (laptops); each wake from sleep.
            CREATE TABLE IF NOT EXISTS power_days (
                day TEXT NOT NULL,
                what TEXT NOT NULL,
                samples INTEGER NOT NULL,
                total REAL NOT NULL,
                PRIMARY KEY (day, what));
            CREATE TABLE IF NOT EXISTS battery_days (
                start TEXT PRIMARY KEY,
                end TEXT NOT NULL,
                design_mwh INTEGER NOT NULL,
                full_mwh INTEGER NOT NULL,
                cycles INTEGER NOT NULL,
                active_dc_seconds REAL NOT NULL,
                active_dc_mwh INTEGER NOT NULL,
                sleep_dc_seconds REAL NOT NULL,
                sleep_dc_mwh INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS wake_ups (
                slept_at TEXT PRIMARY KEY,
                woke_at TEXT NOT NULL,
                source TEXT NOT NULL);
            """);
        // Version 2 (Dec 2, 2026): Store updates are identified by package, not by display name (names depend on
        // whose settings are read). Updates stored under version 1 are cleared once; the service refills them
        // from Windows' records on its next start.
        string? stored = ScalarOrNull("SELECT value FROM info WHERE key = 'schema_version';");
        if (stored is not null && int.TryParse(stored, out int v) && v < 2)
            Execute("DELETE FROM updates;");
        // Version 3 (Dec 7, 2026): RigDiff's own drive writes per period (proof of "a few MB a day").
        if (ScalarOrNull("SELECT name FROM pragma_table_info('own_usage') WHERE name = 'bytes_written';") is null)
            Execute("ALTER TABLE own_usage ADD COLUMN bytes_written INTEGER NOT NULL DEFAULT 0;");
        // Version 10 (Dec 22, 2026): each measured game session's second-by-second timeline (frames, slow frames, slowest frame).
        if (ScalarOrNull("SELECT name FROM pragma_table_info('game_frames') WHERE name = 'timeline';") is null)
            Execute("ALTER TABLE game_frames ADD COLUMN timeline BLOB;");
        // Version 8 (Dec 15, 2026): remove people's names that earlier versions stored (see Privacy.Names).
        if (stored is not null && int.TryParse(stored, out int old) && old < 8) RemoveNames(Privacy.Names());
        Execute("INSERT OR REPLACE INTO info(key, value) VALUES ('schema_version', $v);", ("$v", SchemaVersion.ToString()));
    }

    /// <summary>
    /// Cleans names out of everything already stored, all or nothing, then rewrites the file so the old text isn't left
    /// in its unused parts. Nothing else in the records changes.
    /// </summary>
    public void RemoveNames(IReadOnlyList<string> names)
    {
        using (var tx = _connection.BeginTransaction())
        {
            var ids = new List<long>();
            using (var cmd = _connection.CreateCommand())
            {
                cmd.CommandText = "SELECT id FROM snapshots;";
                using var r = cmd.ExecuteReader();
                while (r.Read()) ids.Add(r.GetInt64(0));
            }
            foreach (long id in ids)
            {
                using var cmd = _connection.CreateCommand();
                cmd.CommandText = "SELECT data FROM snapshots WHERE id = $id;";
                cmd.Parameters.AddWithValue("$id", id);
                if (cmd.ExecuteScalar() is byte[] data && Unpack(data) is { } snapshot)
                    Execute("UPDATE snapshots SET data = $d WHERE id = $id;", ("$d", Pack(Privacy.Scrub(snapshot, names))), ("$id", id));
            }
            foreach (var (table, column) in new[] { ("findings", "sentence"), ("updates", "name"), ("updates", "key"), ("app_days", "app"),
                ("app_days", "description"), ("app_weeks", "app"), ("update_impact", "app"), ("game_sessions", "game"), ("game_sessions", "reason"), ("game_frames", "game"), ("wake_ups", "source") })
            {
                var changes = new List<(long Row, string Text)>();
                using (var cmd = _connection.CreateCommand())
                {
                    cmd.CommandText = $"SELECT rowid, {column} FROM {table} WHERE {column} IS NOT NULL;";
                    using var r = cmd.ExecuteReader();
                    while (r.Read())
                        if (r.GetString(1) is var text && Privacy.Scrub(text, names) is var clean && clean != text) changes.Add((r.GetInt64(0), clean));
                }
                foreach (var (row, text) in changes)
                    Execute($"UPDATE OR REPLACE {table} SET {column} = $t WHERE rowid = $r;", ("$t", text), ("$r", row));
            }
            tx.Commit();
        }
        Execute("VACUUM;");
        Execute("PRAGMA wal_checkpoint(TRUNCATE);");
    }

    private static byte[] Pack(Snapshot snapshot)
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(snapshot);
        using var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionLevel.SmallestSize, leaveOpen: true)) gzip.Write(json);
        return packed.ToArray();
    }

    private static Snapshot? Unpack(byte[] data)
    {
        using var gzip = new GZipStream(new MemoryStream(data), CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Snapshot>(gzip);
    }

    // --- Housekeeping (step 4e) ------------------------------------------------------

    /// <summary>What daily housekeeping removed.</summary>
    public sealed record TidyResult(int OwnUsage, int Snapshots, int Findings);

    // --- Power and memory (Dec 15, 2026) -----------------------------------------------------

    private static string Day(DateTime d) => d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Adds one reading to today's average of <paramref name="what"/> (memory_in_use, gpu_w, gpu_idle_w).</summary>
    public void AddPowerSample(DateTime when, string what, double value) =>
        Execute("""
            INSERT INTO power_days(day, what, samples, total) VALUES ($d, $w, 1, $v)
            ON CONFLICT(day, what) DO UPDATE SET samples = samples + 1, total = total + excluded.total;
            """, ("$d", Day(when)), ("$w", what), ("$v", value));

    /// <summary>Each day's average per kind since <paramref name="since"/>.</summary>
    public IReadOnlyList<(DateTime Day, string What, int Samples, double Average)> PowerDays(DateTime since)
    {
        var list = new List<(DateTime, string, int, double)>();
        if (ScalarOrNull("SELECT name FROM sqlite_master WHERE type='table' AND name='power_days';") is null) return list;
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT day, what, samples, total FROM power_days WHERE day >= $d ORDER BY day;";
        cmd.Parameters.AddWithValue("$d", Day(since));
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add((DateTime.Parse(r.GetString(0), System.Globalization.CultureInfo.InvariantCulture), r.GetString(1), (int)r.GetInt64(2),
                r.GetDouble(3) / Math.Max(1, r.GetInt64(2))));
        return list;
    }

    /// <summary>Stores (or refreshes) the days of Windows' battery report.</summary>
    public void SaveBatteryDays(IEnumerable<BatteryDay> days)
    {
        using var tx = _connection.BeginTransaction();
        foreach (var d in days.Where(d => d.Start != DateTime.MinValue))
            Execute("""
                INSERT OR REPLACE INTO battery_days(start, end, design_mwh, full_mwh, cycles, active_dc_seconds, active_dc_mwh, sleep_dc_seconds, sleep_dc_mwh)
                VALUES ($s, $e, $dc, $fc, $c, $as, $ae, $ss, $se);
                """, ("$s", Iso(d.Start)), ("$e", Iso(d.End)), ("$dc", d.DesignMWh), ("$fc", d.FullMWh), ("$c", d.Cycles),
                ("$as", d.ActiveDc.TotalSeconds), ("$ae", d.ActiveDcMWh), ("$ss", d.SleepDc.TotalSeconds), ("$se", d.SleepDcMWh));
        tx.Commit();
    }

    public IReadOnlyList<BatteryDay> BatteryDays(DateTime since)
    {
        var list = new List<BatteryDay>();
        if (ScalarOrNull("SELECT name FROM sqlite_master WHERE type='table' AND name='battery_days';") is null) return list;
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT start, end, design_mwh, full_mwh, cycles, active_dc_seconds, active_dc_mwh, sleep_dc_seconds, sleep_dc_mwh FROM battery_days WHERE end >= $d ORDER BY start;";
        cmd.Parameters.AddWithValue("$d", Iso(since));
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new BatteryDay(DateTime.Parse(r.GetString(0), System.Globalization.CultureInfo.InvariantCulture),
                DateTime.Parse(r.GetString(1), System.Globalization.CultureInfo.InvariantCulture), r.GetInt64(2), r.GetInt64(3), (int)r.GetInt64(4),
                TimeSpan.FromSeconds(r.GetDouble(5)), r.GetInt64(6), TimeSpan.FromSeconds(r.GetDouble(7)), r.GetInt64(8)));
        return list;
    }

    /// <summary>Stores wake-ups not stored yet.</summary>
    public void AddWakeUps(IEnumerable<WakeUp> wakes)
    {
        using var tx = _connection.BeginTransaction();
        foreach (var w in wakes)
            Execute("INSERT OR IGNORE INTO wake_ups(slept_at, woke_at, source) VALUES ($s, $w, $src);",
                ("$s", Iso(w.SleptAt)), ("$w", Iso(w.WokeAt)), ("$src", Privacy.Scrub(w.Source)));
        tx.Commit();
    }

    public IReadOnlyList<WakeUp> WakeUps(DateTime since)
    {
        var list = new List<WakeUp>();
        if (ScalarOrNull("SELECT name FROM sqlite_master WHERE type='table' AND name='wake_ups';") is null) return list;
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT slept_at, woke_at, source FROM wake_ups WHERE woke_at >= $d ORDER BY slept_at;";
        cmd.Parameters.AddWithValue("$d", Iso(since));
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new WakeUp(DateTime.Parse(r.GetString(0), System.Globalization.CultureInfo.InvariantCulture),
                DateTime.Parse(r.GetString(1), System.Globalization.CultureInfo.InvariantCulture), r.GetString(2)));
        return list;
    }

    // --- Apps (step 6c) ------------------------------------------------------------------

    /// <summary>Adds a day's memory and processor rows; a day saved in parts (service restarted) is combined.</summary>
    public void AddAppDays(IEnumerable<AppDay> rows)
    {
        using var tx = _connection.BeginTransaction();
        foreach (var r in rows)
            Execute("""
                INSERT INTO app_days(day, app, description, samples, memory_median, memory_peak, processor_seconds, sampled_seconds)
                VALUES ($day, $app, $d, $n, $m, $p, $c, $s)
                ON CONFLICT(day, app) DO UPDATE SET
                    description = COALESCE(excluded.description, description),
                    memory_median = (memory_median * samples + excluded.memory_median * excluded.samples) / MAX(1, samples + excluded.samples),
                    samples = samples + excluded.samples,
                    memory_peak = MAX(memory_peak, excluded.memory_peak),
                    processor_seconds = processor_seconds + excluded.processor_seconds,
                    sampled_seconds = sampled_seconds + excluded.sampled_seconds;
                """, ("$day", r.Day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)), ("$app", Privacy.Scrub(r.App)),
                ("$d", r.Description is null ? DBNull.Value : Privacy.Scrub(r.Description)), ("$n", r.Samples), ("$m", r.MemoryMedian), ("$p", r.MemoryPeak),
                ("$c", r.ProcessorSeconds), ("$s", r.SampledSeconds));
        tx.Commit();
    }

    public IReadOnlyList<AppDay> AppDaysSince(DateTime since)
    {
        var list = new List<AppDay>();
        if (ScalarOrNull("SELECT name FROM sqlite_master WHERE type='table' AND name='app_days';") is null) return list;
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT day, app, description, samples, memory_median, memory_peak, processor_seconds, sampled_seconds FROM app_days WHERE day >= $d;";
        cmd.Parameters.AddWithValue("$d", since.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new AppDay(DateTime.Parse(r.GetString(0), System.Globalization.CultureInfo.InvariantCulture), r.GetString(1),
                r.IsDBNull(2) ? null : r.GetString(2), (int)r.GetInt64(3), r.GetInt64(4), r.GetInt64(5), r.GetDouble(6), r.GetDouble(7)));
        return list;
    }

    /// <summary>Replaces every app's usual-vs-this-week figures with today's.</summary>
    public void SaveAppWeeks(IEnumerable<AppWeek> weeks)
    {
        using var tx = _connection.BeginTransaction();
        Execute("DELETE FROM app_weeks;");
        foreach (var w in weeks)
            Execute("""
                INSERT OR REPLACE INTO app_weeks(app, computed_at, usual_days, usual_written_per_day, usual_sent_per_day,
                    week_days, week_written_per_day, week_sent_per_day)
                VALUES ($app, $at, $ud, $uw, $us, $wd, $ww, $ws);
                """, ("$app", w.App), ("$at", Now()), ("$ud", w.UsualDays), ("$uw", w.UsualWrittenPerDay), ("$us", w.UsualSentPerDay),
                ("$wd", w.WeekDays), ("$ww", w.WeekWrittenPerDay), ("$ws", w.WeekSentPerDay));
        tx.Commit();
    }

    /// <summary>Every app's usual-vs-this-week figures and when they were worked out (null if never).</summary>
    public (DateTime? ComputedAt, IReadOnlyList<AppWeek> Weeks) AppWeeks()
    {
        var list = new List<AppWeek>();
        DateTime? at = null;
        if (ScalarOrNull("SELECT name FROM sqlite_master WHERE type='table' AND name='app_weeks';") is null) return (null, list);
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT app, computed_at, usual_days, usual_written_per_day, usual_sent_per_day, week_days, week_written_per_day, week_sent_per_day FROM app_weeks;";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            at ??= DateTime.Parse(r.GetString(1), System.Globalization.CultureInfo.InvariantCulture);
            list.Add(new AppWeek(r.GetString(0), (int)r.GetInt64(2), r.GetInt64(3), r.GetInt64(4), (int)r.GetInt64(5), r.GetInt64(6), r.GetInt64(7)));
        }
        return (at, list);
    }

    /// <summary>When the service last read Windows' history (so a restart doesn't repeat the ~46 MB copy).</summary>
    public DateTime? LastHistoryRead
    {
        get => DateTime.TryParse(ScalarOrNull("SELECT value FROM info WHERE key = 'last_history_read';"),
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var t) ? t : null;
        set => Execute("INSERT OR REPLACE INTO info(key, value) VALUES ('last_history_read', $v);", ("$v", Iso(value ?? DateTime.Now)));
    }

    // --- Games (step 6d) -------------------------------------------------------------------

    /// <summary>One time a game ran (RigDiff paused for it).</summary>
    public sealed record GameSession(DateTime Started, DateTime Ended, string Game, string? Reason, string? Driver, string? Bios);

    public void AddGameSession(GameSession g) => Execute("""
        INSERT OR IGNORE INTO game_sessions(started, ended, game, reason, driver, bios)
        VALUES ($s, $e, $g, $r, $d, $b);
        """, ("$s", Iso(g.Started)), ("$e", Iso(g.Ended)), ("$g", g.Game), ("$r", (object?)g.Reason ?? DBNull.Value),
        ("$d", (object?)g.Driver ?? DBNull.Value), ("$b", (object?)g.Bios ?? DBNull.Value));

    public IReadOnlyList<GameSession> GameSessionsSince(DateTime since)
    {
        var list = new List<GameSession>();
        if (ScalarOrNull("SELECT name FROM sqlite_master WHERE type='table' AND name='game_sessions';") is null) return list;
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT started, ended, game, reason, driver, bios FROM game_sessions WHERE started >= $t ORDER BY started DESC;";
        cmd.Parameters.AddWithValue("$t", Iso(since));
        using var r = cmd.ExecuteReader();
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        while (r.Read())
            list.Add(new GameSession(DateTime.Parse(r.GetString(0), inv), DateTime.Parse(r.GetString(1), inv), r.GetString(2),
                r.IsDBNull(3) ? null : r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5)));
        return list;
    }

    /// <summary>A game session's frame results (gaming score), with the session's driver and BIOS.</summary>
    public sealed record GameFrames(DateTime Started, string Game, FrameStats Stats, string? Driver, string? Bios);

    public void AddGameFrames(DateTime started, string game, FrameStats f) => Execute("""
        INSERT OR REPLACE INTO game_frames(started, game, frames, seconds, average_fps, low1_fps, low01_fps, typical_ms, stutters, timeline)
        VALUES ($s, $g, $n, $sec, $a, $l1, $l01, $t, $st, $tl);
        """, ("$s", Iso(started)), ("$g", game), ("$n", f.Frames), ("$sec", f.Seconds), ("$a", f.AverageFps), ("$l1", f.Low1Fps),
        ("$l01", f.Low01Fps), ("$t", f.TypicalFrameMs), ("$st", f.Stutters), ("$tl", PackTimeline(f.Timeline)));

    // 6 bytes a second: frames, slow frames, slowest frame in tenths of a millisecond (each at most 65,535).
    public static byte[] PackTimeline(IReadOnlyList<FrameSecond> t)
    {
        var bytes = new byte[t.Count * 6];
        static ushort U(double v) => (ushort)Math.Clamp(Math.Round(v), 0, ushort.MaxValue);
        for (int i = 0; i < t.Count; i++)
        {
            BitConverter.TryWriteBytes(bytes.AsSpan(i * 6), U(t[i].Frames));
            BitConverter.TryWriteBytes(bytes.AsSpan(i * 6 + 2), U(t[i].Slow));
            BitConverter.TryWriteBytes(bytes.AsSpan(i * 6 + 4), U(t[i].WorstMs * 10));
        }
        return bytes;
    }

    public static List<FrameSecond> UnpackTimeline(byte[] bytes)
    {
        var t = new List<FrameSecond>(bytes.Length / 6);
        for (int i = 0; i + 6 <= bytes.Length; i += 6)
            t.Add(new FrameSecond(BitConverter.ToUInt16(bytes, i), BitConverter.ToUInt16(bytes, i + 2), BitConverter.ToUInt16(bytes, i + 4) / 10.0));
        return t;
    }

    public IReadOnlyList<GameFrames> GameFramesSince(DateTime since)
    {
        var list = new List<GameFrames>();
        if (ScalarOrNull("SELECT name FROM sqlite_master WHERE type='table' AND name='game_frames';") is null) return list;
        // The app may open the database before the service has added the timeline column (version 10).
        string timeline = ScalarOrNull("SELECT name FROM pragma_table_info('game_frames') WHERE name = 'timeline';") is null ? "NULL" : "f.timeline";
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = $"""
            SELECT f.started, f.game, f.frames, f.seconds, f.average_fps, f.low1_fps, f.low01_fps, f.typical_ms, f.stutters, s.driver, s.bios, {timeline}
            FROM game_frames f LEFT JOIN game_sessions s ON s.started = f.started AND s.game = f.game
            WHERE f.started >= $t ORDER BY f.started DESC;
            """;
        cmd.Parameters.AddWithValue("$t", Iso(since));
        using var r = cmd.ExecuteReader();
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        while (r.Read())
            list.Add(new GameFrames(DateTime.Parse(r.GetString(0), inv), r.GetString(1),
                new FrameStats(r.GetInt64(2), r.GetDouble(3), r.GetDouble(4), r.GetDouble(5), r.GetDouble(6), r.GetDouble(7), r.GetInt64(8))
                { Timeline = r.IsDBNull(11) ? [] : UnpackTimeline((byte[])r.GetValue(11)) },
                r.IsDBNull(9) ? null : r.GetString(9), r.IsDBNull(10) ? null : r.GetString(10)));
        return list;
    }

    public long CountGameSessions() => Scalar<long>("SELECT COUNT(*) FROM game_sessions;");

    /// <summary>One app's before/after for an update, as stored.</summary>
    public sealed record StoredImpact(DateTime ComputedAt, double HoursAfter, bool Related, AppBeforeAfter App);

    /// <summary>Replaces an update's before/after with a newer one (worked out from more hours of records).</summary>
    public void SaveImpact(long updateId, UpdateImpactResult impact)
    {
        using var tx = _connection.BeginTransaction();
        Execute("DELETE FROM update_impact WHERE update_id = $id;", ("$id", updateId));
        foreach (var (row, related) in impact.Related.Select(r => (r, true)).Concat(impact.BiggestChanges.Select(r => (r, false))))
            Execute("""
                INSERT INTO update_impact(update_id, computed_at, hours_after, app, related, before_per_hour, before_hours,
                    after_per_hour, after_hours, sent_before_per_hour, sent_after_per_hour)
                VALUES ($id, $at, $hours, $app, $rel, $b, $bh, $a, $ah, $sb, $sa);
                """, ("$id", updateId), ("$at", Now()), ("$hours", impact.HoursOfDataAfter), ("$app", row.App),
                ("$rel", related ? 1 : 0), ("$b", row.BeforePerHour), ("$bh", row.BeforeHours), ("$a", row.AfterPerHour),
                ("$ah", row.AfterHours), ("$sb", row.SentBeforePerHour), ("$sa", row.SentAfterPerHour));
        tx.Commit();
    }

    /// <summary>An update's before/after per app; empty if not worked out yet.</summary>
    public IReadOnlyList<StoredImpact> ImpactFor(long updateId)
    {
        var list = new List<StoredImpact>();
        if (ScalarOrNull("SELECT name FROM sqlite_master WHERE type='table' AND name='update_impact';") is null) return list;
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            SELECT computed_at, hours_after, related, app, before_per_hour, before_hours, after_per_hour, after_hours,
                   sent_before_per_hour, sent_after_per_hour
            FROM update_impact WHERE update_id = $id ORDER BY related DESC, after_per_hour DESC;
            """;
        cmd.Parameters.AddWithValue("$id", updateId);
        using var r = cmd.ExecuteReader();
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        while (r.Read())
            list.Add(new StoredImpact(DateTime.Parse(r.GetString(0), inv), r.GetDouble(1), r.GetInt64(2) != 0,
                new AppBeforeAfter(r.GetString(3), r.GetDouble(4), (int)r.GetInt64(5), r.GetDouble(6), (int)r.GetInt64(7),
                    r.GetDouble(8), r.GetDouble(9))));
        return list;
    }

    /// <summary>
    /// Keeps the database small (and drive writes low): RigDiff's own-usage records 90 days; daily snapshots
    /// 60 days; snapshots taken around updates and findings 1 year. Updates are kept (a few KB).
    /// </summary>
    public TidyResult Tidy()
    {
        string Days(int d) => Iso(DateTime.Now.AddDays(-d));
        int usage = Execute("DELETE FROM own_usage WHERE at < $t;", ("$t", Days(90)));
        int snaps = Execute("DELETE FROM snapshots WHERE reason = 'daily' AND taken_at < $t;", ("$t", Days(60)))
                  + Execute("DELETE FROM snapshots WHERE taken_at < $t;", ("$t", Days(365)));
        int found = Execute("DELETE FROM findings WHERE at < $t;", ("$t", Days(365)));
        Execute("DELETE FROM power_days WHERE day < $t;", ("$t", DateTime.Now.Date.AddDays(-400).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)));
        Execute("DELETE FROM wake_ups WHERE slept_at < $t;", ("$t", Days(400)));
        Execute("DELETE FROM app_days WHERE day < $t;", ("$t", DateTime.Now.Date.AddDays(-60).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)));
        return new TidyResult(usage, snaps, found);
    }

    // --- Updates -----------------------------------------------------------------

    /// <summary>Stores updates not seen before; returns the ones that are new to RigDiff.</summary>
    public IReadOnlyList<UpdateEvent> AddUpdates(IEnumerable<UpdateEvent> updates)
    {
        var added = new List<UpdateEvent>();
        using var tx = _connection.BeginTransaction();
        foreach (var u in updates)
        {
            // Store apps by package (never changes); others by name.
            string key = $"{u.Kind}|{u.Package ?? u.Name}|{u.ToVersion}|{u.When:yyyy-MM-ddTHH:mm}";
            int rows = Execute("""
                INSERT OR IGNORE INTO updates(key, seen_at, happened_at, has_time, kind, name, from_version, to_version, succeeded, package)
                VALUES ($key, $seen, $at, $hasTime, $kind, $name, $from, $to, $ok, $package);
                """, ("$key", key), ("$seen", Now()), ("$at", Iso(u.When)), ("$hasTime", u.HasTime ? 1 : 0),
                ("$kind", u.Kind.ToString()), ("$name", u.Name), ("$from", u.FromVersion), ("$to", u.ToVersion),
                ("$ok", u.Succeeded ? 1 : 0), ("$package", u.Package));
            if (rows > 0) added.Add(u);
        }
        tx.Commit();
        return added;
    }

    public long CountUpdates() => Scalar<long>("SELECT COUNT(*) FROM updates;");

    /// <summary>An update as stored, with when RigDiff first saw it (its findings follow from then on).</summary>
    public sealed record StoredUpdate(long Id, DateTime SeenAt, UpdateEvent Update);

    /// <summary>Updates that happened since a time, newest first.</summary>
    public IReadOnlyList<StoredUpdate> UpdatesSince(DateTime since)
    {
        var list = new List<StoredUpdate>();
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, seen_at, happened_at, has_time, kind, name, from_version, to_version, succeeded, package
            FROM updates WHERE happened_at >= $since ORDER BY happened_at DESC;
            """;
        cmd.Parameters.AddWithValue("$since", Iso(since));
        using var r = cmd.ExecuteReader();
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        while (r.Read())
        {
            if (!Enum.TryParse<UpdateKind>(r.GetString(4), out var kind)) continue;
            var u = new UpdateEvent(DateTime.Parse(r.GetString(2), inv), r.GetInt64(3) != 0, kind, r.GetString(5),
                r.IsDBNull(6) ? null : r.GetString(6), r.IsDBNull(7) ? null : r.GetString(7), r.GetInt64(8) != 0,
                Package: r.IsDBNull(9) ? null : r.GetString(9));
            list.Add(new StoredUpdate(r.GetInt64(0), DateTime.Parse(r.GetString(1), inv), u));
        }
        return list;
    }

    /// <summary>Findings recorded between two times, oldest first.</summary>
    public IReadOnlyList<StoredFinding> FindingsBetween(DateTime from, DateTime to)
    {
        var list = new List<StoredFinding>();
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT id, at, level, area, sentence, seen FROM findings WHERE at >= $from AND at < $to ORDER BY at;";
        cmd.Parameters.AddWithValue("$from", Iso(from));
        cmd.Parameters.AddWithValue("$to", Iso(to));
        using var r = cmd.ExecuteReader();
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        while (r.Read())
            list.Add(new StoredFinding(r.GetInt64(0), DateTime.Parse(r.GetString(1), inv), r.GetString(2), r.GetString(3), r.GetString(4), r.GetInt64(5) != 0));
        return list;
    }

    // --- Snapshots -----------------------------------------------------------------

    public long AddSnapshot(Snapshot snapshot, string reason)
    {
        Execute("INSERT INTO snapshots(taken_at, reason, as_admin, data) VALUES ($at, $reason, $admin, $data);",
            ("$at", Iso(snapshot.Taken)), ("$reason", reason), ("$admin", snapshot.TakenAsAdmin is bool a ? (a ? 1 : 0) : null),
            ("$data", Pack(snapshot)));
        return Scalar<long>("SELECT last_insert_rowid();");
    }

    /// <summary>The newest snapshot taken before the given time (e.g. the "before" for an update).</summary>
    public Snapshot? LatestSnapshot(DateTime? before = null)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT data FROM snapshots WHERE taken_at < $before ORDER BY taken_at DESC LIMIT 1;";
        cmd.Parameters.AddWithValue("$before", Iso(before ?? DateTime.MaxValue.AddDays(-1)));
        if (cmd.ExecuteScalar() is not byte[] data) return null;
        using var gzip = new GZipStream(new MemoryStream(data), CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Snapshot>(gzip);
    }

    /// <summary>The oldest snapshot taken since the given time (what the PC was like at the start of that period).</summary>
    public Snapshot? FirstSnapshot(DateTime since)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT data FROM snapshots WHERE taken_at >= $since ORDER BY taken_at LIMIT 1;";
        cmd.Parameters.AddWithValue("$since", Iso(since));
        if (cmd.ExecuteScalar() is not byte[] data) return null;
        using var gzip = new GZipStream(new MemoryStream(data), CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Snapshot>(gzip);
    }

    public long CountSnapshots() => Scalar<long>("SELECT COUNT(*) FROM snapshots;");

    /// <summary>When the newest snapshot was taken; null if there's none.</summary>
    public DateTime? LatestSnapshotTime()
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT MAX(taken_at) FROM snapshots;";
        return cmd.ExecuteScalar() is string t ? DateTime.Parse(t, System.Globalization.CultureInfo.InvariantCulture) : null;
    }

    // --- Findings -----------------------------------------------------------------

    public long AddFinding(string level, string area, string sentence)
    {
        Execute("INSERT INTO findings(at, level, area, sentence) VALUES ($at, $level, $area, $sentence);",
            ("$at", Now()), ("$level", level), ("$area", area), ("$sentence", sentence));
        return Scalar<long>("SELECT last_insert_rowid();");
    }

    public IReadOnlyList<StoredFinding> Findings(bool onlyUnseen = false, int limit = 50)
    {
        var list = new List<StoredFinding>();
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = $"SELECT id, at, level, area, sentence, seen FROM findings {(onlyUnseen ? "WHERE seen = 0" : "")} ORDER BY at DESC LIMIT $limit;";
        cmd.Parameters.AddWithValue("$limit", limit);
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new StoredFinding(r.GetInt64(0), DateTime.Parse(r.GetString(1)), r.GetString(2), r.GetString(3), r.GetString(4), r.GetInt64(5) != 0));
        return list;
    }

    public void MarkSeen(long findingId) => Execute("UPDATE findings SET seen = 1 WHERE id = $id;", ("$id", findingId));

    // --- RigDiff's own usage ------------------------------------------------------

    public void AddOwnUsage(double processorPercent, double memoryMB, string state, long bytesWritten = 0) =>
        Execute("INSERT INTO own_usage(at, processor_percent, memory_mb, state, bytes_written) VALUES ($at, $cpu, $mem, $state, $bytes);",
            ("$at", Now()), ("$cpu", processorPercent), ("$mem", memoryMB), ("$state", state), ("$bytes", bytesWritten));

    /// <summary>RigDiff's own usage since a time: average and highest processor, highest memory, drive writes.</summary>
    public (double AvgProcessorPercent, double MaxProcessorPercent, double MaxMemoryMB, long BytesWritten, DateTime? From, long Rows)
        OwnUsageSince(DateTime since)
    {
        // A database from before version 3 (e.g. opened read-only while an older service runs) has no drive-writes column.
        bool hasBytes = ScalarOrNull("SELECT name FROM pragma_table_info('own_usage') WHERE name = 'bytes_written';") is not null;
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = $"""
            SELECT IFNULL(AVG(processor_percent),0), IFNULL(MAX(processor_percent),0), IFNULL(MAX(memory_mb),0),
                   {(hasBytes ? "IFNULL(SUM(bytes_written),0)" : "-1")}, MIN(at), COUNT(*)
            FROM own_usage WHERE at >= $since;
            """;
        cmd.Parameters.AddWithValue("$since", Iso(since));
        using var r = cmd.ExecuteReader();
        r.Read();
        return (r.GetDouble(0), r.GetDouble(1), r.GetDouble(2), r.GetInt64(3),
            r.IsDBNull(4) ? null : DateTime.Parse(r.GetString(4), System.Globalization.CultureInfo.InvariantCulture), r.GetInt64(5));
    }

    public (double MaxProcessorPercent, double MaxMemoryMB, long Rows) OwnUsageSummary()
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT IFNULL(MAX(processor_percent),0), IFNULL(MAX(memory_mb),0), COUNT(*) FROM own_usage;";
        using var r = cmd.ExecuteReader();
        r.Read();
        return (r.GetDouble(0), r.GetDouble(1), r.GetInt64(2));
    }

    public long FileSizeBytes()
    {
        long size = 0;
        foreach (string f in new[] { FilePath, FilePath + "-wal", FilePath + "-shm" })
            if (File.Exists(f)) size += new FileInfo(f).Length;
        return size;
    }

    // --- Helpers ------------------------------------------------------------------

    private static string Now() => Iso(DateTime.Now);
    private static string Iso(DateTime t) => t.ToString("yyyy-MM-ddTHH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

    private int Execute(string sql, params (string Name, object? Value)[] args)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd.ExecuteNonQuery();
    }

    private string? ScalarOrNull(string sql)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar() as string;
    }

    private T Scalar<T>(string sql)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = sql;
        return (T)Convert.ChangeType(cmd.ExecuteScalar()!, typeof(T));
    }
}
