using System.Text.Json;

namespace RigDiff.Core;

/// <summary>
/// What's usual for one app on this PC, from Windows' own history (before today).
/// "Typical" = the middle value (median), so one unusual day or hour doesn't distort it.
/// </summary>
/// <param name="DaysSeen">Days the app ran in the period.</param>
/// <param name="DayWritten">Typical drive writes on a day it ran.</param>
/// <param name="HourWritten">Typical drive writes in an hour it ran.</param>
/// <param name="HourWrittenHigh">A busy hour for this app (9 in 10 hours are below this).</param>
public sealed record AppUsual(
    string App,
    int DaysSeen,
    long DayWritten,
    long DayRead,
    long DaySent,
    long DayReceived,
    int HoursSeen,
    long HourWritten,
    long HourWrittenHigh);

/// <summary>Every app's usual behaviour, built from Windows' history and kept in a small local file.</summary>
public sealed record Baseline(
    int FormatVersion,
    DateTime Built,
    DateTime CoversFrom,
    DateTime CoversTo,
    IReadOnlyList<AppUsual> Apps)
{
    public const int CurrentFormat = 1;

    public AppUsual? For(string app) =>
        Apps.FirstOrDefault(a => a.App.Equals(app, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Builds and keeps each app's "usual", so RigDiff can compare "now" with "before" from the first minute
/// after an update (founder's rule: results must be meaningful immediately, not only after days).
///
/// Reading Windows' history makes a ~46 MB temporary copy, so it's done at most once a day (founder's
/// decision, Dec 2, 2026); the result is a small file (AppData\Local\RigDiff\baseline.json) used by
/// every scan in between. Needs administrator rights to refresh; without them the last saved one is used.
/// </summary>
public static class BaselineStore
{
    public static readonly TimeSpan RefreshAfter = TimeSpan.FromHours(24);
    public const int HistoryDays = 30;

    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RigDiff", "baseline.json");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    /// <summary>
    /// The baseline to use now. Refreshes it from Windows' history if it's missing or over a day old
    /// and RigDiff is running as administrator. <paramref name="note"/> says, in plain words, where it came from.
    /// </summary>
    public static Baseline? GetOrRefresh(out string note, bool forceRefresh = false)
    {
        var saved = Load();
        bool fresh = saved is not null && DateTime.Now - saved.Built < RefreshAfter;
        if (fresh && !forceRefresh)
        {
            note = $"Usual behaviour per app: from Windows' own history, {Span(saved!)} (updated {Ago(saved!.Built)}).";
            return saved;
        }

        if (SrumReader.IsAdmin)
        {
            try
            {
                var history = SrumReader.Read(DateTime.Now.Date.AddDays(-HistoryDays));
                var built = Build(history);
                Save(built);
                note = $"Usual behaviour per app: from Windows' own history, {Span(built)} (just updated; " +
                       $"read in {history.TimeTaken.TotalSeconds:0.0} s, temporary copy of {Format.Size(history.CopySizeBytes)} deleted).";
                return built;
            }
            catch (Exception e)
            {
                note = $"Could not read Windows' history ({e.Message}).";
                if (saved is not null) note += $" Using the one from {Ago(saved.Built)}.";
                return saved;
            }
        }

        if (saved is not null)
        {
            note = $"Usual behaviour per app: from Windows' own history, {Span(saved)} (from {Ago(saved.Built)}; " +
                   "run RigDiff as administrator to update it).";
            return saved;
        }
        note = "Usual behaviour per app: not available yet. Run RigDiff once as administrator so it can read Windows' own history.";
        return null;
    }

    /// <summary>Turns Windows' hourly records into each app's usual day and usual hour (records from today are left out).</summary>
    public static Baseline Build(SrumHistory history)
    {
        var today = DateTime.Now.Date;
        var apps = history.Apps.Where(a => a.When < today).ToList();
        var net = history.Network.Where(n => n.When < today).ToList();

        var netByAppDay = net
            .GroupBy(n => (App: n.App.ToLowerInvariant(), n.When.Date))
            .ToDictionary(g => g.Key, g => (Sent: g.Sum(n => n.BytesSent), Received: g.Sum(n => n.BytesReceived)));

        var usual = new List<AppUsual>();
        foreach (var app in apps.GroupBy(a => a.App, StringComparer.OrdinalIgnoreCase))
        {
            var days = app.GroupBy(a => a.When.Date).Select(d => (
                Day: d.Key,
                Written: d.Sum(a => a.BytesWritten),
                Read: d.Sum(a => a.BytesRead))).ToList();
            var hours = app.GroupBy(a => new DateTime(a.When.Year, a.When.Month, a.When.Day, a.When.Hour, 0, 0))
                .Select(h => h.Sum(a => a.BytesWritten)).ToList();
            string key = app.Key.ToLowerInvariant();
            var sent = days.Select(d => netByAppDay.TryGetValue((key, d.Day), out var v) ? v.Sent : 0).ToList();
            var received = days.Select(d => netByAppDay.TryGetValue((key, d.Day), out var v) ? v.Received : 0).ToList();

            usual.Add(new AppUsual(app.Key, days.Count,
                Median(days.Select(d => d.Written)), Median(days.Select(d => d.Read)),
                Median(sent), Median(received),
                hours.Count, Median(hours), Percentile(hours, 0.9)));
        }

        DateTime from = apps.Count > 0 ? apps.Min(a => a.When) : today;
        DateTime to = apps.Count > 0 ? apps.Max(a => a.When) : today;
        return new Baseline(Baseline.CurrentFormat, DateTime.Now, from, to,
            usual.OrderByDescending(u => u.DayWritten).ToList());
    }

    /// <summary>Rebuilds and saves the baseline from history that was just read (so another read isn't needed today).</summary>
    public static Baseline UpdateFrom(SrumHistory history)
    {
        var built = Build(history);
        Save(built);
        return built;
    }

    public static Baseline? Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            var b = JsonSerializer.Deserialize<Baseline>(File.ReadAllText(FilePath));
            return b?.FormatVersion == Baseline.CurrentFormat ? b : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private static void Save(Baseline baseline)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(baseline, Json));
    }

    private static long Median(IEnumerable<long> values) => Percentile(values.ToList(), 0.5);

    private static long Percentile(List<long> values, double share)
    {
        if (values.Count == 0) return 0;
        values.Sort();
        int index = (int)Math.Round(share * (values.Count - 1));
        return values[index];
    }

    private static string Span(Baseline b) =>
        $"{b.CoversFrom.ToString("d MMM", System.Globalization.CultureInfo.InvariantCulture)} to " +
        $"{b.CoversTo.ToString("d MMM", System.Globalization.CultureInfo.InvariantCulture)} " +
        $"({Math.Max(1, (b.CoversTo.Date - b.CoversFrom.Date).Days + 1)} days)";

    private static string Ago(DateTime t)
    {
        var age = DateTime.Now - t;
        return age.TotalMinutes < 2 ? "just now"
            : age.TotalHours < 1 ? $"{age.TotalMinutes:0} minutes ago"
            : age.TotalHours < 48 ? $"{age.TotalHours:0} hours ago"
            : $"{age.TotalDays:0} days ago";
    }
}
