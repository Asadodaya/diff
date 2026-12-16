using System.Globalization;

namespace RigDiff.Core;

/// <summary>Plain-language descriptions of updates, shared by the commands and the background service.</summary>
public static class UpdateText
{
    private static string Day(DateTime d) => d.ToString("d MMM yyyy", CultureInfo.InvariantCulture);

    public static string KindLabel(UpdateKind kind) => kind switch
    {
        UpdateKind.Windows => "Windows",
        UpdateKind.Driver => "Driver",
        UpdateKind.StoreApp => "Store app",
        UpdateKind.Firmware => "BIOS",
        _ => "App",
    };

    public static string Describe(UpdateEvent u)
    {
        string name = Format.NameWithoutVersion(u.Name, u.ToVersion); // "NVIDIA USBC Driver 1.52" → "NVIDIA USBC Driver"
        string time = u.HasTime ? $" (at {u.When:HH:mm})" : "";
        if (u.Kind == UpdateKind.Windows)
            return u.Succeeded ? $"{name}{time}" : $"{name}: failed to install{time}";
        if (u.ToVersion is null) // Store app update known only from Windows Update's records
            return u.Succeeded
                ? $"{name}: updated{time}. Windows didn't record the versions."
                : $"{name}: failed to install an update{time}";
        if (!u.Succeeded && u.Attempts > 1)
        {
            DateTime first = u.FirstAttempt ?? u.When;
            string latest = first.Date == u.When.Date ? $"{u.When:HH:mm}" : $"{Day(u.When)} {u.When:HH:mm}";
            return $"{name}: Windows tried {u.Attempts} times to install version {u.ToVersion} and it failed each time " +
                   $"(first try {Day(first)}, latest {latest}). Windows keeps retrying on its own.";
        }
        if (!u.Succeeded)
            return $"{name}: failed to install {u.ToVersion}{time}";
        if (u.FromVersion is null)
            return u.HasTime
                ? $"{name}: now {u.ToVersion}{time}. Windows has no record of the version before."
                : $"{name}: installed or updated to {u.ToVersion} this day. Windows doesn't record the version before.";
        if (u.FromVersion == u.ToVersion)
            return $"{name}: reinstalled {u.ToVersion} (same version as before){time}";
        return $"{name}: updated from {u.FromVersion} to {u.ToVersion}{time}";
    }
}
