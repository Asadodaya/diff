using System.Diagnostics;
using System.Text;

namespace RigDiff.Core;

/// <summary>A physical drive (SSD or HDD) in the PC.</summary>
/// <param name="Number">Windows' drive number (0, 1, ...).</param>
/// <param name="Letters">Drive letters on it, e.g. "C:" or "D: E:".</param>
/// <param name="IsSsd">True = SSD, false = HDD, null = Windows didn't say.</param>
public sealed record PhysicalDrive(int Number, string Letters, string? Model, bool? IsSsd, long? SizeBytes)
{
    public string Kind => IsSsd switch { true => "SSD", false => "HDD", null => "drive" };
}

/// <summary>
/// Lists physical drives and reads how many bytes actually reached each one
/// (Windows' "PhysicalDisk \ Disk Write Bytes/sec" counter, read as a running total,
/// like Win32_PerfRawData_PerfDisk_PhysicalDisk.DiskWriteBytesPersec in ssd-check.ps1). Read-only.
/// </summary>
public static class PhysicalDrives
{
    /// <summary>Running total of bytes written to each drive, keyed by the counter's instance name (e.g. "0 C:").</summary>
    public static Dictionary<string, long> TakeWriteTotals()
    {
        var totals = new Dictionary<string, long>();
        var category = new PerformanceCounterCategory("PhysicalDisk");
        foreach (string instance in category.GetInstanceNames())
        {
            if (instance == "_Total") continue;
            using var counter = new PerformanceCounter("PhysicalDisk", "Disk Write Bytes/sec", instance, readOnly: true);
            totals[instance] = counter.RawValue; // for this counter the raw value is the total bytes written
        }
        return totals;
    }

    /// <summary>Describes the drive behind a counter instance name like "0 C:".</summary>
    public static PhysicalDrive Describe(string instanceName)
    {
        string[] parts = instanceName.Split(' ', 2);
        int number = int.TryParse(parts[0], out int n) ? n : -1;
        string letters = parts.Length > 1 ? parts[1].Trim() : "";
        if (number < 0) return new PhysicalDrive(number, letters, null, null, null);

        using var drive = NativeMethods.CreateFile($@"\\.\PhysicalDrive{number}", 0,
            NativeMethods.FILE_SHARE_READ | NativeMethods.FILE_SHARE_WRITE, IntPtr.Zero, NativeMethods.OPEN_EXISTING, 0, IntPtr.Zero);
        if (drive.IsInvalid) return new PhysicalDrive(number, letters, null, null, null);

        return new PhysicalDrive(number, letters, ReadModel(drive), ReadIsSsd(drive), ReadSize(drive));
    }

    // STORAGE_PROPERTY_QUERY: PropertyId (4 bytes), QueryType (4 bytes, 0 = standard query), 4 bytes padding.
    private static byte[] PropertyQuery(int propertyId)
    {
        var query = new byte[12];
        BitConverter.GetBytes(propertyId).CopyTo(query, 0);
        return query;
    }

    /// <summary>The drive's model name (e.g. "Samsung SSD 860 EVO 250GB"). Never reads the serial number.</summary>
    private static string? ReadModel(Microsoft.Win32.SafeHandles.SafeFileHandle drive)
    {
        var buffer = new byte[1024];
        if (!NativeMethods.DeviceIoControl(drive, NativeMethods.IOCTL_STORAGE_QUERY_PROPERTY,
                PropertyQuery(0 /* StorageDeviceProperty */), 12, buffer, buffer.Length, out int got, IntPtr.Zero) || got < 20)
            return null;

        string vendor = AsciiAt(buffer, BitConverter.ToInt32(buffer, 12));  // VendorIdOffset
        string product = AsciiAt(buffer, BitConverter.ToInt32(buffer, 16)); // ProductIdOffset
        string model = (product.StartsWith(vendor, StringComparison.OrdinalIgnoreCase) ? product : $"{vendor} {product}").Trim();
        return model.Length > 0 ? model : null;
    }

    /// <summary>SSDs have no "seek penalty" (no moving head); HDDs do.</summary>
    private static bool? ReadIsSsd(Microsoft.Win32.SafeHandles.SafeFileHandle drive)
    {
        var buffer = new byte[12];
        if (!NativeMethods.DeviceIoControl(drive, NativeMethods.IOCTL_STORAGE_QUERY_PROPERTY,
                PropertyQuery(7 /* StorageDeviceSeekPenaltyProperty */), 12, buffer, buffer.Length, out int got, IntPtr.Zero) || got < 9)
            return null;
        return buffer[8] == 0; // IncursSeekPenalty
    }

    private static long? ReadSize(Microsoft.Win32.SafeHandles.SafeFileHandle drive)
    {
        var buffer = new byte[256];
        if (!NativeMethods.DeviceIoControl(drive, NativeMethods.IOCTL_DISK_GET_DRIVE_GEOMETRY_EX,
                [], 0, buffer, buffer.Length, out int got, IntPtr.Zero) || got < 32)
            return null;
        return BitConverter.ToInt64(buffer, 24); // DiskSize, after the 24-byte DISK_GEOMETRY
    }

    private static string AsciiAt(byte[] buffer, int offset)
    {
        if (offset <= 0 || offset >= buffer.Length) return "";
        int end = Array.IndexOf(buffer, (byte)0, offset);
        if (end < 0) end = buffer.Length;
        return Encoding.ASCII.GetString(buffer, offset, end - offset).Trim();
    }
}
