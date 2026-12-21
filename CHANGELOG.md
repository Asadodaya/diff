# What changed

## 0.3.19 (Dec 22, 2026)
**If you play online games, please install this version.**

- **Games with anti-cheat are never measured.** There's no switch for it any more, and an earlier yes no longer counts. Offline and campaign games can still be measured, after your yes.
- **Diff no longer opens a game's process.** While waiting for a game to close, earlier versions kept the game's process open with nearly full access rights. Those rights were never used to read or change anything, but Diff shouldn't hold them. It now looks at Windows' own list of running programs instead, once every 10 seconds.
- **Moment by moment:** for a measured game, a timeline of when the slow frames came in each session.

**Windows warning:** this setup isn't code-signed yet, so Windows SmartScreen may say "Windows protected your PC". Choose **More info**, check the app is *Diff-Setup-0.3.19.exe*, then **Run anyway**. If Smart App Control is on, Windows blocks Diff until it's signed; please keep Smart App Control on and wait for the signed version.

## 0.3.18 (Dec 21, 2026)
**If you installed 0.3.17, please install this version.** In 0.3.17, Diff's background service couldn't start (a file in the setup was an older copy), so new updates weren't checked, and on some PCs the Diff window didn't open.

- **Fixed:** the background service starts again, and the setup is now checked for this before it's built.
- **If Diff can't open, it now says so:** a "Diff couldn't open" box explains what went wrong, instead of nothing happening. If WebView2 (the part of Windows that draws Diff's window) is missing, it says what to install.
- **Diff has its own icon:** on the desktop shortcut, Start, the taskbar and the setup.
- **The version is shown** at the bottom of the sidebar.
- Safer reading of the two settings files any user can change: a file larger than 64 KB is ignored.

**Windows warning:** this setup isn't code-signed yet, so Windows SmartScreen may say "Windows protected your PC". Choose **More info**, check the app is *Diff-Setup-0.3.18.exe*, then **Run anyway**. Signing comes in a later version.

## 0.3.17 (Dec 17, 2026), first public beta
The first version anyone can download. Not signed yet, so Windows may warn before it runs (see below).

- **Every update, rated:** Windows updates, drivers, Store apps and desktop apps, each with a score and plain sentences.
- **Before · Now · Verdict** for each update: the 7 days before it, a close look in its first 2 hours (first look after 10 minutes), and a verdict after 7 days.
- **Test my rig:** 10 minutes of measuring every app; each update's page shows its own apps' part.
- **PC score** for the last 30 days, and what moved it.
- **Is your hardware held back?**, gaming frame rates per game and driver (only for games you said yes to), power and sleep.
- **Download your report:** one file, no names or serial numbers.
- Programs that close during a measurement (installers, updaters) now count.
- Buff: coming soon.
- Made by Asadodaya: shown quietly under the logo, and as the publisher in Settings > Apps.
- Diff's files no longer hold the folder they were built in.
- Built by GitHub from this repository's code, not on a personal PC.

**Windows warning:** this setup isn't code-signed yet, so Windows SmartScreen may say "Windows protected your PC". Choose **More info**, check the app is *Diff-Setup-0.3.17.exe*, then **Run anyway**. Signing comes in a later version.
