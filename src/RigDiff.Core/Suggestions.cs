namespace RigDiff.Core;

/// <summary>What Diff suggests for one update, with plain steps the person can follow.</summary>
/// <param name="Action">"keep", "watch", "wait", "skip" or "go-back".</param>
/// <param name="Headline">One short line, e.g. "Go back to 621.40 and skip this version".</param>
/// <param name="Why">Why, in plain words with the numbers that led to it.</param>
/// <param name="Steps">What to do, step by step. Diff never does these itself.</param>
public sealed record Suggestion(string Action, string Headline, string Why, IReadOnlyList<string> Steps);

/// <summary>
/// Step 10 (founder, Dec 7, 2026): Diff only suggests "wait" or "skip this version" (and, for a bad installed
/// update, going back to the previous version), with plain steps. It never rolls back, hides or blocks an update
/// itself, and never suggests removing a security fix. Diff is quiet: nothing to say means no suggestion.
/// Wording is a draft for the founder.
/// </summary>
public static class Suggestions
{
    public const string OnlySuggests = "Diff only suggests: it doesn't change anything on your PC itself.";

    /// <param name="level">The update's level on the Updates screen: "ok", "watch", "bad" or "none".</param>
    /// <param name="reason">Why it's flagged (the score's reason or the verdict), in plain words.</param>
    /// <param name="replacedBy">A newer version of the same thing installed since, if any.</param>
    public static Suggestion? For(UpdateEvent u, string level, double? score, string? stage, string? reason, bool securityFix,
        string? replacedBy = null)
    {
        if (!u.Succeeded || level is "none" || score is null) return null; // nothing measured: nothing to suggest
        string why = reason ?? "";
        if (replacedBy is not null && level != "ok")
            return new Suggestion("keep", $"Already replaced by {replacedBy}",
                $"{why} A newer version is installed since; look at that update for how it's doing now.", []);
        bool final = stage == "Final";

        if (level == "ok")
            return new Suggestion("keep", "Keep it", $"It scores {score:0.#} out of 10 against your PC's own history: nothing stands out.", []);

        if (securityFix)
            return new Suggestion("keep", "Keep it: it's a security fix",
                $"{why} Security fixes protect your PC, so Diff doesn't suggest removing them.",
                ["Wait for Microsoft's next update, which may fix this. Diff will check it the same way.",
                 "If something on the PC stops working, look for a Heads-up from Microsoft at the top of the Updates screen."]);

        if (level == "watch")
            return new Suggestion("watch", final ? "Keep an eye on it" : "Keep it for now; Diff is still watching", why,
                final
                    ? ["Nothing to do unless it bothers you (slower PC, a busy drive, a fan running more).",
                       "When the next version comes out, Diff will compare it with this one."]
                    : [$"Diff checks for up to {Scoring.WatchDays} days after an update. The final score comes then."]);

        // "bad": a real problem, measured on this PC.
        string from = u.FromVersion is { Length: > 0 } f ? f : "the previous version";
        return u.Kind switch
        {
            UpdateKind.Driver => new Suggestion("go-back", $"Go back to {from} and skip this version", why,
                [$"Open Device Manager (right-click the Start button > Device Manager), find {u.Name}, right-click it > Properties > Driver > Roll Back Driver.",
                 $"If Roll Back Driver is greyed out: download version {from} from the maker's website and install it.",
                 "Skip this version: when Windows Update offers it again, leave it unticked (Advanced options > Optional updates).",
                 "Wait for the next version; Diff will check it the same way."]),
            UpdateKind.Windows => new Suggestion("go-back", "Remove this update and wait for the next one", why,
                ["Settings > Windows Update > Update history > Uninstall updates, then pick this update.",
                 "Settings > Windows Update > Pause updates for 1 week, so it doesn't come straight back.",
                 "Wait for Microsoft's next update; Diff will check it the same way."]),
            UpdateKind.StoreApp => new Suggestion("wait", "Wait for the next version",
                why + " Store apps can't go back to an older version.",
                ["Settings > Apps > Installed apps > the app's ⋯ menu > Advanced options > Repair (keeps your data). If that doesn't help, Reset.",
                 "If you don't need the app, close it or stop it from starting with Windows (Settings > Apps > Startup).",
                 "The app's next version will be checked the same way."]),
            UpdateKind.Firmware => new Suggestion("wait", "Check the board maker's website",
                why + " Going back to an older BIOS can be risky, so Diff doesn't suggest it.",
                ["Look on the motherboard maker's support page for a newer BIOS or notes about this version.",
                 "Only change the BIOS by the maker's own instructions."]),
            _ => new Suggestion("go-back", "Check for a newer version, or go back to the previous one", why,
                ["Look for an update inside the app (often under Help or Settings).",
                 $"If the problem stays: uninstall it (Settings > Apps > Installed apps) and install version {from} from the maker's website.",
                 "Skip this version: turn off the app's automatic updates until a newer one is out, if it has that option."]),
        };
    }
}
