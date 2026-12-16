namespace RigDiff.Core;

/// <summary>One app's drive writes before and after an update, per hour it was running.</summary>
/// <param name="BeforePerHour">Average per hour the app ran, in the 7 days before the update.</param>
/// <param name="AfterPerHour">Average per hour the app ran, since the update.</param>
public sealed record AppBeforeAfter(
    string App,
    double BeforePerHour,
    int BeforeHours,
    double AfterPerHour,
    int AfterHours,
    double SentBeforePerHour,
    double SentAfterPerHour)
{
    /// <summary>How many times more (or less, below 1) per hour since the update; null if there's no "before".</summary>
    public double? Times => BeforePerHour > 0 ? AfterPerHour / BeforePerHour : null;
}

/// <summary>What Windows' history shows for one update.</summary>
/// <param name="HoursOfDataAfter">Hours of records Windows has saved since the update (it saves every hour or few, and at restart).</param>
/// <param name="Related">The update's own apps (e.g. NVIDIA's programs for an NVIDIA driver).</param>
/// <param name="BiggestChanges">Apps anywhere on the PC that changed most since (not claimed to be caused by the update).</param>
/// <param name="OtherUpdatesSince">Other updates installed after this one, which may also explain changes.</param>
public sealed record UpdateImpactResult(
    UpdateEvent Update,
    double HoursOfDataAfter,
    IReadOnlyList<AppBeforeAfter> Related,
    IReadOnlyList<AppBeforeAfter> BiggestChanges,
    IReadOnlyList<UpdateEvent> OtherUpdatesSince,
    IReadOnlyList<AppBeforeAfter> InstallerActivity);

/// <summary>
/// Before vs after an update, straight from Windows' own per-app history (founder's rule: useful immediately,
/// no waiting for days). For each app: writes per hour it ran in the 7 days before the update vs since.
/// States facts only; other updates in the same period are listed, never blamed or cleared.
/// </summary>
public static class UpdateImpact
{
    public static readonly TimeSpan Before = TimeSpan.FromDays(7);

    /// <summary>A change worth listing: at least 2x more or less, and at least 20 MB an hour on one side.</summary>
    public const double ChangeTimes = 2;
    public const double ChangeMinPerHour = 20 * Format.MB;

    public static UpdateImpactResult Analyze(UpdateEvent update, SrumHistory history, IReadOnlyList<UpdateEvent> allUpdates)
    {
        var t = update.When;
        var lastRecord = history.Apps.Count > 0 ? history.Apps.Max(a => a.When) : t;
        double hoursAfter = Math.Max(0, (lastRecord - t).TotalHours);

        // Per app, per hour: writes and internet sent.
        static DateTime Hour(DateTime d) => new(d.Year, d.Month, d.Day, d.Hour, 0, 0);
        var netByAppHour = history.Network
            .GroupBy(n => (n.App.ToLowerInvariant(), Hour(n.When)))
            .ToDictionary(g => g.Key, g => g.Sum(n => n.BytesSent));

        var results = new List<AppBeforeAfter>();
        foreach (var app in history.Apps.GroupBy(a => a.App, StringComparer.OrdinalIgnoreCase))
        {
            var hours = app.GroupBy(a => Hour(a.When)).Select(h => (Hour: h.Key, Written: h.Sum(a => a.BytesWritten))).ToList();
            // The hour of the update itself is left out of both: it mixes before and after, and the install's own work.
            var before = hours.Where(h => h.Hour >= t - Before && h.Hour < Hour(t)).ToList();
            var after = hours.Where(h => h.Hour > Hour(t)).ToList();
            if (after.Count == 0 && before.Count == 0) continue;

            string key = app.Key.ToLowerInvariant();
            double Sent(IEnumerable<(DateTime Hour, long Written)> hs) =>
                hs.Select(h => (double)netByAppHour.GetValueOrDefault((key, h.Hour))).DefaultIfEmpty(0).Average();

            results.Add(new AppBeforeAfter(app.Key,
                before.Count > 0 ? before.Average(h => (double)h.Written) : 0, before.Count,
                after.Count > 0 ? after.Average(h => (double)h.Written) : 0, after.Count,
                Sent(before), Sent(after)));
        }

        var related = results.Where(r => IsRelated(update, r.App)).OrderByDescending(r => r.AfterPerHour).ToList();
        var biggest = results
            .Where(r => r.AfterHours > 0 && !related.Contains(r) && !IsInstaller(r.App))
            .Where(r => Math.Max(r.AfterPerHour, r.BeforePerHour) >= ChangeMinPerHour)
            .Where(r => r.Times is null ? r.AfterPerHour >= ChangeMinPerHour : r.Times >= ChangeTimes || r.Times <= 1 / ChangeTimes)
            .OrderByDescending(r => Math.Abs(r.AfterPerHour - r.BeforePerHour))
            .Take(5)
            .ToList();

        var others = allUpdates.Where(u => u != update && u.HasTime && u.When > t && u.When <= lastRecord).ToList();
        var installers = results.Where(r => r.AfterHours > 0 && IsInstaller(r.App) && r.AfterPerHour >= ChangeMinPerHour)
            .OrderByDescending(r => r.AfterPerHour).ToList();
        return new UpdateImpactResult(update, hoursAfter, related, biggest, others, installers);
    }

    /// <summary>
    /// The whole PC: each app in the last 24 hours of records vs the 7 days before that.
    /// Not tied to any single update.
    /// </summary>
    public static UpdateImpactResult LastDay(SrumHistory history, IReadOnlyList<UpdateEvent> allUpdates)
    {
        var last = history.Apps.Count > 0 ? history.Apps.Max(a => a.When) : DateTime.Now;
        // A placeholder "update" 24 hours ago; its package name matches no app, so nothing counts as "its own".
        var marker = new UpdateEvent(last.AddHours(-24), true, UpdateKind.Windows, "(last 24 hours)", null, null, true,
            Package: "\u0000none");
        return Analyze(marker, history, allUpdates);
    }

    // Programs whose job is installing updates: a lot of writing from them during updates is expected,
    // so it's shown as "installing updates", not as a change in how the PC behaves.
    private static readonly HashSet<string> Installers = new(StringComparer.OrdinalIgnoreCase)
    {
        "drvinst.exe", "msiexec.exe", "TiWorker.exe", "TrustedInstaller.exe", "wuaucltcore.exe", "wuauclt.exe",
        "MoUsoCoreWorker.exe", "dismhost.exe", "svchost.exe [wsappx]", "svchost.exe [AppXSvc]",
        "AppInstaller.exe", "rundll32.exe", "setup.exe", "NVIDIA Install Application.exe",
    };

    /// <summary>True for programs that install updates (Windows' installers, setup programs, installer packages).</summary>
    public static bool IsInstaller(string app) =>
        Installers.Contains(app)
        || app.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)
        || app.Contains("setup", StringComparison.OrdinalIgnoreCase)
        || app.Contains("installer", StringComparison.OrdinalIgnoreCase);

    // Words in update names that don't point at a specific app.
    private static readonly HashSet<string> CommonWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "microsoft", "windows", "update", "driver", "drivers", "corporation", "inc", "app", "apps", "the", "for",
        "and", "with", "high", "definition", "audio", "service", "services", "runtime", "extension", "x64", "x86",
        "security", "preview", "cumulative", "google", "version",
    };

    /// <summary>
    /// Is this app part of the update? Store apps: same package. NVIDIA drivers: NVIDIA's programs (nv*.exe, NVIDIA*).
    /// Other apps: a distinctive word of the update's name appears in the program name (e.g. "Discord" → Discord.exe,
    /// "Google Chrome" → chrome.exe, "Microsoft Edge" → msedge.exe).
    /// </summary>
    public static bool IsRelated(UpdateEvent update, string app)
    {
        // Only ".exe" is dropped: Store names like "Microsoft.YourPhone" contain dots that aren't extensions.
        string program = app.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? app[..^4] : app;
        if (update.Package is { } package)
            return program.Equals(package, StringComparison.OrdinalIgnoreCase);

        if (update.Name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase))
            return program.StartsWith("nv", StringComparison.OrdinalIgnoreCase)
                || program.Contains("nvidia", StringComparison.OrdinalIgnoreCase);

        var words = update.Name.Split([' ', '-', '(', ')', '.', ','], StringSplitOptions.RemoveEmptyEntries)
            .Where(w => w.Length >= 4 && !CommonWords.Contains(w) && !w.Any(char.IsDigit));
        return words.Any(w => program.Contains(w, StringComparison.OrdinalIgnoreCase));
    }
}
