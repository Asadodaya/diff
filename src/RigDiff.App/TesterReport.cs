using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using RigDiff.Core;

namespace RigDiff.App;

/// <summary>
/// "Save a report to send" (founder, Dec 15, 2026): one plain text file on the Desktop that a tester reads and, if happy,
/// emails to Diff's makers. Diff sends nothing itself. Built from the same data the app shows (names already cleaned),
/// plus Diff's own problems from its log. Never: user names, file names, serial numbers, the PC's name.
/// </summary>
internal static class TesterReport
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static string? _lastSaved;

    /// <summary>
    /// "Download the report" (founder, Dec 16, 2026): Windows' own Save window, starting in Downloads; the person then
    /// shares the file however they like. Null if they cancelled. Runs on the window's thread (the Save window needs it).
    /// </summary>
    public static (bool Ok, string Message)? Download(string text, IWin32Window owner)
    {
        string downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        using var dialog = new SaveFileDialog
        {
            Title = "Download Diff's report",
            FileName = $"Diff report {DateTime.Now:yyyy-MM-dd HHmm}.txt",
            Filter = "Text file (*.txt)|*.txt",
            InitialDirectory = Directory.Exists(downloads) ? downloads : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            OverwritePrompt = true,
        };
        if (dialog.ShowDialog(owner) != DialogResult.OK) return null;
        try
        {
            File.WriteAllText(dialog.FileName, text, new UTF8Encoding(true));
            _lastSaved = dialog.FileName;
            return (true, $"Downloaded as \"{Path.GetFileName(dialog.FileName)}\". Read it first, then share it however you like.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (false, $"Diff couldn't save the report there: {e.Message}");
        }
    }

    /// <summary>Opens the report just saved, in Notepad, so the tester can read it.</summary>
    public static void OpenLast()
    {
        if (_lastSaved is not null && File.Exists(_lastSaved))
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "notepad.exe"), $"\"{_lastSaved}\"") { UseShellExecute = false });
    }

    public static string Build()
    {
        var s = new StringBuilder();
        void Line(string t = "") => s.AppendLine(t);
        void Head(string t) { Line(); Line(t.ToUpperInvariant()); Line(new string('-', t.Length)); }

        var data = JsonNode.Parse(AppData.BuildJson()) as JsonObject;
        string Str(JsonNode? n) => n?.GetValueKind() == System.Text.Json.JsonValueKind.String ? n.GetValue<string>() : n?.ToJsonString() ?? "";

        Line("DIFF TEST REPORT");
        Line($"Made {DateTime.Now.ToString("d MMM yyyy, HH:mm", Inv)} by Diff {typeof(TesterReport).Assembly.GetName().Version?.ToString(3)}.");
        Line("Please read it before sending. It lists your updates and some apps by name, and your PC's hardware.");
        Line("It has no user names, file names, serial numbers or your PC's name. Nothing is sent unless you email it yourself.");

        Head("This PC");
        try
        {
            var w = SystemInfo.GetWindows();
            Line($"Windows: {w.Name} {w.DisplayVersion} (build {w.Build})");
        }
        catch (Exception e) when (e is InvalidOperationException or UnauthorizedAccessException) { }
        bool battery = PowerSettings.HasBattery();
        Line($"Kind: {(battery ? "laptop or tablet (has a battery)" : "desktop (no battery)")}");
        try { foreach (var g in SystemInfo.GetGraphicsCards()) Line($"Graphics card: {g.Name}, driver {g.FriendlyVersion ?? g.DriverVersion}"); }
        catch (Exception e) when (e is InvalidOperationException or UnauthorizedAccessException) { }
        Line($"Processors: {Environment.ProcessorCount} threads");
        if (data?["service"] is JsonObject svc)
            Line($"Diff's service: {Str(svc["state"])}; uses {Str(svc["processor"])} of the processor, {Str(svc["memory"])} of memory at most; {Str(svc["updatesRecorded"])} updates recorded.");

        if (data?["pc"] is JsonObject pc)
        {
            Head("PC score");
            Line($"{Str(pc["score"])} out of 100: {Str(pc["headline"])}. {Str(pc["summary"])}");
        }

        if (data?["power"] is JsonObject power)
        {
            Head("Power and battery");
            if (power["battery"] is JsonObject b)
            {
                Line($"Battery health: {Str(b["health"])} (holds {Str(b["full"])}, {Str(b["design"])} when new); cycles: {Str(b["cycles"])}");
                if (b["capacityChange"] is JsonNode cc) Line(Str(cc));
                foreach (var d in b["days"]?.AsArray() ?? [])
                    Line($"  {Str(d?["label"])}: in use on battery {Str(d?["inUse"])} W for {Str(d?["inUseHours"])} h; asleep {Str(d?["asleep"])} W for {Str(d?["asleepHours"])} h");
            }
            if (power["gpu"] is JsonObject g)
            {
                Line($"Graphics card now: {Str(g["now"])}, {Str(g["busy"])}% busy; at idle over 30 days: {Str(g["idleAverage"])}");
                foreach (var d in g["days"]?.AsArray() ?? []) Line($"  {Str(d?["label"])}: {Str(d?["value"])} W at idle ({Str(d?["samples"])} reading{(Str(d?["samples"]) == "1" ? "" : "s")})");
                foreach (var d in g["drivers"]?.AsArray() ?? []) Line($"  Graphics driver {Str(d?["version"])} installed {Str(d?["label"])}");
            }
            foreach (var d in power["memory"]?.AsArray() ?? []) Line($"Memory used by all apps, {Str(d?["label"])}: {Str(d?["value"])} GB");
            if (power["sleep"] is JsonObject sl)
            {
                Line($"Woke from sleep {Str(sl["count"])} times in 30 days ({Str(sl["nights"])} between midnight and 6).");
                foreach (var x in sl["sources"]?.AsArray() ?? []) Line($"  {Str(x?["source"])}: {Str(x?["count"])}");
            }
            if (power["settings"] is JsonObject st)
            {
                Line($"Power plan: {Str(st["plan"])}; mode: {Str(st["mode"])}; hibernation: {Str(st["hibernate"])}; fast start-up: {Str(st["fastStartup"])}");
                foreach (var r in st["rows"]?.AsArray() ?? []) Line($"  {Str(r?["name"])}: {Str(r?["value"])}");
            }
            foreach (var c in power["changes"]?.AsArray() ?? []) Line($"Changed {Str(c?["date"])}: {Str(c?["sentence"])}");
        }

        Head("Updates, last 30 days");
        var since = DateTime.Now.Date.AddDays(-30).ToString("yyyy-MM-dd", Inv);
        foreach (var u in data?["updates"]?.AsArray() ?? [])
        {
            if (string.CompareOrdinal(Str(u?["day"]), since) < 0) continue;
            string score = u?["score"] is JsonNode sc ? $"{Str(sc)}/10" : "no score";
            Line($"{Str(u?["whenLong"])}  {Str(u?["kind"])}: {Str(u?["name"])} {Str(u?["versions"])}  [{score}, {Str(u?["level"])}]");
            string headline = Str(u?["story"]?["headline"]), verdict = Str(u?["verdict"]);
            Line("  " + (verdict.StartsWith(headline, StringComparison.Ordinal) ? verdict : $"{headline}. {verdict}"));
            foreach (var p in u?["parts"]?.AsArray() ?? [])
                if (p?["Score"] is JsonNode ps) Line($"  {Str(p?["Name"])}: {Str(ps)}/5, {Str(p?["Detail"])}");
            foreach (var l in u?["power"]?["lines"]?.AsArray() ?? [])
                Line($"  {Str(l?["what"])}: {Str(l?["before"])} before, {Str(l?["after"])} since ({Str(l?["change"])})");
        }

        Head("Apps that stand out");
        foreach (var a in (data?["apps"]?["list"]?.AsArray() ?? []).Where(a => a?["headline"] is not null).Take(10))
            Line($"{Str(a?["headline"])}");

        Head("Diff's own problems (its log, last 30 days)");
        int n = 0;
        foreach (string l in LogProblems()) { Line(l); n++; }
        if (n == 0) Line("None recorded.");
        return s.ToString();
    }

    /// <summary>Lines from the service's log where something didn't work, cleaned of names and folders.</summary>
    private static IEnumerable<string> LogProblems()
    {
        string log = RigDiff.Service.ServicePaths.LogFile;
        if (!File.Exists(log)) return [];
        try
        {
            var cut = DateTime.Now.AddDays(-30).ToString("yyyy-MM-dd", Inv);
            string[] words = ["could not", "couldn't", "error", "failed", "exception", "not found", "denied"];
            return File.ReadLines(log)
                .Where(l => l.Length > 10 && string.CompareOrdinal(l[..10], cut) >= 0 && !l.Contains("New update:", StringComparison.Ordinal) && words.Any(w => l.Contains(w, StringComparison.OrdinalIgnoreCase)))
                .Select(Privacy.Scrub).TakeLast(40).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }
}
