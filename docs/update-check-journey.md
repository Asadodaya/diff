# RigDiff: what the user sees from install to final result (spec v1, Dec 1, 2026)

Covers: the timeline after an update (Day 1 to D-Day), the per-update checklist, and the Quick scan. Builds on windows-measurement-plan.md §10.

## Definitions
- **Install time (H0):** when RigDiff detects the update was installed.
- **D-Day:** the day the final score is locked. Earliest on day 3, normally by day 7. Rule: D-Day = first day ≥ 3 on which every *required* checklist item is done; if not done by day 7 because the PC was barely used, keep going up to day 14, then finalise with "Not measured" for missing items (they don't count toward the score).
- **Required items:** everything in the checklist except Games and "Compared with other PCs" (these can finish later and update the report separately).
- **Score states:** None yet → Early (low confidence) → Updating (medium) → Final.

## Timeline

| When | Stage | What the user sees | Notification |
|---|---|---|---|
| Before install (if the update is waiting in Windows Update / NVIDIA App) | Pending | Update name + crowd rating if available: "Other PCs like yours: 1.8. Heavy drive writing reported." Buttons: Install anyway / Wait for a fix | Only if crowd rating is poor |
| H0 | Checking started | Update page opens in "Checking" state: About this update (what it's for, plain English), status "Checking: day 1 of up to 7", checklist, Quick scan button. If crowd data exists: "Other PCs like yours: x.x (based on N PCs)" | "NVIDIA driver 621.24 installed. RigDiff is checking it." |
| H0 + ~5 min | Changes listed | "What it changed on your PC": space used, services/tasks/startup items added or removed, settings changed | No |
| H0–H2 | Early warning window | Watching for severe problems only. If found: orange Early warning card at the top with the number, the app responsible and an action (e.g. Roll back) | Yes, immediately: "Early warning: NVIDIA driver is writing 25 GB an hour to your SSD." |
| H0–H24 | Settling | Line: "Windows is finishing its update work (search indexing, app optimisation, security scan). We're not counting this against the update." Lists the temporary tasks seen | No |
| Day 1–2 | First score | Score shown with "Early result, may change" and confidence Low. Before/after rows filled in as each check completes; unfinished rows say "Still measuring" | "First result for NVIDIA driver 621.24: 1.8 out of 5 (early)." |
| Day 3–6 | Updating | Score refreshes daily; confidence Medium; checklist shows what's left and anything the user can do ("Restart your PC once more") | Only if the score drops by ≥ 0.5 or a new red flag appears |
| D-Day (day 3–7) | Final | Score marked Final; full report; Share enabled; roll back / keep decision prompt if score < 3 | "Final result: NVIDIA driver 621.24 scored 1.8 out of 5." |
| After D-Day | Watching | Games and crowd comparison may still complete and update the report. If a newer version (fix) is released: "A fix is out (621.30). Install it." After installing, RigDiff checks the fix and reports if the problem is gone | On fix available; on fix confirmed |

Design rules:
- Never show a final-looking score before D-Day; always label Early/Updating.
- Early warnings never wait for the score.
- Every "Still measuring" row says what it's waiting for in plain words.
- If two updates land close together, the page says so ("Chrome also updated on 12 Nov. Some changes may come from either.").

## Per-update checklist

Shown on the update page while checking. Each item has a state: **Done**, **Measuring** (with progress), **Needs you** (with the one action), **Waiting**, **Not needed**.

**Display (decision, Dec 1, 2026): progress bars.** Each item is a row with its name, state label and a thin progress bar, plus one line saying what it's waiting for. An overall bar at the top shows checks done out of the required total ("4 of 12 checks done") and when the first result is expected. Bar colours: blue = done/measuring, orange = problem found, amber = needs you, grey = waiting / not needed. Optional items (games, comparison with other PCs) sit in a separate "Optional" group below. See the "Updates: while checking" board on the design canvas.

| # | Item (as shown to the user) | What it needs | Typical time | Required |
|---|---|---|---|---|
| 1 | Update details recorded | Automatic | Instant | Yes |
| 2 | Changes on your PC listed | Automatic inventory comparison | ~5 min | Yes |
| 3 | Early warning check | Automatic, first 2 hours | 2 h | Yes |
| 4 | Windows finished its update work | Automatic | Usually < 24 h | Yes |
| 5 | Drive writes | 2 h of the PC on but idle (in total) | Day 1 | Yes |
| 6 | Memory and processor at rest | Same 2 h idle | Day 1 | Yes |
| 7 | Memory and processor in normal use | 3 h of normal use | Day 1–2 | Yes |
| 8 | Start-up time | 2 restarts (one start-up isn't reliable) | Varies. Needs you: "Restart your PC" if none in 2 days | Yes |
| 9 | App opening speed | Automatic test when idle and plugged in | Day 1 | Yes |
| 10 | Battery | Laptops: 2 h on battery incl. 30 min idle. Desktops: Not applicable | Day 1–3 | Yes (laptops) |
| 11 | Data sent online in the background | 24 h of the PC running | Day 1–2 | Yes |
| 12 | Crashes and freezes | 3 days of use | Day 3 | Yes |
| 13 | Games (one row per game played in the last month) | 2 sessions of 20+ min per game | When the user plays. Needs you: "Play Cyberpunk 2077 to test it" | No |
| 14 | Compared with other PCs | 20+ PCs with the same graphics card / hardware report the same update (opt-in) | Hours to days | No |

Progress examples: "Drive writes: 1 h 20 min of 2 h idle measured", "Start-up time: 1 of 2 restarts", "Cyberpunk 2077: 1 of 2 sessions".

## Quick scan (on demand, ~10 minutes)

Purpose: an instant answer for people who don't want to wait. Doesn't replace the full check.

The user is never locked out (decision, Dec 1, 2026). Quick scan runs in the background; the PC stays fully usable. Three ways it runs:
- **Automatic (default):** right after an update is installed, RigDiff waits for the first 10 idle minutes (user away, screen locked or off) and scans then. Most users never need to press a button.
- **Scan while I work:** starts immediately; the user keeps working. Background processes (like NVDisplay.Container) are measured per app, so the user's own activity doesn't hide them. Findings that depend on the PC being idle are marked "less precise because you were using your PC".
- **Most accurate:** "Step away for 10 minutes and we'll have the clearest answer." Optional, never forced.
RigDiff's own work during the scan is tiny (reading counters and history), so it doesn't slow the user down.

How it runs:
1. Scan starts (automatically on idle, or by the user).
2. Minute 0–1: inventory and history read (installed versions, what changed since the last update, SRUM history for each app's usual behaviour, recent crash records, SSD health).
3. Minutes 1–10: live measurement at rest: drive writes, memory, processor, graphics card, network, per app.
4. Result screen.

What it reveals (each as plain sentences, before/usual vs now):
| Finding | Example wording |
|---|---|
| Overall verdict | "Problem found" / "Worth watching" / "Nothing alarming" |
| Drive writes per app, projected per hour and compared with that app's usual | "NVIDIA Display Container: 24 GB an hour. Usually 0.02 GB." |
| SSD health and projected extra wear | "Your SSD has used 7% of its life. If your PC idles 8 hours a day, this would use up about 45% more of it every year." (Projection = writes per hour × idle hours per day × 365 ÷ the drive's rated lifetime writes, e.g. ~150 TB for a 250 GB SSD; read rated writes from the model when known, otherwise state the assumption.) |
| Memory: biggest users vs their usual, and anything still growing during the scan | "Paint: 7.1 GB, usually 0.3 GB, and still growing." |
| Processor at rest: anything busy that shouldn't be | "Nothing is keeping your processor busy." |
| Graphics card at rest: load and temperature | "Graphics card at rest: 41°C, 2% busy. Normal." |
| Background data: apps sending data while idle, and where to | "New since the update: NVIDIA Container sent 3 MB to telemetry.nvidia.com." |
| What's new since the last update | "Added: 1 background task, 1 service. Used 1.1 GB." |
| Recent crashes and driver resets since the update | "No crashes since the update." |
| Versions and fixes available | "You're on NVIDIA 621.24. A newer version (621.30) is available." |
| What the scan can't tell yet | "Start-up time, games, battery over time and stability need a few days. Full check: day 2 of 7." |

Quick scan actions on the result screen: Roll back (if a red finding is tied to an update), Close app / Stop at start-up (for app findings), Share result, See full check.

Example result (NVIDIA case, on a 250 GB SSD):
- Problem found
- NVIDIA Display Container writes about 24 GB an hour to your SSD while your PC is idle. Usually 0.02 GB. This started with driver 621.24 on 12 Nov.
- Your SSD has used 7% of its life. If your PC idles 8 hours a day, this driver would use up about 45% more of it every year.
- Everything else looks normal: memory, processor, graphics card, no crashes.
- Options: Roll back to 621.01 / Check for a newer NVIDIA driver / See full check

(All numbers in examples are illustrative sample data.)
