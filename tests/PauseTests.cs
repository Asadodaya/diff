#:property TargetFramework=net10.0-windows
#:property PublishAot=false
#:project ../src/RigDiff.Core/RigDiff.Core.csproj
// Pause and resume around games (founder, Dec 15, 2026): a game pauses the quick scan and Speed up; nothing is
// measured meanwhile; they carry on after it closes, or keep going if the person chooses. A pretend game here
// (no real game is started). Takes about a minute. Run: dotnet run tests/PauseTests.cs
using System.Diagnostics;
using RigDiff.Core;

int failed = 0;
void Check(string what, bool ok) { Console.WriteLine($"{(ok ? "ok    " : "FAILED")} {what}"); if (!ok) failed++; }

var game = new RunningGame(999999, "PretendGame.exe", "is a test");

// 1. A game appears at the second look, runs 4 seconds, closes; 1 second to settle; 20 seconds measured in all.
int looks = 0;
var changes = new List<string>();
var clock = Stopwatch.StartNew();
var m = Measurement.Run(TimeSpan.FromSeconds(20), null, CancellationToken.None, null, new MeasurePause
{
    Look = () => ++looks == 2 ? game : null,
    LookEveryTicks = 1,
    Wait = _ => { Thread.Sleep(4000); return true; },
    Changed = g => changes.Add(g is null ? "measuring" : "paused"),
    Settle = TimeSpan.FromSeconds(1),
});
var took = clock.Elapsed;
Check($"counts only measured time: {m.Duration.TotalSeconds:0.0} s (wanted about 20)", Math.Abs(m.Duration.TotalSeconds - 20) < 1.5);
Check($"took measured + paused + settle: {took.TotalSeconds:0.0} s (wanted 25, plus a few seconds of start-up readings)", took.TotalSeconds is > 24 and < 33);
Check("paused once, for the game", m.Pauses is { PausedFor.Count: 1 } p && p.PausedFor[0] == "PretendGame.exe" && p.KeptGoingDuring is null);
Check($"pause length: {m.Pauses?.PausedTotal.TotalSeconds:0.0} s (wanted about 5)", m.Pauses?.PausedTotal.TotalSeconds is > 4.5 and < 6.5);
Check("said paused, then measuring again", string.Join(",", changes) == "paused,measuring");
Check("apps and drives still measured", m.Apps.Count > 10 && m.Drives.Count > 0);
Console.WriteLine($"  {Measurement.PauseNote(m)}");

// 2. The person chooses to keep measuring: no more pauses, and the result says the game's activity is included.
looks = 0;
var kept = Measurement.Run(TimeSpan.FromSeconds(15), null, CancellationToken.None, null, new MeasurePause
{
    Look = () => { looks++; return game; },
    LookEveryTicks = 1,
    Wait = _ => false, // "Keep measuring anyway"
});
Check("kept going: looked once, then never again", looks == 1);
Check("kept going: says so", kept.Pauses?.KeptGoingDuring == "PretendGame.exe" && Measurement.PauseNote(kept)!.Contains("its activity is included"));
Check($"kept going: full 15 s measured ({kept.Duration.TotalSeconds:0.0})", Math.Abs(kept.Duration.TotalSeconds - 15) < 1.5);

// 3. Stopped during the pause: ends at once, with what was measured before.
using var stop = new CancellationTokenSource();
looks = 0;
var stopped = Measurement.Run(TimeSpan.FromSeconds(60), null, stop.Token, null, new MeasurePause
{
    Look = () => ++looks == 2 ? game : null,
    LookEveryTicks = 1,
    Wait = _ => { stop.Cancel(); return false; },
});
Check($"stopped during pause: about 10 s measured ({stopped.Duration.TotalSeconds:0.0})", stopped.Duration.TotalSeconds is > 8 and < 12);

// 4. No game: no pause note.
Check("no game, no note", Measurement.PauseNote(kept with { Pauses = null }) is null);
Check("time in words", Format.Duration(TimeSpan.FromMinutes(90)) == "1 hour 30 minutes" && Format.Duration(TimeSpan.FromMinutes(45)) == "45 minutes");

Console.WriteLine(failed == 0 ? "\nAll passed." : $"\n{failed} FAILED.");
return failed == 0 ? 0 : 1;
