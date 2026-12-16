using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;
using RigDiff.Core;

namespace RigDiff.App;

/// <summary>
/// The apps' own icons for the screens, read from the PC the same way File Explorer shows them. Read-only.
/// Only the picture goes to the screen, never a file name or folder. Games and anti-cheat programs are skipped
/// on purpose (founder's rule: nothing that could get anyone banned), so they show Diff's own symbol instead.
/// </summary>
internal sealed class AppIcons
{
    private const int Size = 64, MaxFileBytes = 400_000;
    private const string Uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string Packages = @"Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";

    /// <param name="Data">The picture as a PNG data address.</param>
    /// <param name="Pale">Nearly white (made for a dark background): the screen puts a coloured tile behind it.</param>
    public sealed record Icon(string Data, bool Pale);

    private static readonly Dictionary<string, Icon?> Cache = new(StringComparer.OrdinalIgnoreCase); // once per app window
    private readonly Dictionary<string, Icon> _used = new(StringComparer.OrdinalIgnoreCase);
    private readonly IReadOnlySet<string> _games = GameDetector.RecognizedGames();
    private Dictionary<string, string>? _desktop;
    private Dictionary<string, int>? _running;
    private string[]? _packages;

    /// <summary>The icons asked for so far, by key.</summary>
    public IReadOnlyDictionary<string, Icon> Used => _used;

    public string? ForUpdate(UpdateEvent u) => u.Kind switch
    {
        UpdateKind.StoreApp when u.Package is string p => Get("store:" + p, () => Store(p)),
        UpdateKind.DesktopApp => Get("app:" + Format.NameWithoutVersion(u.Name, u.ToVersion), () => Desktop(u)),
        _ => null,
    };

    public string? ForProgram(string exe)
    {
        if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return Get("store:" + exe, () => Store(exe)); // a Store app, named by its package
        if (_games.Contains(exe) || NeverTouch.IsAntiCheat(null, exe)) return null;
        return Get("exe:" + exe, () => ProgramPath(exe) is string path ? FromFile(path, 0) : null);
    }

    private string? Get(string key, Func<Icon?> read)
    {
        lock (Cache)
        {
            if (!Cache.TryGetValue(key, out var icon))
            {
                try { icon = read(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException
                                              or ArgumentException or ExternalException or XmlException or NotSupportedException) { icon = null; }
                Cache[key] = icon;
            }
            if (icon is null) return null;
            _used[key] = icon;
            return key;
        }
    }

    // --- Desktop apps: the icon Windows lists in Settings > Apps ------------------------------------------------

    private Icon? Desktop(UpdateEvent u)
    {
        if (u.Name.StartsWith("Discord", StringComparison.OrdinalIgnoreCase))
        {
            string ico = Path.Combine(UserContext.Current.LocalAppData, u.Name.Replace(" ", ""), "app.ico");
            if (File.Exists(ico)) return FromFile(ico, 0);
        }
        _desktop ??= DesktopIcons();
        if (!_desktop.TryGetValue(u.Name, out string? where)) return null;
        where = Environment.ExpandEnvironmentVariables(where).Trim();
        int index = 0, comma = where.LastIndexOf(',');
        if (comma > 2 && int.TryParse(where[(comma + 1)..].Trim(), out int n)) { index = n; where = where[..comma]; }
        return FromFile(where.Trim().Trim('"'), index);
    }

    private static Dictionary<string, string> DesktopIcons()
    {
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var m64 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var m32 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
        foreach (var root in new[] { m64, m32, UserContext.Current.User })
        {
            using var list = root.OpenSubKey(Uninstall);
            foreach (string sub in list?.GetSubKeyNames() ?? [])
            {
                using var app = list!.OpenSubKey(sub);
                if (app?.GetValue("DisplayName") is string name && app.GetValue("DisplayIcon") is string icon && icon.Length > 0)
                    found.TryAdd(name.Trim(), icon);
            }
        }
        return found;
    }

    // --- Store apps: the logo named in the app's own manifest -----------------------------------------------------

    private Icon? Store(string package)
    {
        using var packages = UserContext.Current.Classes?.OpenSubKey(Packages);
        if (packages is null) return null;
        _packages ??= packages.GetSubKeyNames();
        foreach (string full in _packages.Where(p => p.StartsWith(package + "_", StringComparison.OrdinalIgnoreCase)))
        {
            string[] parts = full.Split('_');
            if (parts.Length != 5 || parts[3].Length > 0) continue; // bundles and language packs have no logo of their own
            using var key = packages.OpenSubKey(full);
            if (key?.GetValue("PackageRootFolder") is not string root) continue;
            string manifest = Path.Combine(root, "AppxManifest.xml");
            if (!File.Exists(manifest)) continue;
            var xml = XDocument.Load(manifest);
            string? logo = xml.Descendants().Select(e => e.Attribute("Square44x44Logo")?.Value).FirstOrDefault(v => v is not null)
                ?? xml.Descendants().FirstOrDefault(e => e.Name.LocalName == "Logo")?.Value;
            if (logo is null) continue;
            string file = Path.GetFullPath(Path.Combine(root, logo));
            string folder = Path.GetDirectoryName(file)!, name = Path.GetFileNameWithoutExtension(file);
            if (!file.StartsWith(Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase) || !Directory.Exists(folder)) continue;
            var best = Directory.EnumerateFiles(folder, name + "*" + Path.GetExtension(file))
                .Where(f => !f.Contains("contrast-", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(Suits).FirstOrDefault();
            if (best is not null && new FileInfo(best).Length <= MaxFileBytes)
            {
                using var picture = new Bitmap(best);
                return Encode(picture);
            }
        }
        return null;
    }

    /// <summary>Windows keeps each logo in many sizes; prefer about 64 pixels, without the coloured plate behind it.</summary>
    private static int Suits(string file)
    {
        string n = Path.GetFileName(file).ToLowerInvariant();
        int size = n.Contains("targetsize-64") ? 60 : n.Contains("targetsize-48") ? 50 : n.Contains("targetsize-256") ? 45
            : n.Contains("scale-200") ? 40 : n.Contains("targetsize-32") ? 35 : n.Contains("scale-") ? 30 : n.Contains("targetsize-") ? 10 : 20;
        return size + (n.Contains("altform-lightunplated") ? 6 : n.Contains("altform-unplated") ? 5 : 0);
    }

    // --- Programs (the Apps screen) ---------------------------------------------------------------------------------

    internal string? ProgramPath(string exe)
    {
        _running ??= ProcessSnapshot.Take().Values.Where(p => p.ProcessId > 4)
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().ProcessId, StringComparer.OrdinalIgnoreCase);
        if (_running.TryGetValue(exe, out int id))
        {
            IntPtr h = OpenProcess(0x1000 /* only its name and times */, false, id);
            if (h != IntPtr.Zero)
            {
                try
                {
                    var path = new StringBuilder(1024);
                    int length = path.Capacity;
                    if (QueryFullProcessImageName(h, 0, path, ref length)) return path.ToString();
                }
                finally { CloseHandle(h); }
            }
        }
        foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + exe);
            if (key?.GetValue("") is string path) return path.Trim('"');
        }
        return null;
    }

    private static Icon? FromFile(string path, int index)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) || !File.Exists(path)) return null;
        var handles = new IntPtr[1];
        if (PrivateExtractIcons(path, index, Size, Size, handles, new uint[1], 1, 0) is 0 or uint.MaxValue || handles[0] == IntPtr.Zero) return null;
        try
        {
            using var icon = System.Drawing.Icon.FromHandle(handles[0]);
            using var picture = icon.ToBitmap();
            return Encode(picture);
        }
        finally { DestroyIcon(handles[0]); }
    }

    private static Icon? Encode(Bitmap source)
    {
        using var small = new Bitmap(Size, Size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(small))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(source, new Rectangle(0, 0, Size, Size));
        }
        int solid = 0, pale = 0, low = 255, high = 0;
        for (int y = 0; y < Size; y += 2)
            for (int x = 0; x < Size; x += 2)
            {
                var c = small.GetPixel(x, y);
                if (c.A < 128) continue;
                solid++;
                low = Math.Min(low, Math.Min(c.R, Math.Min(c.G, c.B)));
                high = Math.Max(high, Math.Max(c.R, Math.Max(c.G, c.B)));
                if (c.R > 225 && c.G > 225 && c.B > 225) pale++;
            }
        if (solid < 12) return null; // an empty picture
        if (solid >= Size * Size / 4 * 0.95 && high - low < 40) return null; // a blank square (e.g. Windows' lock screen app)
        using var png = new MemoryStream();
        small.Save(png, ImageFormat.Png);
        // Nearly all white AND see-through around it: made for a dark background.
        return new Icon("data:image/png;base64," + Convert.ToBase64String(png.ToArray()), pale > solid * 0.92);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint PrivateExtractIcons(string file, int index, int width, int height, IntPtr[] icons, uint[] ids, uint count, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(int access, bool inherit, int processId);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder path, ref int length);
}
