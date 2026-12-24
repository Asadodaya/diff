using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
#if BUFF
using RigDiff.Buff;
#endif

namespace RigDiff.App;

/// <summary>
/// RigDiff's desktop app: one window showing the designed screens (wwwroot\index.html) with WebView2.
/// Privacy (founder's rule): it shows only its own local files; every other address, including the internet,
/// is blocked. It reads RigDiff's local data. The only changes it makes are Buff's (B2), each after the person's
/// yes in Windows' own Yes/No box, and only ones the Buff check offered.
/// </summary>
internal static class Program
{
    private const string Host = "app.rigdiff.local"; // a made-up local address for the app's own folder

    [STAThread]
    private static int Main(string[] args)
    {
        // Buff changes that need administrator rights: the app restarts itself with Windows' admin prompt to make
        // just that one change, then exits (BuffRunner).
#if BUFF
        if (args.Length > 0 && (args[0].StartsWith("--buff-", StringComparison.Ordinal) || args[0] == "--restore-point")) return BuffRunner.RunElevatedPart(args);
#endif
#if DEBUG
        // Developer check only (not in the installed app): the screens' data, as JSON, into a file.
        if (args is ["--dump-data", var dumpTo]) { File.WriteAllText(dumpTo, AppData.BuildJson()); return 0; }
        if (args is ["--dump-report", var reportTo]) { File.WriteAllText(reportTo, TesterReport.Build()); return 0; }
#if BUFF
        if (args is ["--dump-buff", var buffTo]) { File.WriteAllText(buffTo, "[" + BuffData.BuildJson(peek: true) + "," + HeadsUpData.BuildJson() + "]"); return 0; }
#endif
        if (args is ["--scan-check", var scanTo, var minutes])
        {
            AppScan.Length = TimeSpan.FromMinutes(double.Parse(minutes, System.Globalization.CultureInfo.InvariantCulture));
            using var finished = new ManualResetEventSlim();
            var scan = new AppScan(json =>
            {
                long mine = System.Diagnostics.Process.GetCurrentProcess().PrivateMemorySize64 / 1024 / 1024;
                File.AppendAllText(scanTo, $"{DateTime.Now:HH:mm:ss} {mine} MB {json}\n");
                if (!json.Contains("\"running\"")) finished.Set();
            });
            scan.Start();
            finished.Wait();
            return 0;
        }
#endif
        ApplicationConfiguration.Initialize();
        // If anything goes wrong while Diff starts or runs, say so in a plain box instead of closing without a word
        // (a tester's Diff once did nothing at all on double-click, Dec 21, 2026).
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => CantStart(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => { if (e.ExceptionObject is Exception ex) CantStart(ex); };
        try { Application.Run(new MainWindow()); }
        catch (Exception ex) { CantStart(ex); return 1; }
        return 0;
    }

    private static bool _toldOnce;

    /// <summary>Tells the person, in plain words, that Diff couldn't open, and what to send us. Then Diff closes.</summary>
    internal static void CantStart(Exception ex)
    {
        if (_toldOnce) return;
        _toldOnce = true;
        string what = ex is WebView2RuntimeNotFoundException
            ? "Diff needs Microsoft Edge WebView2, a free part of Windows that draws Diff's window, and it isn't on this PC.\n\n" +
              "Install \"WebView2 Runtime\" from Microsoft's website (search for \"WebView2 Runtime download\"), then open Diff again."
            : "Something went wrong while Diff was opening.\n\n" +
              "Please take a screenshot of this box and send it to us (github.com/Asadodaya/diff/issues). It helps us fix it.";
        string detail = $"{ex.GetType().Name}: {ex.Message}";
        if (detail.Length > 400) detail = detail[..400] + "…";
        MessageBox.Show($"{what}\n\nDetails: {detail}\nDiff {Application.ProductVersion.Split('+')[0]}",
            "Diff couldn't open", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        Environment.Exit(1);
    }

    private sealed class MainWindow : Form
    {
        private readonly WebView2 _web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Back };
        private AppScan? _scan;

        // The window's colour before the screens appear: light or dark, as Windows is set.
        private static Color Back => WindowsIsDark ? Color.FromArgb(0x1B, 0x1F, 0x29) : Color.FromArgb(0xE6, 0xEC, 0xF5);
        private static bool WindowsIsDark => Microsoft.Win32.Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        private void DarkTitleBar(bool dark)
        {
            int on = dark ? 1 : 0;
            _ = DwmSetWindowAttribute(Handle, 20 /* dark title bar */, ref on, sizeof(int));
        }

        public MainWindow()
        {
            Text = "Diff"; // product name (founder, Dec 7, 2026)
            ClientSize = new Size(1280, 900);
            MinimumSize = new Size(980, 640);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Back;
            Controls.Add(_web);
            DarkTitleBar(WindowsIsDark);
            Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!); // Diff's own icon, built into the program
            Load += async (_, _) => { try { await StartAsync(); } catch (Exception ex) { CantStart(ex); } };
        }

        private async Task StartAsync()
        {
            // The web engine's own working files go in the person's AppData (never next to the program).
            string dataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RigDiff", "WebView2");
            // Diff never goes online, and neither may the engine that draws its window: no background checks or updates
            // of its own, no address look-ups except Diff's made-up one, and no crash reports to Microsoft.
            var options = new CoreWebView2EnvironmentOptions(
                "--disable-background-networking --disable-component-update --disable-domain-reliability --disable-sync " +
                $"--host-resolver-rules=\"MAP * ~NOTFOUND, EXCLUDE {Host}\"")
            { IsCustomCrashReportingEnabled = true };
            var env = await CoreWebView2Environment.CreateAsync(null, dataFolder, options);
            await _web.EnsureCoreWebView2Async(env);
            var core = _web.CoreWebView2;

            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsReputationCheckingRequired = false; // SmartScreen asks Microsoft about addresses; Diff opens only its own files
            core.Settings.IsGeneralAutofillEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
#if !DEBUG
            core.Settings.AreDevToolsEnabled = false;
#endif

            core.SetVirtualHostNameToFolderMapping(Host, Path.Combine(AppContext.BaseDirectory, "wwwroot"),
                CoreWebView2HostResourceAccessKind.Deny);

            // Block everything that isn't the app's own files: no internet, ever (privacy rule).
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) =>
            {
                if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri) || uri.Host != Host)
                    e.Response = core.Environment.CreateWebResourceResponse(null, 403, "Blocked", "");
            };
            core.NavigationStarting += (_, e) =>
            {
                if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) || uri.Host != Host) e.Cancel = true;
            };
            core.NewWindowRequested += (_, e) => e.Handled = true; // no pop-up windows

            // The quick scan reports its progress from its own thread; the page is updated on the window's.
            _scan = new AppScan(json => { if (!IsDisposed) BeginInvoke(() => core.PostWebMessageAsJson(json)); });
            FormClosing += (_, _) => _scan.Stop();

            // The screens ask for data with a message; the answer comes back as JSON.
            core.WebMessageReceived += async (_, e) =>
            {
                string? request = null;
                try { request = JsonDocument.Parse(e.WebMessageAsJson).RootElement.GetProperty("type").GetString(); }
                catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { }
                if (request == "getData")
                {
                    string json = await Task.Run(AppData.BuildJson);
                    core.PostWebMessageAsJson(json);
                }
                else if (request == "getBuff")
                {
#if BUFF
                    bool peek = JsonDocument.Parse(e.WebMessageAsJson).RootElement.TryGetProperty("peek", out var pk) && pk.ValueKind == JsonValueKind.True;
                    string json = await Task.Run(() => BuffData.BuildJson(peek));
                    core.PostWebMessageAsJson(json);
#else
                    // This copy of Diff has no Buff (the public Diff): the screen says "coming soon".
                    core.PostWebMessageAsJson(JsonSerializer.Serialize(new { kind = "buff", comingSoon = true }));
#endif
                }
                else if (request == "theme")
                {
                    // Only the window's own title bar; the colours themselves are the page's.
                    DarkTitleBar(JsonDocument.Parse(e.WebMessageAsJson).RootElement.TryGetProperty("dark", out var dk) && dk.ValueKind == JsonValueKind.True);
                }
                else if (request == "gameChoice")
                {
                    var root = JsonDocument.Parse(e.WebMessageAsJson).RootElement;
                    string exe = root.TryGetProperty("exe", out var x) && x.ValueKind == JsonValueKind.String ? x.GetString() ?? "" : "";
                    var (ok, message) = GamingRunner.SetGame(this, exe, root.TryGetProperty("measure", out var m) && m.ValueKind == JsonValueKind.True);
                    core.PostWebMessageAsJson(JsonSerializer.Serialize(new { kind = "gameResult", ok, message }));
                    string json = await Task.Run(AppData.BuildJson);
                    core.PostWebMessageAsJson(json);
                }
#if BUFF
                else if (BuffRunner.Handles(request))
                {
                    var (ok, message) = BuffRunner.Handle(this, request!, JsonDocument.Parse(e.WebMessageAsJson).RootElement);
                    if (message.Length > 0) core.PostWebMessageAsJson(JsonSerializer.Serialize(new { kind = "buffResult", ok, message }));
                    string json = await Task.Run(() => BuffData.BuildJson());
                    core.PostWebMessageAsJson(json);
                }
#endif
                else if (request == "saveReport")
                {
                    string text = await Task.Run(TesterReport.Build);
                    var result = TesterReport.Download(text, this);
                    core.PostWebMessageAsJson(result is { } r ? JsonSerializer.Serialize(new { kind = "reportResult", ok = r.Ok, message = r.Message })
                        : JsonSerializer.Serialize(new { kind = "reportResult", cancelled = true }));
                }
                else if (request == "openReport") TesterReport.OpenLast();
                else if (request == "scanStart") _scan.Start();
                else if (request == "scanStop") _scan.Stop();
                else if (request == "scanKeepGoing") _scan.KeepGoing();
                else if (request == "speedUpKeepGoing" && JsonDocument.Parse(e.WebMessageAsJson).RootElement.TryGetProperty("id", out var keepId) && keepId.TryGetInt64(out long keepUpdate))
                {
                    try { RigDiff.Core.SpeedUp.AskKeepGoing(keepUpdate); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    core.PostWebMessageAsJson(AppData.BuildJson());
                }
                else if (request == "getScan") core.PostWebMessageAsJson(_scan.State);
                else if (request == "getHeadsUp")
                {
                    string json = await Task.Run(HeadsUpData.BuildJson);
                    core.PostWebMessageAsJson(json);
                }
                else if (request == "openCoffee") Coffee.Open(); // one fixed address, only on a click
                else if (request == "openSource")
                {
                    // Opens a heads-up's source in the person's own browser, when they click it.
                    // Only the sources in Diff's list: the page can't open anything else.
                    string? url = null;
                    try { url = JsonDocument.Parse(e.WebMessageAsJson).RootElement.GetProperty("url").GetString(); }
                    catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { }
                    if (url is not null && RigDiff.Core.HeadsUp.SourceUrls.Contains(url))
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
                }
            };

            core.Navigate($"https://{Host}/index.html");
        }
    }
}
