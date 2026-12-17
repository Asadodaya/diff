# Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org).

## What is signed
Only Diff's own setup and program files, built automatically by GitHub Actions from the source code in this repository ([release workflow](.github/workflows/release.yml)). Nothing is signed that was built on a personal PC. Libraries from other open-source projects that Diff includes are not signed with this certificate.

## Team roles
- **Committers and reviewers:** [Asadodaya](https://github.com/Asadodaya)
- **Approvers:** [Asadodaya](https://github.com/Asadodaya)

Every change from anyone else (a pull request) is reviewed by a team member before it is merged. Every release is approved by hand before it is signed. All team members use multi-factor authentication on GitHub and SignPath.

## Privacy
This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it. Diff keeps what it measures on this PC; see the privacy notice shown during setup ([installer/legal/PRIVACY.txt](installer/legal/PRIVACY.txt)).

## What Diff changes on your PC
Setup tells you before installing: Diff adds its own background service (it reads Windows' records and measures; it changes no settings, drivers or programs) and starts its notifications at sign-in. Uninstalling from Settings > Apps removes both, and asks whether to delete Diff's records too.
