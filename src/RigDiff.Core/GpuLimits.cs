using System.Diagnostics;
using System.Globalization;

namespace RigDiff.Core;

/// <summary>
/// Limits on a graphics card, as its driver reports them. Null = the driver didn't report it.
/// </summary>
/// <param name="PowerLimitW">The power the card is allowed to use now (what the driver enforces).</param>
/// <param name="DefaultPowerLimitW">The default limit set by NVIDIA or the card maker.</param>
/// <param name="MaxPowerLimitW">The most the card itself allows.</param>
/// <param name="PcieGen">Connection generation the card and motherboard can both reach (e.g. 3 = PCIe 3.0).</param>
/// <param name="PcieGenCard">The highest generation the card supports.</param>
public sealed record GpuLimits(
    string Name,
    string? DriverVersion,
    double? PowerLimitW,
    double? DefaultPowerLimitW,
    double? MaxPowerLimitW,
    double? MinPowerLimitW,
    int? MaxGraphicsClockMHz,
    int? MaxMemoryClockMHz,
    int? PcieGen,
    int? PcieGenCard,
    int? PcieWidth)
{
    /// <summary>Share of the most power the card allows that it may use now (e.g. 0.81).</summary>
    public double? PowerShareOfMax => PowerLimitW is double p && MaxPowerLimitW is double m && m > 0 ? p / m : null;

    /// <summary>Share of the default power limit it may use now (below 1 = lowered below the default).</summary>
    public double? PowerShareOfDefault => PowerLimitW is double p && DefaultPowerLimitW is double d && d > 0 ? p / d : null;
}

/// <summary>
/// Reads graphics card limits from NVIDIA's own reporting tool (nvidia-smi.exe, installed with every NVIDIA
/// driver). Read-only, no kernel driver, nothing injected. Part of "Is your hardware held back?": RigDiff
/// says explicitly, with measured numbers, how much of the card's capability the current settings allow,
/// and flags updates that lower it (founder's premise, docs/concept.md).
/// Other graphics card makers: not yet (returns nothing).
/// </summary>
public static class GpuLimitsReader
{
    private static readonly string[] Fields =
    [
        "name", "driver_version", "enforced.power.limit", "power.default_limit", "power.max_limit", "power.min_limit",
        "clocks.max.graphics", "clocks.max.memory", "pcie.link.gen.max", "pcie.link.gen.gpumax",
        "pcie.link.width.max",
    ];

    public static string? ToolPath()
    {
        string[] candidates =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "nvidia-smi.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvidia-smi.exe"),
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>One entry per NVIDIA graphics card; empty if there's none or the tool isn't available.</summary>
    public static IReadOnlyList<GpuLimits> Read()
    {
        string? tool = ToolPath();
        if (tool is null) return [];

        var start = new ProcessStartInfo(tool, $"--query-gpu={string.Join(",", Fields)} --format=csv,noheader,nounits")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        try
        {
            using var p = Process.Start(start);
            if (p is null) return [];
            string output = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(15_000) || p.ExitCode != 0) return [];
            return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(Parse).Where(g => g is not null).Select(g => g!).ToList();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { return []; }
    }

    private static GpuLimits? Parse(string line)
    {
        string[] v = line.Split(',').Select(x => x.Trim()).ToArray();
        if (v.Length < Fields.Length) return null;
        double? D(int i) => double.TryParse(v[i], NumberStyles.Float, CultureInfo.InvariantCulture, out double x) ? x : null;
        int? I(int i) => int.TryParse(v[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x) ? x : null;
        return new GpuLimits(v[0], v[1], D(2), D(3), D(4), D(5), I(6), I(7), I(8), I(9), I(10));
    }
}

/// <summary>Explicit, plain sentences about a graphics card's limits (measured numbers only).</summary>
public static class HeldBack
{
    /// <summary>The headline, e.g. "Your NVIDIA GeForce RTX 2070 SUPER is limited to 81% of the power it can take."</summary>
    public static string? Headline(GpuLimits g) =>
        g.PowerShareOfMax is double share
            ? $"Your {g.Name} is limited to {share * 100:0}% of the power it can take."
            : null;

    /// <summary>The details, one sentence per limit.</summary>
    public static IReadOnlyList<string> Details(GpuLimits g)
    {
        var lines = new List<string>();
        if (g.PowerLimitW is double p && g.MaxPowerLimitW is double max)
        {
            string line = $"Power: set to use at most {p:0} W; the card itself allows up to {max:0} W.";
            if (g.DefaultPowerLimitW is double d)
            {
                if (p < d - 1)
                    line += $" That's below its default of {d:0} W: cut by {(1 - p / d) * 100:0}%.";
                else if (p > d + 1)
                    line += $" That's above its default of {d:0} W (raised, e.g. by an overclocking tool).";
                else
                    line += $" {d:0} W is the default set by NVIDIA or the card maker.";
            }
            lines.Add(line);
        }
        if (g.MaxGraphicsClockMHz is int gc || g.MaxMemoryClockMHz is not null)
            lines.Add($"Highest speeds allowed: graphics {g.MaxGraphicsClockMHz:N0} MHz, memory {g.MaxMemoryClockMHz:N0} MHz.");
        if (g.PcieGen is int gen)
        {
            string width = g.PcieWidth is int w ? $" x{w}" : "";
            lines.Add(g.PcieGenCard is int cardGen && cardGen > gen
                ? $"Connection to the motherboard: PCIe {gen}.0{width}. The card supports PCIe {cardGen}.0, so the motherboard holds it to {gen}.0."
                : $"Connection to the motherboard: PCIe {gen}.0{width}, the card's full speed.");
        }
        return lines;
    }
}
