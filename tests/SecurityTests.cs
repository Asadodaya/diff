// Tests of the privacy and security fixes (Dec 15, 2026), in a temporary folder; changes nothing else on the PC.
// Buff's own checks are in BuffSecurityTests.cs (private, with Buff).
// No packages needed: dotnet run tests/SecurityTests.cs   (in a normal window, not as administrator)
// With a path: also tries the name clean-up on that COPY of a real database (it changes the copy).
#:property TargetFramework=net10.0-windows
#:property PublishAot=false
#:project ../src/RigDiff.Core/RigDiff.Core.csproj
using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using RigDiff.Core;

int failed = 0;
void Check(string what, bool ok) { Console.WriteLine($"{(ok ? "ok    " : "FAILED")} {what}"); if (!ok) failed++; }
bool Throws(Action a) { try { a(); return false; } catch (Exception e) when (e is UnauthorizedAccessException or IOException) { return true; } }
Snapshot Snap(string task) => new(1, DateTime.Now, "26300", [new AppItem("Realtek Audio", "1", null, "Desktop")], [], [], [new TaskItem(task, true, "x.exe")], [], [], []);

// Names
string[] who = ["Zaphodb", "Al"];
Check("A name in a task's folder is removed", Privacy.Scrub(@"\Users\zaphodb\NVIDIA Shader Compiler", who) == @"\Users\<user>\NVIDIA Shader Compiler");
Check("Any person's folder is removed, even an unknown name", Privacy.Scrub(@"C:\Users\Someone Else\x", []) == @"C:\Users\<user>\x");
Check("The shared folder stays", Privacy.Scrub(@"C:\Users\Public\x", []) == @"C:\Users\Public\x");
Check("A short name doesn't change other words", Privacy.Scrub("Realtek Al", who) == "Realtek <user>");
Check("Account numbers are removed (local and work accounts)", Privacy.Scrub("a S-1-5-21-1-2-3-1001 b S-1-12-1-1-2-3-4", []) == "a <this user> b <this user>");
Check("Cleaning twice changes nothing more", Privacy.Scrub(Privacy.Scrub(@"\Users\zaphodb\x", who), who) == @"\Users\<user>\x");
Check("This PC's names are found", Privacy.Names().Count > 0);

// The protected folder, seen as an ordinary program (this test owns the files; normally administrators do)
if (new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)) { Console.WriteLine("Run this in a normal window, not as administrator."); return 2; }
var me = WindowsIdentity.GetCurrent().User!;
string root = Path.Combine(Path.GetTempPath(), "diff-security-" + Guid.NewGuid().ToString("N")[..8]), data = Path.Combine(root, "RigDiff"), outside = Path.Combine(root, "outside");
Directory.CreateDirectory(data); Directory.CreateDirectory(outside); File.WriteAllText(Path.Combine(outside, "keep.txt"), "keep");
void Mklink(string link, string to) => Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{to}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!.WaitForExit();
try
{
    string db = Path.Combine(data, "rigdiff.db"), choices = Path.Combine(data, "gaming-choices.json");
    File.WriteAllText(choices, """{"Games":{"a.exe":"on"}}""");
    string speedUp = Path.Combine(data, "speed-up-request.json");
    File.WriteAllText(speedUp, "{}");
    Mklink(Path.Combine(data, "planted"), outside);
    using (var service = new Database(db)) // the service has the database open
    {
        service.AddSnapshot(Snap(@"\Users\zaphodb\x"), "daily");
        service.AddFinding("Info", "Tasks", @"Task added: \Users\zaphodb\x");
        service.RemoveNames(who);
        Check("Stored snapshots are cleaned", service.LatestSnapshot()!.Tasks[0].Path == @"\Users\<user>\x" && service.LatestSnapshot()!.Apps[0].Name == "Realtek Audio");
        Check("Stored findings are cleaned", service.Findings()[0].Sentence == @"Task added: \Users\<user>\x");
        SecureFolder.Lock(data, me);
        Check("A planted link is removed, not what it points to", !Directory.Exists(Path.Combine(data, "planted")) && File.Exists(Path.Combine(outside, "keep.txt")));
        Check("Other programs can't add files", Throws(() => File.WriteAllText(Path.Combine(data, "new.txt"), "x")));
        Check("Other programs can't change the records", Throws(() => File.Open(db, FileMode.Open, FileAccess.Write, FileShare.ReadWrite).Dispose()));
        Check("The app can ask for a Speed up", !Throws(() => File.WriteAllText(speedUp, """{"updateId":7}""")) && File.ReadAllText(speedUp).Contains("7"));
        Check("The app can still save a game choice", !Throws(() => File.WriteAllText(choices, """{"Games":{"a.exe":"off"}}""")) && File.ReadAllText(choices).Contains("off"));
        using var app = new Database(db, readOnly: true);
        Check("The app can read while the service runs", app.CountSnapshots() == 1);
        Check("Locking again changes nothing", SecureFolder.Lock(data, me).Count == 0);
        Check("The saved choices are still there", File.ReadAllText(choices).Contains("off"));
    }
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    Unlock(data); foreach (string f in new[] { db + "-wal", db + "-shm" }) File.Delete(f);
    SecureFolder.Lock(data, me);
    using (var app = new Database(db, readOnly: true)) Check("The app can read while the service is stopped", app.CountSnapshots() == 1 && app.Findings().Count == 1);
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

    string linked = Path.Combine(root, "linked");
    Mklink(linked, outside);
    // Not being an administrator, this test can't add the choices file once the new folder is protected: that part is expected to stop it.
    Throws(() => SecureFolder.Lock(linked, me));
    Check("A link in place of the folder becomes a real folder", !new DirectoryInfo(linked).Attributes.HasFlag(FileAttributes.ReparsePoint) && File.Exists(Path.Combine(outside, "keep.txt")));

    // The two files anyone may write: a normal one is read, a huge one is refused (Dec 17, 2026).
    string small = Path.Combine(outside, "small.json"), huge = Path.Combine(outside, "huge.json");
    File.WriteAllText(small, "{\"games\":{}}");
    File.WriteAllText(huge, new string(' ', SecureFolder.MostBytes + 1));
    Check("A normal choices file is read", SecureFolder.ReadSmall(small).Contains("games"));
    Check("A file over 64 KB is refused, not read", Throws(() => SecureFolder.ReadSmall(huge)));
}
finally
{
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    foreach (string d in new[] { data, Path.Combine(root, "linked") }) if (Directory.Exists(d)) Unlock(d);
    Directory.Delete(root, true);
}

if (args.Length > 0)
{
    Snapshot? before, after; long n, f, u; IReadOnlyList<PlannedChange> diff;
    using (var ro = new Database(args[0], readOnly: true)) { before = ro.LatestSnapshot(); n = ro.CountSnapshots(); f = ro.Findings(limit: 100000).Count; u = ro.CountUpdates(); }
    using (var rw = new Database(args[0])) // upgrading cleans the names, as the service will do
    {
        after = rw.LatestSnapshot();
        Check($"Real copy: nothing lost ({n} snapshots, {f} findings, {u} updates)", rw.CountSnapshots() == n && rw.Findings(limit: 100000).Count == f && rw.CountUpdates() == u);
    }
    diff = before!.Tasks.Zip(after!.Tasks).Where(p => p.First != p.Second).Select(p => new PlannedChange(p.First.Path.Length, p.Second.Path)).ToList();
    Console.WriteLine($"       Changed task names: {string.Join("; ", diff.Select(d => d.Now))}");
    string Json(object o) => JsonSerializer.Serialize(o);
    Check("Real copy: apps, drivers, services and start-up items unchanged", Json(before.Apps) == Json(after.Apps) && Json(before.Drivers) == Json(after.Drivers) && Json(before.Services) == Json(after.Services) && Json(before.Startup) == Json(after.Startup));
    Check("Real copy: a new snapshot doesn't report cleaned names as changes", !SnapshotDiff.Compare(after, Inventory.Take()).Changes.Any(c => c.Sentence.Contains("<user>")));
}
Console.WriteLine(failed == 0 ? "All passed." : $"{failed} failed.");
return failed;

void Unlock(string folder)
{
    foreach (string f in Directory.GetFiles(folder)) { var i = new FileInfo(f); var s = i.GetAccessControl(); s.AddAccessRule(new(me, FileSystemRights.FullControl, AccessControlType.Allow)); i.SetAccessControl(s); }
    var d = new DirectoryInfo(folder); var r = d.GetAccessControl(); r.AddAccessRule(new(me, FileSystemRights.FullControl, AccessControlType.Allow)); d.SetAccessControl(r);
}
record PlannedChange(int Before, string Now);
