namespace RigDiff.Core;

/// <summary>
/// The quick scan's power lines, in plain words (same for the app and "rigdiff scan"). Says what was measured, by how
/// much; never why.
/// </summary>
public static class ScanPowerText
{
    public static List<string> Lines(ScanPower? p, TimeSpan duration)
    {
        var lines = new List<string>();
        if (p is null) return lines;

        if (p.GpuWattsAverage is double avg)
            lines.Add($"Graphics card power: about {avg:0} W on average, {p.GpuWattsHighest:0} W at most ({p.GpuReadings} reading{(p.GpuReadings == 1 ? "" : "s")}).");
        else
            lines.Add("Graphics card power: not measured. Diff can read it on NVIDIA cards only, for now.");

        if (p.MemoryInUseStart is long m0 && p.MemoryInUseEnd is long m1)
            lines.Add($"Memory in use by the whole PC: {Format.Size(m0)} at the start, {Format.Size(m1)} at the end.");

        if (!p.HasBattery) return lines;
        if (p.PluggedInThroughout == true)
        {
            lines.Add("Battery: plugged in the whole time, so no battery drain was measured. Unplug the charger and scan again to measure it.");
            return lines;
        }
        if (p.BatteryWattsAverage is double w)
            lines.Add($"Battery: emptied at about {w:0.0} W on average.");
        else
            lines.Add("Battery: on battery, but Windows didn't report how fast it emptied.");
        if (p.BatteryPercentStart is int a && p.BatteryPercentEnd is int b && duration.TotalMinutes >= 5)
        {
            string perHour = a > b ? $", about {(a - b) / duration.TotalHours:0}% an hour" : "";
            lines.Add($"Battery charge: {a}% at the start, {b}% at the end{perHour}.");
        }
        return lines;
    }
}
