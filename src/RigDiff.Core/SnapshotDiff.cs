namespace RigDiff.Core;

/// <summary>One thing that differs between two snapshots, already in plain words.</summary>
/// <param name="Area">"Apps", "Drivers", "Services", "Scheduled tasks", "Start-up items", "Drive space".</param>
/// <param name="Change">"Added", "Removed", "Updated", "Changed".</param>
public sealed record SnapshotChange(string Area, string Change, string Sentence);

/// <summary>Everything that differs between an earlier and a later snapshot.</summary>
/// <param name="FrameworkChanges">Store frameworks (shared parts apps use) added, removed or updated: counted, not listed.</param>
public sealed record SnapshotComparison(
    DateTime From,
    DateTime To,
    IReadOnlyList<SnapshotChange> Changes,
    int FrameworkChanges);

/// <summary>
/// Compares two snapshots. Only states facts ("added", "removed", "switched on"),
/// never guesses why; the update timeline for the same period is shown next to it.
/// </summary>
public static class SnapshotDiff
{
    /// <summary>Drive space changes smaller than this (10 MB) aren't listed.</summary>
    public const long DriveSpaceMinChange = 10L * 1024 * 1024;

    public static SnapshotComparison Compare(Snapshot before, Snapshot after)
    {
        var changes = new List<SnapshotChange>();
        int frameworkChanges = 0;

        // --- Apps: same kind + name; version changes are updates.
        // Names without their version, so "NVIDIA Graphics Driver 621.40" → "621.47" counts as an update, not remove + install.
        // Store apps by their package name when both snapshots have it: the name people see can change
        // (Dec 10: "Microsoft Photos" became "Windows Photo Viewer" and showed as removed + installed).
        bool byPackage = before.Apps.Concat(after.Apps).Where(a => a.Kind == "Store").All(a => a.Package is not null);
        string AppKey(AppItem a) => byPackage && a.Kind == "Store"
            ? $"Store|{a.Package}"
            : $"{a.Kind}|{Format.NameWithoutVersion(a.Name, a.Version)}";
        var appsBefore = Group(before.Apps, AppKey);
        var appsAfter = Group(after.Apps, AppKey);
        foreach (string key in appsBefore.Keys.Union(appsAfter.Keys).Order(StringComparer.OrdinalIgnoreCase))
        {
            var b = appsBefore.GetValueOrDefault(key);
            var a = appsAfter.GetValueOrDefault(key);
            var sample = (a ?? b)![0];
            string what = sample.Kind == "Store" ? "Store app" : "App";
            string name = Format.NameWithoutVersion(sample.Name, sample.Version);
            string? change = null, sentence = null;
            if (b is null)
                (change, sentence) = ("Added", $"{what} installed: {name} {Ver(sample.Version)}".TrimEnd());
            else if (a is null)
                (change, sentence) = ("Removed", $"{what} removed: {name} {Ver(sample.Version)}".TrimEnd());
            else
            {
                string vb = Versions(b), va = Versions(a);
                string oldName = Format.NameWithoutVersion(b[0].Name, b[0].Version);
                bool renamed = !oldName.Equals(name, StringComparison.OrdinalIgnoreCase);
                string calledBefore = renamed ? $" (called {oldName} before)" : "";
                if (vb != va)
                {
                    string lower = b.Count == 1 && a.Count == 1 && Version.TryParse(vb, out var x) && Version.TryParse(va, out var y) && y < x
                        ? " (a lower version number than before)" : "";
                    (change, sentence) = ("Updated", $"{what} updated: {name}{calledBefore}, from {vb} to {va}{lower}");
                }
                else if (renamed)
                    (change, sentence) = ("Changed", $"{what} renamed: {oldName} is now called {name} (same version, {va})");
            }
            if (change is null) continue;
            if (sample.Framework) { frameworkChanges++; continue; }
            changes.Add(new SnapshotChange("Apps", change, sentence!));
        }

        // --- Drivers: same device + type; version changes are updates. (Several devices can share a name.)
        var driversBefore = Group(before.Drivers, d => $"{d.DeviceClass}|{d.Device}");
        var driversAfter = Group(after.Drivers, d => $"{d.DeviceClass}|{d.Device}");
        foreach (string key in driversBefore.Keys.Union(driversAfter.Keys).Order(StringComparer.OrdinalIgnoreCase))
        {
            var b = driversBefore.GetValueOrDefault(key);
            var a = driversAfter.GetValueOrDefault(key);
            var sample = (a ?? b)![0];
            string device = sample.Device;
            if (b is null)
                changes.Add(new SnapshotChange("Drivers", "Added", $"Driver added: {device} {Ver(sample.Version)}".TrimEnd()));
            else if (a is null)
                changes.Add(new SnapshotChange("Drivers", "Removed", $"Driver removed: {device} {Ver(sample.Version)}".TrimEnd()));
            else
            {
                // Compare the versions in use, not how many devices use them: plugging in a USB device, or
                // Windows re-detecting hardware (e.g. after a BIOS update), only changes the count (noise, Dec 7).
                string vb = string.Join(", ", b.Select(DriverVersion).Distinct().Order());
                string va = string.Join(", ", a.Select(DriverVersion).Distinct().Order());
                if (vb != va)
                    changes.Add(new SnapshotChange("Drivers", "Updated", $"Driver updated: {device}, from {vb} to {va}"));
            }
        }

        // --- Services: added, removed, start type changed.
        var servicesBefore = before.Services.ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
        var servicesAfter = after.Services.ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
        foreach (string name in servicesBefore.Keys.Union(servicesAfter.Keys).Order(StringComparer.OrdinalIgnoreCase))
        {
            servicesBefore.TryGetValue(name, out var b);
            servicesAfter.TryGetValue(name, out var a);
            string label(ServiceItem s) => s.DisplayName is { Length: > 0 } d && d != s.Name ? $"{d} ({s.Name})" : s.Name;
            if (b is null)
                changes.Add(new SnapshotChange("Services", "Added", $"Service added: {label(a!)}, {Starts(a!.StartType)}"));
            else if (a is null)
                changes.Add(new SnapshotChange("Services", "Removed", $"Service removed: {label(b)}"));
            else if (a.StartType != b.StartType)
                changes.Add(new SnapshotChange("Services", "Changed",
                    $"Service {label(a)}: now {Starts(a.StartType)}; before, it {Starts(b.StartType)}"));
        }

        // --- Scheduled tasks: added, removed, switched on/off.
        var tasksBefore = before.Tasks.GroupBy(t => t.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var tasksAfter = after.Tasks.GroupBy(t => t.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        foreach (string path in tasksBefore.Keys.Union(tasksAfter.Keys).Order(StringComparer.OrdinalIgnoreCase))
        {
            tasksBefore.TryGetValue(path, out var b);
            tasksAfter.TryGetValue(path, out var a);
            string runs(TaskItem t) => t.Program is null ? "" : $" (runs {t.Program})";
            if (b is null)
                changes.Add(new SnapshotChange("Scheduled tasks", "Added",
                    $"Scheduled task added: {path}{runs(a!)}, {(a!.Enabled ? "switched on" : "switched off")}"));
            else if (a is null)
                changes.Add(new SnapshotChange("Scheduled tasks", "Removed", $"Scheduled task removed: {path}"));
            else if (a.Enabled != b.Enabled)
                changes.Add(new SnapshotChange("Scheduled tasks", "Changed",
                    $"Scheduled task {path}: switched {(a.Enabled ? "on" : "off")}"));
        }

        // --- Start-up items: added, removed, switched on/off.
        var startBefore = before.Startup.GroupBy(s => $"{s.Where}|{s.Name}").ToDictionary(g => g.Key, g => g.First());
        var startAfter = after.Startup.GroupBy(s => $"{s.Where}|{s.Name}").ToDictionary(g => g.Key, g => g.First());
        // The same item (name and program) that moved to another place, e.g. from "Run (this user)" to
        // "Run (all users)" after an app update: one line, not "added" + "removed" (Dec 10, Wooting).
        string Same(StartupItem s) => $"{s.Name}|{s.Program}";
        var gone = startBefore.Where(kv => !startAfter.ContainsKey(kv.Key)).Select(kv => kv.Value).ToList();
        var moved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in startAfter.Where(kv => !startBefore.ContainsKey(kv.Key)).Select(kv => kv.Value))
        {
            var b = gone.FirstOrDefault(g => Same(g).Equals(Same(a), StringComparison.OrdinalIgnoreCase));
            if (b is null) continue;
            gone.Remove(b);
            moved.Add($"{a.Where}|{a.Name}");
            moved.Add($"{b.Where}|{b.Name}");
            string onOff = a.Enabled == b.Enabled
                ? (a.Enabled ? "switched on" : "switched off")
                : $"now switched {(a.Enabled ? "on" : "off")} (was {(b.Enabled ? "on" : "off")})";
            changes.Add(new SnapshotChange("Start-up items", "Changed",
                $"Start-up item {a.Name} moved from {b.Where} to {a.Where}, {onOff}"));
        }
        foreach (string key in startBefore.Keys.Union(startAfter.Keys).Order(StringComparer.OrdinalIgnoreCase))
        {
            if (moved.Contains(key)) continue;
            startBefore.TryGetValue(key, out var b);
            startAfter.TryGetValue(key, out var a);
            if (b is null)
                changes.Add(new SnapshotChange("Start-up items", "Added",
                    $"Starts with Windows now: {a!.Name}{(a.Program is null ? "" : $" ({a.Program})")}, {(a.Enabled ? "switched on" : "switched off")}"));
            else if (a is null)
                changes.Add(new SnapshotChange("Start-up items", "Removed", $"No longer starts with Windows: {b.Name}"));
            else if (a.Enabled != b.Enabled)
                changes.Add(new SnapshotChange("Start-up items", "Changed",
                    $"Start-up item {a.Name}: switched {(a.Enabled ? "on" : "off")}"));
        }

        // --- Drive space: how much more or less is used on each drive.
        foreach (var a in after.Drives)
        {
            var b = before.Drives.FirstOrDefault(d => d.Drive.Equals(a.Drive, StringComparison.OrdinalIgnoreCase));
            if (b is null) continue;
            long delta = a.UsedBytes - b.UsedBytes;
            if (Math.Abs(delta) < DriveSpaceMinChange) continue; // small day-to-day changes (logs, caches) aren't listed
            changes.Add(new SnapshotChange("Drive space", "Changed",
                $"Drive {a.Drive} {Format.Size(Math.Abs(delta))} {(delta > 0 ? "more" : "less")} used " +
                $"(now {Format.Size(a.UsedBytes)} of {Format.Size(a.TotalBytes)})"));
        }

        // --- BIOS and the settings a BIOS update often resets.
        if (before.Firmware is { } fb && after.Firmware is { } fa)
        {
            if (fb.BiosVersion != fa.BiosVersion && fa.BiosVersion is not null)
                changes.Add(new SnapshotChange("BIOS", "Updated",
                    $"BIOS updated: {fa.Board ?? "motherboard"}, from {fb.BiosVersion ?? "?"} to {fa.BiosVersion}" +
                    (fa.BiosDate is null ? "" : $" (dated {fa.BiosDate})")));
            if (fb.SecureBootOn == true && fa.SecureBootOn == false)
                changes.Add(new SnapshotChange("BIOS", "Lowered", "Secure Boot was switched off (some games' anti-cheat, e.g. Riot Vanguard, need it)"));
            else if (fb.SecureBootOn == false && fa.SecureBootOn == true)
                changes.Add(new SnapshotChange("BIOS", "Raised", "Secure Boot was switched on"));
            if (fb.MemoryMTs is int mb && fa.MemoryMTs is int ma && mb != ma)
                changes.Add(new SnapshotChange("BIOS", ma < mb ? "Lowered" : "Raised",
                    $"Memory now runs at {ma} MT/s, was {mb} MT/s ({(ma - mb) * 100.0 / mb:+0;-0}%)" +
                    (ma < mb ? ". A BIOS update often switches the memory profile (XMP/EXPO) off." : "")));
            if (fb.VirtualizationOn is bool vb2 && fa.VirtualizationOn is bool va2 && vb2 != va2)
                changes.Add(new SnapshotChange("BIOS", "Changed",
                    $"Processor virtualization switched {(va2 ? "on" : "off")} in the BIOS (matters for WSL, Hyper-V, emulators; not games)"));
        }

        // --- Hardware limits (graphics card): any limit lowered or raised, with exact numbers.
        foreach (var a in after.GpuLimits ?? [])
        {
            var b = (before.GpuLimits ?? []).FirstOrDefault(g => g.Name == a.Name);
            if (b is null) continue;
            void Compare(string what, double? was, double? now, string unit)
            {
                if (was is not double w || now is not double n || Math.Abs(w - n) < 0.5) return;
                string direction = n < w ? "lowered" : "raised";
                changes.Add(new SnapshotChange("Hardware limits", n < w ? "Lowered" : "Raised",
                    $"{a.Name}: {what} {direction} from {w:0} {unit} to {n:0} {unit} ({(n - w) / w * 100:+0;-0}%)"));
            }
            Compare("power limit", b.PowerLimitW, a.PowerLimitW, "W");
            Compare("default power limit", b.DefaultPowerLimitW, a.DefaultPowerLimitW, "W");
            Compare("most power the card allows", b.MaxPowerLimitW, a.MaxPowerLimitW, "W");
            Compare("highest graphics speed", b.MaxGraphicsClockMHz, a.MaxGraphicsClockMHz, "MHz");
            Compare("highest memory speed", b.MaxMemoryClockMHz, a.MaxMemoryClockMHz, "MHz");
            Compare("connection (PCIe generation)", b.PcieGen, a.PcieGen, "");
            Compare("connection width (lanes)", b.PcieWidth, a.PcieWidth, "");
        }

        // --- Power settings (founder, Dec 15, 2026): what an update changed about how the PC uses power.
        if (before.Power is { } pb && after.Power is { } pa)
        {
            void Add(string sentence) => changes.Add(new SnapshotChange("Power settings", "Changed", sentence));
            if (pb.Plan != pa.Plan && pa.Plan is not null && pb.Plan is not null) Add($"Power plan changed from {pb.Plan} to {pa.Plan}");
            if (pb.Mode != pa.Mode && pa.Mode is not null && pb.Mode is not null) Add($"Power mode changed from {pb.Mode} to {pa.Mode}");
            foreach (var a in pa.Values)
            {
                var b = pb.Values.FirstOrDefault(v => v.Name == a.Name);
                if (b is null) continue;
                bool battery = pa.HasBattery;
                if (a.Ac is int na && b.Ac is int wa && na != wa)
                    Add($"{a.Name}{(battery ? " (plugged in)" : "")} changed from {PowerSettings.Say(a, wa)} to {PowerSettings.Say(a, na)}");
                if (a.Dc is int nd && b.Dc is int wd && nd != wd)
                    Add($"{a.Name} (on battery) changed from {PowerSettings.Say(a, wd)} to {PowerSettings.Say(a, nd)}");
            }
            if (pb.Hibernate is bool hb && pa.Hibernate is bool ha && hb != ha) Add($"Hibernation switched {(ha ? "on" : "off")}");
            if (pb.FastStartup is bool fb2 && pa.FastStartup is bool fa2 && fb2 != fa2) Add($"Fast start-up switched {(fa2 ? "on" : "off")}");
            foreach (var d in pa.WakeDevices.Except(pb.WakeDevices)) Add($"Can now wake the PC from sleep: {d}");
            foreach (var d in pb.WakeDevices.Except(pa.WakeDevices)) Add($"Can no longer wake the PC from sleep: {d}");
        }

        return new SnapshotComparison(before.Taken, after.Taken, changes, frameworkChanges);
    }

    private static Dictionary<string, List<T>> Group<T>(IEnumerable<T> items, Func<T, string> key) =>
        items.GroupBy(key, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

    private static string Versions(List<AppItem> apps) => string.Join(", ", apps.Select(a => a.Version ?? "?").Order());

    private static string Ver(string? version) => version is null ? "" : version;

    /// <summary>NVIDIA graphics drivers as people know them ("621.40"); others as Windows stores them.</summary>
    private static string DriverVersion(DriverItem d)
    {
        if (d.Version is null) return "?";
        bool nvidiaGraphics = string.Equals(d.DeviceClass, "Display", StringComparison.OrdinalIgnoreCase)
                              && d.Device.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase);
        return nvidiaGraphics ? NvidiaVersion.FromWindowsVersion(d.Version) ?? d.Version : d.Version;
    }

    private static string Starts(string startType) => startType switch
    {
        "Automatic" => "starts automatically",
        "Automatic (delayed)" => "starts automatically, shortly after Windows",
        "Manual" => "starts only when needed",
        "Disabled" => "is switched off",
        "Boot" or "System" => "starts with Windows itself",
        _ => "has an unknown start setting",
    };
}
