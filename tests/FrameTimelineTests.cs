#:property TargetFramework=net10.0-windows
#:property PublishAot=false
#:project ../src/RigDiff.Core/RigDiff.Core.csproj
// Moment by moment (Dec 22, 2026): a made-up game session of 2 minutes at 250 FPS (4 ms frames), with 5 frames of 40 ms
// in second 70 and one of 15 ms in second 100. The timeline must put the slow frames in those seconds, and survive being
// saved and read back. No game, no events: frames are given to the meter directly.
// Run: dotnet run tests/FrameTimelineTests.cs
using RigDiff.Core;

int failed = 0;
void Check(string what, bool ok) { Console.WriteLine($"{(ok ? "ok    " : "FAILED")} {what}"); if (!ok) failed++; }

var meter = FrameMeter.ForTests();
double now = 0;
while (now < 120_000)
{
    int second = (int)(now / 1000);
    bool slow = second == 70 && now % 1000 < 200, mild = second == 100 && now % 1000 < 4;
    now += slow ? 40 : mild ? 15 : 4;
    meter.Record(1, now);
}
var stats = meter.Finish()!;
var t = stats.Timeline;
Check($"one entry a second ({t.Count}, wanted 120)", t.Count is 119 or 120);
Check($"second 70 has the 40 ms frames ({t[70].Slow} slow, slowest {t[70].WorstMs:0} ms)", t[70].Slow == 5 && Math.Abs(t[70].WorstMs - 40) < 0.5);
Check($"second 100 has one slow frame of 15 ms ({t[100].Slow})", t[100].Slow == 1 && Math.Abs(t[100].WorstMs - 15) < 0.5);
Check($"no slow frames anywhere else ({t.Sum(x => x.Slow) - t[70].Slow - t[100].Slow})", t.Sum(x => x.Slow) == t[70].Slow + t[100].Slow);
Check($"about 250 frames in a normal second ({t[10].Frames})", t[10].Frames is >= 249 and <= 251);
Check($"the session's stutters match the timeline ({stats.Stutters} and {t.Sum(x => x.Slow)})", stats.Stutters == t.Sum(x => x.Slow));

var back = Database.UnpackTimeline(Database.PackTimeline(t));
Check("saved and read back unchanged", back.Count == t.Count && back.Zip(t).All(p => p.First.Frames == p.Second.Frames && p.First.Slow == p.Second.Slow && Math.Abs(p.First.WorstMs - p.Second.WorstMs) < 0.06));
Check($"an hour takes {Database.PackTimeline(Enumerable.Repeat(new FrameSecond(250, 0, 5), 3600).ToList()).Length / 1024} KB (wanted about 21)", Database.PackTimeline(Enumerable.Repeat(new FrameSecond(250, 0, 5), 3600).ToList()).Length == 21600);

Console.WriteLine(failed == 0 ? "All passed." : $"{failed} failed.");
return failed == 0 ? 0 : 1;
