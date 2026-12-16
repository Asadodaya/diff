# Windows: what RigDiff measures and how (draft v1)

## Architecture
- **Collector service** (Windows service, LocalSystem): collects in the background; no kernel driver.
- **Desktop app**: WebView2 UI (Updates, Apps, Gaming); talks to the service locally.
- **Local database**: SQLite; raw data never leaves the PC. Only anonymised summaries, only if the user opts in.
- **Own footprint budget**: see rigdiff-own-footprint.md.

## 1. Detecting updates
| What | Source |
|---|---|
| Windows updates | Windows Update Agent API (history) + event log `Microsoft-Windows-WindowsUpdateClient/Operational` |
| Drivers (GPU, chipset, audio…) | Driver inventory (`Win32_PnPSignedDriver`, `pnputil /enum-drivers`) + `C:\Windows\INF\setupapi.dev.log` + Kernel-PnP / UserPnp events |
| Desktop apps | Uninstall registry keys (version changes) |
| Store apps (Paint, Notepad…) | `Get-AppxPackage` versions + AppX deployment events |

Snapshot the inventory every few hours; a version change = an update event, timestamped. NVIDIA display driver version: `Win32_VideoController.DriverVersion` e.g. `32.0.16.2140` → last 5 digits `62140` → `621.40`.

## 2. What changed (before/after inventory diff)
Services (`Win32_Service`), scheduled tasks (Task Scheduler API), startup items (Run/RunOnce keys, Startup folders, StartupApproved), drivers, firewall rules, privacy/telemetry registry values, default apps, disk space used.

## 3. Performance and health
| Metric | Source | Notes |
|---|---|---|
| Drive writes per app | Per-process I/O counters (`WriteTransferCount`, sampled) + ETW disk I/O for exact per-process disk writes | Catches NVDisplay.Container-type bugs |
| Writes that reached each drive | `Win32_PerfRawData_PerfDisk_PhysicalDisk.DiskWriteBytesPersec` (cumulative raw counter) | App-requested vs actual drive writes can differ |
| SSD health / wear / temperature | SMART / NVMe health log via storage IOCTLs; `Get-StorageReliabilityCounter` (Wear, Temperature) as fallback | |
| Processor at idle | Per-process CPU time during idle (no input 5+ min) | |
| Memory | Per-process working set / private bytes; commit | Detect processes that keep growing |
| GPU | "GPU Engine" and "GPU Process Memory" counters; GPU temperature via the same driver interface Task Manager uses | |
| Battery (laptops) | Discharge rate at idle/screen-off; battery report; sleep study | |
| Per-app history (energy, network, drive writes) | **SRUM** database Windows already keeps | Baseline from past weeks on day one |
| Start-up time | Event log `Microsoft-Windows-Diagnostics-Performance/Operational` (boot duration) | |
| App opening speed | Small timed test launching a fixed set of apps when idle + plugged in | |
| Background network | TCP/UDP tables per process + DNS client events + SRUM bytes | Which apps talk to which domains |
| Crashes / freezes | Reliability records; Application log crash/hang events; unexpected shutdowns; blue screens; GPU driver resets (TDR) | |
| CPU slowing down (heat proxy) | Processor "% of maximum frequency" counters | CPU temperature needs a kernel driver: not in free tier |

## 4. Fair comparisons
- Baseline: SRUM history + measurements before the update.
- Settling (~24 h): ignore known temporary post-update work (search indexing, .NET optimisation, Defender scans) but keep watching everything else, so severe problems are flagged early.
- Like-for-like: idle vs idle, battery vs battery, similar time of day.
- Overlapping updates: say so instead of blaming one.
- Always name the app responsible ("NVDisplay.Container.exe: 25 GB/hour, was 0.02 GB/hour").

## 5. Apps section
Per app over the last 7 days: memory, processor, drive writes, energy, data sent, start-up delay. Group processes into apps by executable path / package. "Unusual" = vs that app's own usual on this PC (and later crowd typical for the version). Actions: close app, stop at start-up, roll back (drivers/updates). Never kill system processes.

## 6. Gaming section
| Plain name | Measure | Source |
|---|---|---|
| Frame rate | Average FPS | PresentMon (Intel, open source; ETW-based) |
| Smoothness | 1% low FPS | PresentMon frame times |
| Stutters | Very long frames per hour | PresentMon frame times |
| Input lag | Exact for NVIDIA Reflex games (PC Latency Stats ETW markers, as FrameView reads them); estimated otherwise | Label "PC input lag"; record whether Reflex was on before/after |
| Graphics card heat / load | GPU temp + load | Driver interface + counters |
| Crashes | Game crashes, GPU driver resets | Event log |

Rules: no injection, no overlay (anti-cheat safe); auto-detect games; compare same game/settings; note if the game itself updated; per-game score 1–5 after 2 sessions of 20+ minutes.

## 7. Requirements
Admin rights on install; code-signing certificate; Windows 10 and 11; no kernel driver in the free tier.
