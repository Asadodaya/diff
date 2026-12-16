using System.Diagnostics.Eventing.Reader;
using System.Text.RegularExpressions;

namespace RigDiff.Core;

/// <summary>One Windows Update install attempt, as Windows recorded it.</summary>
/// <param name="IsStoreApp">True for Microsoft Store app updates (titles like "9NMPJ99VJBWV-Microsoft.YourPhone").</param>
/// <param name="Title">The update's name. For Store apps, the app's package name without the Store code.</param>
public sealed record WindowsUpdateEntry(DateTime When, string Title, bool Succeeded, bool IsStoreApp);

/// <summary>Windows Update installs, with Microsoft Defender's frequent definition updates grouped.</summary>
public sealed record WindowsUpdateSummary(
    IReadOnlyList<WindowsUpdateEntry> Updates,
    int DefenderDefinitionCount,
    DateTime? DefenderLatest);

/// <summary>
/// Reads which Windows updates were installed, from the System event log
/// (source "Microsoft-Windows-WindowsUpdateClient": 19 = installed, 20 = failed). Read-only.
/// </summary>
public static partial class UpdateHistory
{
    public static WindowsUpdateSummary GetWindowsUpdates(DateTime since)
    {
        var updates = new List<WindowsUpdateEntry>();
        int defenderCount = 0;
        DateTime? defenderLatest = null;

        long ms = Math.Max(0, (long)(DateTime.Now - since).TotalMilliseconds);
        string query = "*[System[Provider[@Name='Microsoft-Windows-WindowsUpdateClient'] " +
                       $"and (EventID=19 or EventID=20) and TimeCreated[timediff(@SystemTime) <= {ms}]]]";

        using var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName, query));
        for (EventRecord? record = reader.ReadEvent(); record is not null; record = reader.ReadEvent())
        {
            using (record)
            {
                if (record.TimeCreated is not DateTime when) continue;
                bool ok = record.Id == 19;
                string title = TitleOf(record) ?? "(unnamed update)";

                if (ok && title.Contains("Security Intelligence Update", StringComparison.OrdinalIgnoreCase))
                {
                    defenderCount++;
                    if (defenderLatest is null || when > defenderLatest) defenderLatest = when;
                    continue;
                }
                var store = StoreAppRegex().Match(title);
                updates.Add(store.Success
                    ? new WindowsUpdateEntry(when, store.Groups[1].Value.Trim(), ok, IsStoreApp: true)
                    : new WindowsUpdateEntry(when, title, ok, IsStoreApp: false));
            }
        }

        updates.Sort((a, b) => b.When.CompareTo(a.When)); // newest first
        return new WindowsUpdateSummary(updates, defenderCount, defenderLatest);
    }

    /// <summary>
    /// Windows updates that started installing but haven't finished yet (e.g. a monthly update prepared in the
    /// background before its restart, which can write a lot to the drives meanwhile). Newest first.
    /// </summary>
    /// <param name="asOf">Look at the log as it was at this time (for checking past cases); default now.</param>
    public static IReadOnlyList<WindowsUpdateEntry> StillInstalling(DateTime since, DateTime? asOf = null)
    {
        long ms = Math.Max(0, (long)(DateTime.Now - since).TotalMilliseconds);
        string query = "*[System[Provider[@Name='Microsoft-Windows-WindowsUpdateClient'] " +
                       $"and (EventID=43 or EventID=19 or EventID=20) and TimeCreated[timediff(@SystemTime) <= {ms}]]]";
        var started = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        var finished = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName, query));
            for (EventRecord? record = reader.ReadEvent(); record is not null; record = reader.ReadEvent())
            {
                using (record)
                {
                    if (record.TimeCreated is not DateTime when || when > (asOf ?? DateTime.MaxValue) || TitleOf(record) is not string title) continue;
                    var into = record.Id == 43 ? started : finished;
                    if (!into.TryGetValue(title, out var t) || when > t) into[title] = when;
                }
            }
        }
        catch (EventLogException) { return []; }
        return started
            .Where(s => !finished.TryGetValue(s.Key, out var f) || f < s.Value)
            .Where(s => !StoreAppRegex().IsMatch(s.Key))
            .OrderByDescending(s => s.Value)
            .Select(s => new WindowsUpdateEntry(s.Value, s.Key, false, IsStoreApp: false))
            .ToList();
    }

    private static string? TitleOf(EventRecord record)
    {
        string? message = null;
        try { message = record.FormatDescription(); } catch (EventLogException) { }
        if (message is not null)
        {
            var m = UpdateTitleRegex().Match(message);
            if (m.Success) return m.Groups[1].Value.Trim().TrimEnd('.');
        }
        // Fallback: the event's own fields (title is the first text field that isn't a code).
        return record.Properties
            .Select(p => p.Value?.ToString())
            .FirstOrDefault(v => v is { Length: > 12 } && !v.StartsWith("0x") && !Guid.TryParse(v, out _));
    }

    // "...installed the following update: TITLE" / "...the following update with error 0x...: TITLE"
    [GeneratedRegex(@"following update(?: with error \S+)?:\s*(.+)", RegexOptions.Singleline)]
    private static partial Regex UpdateTitleRegex();

    // Store app updates: 12-character Store code, a dash, then the package name.
    [GeneratedRegex(@"^[0-9A-Z]{12}-(.+)$")]
    private static partial Regex StoreAppRegex();
}
