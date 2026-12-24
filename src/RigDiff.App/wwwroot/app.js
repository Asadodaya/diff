// Diff desktop app screens. Data comes from the app (C#) as JSON; in a plain browser preview, sample.js stands in.
// All text is set with textContent (never innerHTML), so names from the PC can't act as code.
(() => {
  "use strict";
  const view = window.chrome && window.chrome.webview;
  const post = (msg) => { if (view) view.postMessage(msg); };

  let data = null;
  let headsUp = null;      // known problems, sent separately (reading Windows Update's list takes a second)
  let buff = null;         // the Buff check, sent separately (a few seconds)
  let buffSeen = false;    // the Buff screen was opened, so its full check was asked for
  let buffResult = null;   // what the last Buff change said
  let gameResult = null;   // what the last gaming-score choice said
  let scan = null;         // the quick scan: { state: idle | running | done, ... }
  const checkOpen = {};    // which of the three checks is open, per update
  let report = null;       // the last "Save a report to send" answer
  let kinds = null;        // Buff's switches as set on screen, until they're saved
  let page = "home";
  let selected = null;     // { u: update id } or { h: heads-up index }
  let showSteps = false;
  let appFilter = "All";
  let appOpen = null;      // the app whose details are open
  let gameOpen = null;     // the game whose page is open
  let theme = "night";
  // Founder, Dec 15, 2026: Night by default.
  try { theme = localStorage.getItem("theme") || "night"; } catch { /* private storage off: Night */ }

  // Windows' own symbols (Segoe Fluent Icons).
  const G = { home: "", updates: "", apps: "", gaming: "", buff: "", drive: "", chip: "", mem: "", shield: "",
    plug: "", start: "", box: "", go: "", back: "", done: "", lock: "", speed: "", virt: "", win: "", warn: "" };
  const PAGES = [["home", "Home", "k1"], ["updates", "Updates", "k2"], ["apps", "Apps", "k3"], ["gaming", "Gaming", "k4t"], ["power", "Power", "k2"], ["buff", "Buff", "buff"]];
  G.power = "\uE83F"; G.battery = "\uE83F"; G.moon = "\uE708"; G.settings = "\uE713"; G.coffee = "\uEC32";
  const G2 = { history: "\uE81C", trash: "\uE74D", folder: "\uE8B7", like: "\uE8E1", clock: "\uE823", wait: "\uE916", none: "\uE738", scan: "\uE721", eye: "\uE7B3" };
  const TILE = { store: [G.box, "k1"], desktop: [G.box, "k2"], windows: [G.win, "k3"], driver: [G.chip, "k4"], program: [G.apps, "k3"], game: [G.gaming, "k4"] };

  // --- Small helpers -----------------------------------------------------------------
  const el = (tag, cls, ...kids) => {
    const e = document.createElement(tag);
    if (cls) e.className = cls;
    kids.flat().forEach((k) => { if (k !== null && k !== undefined && k !== false) e.append(k); });
    return e;
  };
  const btn = (cls, onclick, ...kids) => { const b = el("button", cls, ...kids); b.type = "button"; b.addEventListener("click", onclick); return b; };
  const glyph = (c, color) => { const i = el("i", "i", c); i.setAttribute("aria-hidden", "true"); if (color) i.style.color = `var(--${color})`; return i; };
  const withTip = (node, lines) => { node.dataset.tip = lines.join("\n"); node.tabIndex = 0; return node; };
  const fmt = (s) => (Math.round(s * 10) / 10).toString();
  const plural = (n, one, many) => `${n} ${n === 1 ? one : many || one + "s"}`;

  const picture = (key, kind, big) => {
    const found = key && data.icons && data.icons[key];
    if (found) {
      const img = el("img", "ico" + (big ? " lg" : "") + (found.pale ? " plate" : ""));
      img.alt = ""; img.src = found.data;
      return img;
    }
    const [symbol, color] = TILE[kind] || TILE.program;
    const tile = el("span", "ico i" + (big ? " lg" : ""), symbol);
    tile.setAttribute("aria-hidden", "true");
    tile.style.background = `var(--${color})`;
    return tile;
  };
  const meter = (share, color) => {
    const bar = el("i");
    bar.style.width = `${Math.max(0, Math.min(1, share)) * 100}%`;
    bar.style.setProperty("--c", `var(--${color})`);
    return el("div", "meter", bar);
  };
  const card = (...kids) => el("section", "card", ...kids);
  const row = (symbol, color, text, small, end) => el("div", null, glyph(symbol, color), el("span", null, text, small ? el("small", null, small) : null), end || el("span"));

  const scoreState = (u) => u.score == null ? "none" : u.scoreLevel === "bad" ? "bad" : u.scoreLevel === "watch" ? "warn" : "ok";
  const noScore = (u) => u.failed ? "Failed" : u.beforeWatching ? "Not checked" : "Too early";
  const scoreChip = (u) => u.score == null
    ? el("span", "score " + (u.failed ? "warn" : "none"), noScore(u))
    : el("span", "score num " + scoreState(u), fmt(u.score));
  const bigScore = (u) => el("div", "mark num " + scoreState(u), el("b", null, u.score == null ? "–" : fmt(u.score)),
    el("span", null, u.score == null ? noScore(u) : u.scoreStage === "Final" ? "out of 10" : "out of 10, so far"));

  const updates = () => data.updates || [];
  // Worth a look: flagged by its score and not replaced by a newer version since.
  const flagged = () => updates().filter((u) => u.suspect && !u.replaced);
  const go = (to) => { page = to; gameOpen = null; render(); scrollTo(0, 0); };
  const openUpdate = (id) => { selected = { u: id }; showSteps = false; go("updates"); };

  // --- Left side -------------------------------------------------------------------------
  // The ticker under "Checking your updates" (founder, Dec 15, 2026): only sentences that are true of Diff today;
  // the first and last carry Diff's own measured figures.
  let tick = 0, tickHeld = false;
  const tickerLines = (s) => [
    // Founder, Dec 15, 2026: small and sweet, a few words each.
    s.processor ? `Uses ${s.processor} of the processor.` : null,
    s.memory ? `Uses ${s.memory} of memory at most.` : null,
    "Pauses when a game starts.",
    "Your data stays on this PC.",
    "Never touches games or anti-cheat.",
    "No drivers. No overlays.",
    "Severe problems flagged within 2 hours.",
    "Every update scored out of 10.",
    "Each app compared with its own usual.",
    "Spots lowered hardware limits.",
    "Lists what each update changed.",
    "Changes nothing without your yes.",
    s.updatesRecorded ? `${s.updatesRecorded} updates recorded so far.` : null,
  ].filter(Boolean);
  const showTick = () => {
    const t = document.getElementById("tick"), s = (data && data.service) || {};
    if (!t || !s.running) return;
    const lines = tickerLines(s);
    t.textContent = lines[tick % lines.length];
  };
  setInterval(() => {
    const t = document.getElementById("tick");
    if (!t || tickHeld || document.hidden) return;
    t.classList.add("out");
    setTimeout(() => { tick++; showTick(); t.classList.remove("out"); }, 350);
  }, 10000);
  // Three wavy lines of steam above the coffee cup; app.css moves them.
  function steam() {
    const make = (tag, attrs) => { const n = document.createElementNS("http://www.w3.org/2000/svg", tag); for (const k in attrs) n.setAttribute(k, attrs[k]); return n; };
    const s = make("svg", { class: "steam", viewBox: "0 0 11 9", "aria-hidden": "true" });
    for (const x of [2, 5.5, 9]) s.append(make("path", { d: `M${x} 8.5 q-1.6 -2 0 -4 t0 -4` }));
    return s;
  }
  function renderSide() {
    const nav = document.getElementById("nav");
    const count = data && !data.error ? flagged().length : 0;
    nav.replaceChildren(...PAGES.map(([id, name, color]) => {
      const b = btn(null, () => go(id), glyph(G[id], color), el("span", null, name),
        id === "updates" && count ? el("em", "cnt num", String(count)) : id === "buff" && noBuff() ? el("em", "pr", "Coming soon") : null);
      if (id === page) b.setAttribute("aria-current", "page");
      b.setAttribute("aria-label", name);
      return b;
    }));
    const s = (data && data.service) || {};
    const own = document.getElementById("watch");
    own.className = "own num" + (s.running ? " on" : "");
    const ticker = el("span", "tick");
    ticker.id = "tick";
    ticker.setAttribute("aria-live", "off");
    ticker.addEventListener("mouseenter", () => { tickHeld = true; });
    ticker.addEventListener("mouseleave", () => { tickHeld = false; });
    own.replaceChildren(el("b", null, s.running ? "Checking your updates" : "Not checking"),
      s.running ? ticker : "Diff's background service isn't running, so new updates aren't checked.");
    showTick();
    const ver = document.getElementById("ver");
    ver.replaceChildren(data && data.version ? `Version ${data.version}` : "");
    // A small cup beside the version (founder, Dec 24, 2026: very subtle, no page). Optional; unlocks nothing; never pops up.
    if (data && data.coffee) {
      const cup = btn("cup", () => post({ type: "openCoffee" }), steam(), glyph(G.coffee));
      cup.title = "Buy us a coffee (opens buymeacoffee.com in your browser)";
      cup.setAttribute("aria-label", cup.title);
      ver.append(cup);
    }
    document.getElementById("themes").replaceChildren(...[["auto", "Auto"], ["day", "Day"], ["rose", "Rose"], ["night", "Night"]].map(([id, name]) => {
      const b = btn(null, () => { theme = id; try { localStorage.setItem("theme", id); } catch { /* not kept */ } applyTheme(); renderSide(); }, name);
      b.setAttribute("aria-pressed", String(id === theme));
      if (id === "auto") b.title = "Light or dark, as Windows is set";
      return b;
    }));
  }
  const windowsDark = matchMedia("(prefers-color-scheme: dark)");
  function applyTheme() {
    const now = theme === "auto" ? (windowsDark.matches ? "night" : "day") : theme;
    document.documentElement.dataset.theme = now;
    post({ type: "theme", dark: now === "night" });
  }
  windowsDark.addEventListener("change", applyTheme);

  // --- Home ----------------------------------------------------------------------------------
  function home() {
    const out = [];
    (((headsUp && headsUp.items) || [])).forEach((h, i) => out.push(
      btn("card heads " + (h.level === "bad" ? "bad" : ""), () => { selected = { h: i }; go("updates"); },
        glyph(G.warn), el("span", null, el("b", null, h.title), el("small", null, h.status)), glyph(G.go))));

    const worst = [...flagged()].sort((a, b) => a.score - b.score)[0];
    const n = flagged().length;
    if (data.pc) out.push(pcCard(data.pc), movesCard(data.pc));
    else if (worst) out.push(el("section", "card hero", picture(worst.icon, worst.cat, true),
      el("div", null, el("h1", null, n === 1 ? "One update is worth a look" : `${n} updates are worth a look`),
        el("p", null, `${worst.name}, ${worst.dayText}: ${worst.story.headline}. ${worst.story.body}`),
        el("div", "btns", btn("btn main", () => openUpdate(worst.id), "See what happened"))), bigScore(worst)));
    else {
      const last = updates()[0];
      const tile = el("span", "ico i lg", G.done);
      tile.style.background = "#2E9E44";
      out.push(el("section", "card hero", tile, el("div", null, el("h1", null, "Nothing needs your attention"),
        el("p", null, last ? `Diff found no problems in the updates it measured. The latest was ${last.name}, ${last.dayText}.` : "When something updates, Diff checks it and shows it here."))));
    }
    out.push(summary());

    const apps = data.apps || {}, top = apps.top || [], hw = data.hardware || {};
    const trio = (id, color, title, say, ...body) => {
      const go2 = glyph(G.go); go2.classList.add("go");
      return btn("card", () => go(id), el("div", "tt", glyph(G[id], color), title, go2), el("div", "say", say), ...body);
    };
    const mini = el("div", "mini num");
    top.forEach((a) => mini.append(picture(a.icon, "program"), meter(a.bytes / top[0].bytes, "k3"), el("span", null, a.text)));
    const power = hw.power && el("div", "mt", meter(hw.power.now / hw.power.most, "k4"),
      el("p", "soft num mt", `${Math.round(hw.power.now)} W of the ${Math.round(hw.power.most)} W it can take`));
    if (power) power.style.marginTop = "auto";
    const firstBuff = buffFound()[0];
    out.push(el("div", "trio",
      trio("apps", "k3", "Apps", top[0] ? `${top[0].name} uses the most memory right now` : "Each app's usual and this week", mini),
      trio("gaming", "k4t", "Gaming", hw.title || "Your hardware and games", power),
      noBuff() ? trio("buff", "buff", "Buff", "Coming soon", el("p", "soft", SOON))
        : trio("buff", "buff", "Buff", !buff ? (view ? "Looking for things to clean up…" : "Clean-ups, with your yes") : firstBuff ? firstBuff.title : "Nothing worth cleaning up",
        el("p", "soft", !buff ? "This check changes nothing." : buff.summary))));
    out.push(wholePcCard(), reportCard());
    return out;
  }

  setInterval(() => document.querySelectorAll("[data-due]").forEach((e) => { e.textContent = e.dataset.lead + inTime(+e.dataset.due); }), 30000);

  // "Download the report" (founder, Dec 16, 2026): Windows' Save window; people share the file however they like.
  // Diff sends nothing itself.
  function reportCard() {
    const done = report && report.ok && report.message !== "Choose where to save it…";
    // Founder, Dec 16, 2026: for everyone, in a few words.
    const c = card(el("h2", null, "Your report"),
      el("p", "soft", "Your updates and what Diff measured, in one file. No names or serial numbers."),
      report ? el("p", "mt" + (report.ok ? "" : " warn"), report.message) : null,
      view ? el("div", "btns mt",
        btn("btn" + (done ? "" : " main"), () => { report = { ok: true, message: "Choose where to save it…" }; render(); post({ type: "saveReport" }); }, "Download the report"),
        done ? btn("btn main", () => post({ type: "openReport" }), "Open it") : null)
        : el("p", "note", "Downloading a report works in the Diff app."));
    c.id = "report";
    return c;
  }

  // One score for the whole PC, and how far each update moved it (founder, Dec 14, 2026). The rules are in C# (PcScore.cs).
  const signed = (p) => p === 0 ? "0" : `${p > 0 ? "+" : "−"}${Math.abs(p).toFixed(1)}`;
  function pcCard(pc) {
    const state = pc.score >= 90 ? "ok" : pc.score >= 70 ? "warn" : "bad";
    const areas = el("div", "areas", pc.areas.map((a) => {
      const d = el("div", null, el("b", null, a.name), el("small", null, a.detail));
      d.style.setProperty("--c", a.state === "waiting" ? "var(--line)" : a.state === "cost" ? "var(--k2)" : "var(--k3)");
      return d;
    }));
    return el("section", "card pc num", el("div", "mark " + state, el("b", null, fmt(pc.score)), el("span", null, "PC score, out of 100")),
      el("div", null, el("h1", null, pc.headline), el("p", null, pc.summary), areas));
  }
  function movesCard(pc) {
    // Each bar starts where the one before it ended; the track covers only the range the score moved through.
    let at = 100, low = 100, high = 100;
    const steps = pc.moves.map((m) => { const from = at; at = Math.round((at + m.points) * 10) / 10; low = Math.min(low, at); high = Math.max(high, at); return { m, from, to: at }; });
    const pad = Math.max(0.5, (high - low) * 0.04), lo = low - pad, span = high - lo;
    const symbol = { others: G.apps, startup: G.start, rest: G.drive, limits: G.chip, space: G.drive, memory: G.mem, processor: G.speed };
    const rows = steps.map(({ m, from, to }) => {
      const u = m.opens ? updates().find((x) => x.id === m.opens) : null;
      let pic;
      if (u) pic = picture(u.icon, u.cat);
      else { pic = el("span", "ico i", symbol[m.kind] || G.apps); pic.setAttribute("aria-hidden", "true"); pic.classList.add("plain"); }
      const bar = el("i");
      bar.style.left = `${(Math.min(from, to) - lo) / span * 100}%`;
      bar.style.width = `${Math.abs(to - from) / span * 100}%`;
      bar.style.setProperty("--c", m.points > 0 ? "var(--k3)" : "var(--k2)");
      const track = el("span", "tr", m.points ? bar : null);
      const cells = [pic, el("span", null, el("b", null, m.name), el("small", null, m.detail)), track, el("span", "v", signed(m.points))];
      const node = u ? btn(null, () => openUpdate(u.id), ...cells) : el("div", null, ...cells);
      node.dataset.tip = `${m.name}: ${m.points ? signed(m.points) + " points" : "no effect"}\nPC score from ${fmt(from)} to ${fmt(Math.max(0, to))}`;
      return node;
    });
    const key = el("div", "key", [["Cost points", "k2"], ["Won back points", "k3"]].map(([t, c]) => { const s = el("span", null, t); s.style.setProperty("--c", `var(--${c})`); return s; }));
    const how = el("details", "how", el("summary", null, "How the score works"), el("ul", null, [
      "100 means your PC runs as it usually does. It's compared with its own history, never with other PCs.",
      "Drive writes: every 1% above your PC's usual costs half a point. Writing less only wins back points lost there. An update counts with what its own programs write on average since it was installed, short spikes included.",
      "Start-up: each program that started with Windows for the first time in the last 30 days costs 1 point. Diff counts itself too.",
      "Memory and processor: every 1% above usual costs half a point, once Diff has about 10 days of records.",
      "Hardware limits: every 1% an update lowers one costs half a point. Drive space: every 1% above 90% full costs 1 point.",
      "\"Everything else\" is what's left over: how you used the PC, and anything Diff can't tie to an update's own programs."].map((t) => el("li", null, t))));
    return card(el("div", "ct", el("div", null, el("h2", null, "What moved your score"), el("p", "soft", "Last 30 days. Each bar starts where the one before it ended.")), key),
      el("div", "mv num", rows, el("div", "sumline", el("span"), el("b", null, "Your PC now"), el("span"), el("span", "v", fmt(pc.score)))), how);
  }

  // The last 30 days in three lines (option A, founder, Dec 14, 2026): people want "am I OK?", not 148 blocks to count.
  function summary() {
    const all = updates(), hit = flagged();
    const line = (title, symbol, color, list, small, sentences) => {
      const bad = list.filter((u) => hit.includes(u)), measured = list.some((u) => (u.parts || []).some((p) => p.score != null));
      const chip = bad.length ? el("span", "score warn", `${bad.length} worth a look`)
        : measured ? el("span", "score ok", "Nothing alarming") : el("span", "score none", list.length ? "Not checked yet" : "No updates");
      const tile = el("span", "ico i", symbol);
      tile.setAttribute("aria-hidden", "true"); tile.style.background = `var(--${color})`;
      const said = sentences.filter(Boolean).join(" ");
      const b = btn(null, () => { const u = bad[0] || list[0]; if (u) openUpdate(u.id); else go("updates"); }, tile,
        el("span", null, el("b", null, title), el("small", "num", small)), el("span", "txt", said || (list.length ? `The newest is ${list[0].name}, ${list[0].dayText}.` : "Nothing in the last 30 days.")), chip);
      return b;
    };
    const look = (list) => { const u = list.filter((x) => hit.includes(x)).sort((x, y) => x.score - y.score)[0]; return u ? `${u.name}: ${u.story.headline.charAt(0).toLowerCase()}${u.story.headline.slice(1)}.` : null; };
    // The same thing failing again and again is one fact, not many.
    const failing = (list) => {
      const failed = list.filter((u) => u.failed), by = new Map();
      failed.forEach((u) => by.set(u.name, (by.get(u.name) || 0) + 1));
      const [name, times] = [...by].sort((x, y) => y[1] - x[1])[0] || [];
      return !name ? null : times >= 3 ? `${name} failed to install ${times} times.` : `${plural(failed.length, "update")} failed to install.`;
    };
    const win = all.filter((u) => u.cat === "windows"), drv = all.filter((u) => u.cat === "driver"), apps = all.filter((u) => u.cat === "store" || u.cat === "desktop");
    const sec = win.find((u) => u.security && !u.failed && /security update/i.test(u.name));
    const limits = all.filter((u) => u.cat === "windows" || u.cat === "driver").flatMap((u) => u.parts || []).filter((p) => p.name === "Hardware limits" && p.score != null);
    const gpu = drv.find((u) => /geforce|radeon|\barc\b/i.test(u.name) && !u.failed), bios = drv.find((u) => u.kind === "BIOS" && !u.failed);
    const to = (u) => u.versions.split(" → ").pop();
    return card(el("h2", null, "Your last 30 days"), el("div", "sumr",
      line("Windows", G.win, "k3", win, plural(win.length, "update"),
        [look(win), sec && `${sec.dayText.split(" ").pop()}'s security update is in.`, win.length > 0 && limits.length > 0 && limits.every((p) => p.score === 5) && "Your hardware limits stayed the same.", failing(win)]),
      line("Drivers and BIOS", G.chip, "k4", drv, plural(drv.length, "update"),
        [look(drv), gpu && `Graphics driver ${to(gpu)} ${gpu.score == null ? "is in." : `scored ${fmt(gpu.score)} out of 10${gpu.scoreStage === "Final" ? "" : " so far"}.`}`, bios && `The BIOS is now ${to(bios)}.`, failing(drv)]),
      line("Apps", G.apps, "k1", apps, `${plural(apps.length, "update")}, ${plural(new Set(apps.map((u) => u.name)).size, "app")}`, [look(apps), failing(apps)])),
    el("div", "foot", btn("lnk", () => go("updates"), `See all ${plural(all.length, "update")}`), el("span", "soft", "Checked against your PC's own history")));
  }

  // --- Updates ----------------------------------------------------------------------------------
  function updatesPage() {
    const all = updates(), hs = (headsUp && headsUp.items) || [];
    if (!all.length && !hs.length) return [empty("No updates in the last 30 days", "When something updates, Diff records it here.")];
    if (!selected || (selected.u !== undefined && !all.some((u) => u.id === selected.u)) || (selected.h !== undefined && !hs[selected.h])) {
      const first = flagged()[0] || all[0];
      selected = first ? { u: first.id } : { h: 0 };
    }
    const list = el("section", "card list");
    list.id = "list";
    const item = (u) => {
      const b = btn(null, () => { selected = { u: u.id }; showSteps = false; render(); }, picture(u.icon, u.cat),
        el("span", "cut", el("b", null, u.name), el("small", "num cut", stageLine(u) || (u.versions ? u.versions.replace(" → ", " to ") : u.kind))), scoreChip(u));
      b.setAttribute("aria-pressed", String(selected.u === u.id));
      return b;
    };
    if (hs.length) list.append(el("h3", "alert", "Heads-up"), ...hs.map((h, i) => {
      const tile = el("span", "ico i", G.warn); tile.style.background = h.level === "bad" ? "var(--badFill)" : "var(--k2)";
      const b = btn(null, () => { selected = { h: i }; render(); }, tile, el("span", "cut", el("b", null, h.title), el("small", "cut", h.status)), el("span"));
      b.setAttribute("aria-pressed", String(selected.h === i));
      return b;
    }));
    // Flagged updates first, so a bad one is never lost among the rest (founder, Dec 10).
    if (flagged().length) list.append(el("h3", "alert", "Worth a look"), ...flagged().map(item));
    let day = null;
    all.forEach((u) => { if (u.day !== day) { day = u.day; list.append(el("h3", null, u.dayText)); } list.append(item(u)); });
    if (headsUp && !hs.length) list.append(el("p", "note", headsUp.summary));
    return [el("div", "duo", list, el("div", "det", selected.h !== undefined ? headsUpDetail(hs[selected.h]) : updateDetail(all.find((u) => u.id === selected.u))))];
  }

  function headsUpDetail(h) {
    const tile = el("span", "ico i lg", G.warn);
    tile.style.background = h.level === "bad" ? "var(--badFill)" : "var(--k2)";
    const link = h.sourceUrl ? btn("link", () => post({ type: "openSource", url: h.sourceUrl }), "Read it in your browser") : null;
    // All the details (founder, Dec 15, 2026): what it is, how it affects you, what was found here, what to do, the source.
    const d = el("details", "card", el("summary", null, "All the details"));
    const add = (title, ...kids) => d.append(el("h3", null, title), ...kids.filter(Boolean));
    if (h.about) add("What it is", el("p", null, h.about));
    add("How it affects you", h.affects ? el("p", null, h.affects) : null, el("p", "soft", `On your PC: ${h.found}`));
    add("What you can do", el("p", null, h.advice));
    add("Where this comes from", el("p", null, h.source), link, el("p", "note", headsUp.summary || ""));
    return [el("section", "card dh", tile, el("div", null, el("h1", null, h.title), el("p", null, h.status))),
      card(el("p", null, h.sentence), el("p", "note", `From ${h.source}.`)), card(el("h2", null, "What you can do"), el("p", "mt", h.advice)), d];
  }

  const PART = { "Drive writes": G.drive, "Memory": G.mem, "Processor": G.speed, "Space used": G.box, "Hardware limits": G.chip, "Background": G.start };
  function updateDetail(u) {
    const st = u.story, out = [];
    out.push(el("section", "card dh", picture(u.icon, u.cat, true), el("div", null, el("h1", null, st.headline),
      // The check card shows the day of 7, so the header doesn't repeat it (founder, Dec 16, 2026: headers the same size).
      withTip(el("p", "num", `${u.name}${u.versions ? " " + u.versions.replace(" → ", " to ") : ""}, ${u.whenLong}.${u.speedUp ? "" : ` ${u.checking}.`}${u.security ? " Security fix." : ""}`),
        [`${u.name}${u.versions ? " " + u.versions.replace(" → ", " to ") : ""}`, `${u.whenLong}. ${u.checking}.`])), bigScore(u)));

    if (st.chart.length) {
      const most = Math.max(...st.chart.map((b) => b.value));
      const cols = el("div", "cols num", st.chart.map((b) => {
        const bar = el("i"); bar.style.height = `${Math.max(2, b.value / most * 138)}px`; bar.style.setProperty("--c", b.bad ? "var(--badFill)" : "var(--k1)");
        return withTip(el("div", null, el("b", null, b.text), bar), [`${b.label}: ${b.text} an hour`, b.note]);
      }));
      const names = el("div", "cx", st.chart.map((b) => el("div", null, b.label, el("small", null, b.note))));
      [cols, names].forEach((x) => x.style.setProperty("--n", st.chart.length));
      out.push(card(el("h2", null, st.chartTitle), st.body ? el("p", "soft", st.body) : null, cols, names));
    } else if (st.body) out.push(card(el("p", null, st.body)));

    // Its own score says how it did against its own past; this says how much that matters for the whole PC.
    // Founder, Dec 16, 2026: "In the grand scheme" was vague. Its own score, then what it did to the PC score.
    if (u.whole) out.push(card(el("h2", null, "How much it matters for your PC"), el("div", "mv num",
      el("div", null, picture(u.icon, u.cat), el("span", null, el("b", null, "By itself"), el("small", null, "Compared with its own past")),
        el("span", null, u.score == null ? "Not scored yet" : `Scored ${fmt(u.score)} out of 10`), el("span", "v", u.score == null ? "–" : fmt(u.score))),
      el("div", null, (() => { const t = el("span", "ico i plain", G.home); t.setAttribute("aria-hidden", "true"); return t; })(),
        el("span", null, el("b", null, "For your whole PC"), el("small", null, u.whole.together)),
        el("span", null, u.whole.detail + ".", u.whole.rank ? el("small", null, u.whole.rank + ".") : null), el("span", "v", u.whole.points ? `${signed(u.whole.points)} points` : "0 points")))));

    // While Diff checks it (founder, Dec 15, 2026: docs/design/after-update.html): the first 2 hours, the checklist,
    // what it changed, and a quick scan for an answer now.
    const ck = u.checks;
    if (ck && ck.watching && (u.warnings || []).length) out.push(el("section", "card band", glyph(G2.eye, "accent"),
      el("p", null, el("b", null, `${plural(u.warnings.length, "early warning")}. `), 'See "All the details".')));
    // Founder, Dec 16, 2026: one "Check now" and three stages, visible without scrolling; then what changed, grouped.
    if (u.speedUp) out.push(checkCard(u));
    if ((u.changes || []).length || (ck && ck.done < ck.total)) out.push(changedCard(u));

    const measured = (u.parts || []).filter((p) => p.score != null), waiting = (u.parts || []).filter((p) => p.score == null);
    const checks = measured.length ? card(el("h2", null, "What was checked"), el("div", "rows", measured.map((p) =>
      row(PART[p.name] || G.done, null, p.name, shortDetail(p.detail), el("span", "score num " + (p.score <= 1 ? "bad" : p.score <= 3 ? "warn" : "ok"), `${fmt(p.score)} of 5`)))),
      waiting.length ? el("p", "note", `Not measured for this update: ${waiting.map((p) => p.name.toLowerCase()).join(", ")}.`) : null) : null;
    const sg = u.suggestion;
    let todo = null;
    if (sg && sg.headline && !(sg.action === "keep" && u.level === "ok")) {
      const steps = el("ol", "steps mt", (sg.steps || []).map((t) => el("li", null, t)));
      steps.hidden = !showSteps;
      todo = card(el("h2", null, "What you can do"), el("p", "mt", sg.headline + (/[.!?]$/.test(sg.headline) ? "" : ".")),
        sg.why && !st.body.includes(sg.why) && sg.why !== u.scoreReason ? el("p", "soft mt", sg.why) : null,
        (sg.steps || []).length ? el("div", "btns mt", btn("btn main", () => { showSteps = !showSteps; render(); }, showSteps ? "Hide the steps" : "Show the steps")) : null, steps,
        el("p", "note", "Diff only suggests: it doesn't change anything on your PC itself."));
    }
    if (checks && todo) out.push(el("div", "half", checks, todo)); else if (checks || todo) out.push(checks || todo);
    if (u.power) out.push(powerCard(u.power));
    out.push(moreDetails(u));
    return out;
  }
  // Memory and power before and after an update (founder, Dec 15, 2026). Facts only: what changed, by how much, since when.
  function powerCard(p) {
    const lines = p.lines || [];
    if (!lines.length && !p.missing) return null;
    const arrow = (d) => d === "up" ? "▲ " : d === "down" ? "▼ " : "";
    return card(el("h2", null, "Memory and power"),
      el("p", "soft", "The 7 days before this update and the days since. The update's own day isn't counted."),
      lines.length ? el("div", "mt", table(["", "Before", "Since", "Change"], lines.map((l) => [withTip(el("span", null, l.what), [l.note]), l.before, l.after, arrow(l.dir) + l.change]))) : null,
      p.missing ? el("p", "note", p.missing) : null,
      lines.length && p.others ? el("p", "note", p.others) : null);
  }

  // Founder, Dec 16, 2026: three stages that fill in by themselves for every new update: a first look after 10 minutes,
  // the early answer after 2 hours, the final result after 7 days. No button: Diff already checks each update.
  const SAID = { ok: "Nothing alarming", watch: "Worth a look", bad: "Problem found" };
  const tone = (l) => l === "bad" ? "bad" : l === "watch" ? "warn" : "ok";
  const pill = (text, cls) => el("span", "pill " + (cls || ""), text);
  // Time left, as "in 1 h 42 min"; kept up to date on screen every 30 seconds (see [data-due] below).
  const inTime = (ms) => { const m = Math.round((ms - Date.now()) / 60000); return m < 1 ? "any moment now" : m < 60 ? `in ${m} min` : `in ${Math.floor(m / 60)} h ${m % 60} min`; };
  const countdown = (lead, ms) => { const e = el("small", "said num", lead + inTime(ms)); e.dataset.due = ms; e.dataset.lead = lead; return e; };
  // Founder, Dec 16, 2026: a status, never "not watched". The first look says where the update stands; the early answer
  // counts down to the next report; the final result as it was.
  function checkCard(u) {
    const s = u.speedUp, ck = u.checks;
    const on = ["asked", "running", "waiting"].includes(s.state), ended = s.state === "done" || s.state === "stopped";
    const stage = (cls, symbol, name, when, state, line, onClick) => {
      if (typeof line === "string") line = /^Nothing alarming/.test(line) ? null : el("small", "said", line); // the label already says so
      const kids = [el("span", "dot", glyph(symbol)), el("span", null, el("b", null, name), el("small", null, when), state, line)];
      return onClick ? btn("ckt " + cls, onClick, ...kids) : el("div", "ckt still " + cls, ...kids);
    };
    // Founder, Dec 16, 2026: three phases, Before · Now · Verdict (docs/concept.md: History, Watch, Verdict).
    // Before: what the update's own apps did in the 7 days before it, from Windows' records.
    const rows = (u.beforeAfter || []).slice(0, 2);
    const next = s.nextReportMs ? countdown("With the next report, ", s.nextReportMs) : "With the next daily report.";
    const before = stage("ck-q", G2.history, "Before", "the 7 days before it", null,
      rows.length ? el("small", "said", rows.map((r) => `${r.app}: ${r.before === "Didn't run" ? "didn't run" : r.before.replace(" · ", " an hour, ")}`).join(". ") + ".") : next);
    // Now: the newest reading of the update's own apps: the first look (10 minutes), the early answer (2 hours) or the
    // latest rig test (founder, Dec 16, 2026); while the watch runs, a countdown to its next answer.
    const said = (h) => /^Nothing alarming/.test(h || "") ? null : el("small", "said", h);
    const readings = [
      s.doneMs && { ms: s.doneMs, when: "after 2 hours of watching", level: s.level, headline: s.headline },
      s.firstAtMs && { ms: s.firstAtMs, when: "first look, after 10 minutes", level: s.firstLevel, headline: s.firstHeadline },
      s.test && { ms: s.test.atMs, when: `rig test at ${s.test.at}`, level: s.test.level, headline: s.test.headline },
    ].filter(Boolean).sort((x, y) => y.ms - x.ms);
    const coming = s.paused ? el("small", "said", "Paused while a game runs.")
      : s.state === "running" && s.firstDueMs ? countdown("First look ", s.firstDueMs)
      : on && s.untilMs ? countdown("Early answer ", s.untilMs)
      : !on && s.state !== "done" && s.nextReportMs ? countdown("Next report ", s.nextReportMs) : null;
    let now;
    if (readings.length) {
      const r = readings[0];
      now = stage("ck-f", G.speed, "Now", r.when, pill(SAID[r.level] || "Done", tone(r.level)), el("span", null, said(r.headline), coming));
    } else if (on) now = stage("ck-f", G.speed, "Now", "watching closely",
      s.paused ? pill("Paused", "warn") : s.state === "running" ? pill(s.firstDue ? `First look at ${s.firstDue}` : "First look any moment", "run") : pill("Starting…", "run"), coming);
    else now = stage("ck-f", G.speed, "Now", "so far", SAID[u.level] ? pill(SAID[u.level], tone(u.level)) : null, el("span", null, said(u.story.headline), coming));
    // Final result: the 7-day check, always going on. A click shows what it looks at.
    const openList = !!checkOpen[u.id];
    const final = stage("ck-s" + (openList ? " on" : ""), G2.clock, "Verdict", "after 7 days of use", pill(`Day ${s.day} of 7`, "ok"),
      `Comes by itself on ${s.final}.`, ck ? () => { checkOpen[u.id] = !openList; render(); } : null);
    if (ck) withTip(final, ["Compares your PC before and after, while you use it as usual.", "Click to see what it looks at."]);

    const list = (items, cls) => (items || []).length ? el("ul", "mt", items.map((x) => el("li", cls, x))) : null;
    const more = ended && ((s.found || []).length > 1 || (s.measured || []).length || (s.elsewhere || []).length || s.note)
      ? el("details", "mt", el("summary", null, "What was measured"), list((s.found || []).slice(1)), list(s.measured, "soft"),
        (s.elsewhere || []).length ? [el("p", "mt soft", "Elsewhere on your PC, not counted against this update:"), list(s.elsewhere)] : null,
        s.note ? el("p", "note", s.note) : null) : null;
    return card(el("h2", null, "Status"),
      el("div", "ckbar mt", before, now, final),
      s.paused ? el("div", "ckp", ...pausedPanel(s.paused, s.keepGoing, () => post({ type: "speedUpKeepGoing", id: u.id }), "Its answers come later by as long as the game runs.", null)) : null,
      openList && ck ? el("div", "ckp", ...standardPanel(ck)) : null,
      more);
  }
  // A short line for the updates list: where its check stands.
  const stageLine = (u) => {
    const s = u.speedUp;
    if (!s) return null;
    if (s.state === "running" && s.paused) return "Watch paused for a game";
    const newest = [[s.doneMs, "Early answer", s.level], [s.firstAtMs, "First look", s.firstLevel], [s.test && s.test.atMs, "Rig test", s.test && s.test.level]]
      .filter((x) => x[0]).sort((x, y) => y[0] - x[0])[0];
    if (newest) return `${newest[1]}: ${(SAID[newest[2]] || "done").toLowerCase()}`;
    if (s.state === "running") return `Watching, first look ${s.firstDue ? "at " + s.firstDue : "soon"}`;
    if (s.state === "asked" || s.state === "waiting") return "Watch starting";
    return null;
  };


  function standardPanel(ck) {
    if (!ck || ck.done >= ck.total) return [el("p", "soft", "All checks done.")];
    const STATE = { done: [G.done, "ok", "Done"], measuring: [G2.clock, "accent", "Measuring"], waiting: [G2.wait, "soft", "Waiting"], none: [G2.none, "soft", "Not possible"] };
    return [el("div", "cks", ck.checks.map((c) => el("div", c.state, glyph(STATE[c.state][0], STATE[c.state][1]), el("span", null, c.name),
      meter(c.share, c.state === "done" ? "k3" : "accent"), el("span", "st", STATE[c.state][2]))))];
  }

  // Founder, Dec 15, 2026: the raw list looked alarming. Grouped by kind, in plain words; the full list one click away.
  const AREA = {
    "Scheduled tasks": [G2.clock, "Scheduled jobs", "Jobs Windows runs by itself at set times."],
    "Services": [G.apps, "Background services", "Parts of Windows that run without a window."],
    "Start-up items": [G.start, "Starts with Windows", null],
    "Drivers": [G.chip, "Drivers", null],
    "Apps": [G.box, "Apps", null],
    "Updates": [G.win, "Other updates", null],
    "Drive space": [G.drive, "Drive space", null],
    "Power settings": [G.power, "Power settings", null],
  };
  function summarize(area, items) {
    const n = (re) => items.filter((c) => re.test(c.sentence)).length;
    const parts = (pairs) => pairs.filter(([k]) => k > 0).map(([k, t]) => `${k} ${t}`).join(", ");
    if (area === "Scheduled tasks") return parts([[n(/added/), "added"], [n(/removed/), "removed"], [n(/^Scheduled task [^a].*switched on$/), "switched on"], [n(/^Scheduled task [^a].*switched off$/), "switched off"]]) || `${items.length} changed`;
    if (area === "Services") {
      const auto = n(/now starts automatically/), need = n(/now starts only when needed/);
      return parts([[auto, auto === 1 ? "now starts automatically" : "now start automatically"], [need, need === 1 ? "now starts only when needed" : "now start only when needed"], [items.length - auto - need, "changed"]]);
    }
    if (area === "Drive space") return items.map((c) => { const m = /^Drive (\w:) ([\d.,]+ \w+) (more|less) used/.exec(c.sentence); return m ? `${m[1]} ${m[2]} ${m[3]}` : c.sentence; }).join(", ");
    if (area === "Drivers") return `${plural(items.length, "driver")} updated or added`;
    if (area === "Apps" || area === "Updates") return `${items.length} installed or updated with it`;
    if (items.length <= 2) return items.map((c) => c.sentence.replace(/^Starts with Windows now: /, "")).join("; ");
    return `${items.length} changes`;
  }
  function changedCard(u) {
    const all = u.changes || [], groups = new Map();
    all.forEach((c) => { if (!groups.has(c.Area || c.area)) groups.set(c.Area || c.area, []); groups.get(c.Area || c.area).push({ sentence: c.sentence || c.Sentence }); });
    const rows = [...groups].map(([area, items]) => {
      const [symbol, name, what] = AREA[area] || [G.apps, area, null];
      return row(symbol, null, name, null, el("span", "soft num sum", summarize(area, items)));
    });
    const full = el("details", "mt", el("summary", null, `Show all ${all.length}`), el("ul", "mt", all.map((c) => el("li", null, c.sentence || c.Sentence))));
    return card(el("h2", null, "What's different since this update"),
      all.length ? [el("div", "rows chg mt", rows), full]
        : el("p", "mt", u.changed || "Nothing recorded yet."),
      u.together > 0 ? el("p", "note", `Installed with ${plural(u.together, "other update")}; any of them may have made these.`) : null);
  }

  // The quick scan (docs/update-check-journey.md): about 10 minutes, the PC stays usable, stops if a game starts.
  // One quick scan covers the whole PC, so the same result shows on every update's page.
  // Founder, Dec 15, 2026: a game pauses a check; the person may keep it going (an offline game, a campaign), except
  // with anti-cheat games, where Diff never measures.
  function pausedPanel(game, mayKeepGoing, keepGoing, later, stop) {
    return [el("p", null, el("b", null, `Paused while ${game} runs.`), " Nothing is measured until it closes; then it carries on where it left off. ", later),
      el("div", "btns mt",
        mayKeepGoing ? withTip(btn("btn main", keepGoing, "Keep measuring anyway"), ["The game's own activity will be included in the results."]) : null,
        stop ? btn("btn", stop, "Stop and show what it found") : null),
      mayKeepGoing ? null : el("p", "note", "Diff doesn't measure while a game with anti-cheat runs, or one it can't check for anti-cheat.")];
  }

  function quickPanel() {
    const s = scan || { state: "idle" };
    if (s.state === "paused")
      return pausedPanel(s.game, s.keepGoing, () => { scan = { ...s, state: "running" }; post({ type: "scanKeepGoing" }); render(); },
        `${fmt(s.minute)} of ${s.of} minutes measured so far.`, () => post({ type: "scanStop" }));
    if (s.state === "running")
      return [meter(s.minute / s.of, "accent"), el("div", "btns mt", btn("btn", () => post({ type: "scanStop" }), "Stop and show what it found"))];
    return [el("p", `verdict ${tone(s.level)}`, `${s.title} · ${s.at}`),
      s.findings.length ? el("ul", "mt", s.findings.map((f) => el("li", null, f.sentence))) : null,
      el("details", "mt", el("summary", null, "What was measured"), el("ul", "mt", s.lines.map((x) => el("li", "soft", x))), (s.notes || []).length ? el("p", "note", s.notes.join(" ")) : null),
      el("div", "btns mt", btn("btn", () => post({ type: "scanStart" }), "Test again"))];
  }

  // Founder, Dec 16, 2026: the 10-minute measurement of every app, on Home: "Test my rig".
  function wholePcCard() {
    const s = scan || { state: "idle" }, idle = !["running", "paused", "done"].includes(s.state);
    const go = btn("btn main", () => post({ type: "scanStart" }), "Test my rig");
    return card(el("div", "ct", el("div", null, el("h2", null, "Test my rig"),
      el("p", "soft", "10 minutes, every app: drive writes, memory, processor and power. Each update's page shows its own apps' part. P.S. Playing a game during the test pauses it.")),
      idle && view ? go : s.state === "running" ? pill(`Minute ${Math.min(s.of, Math.floor(s.minute) + 1)} of ${s.of}`, "run") : s.state === "paused" ? pill("Paused", "warn") : null),
      idle ? (view ? null : el("p", "note", "Checking works in the Diff app.")) : el("div", "mt", ...quickPanel()));
  }

  // Long explanations belong in the chart's sentence and the details below; here, only the short part.
  const shortDetail = (t) => t.length > 110 ? (/\((\d+x more)/.exec(t) ? `${/\((\d+x more)/.exec(t)[1].replace("x", "×")} right after the update` : t) : t;

  function moreDetails(u) {
    const d = el("details", "card", el("summary", null, "All the details"));
    const add = (title, ...kids) => d.append(el("h3", null, title), ...kids.filter(Boolean));
    // For anything flagged (founder, Dec 15, 2026): what it is, what it usually does, how it affects you, what to do.
    const x = u.explain;
    if (x) {
      add("What it is", el("p", null, x.whatItIs), x.source ? el("p", "note", `From ${x.source}.`) : null);
      if (x.usually.length) add("What it usually does on your PC", el("ul", null, x.usually.map((t) => el("li", null, t))));
      add("How it affects you", el("ul", null, x.affects.map((t) => el("li", null, t))));
      add("What you can do", el("p", null, x.toDo), x.stepsLead ? el("p", "mt", x.stepsLead) : null,
        x.steps.length ? el("ol", "steps mt", x.steps.map((t) => el("li", null, t))) : null);
      add("What Windows recorded", el("p", null, u.describe));
    } else add("What it is", el("p", null, u.describe));
    if ((u.warnings || []).length) add("Early warnings around this update", el("ul", null, u.warnings.map((t) => el("li", null, t))));
    add("What changed on your PC", (u.changes || []).length ? el("ul", null, u.changes.map((c) => el("li", null, c.sentence)))
      : el("p", null, u.changed || "Nothing recorded: no apps, drivers, services, scheduled tasks or start-up items changed."),
      u.together > 0 ? el("p", "note", `Installed together with ${plural(u.together, "other update")}; changes recorded in the same check can come from any of them.`) : null);
    const beforeAfter = (rows) => table(["App", "Before", "Since the update", "Change"], rows.map((r) => [r.app, r.before, r.after, r.change]));
    if ((u.beforeAfter || []).length) add("Drive writes an hour, before and after", beforeAfter(u.beforeAfter));
    if ((u.elsewhere || []).length) add("Biggest changes elsewhere on your PC since then", beforeAfter(u.elsewhere));
    if ((u.parts || []).length) add("How the score works", el("p", null, "Each part is out of 5: 5 is as good as before or better. The update's score is the average, out of 10. One bad part pulls it down hard: a part at 1 caps the update at 4, a part at 2.5 or less caps it at 7."),
      ...u.parts.map((p) => el("p", "soft", `${p.name}: ${p.score == null ? "" : fmt(p.score) + " of 5. "}${p.detail}`)));
    if (u.beforeAfterNote) d.append(el("p", "note", u.beforeAfterNote));
    return d;
  }

  // "All the details" for something that stands out (founder, Dec 15, 2026): the same four parts as on Updates.
  function explainDetails(x) {
    const d = el("details", "xd mt", el("summary", null, "All the details"));
    const add = (title, ...kids) => d.append(el("h3", null, title), ...kids.filter(Boolean));
    add("What it is", el("p", null, x.whatItIs), x.source ? el("p", "note", `From ${x.source}.`) : null);
    if (x.usually.length) add("What it usually does on your PC", el("ul", null, x.usually.map((t) => el("li", null, t))));
    add("How it affects you", el("ul", null, x.affects.map((t) => el("li", null, t))));
    add("What you can do", el("p", null, x.toDo), x.steps.length ? el("ol", "steps mt", x.steps.map((t) => el("li", null, t))) : null);
    d.addEventListener("click", (e) => e.stopPropagation()); // opening it doesn't close the app's row
    return d;
  }

  function table(heads, rows) {
    const t = el("table", "tbl num", el("tr", null, heads.map((h) => el("th", null, h))), rows.map((cells) => el("tr", null, cells.map((c) => el("td", null, c)))));
    return el("div", "tblw", t);
  }

  // --- Apps ---------------------------------------------------------------------------------------
  function appsPage() {
    const all = (data.apps && data.apps.list) || [];
    if (!all.length) return [empty("No app records yet", "Diff's background service collects them.")];
    const shown = appFilter === "All" ? all : all.filter((a) => (a.cats || []).includes(appFilter));
    const filters = el("div", "filters", ((data.apps || {}).filters || []).map((f) => {
      const b = btn(null, () => { appFilter = f; render(); }, f); b.setAttribute("aria-pressed", String(f === appFilter)); return b;
    }));
    const most = Math.max(1, ...all.flatMap((a) => (a.days || []).map((d) => d.mb || 0)));
    const size = (mb) => mb >= 1000 ? `${(mb / 1024).toFixed(1)} GB` : `${Math.round(mb)} MB`;
    const t = el("table", "tbl num", el("tr", null, el("th", null, "App"), el("th", null, "Memory, last 5 days"), el("th", "r", "Memory now"),
      el("th", "r", "Usually writes a day"), el("th", "r", "This week"), el("th")));
    shown.forEach((a) => {
      const open = appOpen === a.exe;
      const toggle = btn(null, (e) => { e.stopPropagation(); appOpen = open ? null : a.exe; render(); }, a.name);
      toggle.setAttribute("aria-expanded", String(open));
      const spark = withTip(el("div", "sp", (a.days || []).map((d) => { const b = el("i"); b.style.height = `${(d.mb || 0) / most * 34}px`; return b; })),
        (a.days || []).map((d) => `${d.day}: ${d.mb == null ? "no record" : size(d.mb)}`));
      const state = a.level === "bad" ? "bad" : a.level === "watch" ? "warn" : a.chip === "Usual" ? "ok" : "none";
      const r = el("tr", "row", el("td", null, el("span", "ap", picture(a.icon, "program"), el("span", null, toggle, el("small", null, a.exe)))), el("td", null, spark),
        el("td", "r", a.memoryNow || "–"), el("td", "r soft", a.writesUsual || "–"), el("td", "r", a.writesNow || "–"),
        el("td", "r", el("span", "score " + state, a.chip), a.chipAbout ? el("small", null, a.chipAbout) : null));
      r.addEventListener("click", () => { appOpen = open ? null : a.exe; render(); });
      t.append(r);
      if (open) {
        const cell = el("td", null, el("p", null, a.verdict), el("p", "soft", a.detail),
          el("div", "mt", table(["", "Usually", a.nowLabel], [[a.metric, a.usual, a.now], ...(a.metrics || []).map((m) => [m.name, m.before, m.after])])),
          a.explain ? explainDetails(a.explain) : null);
        cell.colSpan = 6;
        t.append(el("tr", "more", cell));
      }
    });
    const title = (all.find((a) => a.headline) || {}).headline || "Your apps are behaving as usual";
    return [el("div", "top", el("h1", null, title), filters), card(shown.length ? el("div", "tblw", t) : el("p", null, "No apps stand out here.")),
      el("p", "soft", (data.apps || {}).note || "")];
  }

  // --- Gaming ---------------------------------------------------------------------------------------
  const HW = { "Graphics card speed": G.speed, "Connection to the motherboard": G.plug, "Memory speed": G.mem, "BIOS": G.chip, "Graphics driver": G.box, "Secure Boot": G.lock, "Processor virtualization": G.virt };
  function gamingPage() {
    const games = ((data.gaming || {}).games) || [];
    if (gameOpen) { const g = games.find((x) => x.exe === gameOpen); if (g) return gamePage(g); gameOpen = null; }
    const h = data.hardware || {}, out = [el("h1", null, h.title || "Your hardware and games")];
    if (h.power) {
      const share = h.power.now / h.power.most * 100;
      const up = el("span", "up", `${Math.round(h.power.now)} W now`), dn = el("span", "dn", `${Math.round(h.power.most)} W is the most it can take`);
      up.style.left = `${Math.max(12, share)}%`; dn.style.left = "100%";
      out.push(card(el("h2", null, h.card || "Graphics card"), el("p", "soft", `${h.headline} ${h.sub}`), el("div", "pw num", meter(share / 100, "k4"), up, dn)));
    } else out.push(card(el("h2", null, h.card || "Graphics card"), el("p", "soft", `${h.headline || ""} ${h.sub || ""}`)));
    const lowered = (h.changes || []).filter((c) => c.level === "watch").length;
    const tiles = (h.rows || []).filter((r) => r.label !== "Graphics card power").map((r) => {
      const c = el("div", "card", glyph(HW[r.label] || G.chip, "k4t"), el("small", null, r.label), el("b", "num", r.short || r.value),
        r.tag ? el("div", "mt", el("span", "score " + (r.level === "watch" ? "warn" : "ok"), r.tag)) : null);
      return withTip(c, [r.value, r.note].filter(Boolean));
    });
    tiles.push(el("div", "card", glyph(G.shield, "k4t"), el("small", null, "Limits an update lowered"), el("b", "num", lowered ? String(lowered) : "None recorded")));
    out.push(el("div", "tiles", tiles));

    const recent = games.flatMap((g) => (g.sessions || []).map((s) => ({ g, s }))).sort((a, b) => (b.s.at || "").localeCompare(a.s.at || "")).slice(0, 6);
    const play = card(el("h2", null, "Recent games"), recent.length ? el("div", "rows num", recent.map(({ g, s }) =>
      btn(null, () => { gameOpen = g.exe; gameResult = null; render(); scrollTo(0, 0); }, glyph(G.gaming, "k4t"),
        el("span", null, g.name, el("small", null, s.when + (s.fps ? ` · ${s.fps} FPS on average` : ""))), el("span", s.known === false ? "soft" : null, s.length))))
      : el("p", "soft mt", "When you play, Diff records each game here."), recent.length ? el("p", "note", "Open a game for its sessions and gaming score.") : null,
      (data.gaming || {}).others ? el("p", "note", data.gaming.others) : null);
    const changes = h.changes || [];
    const changed = card(el("h2", null, "What changed"), changes.length ? el("div", "rows num", changes.slice(0, 8).map((c) =>
      row(c.level === "watch" ? G.warn : G.chip, c.level === "watch" ? "warn" : "k4t", c.sentence, null, el("span", "soft", c.date))))
      : el("p", "soft mt", "No graphics driver or BIOS changes in the last 90 days."));
    out.push(el("div", "half", play, changed), el("p", "soft", `${h.note || ""} Diff only reads these settings; it never changes them.`));
    (h.problems || []).forEach((p) => out.push(el("p", "soft", "Couldn't read " + p)));
    return out;
  }

  function gamePage(g) {
    const out = [el("div", null, btn("btn", () => { gameOpen = null; render(); }, "Back to Gaming")),
      el("section", "card dh", picture(null, "game", true), el("div", null, el("h1", null, g.name), el("p", null, g.verdict)))];
    if (g.score) {
      out.push(card(el("div", "ct", el("h2", null, "Gaming score"), el("span", "score " + (g.score.measured ? "ok" : "none"), g.score.state)),
        el("p", "mt", "Frame rate, 1% lows and stutters while you play, counted from outside the game (Windows' own frame records). Nothing is put into the game, read from it or drawn over it; nothing is written until it closes."),
        g.score.antiCheat ? el("p", "soft mt", g.score.antiCheat) : null, gameResult ? el("p", "mt", gameResult.message) : null,
        view && !g.score.blocked ? el("div", "btns mt", btn("btn", () => { gameResult = null; post({ type: "gameChoice", exe: g.exe, measure: !g.score.measured }); }, g.score.measured ? "Stop measuring" : "Measure this game…")) : null));
    }
    if (g.byDriver) out.push(card(el("h2", null, "Gaming score by graphics driver"), el("p", "mt", g.byDriver.sentence),
      el("div", "mt", table(["Graphics driver", "Sessions", "FPS (average)", "1% low FPS", "Stutters a minute"], g.byDriver.rows.map((r) => [r.driver, String(r.sessions), r.fps, r.low1, r.stutters])))));
    const timed = (g.sessions || []).filter((s) => s.timeline);
    if (timed.length) out.push(momentCard(timed));
    const frames = (g.sessions || []).some((s) => s.fps);
    out.push(card(el("h2", null, "When it ran"), el("div", "mt", table(["Started", "How long", "Graphics driver", "BIOS", ...(frames ? ["FPS", "1% low", "Stutters a minute"] : [])],
      (g.sessions || []).map((s) => [s.when, s.length, s.driver, s.bios, ...(frames ? [s.fps || "–", s.low1 || "–", s.stutters || "–"] : [])])))));
    out.push(el("p", "soft", (data.gaming || {}).note || ""));
    return out;
  }

  // Moment by moment (founder, Dec 22, 2026): when the slow frames came in one session. Idea from Stuttometer; none of its code.
  let momentAt = null;
  function momentCard(timed) {
    const s = timed.find((x) => x.at === momentAt) || timed[0], t = s.timeline;
    const most = Math.max(1, ...t.bars.map((b) => b.slow));
    const bars = el("div", "days", t.bars.map((b) => {
      const i = el("i"); i.style.height = `${Math.max(2, b.slow / most * 110)}px`;
      i.style.setProperty("--c", b.slow ? "var(--k4)" : "var(--line)");
      return withTip(el("div", null, i), [`From ${b.from}`, `${b.slow} slow frame${b.slow === 1 ? "" : "s"}`, `Slowest frame: ${fmt(b.worst)} ms`, `${b.fps} FPS on average`]);
    }));
    const pick = timed.length > 1 ? el("div", "btns mt", timed.slice(0, 6).map((x) => {
      const b = btn("btn", () => { momentAt = x.at; render(); }, x.when);
      b.setAttribute("aria-pressed", String(x === s));
      return b;
    })) : null;
    const first = t.bars[0], last = t.bars[t.bars.length - 1];
    return card(el("h2", null, "Moment by moment"), el("p", "soft", `${s.when}. Each bar is ${t.step}; taller means more slow frames.`), pick,
      el("p", "mt", t.sentence), el("div", "mt", bars),
      el("div", "dx soft num", el("span", null, first.from), el("span", null, `Most in one bar: ${most}`), el("span", null, last.from)),
      el("p", "note", `A slow frame took more than 2.5 times as long as a typical frame (here about ${t.slowOver}). Diff only counts frames while you play; it doesn't look at what else was busy, so it can't say why a moment was slow.`));
  }

  // --- Power (founder, Dec 15, 2026: everything about power and battery Diff can show) -----------------------
  // Daily bars, one per day, with marked days (e.g. a graphics driver installed) named under the chart, not by colour alone.
  function dayBars(points, unit, color, marks) {
    if (!points || !points.length) return null;
    const most = Math.max(0.001, ...points.map((p) => p.value || 0));
    const marked = (p) => (marks || []).filter((m) => m.day === p.day);
    const bars = el("div", "days", points.map((p) => {
      const i = el("i"); i.style.height = `${Math.max(2, (p.value || 0) / most * 110)}px`;
      i.style.setProperty("--c", marked(p).length ? "var(--k2)" : `var(--${color})`);
      return withTip(el("div", null, i), [`${p.label}: ${p.value == null ? "not measured" : p.value + " " + unit}`, ...marked(p).map((m) => m.label)]);
    }));
    const shown = (marks || []).filter((m) => points.some((p) => p.day === m.day));
    const key = shown.length ? el("p", "note", (() => { const sw = el("span", "swatch"); sw.style.background = "var(--k2)"; return sw; })(), shown.map((m) => m.label).join("; ") + ".") : null;
    return [bars, el("div", "dx soft num", el("span", null, points[0].label), el("span", null, `Highest: ${fmt(most)} ${unit}`), el("span", null, points[points.length - 1].label)), key];
  }
  function powerPage() {
    const p = data.power;
    if (!p) return [empty("Power", "Diff's records aren't available.")];
    const out = [el("h1", null, p.hasBattery ? "Power and battery" : "Power")];
    const b = p.battery;
    if (b) {
      const tiles = [["Battery health", b.health ? `${b.health} of when new` : "Not known yet", b.full && b.design ? `Holds ${b.full}; ${b.design} when new.` : null],
        ["Charge cycles", b.cycles != null ? String(b.cycles) : "Not reported", "How many full charges it has been through."]];
      const last = (b.days || []).filter((d) => d.inUse != null).slice(-7), sleepD = (b.days || []).filter((d) => d.asleep != null).slice(-7);
      const avg = (l, k) => l.length ? (l.reduce((s, d) => s + d[k], 0) / l.length) : null;
      tiles.push(["In use on battery", avg(last, "inUse") != null ? `${fmt(avg(last, "inUse"))} W` : "Not measured yet", "Average of the last 7 days with time on battery."]);
      tiles.push(["Asleep on battery", avg(sleepD, "asleep") != null ? `${fmt(avg(sleepD, "asleep"))} W` : "Not measured yet", "Battery used while asleep, from Windows' own records."]);
      out.push(el("div", "tiles", tiles.map(([n, v, t]) => withTip(el("div", "card", glyph(G.battery, "k2"), el("small", null, n), el("b", "num", v)), [t].filter(Boolean)))));
      const inUse = (b.days || []).map((d) => ({ day: d.day, label: d.label, value: d.inUse }));
      out.push(card(el("h2", null, "Battery used while in use, per day"), el("p", "soft", "Watts on average while on battery, from Windows' own battery records."),
        dayBars(inUse, "W", "k1", ((p.gpu || {}).drivers || []).map((x) => ({ day: x.day, label: `Graphics driver ${x.version} installed on ${x.label}` }))) || el("p", "soft mt", b.note || "No time on battery in the last 30 days."),
        b.capacityChange ? el("p", "note", b.capacityChange) : null));
    }
    const g = p.gpu;
    if (g) {
      const marks = (g.drivers || []).map((x) => ({ day: x.day, label: `Graphics driver ${x.version} installed on ${x.label}` }));
      out.push(card(el("h2", null, "Graphics card power"), el("p", "mt", g.now ? el("b", null, `${g.now} right now`) : null, g.now ? `, ${g.busy}% busy. ` : "",
        g.idleAverage ? `At idle it has used ${g.idleAverage} on average over the last 30 days.` : "Diff records it every 10 minutes from now on, while no game runs."),
        dayBars(g.days, "W at idle", "k4t", marks),
        el("p", "note", "Idle: the card less than 15% busy, e.g. the desktop, browsing or a video. From NVIDIA's own tool.")));
    }
    const s = p.sleep || {};
    const mem = card(el("h2", null, "Memory used by all apps"), el("p", "soft", "Every app's typical memory added up, per day."),
      dayBars(p.memory, "GB", "k3") || el("p", "soft mt", "Not measured yet."));
    const sleep = card(el("h2", null, "Sleep and wake-ups"), el("p", "mt", s.count ? `Woke from sleep ${plural(s.count, "time")} in the last 30 days${s.nights ? `, ${s.nights} of them between midnight and 6 in the morning` : ""}.` : "No wake-ups from sleep in the last 30 days."),
      (s.sources || []).length ? el("div", "rows mt num", s.sources.slice(0, 5).map((x) => row(G.moon, "k2", x.source, null, el("span", "soft", plural(x.count, "time"))))) : null,
      el("p", "note", "What woke it, as Windows recorded it."));
    out.push(el("div", "half", mem, sleep));
    const st = p.settings;
    if (st) {
      const rows = [["Power plan", st.plan], ["Power mode", st.mode], ...st.rows.map((r) => [r.name, r.value]), ["Hibernation", st.hibernate], ["Fast start-up", st.fastStartup],
        ["May wake the PC", (st.wakeDevices || []).length ? st.wakeDevices.join(", ") : "Nothing"]].filter((r) => r[1]);
      const changed = card(el("h2", null, "What changed"), (p.changes || []).length ? el("div", "rows num", p.changes.slice(0, 10).map((c) => row(G.settings, "k2", c.sentence, null, el("span", "soft", c.date))))
        : el("p", "soft mt", "No power setting changes recorded in the last 90 days. Diff records them from 15 Dec 2026."));
      out.push(el("div", "half", card(el("h2", null, "Power settings now"), el("div", "mt", table(["Setting", "Now"], rows))), changed));
    }
    out.push(el("p", "soft", p.note || ""));
    return out;
  }

  // --- Buff ------------------------------------------------------------------------------------------
  const buffFound = () => ((buff && buff.areas) || []).flatMap((a) => a.items.map((i) => ({ ...i, area: a.name }))).filter((i) => i.level !== "info");
  // The public Diff has no Buff yet (founder, Dec 17, 2026): it says what's coming, plainly.
  const SOON = "Optional clean-ups you approve one by one, each with Undo. Diff itself stays free.";
  function noBuff() { return (buff && buff.comingSoon) || typeof buffFull === "undefined"; }
  function buffPage() {
    if (view && !buffSeen) { buffSeen = true; post({ type: "getBuff" }); }
    if (noBuff()) return [card(el("h1", null, "Buff is coming soon"),
      el("p", "soft", "Buff will clean up your PC: memory, leftover drivers and programs, background apps. Each change only after your yes, each with Undo, never while a game runs, and never anti-cheat, security software or Windows' own parts."),
      el("p", "soft mt", "Nothing is paid: Buff will be free for everyone, like Diff. Nothing is sent anywhere."))];
    return buffFull();
  }
  const empty = (title, text) => el("section", "card empty", el("h1", null, title), el("p", null, text));

  // --- Drawing -----------------------------------------------------------------------------------------
  const VIEWS = { home, updates: updatesPage, apps: appsPage, gaming: gamingPage, power: powerPage, buff: buffPage };
  const tip = document.getElementById("tip");
  let drawn = null;
  function render() {
    const main = document.getElementById("page");
    const listTop = (document.getElementById("list") || {}).scrollTop || 0;
    const openDetails = drawn === JSON.stringify([page, selected, gameOpen]) && main.querySelector("details[open]");
    renderSide();
    main.replaceChildren(el("div", "wrap", !data ? [empty("Reading your PC's history…", "This takes a moment.")] : data.error ? [empty("No data yet", data.error)] : VIEWS[page]()));
    const list = document.getElementById("list");
    if (list) list.scrollTop = listTop;
    if (openDetails && main.querySelector("details")) main.querySelector("details").open = true;
    drawn = JSON.stringify([page, selected, gameOpen]);
    tip.hidden = true;
  }

  const showTip = (node, x, y) => {
    tip.replaceChildren(...node.dataset.tip.split("\n").map((t) => el("div", null, t)));
    tip.hidden = false;
    tip.style.left = Math.max(8, Math.min(x + 12, innerWidth - tip.offsetWidth - 8)) + "px";
    tip.style.top = Math.max(8, y - tip.offsetHeight - 10) + "px";
  };
  document.addEventListener("mousemove", (e) => { const t = e.target.closest("[data-tip]"); if (t) showTip(t, e.clientX, e.clientY); else tip.hidden = true; });
  document.addEventListener("focusin", (e) => { const t = e.target.closest("[data-tip]"); if (t && t.matches(":focus-visible")) { const r = t.getBoundingClientRect(); showTip(t, r.left, r.top + 30); } else tip.hidden = true; });

  applyTheme();
  if (view) {
    view.addEventListener("message", (e) => {
      const kind = e.data && e.data.kind;
      if (kind === "headsUp") headsUp = e.data;
      else if (kind === "buff") { buff = e.data; kinds = null; }
      else if (kind === "buffResult") { buffResult = e.data; return; } // the fresh check that follows draws it
      else if (kind === "gameResult") { gameResult = e.data; return; }
      else if (kind === "reportResult") { report = e.data.cancelled ? null : e.data; render(); return; }
      else if (kind === "scan") {
        const finished = scan && (scan.state === "running" || scan.state === "paused") && (e.data.state === "done" || e.data.state === "idle");
        scan = e.data;
        if (finished) post({ type: "getData" }); // fresh figures after measuring
      }
      else {
        data = e.data;
        if (!headsUp) post({ type: "getHeadsUp" });
        if (!buff && !buffSeen) post({ type: "getBuff", peek: true });
      }
      render();
    });
    post({ type: "getData" });
    post({ type: "getScan" });
    // While a Speed up is starting or running, fresh figures once a minute (the service does the work).
    // While a Speed up runs, fresh figures every minute; never while it's paused for a game (nothing while a game
    // runs): then only when the person comes back to Diff's window.
    const speeding = () => updates().some((u) => u.speedUp && ["asked", "running", "waiting"].includes(u.speedUp.state));
    setInterval(() => { if (!document.hidden && speeding() && !updates().some((u) => u.speedUp && u.speedUp.paused)) post({ type: "getData" }); }, 60000);
    window.addEventListener("focus", () => { if (speeding()) post({ type: "getData" }); });
  } else {
    data = window.DIFF_SAMPLE || { error: "Open this inside the Diff app." };
    headsUp = window.DIFF_SAMPLE_HEADSUP || null;
    buff = window.DIFF_SAMPLE_BUFF || null;
    scan = window.DIFF_SAMPLE_SCAN || null;
    // Preview only: #updates, #apps-night and so on open a screen directly.
    const [p, t] = location.hash.slice(1).split("-");
    if (VIEWS[p]) page = p;
    if (t) { theme = t; applyTheme(); }
  }
  render();
})();
