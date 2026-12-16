using System.Text.Json;
using RigDiff.Core;

namespace RigDiff.Notifier;

/// <summary>
/// Shows the background service's early warnings as Windows notifications. Runs in the signed-in person's
/// session (a service can't show notifications itself). Reads the database only; does nothing while a game
/// or other full-screen app is in front (founder's rule). Started at sign-in by 'rigdiff notifier install'.
/// "--test" shows one sample notification and exits.
/// </summary>
internal static class Program
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromMinutes(1);

    [STAThread]
    private static int Main(string[] args)
    {
        using var single = new Mutex(true, @"Local\RigDiffNotifier", out bool first);
        bool test = args.Contains("--test", StringComparer.OrdinalIgnoreCase);
        if (!first && !test) return 0; // already running

        ApplicationConfiguration.Initialize();
        using var icon = new NotifyIcon { Icon = SystemIcons.Information, Text = "RigDiff", Visible = false };
        icon.BalloonTipClosed += (_, _) => icon.Visible = false;
        icon.BalloonTipClicked += (_, _) => icon.Visible = false;

        void Show(string title, string text, bool problem)
        {
            icon.Visible = true; // needed for Windows to show the notification
            icon.ShowBalloonTip(15_000, title, text.Length > 250 ? text[..247] + "..." : text,
                problem ? ToolTipIcon.Warning : ToolTipIcon.Info);
        }

        if (test)
        {
            // Show it once the notifier is running and can receive Windows' messages (half a second in).
            var showSoon = new System.Windows.Forms.Timer { Interval = 500 };
            showSoon.Tick += (_, _) =>
            {
                showSoon.Stop();
                Show("RigDiff: test notification",
                     "This is how RigDiff early warnings will look. Example: an app writing 10x more than usual after an update.", problem: false);
            };
            showSoon.Start();
            var close = new System.Windows.Forms.Timer { Interval = 20_000 };
            close.Tick += (_, _) => Application.Exit();
            close.Start();
            Application.Run();
            return 0;
        }

        var state = NotifierState.Load();
        if (state.LastShownId is null)
        {
            // First run: only findings from now on (no flood of old ones).
            state.LastShownId = LatestFindingId();
            state.Save();
        }

        var timer = new System.Windows.Forms.Timer { Interval = (int)CheckEvery.TotalMilliseconds };
        timer.Tick += (_, _) =>
        {
            if (GameDetector.FullScreenApp() is not null) return; // nothing while a game or full-screen app is in front
            try
            {
                var fresh = NewFindings(state.LastShownId ?? 0);
                if (fresh.Count == 0) return;
                var important = fresh.Where(f => f.Level is "Problem found" or "Worth watching").ToList();
                if (important.Count == 1)
                    Show($"RigDiff: {important[0].Level}", important[0].Sentence, important[0].Level == "Problem found");
                else if (important.Count > 1)
                    Show($"RigDiff: {important.Count} findings", string.Join(" ", important.Take(2).Select(f => f.Sentence)) +
                         " See all: rigdiff findings", important.Any(f => f.Level == "Problem found"));
                else if (fresh.LastOrDefault(f => f.Area == "Speed up") is { } early)
                    Show("Diff: early answer ready", early.Sentence + " Open Diff to see it.", problem: false);
                else if (Installed(fresh) is { } installed)
                    Show(installed.Title, installed.Text, problem: false);
                state.LastShownId = fresh.Max(f => f.Id);
                state.Save();
            }
            catch (Exception e) when (e is IOException or Microsoft.Data.Sqlite.SqliteException or UnauthorizedAccessException)
            {
                // The database may be busy or not there yet; try again next minute.
            }
        };
        timer.Start();
        Application.Run();
        return 0;
    }

    /// <summary>
    /// One notice when a Windows update, driver or BIOS update was installed (draft, Dec 15, 2026; mockup
    /// docs/design/after-update.html). Store and other app updates come almost daily, so they show only in Diff.
    /// </summary>
    private static (string Title, string Text)? Installed(IReadOnlyList<StoredFinding> fresh)
    {
        string[] kinds = ["New update: Windows: ", "New update: Driver: ", "New update: BIOS: "];
        var names = fresh.Where(f => f.Area == "Updates" && f.Level == "Info")
            .Select(f => kinds.FirstOrDefault(k => f.Sentence.StartsWith(k, StringComparison.Ordinal)) is { } k ? f.Sentence[k.Length..] : null)
            .OfType<string>()
            .Select(n => System.Text.RegularExpressions.Regex.Replace(n, @" \(at \d\d:\d\d\)$", ""))
            .ToList();
        if (names.Count == 0) return null;
        string what = names.Count == 1 ? names[0] : $"{names.Count} updates, including {names[0]}";
        return ("Diff is checking an update", $"{what}. Diff checks closely for the next 2 hours and gives a first result within a day. Open Diff to see it.");
    }

    private static long LatestFindingId()
    {
        if (!File.Exists(Database.DefaultPath)) return 0;
        using var db = new Database(readOnly: true);
        return db.Findings(limit: 1).FirstOrDefault()?.Id ?? 0;
    }

    private static List<StoredFinding> NewFindings(long afterId)
    {
        if (!File.Exists(Database.DefaultPath)) return [];
        using var db = new Database(readOnly: true);
        return db.Findings(limit: 50).Where(f => f.Id > afterId).OrderBy(f => f.Id).ToList();
    }
}

/// <summary>Which finding was shown last; kept in the person's own AppData (the database is read-only for them).</summary>
internal sealed class NotifierState
{
    public long? LastShownId { get; set; }

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RigDiff", "notifier.json");

    public static NotifierState Load()
    {
        try { return JsonSerializer.Deserialize<NotifierState>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
