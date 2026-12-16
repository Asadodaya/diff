using System.Diagnostics.Eventing.Reader;

namespace RigDiff.Core;

/// <summary>
/// Gets told by Windows when something is installed, instead of checking over and over: Windows Update,
/// driver installs, Store app installs and Windows Installer (MSI) apps. RigDiff then reads the details a
/// few minutes later, once the installers have finished. Read-only; costs nothing while nothing happens.
/// </summary>
public sealed class UpdateWatcher : IDisposable
{
    private readonly List<EventLogWatcher> _watchers = [];
    private long _lastActivityTicks;

    /// <summary>When Windows last reported an install; null if not since RigDiff started.</summary>
    public DateTime? LastActivity
    {
        get
        {
            long t = Interlocked.Read(ref _lastActivityTicks);
            return t == 0 ? null : new DateTime(t);
        }
    }

    /// <summary>Problems starting a watcher (e.g. a log that doesn't exist on this Windows version).</summary>
    public List<string> Problems { get; } = [];

    public UpdateWatcher()
    {
        Watch("System", "*[System[Provider[@Name='Microsoft-Windows-WindowsUpdateClient'] and (EventID=19 or EventID=20)]]", "Windows Update");
        Watch("System", "*[System[Provider[@Name='Microsoft-Windows-UserPnp'] and (EventID=20001 or EventID=20003)]]", "driver installs");
        Watch("Microsoft-Windows-AppXDeploymentServer/Operational", "*[System[(EventID=400 or EventID=401)]]", "Store app installs");
        Watch("Application", "*[System[Provider[@Name='MsiInstaller'] and (EventID=1033 or EventID=1034 or EventID=11707 or EventID=11724)]]", "app installs (MSI)");
    }

    private void Watch(string log, string query, string what)
    {
        try
        {
            var watcher = new EventLogWatcher(new EventLogQuery(log, PathType.LogName, query));
            watcher.EventRecordWritten += (_, e) =>
            {
                e.EventRecord?.Dispose();
                Interlocked.Exchange(ref _lastActivityTicks, DateTime.Now.Ticks);
            };
            watcher.Enabled = true;
            _watchers.Add(watcher);
        }
        catch (Exception e) when (e is EventLogException or UnauthorizedAccessException or InvalidOperationException)
        {
            Problems.Add($"{what}: {e.Message}");
        }
    }

    public void Dispose()
    {
        foreach (var w in _watchers)
        {
            try { w.Enabled = false; } catch (InvalidOperationException) { }
            w.Dispose();
        }
    }
}
