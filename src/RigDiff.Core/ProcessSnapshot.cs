using System.Runtime.InteropServices;

namespace RigDiff.Core;

/// <summary>
/// A snapshot of every running process: drive writes, memory and processor time.
///
/// Uses the Windows function Task Manager relies on (NtQuerySystemInformation), which reports
/// every process at once without opening any of them, so services such as
/// NVDisplay.Container.exe are included even without administrator rights. Read-only.
/// </summary>
public static class ProcessSnapshot
{
    /// <param name="CreateTime">When the process started (Windows' own clock value); tells apart two processes that reused the same ID.</param>
    /// <param name="BytesWritten">Bytes the process asked Windows to write since it started ("WriteTransferCount", as in ssd-check.ps1).</param>
    /// <param name="MemoryBytes">Memory only this process uses ("private working set", the Memory column in Task Manager).</param>
    /// <param name="ProcessorTime">Processor time used since the process started.</param>
    public sealed record Sample(int ProcessId, string Name, long CreateTime, ulong BytesWritten, long MemoryBytes, TimeSpan ProcessorTime);

    private const int SystemProcessInformation = 5;
    private const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);

    [DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(int infoClass, IntPtr buffer, int length, out int returnLength);

    // Positions of the fields we need inside SYSTEM_PROCESS_INFORMATION on 64-bit Windows.
    private const int OffNext = 0, OffPrivateWorkingSet = 8, OffCreateTime = 32, OffUserTime = 40, OffKernelTime = 48,
                      OffNameLength = 56, OffNameBuffer = 64, OffProcessId = 80, OffWriteTransferCount = 240;

    private static int _bufferSize = 1 << 20; // start with 1 MB; grows if Windows says it needs more

    public static Dictionary<int, Sample> Take() => Read(Parse);

    /// <summary>
    /// When this process started, or null if it isn't running (or the ID now belongs to another program). Reads the
    /// same list as <see cref="Take"/>, so the process itself is never opened, and keeps nothing of the others.
    /// </summary>
    public static long? Started(int processId, string name) => Read(buffer =>
    {
        for (IntPtr entry = buffer; ;)
        {
            if ((int)Marshal.ReadInt64(entry, OffProcessId) == processId)
                return NameAt(entry).Equals(name, StringComparison.OrdinalIgnoreCase) ? Marshal.ReadInt64(entry, OffCreateTime) : (long?)null;
            int next = Marshal.ReadInt32(entry, OffNext);
            if (next == 0) return null;
            entry += next;
        }
    });

    private static string NameAt(IntPtr entry)
    {
        int nameBytes = Marshal.ReadInt16(entry, OffNameLength) & 0xFFFF;
        IntPtr namePtr = Marshal.ReadIntPtr(entry, OffNameBuffer);
        return namePtr == IntPtr.Zero || nameBytes == 0 ? "System" : Marshal.PtrToStringUni(namePtr, nameBytes / 2);
    }

    private static T Read<T>(Func<IntPtr, T> parse)
    {
        if (IntPtr.Size != 8)
            throw new PlatformNotSupportedException("RigDiff needs 64-bit Windows.");

        while (true)
        {
            IntPtr buffer = Marshal.AllocHGlobal(_bufferSize);
            try
            {
                int status = NtQuerySystemInformation(SystemProcessInformation, buffer, _bufferSize, out int needed);
                if (status == StatusInfoLengthMismatch)
                {
                    _bufferSize = Math.Max(_bufferSize * 2, needed + 64 * 1024);
                    continue;
                }
                if (status != 0)
                    throw new InvalidOperationException($"Windows did not return the process list (status 0x{status:X8}).");
                return parse(buffer);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
    }

    private static Dictionary<int, Sample> Parse(IntPtr buffer)
    {
        var result = new Dictionary<int, Sample>();
        IntPtr entry = buffer;
        while (true)
        {
            int id = (int)Marshal.ReadInt64(entry, OffProcessId);
            if (id != 0) // 0 = "Idle": the processor's free time, not a real process
            {
                string name = NameAt(entry);

                // Processor times are counted in units of 100 nanoseconds, like TimeSpan ticks.
                var cpu = TimeSpan.FromTicks(Marshal.ReadInt64(entry, OffUserTime) + Marshal.ReadInt64(entry, OffKernelTime));

                result[id] = new Sample(id, name,
                    Marshal.ReadInt64(entry, OffCreateTime),
                    (ulong)Marshal.ReadInt64(entry, OffWriteTransferCount),
                    Marshal.ReadInt64(entry, OffPrivateWorkingSet),
                    cpu);
            }

            int next = Marshal.ReadInt32(entry, OffNext);
            if (next == 0) break;
            entry += next;
        }
        return result;
    }
}
