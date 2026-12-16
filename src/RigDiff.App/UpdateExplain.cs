using System.Globalization;
using RigDiff.Core;

namespace RigDiff.App;

/// <summary>
/// For anything Diff flags (failed, a problem, worth watching): what it is, what it usually does on this PC,
/// how it affects the person and what they can do (founder, Dec 15, 2026; shown under "All the details").
/// Each part comes from Windows' own records or Diff's measurements, and says where from. Never a guess at the cause.
/// </summary>
internal static class UpdateExplain
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;


    public static Explanation? For(UpdateEvent u, string level, string verdict, bool suspect, IReadOnlyList<AppBeforeAfter> related,
        Suggestion? suggestion, IReadOnlyList<Database.StoredUpdate> stored, Baseline? baseline)
    {
        if (u.Succeeded && level is not ("bad" or "watch") && !suspect) return null;
        string name = Format.NameWithoutVersion(u.Name, u.ToVersion);
        var (what, source) = WhatItIs(u, name);

        // What it usually does on this PC: measured, before the update.
        var usually = new List<string>();
        foreach (var r in related.Where(r => r.BeforeHours > 0).OrderByDescending(r => r.BeforeHours).Take(2))
            usually.Add($"In the 7 days before the update, {r.App} ran {Hours(r.BeforeHours)} and wrote about {Format.Size(r.BeforePerHour)} an hour to your drives (Windows' records).");
        if (usually.Count == 0)
            foreach (var r in related.Take(2))
                if (baseline?.For(r.App) is { HoursSeen: > 0 } b)
                    usually.Add($"On your PC, {r.App} usually writes about {Format.Size(b.HourWritten)} an hour, over {b.DaysSeen} days of Windows' records.");

        var affects = new List<string>();
        string todo;
        var steps = new List<string>();
        string? stepsLead = null;
        if (!u.Succeeded)
        {
            var later = stored.Select(s => s.Update).Where(o => o.Succeeded && o.When > u.When && o.Kind == u.Kind
                && Format.NameWithoutVersion(o.Name, o.ToVersion) == name).OrderBy(o => o.When).FirstOrDefault();
            bool security = Scoring.IsSecurityFix(u) || u.Name.Contains("Security", StringComparison.OrdinalIgnoreCase);
            affects.Add("It didn't install, so nothing on your PC changed because of it.");
            if (u.Attempts > 1)
                affects.Add($"Windows tried {u.Attempts} times (first on {(u.FirstAttempt ?? u.When).ToString("d MMMM", Inv)}, latest on {u.When.ToString("d MMMM 'at' HH:mm", Inv)}).");
            if (u.Kind == UpdateKind.StoreApp && u.Package is { } package && ItemFactsReader.InstallErrorFor(package) is { } error)
                affects.Add($"Windows' reason, recorded {error.When.ToString("d MMMM 'at' HH:mm", Inv)} (error {error.Code}): \"{error.Text}\"");
            if (u.FromVersion is not null) affects.Add($"You keep the version you had, {u.FromVersion}.");
            if (security && later is null) affects.Add("Until it installs, the fixes in it aren't on your PC.");

            if (later is not null) todo = $"Nothing to do: it installed later, on {later.When.ToString("d MMMM", Inv)}.";
            else if (security)
            {
                todo = "Windows retries on its own. If it still fails in a few days, retry it yourself.";
                steps.AddRange(["Restart the PC first; some updates need that to finish what was started.",
                    "Then Settings > Windows Update > Check for updates (or Retry next to it).",
                    "If it keeps failing, look at the top of Diff's Updates screen for a Heads-up about this update."]);
            }
            else todo = u.Kind switch
            {
                UpdateKind.Driver => "Nothing to worry about: the driver you had stays in use. Windows Update or the maker's app will offer it again.",
                _ => "Nothing to worry about, and nothing for you to do: Windows keeps retrying on its own. Diff shows it here when it installs.",
            };
        }
        else
        {
            affects.Add(verdict);
            foreach (var part in Parts(verdict)) affects.Add(part);
            todo = suggestion is null ? "Nothing to do yet: Diff keeps checking." : suggestion.Headline + (suggestion.Headline.EndsWith('.') ? "" : ".");
            if (suggestion is { Action: "keep" } && suggestion.Headline.StartsWith("Already replaced", StringComparison.Ordinal))
                todo += " Look at that update for how it's doing now.";
            if (suggestion is not null) steps.AddRange(suggestion.Steps);
            // "Nothing for now, as it's coming down": the steps stay at hand, for if it climbs again.
            if (suggestion is { Action: "watch" } && steps.Count > 0 && suggestion.Headline.Contains("coming down")) stepsLead = "If it climbs again:";
        }
        return new Explanation(what, source, usually, affects, todo, steps, stepsLead);
    }

    /// <summary>What it is, read from Windows; for Windows updates, what that kind of update is (by Microsoft's own title).</summary>
    private static (string What, string? Source) WhatItIs(UpdateEvent u, string name)
    {
        ItemFacts? facts = u.Kind switch
        {
            UpdateKind.StoreApp => u.Package is { } p ? ItemFactsReader.StorePackage(p, u.ToVersion) : null,
            UpdateKind.DesktopApp => ItemFactsReader.DesktopApp(name),
            UpdateKind.Driver => ItemFactsReader.Driver(name),
            _ => null,
        };
        if (u.Kind == UpdateKind.Windows) return (WindowsKind(u.Name), "the update's title, as Microsoft names it");
        if (u.Kind == UpdateKind.Firmware) return ("Your motherboard's BIOS: the built-in program that starts the PC before Windows and holds its hardware settings.", null);

        var parts = new List<string>();
        string display = facts?.DisplayName ?? name;
        parts.Add(facts?.Publisher is { } pub ? $"{display}, by {pub.TrimEnd('.')}." : $"{display}.");
        if (facts?.Description is { } d) parts.Add(u.Kind == UpdateKind.Driver ? d : $"Its own description: \"{d}\".");
        if (facts?.Plugs is { } plugs)
            parts.Add(plugs.Contains(".ai.", StringComparison.OrdinalIgnoreCase) ? $"It plugs into Windows' AI features ({plugs})."
                : plugs.Contains("widgets", StringComparison.OrdinalIgnoreCase) ? $"It plugs into Windows' widgets board ({plugs})."
                : $"It plugs into another part of Windows ({plugs}).");
        if ($"{display} {facts?.Description}".Contains("MCP", StringComparison.Ordinal))
            parts.Add("MCP (Model Context Protocol) is the common way AI assistants connect to apps and tools.");
        if (Known(name) is { } known) parts.Add(known);
        if (facts is null && Known(name) is null)
            parts.Add(u.Kind == UpdateKind.Driver ? "Windows' device list doesn't say more about it." : "Windows' records don't describe what it does.");
        return (string.Join(" ", parts), facts?.Source ?? (Known(name) is null ? null : "Diff's own description"));
    }

    /// <summary>Microsoft names each kind of Windows update the same way; what each kind is, in plain words.</summary>
    private static string WindowsKind(string title)
    {
        bool Has(string s) => title.Contains(s, StringComparison.OrdinalIgnoreCase);
        string what =
            Has("Malicious Software Removal") ? "Microsoft's monthly malware check: it looks for some common malware once, removes what it finds, and is done." :
            Has("antimalware platform") ? "Updates the program that runs Microsoft Defender's virus protection (not its daily virus definitions)." :
            Has("Windows Security platform") ? "Updates the Windows Security app." :
            Has(".NET") ? "Updates .NET Framework, which many Windows programs need to run." :
            Has("Servicing Stack") ? "Updates the part of Windows that installs updates." :
            Has("Feature Experience Pack") ? "Updates some Windows features between the monthly updates." :
            Has("Preview") ? "An optional early version of next month's Windows fixes. It has no new security fixes." :
            Has("Security Update") || Has("Cumulative Update") ? "Windows' monthly update: security fixes and other repairs for Windows. Each month's includes all earlier months' fixes." :
            Has("Definition") ? "New virus definitions for Microsoft Defender." :
            "A Windows update.";
        return $"{what} Microsoft's title: \"{title}\".";
    }

    /// <summary>A short line for apps most gaming PCs have (Diff's own words), when Windows' records say little.</summary>
    private static string? Known(string name) => name switch
    {
        _ when name.StartsWith("Discord", StringComparison.OrdinalIgnoreCase) => "A voice, video and text chat app, often used while gaming.",
        _ when name.StartsWith("Google Chrome", StringComparison.OrdinalIgnoreCase) => "Google's web browser.",
        _ when name.StartsWith("Microsoft Edge", StringComparison.OrdinalIgnoreCase) => "Microsoft's web browser; parts of Windows use it too.",
        _ when name.StartsWith("Steam", StringComparison.OrdinalIgnoreCase) => "Valve's game store and launcher.",
        _ when name.StartsWith("NVIDIA App", StringComparison.OrdinalIgnoreCase) => "NVIDIA's app for driver updates and graphics settings.",
        _ when name.StartsWith("OneDrive", StringComparison.OrdinalIgnoreCase) => "Microsoft's cloud storage: it copies your files to and from the internet.",
        _ when name.StartsWith("Claude", StringComparison.OrdinalIgnoreCase) => "Anthropic's AI assistant app.",
        _ when name.StartsWith("Visual Studio Code", StringComparison.OrdinalIgnoreCase) => "Microsoft's code editor.",
        _ when name.StartsWith("Microsoft.DesktopAppInstaller", StringComparison.OrdinalIgnoreCase) => "App Installer: it installs apps from package files and includes winget, Windows' tool for installing apps by command.",
        _ when name.StartsWith("Windows Web Experience Pack", StringComparison.OrdinalIgnoreCase) => "Runs Windows' widgets board (news, weather and the like) and some other web-based parts of Windows.",
        _ when name.StartsWith("Microsoft.StartExperiencesApp", StringComparison.OrdinalIgnoreCase) => "Part of Windows' Start menu and widgets.",
        _ => null,
    };

    /// <summary>What a flagged measurement means for the person, in general terms (not a guess about this update's cause).</summary>
    private static IEnumerable<string> Parts(string verdict)
    {
        bool Has(string s) => verdict.Contains(s, StringComparison.OrdinalIgnoreCase);
        if (Has("Drive writes") || Has("writes") || Has("to your drives"))
            yield return "What that means: every write wears an SSD a little, and a drive that's busy writing can make other apps wait.";
        if (Has("Memory") || Has("memory"))
            yield return "What that means: less memory is left for games and other apps. When it runs short, Windows uses the drive instead, which is slower.";
        if (Has("Processor") || Has("processor"))
            yield return "What that means: a busier processor makes more heat and fan noise, and leaves less speed for other apps.";
        if (Has("Hardware limits") || Has("power limit") || Has("rated"))
            yield return "What that means: your hardware runs below what it can do, which can lower performance in games.";
        if (Has("start") && Has("Windows"))
            yield return "What that means: more things start with Windows, which can make start-up slower.";
        if (Has("Space") || Has("space"))
            yield return "What that means: less free space on the drive.";
    }

    private static string Hours(int h) => h == 1 ? "1 hour" : $"{h} hours";
}
