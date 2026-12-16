#:property TargetFramework=net10.0-windows
#:property PublishAot=false
#:project ../src/RigDiff.Core/RigDiff.Core.csproj
// Power and battery (founder, Dec 15, 2026): Windows' battery report read as data, sleep drain, wake sources,
// and power setting changes. The founder's PC has no battery, so the laptop report here is a made-up sample in
// Windows' real format (checked against a report from the founder's PC). Run: dotnet run tests/PowerTests.cs
using System.Xml.Linq;
using RigDiff.Core;

int failed = 0;
void Check(string what, bool ok) { Console.WriteLine($"{(ok ? "ok    " : "FAILED")} {what}"); if (!ok) failed++; }

const string Laptop = """
<?xml version="1.0" encoding="utf-8"?>
<BatteryReport xmlns="http://schemas.microsoft.com/battery/2012">
  <SystemInformation><ComputerName>SOMEONES-LAPTOP</ComputerName><PlatformRole>Mobile</PlatformRole></SystemInformation>
  <Batteries>
    <Battery><Id>DELL ABC</Id><Manufacturer>SMP</Manufacturer><SerialNumber>12345</SerialNumber><Chemistry>LiP</Chemistry>
      <DesignCapacity>54000</DesignCapacity><FullChargeCapacity>45900</FullChargeCapacity><CycleCount>212</CycleCount></Battery>
  </Batteries>
  <RecentUsage>
    <UsageEntry LocalTimestamp="2026-12-14T22:00:00" Duration="36000000000" Ac="0" EntryType="Active" ChargeCapacity="40000" FullChargeCapacity="45900" />
    <UsageEntry LocalTimestamp="2026-12-14T23:00:00" Duration="288000000000" Ac="0" EntryType="Suspend" ChargeCapacity="34000" FullChargeCapacity="45900" />
    <UsageEntry LocalTimestamp="2026-12-15T07:00:00" Duration="18000000000" Ac="0" EntryType="Active" ChargeCapacity="31600" FullChargeCapacity="45900" />
  </RecentUsage>
  <History>
    <HistoryEntry LocalStartDate="2026-12-13T00:00:00" LocalEndDate="2026-12-13T23:59:59" DesignCapacity="54000" FullChargeCapacity="46000" CycleCount="211"
      ActiveAcTime="PT2H" ActiveDcTime="PT4H" CsAcTime="PT0S" CsDcTime="PT8H" ActiveDcEnergy="28000" CsDcEnergy="2400" />
    <HistoryEntry LocalStartDate="2026-12-14T00:00:00" LocalEndDate="2026-12-14T23:59:59" DesignCapacity="54000" FullChargeCapacity="45900" CycleCount="212"
      ActiveAcTime="PT1H" ActiveDcTime="PT10M" CsAcTime="PT0S" CsDcTime="PT0S" ActiveDcEnergy="900" CsDcEnergy="0" />
  </History>
</BatteryReport>
""";

var report = BatteryReports.Parse(XDocument.Parse(Laptop));
Check("one battery, health 85%", report.Packs.Count == 1 && Math.Round(report.Packs[0].HealthPercent!.Value) == 85 && report.Packs[0].Cycles == 212);
Check("nothing identifying is kept (no name, no serial)", !System.Text.Json.JsonSerializer.Serialize(report).Contains("12345") && !System.Text.Json.JsonSerializer.Serialize(report).Contains("SOMEONES"));
Check("two days of history", report.Days.Count == 2);
Check("in use on battery: 28,000 mWh in 4 hours = 7,000 mW", report.Days[0].ActiveMW is double a && Math.Round(a) == 7000);
Check("asleep on battery: 2,400 mWh in 8 hours = 300 mW", report.Days[0].SleepMW is double s && Math.Round(s) == 300);
Check("10 minutes on battery is too little to say", report.Days[1].ActiveMW is null);
var sleeps = BatteryReports.SleepsOnBattery(report.Recent);
Check("the 8-hour sleep used 2,400 mWh", sleeps.Count == 1 && sleeps[0].UsedMWh == 2400 && sleeps[0].Length == TimeSpan.FromHours(8));

Check("wake source: unknown", SleepHistory.Source("Unknown", "") == "Not recorded by Windows");
Check("wake source: a device", SleepHistory.Source("Device -HID-compliant mouse", null) == "HID-compliant mouse");
Check("wake source: a timer's program by file name only", SleepHistory.Source("", @"\Device\HarddiskVolume3\Windows\System32\svchost.exe (SystemEventsBroker)") == "A timer set by svchost.exe");

var sleepValue = new PowerValue("Sleep after", 1800, null, "time");
var before = new PowerInfo("Balanced", "Balanced", [sleepValue], true, true, ["HID-compliant mouse"], false);
var after = before with { Plan = "Vendor Turbo", Values = [sleepValue with { Ac = 0 }], WakeDevices = ["HID-compliant mouse", "Intel(R) Ethernet"] };
Snapshot Snap(PowerInfo p) => new(1, DateTime.Now, "1", [], [], [], [], [], [], [], Power: p);
var changes = SnapshotDiff.Compare(Snap(before), Snap(after)).Changes.Where(c => c.Area == "Power settings").Select(c => c.Sentence).ToList();
Check("plan change named", changes.Contains("Power plan changed from Balanced to Vendor Turbo"));
Check("sleep timer change in words", changes.Contains("Sleep after changed from 30 minutes to never"));
Check("new wake device", changes.Contains("Can now wake the PC from sleep: Intel(R) Ethernet"));

// On this PC, live (read-only).
var now = PowerSettings.Read();
Console.WriteLine($"\nThis PC: plan {now.Plan}, mode {now.Mode ?? "?"}, battery {now.HasBattery}, hibernate {now.Hibernate}, fast start-up {now.FastStartup}");
foreach (var v in now.Values) Console.WriteLine($"  {v.Name}: {(v.Ac is int x ? PowerSettings.Say(v, x) : "?")}{(v.Dc is int y ? $" / on battery {PowerSettings.Say(v, y)}" : "")}");
Console.WriteLine($"  May wake the PC: {string.Join(", ", now.WakeDevices)}");
foreach (var g in PowerReadings.Gpus()) Console.WriteLine($"  {g.Name}: {g.Watts} W, {g.Busy}% busy");
Console.WriteLine($"  Memory in use: {Format.Size(PowerReadings.MemoryInUse() ?? 0)}");
var wakes = SleepHistory.Read(DateTime.Now.AddDays(-90));
Console.WriteLine($"  Wake-ups in 90 days: {wakes.Count}; sources: {string.Join(", ", wakes.Select(w => w.Source).Distinct())}");
Check("this PC's plan read", now.Plan is not null && now.Values.Count > 5);

// Quick scan power lines (laptop cases can't be measured on the founder's desktop, so checked here).
var ten = TimeSpan.FromMinutes(10);
var desk = ScanPowerText.Lines(new ScanPower("RTX", 56.4, 80, 21, 12L << 30, 12L << 30, false, null, null, 0, null, null, null, null), ten);
Check("scan, desktop: graphics card watts, no battery line", desk[0].Contains("about 56 W on average, 80 W at most (21 readings)") && !desk.Any(l => l.Contains("Battery")));
var plugged = ScanPowerText.Lines(new ScanPower(null, null, null, 0, null, null, true, true, null, 0, 90, 91, null, null), ten);
Check("scan, laptop plugged in: says no drain was measured", plugged.Any(l => l.Contains("plugged in the whole time")) && plugged[0].Contains("not measured"));
var unplugged = ScanPowerText.Lines(new ScanPower(null, null, null, 0, null, null, true, false, 9_400 / 1000.0, 20, 80, 77, 40_000, 38_800), ten);
Check("scan, laptop on battery: watts and % an hour", unplugged.Any(l => l.Contains("about 9.4 W on average")) && unplugged.Any(l => l.Contains("80% at the start, 77% at the end, about 18% an hour")));
foreach (string l in unplugged) Console.WriteLine($"  {l}");

Console.WriteLine(failed == 0 ? "\nAll passed." : $"\n{failed} FAILED.");
return failed == 0 ? 0 : 1;
