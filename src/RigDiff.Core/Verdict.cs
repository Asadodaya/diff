namespace RigDiff.Core;

public enum VerdictLevel { NothingAlarming, WorthWatching, ProblemFound }

/// <summary>One plain sentence about something the scan found, and how serious it is.</summary>
public sealed record Finding(VerdictLevel Level, string Sentence);

/// <summary>The overall answer of a quick scan.</summary>
/// <param name="Notes">Extra context that doesn't change the verdict (e.g. "you were using your PC").</param>
public sealed record ScanVerdict(VerdictLevel Level, IReadOnlyList<Finding> Findings, IReadOnlyList<string> Notes)
{
    public string Title => Level switch
    {
        VerdictLevel.ProblemFound => "Problem found",
        VerdictLevel.WorthWatching => "Worth watching",
        _ => "Nothing alarming",
    };
}

/// <summary>
/// Turns the scan's measurements into "Problem found" / "Worth watching" / "Nothing alarming".
///
/// Rules approved by the founder on 1 Dec 2026 (first version; to tune with real data).
/// They use fixed limits because RigDiff doesn't yet know each app's usual behaviour
/// (that comes with Windows' history, roadmap step 3).
/// </summary>
public static class Verdict
{
    // Problem found
    public const double ProblemWritesPerHour = 1 * Format.GB;      // an app writes more than 1 GB an hour (docs/concept.md red flag)
    // Worth watching
    public const double WatchWritesPerHour = 100 * Format.MB;      // an app writes 100 MB to 1 GB an hour (ssd-check.ps1)
    public const double WatchNvidiaLogRewritesPerMinute = 1;       // NVIDIA's log files rewritten more than once a minute
    public const int WatchSsdLifeUsedPercent = 80;                 // SSD has used 80% or more of its life
    // Note only (doesn't change the verdict)
    public const double BusyProcessorPercent = 10;                 // all apps together above 10%: "less precise" note

    /// <summary>The one app with a known healthy level: NVIDIA drivers before the 621.14/621.24 bug wrote about 0.02 GB an hour.</summary>
    public const string NvidiaContainer = "NVDisplay.Container.exe";
    public const double NvidiaHealthyWritesPerHour = 0.02 * Format.GB;

    // Compared with the app's own usual (docs/concept.md: red at 10x baseline). Only when the app has enough
    // history to know its usual, and only above the "worth watching" amount, so tiny apps aren't flagged.
    public const double ProblemTimesUsual = 10;
    public const int MinHoursForUsual = 5;
    public const int MinDaysForUsual = 3;   // an app seen on fewer days (installers, one-off tools) has no meaningful "usual"

    /// <param name="baseline">Each app's usual from Windows' history; null if not available (fixed limits only).</param>
    public static ScanVerdict Decide(MeasurementResult measured, DriveHealthResult? health, string? ownProcessName = "rigdiff.exe",
        Baseline? baseline = null, IReadOnlyList<GpuLimits>? gpuLimits = null, FirmwareInfo? firmware = null)
    {
        var findings = new List<Finding>();
        var notes = new List<string>();

        // 0b. Memory running below its rated speed (draft rule, Dec 7, 2026; e.g. XMP/EXPO off after a BIOS update).
        if (firmware?.MemoryShareOfRated is < 0.97 && firmware.MemoryMTs is int mNow && firmware.MemoryRatedMTs is int mRated)
            findings.Add(new Finding(VerdictLevel.WorthWatching,
                $"Your memory runs at {mNow} MT/s, {mNow * 100 / mRated}% of its rated {mRated} MT/s. " +
                "A BIOS update or reset often switches the memory profile (XMP/EXPO) off."));

        // 0. Hardware held back: a graphics card's power limit below its own default (draft rule, Dec 2, 2026).
        foreach (var g in gpuLimits ?? [])
            if (g.PowerShareOfDefault is < 0.99 && g.PowerLimitW is double p && g.DefaultPowerLimitW is double d)
                findings.Add(new Finding(VerdictLevel.WorthWatching,
                    $"Your {g.Name}'s power limit is below its default: {p:0} W instead of {d:0} W ({p / d * 100:0}% of the default)."));

        // 1. Drive writes per app.
        foreach (var app in measured.Apps
                     .Where(a => !a.Name.Equals(ownProcessName, StringComparison.OrdinalIgnoreCase))
                     .OrderByDescending(a => a.BytesWrittenPerHour))
        {
            VerdictLevel level;
            if (app.BytesWrittenPerHour > ProblemWritesPerHour) level = VerdictLevel.ProblemFound;
            else if (app.BytesWrittenPerHour >= WatchWritesPerHour) level = VerdictLevel.WorthWatching;
            else break; // the rest write even less

            // Compare with this app's own usual hour, if Windows' history knows it.
            string usualText = "";
            if (baseline?.For(app.Name) is { HoursSeen: >= MinHoursForUsual, DaysSeen: >= MinDaysForUsual, HourWritten: > 0 } usual)
            {
                double times = app.BytesWrittenPerHour / usual.HourWritten;
                usualText = times >= 2
                    ? $" Usually about {Format.Size(usual.HourWritten)} an hour on this PC, so {times:0}x more now."
                    : $" Usually about {Format.Size(usual.HourWritten)} an hour on this PC (up to {Format.Size(usual.HourWrittenHigh)} in a busy hour).";
                if (times >= ProblemTimesUsual) level = VerdictLevel.ProblemFound;
            }
            else if (baseline is not null)
            {
                usualText = " Windows' history has too little about this app to say what's usual.";
            }

            bool isNvidia = app.Name.Equals(NvidiaContainer, StringComparison.OrdinalIgnoreCase);
            string who = isNvidia ? $"NVIDIA Display Container ({app.Name})" : app.Name;
            string sentence = $"{who} writes about {Format.Size(app.BytesWrittenPerHour)} an hour to your drives.{usualText}";
            if (isNvidia) sentence += $" Healthy drivers: about {NvidiaHealthyWritesPerHour / Format.GB:0.00} GB.";
            findings.Add(new Finding(level, sentence));
        }

        // 2. Drive health as Windows reports it.
        foreach (var drive in health?.Drives ?? [])
        {
            if (drive.Status is "Warning" or "Unhealthy")
                findings.Add(new Finding(VerdictLevel.ProblemFound,
                    $"Windows says your {drive.Kind} \"{drive.Name}\" is {drive.Status.ToLowerInvariant()}."));
            if (drive.Kind == "SSD" && drive.LifeUsedPercent is int used && used >= WatchSsdLifeUsedPercent)
                findings.Add(new Finding(VerdictLevel.WorthWatching,
                    $"Your SSD \"{drive.Name}\" has used {used}% of its life."));
        }

        // 3. Memory still growing.
        foreach (var app in measured.Apps.Where(a => a.StillGrowing).OrderByDescending(a => a.MemoryAtEnd - a.MemoryAtStart))
            findings.Add(new Finding(VerdictLevel.WorthWatching,
                $"{app.Name}'s memory grew from {Format.Size(app.MemoryAtStart)} to {Format.Size(app.MemoryAtEnd)} " +
                $"during the scan and was still growing at the end."));

        // 4. NVIDIA log file rewritten often.
        double minutes = Math.Max(measured.Duration.TotalMinutes, 1e-9);
        if (measured.NvidiaLogRewrites is int rewrites && rewrites / minutes > WatchNvidiaLogRewritesPerMinute)
            findings.Add(new Finding(VerdictLevel.WorthWatching,
                $@"NVIDIA's log files (nvtopps\nct) were rewritten {rewrites} times in {measured.Duration.TotalMinutes:0.#} minutes " +
                $"(about {rewrites / minutes:0.#} times a minute)."));

        // Notes that don't change the verdict.
        double allProcessor = measured.Apps
            .Where(a => !a.Name.Equals(ownProcessName, StringComparison.OrdinalIgnoreCase))
            .Sum(a => a.ProcessorPercent);
        if (allProcessor > BusyProcessorPercent)
            notes.Add($"You were using your PC during the scan (apps used {allProcessor:0}% of the processor on average), " +
                      "so these numbers are less precise. For the clearest result, scan while the PC is idle.");
        if (measured.Duration.TotalMinutes < 5)
            notes.Add($"This scan lasted {measured.Duration.TotalMinutes:0.#} minutes. Numbers per hour from short scans " +
                      "can be far off; 10 minutes gives a better estimate.");
        if (health is { CountersAvailable: false })
            notes.Add("SSD life used and temperature weren't checked (run as administrator to include them).");

        var overall = findings.Count == 0 ? VerdictLevel.NothingAlarming : findings.Max(f => f.Level);
        if (overall == VerdictLevel.NothingAlarming)
            findings.Add(new Finding(VerdictLevel.NothingAlarming,
                $"No app wrote more than {WatchWritesPerHour / Format.MB:0} MB an hour, no app's memory kept growing, " +
                "and your drives report no problems."));

        return new ScanVerdict(overall,
            findings.OrderByDescending(f => f.Level).ToList(), notes);
    }
}
