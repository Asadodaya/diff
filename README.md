# Diff

**See what every update changed on your PC.**

Free and open source. Diff watches Windows, driver and app updates and tells you in plain words what each one changed: drive writes, memory, processor, start-up, games. Everything stays on your PC; nothing is sent anywhere.

*Coming soon: **Buff**, optional clean-ups you approve one by one, each with Undo. Free for 14 days when it arrives.*

**Status:** beta. It works on the PCs it has been tested on; expect rough edges. Tested so far on Windows 11 with an NVIDIA graphics card; laptops and AMD or Intel graphics are next.

![Diff's Home screen: the PC score and what moved it](docs/screenshots/home.png)

<p><img src="docs/screenshots/updates.png" width="49%" alt="An update's page: what it changed, by how much"> <img src="docs/screenshots/gaming.png" width="49%" alt="Gaming: is your graphics card held back?"></p>

*Screenshots show Diff's example data.*

## What it does
- **Every update, rated.** Windows updates, drivers, Store apps and desktop apps, each with plain sentences: what changed, by how much, since when. A score for each, and one for the whole PC.
- **Before, Now, Verdict.** What the update's apps did in the 7 days before it (from Windows' own records), a close look in the first 2 hours, and a verdict after 7 days of use.
- **Test my rig.** 10 minutes of measuring every app: drive writes, memory, processor and power.
- **Is your hardware held back?** Diff says so when a driver or setting limits your hardware, only when it's measured or sourced.
- **Gaming.** Frame rate and smoothness per game and per driver, measured from outside the game, only for games you said yes to.

## What it never does
- **Sends anything.** No account, no tracking, no internet. Your data stays in `C:\ProgramData\RigDiff` on your PC.
- **Collects names.** No user names, file names or serial numbers.
- **Changes your PC** unless you ask. Diff observes.
- **Touches games or anti-cheat.** No kernel drivers, no injecting into programs, no overlays, nothing read from a game's memory. Nothing at all while a game runs, unless you chose to measure that game.
- **Slows your PC.** Under 1% of the processor and under 100 MB of memory in the background. See its own usage in the app.

## Install
Download the setup from [Releases](../../releases) and run it. Needs Windows 10 (version 2004) or Windows 11, 64-bit. The setup installs Diff's background service, which needs administrator rights once.

Uninstall from Settings > Apps. It asks whether to delete Diff's records too.

Code signing: free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org) (see [Code signing policy](CODE_SIGNING_POLICY.md)). Until signing starts, Windows may warn before the setup runs; see the [release notes](../../releases/latest).

## Build it yourself
Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download) on Windows.

```powershell
dotnet build RigDiff.slnx
dotnet run --project src/RigDiff.Cli -- scan --minutes 2
```

Tests: `cd tests; dotnet run PcScoreTests.cs` (each file in `tests` runs on its own). The setup is built with [Inno Setup 6](https://jrsoftware.org/isinfo.php): `installer/build.ps1 -Version 0.3.16`.

| Folder | What's in it |
|---|---|
| `src/RigDiff.Core` | Measurements, update detection, comparisons, scoring |
| `src/RigDiff.Cli` | The `rigdiff` command line |
| `src/RigDiff.Service` | The background service |
| `src/RigDiff.App` | The desktop app (WebView2) |
| `src/RigDiff.Notifier` | Notifications at sign-in |
| `docs` | How Diff measures, and what it shows after an update |

## Help and feedback
- Found a bug or have an idea: [open an issue](../../issues/new/choose).
- A security problem: please don't open an issue; see [SECURITY.md](SECURITY.md).
- How to contribute: [CONTRIBUTING.md](CONTRIBUTING.md).

## Code signing policy
See [CODE_SIGNING_POLICY.md](CODE_SIGNING_POLICY.md).

## Licence
[Apache 2.0](LICENSE). Made by Asadodaya.
