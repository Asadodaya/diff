using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;

namespace RigDiff.Core;

/// <summary>A game session's frame results (Diff's gaming score). Whole session, menus included.</summary>
/// <param name="AverageFps">Frames per second on average.</param>
/// <param name="Low1Fps">"1% low": the frame rate of the slowest 1% of frames.</param>
/// <param name="Low01Fps">"0.1% low": the slowest 0.1%.</param>
/// <param name="Stutters">Frames that took more than 2.5 times as long as a typical frame.</param>
public sealed record FrameStats(long Frames, double Seconds, double AverageFps, double Low1Fps, double Low01Fps,
    double TypicalFrameMs, long Stutters)
{
    public double StuttersPerMinute => Seconds > 0 ? Stutters / (Seconds / 60) : 0;

    /// <summary>Second by second (founder, Dec 22, 2026: "frame by frame"): frames, slow frames and the slowest frame, from the first frame on.</summary>
    public IReadOnlyList<FrameSecond> Timeline { get; init; } = [];
}

/// <summary>One second of a game session: how many frames, how many were slow (over 2.5 times the typical frame time
/// so far in the session), and how long the slowest took. The idea of a timeline of slow frames came from Stuttometer;
/// none of its code is used.</summary>
public readonly record struct FrameSecond(int Frames, int Slow, double WorstMs);

/// <summary>
/// The gaming score (founder, Dec 11, 2026; part of Diff): counts a game's frames from outside the game, with Windows' own event tracing
/// (the "present" events Windows' graphics system logs for every frame; the same ones PresentMon reads).
/// Nothing touches the game: no injection, no overlay, nothing read from its memory. Everything stays in memory
/// (a fixed-size table of frame times, ~40 KB per picture the game draws to) and nothing is written until the game closes. Needs administrator
/// rights (the service has them).
/// </summary>
public sealed class FrameMeter : IDisposable
{
    public const string SessionName = "RigDiff-Frames";
    private static readonly Guid Dxgi = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9"); // Microsoft-Windows-DXGI (DirectX 10-12)
    private static readonly Guid D3D9 = new("783ACA0A-790E-4D7F-8451-AA850511C6B9"); // Microsoft-Windows-D3D9 (older games)
    private const int DxgiPresentStart = 42, D3D9PresentStart = 1;

    private const double BucketMs = 0.05;   // frame times in steps of 0.05 ms
    private const int Buckets = 10000;      // up to 500 ms; longer frames go in the last one
    private readonly int _processId;
    private readonly TraceEventSession? _session;
    private readonly Task? _reading;

    /// <summary>One picture the game draws to (a "swap chain"); the main one is the one with the most frames.</summary>
    private sealed class Chain
    {
        public readonly int[] Histogram = new int[Buckets];
        public double First = -1, Last = -1, Total;
        public long Frames;
        // The timeline: one entry per second (about 12 bytes a second, ~45 KB an hour), kept in memory until the game closes.
        public readonly List<int> SecFrames = [], SecSlow = [];
        public readonly List<float> SecWorst = [];
        public int Second = -1;
        public double SlowOver; // 2.5 x the typical frame time so far; worked out once a second
    }
    private const int MostSeconds = 12 * 3600; // a 12-hour session at most; after that, only the totals
    private readonly Dictionary<ulong, Chain> _chains = [];

    /// <summary>Starts counting the frames of one process (the game).</summary>
    public FrameMeter(int processId)
    {
        _processId = processId;
        _session = new TraceEventSession(SessionName) { StopOnDispose = true, BufferSizeMB = 4 };
        _session.EnableProvider(Dxgi, TraceEventLevel.Informational, ulong.MaxValue);
        _session.EnableProvider(D3D9, TraceEventLevel.Informational, ulong.MaxValue);
        // Windows' own description of these events (installed with Windows) names their fields, e.g. which picture.
        var parser = new Microsoft.Diagnostics.Tracing.Parsers.RegisteredTraceEventParser(_session.Source);
        parser.All += OnEvent;
        _reading = Task.Run(() => _session.Source.Process());
    }

    /// <summary>For tests: a meter that reads no events; frames are given to it with <see cref="Record"/>.</summary>
    public static FrameMeter ForTests() => new();
    private FrameMeter() { }

    private void OnEvent(TraceEvent e)
    {
        if (e.ProcessID != _processId) return;
        int id = (int)e.ID;
        bool dxgi = e.ProviderGuid == Dxgi && id == DxgiPresentStart, d3d9 = e.ProviderGuid == D3D9 && id == D3D9PresentStart;
        if (!dxgi && !d3d9) return;
        ulong key = 0;
        try { key = Convert.ToUInt64(e.PayloadByName(dxgi ? "pIDXGISwapChain" : "pSwapchain") ?? 0UL); }
        catch (Exception x) when (x is InvalidCastException or FormatException or OverflowException) { }
        Record(key, e.TimeStampRelativeMSec);
    }

    /// <summary>One frame shown to the picture <paramref name="picture"/> at <paramref name="now"/> milliseconds.</summary>
    public void Record(ulong picture, double now)
    {
        if (!_chains.TryGetValue(picture, out var c)) _chains[picture] = c = new Chain();
        if (c.Last >= 0)
        {
            double ms = now - c.Last;
            if (ms > 0)
            {
                c.Histogram[Math.Min(Buckets - 1, (int)(ms / BucketMs))]++;
                c.Total += ms;
                c.Frames++;
                int second = (int)((now - c.First) / 1000);
                if (second < MostSeconds)
                {
                    if (second != c.Second)
                    {
                        c.Second = second;
                        if (c.Frames >= 60) c.SlowOver = 2.5 * Median(c);
                        while (c.SecFrames.Count <= second) { c.SecFrames.Add(0); c.SecSlow.Add(0); c.SecWorst.Add(0); }
                    }
                    c.SecFrames[second]++;
                    if (c.SlowOver > 0 && ms > c.SlowOver) c.SecSlow[second]++;
                    if (ms > c.SecWorst[second]) c.SecWorst[second] = (float)ms;
                }
            }
        }
        else c.First = now;
        c.Last = now;
    }

    private static double Median(Chain c)
    {
        long target = (c.Frames + 1) / 2, seen = 0;
        for (int i = 0; i < Buckets; i++)
            if ((seen += c.Histogram[i]) >= target) return (i + 0.5) * BucketMs;
        return Buckets * BucketMs;
    }

    /// <summary>How many separate pictures the process drew to (for checks).</summary>
    public int Pictures => _chains.Count;

    /// <summary>Stops counting and works out the results for the main picture (null if too few frames to say anything).</summary>
    public FrameStats? Finish()
    {
        _session?.Stop();
        _reading?.Wait(TimeSpan.FromSeconds(5));
        var c = _chains.Values.OrderByDescending(x => x.Frames).FirstOrDefault();
        if (c is null || c.Frames < 600 || c.Total <= 0) return null; // fewer than ~10 s of frames: nothing reliable to say
        double Percentile(double p)
        {
            long target = (long)Math.Ceiling(c.Frames * p), seen = 0;
            for (int i = 0; i < Buckets; i++)
                if ((seen += c.Histogram[i]) >= target) return (i + 0.5) * BucketMs;
            return Buckets * BucketMs;
        }
        double typical = Percentile(0.5);
        long stutters = 0;
        for (int i = (int)(typical * 2.5 / BucketMs) + 1; i < Buckets; i++) stutters += c.Histogram[i];
        return new FrameStats(c.Frames, (c.Last - c.First) / 1000, c.Frames / (c.Total / 1000),
            1000 / Percentile(0.99), 1000 / Percentile(0.999), typical, stutters)
        {
            Timeline = c.SecFrames.Select((n, i) => new FrameSecond(n, c.SecSlow[i], c.SecWorst[i])).ToList(),
        };
    }

    public void Dispose() => _session?.Dispose();
}
