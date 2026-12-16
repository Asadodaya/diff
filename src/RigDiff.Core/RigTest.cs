using System.Text.Json;

namespace RigDiff.Core;

/// <summary>One update's share of the latest rig test: what its own apps did during those 10 minutes.</summary>
public sealed record RigTestShare(long UpdateId, DateTime At, double Minutes, string Level, string Headline);

/// <summary>
/// "Test my rig" (founder, Dec 16, 2026): the 10-minute measurement of every app also feeds each watched update's "Now",
/// with only that update's own apps' share. Kept for the latest test only, in the person's own Diff folder.
/// </summary>
public static class RigTest
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static string File { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RigDiff", "rig-test.json");

    public static List<RigTestShare> Load()
    {
        try { return JsonSerializer.Deserialize<List<RigTestShare>>(System.IO.File.ReadAllText(File), Json) ?? []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { return []; }
    }

    public static void Save(IEnumerable<RigTestShare> shares)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(File)!);
        System.IO.File.WriteAllText(File, JsonSerializer.Serialize(shares, Json));
    }

    /// <summary>Each update still in its 7-day watch gets its own apps' share; updates whose apps Diff can't tell are left out.</summary>
    public static List<RigTestShare> Shares(Database db, MeasurementResult measured, DateTime at, Baseline? baseline)
    {
        var shares = new List<RigTestShare>();
        // Only each app's newest update: the test measured the version running now, not ones it replaced.
        var newest = db.UpdatesSince(DateTime.Now.Date.AddDays(-Scoring.WatchDays - 1))
            .GroupBy(s => (s.Update.Kind, Format.NameWithoutVersion(s.Update.Name, s.Update.ToVersion)))
            .Select(g => g.OrderByDescending(s => s.Update.When).First());
        foreach (var s in newest)
        {
            var u = s.Update;
            if (!u.Succeeded || s.SeenAt - u.When > TimeSpan.FromHours(6) || u.When > at) continue;
            var own = SpeedUp.OwnApps(u, db.ImpactFor(s.Id).Where(i => i.Related).Select(i => i.App.App), measured);
            if (own.Count == 0) continue;
            var (level, headline) = SpeedUp.ShareOf(measured, own, baseline);
            shares.Add(new RigTestShare(s.Id, at, Math.Round(measured.Duration.TotalMinutes, 1), level, headline));
        }
        return shares;
    }
}
