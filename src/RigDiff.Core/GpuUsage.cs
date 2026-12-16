using System.Diagnostics;
using System.Text.RegularExpressions;

namespace RigDiff.Core;

/// <summary>
/// Graphics card use per process, from the counters Task Manager uses for its GPU columns. Read-only.
///
/// "GPU Engine": for each process and each engine of the graphics card (3D, video decode, copy, ...),
/// the total time that engine spent working for the process ("Running Time", in 100-nanosecond units).
/// Two readings and the difference give how busy the card was for that process.
/// "GPU Process Memory": graphics memory each process uses right now.
/// </summary>
public static partial class GpuUsage
{
    /// <summary>Running time per engine instance at one moment, keyed by the counter's instance name.</summary>
    public sealed record Reading(long Timestamp, Dictionary<string, long> RunningTime);

    /// <summary>Takes a reading, or returns null if this PC has no graphics card counters (e.g. some virtual machines).</summary>
    public static Reading? Take()
    {
        try
        {
            var data = new PerformanceCounterCategory("GPU Engine").ReadCategory();
            var running = new Dictionary<string, long>(StringComparer.Ordinal);
            if (data["Running Time"] is { } counter)
                foreach (InstanceData instance in counter.Values)
                    running[instance.InstanceName] = instance.RawValue;
            return new Reading(Stopwatch.GetTimestamp(), running);
        }
        catch (Exception e) when (e is InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// How busy the graphics card was for each process between two readings, in percent, like Task Manager:
    /// for each process, its busiest engine type (e.g. 3D at 12% beats video decode at 3% → 12%).
    /// </summary>
    public static Dictionary<int, double> PercentByProcess(Reading start, Reading end)
    {
        // Time between the two readings, in the same 100-nanosecond units as "Running Time".
        double elapsedTicks = Math.Max(1, Stopwatch.GetElapsedTime(start.Timestamp, end.Timestamp).Ticks);

        var byProcessAndType = new Dictionary<(int Pid, string Type), double>();
        foreach (var (instance, after) in end.RunningTime)
        {
            if (!start.RunningTime.TryGetValue(instance, out long before) || after < before) continue;
            var m = InstanceRegex().Match(instance);
            if (!m.Success) continue;
            int pid = int.Parse(m.Groups[1].Value);
            string type = m.Groups[2].Value;
            double percent = (after - before) / elapsedTicks * 100;
            byProcessAndType[(pid, type)] = byProcessAndType.GetValueOrDefault((pid, type)) + percent;
        }

        return byProcessAndType
            .GroupBy(kv => kv.Key.Pid)
            .ToDictionary(g => g.Key, g => Math.Min(100, g.Max(kv => kv.Value)));
    }

    /// <summary>
    /// How busy the whole graphics card was, like Task Manager's overall GPU figure: the busiest engine type,
    /// with all processes added together. (Per-app figures can't simply be added: apps may use different engines.)
    /// </summary>
    public static double OverallPercent(Reading start, Reading end)
    {
        double elapsedTicks = Math.Max(1, Stopwatch.GetElapsedTime(start.Timestamp, end.Timestamp).Ticks);
        var byType = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (instance, after) in end.RunningTime)
        {
            if (!start.RunningTime.TryGetValue(instance, out long before) || after < before) continue;
            var m = InstanceRegex().Match(instance);
            if (!m.Success) continue;
            // Engines are numbered per graphics card; the same engine used by several processes adds up.
            string engine = instance[(instance.IndexOf("_luid_", StringComparison.Ordinal))..];
            byType[engine] = byType.GetValueOrDefault(engine) + (after - before) / elapsedTicks * 100;
        }
        return byType.Count == 0 ? 0 : Math.Min(100, byType.Values.Max());
    }

    /// <summary>Graphics memory each process uses now: dedicated (on the graphics card) and shared (borrowed from main memory).</summary>
    public static Dictionary<int, (long Dedicated, long Shared)> MemoryByProcess()
    {
        var result = new Dictionary<int, (long Dedicated, long Shared)>();
        try
        {
            var data = new PerformanceCounterCategory("GPU Process Memory").ReadCategory();
            void Add(string counterName, bool dedicated)
            {
                if (data[counterName] is not { } counter) return;
                foreach (InstanceData instance in counter.Values)
                {
                    var m = PidRegex().Match(instance.InstanceName);
                    if (!m.Success) continue;
                    int pid = int.Parse(m.Groups[1].Value);
                    var have = result.GetValueOrDefault(pid);
                    result[pid] = dedicated ? (have.Dedicated + instance.RawValue, have.Shared) : (have.Dedicated, have.Shared + instance.RawValue);
                }
            }
            Add("Dedicated Usage", dedicated: true);
            Add("Shared Usage", dedicated: false);
        }
        catch (Exception e) when (e is InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
        return result;
    }

    // "pid_1234_luid_0x00000000_0x0000F7F8_phys_0_eng_3_engtype_VideoDecode"
    [GeneratedRegex(@"^pid_(\d+)_.*_engtype_(.+)$")]
    private static partial Regex InstanceRegex();

    [GeneratedRegex(@"^pid_(\d+)_")]
    private static partial Regex PidRegex();
}
