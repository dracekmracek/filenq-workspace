# Technology stack

Last updated: 2026-11-22 (milestone M0, in progress).

Evidence labels: **OBSERVED (code)** = read in a repository file at the cited line, **OBSERVED (run)** = a command that was executed (macOS only unless stated), **CANDIDATE** = an option that is
not decided and has not been tried. Nothing in this file has been built or run on Windows. Rationale for the framework choice: `docs/DECISIONS/ADR-001-framework.md`.

## 1. Upstream baseline (the explorer application)

| Item | Value | Where |
| :--- | :--- | :--- |
| .NET SDK | `10.0.403`, `rollForward: latestMajor`; test runner `Microsoft.Testing.Platform` | `global.json` |
| Target framework | `net10.0-windows10.0.26100.0` | `Directory.Build.props:6-7`, `:10` |
| Minimum Windows declared by upstream | `10.0.19041.0` (not verified at runtime by FilenQ) | `Directory.Build.props:8` |
| Windows SDK projection package | `10.0.26100.67-preview` (a preview package) | `Directory.Build.props:9` |
| Windows App SDK | `2.6.5` | `Directory.Packages.props:36` |
| Language | C# with `LangVersion` `preview`, nullable warnings as errors, strict Roslyn features | `Directory.Build.props:11-12`, `:18` |
| UI | WinUI 3 (`UseWinUI`), packaged as MSIX for `x86`, `x64`, `arm64` | `src/Files.App/Files.App.csproj:23`, `:29-32` |
| Publish mode | ReadyToRun composite for non-Debug; only the out-of-process server is NativeAOT | `src/Files.App/Files.App.csproj:39-41`, `src/Files.App.Server/Files.App.Server.csproj` |
| Garbage collector | a non-default build supplied by the `PublishWithSatoriGC` MSBuild SDK, version `10.0.15-satori.42242472690.2` | `src/Files.App/Files.App.csproj:4` |
| MVVM and UI helpers | `CommunityToolkit.Mvvm 8.4.2`, `CommunityToolkit.WinUI.*` `8.2.251219` | `Directory.Packages.props:11-20` |
| Win32 interop | `Microsoft.Windows.CsWin32 0.3.371` | `Directory.Packages.props:46` |
| FTP | `FluentFTP 55.1.0` (upstream's own FTP storage items, unchanged and unsafe by default: `docs/SECURITY_MODEL.md`, F1; FilenQ's own FTP library `FilenQ.Ftp` is in section 2) | `Directory.Packages.props:22` |
| Storage abstraction (limited use) | `OwlCore.Storage 0.15.1` | `Directory.Packages.props:31` |
| Local data | `Microsoft.Data.Sqlite.Core 11.0.0` | `Directory.Packages.props:25` |
| Crash reporting | `Sentry 6.12.1` (`docs/SECURITY_MODEL.md`, F3) | `Directory.Packages.props:32` |
| Other | `LibGit2Sharp 0.999.32`, `SevenZipSharp 1.0.3`, `TagLibSharp 2.3.0`, `Microsoft.Graphics.Win2D 1.4.0` | `Directory.Packages.props:23`, `:33`, `:41-42` |
| UI tests | Appium (`Appium.WebDriver 9.0.0`), MSTest `4.5.3` | `Directory.Packages.props:52-55` |

The full resolved closure (70 packages with their license declarations) is in `docs/generated/upstream-files-app-package-licenses.md`. Project structure, processes and seams: `docs/ARCHITECTURE.md`, Part 1.

## 2. FilenQ libraries (`filenq/`)

All target plain `net10.0` (`filenq/Directory.Build.props:14`), use central package management with lock files, NuGet audit in `all` mode and warnings as errors (`filenq/Directory.Build.props:18`, `:28-30`).
Built and tested on **macOS arm64 only**.

| Package | Version | Role | Where |
| :--- | :--- | :--- | :--- |
| `SSH.NET` | `2026.0.0` | SSH transport for the tunnel, SFTP and the terminal | `filenq/Directory.Packages.props:16` |
| `Npgsql` | `10.0.3` | PostgreSQL driver | `filenq/Directory.Packages.props:20` |
| `Microsoft.Extensions.Logging.Abstractions` | `11.0.0` | logging contract, same version upstream pins | `filenq/Directory.Packages.props:22` |
| `FluentFTP` | `55.1.0` | the FTP and FTPS client library of `FilenQ.Ftp`, driven only through that module (explicit TLS required by default, the certificate decided by the module, transfers that end when no data moves, a listing whose entries the session keeps only up to a limit but which the library reads completely first, `docs/KNOWN_LIMITATIONS.md`, N20; the module's tests also use it). It is not annotated for trimming or NativeAOT, so `FilenQ.Ftp` is not in the AOT probe and makes no AOT claim. No application project references `FilenQ.Ftp` yet. The same version is in the upstream characterization tests, which show how upstream's own FTP storage items use it | `filenq/Directory.Packages.props:37` |
| `MSTest.*`, `Microsoft.Testing.Extensions.TrxReport` | `4.5.3`, `2.5.3` | tests, same runner as upstream | `filenq/Directory.Packages.props:50-52` |

License identifiers for each package, and the transitive closure: `docs/LICENSING.md`, section 7. Modules: `filenq/src/FilenQ.Connections` (SSH connector, tunnel, host-key policy, key generation), `filenq/src/FilenQ.Sql.PostgreSql`
(TLS-verified PostgreSQL session with bounded results), `FilenQ.Sftp`, `FilenQ.Ftp` (an FTP or FTPS session on FluentFTP, the only package it adds), `FilenQ.Remote`, `FilenQ.Profiles`, `FilenQ.Secrets.Windows`, `FilenQ.Terminal` and `FilenQ.Terminal.Windows`, and `FilenQ.Databases` (a database connection from a saved host, directly or through an SSH server, and the logic of a SQL window; it adds no package: it uses `Npgsql` and `SSH.NET` through the two libraries below it). What they guarantee, and the evidence: `docs/ARCHITECTURE.md`, 2.3.

NativeAOT: a probe publishes both libraries ahead of time on macOS arm64 and produced no trimming or AOT warnings for the code paths it reaches (`filenq/spikes/FilenQ.NativeAot.Probe`). That says nothing
about Windows, and nothing about paths the probe does not call.

## 3. Build, CI and development tooling

| Item | Value | Where |
| :--- | :--- | :--- |
| Local tools, project-local and checksum-verified | .NET SDK `10.0.404`, PowerShell `7.7.0`, actionlint `1.7.12`, shellcheck `0.11.0` | `scripts/dev/bootstrap-tools.sh`, `.tools/` (not committed) |
| The FTP and FTPS test server (tests only; nothing of it is shipped) | `pyftpdlib` 2.2.0 with `pyOpenSSL` 26.4.0, run by Python 3 from a throwaway virtual environment; with `pyasyncore` and `pyasynchat` 1.0.5, `cryptography` 50.0.2, `cffi` 2.1.1 and `pycparser` 3.12 every package is pinned with hashes (`pip install --require-hashes --no-deps`). The Linux job of the workflow builds the environment in the runner's temporary folder; on a development machine it is `.tools/ftp-venv`. The server program is embedded in the test support assembly, the tests find Python through the variable `FILENQ_TEST_FTP_PYTHON`, `.tools/ftp-venv` or `python3`, and without a usable one they are inconclusive, or fail when `FILENQ_REQUIRE_INTEGRATION` is set | `filenq/tests/FilenQ.TestSupport/Oracles/ftp-oracle-requirements.txt`, `filenq/tests/FilenQ.TestSupport/Oracles/ftp_oracle.py`, `filenq/tests/FilenQ.TestSupport/FtpServerFixture.cs`, `scripts/dev/bootstrap-tools.sh` (target `ftp`) |
| Telemetry opt-outs for local tools | `DOTNET_CLI_TELEMETRY_OPTOUT`, `TESTINGPLATFORM_TELEMETRY_OPTOUT`, `POWERSHELL_TELEMETRY_OPTOUT` | `scripts/dev/env.sh` |
| GitHub Actions, pinned to commit SHAs | `actions/checkout` v6.1.0, `actions/setup-dotnet` v5.4.0, `actions/upload-artifact` v7.0.2 | `.github/workflows/*.yml` |
| Workflows | Windows build and test package, FilenQ libraries (Linux and Windows), repository checks, documentation references | `.github/workflows/windows-build.yml`, `.github/workflows/filenq-ci.yml`, `.github/workflows/repository-checks.yml`, `.github/workflows/docs-references.yml` |
| Script checks | PowerShell syntax gate, test harness (assertion count: `docs/TEST_MATRIX.md`), package license report, license-header statistics, reference checker | `scripts/ci/Test-PowerShellSyntax.ps1`, `scripts/ci/tests/Test-CiScripts.ps1`, `scripts/ci/Get-PackageLicenses.ps1`, `scripts/ci/Get-LicenseHeaderStats.ps1`, `scripts/ci/Test-DocReferences.ps1`, `scripts/perf/New-SyntheticFixture.ps1` (performance fixtures) |

None of the four FilenQ workflows has run on GitHub. The Windows pins used by the build workflow are listed in `docs/WINDOWS_BUILD_AND_TEST.md`, section 8.

## 4. Candidates for later capabilities (NOT DECIDED)

Each row is a starting point for a spike or an ADR. None has been tried here.

| Capability | Candidate | Why it is a candidate | Open questions |
| :--- | :--- | :--- | :--- |
| SFTP provider | `SSH.NET` `SftpClient` behind the `BaseStorageFolder` seam | already in the FilenQ closure; the host-key policy exists; **`FilenQ.Sftp` is written on it (2026-11-20), `FilenQ.Remote` (2026-11-21) connects saved hosts and addresses to it, and `SftpStorageFolder` and `SftpStorageFile` in `Files.App` (2026-11-21, UNCOMPILED on Windows, UNTESTED) put it behind the folder view** | what the rest of the file manager does for such a folder, checked command by command on Windows (`docs/KNOWN_LIMITATIONS.md`, I2). Streaming, cancellation, resume and atomic upload were examined while the library was built, with the limits in `docs/KNOWN_LIMITATIONS.md`, section G (among them: a send that blocks cannot be interrupted, so a stuck transfer costs its connection); which SSH library (next row) |
| SSH library for forwarding, SFTP and terminals | **decided by the owner on 2026-11-13: keep `SSH.NET` `2026.0.0`** because legacy servers must stay reachable; `Tmds.Ssh` (MIT; 31 releases, the latest 0.26.0 when read) is not selected and remains in the repository only as the measurement spike | `SSH.NET` is in use and the tunnel is tested against it. `Tmds.Ssh` is asynchronous throughout and its documentation lists forwarding, SFTP, jump hosts, an SSH agent, `known_hosts` and OpenSSH configuration, so it would not tie a thread to each forwarded connection | `SSH.NET`'s forward holds a thread-pool thread per open connection and listens with a backlog of five (`docs/KNOWN_LIMITATIONS.md`, D5); its SFTP behavior was examined with `FilenQ.Sftp` (a send that blocks with no timeout, path operations that follow symbolic links, a remote file handle left open by a failed upload: `docs/KNOWN_LIMITATIONS.md`, G2 and G4) and its shell behavior was not examined. `Tmds.Ssh` is pre-1.0 and, by its documentation, offers only modern algorithms (no `ssh-rsa` SHA-1 signatures, no finite-field Diffie-Hellman, AEAD transport ciphers only) and only OpenSSH-format private keys, which is why it was not selected: the owner answered on 2026-11-13 that FilenQ must reach old servers and appliances the way PuTTY and WinSCP can (`docs/KNOWN_LIMITATIONS.md`, E8). Its forward was measured the same way on one Mac (`filenq/spikes/FilenQ.Tunnel.Capacity`): no lost connection in bursts of up to 240 and 5 thread-pool threads with 200 connections open, against 76 of 400 lost and 201 threads for SSH.NET (`docs/KNOWN_LIMITATIONS.md`, E8); its SFTP and shell behavior was not run here. `SSH.NET` has no client for an SSH agent: `FilenQ.Connections.Agent` speaks the agent protocol itself and `AgentKeySource` gives `SSH.NET` a key whose signatures the agent makes (`docs/ARCHITECTURE.md`; `docs/KNOWN_LIMITATIONS.md`, section M) |
| Terminal rendering | **xterm.js (`@xterm/xterm` 6.0.0, MIT) in a WebView2 of its own, behind `ITerminalSession` and a bridge protocol (PROVISIONAL, `docs/DECISIONS/ADR-003-terminal-rendering.md`)**; **written 2026-11-22:** the bridge (host side in `FilenQ.Terminal.Bridge`, tested on macOS; page side `bridge-core.js` and `terminal.js`, tested in Node against a fake of xterm.js), the vendored `xterm.js` 6.0.0 and three addons with a record of size and SHA-256 of every file (`docs/LICENSING.md`, 7.1), and the WebView2 surface and the tab in `src/Files.App/Workspace/Terminal` (**UNCOMPILED on Windows and UNTESTED**; the page has never been loaded into xterm.js or a WebView2) | a mature emulator that major products use (its own claim, not verified here), documented flow control and security options; WebView2 is already a dependency of the application | memory per terminal, the behavior of the control next to XAML overlays and in the tile layout, a screen reader, input methods, speed under a flood (all unmeasured); the terms of the WebView2 runtime were not found (`docs/LICENSING.md`) |
| SSH terminal session | `SSH.NET` `ShellStream` on a connection of its own, in `FilenQ.Terminal` (`SshTerminalSession`) | the same library and the same connector as every other SSH connection (`RemoteConnector.ConnectTerminalAsync` asks for the host key and the secrets as the SFTP connection does); **written 2026-11-21 and tested on macOS against a real `sshd`** | no exit code, and a server that freezes is noticed by the keep-alive only (`docs/KNOWN_LIMITATIONS.md`, section K) |
| Local terminal | ConPTY through `CsWin32` | Windows' supported pseudo-console | **written 2026-11-22, compiled on macOS and never run on Windows:** `ConPtySession` (portable, tested against a fake console), the fixed catalog of shells `LocalShellCatalog` (PowerShell 7, Windows PowerShell, CMD, WSL, Git Bash; no `PATH` search) and `FilenQ.Terminal.Windows` (the calls: `CreatePseudoConsole`, `ResizePseudoConsole`, `ClosePseudoConsole`, pipes, the process thread attribute list, `CreateProcessW`, a job object that kills the tree), generated by `CsWin32` 0.3.371 from `Microsoft.Windows.SDK.Win32Metadata` 71.0.45-preview and compiled on macOS; what the generated signatures do on a real system is untested (`docs/KNOWN_LIMITATIONS.md`, K23 to K26) |
| PostgreSQL client | `Npgsql` `10.0.3` behind `FilenQ.Sql.PostgreSql` (a data source whose pool holds at most `MaxConnections` connections (the library's default is four, the application's three since slice O4 and two before); since slice L4 the session of a window keeps one connection of its own instead of taking one for each request) and `FilenQ.Databases`; **written 2026-11-22 and 2026-11-23 (S5a to S5d, L4, and the stream of rows for the export of slice O4)** | the driver was already in the closure; a session that is not dedicated takes a connection from the pool for each request and gives it back, so no state lives on between requests, and the dedicated session of a window keeps one for its life: Npgsql has no public API for the state of a transaction, so the session derives it and never reconnects by itself after a loss (`docs/KNOWN_LIMITATIONS.md`, L4); an export reads on a connection of the pool as the server sends the rows and keeps none of them (L27), and no package was added for it; the text of a value is read from the driver's stream of its bytes and not from its `GetTextReader` read with `ReadBlockAsync`, which a measurement showed to hand every read to the thread pool for a value already in the driver's buffer (L31) | TLS is always on and the certificate always verified against a name; **trimming and NativeAOT of Npgsql inside the application were not examined** (the probe covers `FilenQ.Sql.PostgreSql` only, L12) |
| SQL Server | `Microsoft.Data.SqlClient` | the standard driver | TLS validation without `TrustServerCertificate=true`; integrated authentication; cancellation semantics |
| SQL editor | a plain `TextBox` with a monospaced font in the first slice (`SqlPage`, **UNCOMPILED on Windows, UNTESTED**); the choice for highlighting and completion is open | needs highlighting and completion for more than a first slice | no control has been evaluated; the editor keeps no history and its text is not saved with the tab (`docs/KNOWN_LIMITATIONS.md`, L3, L11) |
| Persistence | `Microsoft.Data.Sqlite.Core` (already pinned) | no new dependency | which native provider package is used today was not audited; schema migrations and backup behavior |
| Secret storage | **Windows Credential Manager through the Win32 API (provisional)**; a DPAPI-protected file is the fallback, `PasswordVault` was rejected | OS-provided, no new package | `docs/DECISIONS/ADR-002-windows-secret-storage.md`: nothing ran on Windows; at most 2,560 bytes per secret; every process of the same user can read it |
| RDP | the Remote Desktop ActiveX control | the supported embeddable control | hosting inside WinUI 3 is the open question (`docs/rdp-embedding-feasibility.md`) |
| Windows host monitoring | CIM or WinRM | agentless, built in | authorization model; which client library |
| Linux host monitoring | commands over SSH | agentless | distribution differences; never build a command from untrusted text |
| HTTP, TLS, DNS, TCP tools | `HttpClient`, `SslStream`, the framework's DNS and socket APIs | in the base library | certificate display without weakening validation |
