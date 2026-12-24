namespace RigDiff.App;

/// <summary>
/// The small coffee cup beside the version (founder, Dec 24, 2026: in Diff, very subtle, not on the website). Entirely optional and unlocks nothing.
/// Diff itself never goes online for it: a click opens the page in the person's own browser.
/// </summary>
internal static class Coffee
{
    /// <summary>The Buy Me a Coffee page. While it's empty, Diff doesn't show the cup at all.</summary>
    public static readonly string Url = "https://buymeacoffee.com/asadodaya";

    public static bool Ready => Url.StartsWith("https://buymeacoffee.com/", StringComparison.Ordinal);

    public static void Open()
    {
        if (Ready) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Url) { UseShellExecute = true });
    }
}
