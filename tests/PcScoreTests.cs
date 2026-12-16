// Tests of the PC score's rules on made-up PCs. No packages needed: dotnet run tests/PcScoreTests.cs
#:property TargetFramework=net10.0-windows
#:property PublishAot=false
#:project ../src/RigDiff.Core/RigDiff.Core.csproj
using RigDiff.Core;

int failed = 0;
void Check(string what, bool ok) { Console.WriteLine($"{(ok ? "ok    " : "FAILED")} {what}"); if (!ok) failed++; }
const double GB = 1024 * 1024 * 1024;
PcScoreInput Pc(double now = 20, IReadOnlyList<UpdateMove>? updates = null, double restNow = 20) => new(20 * GB, now * GB, updates ?? [], [], [], [("C:", 50)], RestUsual: 20 * GB, RestNow: restNow * GB);
UpdateMove Up(string name, double? gb, int n = 1) => new(name, name, n, gb * GB);
bool Adds(PcScoreResult r) => Math.Abs(Math.Max(0, 100 + r.Moves.Sum(m => m.Points)) - r.Score) < 0.05;
double Rest(PcScoreResult r) => r.Moves.Single(m => m.Kind == "rest").Points;

Check("No history yet: no score", PcScore.Work(Pc() with { WritesUsual = null }) is null);
Check("As usual: 100", PcScore.Work(Pc())!.Score == 100);
Check("10% more writes: 95", PcScore.Work(Pc(22, restNow: 22))!.Score == 95);
Check("Half the writes: still 100, nothing to win back", PcScore.Work(Pc(10, restNow: 10)) is { Score: 100 } half && Rest(half) == 0);

var offset = PcScore.Work(Pc(20, [Up("A", 2, 3)], 18))!;
Check("An update costs 5, the rest wins it back: 100", offset.Score == 100 && offset.Moves[0].Points == -5 && Rest(offset) == 5 && offset.Summary.Contains("made up for that"));
var alone = PcScore.Work(Pc(22, [Up("A", 2)]))!;
Check("An update costs 5 and nothing else changed: 95", alone.Score == 95 && Rest(alone) == 0);
var saver = PcScore.Work(Pc(18, [Up("A", -2)]))!;
Check("An update that writes less can't lift the PC above 100", saver.Score == 100 && Adds(saver));
var mixed = PcScore.Work(Pc(19, [Up("A", 2), Up("B", -1)], 18))!;
Check("Costs and gains together still add up", mixed.Score == 100 && Adds(mixed));
var unclear = PcScore.Work(Pc(20, [Up("A", 2)], 20))!;
Check("Never says the rest wrote less when it didn't", !unclear.Summary.Contains("wrote less") && unclear.Moves.Single(m => m.Kind == "rest").Detail.StartsWith("What's left"));
var many = PcScore.Work(Pc(27, [.. Enumerable.Range(1, 8).Select(i => Up($"App {i}", i * 0.2)), Up("Unmeasured", null, 4)]))!;
Check("Only the five biggest are listed, the rest folded together", many.Moves.Count(m => m.Kind == "update") == 5 && many.Moves.Single(m => m.Kind == "others") is { Name: "7 other updates", Detail: "3 could be measured" } && Adds(many));
var startup = PcScore.Work(Pc() with { NewAtStartup = ["X", "Y"] })!;
Check("Two new start-up programs: 98", startup.Score == 98);
var limit = PcScore.Work(Pc() with { LimitsLowered = [("Power limit: 250 to 200 W", 20)] })!;
Check("A limit lowered by 20%: 90", limit.Score == 90);
Check("A drive at exactly 90% costs nothing, at 95% costs 5", PcScore.Work(Pc() with { Drives = [("C:", 90)] })!.Score == 100 && PcScore.Work(Pc() with { Drives = [("C:", 95), ("D:", 10)] })!.Score == 95);
Check("Memory joins once its usual is known", PcScore.Work(Pc() with { MemoryUsual = 8, MemoryNow = 10 })!.Score == 87.5 && PcScore.Work(Pc() with { MemoryUsual = 8, MemoryNow = 4 })!.Score == 100);
Check("Never below 0", PcScore.Work(Pc(200, restNow: 200)) is { Score: 0 } floor && Adds(floor));
var rnd = new Random(1);
bool all = true;
for (int i = 0; i < 20000; i++)
{
    var r = PcScore.Work(Pc(rnd.NextDouble() * 40, [.. Enumerable.Range(0, rnd.Next(9)).Select(n => Up($"U{n}", rnd.Next(4) == 0 ? null : rnd.NextDouble() * 6 - 3))], rnd.NextDouble() * 40) with { NewAtStartup = [.. Enumerable.Repeat("s", rnd.Next(3))] })!;
    all &= Adds(r) && r.Score is >= 0 and <= 100;
}
Check("20,000 made-up PCs: the lines always add up to the score, 0 to 100", all);
Console.WriteLine(failed == 0 ? "All passed." : $"{failed} failed.");
return failed;
