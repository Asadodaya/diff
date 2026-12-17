# Code signing policy

Diff's setup is **not code-signed yet**; signing is planned for a later version. Until then, Windows may say "Windows protected your PC" before the setup runs. Download Diff only from this repository's [releases](../../releases), and check the SHA-256 fingerprint in the release notes.

The rules below apply as soon as signing starts.

## What is signed
Only Diff's own setup and program files, built automatically by GitHub Actions from the source code in this repository ([release workflow](.github/workflows/release.yml)). Nothing is signed that was built on a personal PC. Libraries from other open-source projects that Diff includes are not signed with this certificate.

## Team roles
- **Committers and reviewers:** [Asadodaya](https://github.com/Asadodaya)
- **Approvers:** [Asadodaya](https://github.com/Asadodaya)

Every change from anyone else (a pull request) is reviewed by a team member before it is merged. Every release is approved by hand before it is signed. All team members use multi-factor authentication on GitHub.

## Privacy
This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it. Diff keeps what it measures on this PC; see the privacy notice shown during setup ([installer/legal/PRIVACY.txt](installer/legal/PRIVACY.txt)).

## What Diff changes on your PC
Setup tells you before installing: Diff adds its own background service (it reads Windows' records and measures; it changes no settings, drivers or programs) and starts its notifications at sign-in. Uninstalling from Settings > Apps removes both, and asks whether to delete Diff's records too.
