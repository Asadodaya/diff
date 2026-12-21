using System.Diagnostics;

namespace RigDiff.Core;

/// <summary>A game (or other full-screen app) that's running.</summary>
/// <param name="Reason">In plain words, e.g. "is using 96% of the graphics card" or "is running full screen".</param>
public sealed record RunningGame(int ProcessId, string Name, string Reason);

/// <summary>
/// Founder's rule: RigDiff does nothing while a game runs. This finds out, cheaply, whether one is running.
///
/// Three signs (draft thresholds, Dec 2 and Dec 10, 2026):
/// 1. Windows says a full-screen game or app is in front (the same signal Windows uses to hold notifications).
///    Not visible to the background service (it runs apart from the person's desktop).
/// 2. A game Windows itself has recognised on this PC (its Game Bar / Game Mode list) is running. Added Dec 10:
///    Valorant capped at 357 FPS uses only ~20% of the graphics card, so sign 3 missed it and the service kept
///    working during matches.
/// 3. One app (not part of Windows) uses 50% or more of the graphics card.
/// Reads only; never touches the game.
/// </summary>
public static class GameDetector
{
    /// <summary>An app using at least this share of the graphics card counts as a game.</summary>
    public const double GameGpuPercent = 50;

    // Parts of Windows that can use the graphics card a lot without being a game.
    private static readonly HashSet<string> NotGames = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "dwm.exe", "csrss.exe", "audiodg.exe", "explorer.exe", "rigdiff.exe",
    };

    /// <summary>Quick check (no graphics card reading): is a full-screen game or app in front?</summary>
    public static RunningGame? FullScreenApp()
    {
        if (NativeMethods.SHQueryUserNotificationState(out int state) != 0) return null;
        if (state is not (2 or 3)) return null; // 2 = full-screen app, 3 = full-screen Direct3D game

        NativeMethods.GetWindowThreadProcessId(NativeMethods.GetForegroundWindow(), out int pid);
        if (pid == 0) return null;
        string name = NameOf(pid);
        if (NotGames.Contains(name)) return null;
        if (state == 3) return new RunningGame(pid, name, "is running full screen (a game)");

        // State 2 is any full-screen window: a game in borderless mode, but also a maximised full-screen app,
        // a browser video or this very chat window (found Dec 7: a scan waited for "claude.exe" to close).
        // Count it as a game only if it's really using the graphics card.
        double gpu = GpuShareOf(pid);
        return gpu >= FullScreenGameGpuPercent
            ? new RunningGame(pid, name, $"is running full screen and using {gpu:0}% of the graphics card")
            : null;
    }

    /// <summary>A full-screen app using at least this share of the graphics card counts as a game.</summary>
    public const double FullScreenGameGpuPercent = 10;

    /// <summary>One process's share of the graphics card over about a third of a second (0 if unknown).</summary>
    private static double GpuShareOf(int pid)
    {
        var first = GpuUsage.Take();
        if (first is null) return 0;
        Thread.Sleep(300);
        var second = GpuUsage.Take();
        return second is null ? 0 : GpuUsage.PercentByProcess(first, second).GetValueOrDefault(pid);
    }

    /// <summary>
    /// Full check: the quick check, then two graphics card readings one second apart.
    /// Takes about a second; a few milliseconds of processor time.
    /// </summary>
    public static RunningGame? Detect()
    {
        if (FullScreenApp() is { } fullScreen) return fullScreen;
        if (RecognizedGameRunning() is { } recognized) return recognized;

        var first = GpuUsage.Take();
        if (first is null) return null; // this PC doesn't report graphics card use
        Thread.Sleep(1000);
        var second = GpuUsage.Take();
        if (second is null) return null;

        var running = ProcessSnapshot.Take(); // names from Windows' list: no process is opened
        var busiest = GpuUsage.PercentByProcess(first, second)
            .Select(kv => (Pid: kv.Key, Percent: kv.Value, Name: running.GetValueOrDefault(kv.Key)?.Name ?? $"process {kv.Key}"))
            .Where(p => !NotGames.Contains(p.Name))
            .OrderByDescending(p => p.Percent)
            .FirstOrDefault();
        return busiest.Percent >= GameGpuPercent
            ? new RunningGame(busiest.Pid, busiest.Name, $"is using {busiest.Percent:0}% of the graphics card")
            : null;
    }

    // Windows' list of recognised games, read at most every 15 minutes (a registry read; a few milliseconds).
    private static IReadOnlySet<string> _recognized = new HashSet<string>();
    private static DateTime _recognizedRead = DateTime.MinValue;
    private static UserContext? _recognizedFor;

    /// <summary>
    /// Program names of the games Windows itself has recognised on this PC (HKCU\System\GameConfigStore, the
    /// list behind Game Bar and Game Mode). Program names only; the folders they're in are not kept.
    /// </summary>
    public static IReadOnlySet<string> RecognizedGames()
    {
        var user = UserContext.Current;
        if (DateTime.Now - _recognizedRead < TimeSpan.FromMinutes(15) && ReferenceEquals(user, _recognizedFor)) return _recognized;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var children = user.User.OpenSubKey(@"System\GameConfigStore\Children");
            foreach (string child in children?.GetSubKeyNames() ?? [])
            {
                using var key = children!.OpenSubKey(child);
                if (key?.GetValue("MatchedExeFullPath") is string path && Path.GetFileName(path) is { Length: > 0 } exe)
                    names.Add(exe);
            }
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException or ArgumentException) { }
        names.ExceptWith(NotGames);
        _recognized = names;
        _recognizedRead = DateTime.Now;
        _recognizedFor = user;
        return names;
    }

    /// <summary>A game Windows has recognised is running (whatever its graphics card use). Cheap: one process list.</summary>
    public static RunningGame? RecognizedGameRunning()
    {
        var games = RecognizedGames();
        if (games.Count == 0) return null;
        foreach (var p in ProcessSnapshot.Take().Values)
            if (games.Contains(p.Name))
                return new RunningGame(p.ProcessId, p.Name, "is running (Windows recognises it as a game)");
        return null;
    }

    /// <summary>
    /// Waits until the game's process ends: one look at Windows' list of running programs every 10 seconds, nothing else.
    /// The game is never opened, not even to wait for it. (Until Dec 22, 2026 this used .NET's own wait, which holds the
    /// process open with nearly full access rights the whole time: exactly what anti-cheat watches for.)
    /// Returns false if cancelled.
    /// </summary>
    public static bool WaitUntilClosed(RunningGame game, CancellationToken cancel)
    {
        long? started = ProcessSnapshot.Started(game.ProcessId, game.Name);
        while (started is not null)
        {
            if (cancel.WaitHandle.WaitOne(LookEvery)) return false;
            if (ProcessSnapshot.Started(game.ProcessId, game.Name) != started) break;
        }
        return true;
    }

    private static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(10);

    private static string NameOf(int pid) => ProcessSnapshot.Take().GetValueOrDefault(pid)?.Name ?? $"process {pid}";
}
