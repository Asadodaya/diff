using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace RigDiff.Core;

/// <summary>One power setting of the plan in use. Ac: plugged in; Dc: on battery (null on PCs without a battery).</summary>
/// <param name="Kind">"time" (seconds, 0 = never), "percent", or "choice" (Choices gives the words for 0, 1, 2...).</param>
public sealed record PowerValue(string Name, int? Ac, int? Dc, string Kind, IReadOnlyList<string>? Choices = null);

/// <summary>
/// The power settings Windows uses now: the plan, the power mode, sleep and screen timers, processor and
/// power-saving settings, hibernation, fast start-up and which devices may wake the PC. Updates (drivers, Windows,
/// vendors' tools) sometimes change these without saying so, which changes how much power the PC uses.
/// </summary>
public sealed record PowerInfo(
    string? Plan,
    string? Mode,
    IReadOnlyList<PowerValue> Values,
    bool? Hibernate,
    bool? FastStartup,
    IReadOnlyList<string> WakeDevices,
    bool HasBattery);

/// <summary>
/// Reads Windows' power settings with Windows' own power functions (powrprof.dll) and powercfg. Read-only: Diff never
/// changes a power setting.
/// </summary>
public static class PowerSettings
{
    private static readonly Guid Video = new("7516b95f-f776-4464-8c53-06167f40cc99");
    private static readonly Guid Sleep = new("238c9fa8-0aad-41ed-83f4-97be242c8f20");
    private static readonly Guid Disk = new("0012ee47-9041-4b5d-9b77-535fba8b1442");
    private static readonly Guid Processor = new("54533251-82be-4824-96c1-47b60b740d00");
    private static readonly Guid Usb = new("2a737441-1930-4402-8d77-b2bebba308a3");
    private static readonly Guid Pcie = new("501a4d13-42af-4429-9fd1-a8218c268e20");
    private static readonly Guid Wifi = new("19cbb8fa-5279-450e-9fac-8a3d5fedd0c1");
    private static readonly Guid Saver = new("de830923-a562-41af-a086-e3a2c6bad2da");
    private static readonly Guid Battery = new("e73a048d-bf27-4f12-9731-8b2076e8891f");
    private static readonly Guid Buttons = new("4f971e89-eebd-4455-a8de-9e59040e7347");

    private static readonly string[] OffOn = ["off", "on"];
    private static readonly string[] Actions = ["do nothing", "sleep", "hibernate", "shut down"];

    // Name, group, setting, kind, words for choices, battery-only.
    private static readonly (string Name, Guid Sub, Guid Setting, string Kind, string[]? Choices, bool BatteryOnly)[] Known =
    [
        ("Turn off the screen after", Video, new("3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e"), "time", null, false),
        ("Screen brightness", Video, new("aded5e82-b909-4619-9949-f5d71dac0bcb"), "percent", null, true),
        ("Adaptive brightness", Video, new("fbd9aa66-9553-4097-ba44-ed6e9d65eab8"), "choice", OffOn, true),
        ("Sleep after", Sleep, new("29f6c1db-86da-48c5-9fdb-f2b67b1f44da"), "time", null, false),
        ("Hibernate after", Sleep, new("9d7815a6-7ee4-497e-8888-515a05f02364"), "time", null, false),
        ("Wake timers", Sleep, new("bd3b718a-0680-4d9d-8ab2-e1d2b4ac806d"), "choice", ["off", "on", "important ones only"], false),
        ("Turn off hard disks after", Disk, new("6738e2c4-e8a5-4a42-b16a-e040e769756e"), "time", null, false),
        ("Processor's lowest speed", Processor, new("893dee8e-2bef-41e0-89c6-b55d0929964c"), "percent", null, false),
        ("Processor's highest speed", Processor, new("bc5038f7-23e0-4960-96da-33abaf5935ec"), "percent", null, false),
        ("Processor boost", Processor, new("be337238-0d82-4146-a960-4f3749d470c7"), "choice",
            ["off", "on", "aggressive", "efficient", "efficient aggressive", "aggressive at guaranteed", "efficient aggressive at guaranteed"], false),
        ("USB power saving", Usb, new("48e6b7a6-50f5-4782-a5d4-53bb8f07e226"), "choice", OffOn, false),
        ("PCI Express power saving", Pcie, new("ee12f906-d277-404b-b6da-e5fa1a576df5"), "choice", ["off", "moderate", "maximum"], false),
        ("Wi-Fi power saving", Wifi, new("12bbebe6-58d6-4636-95bb-3217ef867c1a"), "choice", ["off (maximum performance)", "low", "medium", "maximum"], false),
        ("Energy saver turns on at", Saver, new("e69653ca-cf7f-4f05-aa73-cb833fa90ad4"), "percent", null, true),
        ("Low battery level", Battery, new("8183ba9a-e910-48da-8769-14ae6dc1170a"), "percent", null, true),
        ("Critical battery level", Battery, new("9a66d8d7-4ff7-4ef9-b5a2-5a326ca2a469"), "percent", null, true),
        ("At critical battery level", Battery, new("637ea02f-bbcb-4015-8e2c-a1c7b9c0b546"), "choice", Actions, true),
        ("Closing the lid", Buttons, new("5ca83367-6e45-459f-a27b-476b1d01c936"), "choice", Actions, true),
    ];

    // Windows' power mode (Settings > System > Power), on top of the plan.
    private static readonly Dictionary<Guid, string> Modes = new()
    {
        [new("961cc777-2547-4f9d-8174-7d86181b8a7a")] = "Best power efficiency",
        [new("3af9b8d9-7c97-431d-ad78-34a8bfea439f")] = "Better battery",
        [Guid.Empty] = "Balanced",
        [new("ded574b5-45a0-4f42-8737-46345c09c238")] = "Best performance",
    };

    /// <summary>True if this PC has a battery (laptops, tablets; a UPS doesn't count).</summary>
    public static bool HasBattery() =>
        GetSystemPowerStatus(out var s) && s.BatteryFlag != 128 && s.BatteryFlag != 255;

    /// <summary>True if the PC runs on its battery right now.</summary>
    public static bool OnBattery() => GetSystemPowerStatus(out var s) && s.ACLineStatus == 0;

    /// <summary>The battery's charge in percent, or null if Windows doesn't know it.</summary>
    public static int? BatteryPercent() => GetSystemPowerStatus(out var s) && s.BatteryLifePercent <= 100 ? s.BatteryLifePercent : null;

    public static PowerInfo Read()
    {
        bool battery = HasBattery();
        Guid? scheme = null;
        string? plan = null;
        if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr p) == 0)
        {
            try { scheme = Marshal.PtrToStructure<Guid>(p); }
            finally { LocalFree(p); }
            plan = FriendlyName(scheme.Value);
        }

        var values = new List<PowerValue>();
        if (scheme is Guid g)
            foreach (var k in Known)
            {
                if (k.BatteryOnly && !battery) continue;
                Guid s = g, sub = k.Sub, set = k.Setting;
                int? ac = PowerReadACValueIndex(IntPtr.Zero, ref s, ref sub, ref set, out uint a) == 0 ? (int)a : null;
                int? dc = battery && PowerReadDCValueIndex(IntPtr.Zero, ref s, ref sub, ref set, out uint d) == 0 ? (int)d : null;
                if (ac is null && dc is null) continue;
                values.Add(new PowerValue(k.Name, ac, dc, k.Kind, k.Choices));
            }

        string? mode = null;
        try { if (PowerGetEffectiveOverlayScheme(out Guid overlay) == 0) mode = Modes.GetValueOrDefault(overlay); }
        catch (EntryPointNotFoundException) { }

        return new PowerInfo(plan, mode, values,
            RegistryFlag(@"SYSTEM\CurrentControlSet\Control\Power", "HibernateEnabled"),
            RegistryFlag(@"SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled"),
            WakeDevices(), battery);
    }

    /// <summary>A setting's value in words, e.g. "10 minutes", "never", "80%", "on".</summary>
    public static string Say(PowerValue v, int value) => v.Kind switch
    {
        "time" => value == 0 ? "never" : Duration(value),
        "percent" => $"{value}%",
        _ => v.Choices is { } c && value >= 0 && value < c.Count ? c[value] : value.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    private static string Duration(int seconds) =>
        seconds % 3600 == 0 ? $"{seconds / 3600} hour{(seconds == 3600 ? "" : "s")}"
        : seconds % 60 == 0 ? $"{seconds / 60} minute{(seconds == 60 ? "" : "s")}"
        : $"{seconds} seconds";

    private static string? FriendlyName(Guid scheme)
    {
        uint size = 0;
        if (PowerReadFriendlyName(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, null, ref size) != 0 || size == 0) return null;
        var buffer = new byte[size];
        if (PowerReadFriendlyName(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, buffer, ref size) != 0) return null;
        return System.Text.Encoding.Unicode.GetString(buffer).TrimEnd('\0');
    }

    private static bool? RegistryFlag(string key, string name)
    {
        using var k = Registry.LocalMachine.OpenSubKey(key);
        return k?.GetValue(name) is int v ? v != 0 : null;
    }

    /// <summary>Devices allowed to wake the PC from sleep (e.g. a mouse, a network card), by their device names.</summary>
    private static IReadOnlyList<string> WakeDevices()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "powercfg.exe"), "/devicequery wake_armed")
            { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!;
            string output = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(10000)) { p.Kill(); return []; }
            var lines = output.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            // "NONE" when nothing may wake the PC.
            return lines.Count == 1 && lines[0].Equals("NONE", StringComparison.OrdinalIgnoreCase) ? [] : lines.Select(Privacy.Scrub).Order().ToList();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { return []; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public int BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr p);
    [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
    [DllImport("powrprof.dll")] private static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerReadDCValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerReadFriendlyName(IntPtr root, ref Guid scheme, IntPtr sub, IntPtr setting, byte[]? buffer, ref uint size);
    [DllImport("powrprof.dll")] private static extern uint PowerGetEffectiveOverlayScheme(out Guid overlay);
}
