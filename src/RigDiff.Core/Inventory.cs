using Microsoft.Win32;

namespace RigDiff.Core;

/// <summary>
/// Takes a <see cref="Snapshot"/> of the PC: apps, drivers, services, scheduled tasks, start-up items
/// and drive space. Read-only; each part is read on its own, and a part that can't be read is noted
/// in <see cref="Snapshot.Problems"/> instead of stopping the rest.
/// </summary>
public static class Inventory
{
    public static Snapshot Take()
    {
        var problems = new List<string>();
        T Read<T>(string what, Func<T> read, T fallback)
        {
            try { return read(); }
            catch (Exception e) { problems.Add($"{what}: {e.Message}"); return fallback; }
        }

        var windows = SystemInfo.GetWindows();
        return new Snapshot(
            Snapshot.CurrentFormat,
            DateTime.Now,
            windows.Build,
            Read("apps", Apps, []),
            Read("drivers", Drivers, []),
            Read("services", Services, []),
            Read("scheduled tasks", Tasks, []),
            Read("start-up items", Startup, []),
            Read("drive space", Drives, []),
            problems,
            TakenAsAdmin: IsAdmin(),
            GpuLimits: Read("graphics card limits", GpuLimitsReader.Read, []),
            Firmware: Read<FirmwareInfo?>("BIOS and its settings", FirmwareReader.Read, null),
            Power: Read<PowerInfo?>("power settings", PowerSettings.Read, null));
    }

    private static bool IsAdmin() =>
        // As administrator Windows shows more (e.g. ~70 more scheduled tasks); remembered so comparisons stay fair.
            new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent())
                .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);

    // --- Apps ------------------------------------------------------------------

    // Inside the person's "Classes" registry (see UserContext).
    private const string StorePackagesKey =
        @"Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";

    private static List<AppItem> Apps()
    {
        var apps = DesktopAppHistory.VisibleInstalledApps()
            .Select(a => new AppItem(Privacy.Scrub(a.Name), a.Version, a.Publisher, "Desktop"))
            .ToList();

        // Store apps installed for this user. Keep the newest version of each app (old ones linger briefly).
        using var packages = UserContext.Current.Classes?.OpenSubKey(StorePackagesKey);
        var newest = new Dictionary<string, (Version Version, string FullName)>(StringComparer.OrdinalIgnoreCase);
        foreach (string fullName in packages?.GetSubKeyNames() ?? [])
        {
            string[] parts = fullName.Split('_');
            if (parts.Length != 5 || parts[3].Length > 0) continue; // bundles and language/size packs
            if (!Version.TryParse(parts[1], out var v)) continue;
            string key = parts[0] + "_" + parts[2];
            if (!newest.TryGetValue(key, out var have) || v > have.Version) newest[key] = (v, fullName);
        }
        foreach (var (_, (version, fullName)) in newest)
        {
            apps.Add(new AppItem(
                StoreAppHistory.DisplayNameForFullName(fullName),
                version.ToString(),
                null,
                "Store",
                StoreAppHistory.IsFrameworkPackage(fullName),
                fullName.Split('_')[0]));
        }
        return apps.OrderBy(a => a.Kind).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    // --- Drivers ---------------------------------------------------------------

    private const string DeviceClassesKey = @"SYSTEM\CurrentControlSet\Control\Class";

    private static List<DriverItem> Drivers()
    {
        var drivers = new List<DriverItem>();
        using var classes = Registry.LocalMachine.OpenSubKey(DeviceClassesKey);
        foreach (string classId in classes?.GetSubKeyNames() ?? [])
        {
            try
            {
                using var cls = classes!.OpenSubKey(classId);
                string? className = cls?.GetValue("Class") as string;
                foreach (string sub in cls?.GetSubKeyNames() ?? [])
                {
                    if (!int.TryParse(sub, out _)) continue; // device entries are "0000", "0001", ...
                    try
                    {
                        using var dev = cls!.OpenSubKey(sub);
                        if (dev?.GetValue("DriverDesc") is not string name) continue;
                        drivers.Add(new DriverItem(Privacy.Scrub(name), className,
                            dev.GetValue("ProviderName") as string,
                            dev.GetValue("DriverVersion") as string,
                            dev.GetValue("DriverDate") as string));
                    }
                    catch (System.Security.SecurityException) { } // some device entries are protected
                }
            }
            catch (System.Security.SecurityException) { }
        }
        return drivers.OrderBy(d => d.DeviceClass).ThenBy(d => d.Device, StringComparer.OrdinalIgnoreCase).ToList();
    }

    // --- Services --------------------------------------------------------------

    private static List<ServiceItem> Services()
    {
        var services = new List<ServiceItem>();
        using var root = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
        foreach (string name in root?.GetSubKeyNames() ?? [])
        {
            try
            {
                using var svc = root!.OpenSubKey(name);
                if (svc?.GetValue("Type") is not int type) continue;
                if ((type & 0x30) == 0) continue;   // kernel drivers (covered under drivers)
                if ((type & 0x80) != 0) continue;   // per-sign-in copies of a service (new random name each sign-in)

                string start = (svc.GetValue("Start") as int?) switch
                {
                    0 => "Boot",
                    1 => "System",
                    2 => svc.GetValue("DelayedAutostart") is int d && d == 1 ? "Automatic (delayed)" : "Automatic",
                    3 => "Manual",
                    4 => "Disabled",
                    _ => "Unknown",
                };
                services.Add(new ServiceItem(name, ReadableText(svc.GetValue("DisplayName") as string), start,
                    Privacy.ProgramName(svc.GetValue("ImagePath") as string)));
            }
            catch (System.Security.SecurityException) { }
        }
        return services.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Some names are references like "@%SystemRoot%\system32\x.dll,-100"; turn those into the text.</summary>
    private static string? ReadableText(string? raw)
    {
        if (raw is null || !raw.StartsWith('@')) return raw is null ? null : Privacy.Scrub(raw);
        var text = new System.Text.StringBuilder(512);
        return NativeMethods.SHLoadIndirectString(raw, text, text.Capacity, IntPtr.Zero) == 0 ? Privacy.Scrub(text.ToString()) : null;
    }

    // --- Scheduled tasks -------------------------------------------------------

    private static List<TaskItem> Tasks()
    {
        var tasks = new List<TaskItem>();
        Type? schedulerType = Type.GetTypeFromProgID("Schedule.Service");
        if (schedulerType is null) return tasks;
        dynamic scheduler = Activator.CreateInstance(schedulerType)!;
        scheduler.Connect();
        AddTasks((object)scheduler.GetFolder(@"\"), tasks);
        return tasks.OrderBy(t => t.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void AddTasks(object folderObject, List<TaskItem> tasks)
    {
        dynamic folder = folderObject;
        try
        {
            dynamic list = folder.GetTasks(1); // 1 = include hidden tasks
            int count = list.Count;
            for (int i = 1; i <= count; i++) // this list counts from 1
            {
                try
                {
                    dynamic task = list.Item(i);
                    string path = task.Path;
                    bool enabled = task.Enabled;
                    string? program = null;
                    try
                    {
                        dynamic actions = task.Definition.Actions;
                        int n = actions.Count;
                        for (int a = 1; a <= n && program is null; a++)
                        {
                            dynamic action = actions.Item(a);
                            if ((int)action.Type == 0) program = Privacy.ProgramName((string)action.Path); // 0 = run a program
                        }
                    }
                    catch (System.Runtime.InteropServices.COMException) { }
                    tasks.Add(new TaskItem(Privacy.Scrub(path), enabled, program));
                }
                catch (System.Runtime.InteropServices.COMException) { } // a task we may not read
            }
        }
        catch (System.Runtime.InteropServices.COMException) { }

        try
        {
            dynamic subfolders = folder.GetFolders(0);
            int count = subfolders.Count;
            for (int i = 1; i <= count; i++)
                AddTasks((object)subfolders.Item(i), tasks);
        }
        catch (System.Runtime.InteropServices.COMException) { } // a folder we may not open
    }

    // --- Start-up items --------------------------------------------------------

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunOnceKey = @"Software\Microsoft\Windows\CurrentVersion\RunOnce";
    private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved";

    private static List<StartupItem> Startup() =>
        StartupEntries().Select(e => new StartupItem(Privacy.Scrub(e.Name), e.Where, Privacy.ProgramName(e.Program), e.Enabled)).ToList();

    /// <summary>A start-up entry as found, with the full program path (for live checks only; never stored).</summary>
    /// <param name="ApprovedList">Where Windows keeps its on/off switch (Run, Run32 or StartupFolder), under the value ApprovedName.</param>
    public sealed record StartupEntry(string Name, string Where, string? Program, bool Enabled, string ApprovedList, string ApprovedName, bool AllUsers);

    public static List<StartupEntry> StartupEntries()
    {
        var items = new List<StartupEntry>();
        var places = new (RegistryHive Hive, RegistryView View, string Key, string Where, string Approved)[]
        {
            (RegistryHive.CurrentUser, RegistryView.Default, RunKey, "Run (this user)", "Run"),
            (RegistryHive.CurrentUser, RegistryView.Default, RunOnceKey, "Run once (this user)", "Run"),
            (RegistryHive.LocalMachine, RegistryView.Registry64, RunKey, "Run (all users)", "Run"),
            (RegistryHive.LocalMachine, RegistryView.Registry32, RunKey, "Run (all users, 32-bit)", "Run32"),
            (RegistryHive.LocalMachine, RegistryView.Registry64, RunOnceKey, "Run once (all users)", "Run"),
        };
        foreach (var (hive, view, key, where, approved) in places)
        {
            // "This user" = the person whose data RigDiff reads (see UserContext; the service reads the signed-in person's).
            using var baseKey = hive == RegistryHive.CurrentUser ? null : RegistryKey.OpenBaseKey(hive, view);
            using var run = hive == RegistryHive.CurrentUser ? UserContext.Current.User.OpenSubKey(key) : baseKey!.OpenSubKey(key);
            if (run is null) continue;
            foreach (string name in run.GetValueNames())
            {
                if (name.Length == 0) continue;
                items.Add(new StartupEntry(name, where, Privacy.ProgramPath(run.GetValue(name) as string),
                    IsApproved(hive, approved, name), approved, name, hive == RegistryHive.LocalMachine));
            }
        }

        // Shortcuts in the Startup folders.
        var folders = new (Environment.SpecialFolder Folder, RegistryHive Hive, string Where)[]
        {
            (Environment.SpecialFolder.Startup, RegistryHive.CurrentUser, "Startup folder (this user)"),
            (Environment.SpecialFolder.CommonStartup, RegistryHive.LocalMachine, "Startup folder (all users)"),
        };
        foreach (var (special, hive, where) in folders)
        {
            string folder = special == Environment.SpecialFolder.Startup ? UserContext.Current.StartupFolder : Environment.GetFolderPath(special);
            if (!Directory.Exists(folder)) continue;
            foreach (string file in Directory.GetFiles(folder))
            {
                string fileName = Path.GetFileName(file);
                if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                items.Add(new StartupEntry(Path.GetFileNameWithoutExtension(file), where, ShortcutTarget(file),
                    IsApproved(hive, "StartupFolder", fileName), "StartupFolder", fileName, hive == RegistryHive.LocalMachine));
            }
        }
        return items;
    }

    /// <summary>
    /// Settings › Apps › Startup on/off switches are stored as a value whose first byte is even when on
    /// (2 or 6) and odd when off (3 or 7). No value means it was never switched, so it's on.
    /// </summary>
    private static bool IsApproved(RegistryHive hive, string list, string name)
    {
        try
        {
            using var baseKey = hive == RegistryHive.CurrentUser ? null : RegistryKey.OpenBaseKey(hive, RegistryView.Default);
            using var key = (hive == RegistryHive.CurrentUser ? UserContext.Current.User : baseKey!).OpenSubKey($@"{ApprovedKey}\{list}");
            return key?.GetValue(name) is not byte[] { Length: > 0 } state || state[0] % 2 == 0;
        }
        catch (System.Security.SecurityException) { return true; }
    }

    /// <summary>The program a shortcut (.lnk) starts, as a full path.</summary>
    private static string? ShortcutTarget(string shortcut)
    {
        if (!shortcut.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return shortcut;
        try
        {
            Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null) return null;
            dynamic shell = Activator.CreateInstance(shellType)!;
            string target = shell.CreateShortcut(shortcut).TargetPath;
            return target.Length > 0 ? target : null;
        }
        catch (System.Runtime.InteropServices.COMException) { return null; }
    }

    // --- Drive space -----------------------------------------------------------

    private static List<DriveSpace> Drives() =>
        DriveInfo.GetDrives()
            .Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
            .Select(d => new DriveSpace(d.Name.TrimEnd('\\'), d.TotalSize, d.TotalSize - d.TotalFreeSpace))
            .ToList();
}
