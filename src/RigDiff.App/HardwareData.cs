using System.Globalization;
using RigDiff.Core;

namespace RigDiff.App;

/// <summary>
/// The Gaming screen's "Your hardware" tab: is the hardware held back, measured now, plus the hardware changes of
/// the last 90 days (graphics driver, BIOS, and limits an update lowered). Read-only. Plain words are made here.
/// Warning colours only when something is below its default or rated value, or an update lowered it:
/// a default setting is not a problem (founder's wording rule, Dec 11 review of the mockup).
/// </summary>
internal static class HardwareData
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private sealed record Row(string Label, string Value, string? Tag, string Level, string? Note, string? Short = null);
    private sealed record Change(DateTime When, string Sentence, string Level);

    public static object Build(Database db)
    {
        var problems = new List<string>();
        GpuLimits? gpu = null;
        FirmwareInfo? fw = null;
        try { gpu = GpuLimitsReader.Read().FirstOrDefault(); }
        catch (Exception e) { problems.Add($"graphics card: {e.Message}"); }
        try { fw = FirmwareReader.Read(); }
        catch (Exception e) { problems.Add($"BIOS: {e.Message}"); }

        var rows = new List<Row>();
        string? headline = null, sub = null, level = "none";
        if (gpu is not null)
        {
            headline = HeldBack.Headline(gpu);
            if (gpu.PowerLimitW is double p && gpu.MaxPowerLimitW is double max)
            {
                string value = $"{p:0} W of the {max:0} W the card allows ({p / max * 100:0}%)";
                if (gpu.DefaultPowerLimitW is double d && p < d - 1)
                {
                    sub = $"That's below its default of {d:0} W: cut by {(1 - p / d) * 100:0}%.";
                    level = "watch";
                    rows.Add(new Row("Graphics card power", value, "Below default", "watch", $"Default: {d:0} W."));
                }
                else if (gpu.DefaultPowerLimitW is double d2 && p > d2 + 1)
                {
                    sub = $"That's above its default of {d2:0} W, raised for example by an overclocking tool.";
                    level = "ok";
                    rows.Add(new Row("Graphics card power", value, "Raised", "ok", $"Default: {d2:0} W."));
                }
                else
                {
                    sub = "That's its default, set by NVIDIA or the card maker.";
                    level = "ok";
                    rows.Add(new Row("Graphics card power", value, "Default", "none", null));
                }
            }
            if (gpu.MaxGraphicsClockMHz is not null || gpu.MaxMemoryClockMHz is not null)
                rows.Add(new Row("Graphics card speed",
                    $"Up to {gpu.MaxGraphicsClockMHz:N0} MHz graphics, {gpu.MaxMemoryClockMHz:N0} MHz memory", null, "none", null, gpu.MaxGraphicsClockMHz is int mhz ? $"Up to {mhz:N0} MHz" : null));
            if (gpu.PcieGen is int gen)
            {
                string width = gpu.PcieWidth is int w ? $" x{w}" : "";
                bool held = gpu.PcieGenCard is int cardGen && cardGen > gen;
                rows.Add(new Row("Connection to the motherboard", $"PCIe {gen}.0{width}",
                    held ? "Held back" : "Full speed", held ? "watch" : "none",
                    held ? $"The card supports PCIe {gpu.PcieGenCard}.0; the motherboard holds it to {gen}.0." : null));
            }
            if (gpu.DriverVersion is { Length: > 0 } dv)
                rows.Add(new Row("Graphics driver", dv, null, "none", null));
        }
        if (fw is not null)
        {
            if (fw.MemoryMTs is int m)
            {
                if (fw.MemoryRatedMTs is int r && m < r)
                    rows.Add(new Row("Memory speed", $"{m:N0} MT/s of the {r:N0} MT/s it's rated for", "Below rated", "watch",
                        "A BIOS update often switches the memory profile (XMP/EXPO) off."));
                else
                    rows.Add(new Row("Memory speed", fw.MemoryRatedMTs is null ? $"{m:N0} MT/s" : $"{m:N0} MT/s, its rated speed",
                        null, "none", null));
            }
            if (fw.BiosVersion is not null)
                rows.Add(new Row("BIOS", $"{fw.Board ?? "Motherboard"} {fw.BiosVersion}" + (fw.BiosDate is null ? "" : $" (dated {fw.BiosDate})"),
                    null, "none", null, fw.BiosVersion));
            if (fw.SecureBootOn is bool sb)
                rows.Add(new Row("Secure Boot", sb ? "On" : "Off", null, sb ? "none" : "watch",
                    sb ? null : "Some games' anti-cheat, e.g. Riot Vanguard, need it."));
            if (fw.VirtualizationOn is bool vt)
                rows.Add(new Row("Processor virtualization", vt ? "On" : "Off", null, "none",
                    "Matters for WSL, Hyper-V and emulators; not for games.", vt ? "On" : "Off, fine for games"));
        }

        double? limit = gpu?.PowerLimitW, most = gpu?.MaxPowerLimitW, normal = gpu?.DefaultPowerLimitW;
        var lowest = rows.FirstOrDefault(r => r.Level == "watch");
        string title = lowest?.Label switch
        {
            "Graphics card power" => "Your graphics card is held below its default power",
            "Connection to the motherboard" => "Your graphics card's connection is held back",
            "Memory speed" => "Your memory runs below its rated speed",
            "Secure Boot" => "Secure Boot is off",
            _ when limit is null => "Your hardware",
            _ when normal is double n && limit > n + 1 => "Your graphics card runs above its default power",
            _ when normal is null => "Your graphics card's power limit",
            _ => "Your graphics card runs at its default power",
        };
        return new
        {
            title,
            power = limit is double pw && most is > 0 ? new { now = pw, most = most.Value, normal } : null,
            card = gpu?.Name,
            headline = headline ?? (gpu is null
                ? "Diff couldn't read your graphics card's limits."
                : $"Your {gpu.Name}"),
            sub = sub ?? (gpu is null
                ? "Only NVIDIA graphics cards are supported so far (their driver's own reporting tool, nvidia-smi)."
                : "Its driver didn't report a power limit."),
            level,
            rows,
            changes = Changes(db, gpu, problems).Select(c => new
            {
                date = c.When.ToString("d MMM yyyy", Inv),
                sentence = c.Sentence,
                level = c.Level,
            }).ToList(),
            note = "Measured now, as your graphics card's driver and Windows report them. Every snapshot records them, " +
                   "so Diff can say if an update lowers any of them.",
            problems,
        };
    }

    /// <summary>Graphics driver and BIOS updates, plus limits an update lowered or raised: newest first, last 90 days.</summary>
    private static List<Change> Changes(Database db, GpuLimits? gpu, List<string> problems)
    {
        DateTime since = DateTime.Now.Date.AddDays(-90);
        var list = new List<Change>();
        try
        {
            foreach (var c in DriverHistory.GetDriverChanges(since))
            {
                bool graphics = gpu is not null
                    ? c.DeviceName.Equals(gpu.Name, StringComparison.OrdinalIgnoreCase)
                    : c.DeviceName.Contains("GeForce", StringComparison.OrdinalIgnoreCase);
                if (!graphics) continue;
                string to = c.FriendlyVersion ?? c.Version;
                string? from = c.PreviousFriendlyVersion ?? c.PreviousVersion;
                string sentence = !c.Succeeded ? $"Graphics driver {to} failed to install"
                    : from is null ? $"Graphics driver {to} installed"
                    : from == to ? $"Graphics driver {to} reinstalled (same version)"
                    : $"Graphics driver updated from {from} to {to}";
                list.Add(new Change(c.When, sentence, c.Succeeded ? "none" : "watch"));
            }
        }
        catch (Exception e) { problems.Add($"driver install log: {e.Message}"); }

        try
        {
            foreach (var u in FirmwareReader.History(since))
                list.Add(new Change(u.When, $"BIOS updated from {u.FromVersion} to {u.ToVersion}", "none"));
        }
        catch (Exception e) { problems.Add($"BIOS history: {e.Message}"); }

        // Limits and BIOS settings an update changed (recorded by the service after each batch of updates).
        // "BIOS updated" findings are skipped: the BIOS history above already lists them.
        foreach (var f in db.FindingsBetween(since, DateTime.Now))
        {
            if (f.Area is not ("Hardware limits" or "BIOS")) continue;
            if (f.Sentence.StartsWith("BIOS updated", StringComparison.OrdinalIgnoreCase)) continue;
            list.Add(new Change(f.At, f.Sentence, f.Level == "Info" ? "none" : "watch"));
        }
        return list.OrderByDescending(c => c.When).ToList();
    }
}
