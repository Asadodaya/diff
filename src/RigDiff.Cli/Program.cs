using System.Globalization;
using System.Security.Principal;
using RigDiff.Core;

// rigdiff: see what every update changed on your PC.

// Print symbols like ° correctly.
Console.OutputEncoding = System.Text.Encoding.UTF8;

string command = args.Length > 0 ? args[0].ToLowerInvariant() : "";

switch (command)
{
    case "scan":
        double? minutes = ReadMinutes(args);
        if (minutes is null) return 1;
        string? folder = ReadReportFolder(args);
        if (folder is null) return 1;
        if (folder == "default") folder = Settings.DefaultReportFolder;
        return Scan(minutes.Value, folder);
    case "settings":
        return SettingsCommand(args);
    case "updates":
        return UpdatesCommand(args);
    case "snapshot":
        return TakeSnapshot(verbose: true) is null ? 1 : 0;
    case "changes":
        return ChangesCommand(args);
    case "history":
        return HistoryCommand(args);
    case "usual":
        return UsualCommand(args);
    case "impact":
        return ImpactCommand(args);
    case "service":
        return ServiceCommand(args);
    case "service-run":
        return ServiceRun(args);
    case "db":
        return DatabaseCommand(args);
    case "findings":
        return FindingsCommand(args);
    case "notifier":
        return NotifierCommand(args);
    case "setup-remove":
        return SetupRemove();
    case "buff":
        return BuffCommand(args);
    case "limits":
        PrintHeldBack();
        Console.WriteLine();
        Console.WriteLine("These are recorded in every snapshot: 'rigdiff changes' says if an update lowers any of them.");
        return 0;
    default:
        PrintUsage();
        return command is "" or "help" or "--help" or "-h" ? 0 : 1;
}

static void PrintUsage()
{
    Console.WriteLine("RigDiff: see what every update changed on your PC.");
    Console.WriteLine();
    Console.WriteLine("Usage:");
    Console.WriteLine("  rigdiff scan                 Check this PC, measuring for 10 minutes");
    Console.WriteLine("  rigdiff scan --minutes 20    Measure for a different time (0.5 to 1440 minutes)");
    Console.WriteLine("  rigdiff scan --report-folder \"E:\\My reports\"");
    Console.WriteLine("                               Save this one report somewhere else");
    Console.WriteLine();
    Console.WriteLine("  rigdiff updates              Every update in the last 30 days: Windows, drivers, Store apps, apps");
    Console.WriteLine("  rigdiff updates --days 90    Look further back (1 to 365 days; Windows keeps limited history)");
    Console.WriteLine();
    Console.WriteLine("  rigdiff snapshot             Record what's on this PC now (apps, drivers, services, tasks,");
    Console.WriteLine("                               start-up items, drive space), to compare after future updates.");
    Console.WriteLine("                               Every scan also takes one.");
    Console.WriteLine("  rigdiff changes              Take a snapshot now and show what changed since the previous one,");
    Console.WriteLine("                               with the updates installed in between");
    Console.WriteLine("  rigdiff changes --all        Compare with the first snapshot instead");
    Console.WriteLine();
    Console.WriteLine("  rigdiff history              What Windows itself recorded per app over the last weeks");
    Console.WriteLine("                               (drive writes, reads, network). Needs administrator.");
    Console.WriteLine("  rigdiff history --days 7     Only the last 7 days (default 30)");
    Console.WriteLine("  rigdiff usual                What's usual for each app on this PC (from Windows' history,");
    Console.WriteLine("                               refreshed at most once a day; scans compare with it)");
    Console.WriteLine("  rigdiff usual discord        One app in detail     (--refresh: read Windows' history again now)");
    Console.WriteLine("  rigdiff impact               For each recent update: its apps' drive writes and internet use");
    Console.WriteLine("                               since the update vs the 7 days before, from Windows' history.");
    Console.WriteLine("                               Needs administrator. --days 14 to look further back (default 7).");
    Console.WriteLine();
#if BUFF
    Console.WriteLine("  rigdiff buff                 Buff: what's worth cleaning (free, read-only). buff code CODE, buff off, buff changes, buff undo ID");
#endif
    Console.WriteLine("  rigdiff limits               Is your hardware held back? Your graphics card's power, speed and");
    Console.WriteLine("                               connection limits, as its driver reports them (NVIDIA for now)");
    Console.WriteLine();
    Console.WriteLine("  rigdiff service install      Run RigDiff in the background (needs administrator). It pauses");
    Console.WriteLine("                               completely while games run. Also: service status, service uninstall");
    Console.WriteLine("  rigdiff findings             What the background service noticed: new updates, what they changed");
    Console.WriteLine("  rigdiff notifier install     Show early warnings as Windows notifications (starts at sign-in).");
    Console.WriteLine("                               Also: notifier test | status | uninstall");
    Console.WriteLine(@"  rigdiff db                   What's in RigDiff's local database (C:\ProgramData\RigDiff\rigdiff.db)");
    Console.WriteLine();
    Console.WriteLine("  rigdiff settings             Show where reports are saved");
    Console.WriteLine("  rigdiff settings --report-folder \"E:\\My reports\"");
    Console.WriteLine("                               Always save reports there from now on");
    Console.WriteLine("  rigdiff settings --report-folder default");
    Console.WriteLine($"                               Go back to the default ({Settings.DefaultReportFolder})");
    Console.WriteLine("  rigdiff settings --local-copy-folder \"D:\\RigDiff\\Reports\"");
    Console.WriteLine("                               When reports go to a OneDrive folder, also keep a copy here, on this PC only");
    Console.WriteLine($"                               (default: {Settings.DefaultLocalCopyFolder})");
    Console.WriteLine("  rigdiff settings --always-show \"chrome, steam\"");
    Console.WriteLine("                               Also show these apps separately in every report (or: none)");
    Console.WriteLine("                               (Discord is shown separately automatically when it's installed.)");
    Console.WriteLine();
    Console.WriteLine("You can keep using your PC during the scan. Press Ctrl+C to stop early and see the results so far.");
}

static void PrintVerdict(ScanVerdict verdict)
{
    Console.WriteLine();
    var color = verdict.Level switch
    {
        VerdictLevel.ProblemFound => ConsoleColor.Red,
        VerdictLevel.WorthWatching => ConsoleColor.Yellow,
        _ => ConsoleColor.Green,
    };
    WriteColored($"=== RESULT: {verdict.Title} ===", color);
    foreach (var f in verdict.Findings)
    {
        string label = f.Level switch
        {
            VerdictLevel.ProblemFound => "Problem: ",
            VerdictLevel.WorthWatching => "Worth watching: ",
            _ => "",
        };
        Console.WriteLine($"  - {label}{f.Sentence}");
    }
    foreach (string note in verdict.Notes)
        Console.WriteLine($"  Note: {note}");
}

static void WriteColored(string text, ConsoleColor color)
{
    if (Console.IsOutputRedirected) { Console.WriteLine(text); return; }
    var before = Console.ForegroundColor;
    Console.ForegroundColor = color;
    Console.WriteLine(text);
    Console.ForegroundColor = before;
}

static DriveHealthResult? PrintDriveHealth(bool isAdmin)
{
    Console.WriteLine();
    Console.WriteLine("Drive health (from the drives themselves):");
    DriveHealthResult health;
    try
    {
        health = DriveHealth.Read();
    }
    catch (Exception e) when (e is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
    {
        Console.WriteLine($"  Could not read drive health ({e.Message}).");
        return null;
    }
    if (health.Drives.Count == 0)
        Console.WriteLine("  No drives reported.");

    foreach (var d in health.Drives)
    {
        var details = new List<string>();
        // Only SSDs wear out from writing; hard drives report 0 here, which would mislead.
        if (d.Kind == "SSD" && d.LifeUsedPercent is int wear) details.Add($"life used {wear}%");
        if (d.TemperatureC is int t)
            details.Add(d.TemperatureMaxC is int tMax ? $"temperature {t} °C (highest recorded {tMax} °C)" : $"temperature {t} °C");
        if (d.PowerOnHours is long h) details.Add($"powered on {h:N0} hours");

        string detailText = details.Count > 0 ? ". " + Capitalise(string.Join(", ", details)) + "." : ".";
        Console.WriteLine($"  {d.Name} ({d.Kind}, {d.Connection}): Windows says {d.Status}{detailText}");
        if (health.CountersAvailable && details.Count == 0)
            Console.WriteLine("      This drive doesn't report its life used, temperature or hours.");
        else if (health.CountersAvailable && d.Kind == "SSD" && d.LifeUsedPercent is null)
            Console.WriteLine("      This SSD doesn't report how much of its life it has used.");
    }
    if (!health.CountersAvailable)
        Console.WriteLine(isAdmin
            ? "  Windows didn't give the details (life used, temperature, hours)."
            : "  Life used, temperature and hours: run RigDiff as administrator to see these (Windows only shares them with administrators).");
    return health;
}

static string Capitalise(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

static double? ReadMinutes(string[] args)
{
    int at = Array.FindIndex(args, a => a.Equals("--minutes", StringComparison.OrdinalIgnoreCase));
    if (at < 0) return 10;
    if (at + 1 < args.Length
        && double.TryParse(args[at + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out double m)
        && m >= 0.5 && m <= 1440)
        return m;
    Console.WriteLine("--minutes needs a number from 0.5 to 1440, for example: rigdiff scan --minutes 20");
    return null;
}

/// <summary>The folder after --report-folder; the saved choice (or default) if not given; null if given without a folder.</summary>
static string? ReadReportFolder(string[] args)
{
    int at = Array.FindIndex(args, a => a.Equals("--report-folder", StringComparison.OrdinalIgnoreCase));
    if (at < 0)
    {
        var saved = Settings.Load();
        WarnIfSettingsUnreadable(saved);
        return saved.EffectiveReportFolder;
    }
    if (at + 1 < args.Length && !string.IsNullOrWhiteSpace(args[at + 1]) && !args[at + 1].StartsWith("--"))
        return args[at + 1].Equals("default", StringComparison.OrdinalIgnoreCase) ? "default" : Path.GetFullPath(args[at + 1]);
    Console.WriteLine("--report-folder needs a folder, for example: --report-folder \"D:\\RigDiff\\Reports\"");
    return null;
}

static int UpdatesCommand(string[] args)
{
    int days = 30;
    int at = Array.FindIndex(args, a => a.Equals("--days", StringComparison.OrdinalIgnoreCase));
    if (at >= 0 && !(at + 1 < args.Length && int.TryParse(args[at + 1], out days) && days is >= 1 and <= 365))
    {
        Console.WriteLine("--days needs a number from 1 to 365, for example: rigdiff updates --days 90");
        return 1;
    }

    var since = DateTime.Now.Date.AddDays(-days);
    var timeline = UpdateTimeline.Get(since);
    var all = timeline.Updates;

    Console.WriteLine($"Updates in the last {days} days (since {Day(since)})");
    int Count(UpdateKind k) => all.Count(u => u.Kind == k);
    Console.WriteLine($"Found {all.Count}: {Count(UpdateKind.Windows)} Windows, {Count(UpdateKind.Driver)} driver, " +
                      $"{Count(UpdateKind.StoreApp)} Store app, {Count(UpdateKind.DesktopApp)} desktop app" +
                      (Count(UpdateKind.Firmware) > 0 ? $", {Count(UpdateKind.Firmware)} BIOS." : "."));

    foreach (var day in all.GroupBy(u => u.When.Date))
    {
        Console.WriteLine();
        Console.WriteLine(Day(day.Key));
        foreach (var u in day)
            Console.WriteLine($"  {KindLabel(u.Kind),-10} {DescribeUpdate(u)}");
    }

    if (timeline.DefenderDefinitionCount > 0 || timeline.StoreFrameworkUpdates > 0)
        Console.WriteLine();
    if (timeline.DefenderDefinitionCount > 0)
        Console.WriteLine($"Also: Microsoft Defender virus definitions updated {timeline.DefenderDefinitionCount} times " +
                          $"(latest {Day(timeline.DefenderLatest!.Value)}). Windows does this several times a day to recognise new viruses.");
    if (timeline.StoreFrameworkUpdates > 0)
        Console.WriteLine($"Also: {timeline.StoreFrameworkUpdates} app framework updates (shared parts that Store apps use, " +
                          "such as the Visual C++ runtime).");

    foreach (string problem in timeline.Problems)
        WriteColored($"Could not read the {problem}", ConsoleColor.Yellow);
    return 0;
}

/// <summary>Takes and saves a snapshot. Verbose: full summary (the snapshot command); otherwise one line (after a scan).</summary>
static string? TakeSnapshot(bool verbose)
{
    var clock = System.Diagnostics.Stopwatch.StartNew();
    Snapshot snap;
    string path;
    try
    {
        snap = Inventory.Take();
        path = SnapshotStore.Save(snap);
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
    {
        Console.WriteLine($"Could not save a snapshot of this PC ({e.Message}).");
        return null;
    }

    if (!verbose)
    {
        Console.WriteLine("Saved a snapshot of this PC, to show what future updates change.");
        return path;
    }

    var apps = snap.Apps.Where(a => !a.Framework).ToList();
    Console.WriteLine("Saved a snapshot of what's on this PC now:");
    Console.WriteLine($"  Apps: {apps.Count} ({apps.Count(a => a.Kind == "Desktop")} desktop, {apps.Count(a => a.Kind == "Store")} Store)" +
                      $", plus {snap.Apps.Count(a => a.Framework)} app frameworks");
    Console.WriteLine($"  Drivers: {snap.Drivers.Count}");
    Console.WriteLine($"  Services: {snap.Services.Count} ({snap.Services.Count(s => s.StartType.StartsWith("Automatic"))} start automatically)");
    Console.WriteLine($"  Scheduled tasks: {snap.Tasks.Count} ({snap.Tasks.Count(t => t.Enabled)} switched on)");
    Console.WriteLine($"  Start-up items: {snap.Startup.Count} ({snap.Startup.Count(s => s.Enabled)} switched on)");
    foreach (var d in snap.Drives)
        Console.WriteLine($"  Drive {d.Drive} {Size(d.UsedBytes)} used of {Size(d.TotalBytes)}");
    foreach (string problem in snap.Problems)
        WriteColored($"  Could not read {problem}", ConsoleColor.Yellow);
    Console.WriteLine();
    Console.WriteLine($"File: {path} ({Size(new FileInfo(path).Length)}, took {clock.Elapsed.TotalSeconds:0.0} s)");
    Console.WriteLine("It holds names, versions and on/off states only: no usernames, no file paths, no serial numbers.");
    Console.WriteLine($"Snapshots saved so far: {SnapshotStore.List().Count}");
    return path;
}

static int ChangesCommand(string[] args)
{
    bool all = args.Any(a => a.Equals("--all", StringComparison.OrdinalIgnoreCase));
    // --between <earlier file> <later file>: compare two saved snapshots, without taking a new one.
    int between = Array.FindIndex(args, a => a.Equals("--between", StringComparison.OrdinalIgnoreCase));
    if (between >= 0)
    {
        if (between + 2 >= args.Length)
        {
            Console.WriteLine("--between needs two snapshot files: rigdiff changes --between <earlier.json> <later.json>");
            return 1;
        }
        var first = SnapshotStore.Load(args[between + 1]);
        var second = SnapshotStore.Load(args[between + 2]);
        if (first is null || second is null)
        {
            Console.WriteLine("Could not read one of the snapshot files.");
            return 1;
        }
        return ShowChanges(first, second);
    }

    var earlierFiles = SnapshotStore.List();
    if (earlierFiles.Count == 0)
    {
        TakeSnapshot(verbose: false);
        Console.WriteLine("There was no earlier snapshot to compare with, so RigDiff saved one now.");
        Console.WriteLine("Run 'rigdiff changes' again after installing or updating something to see what it changed.");
        return 0;
    }

    string baseFile = all ? earlierFiles[0] : earlierFiles[^1];
    var before = SnapshotStore.Load(baseFile);
    if (before is null)
    {
        Console.WriteLine($"Could not read the earlier snapshot ({baseFile}).");
        return 1;
    }
    string? nowFile = TakeSnapshot(verbose: false);
    var after = nowFile is null ? null : SnapshotStore.Load(nowFile);
    if (after is null) return 1;
    return ShowChanges(before, after);
}

static int ShowChanges(Snapshot before, Snapshot after)
{
    var cmp = SnapshotDiff.Compare(before, after);
    Console.WriteLine();
    Console.WriteLine($"What changed on this PC between {When(cmp.From)} and {When(cmp.To)}");
    if (before.TakenAsAdmin is bool wasAdmin && after.TakenAsAdmin is bool isAdmin && wasAdmin != isAdmin)
    {
        WriteColored($"Warning: the earlier snapshot was taken {(wasAdmin ? "as administrator" : "without administrator rights")}, " +
                     $"this one {(isAdmin ? "as administrator" : "without")}.", ConsoleColor.Yellow);
        WriteColored("Windows shows more scheduled tasks and services to administrators, so some \"added\" or \"removed\" " +
                     "items below may only be visibility differences. Run both the same way for an exact comparison.", ConsoleColor.Yellow);
    }

    // Updates installed in the same period (to see what may have caused the changes; RigDiff doesn't guess).
    var timeline = UpdateTimeline.Get(cmp.From.Date);
    var during = timeline.Updates.Where(u => u.HasTime && u.When >= cmp.From && u.When <= cmp.To).ToList();
    // Desktop apps: Windows only records the day, so these may be from before or after the earlier snapshot.
    var sameDays = timeline.Updates
        .Where(u => !u.HasTime && u.When.Date >= cmp.From.Date && u.When.Date <= cmp.To.Date)
        .ToList();
    Console.WriteLine();
    Console.WriteLine(during.Count == 0 ? "Updates in this period: none recorded." : $"Updates in this period ({during.Count}):");
    // Over several days, a heading per day: a time alone ("at 10:49") doesn't say which day (Dec 10).
    bool severalDays = cmp.From.Date != cmp.To.Date;
    foreach (var day in during.GroupBy(u => u.When.Date))
    {
        if (severalDays) Console.WriteLine($"  {day.Key.ToString("ddd d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture)}:");
        foreach (var u in day)
            Console.WriteLine($"  {(severalDays ? "  " : "")}{KindLabel(u.Kind),-10} {DescribeUpdate(u)}");
    }
    if (sameDays.Count > 0)
    {
        Console.WriteLine("Also installed or updated on the same day(s); Windows only records the day, so these may be from");
        Console.WriteLine("before the earlier snapshot:");
        foreach (var u in sameDays)
            Console.WriteLine($"  {KindLabel(u.Kind),-10} {Format.NameWithoutVersion(u.Name, u.ToVersion)} {u.ToVersion} ({Day(u.When)})");
    }

    Console.WriteLine();
    if (cmp.Changes.Count == 0 && cmp.FrameworkChanges == 0)
    {
        Console.WriteLine("Nothing changed: same apps, drivers, services, scheduled tasks and start-up items" +
                          $" (drive space changes under {SnapshotDiff.DriveSpaceMinChange / Format.MB:0} MB aren't listed).");
        return 0;
    }
    foreach (var area in cmp.Changes.GroupBy(c => c.Area))
    {
        Console.WriteLine($"{area.Key} ({area.Count()}):");
        foreach (var c in area)
            Console.WriteLine($"  - {c.Sentence}");
    }
    if (cmp.FrameworkChanges > 0)
        Console.WriteLine($"Also: {cmp.FrameworkChanges} app framework changes (shared parts that Store apps use).");
    return 0;
}

static int ImpactCommand(string[] args)
{
    int days = 7;
    int at = Array.FindIndex(args, a => a.Equals("--days", StringComparison.OrdinalIgnoreCase));
    if (at >= 0 && !(at + 1 < args.Length && int.TryParse(args[at + 1], out days) && days is >= 1 and <= 23))
    {
        Console.WriteLine("--days needs a number from 1 to 23, for example: rigdiff impact --days 14");
        return 1;
    }
    if (!SrumReader.IsAdmin)
    {
        Console.WriteLine("This reads Windows' own per-app history, which Windows only shares with administrators.");
        Console.WriteLine("Open PowerShell with \"Run as administrator\" and run this again.");
        return 1;
    }

    Console.WriteLine("Reading Windows' per-app history (a temporary copy is made and deleted afterwards)...");
    SrumHistory history;
    try
    {
        history = SrumReader.Read(DateTime.Now.Date.AddDays(-BaselineStore.HistoryDays));
        BaselineStore.UpdateFrom(history); // same read also refreshes each app's "usual" (counts as today's read)
    }
    catch (Exception e) when (e is InvalidOperationException or TimeoutException or IOException
                              or UnauthorizedAccessException or Microsoft.Isam.Esent.EsentException)
    {
        WriteColored($"Could not read Windows' per-app history: {e.Message}", ConsoleColor.Yellow);
        return 1;
    }
    DateTime? lastSaved = history.Apps.Count > 0 ? history.Apps.Max(a => a.When) : null;
    Console.WriteLine($"Windows' records go up to {(lastSaved is DateTime l ? When(l) : "?")} (Windows saves them every hour or every few hours, and when the PC restarts).");

    var timeline = UpdateTimeline.Get(DateTime.Now.Date.AddDays(-days));
    var updates = timeline.Updates.Where(u => u.HasTime && u.Succeeded).Take(15).ToList();
    if (updates.Count == 0)
    {
        Console.WriteLine($"No updates with a known time in the last {days} days.");
        return 0;
    }

    // "now" is "since" for an update, or "last 24 h" for the whole-PC section.
    static string Compare(AppBeforeAfter r, string now = "since") => r switch
    {
        { BeforeHours: 0 } => $"{now}: {Size(r.AfterPerHour)} an hour; it didn't run in the 7 days before",
        { AfterHours: 0 } => $"hasn't run {(now == "since" ? "since" : "in the " + now)}; before: {Size(r.BeforePerHour)} an hour",
        { AfterPerHour: 0 } => $"wrote nothing {(now == "since" ? "since" : "in the " + now)}; before: {Size(r.BeforePerHour)} an hour",
        _ when r.Times is >= UpdateImpact.ChangeTimes => $"{now}: {Size(r.AfterPerHour)} an hour; before: {Size(r.BeforePerHour)} ({r.Times:0.#}x more)",
        _ when r.Times is <= 1 / UpdateImpact.ChangeTimes => $"{now}: {Size(r.AfterPerHour)} an hour; before: {Size(r.BeforePerHour)} ({1 / r.Times:0.#}x less)",
        _ => $"{now}: {Size(r.AfterPerHour)} an hour; before: {Size(r.BeforePerHour)} (about the same)",
    };

    // 1. Each update with apps of its own in Windows' records.
    var nothingOwn = new List<string>();
    var tooRecent = new List<string>();
    foreach (var u in updates)
    {
        var impact = UpdateImpact.Analyze(u, history, timeline.Updates);
        string name = Format.NameWithoutVersion(u.Name, u.ToVersion);
        if (impact.HoursOfDataAfter < 1.5) { tooRecent.Add($"{name} ({u.When:HH:mm})"); continue; }
        if (impact.Related.Count == 0) { nothingOwn.Add(name); continue; }

        Console.WriteLine();
        Console.WriteLine($"{KindLabel(u.Kind)}: {DescribeUpdate(u)}");
        Console.WriteLine($"  {impact.HoursOfDataAfter:0} hours of records since" +
                          (impact.HoursOfDataAfter < 24 ? " (early result: it may change as more hours are recorded)." : "."));
        Console.WriteLine("  Its own apps, drive writes per hour they ran (the hour of the update itself left out):");
        foreach (var r in impact.Related.Take(6))
            Console.WriteLine($"    {Short(r.App, 30),-30} {Compare(r)}");
        var others = impact.OtherUpdatesSince.Select(o => Format.NameWithoutVersion(o.Name, o.ToVersion))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (others.Count > 0)
            Console.WriteLine($"  Also installed since: {string.Join(", ", others.Take(4))}" +
                              (others.Count > 4 ? $" and {others.Count - 4} more" : "") + ". Changes may come from any of these.");
    }

    if (tooRecent.Count > 0)
    {
        Console.WriteLine();
        Console.WriteLine($"Too recent for Windows' records yet (it saves them every hour or few, and at restart): {string.Join(", ", tooRecent.Distinct())}.");
        Console.WriteLine("For an answer right now, run: rigdiff scan (it compares each app with its usual).");
    }
    if (nothingOwn.Count > 0)
    {
        Console.WriteLine();
        Console.WriteLine($"No apps of their own in Windows' records (parts of Windows, extensions, apps not opened since): " +
                          string.Join(", ", nothingOwn.Distinct(StringComparer.OrdinalIgnoreCase)) + ".");
    }

    // 2. The whole PC, once: last 24 hours vs the 7 days before (not tied to any single update).
    var day = UpdateImpact.LastDay(history, timeline.Updates);
    Console.WriteLine();
    Console.WriteLine("Biggest changes on the whole PC: last 24 hours vs the 7 days before (per hour each app ran;");
    Console.WriteLine("not tied to any single update):");
    if (day.BiggestChanges.Count == 0)
        Console.WriteLine("  None: no app wrote 2x more or less than usual (at 20 MB an hour or more).");
    foreach (var r in day.BiggestChanges)
        Console.WriteLine($"    {Short(r.App, 30),-30} {Compare(r, "last 24 h")}");
    if (day.InstallerActivity.Count > 0)
        Console.WriteLine("  Installing updates in the last 24 hours (expected during updates): " +
                          string.Join(", ", day.InstallerActivity.Take(5).Select(r => $"{r.App} {Size(r.AfterPerHour)} an hour")) + ".");
    return 0;
}

static int ServiceCommand(string[] args)
{
    string action = args.Length > 1 ? args[1].ToLowerInvariant() : "status";
    if (action is "install" or "uninstall" && !SrumReader.IsAdmin)
    {
        Console.WriteLine($"'rigdiff service {action}' needs administrator rights.");
        Console.WriteLine("Open PowerShell with \"Run as administrator\" and run it again.");
        return 1;
    }
    try
    {
        switch (action)
        {
            case "install":
                foreach (string line in RigDiff.Service.ServiceSetup.Install()) Console.WriteLine(line);
                Console.WriteLine($"Its status and log are in {RigDiff.Service.ServicePaths.DataFolder}. Check it with: rigdiff service status");
                return 0;
            case "uninstall":
                foreach (string line in RigDiff.Service.ServiceSetup.Uninstall()) Console.WriteLine(line);
                return 0;
            case "status":
                var state = RigDiff.Service.ServiceSetup.Status();
                Console.WriteLine(state is null ? "The RigDiff service isn't installed (install it with: rigdiff service install)."
                                                : $"The RigDiff service is {state.ToString()!.ToLowerInvariant()}.");
                if (RigDiff.Service.ServiceLoop.ReadStatus() is { } s)
                {
                    Console.WriteLine($"  Started: {When(s.Started)}; last check: {When(s.LastCheck)} ({s.Checks} check{(s.Checks == 1 ? "" : "s")}, " +
                                      $"paused for games {s.GamePauses} time{(s.GamePauses == 1 ? "" : "s")}).");
                    Console.WriteLine($"  State: {s.State}.");
                    Console.WriteLine($"  Its own use: {s.OwnProcessorPercent:0.###}% of the processor on average, " +
                                      $"{s.OwnMemoryMB:0.#} MB of memory (limits: under 1% and 100 MB).");
                }
                // The last 7 days, from its own records (proof it stays within the founder's limits).
                if (File.Exists(Database.DefaultPath))
                {
                    try
                    {
                        using var db = new Database(readOnly: true);
                        var week = db.OwnUsageSince(DateTime.Now.AddDays(-7));
                        if (week.Rows > 0 && week.From is DateTime from)
                        {
                            double days = Math.Max(1 / 24.0, (DateTime.Now - from).TotalDays);
                            Console.WriteLine($"  Since {When(from)} ({week.Rows} records): processor {week.AvgProcessorPercent:0.###}% on average, " +
                                              $"{week.MaxProcessorPercent:0.###}% at most; memory up to {week.MaxMemoryMB:0.#} MB; " +
                                              (week.BytesWritten < 0
                                                  ? "drive writes not recorded yet (update the service: rigdiff service install)."
                                                  : $"drive writes about {Size(week.BytesWritten / Math.Max(1, days))} a day" +
                                                    (days < 1 ? " (estimated from less than a day)." : ".")));
                            Console.WriteLine("  (Plus one temporary copy of Windows' history a day, about 46 MB, to refresh each app's usual.)");
                        }
                    }
                    catch (Microsoft.Data.Sqlite.SqliteException) { }
                }
                return 0;
            default:
                Console.WriteLine("Use: rigdiff service install | status | uninstall");
                return 1;
        }
    }
    catch (Exception e) when (e is InvalidOperationException or System.ServiceProcess.TimeoutException or IOException or UnauthorizedAccessException)
    {
        WriteColored($"Could not {action} the service: {e.Message}", ConsoleColor.Yellow);
        return 1;
    }
}

/// <summary>
/// Windows starts the service as "rigdiff.exe service-run". With --console it runs in this window instead
/// (for testing; --minutes N stops it after N minutes).
/// </summary>
static int ServiceRun(string[] args)
{
    if (!args.Any(a => a.Equals("--console", StringComparison.OrdinalIgnoreCase)))
    {
        RigDiff.Service.RigDiffService.RunAsService();
        return 0;
    }
    double? minutes = ReadMinutes(args);
    using var stop = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
    Console.WriteLine("Running the service in this window (Ctrl+C to stop).");
    int dbAt = Array.FindIndex(args, a => a.Equals("--db", StringComparison.OrdinalIgnoreCase));
    string? dbPath = dbAt >= 0 && dbAt + 1 < args.Length ? args[dbAt + 1] : null;
    new RigDiff.Service.ServiceLoop(m => Console.WriteLine($"{DateTime.Now:HH:mm:ss}  {m}"), dbPath)
        .Run(stop.Token, minutes is double m ? TimeSpan.FromMinutes(m) : null);
    if (RigDiff.Service.ServiceLoop.ReadStatus() is { } st)
        Console.WriteLine($"Own use: {st.OwnProcessorPercent:0.###}% processor, {st.OwnMemoryMB:0.#} MB memory, {st.Checks} check{(st.Checks == 1 ? "" : "s")}.");
    return 0;
}

/// <summary>
/// The notifier (founder's choice for early warnings): a tiny program that starts at sign-in. Install = one
/// entry in this person's own start-up list (Settings > Apps > Startup shows it and can switch it off).
/// </summary>
// Run by Diff's uninstaller (as administrator) before it removes the files: the service, Buff's Windows task, the
// notifier at sign-in, and Diff's own windows. Changes Buff made stay as they are (the person chose them).
static int SetupRemove()
{
    try { RigDiff.Service.ServiceSetup.RemoveServiceOnly(); Console.WriteLine("Service removed."); }
    catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { Console.WriteLine("Service: " + e.Message); }
#if BUFF
    var (_, taskMessage) = BuffTask.Uninstall();
    Console.WriteLine("Buff's task: " + (taskMessage.Length > 0 ? taskMessage : "removed (or wasn't set up)."));
#endif
    using (var run = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true))
        run?.DeleteValue("RigDiff notifier", throwOnMissingValue: false);
    foreach (string name in new[] { "rigdiff-notifier", "rigdiff-app" })
        foreach (var p in System.Diagnostics.Process.GetProcessesByName(name))
            using (p) { try { p.Kill(); p.WaitForExit(5000); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { } }
    return 0;
}

static int NotifierCommand(string[] args)
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ValueName = "RigDiff notifier";
    string action = args.Length > 1 ? args[1].ToLowerInvariant() : "status";

    // Prefer the installed copy (C:\Program Files\RigDiff, from 'rigdiff service install'); else this folder.
    string installed = Path.Combine(RigDiff.Service.ServiceSetup.InstallFolder, "rigdiff-notifier.exe");
    string exe = File.Exists(installed) ? installed : Path.Combine(AppContext.BaseDirectory, "rigdiff-notifier.exe");
    bool Running() => System.Diagnostics.Process.GetProcessesByName("rigdiff-notifier").Length > 0;

    switch (action)
    {
        case "install":
            using (var run = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey))
                run.SetValue(ValueName, $"\"{exe}\"");
            if (!Running()) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = true });
            Console.WriteLine("The notifier is on: it starts when you sign in and shows RigDiff's early warnings as Windows notifications.");
            Console.WriteLine($"It runs from {exe}. Switch it off with: rigdiff notifier uninstall (or in Settings > Apps > Startup).");
            Console.WriteLine("Try it: rigdiff notifier test");
            return 0;
        case "uninstall":
            using (var run = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey, writable: true))
                run?.DeleteValue(ValueName, throwOnMissingValue: false);
            foreach (var p in System.Diagnostics.Process.GetProcessesByName("rigdiff-notifier"))
                using (p) { try { p.Kill(); } catch (InvalidOperationException) { } }
            Console.WriteLine("The notifier is off and won't start at sign-in.");
            return 0;
        case "test":
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, "--test") { UseShellExecute = true });
            Console.WriteLine("A test notification should appear in the corner of your screen within a few seconds.");
            return 0;
        case "status":
            using (var run = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKey))
            {
                bool onAtSignIn = run?.GetValue(ValueName) is not null;
                Console.WriteLine($"Starts at sign-in: {(onAtSignIn ? "yes" : "no")}. Running now: {(Running() ? "yes" : "no")}.");
            }
            return 0;
        default:
            Console.WriteLine("Use: rigdiff notifier install | test | status | uninstall");
            return 1;
    }
}

/// <summary>What the background service noticed (read-only), newest first. --path for another database.</summary>
static int FindingsCommand(string[] args)
{
    int at = Array.FindIndex(args, a => a.Equals("--path", StringComparison.OrdinalIgnoreCase));
    string path = at >= 0 && at + 1 < args.Length ? args[at + 1] : Database.DefaultPath;
    if (!File.Exists(path))
    {
        Console.WriteLine("No findings yet: the background service records them (rigdiff service install).");
        return 1;
    }
    using var db = new Database(path, readOnly: true);
    var findings = db.Findings(limit: 40);
    if (findings.Count == 0)
    {
        Console.WriteLine("No findings yet. The service records each new update and what it changed, a few minutes after it's installed.");
        return 0;
    }
    Console.WriteLine("What the background service noticed (newest first):");
    foreach (var day in findings.GroupBy(f => f.At.Date))
    {
        Console.WriteLine();
        Console.WriteLine(Day(day.Key));
        foreach (var f in day)
        {
            string text = $"  {f.At:HH:mm}  {(f.Level is "Info" ? "" : f.Level + ": ")}{f.Sentence}";
            if (f.Level is "Info") Console.WriteLine(text);
            else WriteColored(text, f.Level == "Problem found" ? ConsoleColor.Red : ConsoleColor.Yellow);
        }
    }
    return 0;
}

/// <summary>Shows what's in the local database (read-only). --path to look at another database file.</summary>
static int DatabaseCommand(string[] args)
{
    int at = Array.FindIndex(args, a => a.Equals("--path", StringComparison.OrdinalIgnoreCase));
    string path = at >= 0 && at + 1 < args.Length ? args[at + 1] : Database.DefaultPath;
    if (!File.Exists(path))
    {
        Console.WriteLine($"No database yet at {path}. The background service creates it (rigdiff service install).");
        return 1;
    }
    try
    {
        using var db = new Database(path, readOnly: true);
        var usage = db.OwnUsageSummary();
        Console.WriteLine($"RigDiff's database: {db.FilePath} ({Size(db.FileSizeBytes())}), on this PC only.");
        Console.WriteLine($"  Updates recorded: {db.CountUpdates()}");
        Console.WriteLine($"  Snapshots saved: {db.CountSnapshots()}");
        var findings = db.Findings();
        Console.WriteLine($"  Findings: {findings.Count}{(findings.Count > 0 ? $" (latest: {findings[0].Sentence})" : "")}");
        Console.WriteLine($"  Service's own usage recorded {usage.Rows} time{(usage.Rows == 1 ? "" : "s")}; highest: {usage.MaxProcessorPercent:0.###}% processor, " +
                          $"{usage.MaxMemoryMB:0.#} MB memory (limits: 1% and 100 MB).");
        return 0;
    }
    catch (Microsoft.Data.Sqlite.SqliteException e)
    {
        Console.WriteLine($"Could not read the database ({e.Message}). If the service is running, try as administrator.");
        return 1;
    }
}

/// <summary>"Is your hardware held back?": explicit, measured limits of each graphics card.</summary>
static IReadOnlyList<GpuLimits> PrintHeldBack()
{
    var cards = GpuLimitsReader.Read();
    Console.WriteLine();
    Console.WriteLine("Is your hardware held back? (as your graphics card's driver reports it)");
    if (cards.Count == 0)
    {
        Console.WriteLine("  Not available: RigDiff can read this for NVIDIA graphics cards so far.");
        return cards;
    }
    foreach (var g in cards)
    {
        if (HeldBack.Headline(g) is { } headline) Console.WriteLine($"  {headline}");
        foreach (string line in HeldBack.Details(g))
            Console.WriteLine($"    {line}");
    }

    // Memory and BIOS (a BIOS update can switch the memory profile, XMP/EXPO, off).
    try
    {
        var fw = FirmwareReader.Read();
        if (fw.MemoryMTs is int now && fw.MemoryRatedMTs is int rated)
            Console.WriteLine(now < rated
                ? $"  Your memory runs at {now} MT/s, {now * 100 / rated}% of its rated {rated} MT/s (often: memory profile XMP/EXPO off in the BIOS)."
                : $"  Your memory runs at its rated speed: {now} MT/s.");
        if (fw.BiosVersion is not null)
            Console.WriteLine($"    BIOS: {fw.Board} version {fw.BiosVersion} (dated {fw.BiosDate}); Secure Boot " +
                              $"{(fw.SecureBootOn is bool sb ? (sb ? "on" : "off") : "unknown")}.");
    }
    catch (Exception e) when (e is System.Runtime.InteropServices.COMException or UnauthorizedAccessException) { }
    return cards;
}

static int UsualCommand(string[] args)
{
    bool refresh = args.Any(a => a.Equals("--refresh", StringComparison.OrdinalIgnoreCase));
    string? appArg = args.Skip(1).FirstOrDefault(a => !a.StartsWith("--"));
    if (refresh && !SrumReader.IsAdmin)
        Console.WriteLine("--refresh needs administrator rights; showing what's saved.");

    var baseline = BaselineStore.GetOrRefresh(out string note, refresh);
    Console.WriteLine(note);
    if (baseline is null) return 1;

    void Detail(AppUsual u)
    {
        Console.WriteLine();
        Console.WriteLine($"{u.App} (ran on {u.DaysSeen} days, {u.HoursSeen} hours, in this period). On a typical day it ran:");
        Console.WriteLine($"  Drive writes: {Size(u.DayWritten)} a day; {Size(u.HourWritten)} in a typical hour, " +
                          $"up to {Size(u.HourWrittenHigh)} in a busy hour");
        Console.WriteLine($"  Drive reads: {Size(u.DayRead)} a day");
        Console.WriteLine($"  Internet: sent {Size(u.DaySent)}, received {Size(u.DayReceived)} a day");
    }

    if (appArg is not null)
    {
        string wanted = Settings.NormaliseAppName(appArg);
        var match = baseline.For(wanted) ?? baseline.Apps.FirstOrDefault(a => a.App.Contains(appArg, StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            Console.WriteLine($"No history for {appArg} in this period.");
            return 1;
        }
        Detail(match);
        return 0;
    }

    // Only apps seen on enough days have a meaningful "usual"; one-off programs (installers...) are summarised.
    var regular = baseline.Apps.Where(u => u.DaysSeen >= Verdict.MinDaysForUsual).ToList();
    var oneOff = baseline.Apps.Where(u => u.DaysSeen < Verdict.MinDaysForUsual).OrderByDescending(u => u.DayWritten).ToList();

    Console.WriteLine();
    Console.WriteLine($"Usual for each app that ran on {Verdict.MinDaysForUsual}+ days (typical day it ran; the 15 that write the most):");
    Console.WriteLine($"  {"App",-34} {"Writes/day",11} {"Typical hour",13} {"Busy hour",11} {"Sent/day",10} {"Days",5}");
    foreach (var u in regular.Take(15))
        Console.WriteLine($"  {Short(u.App, 34),-34} {Size(u.DayWritten),11} {Size(u.HourWritten),13} {Size(u.HourWrittenHigh),11} " +
                          $"{Size(u.DaySent),10} {u.DaysSeen,5}");
    if (oneOff.Count > 0)
    {
        Console.WriteLine();
        Console.WriteLine($"Also {oneOff.Count} programs that ran on only 1-{Verdict.MinDaysForUsual - 1} days (installers, one-off tools), " +
                          "so they have no 'usual'. Biggest: " +
                          string.Join(", ", oneOff.Take(4).Select(u => $"{Short(u.App, 40)} ({Size(u.DayWritten)})")) + ".");
    }
    foreach (string discord in KnownApps.DiscordProcesses)
        if (baseline.For(discord) is { } d) Detail(d);
    return 0;
}

/// <summary>Shortens long names (e.g. installer files with long codes) so columns stay aligned.</summary>
static string Short(string text, int max) => text.Length <= max ? text : text[..(max - 3)] + "...";

static int HistoryCommand(string[] args)
{
    int days = 30;
    int at = Array.FindIndex(args, a => a.Equals("--days", StringComparison.OrdinalIgnoreCase));
    if (at >= 0 && !(at + 1 < args.Length && int.TryParse(args[at + 1], out days) && days is >= 1 and <= 90))
    {
        Console.WriteLine("--days needs a number from 1 to 90, for example: rigdiff history --days 7");
        return 1;
    }
    if (!SrumReader.IsAdmin)
    {
        Console.WriteLine("Windows only lets administrators read its per-app history.");
        Console.WriteLine("Open PowerShell with \"Run as administrator\" and run this again.");
        return 1;
    }

    Console.WriteLine("Reading Windows' per-app history (a temporary copy is made and deleted afterwards)...");
    SrumHistory history;
    try
    {
        history = SrumReader.Read(DateTime.Now.Date.AddDays(-days));
    }
    catch (Exception e) when (e is InvalidOperationException or TimeoutException or IOException
                              or UnauthorizedAccessException or Microsoft.Isam.Esent.EsentException)
    {
        WriteColored($"Could not read Windows' per-app history: {e.Message}", ConsoleColor.Yellow);
        return 1;
    }

    if (history.From is not DateTime from || history.To is not DateTime to)
    {
        Console.WriteLine("Windows' history has no records for this period.");
        return 0;
    }
    double coveredDays = Math.Max(1, (to - from).TotalDays);
    Console.WriteLine($"Windows' history covers {When(from)} to {When(to)} ({coveredDays:0.#} days, " +
                      $"{history.Apps.Count + history.Network.Count:N0} records).");
    Console.WriteLine($"Read in {history.TimeTaken.TotalSeconds:0.0} s; temporary copy {Size(history.CopySizeBytes)}, deleted." +
                      (history.Repaired ? " (Windows was writing to it, so the copy was made consistent first.)" : ""));

    var sent = history.Network.GroupBy(n => n.App, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(g => g.Key, g => (Sent: g.Sum(n => n.BytesSent), Received: g.Sum(n => n.BytesReceived)), StringComparer.OrdinalIgnoreCase);
    var perApp = history.Apps.GroupBy(a => a.App, StringComparer.OrdinalIgnoreCase)
        .Select(g => (App: g.Key, Written: g.Sum(a => a.BytesWritten), Read: g.Sum(a => a.BytesRead)))
        .OrderByDescending(a => a.Written)
        .Take(15)
        .ToList();

    Console.WriteLine();
    Console.WriteLine("Apps that wrote the most (average per day over this period):");
    Console.WriteLine($"  {"App",-34} {"Written",12} {"Read",12} {"Sent",12} {"Received",12}");
    foreach (var a in perApp)
    {
        var n = sent.GetValueOrDefault(a.App);
        Console.WriteLine($"  {a.App,-34} {Size(a.Written / coveredDays),12} {Size(a.Read / coveredDays),12} " +
                          $"{Size(n.Sent / coveredDays),12} {Size(n.Received / coveredDays),12}");
    }

    // Discord separately, as for the scan (founder's request).
    foreach (string discord in KnownApps.DiscordProcesses)
    {
        var rows = history.Apps.Where(a => a.App.Equals(discord, StringComparison.OrdinalIgnoreCase)).ToList();
        if (rows.Count == 0) continue;
        var n = sent.GetValueOrDefault(discord);
        Console.WriteLine();
        Console.WriteLine($"{discord}: per day on average, wrote {Size(rows.Sum(r => r.BytesWritten) / coveredDays)}, " +
                          $"read {Size(rows.Sum(r => r.BytesRead) / coveredDays)}, sent {Size(n.Sent / coveredDays)}, " +
                          $"received {Size(n.Received / coveredDays)}.");
    }
    return 0;
}

static string When(DateTime t) => t.ToString("d MMM yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture);

static string KindLabel(UpdateKind kind) => UpdateText.KindLabel(kind);

static string DescribeUpdate(UpdateEvent u) => UpdateText.Describe(u);

static void WarnIfSettingsUnreadable(Settings settings)
{
    if (settings.LoadProblem is null) return;
    WriteColored($"Warning: RigDiff couldn't read your saved settings in {Settings.FilePath}", ConsoleColor.Yellow);
    WriteColored($"  Reason: {settings.LoadProblem}", ConsoleColor.Yellow);
    WriteColored($"  Using the default report folder instead: {Settings.DefaultReportFolder}", ConsoleColor.Yellow);
}

static int SettingsCommand(string[] args)
{
    var settings = Settings.Load();
    WarnIfSettingsUnreadable(settings);

    int showAt = Array.FindIndex(args, a => a.Equals("--always-show", StringComparison.OrdinalIgnoreCase));
    if (showAt >= 0)
    {
        if (showAt + 1 >= args.Length || args[showAt + 1].StartsWith("--"))
        {
            Console.WriteLine("--always-show needs app names, for example: --always-show \"chrome, steam\"  (or: none)");
            return 1;
        }
        string value = args[showAt + 1].Trim();
        settings.AlwaysShowApps = value.ToLowerInvariant() switch
        {
            "default" => null,
            "none" => [],
            _ => value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                      .Select(Settings.NormaliseAppName).Where(n => n.Length > 0)
                      .Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
        };
        try { settings.Save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"Could not save your choice ({e.Message}). Nothing was changed.");
            return 1;
        }
        Console.WriteLine("Saved your choice.");
    }

    if (args.Any(a => a.Equals("--report-folder", StringComparison.OrdinalIgnoreCase)))
    {
        string? folder = ReadReportFolder(args);
        if (folder is null) return 1;
        settings.ReportFolder = folder == "default" ? null : folder;
        try
        {
            if (settings.ReportFolder is not null) Directory.CreateDirectory(settings.ReportFolder); // check it's usable now
            settings.Save();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Console.WriteLine($"Could not use that folder ({e.Message}). Nothing was changed.");
            return 1;
        }
        Console.WriteLine(settings.ReportFolder is null
            ? "Reports will be saved to the default folder again."
            : "Saved your choice.");
    }

    int localAt = Array.FindIndex(args, a => a.Equals("--local-copy-folder", StringComparison.OrdinalIgnoreCase));
    if (localAt >= 0)
    {
        if (localAt + 1 >= args.Length || args[localAt + 1].StartsWith("--"))
        {
            Console.WriteLine("--local-copy-folder needs a folder, for example: --local-copy-folder \"D:\\RigDiff\\Reports\"  (or: default)");
            return 1;
        }
        string value = args[localAt + 1];
        settings.LocalCopyFolder = value.Equals("default", StringComparison.OrdinalIgnoreCase) ? null : Path.GetFullPath(value);
        try
        {
            if (settings.LocalCopyFolder is not null) Directory.CreateDirectory(settings.LocalCopyFolder);
            settings.Save();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Console.WriteLine($"Could not use that folder ({e.Message}). Nothing was changed.");
            return 1;
        }
        Console.WriteLine("Saved your choice.");
    }

    string where = settings.EffectiveReportFolder;
    Console.WriteLine($"Reports are saved to: {where}{(settings.ReportFolder is null ? " (default)" : " (your choice)")}");
    if (Settings.IsSyncedByOneDrive(where))
        Console.WriteLine($"That folder is synced by OneDrive, so a local copy is also saved to: {settings.EffectiveLocalCopyFolder}" +
                          (settings.LocalCopyFolder is null ? " (default)" : " (your choice)"));
    var shown = settings.EffectiveAlwaysShowApps;
    Console.WriteLine($"Extra apps shown separately in the report: {(shown.Count == 0 ? "none" : string.Join(", ", shown))}");
    var discord = KnownApps.InstalledDiscord();
    if (discord.Count > 0)
        Console.WriteLine($"Also shown separately because it's installed: {string.Join(", ", discord)}");
    Console.WriteLine($"Your RigDiff settings are kept on this PC in: {Settings.FilePath}");
    return 0;
}

/// <summary>
/// Founder's rule: nothing while a game runs. If one is running, say so and wait (doing nothing) until it closes,
/// then give the PC 30 seconds to settle and check again. Returns false if the user cancelled with Ctrl+C.
/// </summary>
static bool WaitWhileGaming()
{
    while (GameDetector.Detect() is { } game)
    {
        WriteColored($"{game.Name} {game.Reason}.", ConsoleColor.Yellow);
        Console.WriteLine("RigDiff doesn't measure anything while a game runs, so it won't affect your game.");
        Console.WriteLine($"The scan will start by itself after {game.Name} closes. (Press Ctrl+C to cancel.)");

        using var cancel = new CancellationTokenSource();
        ConsoleCancelEventHandler onCtrlC = (_, e) => { e.Cancel = true; cancel.Cancel(); };
        Console.CancelKeyPress += onCtrlC;
        try
        {
            if (!GameDetector.WaitUntilClosed(game, cancel.Token)) return false;
            Console.WriteLine($"{game.Name} closed. Waiting 30 seconds for the PC to settle...");
            if (cancel.Token.WaitHandle.WaitOne(TimeSpan.FromSeconds(30))) return false;
        }
        finally
        {
            Console.CancelKeyPress -= onCtrlC;
        }
    }
    return true;
}

static int Scan(double minutes, string reportFolder)
{
    if (!WaitWhileGaming())
    {
        Console.WriteLine("Scan cancelled. Nothing was measured or saved.");
        return 0;
    }

    // Everything printed from here on also goes into the report file.
    var screen = Console.Out;
    var report = new RigDiff.Cli.ReportWriter(screen);
    Console.SetOut(report);
    var started = DateTime.Now;
    try
    {
        RunScan(minutes, screen);
    }
    finally
    {
        Console.SetOut(screen);
    }

    Console.WriteLine();
    try
    {
        string path = RigDiff.Cli.ReportWriter.Save(reportFolder, report.Text, started);
        Console.WriteLine($"Saved this report to: {path}");
        if (Settings.IsSyncedByOneDrive(reportFolder))
        {
            // Founder's decision: with OneDrive, keep the report in the synced folder and a copy only on this PC.
            WriteColored("That folder is synced by OneDrive, so this report is also copied to your OneDrive.", ConsoleColor.Yellow);
            string localFolder = Settings.Load().EffectiveLocalCopyFolder;
            if (Settings.IsSyncedByOneDrive(localFolder))
            {
                WriteColored($"No local copy saved: the local-copy folder ({localFolder}) is synced by OneDrive too. " +
                             "Choose another: rigdiff settings --local-copy-folder \"<folder>\"", ConsoleColor.Yellow);
            }
            else
            {
                string local = RigDiff.Cli.ReportWriter.Save(localFolder, report.Text, started);
                Console.WriteLine($"Saved a local copy, kept only on this PC: {local}");
            }
        }
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
    {
        Console.WriteLine($"Could not save the report to {reportFolder} ({e.Message}).");
        return 1;
    }
    return 0;
}

static void RunScan(double minutes, TextWriter screen)
{
    bool isAdmin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    Console.WriteLine("RigDiff quick scan");
    Console.WriteLine($"Date: {DateTime.Now:dd MMM yyyy HH:mm}");
    if (!isAdmin)
        Console.WriteLine("Not running as administrator: SSD life used, temperature and hours will be missing.");
    Console.WriteLine();

    var windows = SystemInfo.GetWindows();
    string versionPart = windows.DisplayVersion is null ? "" : $", version {windows.DisplayVersion}";
    Console.WriteLine($"Windows: {windows.Name}{versionPart} (build {windows.Build})");

    var cards = SystemInfo.GetGraphicsCards();
    if (cards.Count == 0)
    {
        Console.WriteLine("Graphics card: not found");
    }
    foreach (var card in cards)
    {
        Console.WriteLine($"Graphics card: {card.Name}");
        string shown = card.FriendlyVersion is not null
            ? $"{card.FriendlyVersion} (Windows lists it as {card.DriverVersion})"
            : card.DriverVersion;
        string datePart = card.DriverDate is null ? "" : $", dated {card.DriverDate}";
        string who = card.FriendlyVersion is not null ? "NVIDIA driver" : "Driver";
        Console.WriteLine($"  {who}: {shown}{datePart}");
    }

    var gpuLimits = PrintHeldBack();

    var since = DateTime.Now.AddDays(-30);
    PrintWindowsUpdates(since);
    PrintDriverChanges(since);
    // Each app's usual, from Windows' own history: lets the scan compare "now" with "before" from the first minute.
    Console.WriteLine();
    var baseline = BaselineStore.GetOrRefresh(out string usualNote);
    Console.WriteLine(usualNote);
    var measured = Measure(minutes, screen, Settings.Load().EffectiveAlwaysShowApps, baseline);
    var health = PrintDriveHealth(isAdmin);
    FirmwareInfo? firmware = null;
    try { firmware = FirmwareReader.Read(); } catch (System.Runtime.InteropServices.COMException) { }
    PrintVerdict(Verdict.Decide(measured, health, baseline: baseline, gpuLimits: gpuLimits, firmware: firmware));

    Console.WriteLine();
    TakeSnapshot(verbose: false);
}

static string Day(DateTime d) => d.ToString("d MMM yyyy", CultureInfo.InvariantCulture);

static string Size(double bytes) => Format.Size(bytes);

static void PrintWindowsUpdates(DateTime since)
{
    Console.WriteLine();
    Console.WriteLine("Windows updates in the last 30 days:");
    try
    {
        var summary = UpdateHistory.GetWindowsUpdates(since);
        var system = summary.Updates.Where(u => !u.IsStoreApp).ToList();
        if (system.Count == 0)
            Console.WriteLine("  None recorded.");
        foreach (var u in system)
        {
            string status = u.Succeeded ? "" : "  (failed to install)";
            Console.WriteLine($"  {Day(u.When),-12} {u.Title}{status}");
        }
        if (summary.DefenderDefinitionCount > 0)
            Console.WriteLine($"  Also: Microsoft Defender virus definitions updated {summary.DefenderDefinitionCount} times " +
                              $"(latest {Day(summary.DefenderLatest!.Value)}). Windows does this several times a day to recognise new viruses.");

        // Store apps: one line per app, latest attempt first.
        var apps = summary.Updates.Where(u => u.IsStoreApp)
            .GroupBy(u => u.Title, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Latest: g.First(), Times: g.Count(u => u.Succeeded)))
            .ToList();
        if (apps.Count > 0)
        {
            Console.WriteLine();
            Console.WriteLine("Microsoft Store app updates in the last 30 days:");
            foreach (var (latest, times) in apps)
            {
                string status = latest.Succeeded ? "" : "  (latest attempt failed to install)";
                string count = times > 1 ? $"  (updated {times} times)" : "";
                Console.WriteLine($"  {Day(latest.When),-12} {latest.Title}{count}{status}");
            }
        }
    }
    catch (Exception e) when (e is UnauthorizedAccessException or System.Diagnostics.Eventing.Reader.EventLogException)
    {
        Console.WriteLine($"  Could not read the Windows Update history ({e.Message}).");
    }
}

static void PrintDriverChanges(DateTime since)
{
    Console.WriteLine();
    Console.WriteLine("Driver changes in the last 30 days:");
    try
    {
        var changes = DriverHistory.GetDriverChanges(since);
        if (changes.Count == 0)
            Console.WriteLine("  None recorded.");
        foreach (var c in changes)
        {
            string now = c.FriendlyVersion ?? c.Version;
            string before = c.PreviousFriendlyVersion ?? c.PreviousVersion ?? "";
            string what = c.PreviousVersion is null ? $"installed {now}"
                : c.PreviousVersion == c.Version ? $"reinstalled {now} (same version as before)"
                : $"updated from {before} to {now}";
            string status = c.Succeeded ? "" : "  (install failed)";
            Console.WriteLine($"  {Day(c.When),-12} {c.DeviceName} ({c.Provider}): {what}{status}");
        }
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
    {
        Console.WriteLine($"  Could not read Windows' driver install log ({e.Message}).");
    }
}

/// <param name="screen">The screen only: the progress line is shown there but kept out of the report.</param>
static MeasurementResult Measure(double minutes, TextWriter screen, IReadOnlyList<string> alwaysShow, Baseline? baseline)
{
    Console.WriteLine();
    Console.WriteLine($"Measuring drive writes, memory and processor for {minutes:0.#} minute{(minutes == 1 ? "" : "s")}.");
    Console.WriteLine("You can keep using your PC. For the clearest result, leave it idle (no games, downloads or videos).");
    Console.WriteLine("Press Ctrl+C to stop early and see the results so far.");

    using var stop = new CancellationTokenSource();
    ConsoleCancelEventHandler onCtrlC = (_, e) => { e.Cancel = true; stop.Cancel(); };
    Console.CancelKeyPress += onCtrlC;

    // A game starting during the scan stops the measuring at once. Quick full-screen check every 5 seconds
    // (almost free); full check, including the graphics card, every 30 seconds.
    RunningGame? gameStarted = null;
    int checks = 0;
    bool GameStarted()
    {
        checks++;
        gameStarted = GameDetector.FullScreenApp() ?? (checks % 6 == 0 ? GameDetector.Detect() : null);
        return gameStarted is not null;
    }

    bool showProgress = !Console.IsOutputRedirected;
    var result = Measurement.Run(TimeSpan.FromMinutes(minutes),
        elapsed =>
        {
            if (showProgress)
                screen.Write($"\r  Measured {elapsed.TotalMinutes:0.0} of {minutes:0.#} minutes...   ");
        },
        stop.Token,
        GameStarted);
    Console.CancelKeyPress -= onCtrlC;
    if (showProgress) screen.WriteLine();

    double measuredMinutes = result.Duration.TotalMinutes;
    if (gameStarted is { } game)
    {
        WriteColored($"{game.Name} {game.Reason}, so RigDiff stopped measuring after {measuredMinutes:0.0} minutes " +
                     "(the results below cover only that time).", ConsoleColor.Yellow);
        Console.WriteLine($"RigDiff will finish the report after {game.Name} closes, so it doesn't affect your game. " +
                          "(Press Ctrl+C to finish now.)");
        using var finishNow = new CancellationTokenSource();
        ConsoleCancelEventHandler onFinish = (_, e) => { e.Cancel = true; finishNow.Cancel(); };
        Console.CancelKeyPress += onFinish;
        GameDetector.WaitUntilClosed(game, finishNow.Token);
        Console.CancelKeyPress -= onFinish;
    }
    else if (stop.IsCancellationRequested)
        Console.WriteLine($"Stopped early after {measuredMinutes:0.0} minutes.");

    Console.WriteLine();
    Console.WriteLine("Apps that wrote the most (what each app asked Windows to write):");
    var writers = result.Apps.Where(a => a.BytesWritten > 0).OrderByDescending(a => a.BytesWritten).Take(10).ToList();
    foreach (var app in writers)
        Console.WriteLine($"  {app.Name,-34} {Size(app.BytesWritten),12}   (~{Size(app.BytesWrittenPerHour)} per hour)" +
                          (baseline?.For(app.Name) is { HoursSeen: >= Verdict.MinHoursForUsual, DaysSeen: >= Verdict.MinDaysForUsual } u
                              ? $"   usually ~{Size(u.HourWritten)} per hour" : ""));
    if (writers.Count == 0)
        Console.WriteLine("  No app wrote anything during the scan.");

    var nvidia = result.Apps.FirstOrDefault(a => a.Name.Equals("NVDisplay.Container.exe", StringComparison.OrdinalIgnoreCase));
    Console.WriteLine();
    Console.WriteLine(nvidia is null
        ? "NVIDIA Display Container: not running."
        : $"NVIDIA Display Container wrote {Size(nvidia.BytesWritten)} (about {Size(nvidia.BytesWrittenPerHour)} per hour).");
    Console.WriteLine(result.NvidiaLogRewrites is int n
        ? $@"NVIDIA's log files (nvtopps\nct) were rewritten {n} times during the test (checked every 5 seconds)."
        : @"NVIDIA's log folder (nvtopps\nct) not found on this PC.");

    Console.WriteLine();
    Console.WriteLine("What actually reached each drive:");
    foreach (var d in result.Drives)
    {
        var drive = d.Drive;
        // Same GB as Windows shows (1 GB = 1024 x 1024 x 1024 bytes), e.g. 232.9 GB for a 250 GB SSD.
        string size = drive.SizeBytes is long s ? $", {s / (1024d * 1024 * 1024):N1} GB" : "";
        string letters = drive.Letters.Length > 0 ? $", {drive.Letters}" : "";
        Console.WriteLine($"  {drive.Model ?? "Drive " + drive.Number} ({drive.Kind}{size}{letters})");
        Console.WriteLine($"      {Size(d.Bytes)} during the test   (~{Size(d.BytesPerHour)} per hour)");
    }

    Console.WriteLine();
    Console.WriteLine("Apps using the most memory (as in Task Manager's Memory column):");
    // The 10 biggest, plus any smaller app that is still growing.
    var biggest = result.Apps.OrderByDescending(a => a.MemoryAtEnd).Take(10).ToList();
    var shown = biggest.Concat(result.Apps.Where(a => a.StillGrowing).Except(biggest).OrderByDescending(a => a.MemoryAtEnd));
    foreach (var app in shown)
    {
        string start = app.MemoryAtStart > 0 ? $"at start {Size(app.MemoryAtStart)}" : "started during the scan";
        string growing = app.StillGrowing ? "  STILL GROWING" : "";
        Console.WriteLine($"  {app.Name,-34} {Size(app.MemoryAtEnd),12}   ({start}){growing}");
    }
    int growingCount = result.Apps.Count(a => a.StillGrowing);
    Console.WriteLine(growingCount == 0
        ? $"  No app's memory kept growing during the scan (checked {result.MemoryChecks} times)."
        : $"  {growingCount} app{(growingCount == 1 ? "'s" : "s'")} memory kept growing during the scan (checked {result.MemoryChecks} times).");
    if (result.MemoryChecks < 4)
        Console.WriteLine("  (Scan too short to tell whether memory keeps growing; measure for at least 1 minute.)");

    Console.WriteLine();
    Console.WriteLine($"Apps using the most processor (average share of all {Environment.ProcessorCount} processor threads, as in Task Manager):");
    var busy = result.Apps.Where(a => a.ProcessorPercent >= 0.1).OrderByDescending(a => a.ProcessorPercent).Take(10).ToList();
    foreach (var app in busy)
        Console.WriteLine($"  {app.Name,-34} {app.ProcessorPercent,10:0.0} %");
    if (busy.Count == 0)
        Console.WriteLine("  No app used more than 0.1% of the processor.");
    Console.WriteLine($"  All apps together: {result.Apps.Sum(a => a.ProcessorPercent):0.0} % on average.");

    Console.WriteLine();
    if (result.Apps.All(a => a.GpuPercent is null))
    {
        Console.WriteLine("Graphics card use per app: Windows doesn't report it on this PC.");
    }
    else
    {
        Console.WriteLine("Apps using the graphics card (average, as in Task Manager's GPU column):");
        var gpuUsers = result.Apps
            .Where(a => a.GpuPercent >= 0.1 || a.GpuDedicatedMemory >= 50 * Format.MB)
            .OrderByDescending(a => a.GpuPercent).ThenByDescending(a => a.GpuDedicatedMemory)
            .Take(10).ToList();
        foreach (var app in gpuUsers)
            Console.WriteLine($"  {app.Name,-34} {app.GpuPercent,8:0.0} %   graphics memory {Size(app.GpuDedicatedMemory ?? 0)}");
        if (gpuUsers.Count == 0)
            Console.WriteLine("  No app used the graphics card noticeably.");
        if (result.GpuOverallPercent is double overall)
            Console.WriteLine($"  Whole graphics card: {overall:0.0} % busy on average (its busiest part, as Task Manager shows it).");
    }

    var powerLines = ScanPowerText.Lines(result.Power, result.Duration);
    if (powerLines.Count > 0)
    {
        Console.WriteLine();
        Console.WriteLine("Power:");
        foreach (string line in powerLines) Console.WriteLine($"  {line}");
    }

    // Shown separately: Discord whenever it's installed or running (for everyone), plus the user's own list.
    var installedDiscord = KnownApps.InstalledDiscord();
    var runningDiscord = KnownApps.DiscordProcesses
        .Where(d => result.Apps.Any(a => a.Name.Equals(d, StringComparison.OrdinalIgnoreCase)));
    var separate = installedDiscord.Concat(runningDiscord).Concat(alwaysShow)
        .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    if (separate.Count > 0)
    {
        Console.WriteLine();
        Console.WriteLine("Apps shown separately (add your own with: rigdiff settings --always-show):");
        foreach (string name in separate)
        {
            var app = result.Apps.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (app is null)
            {
                bool installed = installedDiscord.Contains(name, StringComparer.OrdinalIgnoreCase);
                Console.WriteLine($"  {name}: {(installed ? "installed, but not running during the scan" : "not running during the scan")}.");
                continue;
            }
            string start = app.MemoryAtStart > 0 ? $"at start {Size(app.MemoryAtStart)}" : "started during the scan";
            string growing = app.StillGrowing ? ", STILL GROWING" : "";
            Console.WriteLine($"  {app.Name}");
            Console.WriteLine($"      Memory: {Size(app.MemoryAtEnd)} ({start}; highest {Size(app.MemoryHighest)}{growing})");
            Console.WriteLine($"      Processor: {app.ProcessorPercent:0.0} % on average");
            if (app.GpuPercent is double gpu)
                Console.WriteLine($"      Graphics card: {gpu:0.0} % on average; graphics memory {Size(app.GpuDedicatedMemory ?? 0)} " +
                                  $"on the card + {Size(app.GpuSharedMemory ?? 0)} shared");
            Console.WriteLine($"      Drive writes: {Size(app.BytesWritten)} (~{Size(app.BytesWrittenPerHour)} per hour)");
            if (baseline?.For(app.Name) is { } usual)
                Console.WriteLine($"      Usually (Windows' history, {usual.DaysSeen} days): writes {Size(usual.DayWritten)} a day " +
                                  $"(~{Size(usual.HourWritten)} per hour), sends {Size(usual.DaySent)} and receives " +
                                  $"{Size(usual.DayReceived)} a day");
        }
    }

    Console.WriteLine();
    Console.WriteLine($"Measured for {measuredMinutes:0.0} minutes. Numbers per hour are estimates from that window.");
    Console.WriteLine($"RigDiff itself used {result.OwnProcessorSeconds:0.0} seconds of processor time while measuring, " +
                      $"and {Size(result.OwnMemoryBytes)} of memory as Task Manager counts it " +
                      $"({Size(result.OwnMemoryIncludingSharedBytes)} including Windows parts shared with other programs).");
    return result;
}

// Buff is private (founder, Dec 17, 2026): its commands live with it; without it, Buff is coming soon.
static int BuffCommand(string[] args)
{
#if BUFF
    return RigDiff.Buff.BuffCli.Run(args);
#else
    Console.WriteLine("Buff is coming soon: optional clean-ups you approve one by one, each with Undo.");
    return 0;
#endif
}
