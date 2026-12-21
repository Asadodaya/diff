#:property TargetFramework=net10.0-windows
#:property PublishAot=false
#:project ../src/RigDiff.Core/RigDiff.Core.csproj
// Nobody may be banned because of Diff (founder; anti-cheat games never measured since Dec 22, 2026):
// - a game with anti-cheat is never measured, whatever was chosen; an offline game may be, after a yes;
// - waiting for a game to close never opens the game's process.
// Made-up folders and Windows' own ping.exe stand in for games; no real game is started or read. Takes about 20 seconds.
// Run: dotnet run tests/AntiCheatTests.cs
using System.Diagnostics;
using System.Runtime.InteropServices;
using RigDiff.Core;

int failed = 0;
void Check(string what, bool ok) { Console.WriteLine($"{(ok ? "ok    " : "FAILED")} {what}"); if (!ok) failed++; }

// 1. The rule: anti-cheat wins over every choice.
foreach (string choice in new[] { GamingChoices.On, GamingChoices.OnWithAntiCheat, GamingChoices.Off, "" })
{
    var c = new GamingChoices();
    if (choice != "") c.Games["Game.exe"] = choice;
    Check($"anti-cheat game, choice \"{choice}\": not measured", !c.Allowed("Game.exe", true, false).Measure && !c.Allowed("Game.exe", true, true).Measure);
}
var yes = new GamingChoices { Games = { ["Game.exe"] = GamingChoices.On } };
var yesBeside = new GamingChoices { Games = { ["Game.exe"] = GamingChoices.OnWithAntiCheat } };
Check("offline game after a yes: measured", yes.Allowed("Game.exe", false, false).Measure);
Check("offline game while Vanguard runs, ordinary yes: not measured", !yes.Allowed("Game.exe", false, true).Measure);
Check("offline game while Vanguard runs, separate yes: measured", yesBeside.Allowed("Game.exe", false, true).Measure);
Check("offline game, never asked: not measured", !new GamingChoices().Allowed("Game.exe", false, false).Measure);
Check("VALORANT with the old yes on this PC: not measured",
    !new GamingChoices { Games = { ["VALORANT-Win64-Shipping.exe"] = GamingChoices.OnWithAntiCheat } }.Allowed("VALORANT-Win64-Shipping.exe").Measure);

// 2. Finding anti-cheat from the game's name and folder.
string root = Directory.CreateTempSubdirectory("rigdiff-anticheat-").FullName;
try
{
    string Make(string exe, params string[] extra)
    {
        string path = Path.Combine(root, exe);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "");
        foreach (string e in extra) Directory.CreateDirectory(Path.Combine(root, e));
        return path;
    }
    Check("campaign game in a Steam folder: no anti-cheat", !GamingChoices.InFolder("Story.exe", Make(@"steamapps\common\Story\bin\Story.exe")));
    Check("Easy Anti-Cheat three folders up: found", GamingChoices.InFolder("Online.exe", Make(@"steamapps\common\Online\Proj\Binaries\Win64\Online.exe", @"steamapps\common\Online\EasyAntiCheat")));
    Check("BattlEye beside the game: found", GamingChoices.InFolder("Shooter.exe", Make(@"steamapps\common\Shooter\Shooter.exe", @"steamapps\common\Shooter\BattlEye")));
    Check("another program's anti-cheat in the shared folder doesn't count", !GamingChoices.InFolder("Solo.exe", Make(@"Program Files (x86)\Solo\Solo.exe", @"Program Files (x86)\EasyAntiCheat")));
    Check("CS2 (no sign in its folder): known by name", GamingChoices.InFolder("cs2.exe", Make(@"steamapps\common\CS\cs2.exe")));
    Check("Riot games: found", GamingChoices.InFolder("Any.exe", Make(@"Riot Games\Any\Any.exe")));
    Check("folder unknown: treated as anti-cheat", GamingChoices.InFolder("Mystery.exe", null));
    Check("folder gone: treated as anti-cheat", GamingChoices.InFolder("Gone.exe", Path.Combine(root, "nowhere", "Gone.exe")));
}
finally { Directory.Delete(root, true); }

// 3. Waiting for a "game" (ping.exe): nobody gains a handle to it, and the wait ends when it closes.
using var ping = Process.Start(new ProcessStartInfo("ping.exe", "-n 15 127.0.0.1") { RedirectStandardOutput = true, UseShellExecute = false })!;
Thread.Sleep(1500);
var game = new RunningGame(ping.Id, "PING.EXE", "is a test");
int before = OpenHandles(ping);
var clock = Stopwatch.StartNew();
var wait = Task.Run(() => GameDetector.WaitUntilClosed(game, CancellationToken.None));
int most = 0;
while (clock.Elapsed.TotalSeconds < 11) { most = Math.Max(most, OpenHandles(ping)); Thread.Sleep(20); }
Check($"the game isn't opened while waiting ({before} handles before, at most {most} during)", most <= before && !wait.IsCompleted);
Check($"the wait ends after the game closes ({(wait.Wait(20_000) ? clock.Elapsed.TotalSeconds : -1):0} s)", wait.IsCompletedSuccessfully && wait.Result && ping.HasExited);
Check("a game that already closed: no wait", GameDetector.WaitUntilClosed(game, CancellationToken.None));
using var stop = new CancellationTokenSource(500);
var self = Process.GetCurrentProcess();
Check("cancelled: says so at once", !GameDetector.WaitUntilClosed(new RunningGame(self.Id, self.ProcessName + ".exe", "is a test"), stop.Token));

clock.Restart();
for (int i = 0; i < 100; i++) ProcessSnapshot.Started(self.Id, self.ProcessName + ".exe");
Console.WriteLine($"  one look takes {clock.Elapsed.TotalMilliseconds / 100:0.0} ms, every 10 seconds");

Console.WriteLine(failed == 0 ? "All passed." : $"{failed} failed.");
return failed == 0 ? 0 : 1;

// How many handles exist to a process, in every program together (asked through the test's own handle to its own child).
static int OpenHandles(Process p)
{
    var info = new byte[56];
    if (NtQueryObject(p.Handle, 0, info, info.Length, out _) != 0) throw new InvalidOperationException("couldn't ask Windows");
    return BitConverter.ToInt32(info, 8);
}
[DllImport("ntdll.dll")] static extern int NtQueryObject(IntPtr handle, int kind, byte[] info, int length, out int needed);
