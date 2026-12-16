using System.Diagnostics;
using System.Security.Principal;
using System.Text;
using Microsoft.Isam.Esent.Interop;

namespace RigDiff.Core;

/// <summary>One app's activity in one period (about an hour) as Windows recorded it.</summary>
/// <param name="App">Program name only (e.g. "Discord.exe") or Store app name; never a path.</param>
public sealed record SrumAppRecord(DateTime When, string App, long BytesWritten, long BytesRead, long ProcessorCycles);

/// <summary>One app's network use in one period (about an hour).</summary>
public sealed record SrumNetworkRecord(DateTime When, string App, long BytesSent, long BytesReceived);

/// <summary>What was read from Windows' history, and how.</summary>
/// <param name="CopySizeBytes">Size of the temporary copy RigDiff made (deleted afterwards).</param>
/// <param name="Repaired">True if the copy had to be made consistent first (Windows was writing to it).</param>
public sealed record SrumHistory(
    DateTime? From,
    DateTime? To,
    IReadOnlyList<SrumAppRecord> Apps,
    IReadOnlyList<SrumNetworkRecord> Network,
    long CopySizeBytes,
    TimeSpan TimeTaken,
    bool Repaired);

/// <summary>
/// Reads Windows' own per-app history: the SRUM database (System Resource Usage Monitor),
/// C:\Windows\System32\sru\SRUDB.dat. Windows records, about every hour, how much each app wrote,
/// read, used the processor and the network, and keeps roughly 30–60 days.
///
/// How: Windows keeps the file locked, so RigDiff makes a temporary copy with Windows' own tool
/// (esentutl, using a shadow copy), reads the copy with Windows' database engine (esent.dll, via
/// Microsoft's ManagedEsent), then deletes the copy. Needs administrator rights. Read-only for the original.
///
/// Privacy: apps are kept by program name only (paths dropped); user accounts are not read.
/// </summary>
public static class SrumReader
{
    private const string AppResourceTable = "{D10CA2FE-6FCF-4F6D-848E-B2E99266FA89}";
    private const string NetworkTable = "{973F5D5C-1D90-4944-BE8E-24B94231A174}";
    private const string IdMapTable = "SruDbIdMapTable";

    public static string DatabasePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "sru", "SRUDB.dat");

    public static bool IsAdmin =>
        new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    /// <summary>Reads the history since <paramref name="since"/>. Throws UnauthorizedAccessException without admin rights.</summary>
    public static SrumHistory Read(DateTime since)
    {
        if (!IsAdmin)
            throw new UnauthorizedAccessException("Windows only lets administrators read its per-app history.");

        var clock = Stopwatch.StartNew();
        string work = Path.Combine(Path.GetTempPath(), "RigDiff-srum-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(work);
        try
        {
            string copy = Path.Combine(work, "SRUDB.dat");
            RunEsentutl($"/y \"{DatabasePath}\" /vss /d \"{copy}\"", "copy Windows' history database");
            long size = new FileInfo(copy).Length;

            bool repaired = false;
            try
            {
                var (apps, net) = ReadCopy(copy, work, since);
                return Result(apps, net, size, clock.Elapsed, repaired);
            }
            catch (EsentDatabaseDirtyShutdownException)
            {
                // Windows was in the middle of writing: make the copy consistent, then read again.
                RunEsentutl($"/p \"{copy}\" /o", "make the copy readable");
                repaired = true;
                var (apps, net) = ReadCopy(copy, work, since);
                return Result(apps, net, size, clock.Elapsed, repaired);
            }
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static SrumHistory Result(List<SrumAppRecord> apps, List<SrumNetworkRecord> net, long size, TimeSpan took, bool repaired)
    {
        var times = apps.Select(a => a.When).Concat(net.Select(n => n.When)).ToList();
        return new SrumHistory(times.Count > 0 ? times.Min() : null, times.Count > 0 ? times.Max() : null,
            apps, net, size, took, repaired);
    }

    private static void RunEsentutl(string arguments, string what)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "esentutl.exe"), arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var p = Process.Start(start) ?? throw new InvalidOperationException($"Could not {what}.");
        string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        if (!p.WaitForExit(120_000)) { try { p.Kill(); } catch (InvalidOperationException) { } throw new TimeoutException($"Could not {what}: it took too long."); }
        if (p.ExitCode != 0)
            throw new InvalidOperationException($"Could not {what} (esentutl exit code {p.ExitCode}). {LastLine(output)}");
    }

    private static string LastLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "";

    private static (List<SrumAppRecord>, List<SrumNetworkRecord>) ReadCopy(string database, string work, DateTime since)
    {
        // The database's page size must be set before the engine starts.
        Api.JetGetDatabaseFileInfo(database, out int pageSize, JET_DbInfo.PageSize);
        SystemParameters.DatabasePageSize = pageSize;

        using var instance = new Instance("RigDiffSrum-" + Guid.NewGuid().ToString("N")[..8]);
        instance.Parameters.Recovery = false;            // read-only use: no transaction logs
        instance.Parameters.CircularLog = true;
        instance.Parameters.NoInformationEvent = true;   // don't write to the Windows event log
        instance.Parameters.CreatePathIfNotExist = true;
        instance.Parameters.TempDirectory = work + Path.DirectorySeparatorChar;
        instance.Parameters.SystemDirectory = work + Path.DirectorySeparatorChar;
        instance.Parameters.LogFileDirectory = work + Path.DirectorySeparatorChar;
        instance.Init();

        using var session = new Session(instance);
        Api.JetAttachDatabase(session, database, AttachDatabaseGrbit.ReadOnly);
        Api.JetOpenDatabase(session, database, null, out JET_DBID db, OpenDatabaseGrbit.ReadOnly);
        try
        {
            var names = ReadIdMap(session, db);
            string AppName(long id) => names.TryGetValue((int)id, out var n) ? n : $"app {id}";

            var apps = new List<SrumAppRecord>();
            ForEachRow(session, db, AppResourceTable, since, row => apps.Add(new SrumAppRecord(
                row.When, AppName(row.Num("AppId")),
                row.Num("ForegroundBytesWritten") + row.Num("BackgroundBytesWritten"),
                row.Num("ForegroundBytesRead") + row.Num("BackgroundBytesRead"),
                row.Num("ForegroundCycleTime") + row.Num("BackgroundCycleTime"))));

            var net = new List<SrumNetworkRecord>();
            ForEachRow(session, db, NetworkTable, since, row => net.Add(new SrumNetworkRecord(
                row.When, AppName(row.Num("AppId")), row.Num("BytesSent"), row.Num("BytesRecvd"))));

            return (apps, net);
        }
        finally
        {
            Api.JetCloseDatabase(session, db, CloseDatabaseGrbit.None);
            Api.JetDetachDatabase(session, database);
        }
    }

    /// <summary>
    /// Windows stores apps and users as numbers; this table turns numbers into names.
    /// Type 3 entries are user accounts and are skipped (privacy). Others are program paths or Store app names,
    /// reduced to the program name.
    /// </summary>
    private static Dictionary<int, string> ReadIdMap(Session session, JET_DBID db)
    {
        var names = new Dictionary<int, string>();
        using var table = new Table(session, db, IdMapTable, OpenTableGrbit.ReadOnly);
        var columns = Api.GetColumnDictionary(session, table);
        if (!Api.TryMoveFirst(session, table)) return names;
        do
        {
            long type = ReadNumber(session, table, columns, "IdType");
            if (type == 3) continue; // a user account: not read
            int index = (int)ReadNumber(session, table, columns, "IdIndex");
            byte[]? blob = columns.TryGetValue("IdBlob", out var col) ? Api.RetrieveColumn(session, table, col) : null;
            if (blob is null || blob.Length == 0) continue;
            string text = Encoding.Unicode.GetString(blob).TrimEnd('\0');
            names[index] = ProgramOrPackageName(text);
        }
        while (Api.TryMoveNext(session, table));
        return names;
    }

    /// <summary>"\Device\HarddiskVolume3\Program Files\Discord\Discord.exe" → "Discord.exe"; "Microsoft.YourPhone_8wekyb3d8bbwe!App" → "Microsoft.YourPhone".</summary>
    private static string ProgramOrPackageName(string text)
    {
        if (text.Contains('!') && !text.Contains('\\'))
            return text.Split('!')[0].Split('_')[0];
        // A Store package's full name, e.g. "Claude_18.19841.1.0_x64__pzs8sxrjxfjjc" → "Claude".
        string[] parts = text.Split('_');
        if (!text.Contains('\\') && parts.Length == 5 && Version.TryParse(parts[1], out _))
            return parts[0];
        string name = text.Contains('\\') ? text[(text.LastIndexOf('\\') + 1)..] : text;
        return Privacy.Scrub(name);
    }

    private sealed class Row(Session session, Table table, IDictionary<string, JET_COLUMNID> columns, DateTime when)
    {
        public DateTime When { get; } = when;
        public long Num(string column) => ReadNumber(session, table, columns, column);
    }

    private static void ForEachRow(Session session, JET_DBID db, string tableName, DateTime since, Action<Row> handle)
    {
        Table table;
        try { table = new Table(session, db, tableName, OpenTableGrbit.ReadOnly); }
        catch (EsentObjectNotFoundException) { return; } // this Windows version doesn't keep this kind of history
        using (table)
        {
            var columns = Api.GetColumnDictionary(session, table);
            if (!columns.TryGetValue("TimeStamp", out var timeColumn) || !Api.TryMoveFirst(session, table)) return;
            do
            {
                if (Api.RetrieveColumnAsDateTime(session, table, timeColumn) is not DateTime utc) continue;
                var when = DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime();
                if (when < since) continue;
                handle(new Row(session, table, columns, when));
            }
            while (Api.TryMoveNext(session, table));
        }
    }

    /// <summary>Reads a whole-number column whatever its stored size; 0 if missing or empty.</summary>
    private static long ReadNumber(Session session, Table table, IDictionary<string, JET_COLUMNID> columns, string name)
    {
        if (!columns.TryGetValue(name, out var column)) return 0;
        byte[]? raw = Api.RetrieveColumn(session, table, column);
        return raw?.Length switch
        {
            1 => raw[0],
            2 => BitConverter.ToInt16(raw, 0),
            4 => BitConverter.ToInt32(raw, 0),
            8 => BitConverter.ToInt64(raw, 0),
            _ => 0,
        };
    }
}
