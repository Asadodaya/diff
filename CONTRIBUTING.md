# Contributing to Diff

Thanks for helping. Bug reports from PCs other than ours are the most valuable thing right now: laptops, AMD and Intel graphics, older Windows 10.

## Reporting a bug
[Open an issue](../../issues/new/choose) with what you saw, what you expected, and your Windows version and graphics card. In the app, **Home > Your report > Download** makes a report with no names or serial numbers; read it, then attach it if you're happy to.

## Changing code
1. Open an issue first for anything bigger than a small fix, so we can agree on it.
2. Keep changes small and the build clean (`dotnet build RigDiff.slnx`, no warnings).
3. Run the tests in `tests` that touch your change (`cd tests; dotnet run SpeedUpTests.cs`).
4. Open a pull request saying what it changes and how you checked it.

## Rules every change keeps
- **Plain words** for people: what happened, by how much, since when. No guessing at causes or intent.
- **Privacy first:** nothing leaves the PC; no user names, file names or serial numbers stored.
- **Read-only by default:** Diff changes the system only when the person explicitly asks.
- **No kernel drivers, no injecting into programs, no overlays.** Games are measured only from outside, and nothing runs while a game runs unless the person chose to measure it. Anti-cheat software is never stopped, limited or removed.
- **Light:** under 1% of the processor and 100 MB of memory in the background; measure it.
- **Windows' own tools first** (WMI, performance counters, event logs, ETW, SRUM) before adding packages. New packages need a good reason in the pull request.

By contributing you agree your contribution is licensed under [Apache 2.0](LICENSE).
