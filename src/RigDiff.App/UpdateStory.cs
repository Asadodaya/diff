using System.Globalization;
using System.Text.RegularExpressions;
using RigDiff.Core;

namespace RigDiff.App;

/// <summary>
/// The Updates screen's short headline, one explaining sentence and before/after chart for one update
/// (the Windows-style screens, approved by the founder on Dec 14, 2026). States what was measured; never guesses the cause.
/// </summary>
internal sealed partial record UpdateStory(string Headline, string Body, string? ChartTitle, IReadOnlyList<UpdateStory.Bar> Chart, bool CameDown)
{
    /// <param name="Value">Bytes an hour.</param>
    public sealed record Bar(string Label, double Value, string Text, string Note, bool Bad);

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private const double Little = 1.25, More = 1.5, Back = 2;

    public static UpdateStory For(UpdateEvent u, IReadOnlyList<AppBeforeAfter> related, UpdateScores.Result? result,
        string level, string verdict, bool beforeWatching)
    {
        if (!u.Succeeded) return new("This update didn't install", "Windows recorded this install as failed.", null, [], false);

        var score = result?.Score;
        var writes = score?.Parts.FirstOrDefault(p => p.Name == "Drive writes");
        // An early warning that counted against this update: "Discord.exe writes about 648.6 MB an hour ... Usually about 62.1 MB ..."
        var spike = writes?.Score <= Scoring.BadPart && Early().Match(writes.Detail) is { Success: true } m ? m : null;
        double early = spike is null ? 0 : Bytes(spike.Groups[2].Value, spike.Groups[3].Value);
        double usual = spike is { } s && s.Groups[4].Success ? Bytes(s.Groups[4].Value, s.Groups[5].Value) : 0;

        // The app the chart shows: the one that spiked, else the update's own app that writes most now.
        var comparable = related.Where(r => r.BeforeHours > 0 && r.AfterHours > 0 && r.Times is not null).ToList();
        var app = (spike is null ? null : comparable.FirstOrDefault(r => r.App.Equals(spike.Groups[1].Value, StringComparison.OrdinalIgnoreCase)))
            ?? (spike is null ? comparable.OrderByDescending(r => r.AfterPerHour).FirstOrDefault() : null);

        var bars = new List<Bar>();
        if (app is not null && Math.Max(app.AfterPerHour, Math.Max(app.BeforePerHour, early)) >= Format.MB)
        {
            bars.Add(new Bar("Before", app.BeforePerHour, Size(app.BeforePerHour), "7 days before", false));
            if (spike is not null) bars.Add(new Bar("Right after", early, Size(early), "Diff's early check", true));
            bars.Add(new Bar("Since", app.AfterPerHour, Size(app.AfterPerHour), $"{app.AfterHours} hour{(app.AfterHours == 1 ? "" : "s")} of use",
                app.Times >= 10 && app.AfterPerHour >= 100 * Format.MB));
        }
        string? title = bars.Count == 0 ? null : $"Drive writes an hour, {app!.App}";
        string history = result?.History ?? "";
        UpdateStory Say(string headline, string body, bool down = false) => new(headline, body.Trim(), title, bars, down);

        if (spike is not null)
        {
            string name = u.Kind is UpdateKind.DesktopApp or UpdateKind.StoreApp ? Format.NameWithoutVersion(u.Name, u.ToVersion) : spike.Groups[1].Value;
            string times = usual > 0 ? $"{X(early / usual)}× more than usual" : $"about {Size(early)} an hour";
            if (app?.Times < Back)
                return Say("Spiked after the update, then came down",
                    $"{name} wrote {times} to your drives right after this update. Over the {app.AfterHours} hours it has run since, " +
                    (app.Times <= Little ? "that's back to about its usual." : $"that's down to {X(app.Times!.Value)}×."), true);
            return Say("Writes far more to your drives", writes!.Detail);
        }

        bool flagged = level is "bad" or "watch";
        var worst = score?.Parts.Where(p => p.Score is not null).OrderBy(p => p.Score).FirstOrDefault();
        if (flagged && worst?.Name is "Hardware limits" && worst.Score <= Scoring.WatchPart)
            return Say("Lowered your hardware's limits", worst.Detail);
        if (app is { Times: double t } && app.AfterPerHour >= UpdateImpact.ChangeMinPerHour && t >= More)
            return Say($"Writes {X(t)}× more to your drives", (flagged ? "" : "Nothing alarming, but more than before. ") + history);
        if (flagged && score?.Suspect == true && worst is not null)
            return Say(worst.Name switch
            {
                "Space used" => "Takes a lot of drive space",
                "Memory" => "Uses more memory than before",
                "Processor" => "Uses more of the processor than before",
                _ => "Worth a look",
            }, score.Reason ?? verdict);
        if (flagged) return Say("Something changed after this update", verdict);
        if (beforeWatching && bars.Count == 0)
            return Say("No before and after for this one", "It was installed before Diff was running, or Windows didn't record the time.");
        if (bars.Count > 0)
            return Say(app!.Times <= 1 / More ? "Writes less to your drives than before" : "About the same as before", history);
        return Say("Nothing alarming so far", score?.Score is null ? "Diff needs a few hours of records before it can score it." : history);
    }

    private static string Size(double bytes) => bytes >= 1000 * Format.MB ? $"{bytes / 1024 / Format.MB:0.#} GB" : $"{bytes / Format.MB:0.#} MB";
    private static string X(double times) => times.ToString(times >= 10 ? "0" : "0.#", Inv);

    private static double Bytes(string number, string unit) =>
        double.Parse(number.Replace(",", ""), Inv) * (unit switch { "KB" => 1024, "MB" => Format.MB, "GB" => 1024d * Format.MB, "TB" => 1024d * 1024 * Format.MB, _ => 1 });

    [GeneratedRegex(@"^(.+?) writes about ([\d.,]+) (KB|MB|GB|TB) an hour(?:.*? Usually about ([\d.,]+) (KB|MB|GB|TB) an hour)?")]
    private static partial Regex Early();
}
