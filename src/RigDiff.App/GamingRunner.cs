using RigDiff.Core;

namespace RigDiff.App;

/// <summary>Diff's gaming score (founder, Dec 11, 2026: part of Diff, not Buff): the per-game yes, asked on the game's page.</summary>
internal static class GamingRunner
{
    /// <summary>
    /// The gaming score's per-game yes (founder, Dec 11, 2026): asked in Windows' own box; "No" is the default button.
    /// A game with anti-cheat is refused, without asking (founder, Dec 22, 2026).
    /// </summary>
    public static (bool Ok, string Message) SetGame(IWin32Window owner, string exe, bool measure)
    {
        if (!GameDetector.RecognizedGames().Contains(exe)) return (false, "That game isn't in Windows' list of games, so nothing was changed.");
        var choices = GamingChoices.Load();
        string name = GamingData.Pretty(exe);
        if (!measure)
        {
            choices.Games[exe] = GamingChoices.Off;
            if (!TrySave(choices)) return NotSaved;
            return (true, $"{name} won't be measured. Diff will measure nothing while it runs.");
        }
        if (GamingChoices.HasOwnAntiCheat(exe))
            return (false, $"Diff doesn't measure {name}: it has anti-cheat, or Diff can't check it for that.");
        string? acRunning = GamingChoices.AlwaysOnRunning();
        bool antiCheat = acRunning is not null;
        string text = $"Measure {name}'s frame rate and smoothness while you play?\n\n" +
            "Diff counts frames from outside the game, from Windows' own frame records (the same ones PresentMon and NVIDIA FrameView use). " +
            "Nothing is put into the game, nothing is read from it, and nothing is drawn over it. Diff writes nothing until the game closes.\n\n" +
            $"Diff never measures games with anti-cheat. It didn't find any in {name}, but it can't recognise every one: if you know this game has anti-cheat, choose No.";
        if (antiCheat)
            text += $"\n\nAnother game's anti-cheat ({acRunning}) runs on this PC. Tools that read these Windows records aren't known to cause bans, but nobody can promise that for every game " +
                    "and every anti-cheat. If you're not sure, choose No: Diff then measures nothing while it runs.";
        var answer = MessageBox.Show(owner, text + "\n\nYou can switch it off again at any time on the game's page in Diff.",
            antiCheat ? "Diff: measure while anti-cheat runs on this PC?" : "Diff: measure this game?",
            MessageBoxButtons.YesNo, antiCheat ? MessageBoxIcon.Warning : MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes) return (false, $"{name} won't be measured.");
        choices.Games[exe] = antiCheat ? GamingChoices.OnWithAntiCheat : GamingChoices.On;
        if (!TrySave(choices)) return NotSaved;
        return (true, $"{name} will be measured next time you play it (frame rate, 1% lows, stutters), from outside the game.");
    }

    private static (bool, string) NotSaved => (false, "Diff couldn't save that choice, so nothing was changed. Try again in a minute.");

    private static bool TrySave(GamingChoices c)
    {
        try { c.Save(); return true; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
