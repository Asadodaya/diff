// Example data for previewing the screens in a plain browser (the app itself sends real data).
window.DIFF_SAMPLE = {
  generated: "7 Dec 2026, 05:40",
  version: "0.3.18",
  coffee: true,
  service: { running: true, state: "Running", processor: "0.006%", memory: "42 MB", updatesRecorded: 165 },
  updates: [
    { id: 1, kind: "BIOS", name: "BIOS (Gigabyte B450 AORUS ELITE)", versions: "F62c → F68d", when: "6 Dec, 08:47", whenLong: "6 Dec 2026 at 08:47",
      describe: "BIOS (Gigabyte B450 AORUS ELITE): updated from F62c to F68d (at 08:47)", level: "ok", verdict: "Nothing alarming so far.",
      checking: "Checking: day 1 of up to 7", beforeWatching: false, together: 0, changed: "",
      changes: [ { area: "Drivers", sentence: "Driver added: ACPI Thermal Zone 10.0.26100.9974", level: "Info" } ], warnings: [] },
    { id: 2, kind: "Driver", name: "NVIDIA GeForce RTX 2070 SUPER", versions: "621.40 → 621.47", when: "2 Dec, 10:52", whenLong: "2 Dec 2026 at 10:52",
      describe: "NVIDIA GeForce RTX 2070 SUPER: updated from 621.40 to 621.47 (at 10:52)", level: "none",
      verdict: "Installed before RigDiff was watching. Windows' own records give a before and after.",
      checking: "Not checked", beforeWatching: true, together: 3, changed: "Not recorded: RigDiff wasn't watching yet.", changes: [], warnings: [],
      beforeAfter: [
        { app: "NVIDIA Display Container", related: true, measure: "Drive writes an hour", before: "18 MB · ran 160 hours", after: "17 MB · ran 98 hours", change: "About the same", level: "same" },
        { app: "NVIDIA App", related: true, measure: "Drive writes an hour", before: "6 MB · ran 40 hours", after: "2 MB · ran 31 hours", change: "3× less", level: "none" } ],
      elsewhere: [
        { app: "Example game launcher", related: false, measure: "Drive writes an hour", before: "40 MB · ran 12 hours", after: "310 MB · ran 9 hours", change: "7.8× more", level: "watch" } ],
      beforeAfterNote: "From Windows' own records: per hour each app ran, in the 7 days before the update and since (98 hours of records, worked out 7 Dec at 05:50). Updates installed since can also play a part." },
    { id: 3, kind: "App", name: "Example app", versions: "1.0 → 1.1", when: "5 Dec, 15:41", whenLong: "5 Dec 2026 at 15:41",
      describe: "Example app: updated from 1.0 to 1.1 (at 15:41)", level: "bad",
      verdict: "Early warning: example.exe writes about 24 GB an hour to your drives.", checking: "Checking: day 2 of up to 7",
      beforeWatching: false, together: 0, changed: "", changes: [],
      beforeAfter: [ { app: "example.exe", related: true, measure: "Drive writes an hour", before: "20 MB · ran 30 hours", after: "24 GB · ran 20 hours", change: "1229× more", level: "bad" } ],
      elsewhere: [], beforeAfterNote: "From Windows' own records: per hour each app ran, in the 7 days before the update and since (20 hours of records, worked out 7 Dec at 05:50).",
      warnings: [ "Early warning: example.exe writes about 24 GB an hour to your drives. Usually about 20 MB an hour on this PC (1200x more now). This started after: Example app 1.1." ] }
  ],
  gaming: {
    hardware: { name: "Your hardware", played: "Nothing held back", level: "ok", asOf: "As of 10 Dec at 17:32 (Diff's newest snapshot).",
      verdict: "Your NVIDIA GeForce RTX 2070 SUPER is limited to 81% of the power it can take. That's its default, set by NVIDIA or the card maker.",
      rows: [ { name: "Graphics card power", value: "255 W of 314 W it allows (81%)", note: "Default: 255 W", level: "none" },
              { name: "Connection to the board", value: "PCIe 3.0 x16", note: "The card's full speed", level: "none" },
              { name: "Memory speed", value: "3,200 MT/s of 3,200 rated", note: "Its rated speed", level: "none" },
              { name: "BIOS", value: "F68d (17 Nov 2026)", note: "Gigabyte B450 AORUS ELITE", level: "none" },
              { name: "Secure Boot", value: "On", note: "", level: "none" } ],
      changes: [ { when: "6 Dec 2026", sentence: "BIOS (Gigabyte B450 AORUS ELITE): updated from F62c to F68d (at 08:47)", level: "none" },
                 { when: "2 Dec 2026", sentence: "Graphics driver: NVIDIA GeForce RTX 2070 SUPER: updated from 621.40 to 621.47 (at 10:52)", level: "none" } ] },
    games: [ { name: "Example campaign game", exe: "ExampleCampaign.exe", played: "2.4 hours this week",
      verdict: "You played Example campaign game 4 times in the last 7 days, 2.4 hours in all. All on graphics driver 621.47 and BIOS F68d.",
      sessions: [ { at: "2026-12-10T16:50:00", when: "10 Dec, 16:50", length: "48 min", driver: "621.47", bios: "F68d", fps: "251", low1: "174", stutters: "1.2",
        timeline: { step: "30 seconds", slowOver: "10 ms", sentence: "58 slow frames in 48 minutes. The most, 9, came in the 30 seconds from 17:21.",
          bars: Array.from({ length: 96 }, (_, i) => ({ from: `${String(16 + Math.floor((50 + i / 2) / 60)).padStart(2, "0")}:${String(Math.floor((50 + i / 2) % 60)).padStart(2, "0")}:${i % 2 ? "30" : "00"}`,
            slow: [0, 0, 1, 0, 3, 0, 0, 2, 9, 4, 0, 1][i % 12] * (i > 55 && i < 70 ? 1 : i % 5 === 0 ? 1 : 0), worst: 6 + (i % 7) * 4, fps: 246 + (i % 5) })) } }, { when: "6 Dec, 12:44", length: "12 min", driver: "621.47", bios: "F68d" } ],
      score: { measured: true, blocked: false, state: "Measured while you play", antiCheat: null } },
      { name: "VALORANT", exe: "VALORANT-Win64-Shipping.exe", played: "1 hour this week",
        verdict: "You played VALORANT once in the last 7 days, 1 hour in all. On graphics driver 621.47 and BIOS F68d.",
        sessions: [ { at: "2026-12-09T18:00:00", when: "9 Dec, 18:00", length: "1 hour", driver: "621.47", bios: "F68d" } ],
      score: { measured: false, blocked: true, state: "Never measured", antiCheat: "Diff doesn't measure games with anti-cheat, or games it can't check for it. While this game runs, Diff measures nothing." } } ],
    others: "Diff also paused for apps that aren't games, because they used a lot of the graphics card: Wootility.exe (1 time, 1.4 hours; used 88% of the graphics card).",
    note: "Frame rate, 1% lows and stutters per game come from Diff's gaming score: only for games without anti-cheat that you said yes to (on the game's page), counted from outside the game with Windows' own frame records. For other games Diff measures nothing while you play."
  },
  hardware: {
    card: "NVIDIA GeForce RTX 2070 SUPER",
    headline: "Your NVIDIA GeForce RTX 2070 SUPER is limited to 81% of the power it can take.",
    sub: "That's its default, set by NVIDIA or the card maker.", level: "ok",
    rows: [
      { label: "Graphics card power", value: "255 W of the 314 W the card allows (81%)", tag: "Default", level: "none", note: null },
      { label: "Graphics card speed", value: "Up to 2,175 MHz graphics, 7,001 MHz memory", tag: null, level: "none", note: null },
      { label: "Connection to the motherboard", value: "PCIe 3.0 x16", tag: "Full speed", level: "none", note: null },
      { label: "Graphics driver", value: "621.47", tag: null, level: "none", note: null },
      { label: "Memory speed", value: "3,200 MT/s, its rated speed", tag: null, level: "none", note: null },
      { label: "BIOS", value: "Gigabyte B450 AORUS ELITE F68d (dated 17 Nov 2026)", tag: null, level: "none", note: null },
      { label: "Secure Boot", value: "On", tag: null, level: "none", note: null },
      { label: "Processor virtualization", value: "On", tag: null, level: "none", note: "Matters for WSL, Hyper-V and emulators; not for games." } ],
    changes: [
      { date: "6 Dec 2026", sentence: "BIOS updated from F62c to F68d", level: "none" },
      { date: "2 Dec 2026", sentence: "Graphics driver updated from 621.40 to 621.47", level: "none" } ],
    note: "Measured now, as your graphics card's driver and Windows report them. Every snapshot records them, so Diff can say if an update lowers any of them.",
    problems: []
  },
  apps: {
    filters: ["All", "Drive", "Memory", "Processor", "Internet"],
    note: "Drive writes and internet: Windows' own records, per day each app ran (usual = 7 to 30 days ago), worked out 7 Dec at 06:13. Memory and processor: RigDiff's own looks every 10 minutes (never while you game); 0 days recorded so far, so their usual shows after about 10 more days.",
    list: [
      { name: "NVIDIA Container", detail: "nvcontainer.exe · ran on 7 of the last 7 days", key: "1.4 GB a day written", tag: "Moderate", level: "watch", cats: ["Drive"],
        verdict: "NVIDIA Container writes 1.4 GB a day to your drives this week: 2.3× its usual (600 MB).", metric: "Drive writes a day",
        usual: "600 MB", now: "1.4 GB", nowLabel: "This week", u: 600, n: 1400, max: 1540, scale: "Per day it ran. Usually = its typical day 7 to 30 days ago",
        metrics: [ { name: "Data sent online a day", before: "2 MB", after: "2 MB", u: 2, n: 2, level: "none" }, { name: "Memory", before: "not known yet", after: "180 MB now", u: 0, n: 180, known: false, level: "none" } ] },
      { name: "Discord", detail: "Discord.exe · ran on 6 of the last 7 days", key: "620 MB memory now", tag: "Fine", level: "none", cats: ["Memory"],
        verdict: "Discord is using 620 MB of memory right now. There isn't enough history for a usual yet.", metric: "Memory",
        usual: "Not known yet", now: "620 MB", nowLabel: "Right now", u: 0, n: 0.62, known: false, max: 32, scale: "Scale: all 32 GB of memory in your PC",
        metrics: [ { name: "Drive writes a day", before: "300 MB", after: "320 MB", u: 300, n: 320, level: "none" } ] },
      { name: "Google Chrome", detail: "chrome.exe · ran on 7 of the last 7 days", key: "900 MB a day written", tag: "Fine", level: "none", cats: ["Drive"],
        verdict: "Google Chrome is behaving as usual.", metric: "Drive writes a day",
        usual: "850 MB", now: "900 MB", nowLabel: "This week", u: 850, n: 900, max: 990, scale: "Per day it ran. Usually = its typical day 7 to 30 days ago",
        metrics: [ { name: "Data sent online a day", before: "120 MB", after: "110 MB", u: 120, n: 110, level: "none" } ] }
    ]
  }
};

// Step 5 example scores (the app sends real ones).
(function () {
  const u = window.DIFF_SAMPLE.updates;
  const P = (name, score, detail) => ({ name, score, detail });
  Object.assign(u[1], { score: 9, scoreStage: "Final", scoreLevel: "ok", suspect: false, security: false,
    scoreReason: "A little worse: drive writes 1.4x more (74.9 MB vs 54.5 MB an hour before)",
    scoreHistory: "Previous NVIDIA GeForce RTX 2070 SUPER updates: 10.0 on average (2).",
    parts: [P("Drive writes", 4, "1.4x more (74.9 MB vs 54.5 MB an hour before)"), P("Memory", null, "Not measured yet: needs a few days of RigDiff's records before and after."),
            P("Processor", null, "Not measured yet: needs a few days of RigDiff's records before and after."), P("Space used", null, "Installed together with other updates, so the space can't be split between them."),
            P("Hardware limits", 5, "Nothing lowered")] });
  Object.assign(u[2], { score: 4, scoreStage: "Early", scoreLevel: "bad", suspect: true, security: false,
    scoreReason: "Drive writes: example.exe writes about 24 GB an hour to your drives. Usually about 20 MB an hour on this PC (1200x more now).",
    scoreHistory: "Previous Example app updates: 9.5 on average (3).",
    suggestion: { action: "go-back", headline: "Check for a newer version, or go back to the previous one",
      why: "Drive writes: example.exe writes about 24 GB an hour to your drives. Usually about 20 MB an hour on this PC (1200x more now).",
      steps: ["Look for an update inside the app (often under Help or Settings).",
              "If the problem stays: uninstall it (Settings > Apps > Installed apps) and install version 1.0 from the maker's website.",
              "Skip this version: turn off the app's automatic updates until a newer one is out, if it has that option."] },
    parts: [P("Drive writes", 1, "example.exe writes about 24 GB an hour to your drives. Usually about 20 MB an hour on this PC (1200x more now)."),
            P("Memory", 5, "about the same (210 MB vs 198 MB before)"), P("Processor", 5, "about the same (0.4% vs 0.3% before)"),
            P("Space used", 5, "180 MB"), P("Background", 4, "1 new thing starts with Windows")] });
})();

// Heads-up example (the app sends the real check).
window.DIFF_SAMPLE_HEADSUP = {
  kind: "headsUp",
  summary: "Checked against 2 known problems from Microsoft (list of 10 Dec 2026) and the 16 updates waiting in Windows Update.",
  items: [{ id: "nvidia-older-610.88", level: "watch", title: "Windows Update offers an older NVIDIA driver (610.88)",
    sentence: "Windows Update is offering NVIDIA graphics driver 610.88. You have 621.47, which is newer. Installing it would go back to an older driver.",
    found: "Waiting in Windows Update: \"NVIDIA Display Driver Update (32.0.16.1088)\". Installed: 621.47.",
    advice: "Skip this version: it's optional, so leave it unticked in Settings > Windows Update > Advanced options > Optional updates.",
    source: "Diff's own check (compares the versions)", sourceUrl: null, status: "Waiting to install" },
  { id: "pxhlpa64", level: "bad", title: "Old disc-burning driver can stop Windows from starting",
    sentence: "Microsoft says Windows might not start on PCs with this old driver when virtualization-based security is on, after Windows updates from 28 Oct 2026.",
    found: "PxHlpa64.sys version 3.1.16 (an old disc-burning driver, from older Roxio, Corel, Sonic or Adobe Photoshop Elements 9 software). Virtualization-based security is on.",
    advice: "Microsoft's advice: update the program that installed it (version 3.1.17 or later is fine), or uninstall it in Settings > Apps > Installed apps, then restart.",
    source: "Microsoft (Windows release health), 2 Dec 2026, resolved 8 Dec 2026 (example: not on your PC)",
    sourceUrl: "https://learn.microsoft.com/en-us/windows/release-health/resolved-issues-windows-11-26h2", status: "Fixed by KB5135566, which this PC doesn't have yet" }]
};


// The Windows-style screens' extra fields (Dec 14, 2026), filled in for the examples; the app sends real ones.
(function () {
  const S = window.DIFF_SAMPLE;
  S.today = "2026-12-07";
  S.icons = {};
  const extra = {
    1: { day: "2026-12-06", dayText: "6 December", cat: "driver", story: { headline: "Nothing alarming so far", body: "Diff needs a few hours of records before it can score it.", chart: [] },
      parts: [{ name: "Hardware limits", score: 5, detail: "Nothing lowered" }] },
    2: { day: "2026-12-02", dayText: "2 December", cat: "driver", story: { headline: "About the same as before", body: "Previous NVIDIA GeForce RTX 2070 SUPER updates: 10.0 on average (2).", chartTitle: "Drive writes an hour, NVIDIA Display Container",
      chart: [{ label: "Before", value: 18, text: "18 MB", note: "7 days before", bad: false }, { label: "Since", value: 17, text: "17 MB", note: "98 hours of use", bad: false }] } },
    3: { day: "2026-12-05", dayText: "5 December", cat: "desktop", story: { headline: "Writes far more to your drives", body: "example.exe writes about 24 GB an hour to your drives.", chartTitle: "Drive writes an hour, example.exe",
      chart: [{ label: "Before", value: 20, text: "20 MB", note: "7 days before", bad: false }, { label: "Right after", value: 24576, text: "24 GB", note: "Diff's early check", bad: true }, { label: "Since", value: 24000, text: "23.4 GB", note: "20 hours of use", bad: true }] } },
  };
  S.updates.forEach((u) => Object.assign(u, { failed: false, replaced: false, icon: null }, extra[u.id]));
  for (let i = 0; i < 4; i++) S.updates.push({ id: 10 + i, kind: "Store app", name: "ExampleHelperPackage", versions: "1.0.0.0", when: `${4 - i} Dec, 09:00`, whenLong: `${4 - i} Dec 2026 at 09:00`, day: `2026-12-0${4 - i}`, dayText: `${4 - i} December`,
    cat: "store", failed: true, replaced: false, icon: null, describe: "ExampleHelperPackage 1.0.0.0 failed to install", level: "watch", verdict: "This update failed to install.", checking: "Checking: day 4 of up to 7", together: 0, changed: "", changes: [], warnings: [],
    story: { headline: "This update didn't install", body: "Windows recorded this install as failed.", chart: [] } });
  S.updates.sort((a, b) => b.day.localeCompare(a.day));
  S.hardware.title = "Your graphics card runs at its default power";
  S.hardware.power = { now: 255, most: 314, normal: 255 };
  const short = { "Graphics card speed": "Up to 2,175 MHz", "BIOS": "F68d" };
  S.hardware.rows.forEach((r) => { r.short = short[r.label] || null; });
  S.gaming.games.forEach((g) => g.sessions.forEach((s, i) => { s.at = `2026-12-${i ? "06" : "10"}T12:00:00`; }));
  S.apps.top = [["Google Chrome", 1717], ["Claude", 1223], ["Steam", 599]].map(([name, mb]) => ({ name, icon: null, bytes: mb * 1048576, text: mb > 1000 ? `${(mb / 1024).toFixed(2)} GB` : `${mb} MB` }));
  S.apps.list.forEach((a, i) => Object.assign(a, { exe: a.detail.split(" · ")[0], icon: null, days: [1, 2, 3, 4, 5].map((d) => ({ day: `${d + 1} Dec`, mb: d === 4 && i === 1 ? null : 180 + i * 300 + d * 20 })),
    memoryNow: `${200 + i * 400} MB`, writesUsual: ["600 MB", "300 MB", "850 MB"][i], writesNow: ["1.4 GB", "320 MB", "900 MB"][i],
    chip: ["2.3× more", "No usual yet", "Usual"][i], chipAbout: i ? "" : "drive writes", headline: i ? null : "NVIDIA Container is writing more to your drives than usual" }));
  // An example of a bad case: one app writes far more, and another update won a little back.
  S.pc = { score: 62, headline: "Your PC works harder than usual", summary: "30 days of updates cost it 34.5 points. The rest of the PC wrote more than usual, which cost 2.5.",
    areas: [["Drive writes", "74% more than usual", "cost"], ["Start-up", "1 new program", "cost"], ["Hardware limits", "None lowered", "ok"], ["Drive space", "C: is 78% full", "ok"], ["Memory", "Usual known from 12 Dec", "waiting"], ["Processor", "Usual known from 12 Dec", "waiting"]].map(([name, detail, state]) => ({ name, detail, state })),
    moves: [["update", "Example app", "1 update, 18.40 GB more a day", -36, 3], ["update", "NVIDIA GeForce RTX 2070 SUPER driver", "1 update, 0.77 GB less a day", 1.5, 2], ["others", "5 other updates", "None could be measured", 0, 0], ["startup", "New at start-up", "Example Helper", -1, 0], ["rest", "Everything else", "The rest of the PC wrote more than usual", -2.5, 0]]
      .map(([kind, name, detail, points, opens]) => ({ kind, name, detail, points, opens })) };
  S.updates.find((u) => u.id === 3).whole = { together: "This update", detail: "18.40 GB more a day: 72% of what your PC usually writes", points: -36, rank: "The biggest change of the 2 apps and drivers Diff could measure" };
  // Power and battery (Dec 15, 2026): a made-up laptop, so the battery part can be seen.
  const days = (n, f) => Array.from({ length: n }, (_, i) => { const d = new Date(2026, 11, 15 - n + 1 + i); const day = d.toISOString().slice(0, 10); return { day, label: `${d.getDate()} Dec`, ...f(i) }; });
  S.power = { hasBattery: true,
    gpu: { name: "NVIDIA GeForce RTX 4060 Laptop GPU", now: "14 W", busy: 3, idleAverage: "11 W", days: days(14, (i) => ({ value: i < 8 ? 8 + (i % 3) : 15 + (i % 2), samples: 100 })),
      drivers: [{ day: days(14, () => ({}))[8].day, label: days(14, () => ({}))[8].label, version: "621.47", id: 2 }] },
    memory: days(6, (i) => ({ value: [6.2, 7.5, 6.7, 6.0, 9.1, 7.6][i] })),
    battery: { health: "85%", full: "45.9 Wh", design: "54 Wh", cycles: 212, capacityChange: "Held 47.1 Wh on 16 Nov 2026; 45.9 Wh now.",
      days: days(14, (i) => ({ inUse: i < 8 ? 7 + (i % 2) * 0.4 : 9.6 + (i % 3) * 0.3, inUseHours: 3, asleep: i < 8 ? 0.3 : 0.9, asleepHours: 8 })) },
    sleep: { count: 23, nights: 9, days: [], sources: [{ source: "A timer set by svchost.exe", count: 9 }, { source: "HID-compliant mouse", count: 8 }, { source: "Not recorded by Windows", count: 6 }] },
    settings: { plan: "Balanced", mode: "Balanced", rows: [{ name: "Turn off the screen after", value: "10 minutes plugged in, 5 minutes on battery" }, { name: "Sleep after", value: "30 minutes plugged in, 15 minutes on battery" },
      { name: "Wake timers", value: "on plugged in, important ones only on battery" }, { name: "Processor's highest speed", value: "100% plugged in, 100% on battery" }], hibernate: "On", fastStartup: "On", wakeDevices: ["HID-compliant mouse", "Intel(R) Wi-Fi 6E AX211"] },
    changes: [{ date: "2 Dec", sentence: "Wake timers (on battery) changed from important ones only to on" }, { date: "2 Dec", sentence: "Can now wake the PC from sleep: Intel(R) Wi-Fi 6E AX211" }],
    note: "Diff only reads these; it never changes a power setting. Readings are taken every 10 minutes while no game runs." };
  S.updates.find((u) => u.id === 2).power = { lines: [
    { what: "Memory used by all apps", before: "6.7 GB", after: "7.6 GB", change: "14% more since this update", dir: "up", note: "Every app's typical memory added up, per day." },
    { what: "Graphics card power at idle", before: "9 W", after: "15 W", change: "67% more since this update", dir: "up", note: "Its power draw when it was less than 15% busy." },
    { what: "Battery use while in use", before: "7.2 W (15.7% of a full battery an hour)", after: "9.9 W (21.6% of a full battery an hour)", change: "38% more since this update", dir: "up", note: "Windows' own battery history." },
    { what: "Battery use while asleep", before: "0.3 W (0.7% of a full battery an hour)", after: "0.9 W (2% of a full battery an hour)", change: "200% more since this update", dir: "up", note: "Windows' own battery history." }],
    missing: null, others: "3 other updates were installed in the same days (7 before to 7 after), and how the PC was used also counts. Whole-PC figures can come from any of them." };
})();
