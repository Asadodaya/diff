using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;

namespace RigDiff.Core;

/// <summary>
/// Whose per-user data RigDiff reads: Store apps, apps installed just for one person (e.g. Discord), and their
/// own start-up items. Normally that's whoever runs RigDiff. The background service runs as Windows' own
/// account (Local System), so it switches to the person signed in to the PC, reading their registry and
/// folders directly. Read-only; no username is stored (privacy rule).
/// </summary>
public sealed class UserContext
{
    /// <summary>The person's own registry (HKEY_CURRENT_USER for them).</summary>
    public required RegistryKey User { get; init; }

    /// <summary>The person's own "Classes" registry (where Store app details are kept).</summary>
    public required RegistryKey? Classes { get; init; }

    public required string LocalAppData { get; init; }
    public required string StartupFolder { get; init; }

    /// <summary>True when reading someone else's data on their behalf (the service).</summary>
    public bool IsSignedInUser { get; init; }

    /// <summary>The context every part of RigDiff uses. Default: whoever runs RigDiff.</summary>
    public static UserContext Current { get; set; } = ForThisProcess();

    public static UserContext ForThisProcess() => new()
    {
        User = Registry.CurrentUser,
        Classes = Registry.CurrentUser.OpenSubKey(@"Software\Classes"),
        LocalAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        StartupFolder = Environment.GetFolderPath(Environment.SpecialFolder.Startup),
    };

    /// <summary>The signed-in person's account name, in memory only, so it can be removed from anything stored (Privacy.Scrub).</summary>
    internal static string? SignedInName { get; private set; }

    public static bool RunningAsLocalSystem => WindowsIdentity.GetCurrent().User?.IsWellKnown(WellKnownSidType.LocalSystemSid) == true;

    /// <summary>
    /// The person signed in at the PC's screen, or null if nobody is (e.g. at the sign-in screen).
    /// Works from the service: their registry is open while they're signed in.
    /// </summary>
    public static UserContext? ForSignedInUser()
    {
        uint session = WTSGetActiveConsoleSessionId();
        if (session == 0xFFFFFFFF) return null;
        string? name = SessionText(session, 5 /* WTSUserName */);
        string? domain = SessionText(session, 7 /* WTSDomainName */);
        if (string.IsNullOrEmpty(name)) return null;
        SignedInName = name;

        string sid;
        try { sid = new NTAccount(domain ?? "", name).Translate(typeof(SecurityIdentifier)).Value; }
        catch (IdentityNotMappedException) { return null; }

        var user = Registry.Users.OpenSubKey(sid);
        if (user is null) return null; // their registry isn't open (not fully signed in)

        using var profileKey = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\{sid}");
        string profile = Environment.ExpandEnvironmentVariables(profileKey?.GetValue("ProfileImagePath") as string ?? "");
        if (profile.Length == 0) return null;

        // Their folders, as their own settings say (they may have moved them).
        using var shell = user.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders");
        string Folder(string valueName, string fallback)
        {
            string raw = shell?.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? fallback;
            string path = Environment.ExpandEnvironmentVariables(raw.Replace("%USERPROFILE%", profile, StringComparison.OrdinalIgnoreCase));
            // Never to another computer: the service would sign in there as this PC.
            return path.StartsWith(@"\\", StringComparison.Ordinal) ? Environment.ExpandEnvironmentVariables(fallback.Replace("%USERPROFILE%", profile)) : path;
        }

        return new UserContext
        {
            User = user,
            Classes = Registry.Users.OpenSubKey(sid + "_Classes"),
            LocalAppData = Folder("Local AppData", @"%USERPROFILE%\AppData\Local"),
            StartupFolder = Folder("Startup", @"%USERPROFILE%\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Startup"),
            IsSignedInUser = true,
        };
    }

    private static string? SessionText(uint session, int infoClass)
    {
        if (!WTSQuerySessionInformation(IntPtr.Zero, session, infoClass, out IntPtr buffer, out _)) return null;
        try { return Marshal.PtrToStringUni(buffer); }
        finally { WTSFreeMemory(buffer); }
    }

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSQuerySessionInformation(IntPtr server, uint sessionId, int infoClass, out IntPtr buffer, out int bytes);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);
}
