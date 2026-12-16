namespace RigDiff.Core;

/// <summary>Every update in a period, newest first, plus the frequent small ones that are counted rather than listed.</summary>
/// <param name="Problems">Sources that couldn't be read, in plain words (shown to the user, never hidden).</param>
public sealed record UpdateTimelineResult(
    IReadOnlyList<UpdateEvent> Updates,
    int DefenderDefinitionCount,
    DateTime? DefenderLatest,
    int StoreFrameworkUpdates,
    IReadOnlyList<string> Problems);

/// <summary>
/// One timeline of all updates: Windows, drivers, Store apps and desktop apps. Read-only.
/// Each source is read on its own; if one fails, the others still show and the problem is reported.
/// </summary>
public static class UpdateTimeline
{
    public static UpdateTimelineResult Get(DateTime since)
    {
        var updates = new List<UpdateEvent>();
        var problems = new List<string>();
        int defenderCount = 0, frameworks = 0;
        DateTime? defenderLatest = null;

        WindowsUpdateSummary? windows = null;
        try
        {
            windows = UpdateHistory.GetWindowsUpdates(since);
            updates.AddRange(windows.Updates.Where(u => !u.IsStoreApp)
                .Select(u => new UpdateEvent(u.When, true, UpdateKind.Windows, u.Title, null, null, u.Succeeded)));
            defenderCount = windows.DefenderDefinitionCount;
            defenderLatest = windows.DefenderLatest;
        }
        catch (Exception e) { problems.Add($"Windows Update history: {e.Message}"); }

        try
        {
            updates.AddRange(DriverHistory.GetDriverChanges(since).Select(c => new UpdateEvent(
                c.When, true, UpdateKind.Driver, c.DeviceName,
                c.PreviousFriendlyVersion ?? c.PreviousVersion, c.FriendlyVersion ?? c.Version, c.Succeeded,
                FromUnknown: c.PreviousVersion is null)));
        }
        catch (Exception e) { problems.Add($"driver install log: {e.Message}"); }

        try
        {
            updates.AddRange(FirmwareReader.History(since)); // BIOS updates (from Windows' security-chip records)
        }
        catch (Exception e) { problems.Add($"BIOS history: {e.Message}"); }

        // Store apps: Windows' app-install log has names and versions, but only goes back a few weeks.
        // For older days, use the Windows Update records (they name the app but not its version).
        DateTime? storeLogStart = null;
        try
        {
            var store = StoreAppHistory.Get(since);
            updates.AddRange(store.Apps);
            frameworks = store.FrameworkUpdates;
            storeLogStart = store.CoveredSince ?? DateTime.MaxValue;
        }
        catch (Exception e) { problems.Add($"Store app install log: {e.Message}"); }

        if (windows is not null)
        {
            var older = windows.Updates.Where(u => u.IsStoreApp && (storeLogStart is null || u.When < storeLogStart));
            foreach (var group in older.GroupBy(u => (u.Title.ToLowerInvariant(), u.When.Date, u.Succeeded)))
            {
                var u = group.OrderByDescending(x => x.When).First();
                updates.Add(new UpdateEvent(u.When, true, UpdateKind.StoreApp, StoreAppHistory.DisplayNameFor(u.Title),
                    null, null, u.Succeeded, FromUnknown: true, Package: u.Title));
            }
        }

        try
        {
            // Driver packages (e.g. "NVIDIA Graphics Driver 621.40") also appear in the installed-programs list.
            // If a driver change on the same day has the same version, the driver line already says it.
            var drivers = updates.Where(u => u.Kind == UpdateKind.Driver).ToList();
            updates.AddRange(DesktopAppHistory.Get(since).Where(app => !drivers.Any(d =>
                d.When.Date == app.When.Date && d.ToVersion is not null && d.ToVersion == app.ToVersion)));
        }
        catch (Exception e) { problems.Add($"installed-programs list: {e.Message}"); }

        return new UpdateTimelineResult(
            updates.OrderByDescending(u => u.When.Date).ThenByDescending(u => u.HasTime).ThenByDescending(u => u.When).ToList(),
            defenderCount, defenderLatest, frameworks, problems);
    }
}
