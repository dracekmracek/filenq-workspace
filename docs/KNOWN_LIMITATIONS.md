# Known limitations

Last updated: 2026-11-13 (milestone M0, in progress).

Every entry says what is not true yet, where the evidence is, and what would remove the limitation. An entry is removed only when the evidence that removes it has been recorded, not when the work is believed done.

## A. Verification gaps

| Id | Limitation | Evidence | Removed by |
| :-: | :--- | :--- | :--- |
| A1 | **No Windows build, CI run or interactive test has ever happened.** Every statement about WinUI, packaging, the installer and the explorer is read from source or written without running | `docs/IMPLEMENTATION_STATUS.md` | the first Windows run reported by the owner (`docs/NEXT_TASK.md`) |
| A2 | The FilenQ libraries were built and tested on **macOS arm64 only**. The Linux and Windows jobs exist and have never run on GitHub | `.github/workflows/filenq-ci.yml`; `docs/TEST_MATRIX.md` | a recorded run of that workflow |
| A3 | The sshd and PostgreSQL test fixtures are not ported to Windows, so no server-based test runs there even when the workflow does | `.github/workflows/filenq-ci.yml` (header comment) | porting the fixtures |
| A4 | NativeAOT was exercised on macOS arm64 only, and only for the code the probe reaches (not SFTP, not shell channels, not keyboard-interactive authentication) | `filenq/spikes/FilenQ.NativeAot.Probe` | probes for those paths on Windows and Linux |
| A5 | Windows-only script paths (certificate store, `Add-AppxPackage`, the platform guard in the tool locator) were never executed | `docs/WINDOWS_BUILD_AND_TEST.md` | the Windows run |
| A6 | The documentation reference gate checks that a cited file and line range **exist**, not that the line says what the document claims. Citations are checked by reading them, and a wrong line number passes the gate | `scripts/ci/Test-DocReferences.ps1` | a reviewer, or a stronger gate; nothing removes this entirely |
| A7 | Upstream's licensing was not legally assessed, and three findings need attention: 18 files with a .NET Foundation header are copies of Windows Community Toolkit 7.x controls, for which the upstream notice file has the right license text but names another repository; `PreviewHandler.cs` credits an MIT project (`GeeLaw/PreviewHost`) that the notice file does not list; 59 files have no header (two belong to the toolkit controls, the others were traced through git history only, and code copied without a credit cannot be found) | `docs/LICENSING.md`, section 3 and items L8, L9; counts reproducible with `scripts/ci/Get-LicenseHeaderStats.ps1` | legal review (L2), a correct notice file (L7), a decision on L9 |
| A8 | Every script ran in **PowerShell 7.7.0 on macOS** only. The tester installer, the CI helpers and the fixture generator are written for Windows PowerShell 5.1 and a gate checks their syntax, but none has run in 5.1. The `pwsh` version on the runner images is not pinned or observed, and one version-dependent behavior (`@()` on a `List[object]`) has already been met | `docs/TEST_MATRIX.md`, sections 2 and 4 | a recorded CI run and a run on an authorized Windows device (the fixture check is step 6 of `docs/NEXT_TASK.md`) |

## B. Inherited from upstream Files

| Id | Limitation | Evidence | Removed by |
| :-: | :--- | :--- | :--- |
| B1 | FTP sends credentials unencrypted and never requests TLS; FTP credentials are held in a static in-memory dictionary; there is no SFTP | `docs/SECURITY_MODEL.md`, F1 and F2 | a FilenQ remote provider with explicit encryption (not started) |
| B2 | Permission (ACL) editing is switched off in the upstream UI, and its Security page saves nothing | `docs/SECURITY_MODEL.md`, F5 | FilenQ's own permission editor (not started) |
| B3 | "Open terminal" starts an external terminal; there is no embedded terminal | `docs/ARCHITECTURE.md`, 1.5 | M3 |
| B4 | Upstream has no unit-test project. Its automated tests are 13 Appium interaction tests (`tests/Files.InteractionTests`, 7 classes); `tests/Files.App.UITests` is a WinUI host application that contains no test method | counted from the sources | FilenQ tests added with each feature |
| B5 | Upstream pins a non-default garbage-collector build (`PublishWithSatoriGC`) and a preview Windows SDK projection package | `src/Files.App/Files.App.csproj:4`, `Directory.Build.props:9` | evaluation during the dependency review (not started) |
| B6 | Upstream's native-window preview depends on a Windows App SDK API marked experimental | `src/Files.App/ViewModels/UserControls/Previews/ShellPreviewViewModel.cs:25` | Microsoft stabilizing it, or a replacement |
| B7 | Crash reporting (Sentry) is initialized in every non-`Dev` build | `docs/SECURITY_MODEL.md`, F3 | removal or hard disabling before any non-`Dev` identity |
| B8 | The tracked `7z.dll` (7-Zip 25.01), `7z64.dll` and `7zArm64.dll` (both 26.00) are byte-identical to official releases but come from two different ones, which nothing in the repository documents; upstream's notice file does not cover the ZSTD and XXH64 license components of those binaries and is out of date | `docs/LICENSING.md`, sections 5 and 6 | a notice generated from the installers' `License.txt` (L7); deciding whether the version mix is intended |

## C. Properties of the Windows test package

| Id | Limitation | Evidence | Removed by |
| :-: | :--- | :--- | :--- |
| C1 | It keeps upstream's `Dev` identity (`FilesDev`, `CN=Files`) because the upstream interaction tests hard-code it | `docs/WINDOWS_BUILD_AND_TEST.md` | a FilenQ identity (needs the branding decision) |
| C2 | It is signed with a certificate created for the run: acceptable on authorized test devices only, not for distribution | `docs/WINDOWS_BUILD_AND_TEST.md` | real code signing (M8) |
| C3 | It deliberately omits the native Launcher, Open dialog and Save dialog helpers, so "default file manager" and "replace the Open/Save dialog" do not work in it and must not be used | `docs/WINDOWS_BUILD_AND_TEST.md` | building and packaging those helpers, once the baseline works |

## D. Libraries written so far

| Id | Limitation | Evidence | Removed by |
| :-: | :--- | :--- | :--- |
| D1 | They are not connected to any user interface; nothing in the application can start a tunnel or a SQL session | `docs/IMPLEMENTATION_STATUS.md` | M1 and later |
| D2 | `PostgreSqlTlsTrust.SystemStore` has no positive-path test and, through Npgsql, can have its trust anchors replaced by `PGSSLROOTCERT` or `~/.postgresql/root.crt` | `docs/SECURITY_MODEL.md`, F6 | a test with a real chain in the system store, and an explicit decision about environment overrides |
| D3 | The read-only session mode is a convenience, not a security boundary | `docs/SECURITY_MODEL.md`, section 3 | the server-side role used for the connection |
| D4 | MSSQL, SFTP, terminal, RDP, monitoring and network tools do not exist | `docs/FEATURE_MATRIX.md` | M2 to M6 |
| D5 | **One SSH tunnel does not serve many simultaneous connections well.** SSH.NET's local forward listens with a backlog of five and keeps each open connection on a thread-pool thread (read in `ForwardedPortLocal.cs` and `ChannelDirectTcpip.cs` of release 2026.0.0 on GitHub; the package was not decompiled). Measured on macOS arm64 with 10 processors, one process per run, sample sizes of five rounds. Default pool: of 30 connections held open one after another, the first 10 answered in at most 5 ms and each of the other 20 needed 502 to 1005 ms (one more pool thread per step of about half a second); bursts of 12 and 20 lost nothing but a round sometimes took 1.2 to 2.0 s; bursts of 40 and 80 lost connections (`SocketException` on connect, `IOException` while reading) in 1 and in 4 of 5 rounds (11 of 200 and 68 of 400 connections). Pool minimum raised to 256: no slow connection, bursts up to 40 lost nothing in this series and a burst of 80 lost 4 of 400; another series lost 14 of 40 in one round, so a raised minimum does not remove the limit on bursts; the backlog of five is the likely cause. One full run of the tunnel tests failed once with this symptom, and the same test with twenty connections failed in 16 of 30 runs on a loaded machine (`docs/TEST_MATRIX.md`, "A failed run"); it now opens six connections. **Not measured:** Windows, Linux, fewer processors, real PostgreSQL traffic. A host application that expects many connections should raise the pool's minimum thread count (this library does not change process-wide settings; the effect was measured with the tool, not in an application) | `docs/generated/tunnel-capacity-macos-arm64.txt`; `filenq/spikes/FilenQ.Tunnel.Capacity`; the remarks of `filenq/src/FilenQ.Connections/Ssh/SshTunnel.cs` | a decision under E8, then a measurement on Windows showing that the chosen approach serves the number of connections the product expects without failures |

## E. Decisions and measurements that do not exist yet

| Id | Limitation | Evidence | Removed by |
| :-: | :--- | :--- | :--- |
| E1 | No license has been chosen for FilenQ-authored files, no legal review has been done, and no name or trademark search for "FilenQ" has been done | `docs/LICENSING.md`, items L1, L2, L6 | the owner |
| E2 | No credential store has been chosen | `docs/SECURITY_MODEL.md`, F2 | an ADR before the first persisted secret |
| E3 | No performance number exists for the upstream baseline or for FilenQ on Windows. The only measurement is the capacity of one SSH tunnel on a Mac (D5) | `docs/PERFORMANCE_BUDGET.md` | measurements on Windows hardware |
| E4 | RDP embedding is not shown to be possible; the plan to find out is written, no experiment ran | `docs/rdp-embedding-feasibility.md` | the spike |
| E5 | The tab-host and workspace design is unvalidated; it needs a Windows compile | `docs/ARCHITECTURE.md`, 2.5 | the spike |
| E6 | The framework decision is provisional | `docs/DECISIONS/ADR-001-framework.md` | the confirmation criteria listed there |
| E7 | Some license texts were not read: the LGPL-2.1 text that governs TagLibSharp, the MPL-1.1 text of UTF.Unknown, the terms of the WebView2 runtime, and the 45 packages that only declare MIT. The Windows App SDK, WebView2, libgit2, LibGit2Sharp, CsWinRT, OwlCore.Storage, Npgsql (PostgreSQL license), SevenZipSharp (LGPL-3.0) and Windows SDK build-tool texts were read in full, and Win2D's package license (a dead EULA link) cannot be read | `docs/LICENSING.md`, sections 4, 4.1, 4.2 and 7, item L4 | reading them |
| E8 | The SSH library for forwarding, SFTP and terminals is not decided. `SSH.NET` has the forwarding limits of D5, and its SFTP and shell behavior (streaming, cancellation, resume) was not examined. `Tmds.Ssh` (MIT, asynchronous, 31 releases up to 0.26.0, so pre-1.0) is a candidate that was **read in its documentation on 2026-11-13 and never run**: that documentation lists forwarding, SFTP, jump hosts, an SSH agent and `known_hosts`, but only modern algorithms (no `ssh-rsa` SHA-1 signatures, no finite-field Diffie-Hellman, AEAD transport ciphers only) and only OpenSSH-format private keys, so it cannot reach old servers and appliances the way PuTTY and WinSCP can, and it does not read PuTTY keys | `docs/TECH_STACK.md`, section 4; `https://tmds.github.io/Tmds.Ssh/` | the owner's answer on legacy servers, then a spike with the same measurement tool |
