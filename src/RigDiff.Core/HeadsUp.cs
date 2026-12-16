using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace RigDiff.Core;

/// <summary>One heads-up for this PC.</summary>
/// <param name="Level">"bad" (act before or soon), "watch" (worth knowing), "ok" (known problem, already fixed here).</param>
/// <param name="Found">What Diff found on this PC, in plain words (the facts that make it apply).</param>
/// <param name="Advice">"Wait", "skip this version", or steps from the source; never "don't install" a security update.</param>
/// <param name="Source">Who says so: e.g. "Microsoft (Windows release health), updated 9 Dec 2026" or "Diff's own check".</param>
/// <param name="About">What the affected part is, in plain words (for "All the details", founder, Dec 15, 2026).</param>
/// <param name="Affects">What it means for the person if it happens.</param>
public sealed record HeadsUpItem(string Id, string Level, string Title, string Sentence, string Found, string Advice,
    string Source, string? SourceUrl, string Status, string? About = null, string? Affects = null);

/// <summary>
/// Heads-up level 1 (founder, Dec 7, 2026): known problems from named sources, checked against this PC
/// (its drivers, settings, Windows build, and the updates waiting to install). Everything runs on the PC;
/// nothing about it leaves it. The list is built in for now; later it's downloaded as a file (only the list).
/// Entries come only from sources Claude read (Dec 10, 2026); each says who said it and when.
/// </summary>
public static partial class HeadsUp
{
    private const string ReleaseHealth26H2 = "https://learn.microsoft.com/en-us/windows/release-health/status-windows-11-26h2";
    private const string Resolved26H2 = "https://learn.microsoft.com/en-us/windows/release-health/resolved-issues-windows-11-26h2";

    /// <summary>The only addresses the app may open (when the person clicks a source link).</summary>
    public static IReadOnlySet<string> SourceUrls { get; } = new HashSet<string> { ReleaseHealth26H2, Resolved26H2 };

    /// <summary>How many known problems from named sources Diff checks, and as of when.</summary>
    public const int KnownProblemCount = 2;
    public const string ListDate = "10 Dec 2026";

    // Windows 11 24H2, 25H2 and 26H2 (builds 26100, 26200, 26300) share their updates: KB5135566 = .10248 on all three.
    private static readonly HashSet<int> SharedBuilds = [26100, 26200, 26300];
    private const int Dec2026Update = 10248; // KB5135566, 8 Dec 2026

    /// <summary>What the checks need to know about this PC (read-only).</summary>
    public sealed record PcFacts(int Build, int Ubr, bool? VbsOn, bool HasBluetooth, Version? PxHlpaVersion,
        IReadOnlyList<WaitingUpdate> Waiting, string? NvidiaInstalled);

    /// <param name="Optional">Windows doesn't pick it by itself (it's under Optional updates).</param>
    public sealed record WaitingUpdate(string Title, IReadOnlyList<string> Kbs, bool Optional = false);

    public static PcFacts ReadFacts(string? nvidiaInstalled)
    {
        int build = 0, ubr = 0;
        using (var cv = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
        {
            int.TryParse(cv?.GetValue("CurrentBuildNumber") as string, out build);
            if (cv?.GetValue("UBR") is int u) ubr = u;
        }

        Version? px = null;
        string pxPath = Path.Combine(Environment.SystemDirectory, "drivers", "PxHlpa64.sys");
        if (File.Exists(pxPath))
        {
            var info = FileVersionInfo.GetVersionInfo(pxPath);
            px = new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
        }

        bool? vbs = null;
        bool bluetooth = false;
        try
        {
            Type? locatorType = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
            if (locatorType is not null)
            {
                dynamic locator = Activator.CreateInstance(locatorType)!;
                try
                {
                    dynamic dg = locator.ConnectServer(".", @"root\Microsoft\Windows\DeviceGuard");
                    dynamic rows = dg.ExecQuery("SELECT VirtualizationBasedSecurityStatus FROM Win32_DeviceGuard");
                    for (int i = 0; i < (int)rows.Count; i++)
                        if (rows.ItemIndex(i).Properties_.Item("VirtualizationBasedSecurityStatus").Value is object v)
                            vbs = Convert.ToInt32(v, CultureInfo.InvariantCulture) == 2; // 2 = running
                }
                catch (System.Runtime.InteropServices.COMException) { }
                dynamic wmi = locator.ConnectServer(".", @"root\cimv2");
                dynamic bt = wmi.ExecQuery("SELECT DeviceID FROM Win32_PnPEntity WHERE PNPClass = 'Bluetooth'");
                bluetooth = (int)bt.Count > 0;
            }
        }
        catch (System.Runtime.InteropServices.COMException) { }

        return new PcFacts(build, ubr, vbs, bluetooth, px, WaitingUpdates(), nvidiaInstalled);
    }

    /// <summary>
    /// Updates Windows Update has already found and not installed, from its own last check (offline: Diff never
    /// makes Windows Update go online or install anything).
    /// </summary>
    public static IReadOnlyList<WaitingUpdate> WaitingUpdates()
    {
        var list = new List<WaitingUpdate>();
        try
        {
            Type? sessionType = Type.GetTypeFromProgID("Microsoft.Update.Session");
            if (sessionType is null) return list;
            dynamic session = Activator.CreateInstance(sessionType)!;
            dynamic searcher = session.CreateUpdateSearcher();
            searcher.Online = false;
            dynamic result = searcher.Search("IsInstalled=0 and IsHidden=0");
            for (int i = 0; i < (int)result.Updates.Count; i++)
            {
                dynamic u = result.Updates.Item(i);
                var kbs = new List<string>();
                for (int k = 0; k < (int)u.KBArticleIDs.Count; k++) kbs.Add((string)u.KBArticleIDs.Item(k));
                list.Add(new WaitingUpdate((string)u.Title, kbs, !(bool)u.AutoSelectOnWebSites));
            }
        }
        catch (System.Runtime.InteropServices.COMException) { }
        return list;
    }

    private const string PxAbout = "PxHlpa64.sys is a driver that older disc-burning programs installed so they could use CD and DVD drives " +
        "(older Roxio, Corel and Sonic software, and Adobe Photoshop Elements 9). It's often left behind after the program is gone.";

    public static IReadOnlyList<HeadsUpItem> Check(PcFacts pc)
    {
        var items = new List<HeadsUpItem>();
        bool shared = SharedBuilds.Contains(pc.Build);
        bool hasDecUpdate = shared && pc.Ubr >= Dec2026Update;
        bool decUpdateWaiting = pc.Waiting.Any(w => w.Kbs.Contains("5135566"));

        // 1. Microsoft, Dec 2, 2026 (resolved Dec 8): old PxHlpa64.sys (3.1.16 or earlier) + virtualization-based
        //    security on -> Windows might not start after updates from Oct 28, 2026 (KB5127936).
        if (pc.PxHlpaVersion is { } px && px <= new Version(3, 1, 16))
        {
            string found = $"PxHlpa64.sys version {px} (an old disc-burning driver, from older Roxio, Corel, Sonic or Adobe Photoshop Elements 9 software). " +
                           (pc.VbsOn == true ? "Virtualization-based security is on." : "Virtualization-based security is off on this PC.");
            string advice = "Microsoft's advice: update the program that installed it (version 3.1.17 or later is fine), or uninstall it in " +
                            "Settings > Apps > Installed apps, then restart. Don't turn off Memory Integrity to keep the old driver.";
            if (pc.VbsOn == true && !hasDecUpdate)
                items.Add(new HeadsUpItem("pxhlpa64", "bad", "Old disc-burning driver can stop Windows from starting",
                    "Microsoft says Windows might not start on PCs with this old driver when virtualization-based security is on, after Windows updates from 28 Oct 2026.",
                    found, advice + " Do this before installing the December 2026 Windows update (KB5135566), which fixes it for more PCs.",
                    "Microsoft (Windows release health), 2 Dec 2026, resolved 8 Dec 2026", Resolved26H2, "Fixed by KB5135566, which this PC doesn't have yet",
                    PxAbout, "Microsoft says Windows might not start at all after an update, so it's worth replacing the driver before installing more updates."));
            else
                items.Add(new HeadsUpItem("pxhlpa64", "watch", "Old disc-burning driver Microsoft warned about",
                    pc.VbsOn == true
                        ? "Microsoft says this old driver stopped some PCs from starting. The December 2026 update you have prevents it on more PCs; Microsoft still advises replacing the driver."
                        : "Microsoft says this old driver stops some PCs from starting when virtualization-based security is on. It's off on this PC, so it doesn't apply now.",
                    found, advice, "Microsoft (Windows release health), 2 Dec 2026, resolved 8 Dec 2026", Resolved26H2, "Resolved by KB5135566",
                    PxAbout, pc.VbsOn == true
                        ? "With the December 2026 update, Microsoft says this PC is protected from the start-up problem. The old driver is still there, and Microsoft still advises replacing it."
                        : "Not now: Microsoft's warning applies only when virtualization-based security is on, and it's off on this PC. It would apply if that setting were switched on."));
        }

        // 2. Microsoft, Dec 9, 2026 (open): Bluetooth hands-free calling might fail after KB5135566.
        if (pc.HasBluetooth && (hasDecUpdate || decUpdateWaiting))
            items.Add(new HeadsUpItem("bt-hfp-kb5135566", "watch",
                hasDecUpdate ? "Bluetooth calling might not work after the December update" : "Waiting update can break Bluetooth calling",
                "Microsoft confirms that after the December 2026 Windows update (KB5135566) Bluetooth headsets and phones may connect, but hands-free calling (for example in Phone Link) might not work. Music, messages and notifications should still work.",
                hasDecUpdate ? "This PC has Bluetooth and the December 2026 update (KB5135566)." : "This PC has Bluetooth, and Windows Update is waiting to install KB5135566.",
                hasDecUpdate
                    ? "Nothing to do unless calls over Bluetooth fail. Microsoft says a fix is coming in a later update; there's no workaround for home PCs yet."
                    : "If you make calls over a Bluetooth headset or Phone Link, you could wait for Microsoft's fix. It's a security update, so don't skip it: install it within a week or two.",
                "Microsoft (Windows release health), confirmed 9 Dec 2026", ReleaseHealth26H2, "Open: Microsoft is working on a fix",
                "Bluetooth hands-free calling is what lets a Bluetooth headset, or a phone connected through Phone Link, carry voice calls on the PC.",
                (hasDecUpdate ? "" : "Once it installs: ") + "If you call over Bluetooth, the call might not work. Music, messages and notifications should still work, Microsoft says. If you don't call over Bluetooth, nothing changes for you."));

        // 3. Diff's own check: Windows Update offers an older NVIDIA graphics driver than the one installed.
        if (pc.NvidiaInstalled is string installed && decimal.TryParse(installed, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal have))
            foreach (var w in pc.Waiting.Where(w => w.Title.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
                                                    && w.Title.Contains("Display", StringComparison.OrdinalIgnoreCase)))
            {
                var m = FourPartVersion().Match(w.Title);
                if (!m.Success || NvidiaVersion.FromWindowsVersion(m.Value) is not string offered) continue;
                if (!decimal.TryParse(offered, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal off) || off >= have) continue;
                items.Add(new HeadsUpItem($"nvidia-older-{offered}", "watch", $"Windows Update offers an older NVIDIA driver ({offered})",
                    $"Windows Update is offering NVIDIA graphics driver {offered}. You have {installed}, which is newer. Installing it would go back to an older driver.",
                    $"Waiting in Windows Update: \"{w.Title}\". Installed: {installed}.",
                    w.Optional
                        ? "Skip this version: it's optional, so leave it unticked in Settings > Windows Update > Advanced options > Optional updates."
                        : "Skip this version if you can. Windows may install it by itself; if it does, Diff will show the change.",
                    "Diff's own check (compares the versions)", null, "Waiting to install",
                    "Your NVIDIA graphics driver runs your graphics card: everything you see on screen, including games.",
                    $"Installing it would replace your newer driver ({installed}) with an older one ({offered}), so whatever NVIDIA added or fixed in between would be gone until you update again."));
            }

        return items;
    }

    [GeneratedRegex(@"\d+\.\d+\.\d+\.\d+")]
    private static partial Regex FourPartVersion();
}
