# Implementation status

Last updated: 2026-11-13 (milestone M0, in progress).

Status values: `NOT STARTED` / `IN PROGRESS` / `BUILT UNTESTED` / `TESTED ON WINDOWS` / `VERIFIED` / `BLOCKED`. What each requires: `docs/TEST_MATRIX.md`, section 3.
`BUILT UNTESTED` is never `VERIFIED`.

**No Windows build, no GitHub Actions run and no interactive Windows test has happened.** Nothing here is `BUILT UNTESTED` or higher for that reason. Everything that was run, was run on one macOS machine.

## Milestone M0 gate

| Gate item (master prompt) | State |
| :--- | :--- |
| Upstream Files adopted with history, notices and a pinned commit | done and verified locally (below) |
| The baseline compiles on Windows CI | **NOT MET**: the workflow is written and lint-clean, never run |
| A demonstrably testable artifact, or a documented signing/distribution blocker | **NOT MET**: packaging is written and tested on synthetic input only; the signing path is documented |
| An explorer smoke test on Windows before core behavior is modified | **NOT MET**: no Windows test has happened |
| Architecture and RDP blockers are recorded | **PARTIAL**: architecture is documented from code reading; RDP research and the experiment plan are written, no experiment has run |

M0 must not be declared complete until the first four items are met by observed evidence. None of them can be done from the macOS development machine: they need a GitHub repository
pushed by the owner, a Windows runner, and an authorized Windows device (`docs/NEXT_TASK.md`).

**Owner override of the order (2026-11-13).** The owner declined a CI run for now and instructed the agent to keep building and to test on a Windows PC when the application is done (`docs/NEXT_TASK.md`, "Owner decisions"). M1 and later slices therefore start
before the gate is met. That changes the order, not the gate: M0 stays `IN PROGRESS`, and everything written under the override that touches WinUI or Windows is `UNCOMPILED` until a CI run has built it (never above `IN PROGRESS` in the table below until then).

## Modules

| Module | Status | Evidence and limits |
| :--- | :--- | :--- |
| Upstream adoption (`files-community/Files` at `f6f35e7`) | VERIFIED (locally) | merge commit `aae9deae8`, tag `upstream-baseline-f6f35e7`; the owner's ZIP was compared with the pinned commit: 2446 of 2446 files identical by raw blob SHA-1. At HEAD no upstream file is modified, deleted or renamed (`UPSTREAM.md`) |
| Windows build workflow (`windows-build.yml`) | IN PROGRESS | `actionlint` clean; a deliberately broken copy was rejected; **never executed** |
| Repository checks workflow | IN PROGRESS | same checks pass locally, including the step that runs the XAML text check for FilenQ's pages (added with the Hosts tab; `actionlint` clean); never executed on GitHub |
| FilenQ libraries workflow (`filenq-ci.yml`) | IN PROGRESS | `actionlint` and `shellcheck` clean; the Linux sequence was reproduced locally on macOS (below); **never executed on GitHub, no Linux or Windows run** |
| Documentation references workflow | IN PROGRESS | `actionlint` clean; the script it runs passes locally; never executed on GitHub |
| MSIX packaging with an ephemeral certificate | IN PROGRESS | tested on synthetic input only |
| Tester installer (`Install-FilenQTest.ps1`) | IN PROGRESS | logic tested on macOS; the Windows cmdlets never ran |
| Native C++ helpers job | NOT STARTED | optional job written, never run, deliberately not packaged |
| `FilenQ.Connections`: SSH tunnel and host-key policy | IN PROGRESS | library, 58 of 58 tests on macOS against a real `sshd` at the last run; **no UI, never built on Windows or Linux**. One test turned out to depend on a capacity limit of SSH.NET's forward and now opens six connections (`docs/KNOWN_LIMITATIONS.md`, D5) |
| `FilenQ.Sql.PostgreSql`: TLS-verified session, bounded results | IN PROGRESS | library, 48 of 48 tests on macOS against a real PostgreSQL through a real tunnel; **no UI, never built on Windows or Linux** |
| `FilenQ.Profiles`: host profiles, secret references, versioned store, host list query | IN PROGRESS | library, 249 test results (139 methods, 13 of them the shared secret store contract, 16 the `HostListQuery` tests) on macOS against the local file system, all passed; six deliberately introduced defects of the store (non-atomic write, missing lock, missing version check, writing over an unreadable file, a logged profile name, secrets left behind) were each caught by the tests written for them, and of thirteen defects introduced into `HostListQuery` ten were caught at once, two went unnoticed until the tests were sharpened and then were caught, and one was an equivalent change (`docs/TEST_MATRIX.md`, section 2). **No UI, no Windows secret store (only an in-memory one for tests), the legacy SSH flags are stored and read by nothing, never built or run on Windows or Linux**; its guarantees on disk are argued more than shown (`docs/KNOWN_LIMITATIONS.md`, D6) |
| `FilenQ.Secrets.Windows`: secret store on the Windows Credential Manager (ADR-002, provisional) | IN PROGRESS | library, 53 test results on macOS: 36 passed, **17 not executed on purpose** (they use the real Credential Manager and report themselves inconclusive off Windows), 0 failed; eleven deliberately introduced defects of the store logic were caught. **Every call into the real Windows API is untested; nothing here ran on Windows or on a CI runner; not connected to any UI** (`docs/KNOWN_LIMITATIONS.md`, D7) |
| Upstream characterization tests | IN PROGRESS | 11 of 11 on macOS (fake FTP servers and source tripwires) |
| Tunnel capacity measurement (`filenq/spikes/FilenQ.Tunnel.Capacity`) | IN PROGRESS | a measurement tool, not a test; it measures the local forward of SSH.NET or of the candidate Tmds.Ssh. Four runs of SSH.NET's forward (`docs/generated/tunnel-capacity-macos-arm64.txt`) and seven runs of both libraries (`docs/generated/forward-library-comparison-macos-arm64.txt`) on macOS arm64; **never run on Windows or Linux** (it needs `sshd`); the finding is open (`docs/KNOWN_LIMITATIONS.md`, D5 and E8) |
| NativeAOT probe | IN PROGRESS | publish and warning gate passed on macOS arm64 only, for the code paths the probe reaches |
| Script tooling: package license report, license-header statistics, documentation reference gate, CI harness | IN PROGRESS | 301 harness assertions pass on macOS; in mutation checks the harness caught every deliberately introduced defect in the package license script (5 of 5), the reference checker (8 of 8, plus the dropped default scope), the header statistics script (15 of 15) and the fixture generator (24 of 24), see `docs/TEST_MATRIX.md` |
| Synthetic performance fixtures (`scripts/perf/New-SyntheticFixture.ps1`) | IN PROGRESS | deterministic generator and verifier for four layouts; the manifest digests are recorded in `docs/PERFORMANCE_BUDGET.md`; **never run on Windows or in Windows PowerShell 5.1**; no performance measurement exists |
| Documentation set | IN PROGRESS | all fourteen documents of master prompt M0-D exist; the performance document defines a method and contains no measurement; the others are bounded by what is listed under "Not verified" |
| Semantic check of the `Files.App` C# on macOS (`scripts/dev/Invoke-SemanticCheck.ps1`) | IN PROGRESS | a development aid, not a product feature and not a Windows build. On the unmodified tree it finds the 723 errors that missing XAML-generated members cause (the tracked baseline) and nothing else; a mutation test with four injected errors found all four. It compiles no `.xaml`; since the Hosts tab it also runs `scripts/dev/Test-FilenQXaml.ps1`, a text-level check of FilenQ's own XAML (event handlers, `x:Bind` paths against the C# types, resource keys, no `{Binding}`; 13 of 13 deliberate defects caught; an earlier round of nine had found one gap, since closed). Limits in `docs/KNOWN_LIMITATIONS.md`, A9 and B9 |
| A tab that is not an explorer, and the Hosts tab (`src/Files.App/Workspace`; six upstream-owned files edited, `UPSTREAM.md`) | IN PROGRESS, **UNCOMPILED on Windows, UNTESTED** | written after the owner's instruction to build now. Evidence is macOS only: the semantic check reports 0 new diagnostics against the baseline (its first run found one real warning, CsWinRT1028, fixed), the XAML text check passes, and the logic that could be moved out of the user interface is `HostListQuery` with 28 test results. **Not shown:** that the XAML compiles, that the page starts, that a Hosts tab survives restart, tear-off or a tab switch, that the explorer is unchanged, keyboard use, screen reader names, performance. Known behavior while a Hosts tab is selected: `docs/KNOWN_LIMITATIONS.md`, F1 to F6 |
| Workspace tiles (four panels on one screen) | NOT STARTED | design only (`docs/ARCHITECTURE.md`, 2.5); the explorer-in-a-tile question is open |
| RDP embedding | NOT STARTED | research and a nine-step experiment plan (`docs/rdp-embedding-feasibility.md`). **Feasibility is not established.** The product feature is BLOCKED until the experiments have results |
| SFTP, terminal, MSSQL, monitoring, network tools, explorer enhancements | NOT STARTED | later milestones (`docs/IMPLEMENTATION_ROADMAP.md`) |

## Windows CI verification

None. No workflow has run on GitHub: the repository has no remote other than the upstream one, whose push URL is disabled. No Windows device has been used.

## What was run (all on macOS arm64, .NET SDK 10.0.404, PowerShell 7.7.0, 2026-11-13)

The complete list with commands and counts is `docs/TEST_MATRIX.md`, section 2. In short: restore (locked), build with warnings as errors, NativeAOT publish and its warning gate, five test projects
(58 + 48 + 11 + 221, none skipped, and 36 passed with 17 not executed in the Windows-only secret store tests; integration and probe required), the result gates (106 of 106, 11 of 11 and 221 of 221 executed, and the strict gate refusing the 17 not executed tests as the Windows job will), lock files unchanged, the CI harness (301 assertions), the PowerShell syntax gate, `actionlint` on four workflows,
the documentation reference gate (all references resolve; the number it prints changes with every documentation edit and is not kept here), and compile attempts of six upstream projects on macOS (three libraries compiled, the three projects that need the XAML compiler or `cswinrt.exe` could not run it).
**The first complete run of the library sequence at the end of the session failed**: one tunnel test, with twenty simultaneous connections, was reset (`docs/TEST_MATRIX.md`, "A failed run"). The cause was measured (a capacity limit of the SSH.NET forward, `docs/KNOWN_LIMITATIONS.md`, D5), the test now opens six connections, and the sequence then passed (58 + 48 + 11). Both integration suites were then run five times each while 12 busy processes loaded the machine, without a failure (`docs/TEST_MATRIX.md`, same section). The capacity tool was then extended to measure Tmds.Ssh's forward and run on both libraries (seven runs; `docs/TEST_MATRIX.md`, "Tmds.Ssh measured with the capacity tool"). The whole library sequence was run once more on a clean tree at `2876020cb` and passed (58 + 48 + 11, none skipped, 0 warnings, lock files unchanged; `docs/TEST_MATRIX.md`, "A failed run", last row of the table). The semantic check of the `Files.App` C# was then built and run (`docs/TEST_MATRIX.md`, "The semantic check of `Files.App`"). The host profile library was then written, its first test run found a real defect (a `TryParse` that left a half-parsed value in its `out` parameter), six defects were introduced on purpose and caught, and the whole sequence passed with the fourth test project (`docs/TEST_MATRIX.md`, "The profile library"). The Windows secret store was then written against Microsoft's documentation of the credential API; its logic and the layout of its native structure are tested on macOS, eleven defects were introduced on purpose and caught, and the whole sequence passed with the fifth test project (`docs/TEST_MATRIX.md`, "The Windows secret store"). The tab kind registry and the Hosts tab were then written (`docs/TEST_MATRIX.md`, "The workspace tab and the Hosts tab"): the semantic check and the XAML check ran after every group of changes, the logic of the host list moved into `FilenQ.Profiles` and was tested (`FilenQ.Profiles.Tests` now 249 of 249, the library solution builds with 0 warnings and its locked restore leaves the lock files unchanged); the other test projects were not run again for this slice, because nothing they cover changed.

## Not verified

* Everything about WinUI, MSIX, the installer, the explorer and the packaging scripts on Windows.
* Every `path:line` citation in the documents was read by hand against the code; the gate only proves that the lines exist. A reading error is possible and has happened (it was caught and fixed during review).
* The web sources behind `docs/rdp-embedding-feasibility.md` were read once on 2026-11-13; their community statements are not results.
* How one SSH tunnel behaves under many simultaneous connections on Windows and Linux, and with real PostgreSQL traffic (`docs/KNOWN_LIMITATIONS.md`, D5). Only a Mac was measured.
* The license texts listed in `docs/KNOWN_LIMITATIONS.md`, E7, and every legal reading in `docs/LICENSING.md` (nobody with legal training has reviewed it).

## Known limitations

`docs/KNOWN_LIMITATIONS.md` is the single list.

## Local commits (not pushed)

Nothing has been pushed anywhere. Order, oldest first: `4cf19ddb3` (starter kit), `aae9deae8` (upstream adoption), `64668cefa` (Windows build workflow), `0aa4140f7` and `b68ae999d` (SSH tunnel, PostgreSQL),
`eef7e4f28` and `e9e2148f4` (NativeAOT probe), `d49b587a1` (CI gates), `aeef0111e` (FilenQ libraries workflow), `668e52c3e` (upstream FTP characterization), `7765efa56` (NativeAOT rationale),
`c327fea57` (license report and documentation reference gates), `d5d465733` (documentation set), `08c255a34` (license-header statistics), `f34f7a548` (fixture generator), `843d938bf` (tunnel capacity tool, six-connection test), `fb434e79c` (the tool measures Tmds.Ssh as well), then the documentation commits between and after them (`git log`). Under the owner's override of 2026-11-13: `998b9c139` (the owner's decisions recorded), `3752421ae` (semantic check), `6a229ff29` (profile library), `5812a3401` (Windows secret store), `f57b480e5` (host list query) and `45b5d1536` (tab kind registry and the Hosts tab, UNCOMPILED on Windows).
