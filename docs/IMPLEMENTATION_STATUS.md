# Implementation status

Last updated: 2026-11-13 (milestone M0, in progress).

Status values: `NOT STARTED` / `IN PROGRESS` / `BUILT UNTESTED` / `TESTED ON WINDOWS` / `VERIFIED` / `BLOCKED`.
`BUILT UNTESTED` is never `VERIFIED`. **No Windows CI run and no interactive Windows test has happened yet.**
Everything below that touches Windows is therefore `IN PROGRESS` at best.

## Milestone M0 gate

| Gate | State |
| :--- | :--- |
| Upstream Files adopted with history, license notices and pin | done locally (evidence below) |
| Baseline compiles on Windows CI | **NOT MET** (workflow authored, never run) |
| Baseline MSIX installs and launches on Windows | **NOT MET** (never run) |
| Feasibility spikes (tab host, RDP, SSH tunnel) | not started |
| Documentation set | partial |

M0 must not be declared complete, and later milestones must not start, until the first two rows are met by observed evidence.

## Modules

| Module | Status | Evidence / note |
| :--- | :--- | :--- |
| Upstream adoption (`files-community/Files` @ `f6f35e7`) | VERIFIED (locally) | merge commit `aae9deae8`, tag `upstream-baseline-f6f35e7`; 2446 of 2446 files byte-identical to the downloaded ZIP (raw blob SHA comparison) |
| Windows CI workflow (`windows-build.yml`) | IN PROGRESS | `actionlint` clean; deliberately broken copy rejected; **never executed on GitHub** |
| Linux checks workflow (`repository-checks.yml`) | IN PROGRESS | same script checks pass on macOS; **never executed on GitHub** |
| MSIX packaging with ephemeral self-signed certificate | IN PROGRESS | MSBuild flags copied from upstream CI; bundle/installer scripts tested only on synthetic input (macOS) |
| Tester installer (`Install-FilenQTest.ps1`) | IN PROGRESS | certificate/manifest logic tested on macOS; Windows cmdlets (`Add-AppxPackage`, cert store) **never executed** |
| Native C++ helpers in CI | NOT STARTED | optional job written; never executed; deliberately not packaged |
| Workspace tiles / tab host | NOT STARTED | design pending (M0-C1) |
| RDP embedding | NOT STARTED | research pending (M0-C2) |
| SFTP/SSH, terminal, PostgreSQL, MSSQL, monitoring | NOT STARTED | later milestones |

## Evidence log (what was actually run)

All on macOS (Apple Silicon) with project-local tools from `scripts/dev/bootstrap-tools.sh`
(.NET SDK 10.0.404, PowerShell 7.7.0, actionlint 1.7.12; all downloads checksum-verified).

| Command | Result |
| :--- | :--- |
| `scripts/dev/bootstrap-tools.sh all` | installed the three tools, all SHA-256/SHA-512 checks passed |
| `actionlint .github/workflows/windows-build.yml .github/workflows/repository-checks.yml` | exit 0 |
| `actionlint` on a copy with an unknown input, step id and job output | exit 1, all three reported |
| `pwsh scripts/ci/Test-PowerShellSyntax.ps1` | passed (9 files parse, ASCII only, 5.1-compatible subset) |
| `pwsh scripts/ci/tests/Test-CiScripts.ps1` | 107 assertions passed |
| publisher-id algorithm vs known Windows values (`CN=Files` = `ykqwq8d6ps0ag`, Microsoft Corporation = `8wekyb3d8bbwe`, Microsoft Windows = `cw5n1h2txyewy`) | all three match |
| `curl -I https://aka.ms/windowsappsdk/2.6/2.6.5/windowsappruntimeinstall-x64.exe` | HTTP 200 (redirects to download.microsoft.com) |
| `git ls-remote` for each pinned action tag | all six pinned SHAs are the tagged commits |

What these do **not** establish: that the solution restores, compiles, packages, signs, installs or runs on Windows.

## Known limitations (current)

* The Windows build has never run. Expect first-run failures that only the runner can reveal; see `WINDOWS_BUILD_AND_TEST.md` section 6.
* The test artifact keeps upstream's Dev identity (`FilesDev`, `CN=Files`) because upstream's UI tests hard-code it.
* The artifact is signed with an ephemeral self-signed certificate: acceptable for authorized test devices only.
* The artifact intentionally omits the native Launcher/OpenDialog/SaveDialog binaries (see `WINDOWS_BUILD_AND_TEST.md`), so the
  "default file manager" and "replace Open/Save dialog" features are non-functional in it and must not be used.
* FTP support in the baseline: no SFTP, credentials only in memory, FTPS enforcement not proven (static finding, needs a runtime test).
* No unit-test project exists upstream; only UI tests (Appium) exist.
* Upstream pins an experimental GC (Satori) and a preview Windows SDK projection package; both are risks recorded for the dependency audit.
