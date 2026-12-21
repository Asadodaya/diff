using System.Globalization;
using RigDiff.Core;

namespace RigDiff.App;

/// <summary>
/// The Gaming screen (step 6d), with what Diff can honestly know today:
/// - your hardware: is anything held back (measured limits), BIOS and memory, and what changed over time;
/// - your games: when they ran and on which graphics driver and BIOS.
/// Frame rate, smoothness and input lag per game need measuring during play (the gaming score, step 9);
/// until then Diff measures nothing while a game runs (founder's rule) and says so.
/// </summary>
internal static class GamingData
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static object Build(Database db)
    {
        var snap = db.LatestSnapshot();
        var sessions = db.GameSessionsSince(DateTime.Now.AddDays(-30));
        var recognized = GameDetector.RecognizedGames();
        var choices = GamingChoices.Load();
        string? acRunning = GamingChoices.AlwaysOnRunning();
        var frames = db.GameFramesSince(DateTime.Now.AddDays(-90))
            .GroupBy(f => (f.Started, f.Game.ToLowerInvariant())).ToDictionary(g => g.Key, g => g.First());
        // What changed for the hardware: BIOS and graphics driver updates, plus limits an update lowered or raised.
        var since = DateTime.Now.AddDays(-90);
        var changes = db.UpdatesSince(since).Select(s => s.Update)
            .Where(u => u.Succeeded && (u.Kind == UpdateKind.Firmware
                        || (u.Kind == UpdateKind.Driver && u.Name.Contains("NVIDIA GeForce", StringComparison.OrdinalIgnoreCase))))
            .Select(u => (At: u.When, Sentence: u.Kind == UpdateKind.Firmware ? UpdateText.Describe(u) : $"Graphics driver: {UpdateText.Describe(u)}", Level: "none"))
            .Concat(db.FindingsBetween(since, DateTime.Now).Where(f => f.Area is "Hardware limits" or "BIOS")
                .Select(f => (At: f.At, Sentence: f.Sentence, Level: f.Level == "Info" ? "none" : "watch")))
            .OrderByDescending(c => c.At)
            .Select(c => new { when = c.At.ToString("d MMM yyyy", Inv), sentence = c.Sentence, level = c.Level })
            .ToList();

        var games = sessions
            .Where(s => recognized.Contains(s.Game) || s.Reason?.Contains("full screen") == true)
            .GroupBy(s => s.Game, StringComparer.OrdinalIgnoreCase)
            .Select(g => Game(g.Key, g.OrderByDescending(s => s.Started).ToList(), frames,
                Score(g.Key, choices, GamingChoices.HasOwnAntiCheat(g.Key), acRunning)))
            .OrderByDescending(g => g.Last)
            .Select(g => g.Json)
            .ToList();

        var others = sessions
            .Where(s => !recognized.Contains(s.Game) && s.Reason?.Contains("full screen") != true)
            .GroupBy(s => s.Game, StringComparer.OrdinalIgnoreCase)
            .Select(g => $"{g.Key} ({g.Count()} time{(g.Count() == 1 ? "" : "s")}, {Hours(g.Sum(s => (s.Ended - s.Started).TotalHours))}; {Reason(g.First().Reason)})")
            .ToList();

        return new
        {
            hardware = Hardware(snap, changes),
            games,
            others = others.Count == 0 ? null
                : "Diff also paused for apps that aren't games, because they used a lot of the graphics card: " + string.Join("; ", others) + ".",
            note = "Frame rate, 1% lows and stutters per game come from Diff's gaming score: only for games without anti-cheat that you said yes to " +
                   "(on the game's page), counted from outside the game with Windows' own frame records. For other games Diff measures nothing while you " +
                   "play: it records only when each game ran, and on which driver and BIOS.",
        };
    }

    private static string Reason(string? reason) => reason is null ? "used the graphics card" : reason.Replace("is using", "used");

    /// <summary>The game's gaming-score switch: measured or not. A game with anti-cheat has no switch (founder, Dec 22, 2026).</summary>
    private static object Score(string exe, GamingChoices choices, bool ownAntiCheat, string? acRunning)
    {
        if (ownAntiCheat)
            return new
            {
                measured = false, blocked = true, state = "Never measured",
                antiCheat = (string?)"Diff doesn't measure games with anti-cheat, or games it can't check for it. While this game runs, Diff measures nothing.",
            };
        string choice = choices.Games.GetValueOrDefault(exe) ?? "";
        bool measured = choice is GamingChoices.On or GamingChoices.OnWithAntiCheat;
        return new
        {
            measured, blocked = false,
            state = measured ? "Measured while you play" : choice == GamingChoices.Off ? "Not measured (you said no)" : "Not measured (you haven't been asked yet)",
            antiCheat = acRunning is not null ? $"Another game's anti-cheat ({acRunning}) runs on this PC, so measuring this game needs a separate yes after a warning." : null,
        };
    }

    private static (DateTime Last, object Json) Game(string exe, List<Database.GameSession> list,
        Dictionary<(DateTime, string), Database.GameFrames> frames, object score)
    {
        Database.GameFrames? F(Database.GameSession s) => frames.GetValueOrDefault((s.Started, s.Game.ToLowerInvariant()));
        var measured = list.Select(F).OfType<Database.GameFrames>().ToList();
        string name = Pretty(exe);
        var week = list.Where(s => s.Started >= DateTime.Now.AddDays(-7)).ToList();
        double weekHours = week.Sum(s => (s.Ended - s.Started).TotalHours);
        string least = week.Any(s => s.Ended - s.Started < TimeSpan.FromMinutes(1)) ? "at least " : ""; // some ends weren't seen
        var drivers = list.Where(s => s.Driver is not null).GroupBy(s => s.Driver!).ToList();
        var bioses = list.Where(s => s.Bios is not null).GroupBy(s => s.Bios!).ToList();
        string on = drivers.Count switch
        {
            0 => "",
            1 => $" All on graphics driver {drivers[0].Key}" + (bioses.Count == 1 ? $" and BIOS {bioses[0].Key}." : "."),
            _ => " On " + string.Join(", ", drivers.Select(d => $"driver {d.Key} ({d.Count()} time{(d.Count() == 1 ? "" : "s")})")) + ".",
        };
        if (drivers.Count <= 1 && bioses.Count > 1)
            on += " Across BIOS " + string.Join(", ", bioses.Select(b => $"{b.Key} ({b.Count()})")) + ".";
        string verdict = week.Count > 0
            ? $"You played {name} {Times(week.Count)} in the last 7 days, {least}{Hours(weekHours)} in all.{on}"
            : $"You last played {name} on {list[0].Started.ToString("d MMM", Inv)}.{on}";
        return (list[0].Started, new
        {
            name,
            exe,
            played = week.Count > 0 ? $"{least}{Hours(weekHours)} this week" : $"Last played {list[0].Started.ToString("d MMM", Inv)}",
            verdict,
            sessions = list.Take(15).Select(s => new
            {
                at = s.Started.ToString("s", Inv),
                when = s.Started.ToString("d MMM, HH:mm", Inv),
                // Under a minute: Diff's service was stopped while the game ran, so its end wasn't seen.
                known = s.Ended - s.Started >= TimeSpan.FromMinutes(1),
                length = s.Ended - s.Started >= TimeSpan.FromMinutes(1) ? Hours((s.Ended - s.Started).TotalHours) : "Length not recorded",
                driver = s.Driver ?? "not known",
                bios = s.Bios ?? "not known",
                fps = F(s) is { } f ? $"{f.Stats.AverageFps:0}" : null,
                low1 = F(s) is { } f1 ? $"{f1.Stats.Low1Fps:0}" : null,
                stutters = F(s) is { } f2 ? $"{f2.Stats.StuttersPerMinute:0.#}" : null,
                timeline = F(s) is { } f3 ? Timeline(s.Started, f3.Stats) : null,
            }).ToList(),
            byDriver = measured.Count == 0 ? null : ByDriver(name, measured),
            score,
        });
    }

    /// <summary>
    /// A measured session moment by moment (founder, Dec 22, 2026): at most about 90 bars, each a fixed stretch of the
    /// session, with its slow frames, slowest frame and frame rate. Only what was counted; no guess at why.
    /// </summary>
    private static object? Timeline(DateTime started, FrameStats f)
    {
        var t = f.Timeline;
        if (t.Count < 10) return null;
        int step = new[] { 5, 10, 15, 30, 60, 120, 300, 600 }.FirstOrDefault(n => (t.Count + n - 1) / n <= 90, 600);
        static string Span(int seconds) => seconds < 60 ? $"{seconds} seconds" : seconds < 120 ? "1 minute" : $"{seconds / 60} minutes";
        var bars = new List<object>();
        int most = 0, mostAt = 0;
        for (int at = 0; at < t.Count; at += step)
        {
            var part = t.Skip(at).Take(step).ToList();
            int frames = part.Sum(p => p.Frames), slow = part.Sum(p => p.Slow);
            double worst = part.Max(p => p.WorstMs);
            if (slow > most) (most, mostAt) = (slow, at);
            bars.Add(new
            {
                from = started.AddSeconds(at).ToString("HH:mm:ss", Inv),
                slow,
                worst = Math.Round(worst, 1),
                fps = Math.Round(frames / (double)part.Count),
            });
        }
        long total = t.Sum(p => (long)p.Slow);
        string sentence = total == 0
            ? $"No slow frames in this session ({Span(t.Count)} measured)."
            : $"{total:N0} slow frame{(total == 1 ? "" : "s")} in {Span(t.Count)}. The most, {most:N0}, came in the {Span(step)} from {started.AddSeconds(mostAt).ToString("HH:mm", Inv)}.";
        return new { step = Span(step), slowOver = $"{2.5 * f.TypicalFrameMs:0.#} ms", sentence, bars };
    }

    /// <summary>
    /// The gaming score per graphics driver: averages of the measured sessions. Matches, maps and settings differ, so a
    /// single session says little; a driver is compared with the one before only with at least 3 sessions on each.
    /// </summary>
    private static object ByDriver(string name, List<Database.GameFrames> measured)
    {
        var rows = measured.GroupBy(m => m.Driver ?? "not known")
            .Select(g => (Driver: g.Key, Count: g.Count(), Newest: g.Max(m => m.Started),
                Fps: g.Average(m => m.Stats.AverageFps), Low1: g.Average(m => m.Stats.Low1Fps), Stutters: g.Average(m => m.Stats.StuttersPerMinute)))
            .OrderByDescending(r => r.Newest).ToList();
        string sentence;
        if (rows.Count >= 2 && rows[0].Count >= 3 && rows[1].Count >= 3)
        {
            var (now, before) = (rows[0], rows[1]);
            double change = (now.Low1 - before.Low1) / before.Low1 * 100;
            sentence = Math.Abs(change) < 5
                ? $"{name}'s 1% lows are about the same on driver {now.Driver} as on {before.Driver} ({now.Count} and {before.Count} sessions)."
                : $"{name}'s 1% lows are {Math.Abs(change):0}% {(change < 0 ? "lower (worse)" : "higher (better)")} on driver {now.Driver} than on {before.Driver} " +
                  $"({now.Low1:0} vs {before.Low1:0} FPS, averages of {now.Count} and {before.Count} sessions).";
        }
        else sentence = $"Diff compares drivers once there are at least 3 measured sessions on each ({measured.Count} so far).";
        return new
        {
            sentence,
            rows = rows.Select(r => new { driver = r.Driver, sessions = r.Count, fps = $"{r.Fps:0}", low1 = $"{r.Low1:0}", stutters = $"{r.Stutters:0.#}" }),
        };
    }

    private static object Hardware(Snapshot? snap, object changes)
    {
        var rows = new List<object>();
        string verdict = "Diff hasn't read your hardware's limits yet.";
        string level = "none";
        var gpu = snap?.GpuLimits?.FirstOrDefault();
        if (gpu is not null)
        {
            bool lowered = gpu.PowerShareOfDefault is < 0.99;
            level = lowered ? "watch" : "ok";
            verdict = HeldBack.Headline(gpu) is string h
                ? h + (lowered ? " That's below its default." : gpu.PowerShareOfDefault is double d && d <= 1.01 ? " That's its default, set by NVIDIA or the card maker." : "")
                : $"Your {gpu.Name}'s limits couldn't be read.";
            if (gpu.PowerLimitW is double p && gpu.MaxPowerLimitW is double max)
                rows.Add(Row("Graphics card power", $"{p:0} W of {max:0} W it allows ({p / max * 100:0}%)",
                    gpu.DefaultPowerLimitW is double dd ? (lowered ? $"Below its default of {dd:0} W" : $"Default: {dd:0} W") : "", lowered ? "watch" : "none"));
            if (gpu.MaxGraphicsClockMHz is int gc)
                rows.Add(Row("Graphics card speed", $"up to {gc:N0} MHz", gpu.MaxMemoryClockMHz is int mc ? $"Memory up to {mc:N0} MHz" : "", "none"));
            if (gpu.PcieGen is int gen)
            {
                bool slower = gpu.PcieGenCard is int cg && cg > gen;
                rows.Add(Row("Connection to the board", $"PCIe {gen}.0{(gpu.PcieWidth is int w ? $" x{w}" : "")}",
                    slower ? $"The card supports PCIe {gpu.PcieGenCard}.0; the board holds it to {gen}.0" : "The card's full speed", slower ? "watch" : "none"));
            }
            if (gpu.DriverVersion is string dv) rows.Add(Row("Graphics driver", dv, "", "none"));
        }
        var fw = snap?.Firmware;
        if (fw is not null)
        {
            if (fw.MemoryMTs is int m && fw.MemoryRatedMTs is int r)
            {
                bool slow = m < r * 0.97;
                if (slow) level = "watch";
                rows.Add(Row("Memory speed", $"{m:N0} MT/s of {r:N0} rated", slow ? "Running below its rated speed (XMP/EXPO may be off)" : "Its rated speed", slow ? "watch" : "none"));
            }
            if (fw.BiosVersion is string bv)
                rows.Add(Row("BIOS", bv + (fw.BiosDate is string bd ? $" ({bd})" : ""), fw.Board ?? "", "none"));
            if (fw.SecureBootOn is bool sb) rows.Add(Row("Secure Boot", sb ? "On" : "Off", sb ? "" : "Some games' anti-cheat needs it on", sb ? "none" : "watch"));
            if (fw.VirtualizationOn is bool v) rows.Add(Row("Processor virtualization", v ? "On" : "Off", "Only virtual machines need it", "none"));
        }
        return new
        {
            name = "Your hardware",
            played = level == "watch" ? "Something is held back" : "Nothing held back",
            verdict,
            level,
            asOf = snap is null ? "" : $"As of {snap.Taken.ToString("d MMM 'at' HH:mm", Inv)} (Diff's newest snapshot).",
            rows,
            changes,
        };
    }

    private static object Row(string name, string value, string note, string level) => new { name, value, note, level };

    internal static string Pretty(string exe)
    {
        string n = exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe[..^4] : exe;
        foreach (string tail in new[] { "-Win64-Shipping", "_Enhanced", "-Win64" })
            if (n.EndsWith(tail, StringComparison.OrdinalIgnoreCase)) n = n[..^tail.Length];
        return n;
    }

    private static string Times(int n) => n == 1 ? "once" : n == 2 ? "twice" : $"{n} times";

    private static string Hours(double h) => h < 1 ? $"{Math.Max(1, h * 60):0} min" : $"{h:0.#} hours";
}
