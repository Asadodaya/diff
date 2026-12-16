using System.Text;

namespace RigDiff.Cli;

/// <summary>
/// Sends everything the scan prints both to the screen and to a copy kept in memory,
/// so the same text can be saved as the report file at the end.
/// </summary>
internal sealed class ReportWriter : TextWriter
{
    private readonly TextWriter _screen;
    private readonly StringBuilder _copy = new();

    public ReportWriter(TextWriter screen) => _screen = screen;

    public override Encoding Encoding => _screen.Encoding;
    public string Text => _copy.ToString();

    public override void Write(char value) { _screen.Write(value); _copy.Append(value); }
    public override void Write(string? value) { _screen.Write(value); _copy.Append(value); }
    public override void WriteLine(string? value) { _screen.WriteLine(value); _copy.AppendLine(value); }
    public override void WriteLine() { _screen.WriteLine(); _copy.AppendLine(); }
    public override void Flush() => _screen.Flush();

    /// <summary>Saves the report and returns its full path.</summary>
    public static string Save(string folder, string text, DateTime scanStarted)
    {
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, $"rigdiff-scan-{scanStarted:yyyy-MM-dd_HHmm}.txt");
        if (File.Exists(path)) // two scans in the same minute: don't overwrite the first
            path = Path.Combine(folder, $"rigdiff-scan-{scanStarted:yyyy-MM-dd_HHmmss}.txt");
        File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return path;
    }
}
