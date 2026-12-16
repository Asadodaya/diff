#:property TargetFramework=net10.0-windows
#:property PublishAot=false
#:project ../src/RigDiff.Core/RigDiff.Core.csproj
// Programs that close during a measurement still count (release stress test, Dec 16, 2026): a short helper, like a
// small updater, writes 40 MB to a temporary file over about 10 seconds while keeping the processor busy, and closes
// in the middle of a 25-second measurement. Diff looks every 5 seconds, so what a program does in its last few
// seconds can be missed (more on a slow PC): at least 15 MB and 2 s of processor must count (before the fix: none). The file is deleted. Takes about 30 seconds.
// Run: dotnet run tests/MeasurementTests.cs
using System.Diagnostics;
using RigDiff.Core;

int failed = 0;
void Check(string what, bool ok) { Console.WriteLine($"{(ok ? "ok    " : "FAILED")} {what}"); if (!ok) failed++; }

string file = Path.Combine(Path.GetTempPath(), $"rigdiff-measure-test-{Guid.NewGuid():N}.bin");
string script = $"$b = New-Object byte[] (1MB); $f = [IO.File]::OpenWrite('{file}'); " +
    "1..40 | ForEach-Object { $f.Write($b, 0, $b.Length); $f.Flush($true); $end = (Get-Date).AddMilliseconds(250); while ((Get-Date) -lt $end) { } }; $f.Close()";
Process? helper = null;
var measuring = Task.Run(() => Measurement.Run(TimeSpan.FromSeconds(25), null, CancellationToken.None));
Thread.Sleep(2000);
helper = Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -Command \"{script}\"") { UseShellExecute = false, CreateNoWindow = true });
var result = measuring.Result;
bool closedBefore = helper!.HasExited;
File.Delete(file);

var ps = result.Apps.FirstOrDefault(a => a.Name.Equals("powershell.exe", StringComparison.OrdinalIgnoreCase));
double cpuSeconds = ps is null ? 0 : ps.ProcessorPercent / 100 * result.Duration.TotalSeconds * Environment.ProcessorCount;
Check("The helper closed before the measurement ended", closedBefore);
Check($"Its writes still count ({(ps is null ? "missing" : Format.Size(ps.BytesWritten))}, expected at least 15 MB)", ps is not null && ps.BytesWritten >= 15UL * 1024 * 1024);
Check($"Its processor time still counts ({cpuSeconds:0.0} s, expected at least 2 s)", cpuSeconds >= 2);

Console.WriteLine(failed == 0 ? "All passed." : $"{failed} failed.");
return failed == 0 ? 0 : 1;
