using System.Diagnostics;
using System.Globalization;
using RigDiff.Core;

namespace RigDiff.App;

/// <summary>
/// The Apps screen's "All the details" for an app that stands out (founder, Dec 15, 2026): what it is (from the
/// program file's own details or the Store package's manifest), what it usually does on this PC (measured), how
/// this week affects the person, and what they can do. Anti-cheat, security software and Windows' own parts get
/// no steps that stop or limit them (founder's rules). No file paths are shown (they can contain the person's name).
/// </summary>
internal static class AppExplain
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <param name="Key">writes, sent, memory or processor.</param>
    public sealed record Measure(string Key, string Name, string? Usual, string? Now, string Level);

    public static Explanation For(string exe, string name, string? path, IReadOnlyList<Measure> measures, int ranDays,
        string verdict, IReadOnlyList<Database.StoredUpdate> updates)
    {
        // What it is: the program file's own details (maker, description), or a Store package's manifest.
        string? publisher = null, description = null, source = null;
        bool searched = path is null;
        path ??= FindPath(exe);
        if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            var facts = ItemFactsReader.StorePackage(exe, null);
            publisher = facts?.Publisher;
            description = facts?.Description ?? (facts?.DisplayName != name ? facts?.DisplayName : null);
            source = facts?.Source;
        }
        else if (path is not null)
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(path);
                // A file found by searching ("setup.exe") may be another program's: use it only if it's the one Diff recorded.
                if (searched && !name.Equals(exe, StringComparison.OrdinalIgnoreCase) && !string.Equals(Clean(info.FileDescription), name, StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("another program's file");
                publisher = Clean(info.CompanyName);
                description = Clean(info.FileDescription) is { } d && !d.Equals(name, StringComparison.OrdinalIgnoreCase) && !d.Equals(exe, StringComparison.OrdinalIgnoreCase) ? d : null;
                source = "the program file's own details";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { if (searched) path = null; }
        }
        string? protectedWhy = NeverTouch.Why(name, path ?? exe, publisher);
        bool game = GameDetector.RecognizedGames().Contains(exe);
        bool installer = UpdateImpact.IsInstaller(exe) || UpdateImpact.IsInstaller(name);
        string called = name.Equals(exe, StringComparison.OrdinalIgnoreCase) ? name : $"{name} ({exe})";
        var what = new List<string> { publisher is null ? $"{called}." : $"{called}, by {publisher.TrimEnd('.')}." };
        if (game) what.Add("Windows lists it as a game on this PC.");
        else if (installer) what.Add("An installer or updater: it downloads and installs something, then stops.");
        if (description is not null) what.Add($"Its own description: \"{description}\".");
        if (Known(exe) is { } known) { what.Add(known); source ??= "Diff's own description"; }
        if (protectedWhy is not null) what.Add($"Diff counts it as {protectedWhy}.");
        if (description is null && Known(exe) is null && protectedWhy is null && !game && !installer) what.Add("The program's details don't say more about what it does.");

        // What it usually does: measured.
        var usually = measures.Where(m => m.Usual is not null).Select(m => $"{m.Name}: usually {m.Usual}.").ToList();
        if (usually.Count == 0) usually.Add("Diff doesn't know its usual yet: it needs a few days of records from before this week.");
        usually.Add(ranDays > 0 ? $"This week it ran on {ranDays} of the last 7 days." : "It didn't run in the last 7 days.");

        // How it affects you: this week's figures, and what each one that stands out means.
        var affects = new List<string> { verdict };
        foreach (var m in measures.Where(m => m.Level is "bad" or "watch"))
            affects.Add(m.Key switch
            {
                "writes" => "What that means: every write wears an SSD a little, and a drive that's busy writing can make other apps wait.",
                "sent" => "What that means: it uses your upload. On a capped or metered connection, it counts against your allowance.",
                "memory" => "What that means: less memory is left for games and other apps. When it runs short, Windows uses the drive instead, which is slower.",
                _ => "What that means: a busier processor makes more heat and fan noise, and leaves less speed for other apps.",
            });
        var recent = updates.Where(s => s.Update.Succeeded && s.Update.When > DateTime.Now.AddDays(-14)
                && (Format.NameWithoutVersion(s.Update.Name, s.Update.ToVersion).StartsWith(name, StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith(Format.NameWithoutVersion(s.Update.Name, s.Update.ToVersion), StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(s => s.Update.When).FirstOrDefault();
        if (recent is not null)
            affects.Add($"It was updated on {recent.Update.When.ToString("d MMMM", Inv)}{(recent.Update.ToVersion is { } v ? $" (to {v})" : "")}; the Updates screen shows how that update did.");

        // What you can do: never stop or limit anti-cheat, security software or Windows' own parts.
        string todo;
        var steps = new List<string>();
        bool flagged = measures.Any(m => m.Level is "bad" or "watch");
        if (!flagged) todo = "Nothing to do: it's behaving as usual.";
        else if (game)
            todo = "Nothing to change. Diff measures games only from outside and never suggests changing them, so nobody gets banned because of Diff.";
        else if (installer)
            todo = "Nothing to do: an installer stops writing when it has finished. If it keeps going for days, restart the PC.";
        else if (protectedWhy?.StartsWith("anti-cheat", StringComparison.Ordinal) == true)
            todo = "Leave it as it is. Diff never suggests stopping or limiting anti-cheat, so nobody gets banned because of Diff.";
        else if (protectedWhy is "security software")
            todo = "Leave it as it is: it protects your PC. Security software is busier while it scans or updates; Diff keeps checking.";
        else if (protectedWhy is not null)
        {
            todo = "Nothing to change: it's " + protectedWhy + ", so Diff doesn't suggest stopping it.";
            steps.Add("If it stays like this for several days, restart the PC. If it still does, Diff shows it here.");
        }
        else
        {
            todo = "If you don't need it running, close it. Diff only suggests; it doesn't change anything itself.";
            steps.AddRange([
                "Close it if you aren't using it (also look for its icon by the clock, at the right of the taskbar).",
                "Look for an update inside the app (often under Help or Settings).",
                "If it starts with Windows and you don't need that: Settings > Apps > Startup, then switch it off.",
            ]);
        }
        return new Explanation(string.Join(" ", what), source, usually, affects, todo, steps, null);
    }

    /// <summary>
    /// Where a program that isn't running now lives: Windows' own folders, games Windows knows, or Windows' list of
    /// installed programs. Used only to read the file's own details; the path is never shown.
    /// </summary>
    private static string? FindPath(string exe)
    {
        if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        foreach (string folder in new[] { "System32", "SysWOW64", @"UUS\amd64", @"SystemApps", @"ImmersiveControlPanel" })
        {
            string p = Path.Combine(windows, folder, exe);
            if (File.Exists(p)) return p;
        }
        try
        {
            using var games = UserContext.Current.User.OpenSubKey(@"System\GameConfigStore\Children");
            foreach (string child in games?.GetSubKeyNames() ?? [])
            {
                using var k = games!.OpenSubKey(child);
                if (k?.GetValue("MatchedExeFullPath") is string p && Path.GetFileName(p).Equals(exe, StringComparison.OrdinalIgnoreCase) && File.Exists(p)) return p;
            }
            foreach (var hive in new[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
            {
                using var root = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
                foreach (string sub in root?.GetSubKeyNames() ?? [])
                {
                    using var k = root!.OpenSubKey(sub);
                    if (k?.GetValue("DisplayIcon") is string icon && icon.Split(',')[0].Trim('"') is var p
                        && Path.GetFileName(p).Equals(exe, StringComparison.OrdinalIgnoreCase) && File.Exists(p)) return p;
                    if (k?.GetValue("InstallLocation") is string loc && loc.Length > 3 && Path.Combine(loc.Trim('"'), exe) is var q && File.Exists(q)) return q;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException) { }
        return null;
    }

    /// <summary>A short line for programs most PCs have (Diff's own words).</summary>
    private static string? Known(string exe) => exe.ToLowerInvariant() switch
    {
        "msmpeng.exe" => "Microsoft Defender's virus scanner.",
        "searchindexer.exe" => "Windows Search: it keeps a list of your files so searching is fast.",
        "svchost.exe" => "Runs many of Windows' own background services together.",
        "dwm.exe" => "Draws everything you see on screen in Windows.",
        "explorer.exe" => "The taskbar, the Start menu and File Explorer.",
        "tiworker.exe" => "Installs Windows updates.",
        "monotificationux.exe" => "Shows Windows Update's notices, such as asking you to restart to finish an update.",
        "mousocoreworker.exe" => "Windows Update's background worker.",
        "onedrive.exe" => "Microsoft's cloud storage: it copies your files to and from the internet.",
        "discord.exe" => "A voice, video and text chat app, often used while gaming.",
        "chrome.exe" => "Google's web browser.",
        "msedge.exe" => "Microsoft's web browser; parts of Windows use it too.",
        "msedgewebview2.exe" => "Shows web pages inside other apps (Windows' built-in web view).",
        "steam.exe" or "steamwebhelper.exe" => "Valve's game store and launcher.",
        "nvdisplay.container.exe" or "nvcontainer.exe" => "NVIDIA's background helper for the graphics driver and its settings.",
        "claude.exe" => "Anthropic's AI assistant app.",
        "spotify.exe" => "A music app.",
        _ => null,
    };

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
