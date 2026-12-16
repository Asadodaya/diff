using System.Diagnostics;
using System.ServiceProcess;

namespace RigDiff.Service;

/// <summary>
/// Installs, removes and describes the RigDiff service. Needs administrator rights (except status).
/// Install copies RigDiff to C:\Program Files\RigDiff and runs the service from there, so rebuilding RigDiff
/// elsewhere never clashes with the running service; installing again updates it.
/// Changes the system only when the user runs these commands.
/// </summary>
public static class ServiceSetup
{
    public static string InstallFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "RigDiff");

    public static bool IsInstalled() =>
        ServiceController.GetServices().Any(s => s.ServiceName.Equals(ServicePaths.ServiceName, StringComparison.OrdinalIgnoreCase));

    /// <summary>Installs (or updates) and starts the service. Returns what happened, step by step.</summary>
    public static IEnumerable<string> Install()
    {
        bool existed = IsInstalled();
        if (existed)
        {
            yield return "Stopping the running RigDiff service to update it...";
            StopIfRunning();
        }

        string source = AppContext.BaseDirectory;
        // Diff's installer has already put the files in place and runs this from there: nothing to copy.
        if (!SameFolder(source, InstallFolder))
        {
            yield return $"Copying RigDiff to {InstallFolder}...";
            CopyFolder(source, InstallFolder);
        }

        string exe = Path.Combine(InstallFolder, "rigdiff.exe");
        if (!existed)
        {
            // Starts automatically, shortly after Windows (so it never slows down start-up), as Windows' own background account.
            Sc("create", ServicePaths.ServiceName, "binPath=", $"\"{exe}\" service-run", "start=", "delayed-auto",
               "obj=", "LocalSystem", "DisplayName=", "RigDiff");
            Sc("description", ServicePaths.ServiceName,
               "Shows what every update changed on this PC. Read-only; pauses while games run. Data stays on this PC.");
            // If it ever stops unexpectedly, Windows restarts it after a minute (twice), then leaves it.
            Sc("failure", ServicePaths.ServiceName, "reset=", "86400", "actions=", "restart/60000/restart/60000//");
            yield return "Created the RigDiff service (starts automatically, shortly after Windows).";
        }

        using var service = new ServiceController(ServicePaths.ServiceName);
        service.Start();
        service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
        yield return existed ? "Updated and restarted the RigDiff service." : "Started the RigDiff service.";
    }

    /// <summary>Stops and removes the service and its program folder. Its data (C:\ProgramData\RigDiff) is kept.</summary>
    public static IEnumerable<string> Uninstall()
    {
        if (!IsInstalled())
        {
            yield return "The RigDiff service isn't installed.";
            yield break;
        }
        yield return "Stopping the RigDiff service...";
        StopIfRunning();
        Sc("delete", ServicePaths.ServiceName);
        yield return "Removed the RigDiff service.";
        yield return TryDeleteProgramFolder()
            ? $"Removed {InstallFolder}."
            : $"Could not remove {InstallFolder} yet (a file is still in use); it can be deleted after a restart.";
        yield return $"RigDiff's data in {ServicePaths.DataFolder} was kept.";
    }

    private static bool SameFolder(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    /// <summary>For Diff's uninstaller: stops and removes the service only (the uninstaller removes the files).</summary>
    public static void RemoveServiceOnly()
    {
        if (!IsInstalled()) return;
        StopIfRunning();
        Sc("delete", ServicePaths.ServiceName);
    }

    private static bool TryDeleteProgramFolder()
    {
        try
        {
            if (Directory.Exists(InstallFolder)) Directory.Delete(InstallFolder, recursive: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    public static string? ProgramFolderLeftBehind() => Directory.Exists(InstallFolder) ? InstallFolder : null;

    public static ServiceControllerStatus? Status()
    {
        if (!IsInstalled()) return null;
        using var service = new ServiceController(ServicePaths.ServiceName);
        return service.Status;
    }

    private static void StopIfRunning()
    {
        using var service = new ServiceController(ServicePaths.ServiceName);
        if (service.Status is ServiceControllerStatus.Stopped) return;
        service.Stop();
        service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
    }

    private static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (string file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    /// <summary>Runs Windows' service tool (sc.exe) with exact arguments; throws with its message if it fails.</summary>
    private static void Sc(params string[] args)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "sc.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string a in args) start.ArgumentList.Add(a);
        using var p = Process.Start(start)!;
        string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0)
            throw new InvalidOperationException($"Windows' service tool said: {output.Trim()}");
    }
}
