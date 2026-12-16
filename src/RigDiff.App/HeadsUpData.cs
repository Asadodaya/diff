using RigDiff.Core;

namespace RigDiff.App;

/// <summary>
/// Heads-up for the app (level 1): known problems from named sources that apply to this PC, plus Diff's own
/// checks of waiting updates. Sent separately from the rest, because reading Windows Update's list takes a second.
/// </summary>
internal static class HeadsUpData
{
    public static string BuildJson()
    {
        string? nvidia = null;
        try
        {
            if (File.Exists(Database.DefaultPath))
            {
                using var db = new Database(readOnly: true);
                nvidia = db.LatestSnapshot()?.GpuLimits?.FirstOrDefault()?.DriverVersion;
            }
        }
        catch (Microsoft.Data.Sqlite.SqliteException) { }

        var pc = HeadsUp.ReadFacts(nvidia);
        var items = HeadsUp.Check(pc);
        return System.Text.Json.JsonSerializer.Serialize(new
        {
            kind = "headsUp",
            items = items.Select(i => new { i.Id, i.Level, i.Title, i.Sentence, i.Found, i.Advice, i.Source, i.SourceUrl, i.Status, i.About, i.Affects }),
            summary = items.Count == 0
                ? $"Checked against {HeadsUp.KnownProblemCount} known problems from Microsoft (list of {HeadsUp.ListDate}) and the {pc.Waiting.Count} updates waiting in Windows Update: nothing affects this PC."
                : $"Checked against {HeadsUp.KnownProblemCount} known problems from Microsoft (list of {HeadsUp.ListDate}) and the {pc.Waiting.Count} updates waiting in Windows Update.",
        }, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
    }
}
