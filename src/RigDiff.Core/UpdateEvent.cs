namespace RigDiff.Core;

public enum UpdateKind { Windows, Driver, StoreApp, DesktopApp, Firmware }

/// <summary>One update, from any source, in the same shape so they can be shown as one timeline.</summary>
/// <param name="HasTime">False when Windows only recorded the day (installed-programs list).</param>
/// <param name="FromVersion">Version before the update; null if Windows didn't record it (or it's a first install).</param>
/// <param name="ToVersion">Version after the update; null when not applicable (e.g. a Windows update).</param>
/// <param name="FromUnknown">True when there may have been an earlier version that Windows didn't record.</param>
/// <param name="Attempts">For failed installs that Windows kept retrying: how many attempts (When = the latest).</param>
/// <param name="FirstAttempt">For repeated failed installs: when the first attempt was.</param>
/// <param name="Package">Store apps: the package name (e.g. "Microsoft.YourPhone"), which Windows' history uses for the app.</param>
public sealed record UpdateEvent(
    DateTime When,
    bool HasTime,
    UpdateKind Kind,
    string Name,
    string? FromVersion,
    string? ToVersion,
    bool Succeeded,
    bool FromUnknown = false,
    int Attempts = 1,
    DateTime? FirstAttempt = null,
    string? Package = null);
