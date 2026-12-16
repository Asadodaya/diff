using System.Diagnostics;
using System.Runtime;

namespace RigDiff.Core;

/// <summary>
/// RigDiff's own memory (footprint rule, docs/rigdiff-own-footprint.md): after heavy work, and while a game runs,
/// free what RigDiff no longer needs and hand it back to Windows. Touches only RigDiff's own process.
/// </summary>
public static class OwnMemory
{
    public static void Release()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        using var self = Process.GetCurrentProcess();
        NativeMethods.EmptyWorkingSet(self.Handle);
    }
}
