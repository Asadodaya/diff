using System.ServiceProcess;

namespace RigDiff.Service;

/// <summary>
/// RigDiff as a Windows service. Windows starts it as "rigdiff.exe service-run" under its own background
/// account (Local System), so it can read Windows' history and drive health without asking each time.
/// </summary>
public sealed class RigDiffService : ServiceBase
{
    private CancellationTokenSource? _stop;
    private Thread? _worker;

    public RigDiffService()
    {
        ServiceName = ServicePaths.ServiceName;
        CanStop = true;
        CanShutdown = true;
        CanPauseAndContinue = false;
    }

    protected override void OnStart(string[] args)
    {
        _stop = new CancellationTokenSource();
        _worker = new Thread(() => new ServiceLoop(ServiceLog.Write).Run(_stop.Token))
        {
            IsBackground = true,
            Name = "RigDiff service loop",
            Priority = ThreadPriority.BelowNormal, // never compete with what the user is doing
        };
        _worker.Start();
    }

    protected override void OnStop() => StopWorker();
    protected override void OnShutdown() => StopWorker();

    private void StopWorker()
    {
        _stop?.Cancel();
        _worker?.Join(TimeSpan.FromSeconds(15));
    }

    /// <summary>Called by rigdiff.exe when Windows starts it as a service.</summary>
    public static void RunAsService() => Run(new RigDiffService());
}
