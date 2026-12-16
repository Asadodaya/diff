using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace RigDiff.Core;

/// <summary>
/// Built-in Windows functions RigDiff calls directly (no extra packages).
/// All of them only read information.
/// </summary>
internal static class NativeMethods
{
    // --- Processes -----------------------------------------------------------

    public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [StructLayout(LayoutKind.Sequential)]
    public struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount; // bytes the process asked Windows to write, since it started
        public ulong OtherTransferCount;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern SafeProcessHandle OpenProcess(uint desiredAccess, bool inheritHandle, int processId);

    // The program file behind a process, with the lightest access Windows has (the one Task Manager uses);
    // it never reads the process's memory.
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool QueryFullProcessImageName(SafeProcessHandle process, int flags, System.Text.StringBuilder name, ref int size);

    // Hands RigDiff's own unused memory back to Windows (only our own process; footprint rule).
    [DllImport("kernel32.dll", EntryPoint = "K32EmptyWorkingSet", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EmptyWorkingSet(IntPtr process);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetProcessIoCounters(SafeProcessHandle process, out IO_COUNTERS counters);

    // --- Full-screen apps --------------------------------------------------------

    // Windows' own idea of what the user is doing (used to hold notifications during games and presentations).
    // 2 = a full-screen app, 3 = a full-screen Direct3D game, 4 = presentation mode.
    [DllImport("shell32.dll")]
    public static extern int SHQueryUserNotificationState(out int state);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr window, out int processId);

    // --- Text resources -------------------------------------------------------

    // Turns a reference like "@{Package?ms-resource://...}" into the real text (e.g. "Phone Link").
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    public static extern int SHLoadIndirectString(string source, System.Text.StringBuilder output, int outputSize, IntPtr reserved);

    // --- Drives --------------------------------------------------------------

    public const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, OPEN_EXISTING = 3;
    public const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
    public const uint IOCTL_DISK_GET_DRIVE_GEOMETRY_EX = 0x000700A0;

    // Opening a drive with access 0 lets us ask about it without being able to read or write its data.
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern SafeFileHandle CreateFile(string fileName, uint desiredAccess, uint shareMode,
        IntPtr securityAttributes, uint creationDisposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DeviceIoControl(SafeFileHandle device, uint controlCode,
        byte[] inBuffer, int inSize, byte[] outBuffer, int outSize, out int bytesReturned, IntPtr overlapped);
}
