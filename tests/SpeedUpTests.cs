#:property TargetFramework=net10.0-windows
#:property PublishAot=false
#:project ../src/RigDiff.Core/RigDiff.Core.csproj
// Speed up's early answer (founder, Dec 15, 2026): problems with the update's own apps count against it,
// other apps' problems are listed apart, and a check stopped too early says nothing. Run: dotnet run tests/SpeedUpTests.cs
using RigDiff.Core;

int failed = 0;
void Check(string what, bool ok) { Console.WriteLine($"{(ok ? "ok    " : "FAILED")} {what}"); if (!ok) failed++; }

const double MB = 1024 * 1024;
AppActivity App(string name, double perHour, bool growing = false) =>
    new(name, (ulong)(perHour * 2), perHour, 0.5, 100 * (long)MB, growing ? 400 * (long)MB : 100 * (long)MB, 400 * (long)MB, growing);
MeasurementResult Measured(TimeSpan length, params AppActivity[] apps) => new(length, apps, [], null, 400, 1, 20 * (long)MB, 40 * (long)MB);
var running = new SpeedUpResult(7, "running", DateTime.Now.AddHours(-2), DateTime.Now);
var two = TimeSpan.FromHours(2);

var a = SpeedUp.Answer(running, Measured(two, App("nvcontainer.exe", 3000 * MB), App("chrome.exe", 2000 * MB)), ["nvcontainer.exe"], null, null);
Check("The update's own app writing 3 GB an hour is a problem for it", a.Level == "bad" && a.Found!.Count == 1 && a.Found[0].StartsWith("nvcontainer.exe"));
Check("Another app's problem is listed apart, not counted", a.Elsewhere!.Count == 1 && a.Elsewhere[0].StartsWith("chrome.exe"));
Check("The headline says what was measured", a.Headline!.Contains("nvcontainer.exe writes about"));
Check("What the update's own app did is listed", a.Measured!.Count == 1 && a.Measured[0].StartsWith("nvcontainer.exe: about"));

var b = SpeedUp.Answer(running, Measured(two, App("nvcontainer.exe", 5 * MB), App("chrome.exe", 2000 * MB)), ["nvcontainer.exe"], null, null);
Check("Quiet own apps: nothing alarming in the first 2 hours", b.Level == "ok" && b.State == "done" && b.Headline == "Nothing alarming in the first 2 hours.");

var c = SpeedUp.Answer(running, Measured(two, App("chrome.exe", 2000 * MB)), [], null, null);
Check("No own apps known: nothing counts against the update, and it says so", c.Level == "ok" && c.Note!.Contains("couldn't tell which apps belong"));

var d = SpeedUp.Answer(running, Measured(TimeSpan.FromMinutes(8), App("nvcontainer.exe", 3000 * MB)), ["nvcontainer.exe"], null, "VALORANT-Win64-Shipping.exe started, so Diff stopped measuring after 8 minutes.");
Check("Stopped by a game after 8 minutes: too early to say anything", d.State == "stopped" && d.Headline == "Stopped too early to say anything" && d.Note!.Contains("started"));

var e = SpeedUp.Answer(running, Measured(TimeSpan.FromMinutes(60), App("nvcontainer.exe", 5 * MB)), ["nvcontainer.exe"], null, null);
Check("An hour of measuring says 'the first hour'", e.Headline == "Nothing alarming in the first hour.");

var g = SpeedUp.Answer(running, Measured(two, App("nvcontainer.exe", 5 * MB, growing: true)), ["nvcontainer.exe"], null, null);
Check("Own app's memory still growing is worth watching", g.Level == "watch" && g.Found!.Count == 1);
// Check now (founder, Dec 16, 2026): a first look after 10 minutes, by the same rules.
var ten = TimeSpan.FromMinutes(10);
var f1 = SpeedUp.FirstLook(running, Measured(ten, App("nvcontainer.exe", 3000 * MB), App("chrome.exe", 2000 * MB)), ["nvcontainer.exe"], null);
Check("First look: the update's own app writing 3 GB an hour is a problem", f1.FirstLevel == "bad" && f1.FirstAt is not null && f1.FirstHeadline!.StartsWith("nvcontainer.exe") && f1.State == "running");
var f2 = SpeedUp.FirstLook(running, Measured(ten, App("nvcontainer.exe", 5 * MB)), ["nvcontainer.exe"], null);
Check("First look: quiet says 'nothing alarming in the first 10 minutes'", f2.FirstLevel == "ok" && f2.FirstHeadline == "Nothing alarming in the first 10 minutes.");
var later2 = SpeedUp.Answer(f1, Measured(two, App("nvcontainer.exe", 5 * MB)), ["nvcontainer.exe"], null, null);
Check("The early answer keeps the first look beside it", later2.FirstLevel == "bad" && later2.Level == "ok");

// The rig test (founder, Dec 16, 2026): an update gets only its own apps' share of a whole-PC measurement.
var (sl, sh) = SpeedUp.ShareOf(Measured(ten, App("nvcontainer.exe", 5 * MB), App("chrome.exe", 3000 * MB)), ["nvcontainer.exe"], null);
Check("Rig test: another app's problem isn't put on the update", sl == "ok" && sh == "Nothing alarming from its apps in 10 minutes.");
var (bl, bh) = SpeedUp.ShareOf(Measured(ten, App("nvcontainer.exe", 3000 * MB)), ["nvcontainer.exe"], null);
Check("Rig test: its own app's problem is", bl == "bad" && bh.StartsWith("nvcontainer.exe writes"));
// An update's own apps: from Windows' records, and by its name; installers never.
var discord = new UpdateEvent(DateTime.Now, true, UpdateKind.DesktopApp, "Discord", "1.0.9272", "1.0.9273", true);
var own = SpeedUp.OwnApps(discord, [], Measured(ten, App("Discord.exe", MB), App("chrome.exe", MB), App("msiexec.exe", MB)));
Check("Discord's own app is found by its name; others and installers aren't", own.SetEquals(["Discord.exe"]));

// Several asks wait together (a test folder, never the real one the service reads).
SpeedUp.Folder = Path.Combine(Path.GetTempPath(), "rigdiff-speedup-test-" + Environment.ProcessId);
Directory.CreateDirectory(SpeedUp.Folder);
try
{
    SpeedUp.Ask(1); SpeedUp.Ask(2); SpeedUp.Ask(3); SpeedUp.Ask(2); SpeedUp.AskKeepGoing(1);
    var asks = SpeedUp.Take();
    Check("Three updates asked for in a row: all three are taken, once each", asks.Select(a => a.UpdateId).Order().SequenceEqual([1L, 2, 3]));
    Check("An ask to keep going stays for the running check", SpeedUp.Pending() is [{ KeepGoing: true, UpdateId: 1 }] && SpeedUp.Take().Count == 0);
    File.WriteAllText(SpeedUp.RequestFile, $"{{\"updateId\":9,\"asked\":\"{DateTime.Now:O}\",\"keepGoing\":false}}");
    Check("The older one-ask file is still read", SpeedUp.Take() is [{ UpdateId: 9 }]);
}
finally { Directory.Delete(SpeedUp.Folder, true); }

// A first look mid-way hands over what was measured so far, and measuring carries on (read-only, about 14 seconds).
MeasurementResult? glimpsed = null;
var whole = Measurement.Run(TimeSpan.FromSeconds(14), null, CancellationToken.None, null, null, t => glimpsed is null && t >= TimeSpan.FromSeconds(5), m => glimpsed = m);
Check($"First look after about 5 seconds ({glimpsed?.Duration.TotalSeconds:0.0} s), the whole run about 14 ({whole.Duration.TotalSeconds:0.0} s)",
    glimpsed is { Duration.TotalSeconds: >= 4.5 and < 8 } && whole.Duration.TotalSeconds is >= 13.5 and < 17);
Check("The whole run counts the apps from before the first look too", whole.Apps.Count >= glimpsed!.Apps.Count / 2 && whole.Apps.Sum(a => (double)a.BytesWritten) >= glimpsed.Apps.Sum(a => (double)a.BytesWritten));

// A short real measurement on this PC, as the service runs it (read-only).
SpeedUp.Length = TimeSpan.FromSeconds(20);
var real = Measurement.Run(SpeedUp.Length, null, CancellationToken.None);
var r = SpeedUp.Answer(running, real, ["explorer.exe"], BaselineStore.Load(), null);
Check("A real 20-second check stops too early to say anything", r.State == "stopped" && r.Headline == "Stopped too early to say anything");

Console.WriteLine(failed == 0 ? "All passed." : $"{failed} failed.");
return failed == 0 ? 0 : 1;
