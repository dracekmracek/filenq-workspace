# Test matrix

Last updated: 2026-11-13 (milestone M0, in progress).

What is tested, at which level, where it can run, and what has actually been observed. "Never run" means no run exists; it does not mean "expected to pass". CI cannot replace interactive graphical testing:
RDP, shell integration and real drag and drop need a Windows tester (master prompt, section 12).

## 1. Levels

| Level | What it covers | Runs on | Observed |
| :--- | :--- | :--- | :--- |
| Library tests with real servers: `FilenQ.Connections.Tests` | SSH tunnel, host-key policy, cancellation, disposal, logging, options, against a real OpenSSH `sshd` on loopback with throwaway keys | macOS (done); Linux CI (never run); Windows CI (server-free tests only, by design; never run) | macOS: 58 of 58 at the last run; one earlier run of the suite had 1 failure (section 2, "A failed run") |
| Forward capacity measurement (a tool, not a test) | `filenq/spikes/FilenQ.Tunnel.Capacity`: bursts of simultaneous connections and connections held open through one local forward, for SSH.NET (through `SshTunnel`) or for Tmds.Ssh | macOS (done: four runs of SSH.NET's forward, then seven runs of both libraries); compiled by the Linux and Windows jobs (never run); it needs `sshd`, so it cannot run on Windows yet | `docs/generated/tunnel-capacity-macos-arm64.txt` and `docs/generated/forward-library-comparison-macos-arm64.txt` (section 2) |
| Library tests with real servers: `FilenQ.Sql.PostgreSql.Tests` | TLS verification, authentication, bounded results, cancel on limit, read-only mode, through a real tunnel, plus runs of the published NativeAOT probe | macOS (done); Linux CI (never run); not on Windows (fixtures not ported) | macOS: 48 of 48 |
| Library tests without a server: `FilenQ.Profiles.Tests` | host profile validation, address canonicalization, secret references, the profile store on the local file system (atomic write, backup, lock, conflicts, protection of unreadable and newer files, migration machinery, events, logging), consistency with `FilenQ.Connections` | macOS (done); Linux and Windows CI (workflow steps written, never run) | macOS: 221 results from 123 test methods, all passed (208 results from 110 methods when the library was written, plus the 13 shared secret store contract tests; the 16 repeated runs and the mutation checks of section 2 were made with the 208) |
| Library tests with a fake of an operating-system API: `FilenQ.Secrets.Windows.Tests` | the Windows secret store's logic (names, encoding, limits, error mapping, clearing of buffers, logging, no caller waits), the layout of the native structure against the documented layout, the 13 shared secret store contract tests (the same ones run against the in-memory store), and 17 tests of the **real** Windows Credential Manager | macOS (done, except the 17 real-API tests); Linux CI (the 17 are inconclusive); **Windows CI is the first place the 17 can run** (workflow steps written, never run) | macOS: 53 results, 36 passed, 17 not executed on purpose, 0 failed (section 2) |
| Characterization: `FilenQ.UpstreamCharacterization.Tests` | facts about upstream's FTP stack against fake FTP servers, and tripwires on the adopted source | macOS (done); Linux and Windows CI (never run) | macOS: 11 of 11 |
| NativeAOT publish and warning gate | the two libraries compile ahead of time without trim or AOT analysis warnings for the code the probe reaches | macOS arm64 (done); Linux and Windows CI (never run) | macOS: publish and gate passed |
| Compile of upstream libraries on macOS | `Files.SourceGenerators`, `Files.Shared`, `Files.Storage` (the last targets Windows) with `-p:EnableWindowsTargeting=true`; a pre-check, not Windows evidence | macOS (done); not run on Windows | macOS: 3 of 3 compile with 0 warnings; the 3 projects tried that contain XAML or WinRT components fail where Windows-only tools are needed (`docs/WINDOWS_BUILD_AND_TEST.md`, section 7) |
| Script harness | the PowerShell scripts that CI and the tester package depend on | macOS (done); repository-checks workflow (never run) | 301 assertions passed (last run, section 2) |
| PowerShell syntax gate | every script parses; the scripts that must run on Windows PowerShell 5.1 (the installer scripts, the CI helpers and the fixture generator) use only syntax that version has | macOS (done) | passed; the scripts were never run in PowerShell 5.1 |
| Performance fixture generator | `scripts/perf/New-SyntheticFixture.ps1`: byte-identical output for the same seed, valid PNG files, verify mode, refusals | macOS (done, in the script harness); the Windows device (never run) | see section 2 |
| Workflow lint | the four FilenQ workflows with `actionlint` and `shellcheck` | macOS (done) | exit 0 |
| Documentation references | every cited path, line range and relative link in `docs/` and `filenq/` exists | macOS (done); docs-references workflow (never run) | see section 2 |
| Upstream interaction tests (Appium) | 13 test methods in 7 classes against the installed application | Windows CI job `smoke-test-x64` (never run) | none |
| Windows interactive tests | the explorer baseline and, later, each feature | an authorized Windows device | none (`WINDOWS_TEST_CHECKLIST.md`, in Czech, is the form to fill in) |
| Spikes | tab host, RDP steps S1 to S9 | Windows only | none |
| Performance baseline | the metrics of `docs/PERFORMANCE_BUDGET.md` | Windows hardware | none |

## 2. Exact runs on the development machine

macOS 27.3, Apple Silicon, .NET SDK 10.0.404, PowerShell 7.7.0, run on 2026-11-13 against commit `668e52c3e` plus the uncommitted working tree of that moment (comment-only edits in three NativeAOT files,
new documents and scripts). Documents were edited after this run; no source file was.
The sequence mirrors the Linux job of `.github/workflows/filenq-ci.yml`, with `FILENQ_REQUIRE_INTEGRATION=1` and `FILENQ_REQUIRE_AOT_PROBE=1`, so that a missing server tool or probe fails instead of skipping.

| Command | Result |
| :--- | :--- |
| `dotnet restore filenq/FilenQ.slnx --locked-mode` | exit 0 |
| `dotnet build filenq/FilenQ.slnx --no-restore --configuration Release` (warnings are errors) | exit 0 |
| `dotnet publish` of the probe with `-p:ProbeRuntimeIdentifier=osx-arm64` | exit 0 |
| `scripts/ci/Assert-NoAotWarnings.ps1` on that log | exit 0: no IL2xxx or IL3xxx warning for the code reachable from the probe |
| `dotnet test --project filenq/tests/FilenQ.Connections.Tests/... --no-build --configuration Release` | 58 total, 58 succeeded, 0 failed, 0 skipped |
| the same for `FilenQ.Sql.PostgreSql.Tests` | 48 total, 48 succeeded, 0 failed, 0 skipped |
| the same for `FilenQ.UpstreamCharacterization.Tests` | 11 total, 11 succeeded, 0 failed, 0 skipped |
| `scripts/ci/Assert-TrxResults.ps1 -FailOnNotExecuted` on the library results | 106 of 106 executed and passed, 0 not executed |
| the same on the upstream results | 11 of 11 executed and passed |
| `git diff --exit-code -- 'filenq/**/packages.lock.json'` | exit 0: the build did not change the lock files |
| `pwsh scripts/ci/tests/Test-CiScripts.ps1` | 195 assertions passed in this run |
| the same after a test was added that pins the default scope of the reference gate (`docs/`, `filenq/`, `UPSTREAM.md`) | 205 assertions passed; with `UPSTREAM.md` removed from the default scope 3 assertions failed (the mutation was caught), and with the file restored byte for byte the run passed again |
| `pwsh scripts/ci/Test-PowerShellSyntax.ps1` | passed |
| `actionlint` on `windows-build.yml`, `repository-checks.yml`, `filenq-ci.yml`, `docs-references.yml` | exit 0 |
| `pwsh scripts/ci/Test-DocReferences.ps1` | first run in this sequence: 419 references in 16 documents, 11 broken (3 pointing at this file before it existed, 8 shorthand line numbers separated from their file reference); after the fixes and with `UPSTREAM.md` in the default scope: 449 references in 18 documents, all resolve |

### Later runs on the same machine (2026-11-13, after commit `d5d465733`)

| Command | Result |
| :--- | :--- |
| `pwsh scripts/ci/tests/Test-CiScripts.ps1`, first run with the new test for `scripts/ci/Get-LicenseHeaderStats.ps1` | **failed**, and the failure was a real defect: in PowerShell 7.7.0 `@($list)` throws "Argument types do not match" when `$list` is a `List[object]` (it works for `List[string]`) |
| the same after the fix (`ToArray()`) and a regression case for a repository without any other or missing header | 236 assertions passed |
| 15 deliberate defects in `Get-LicenseHeaderStats.ps1`, one at a time, each followed by a harness run | 15 of 15 caught, each by the assertion written for it; the file was restored byte for byte (sha256 prefix `f174d436983e15c7`). A first attempt was lost: the background runner was killed together with its shell and left one defect in the file; the checksum showed it, and the change was reversed by hand |
| `pwsh scripts/ci/Get-LicenseHeaderStats.ps1` on the repository | 1391 files: 1048 MIT, 266 MPL-2.0, 18 other header, 59 none; the table in `docs/LICENSING.md` was compared with the script's JSON output by a program: 12 groups and the total, no difference |

### Further runs (2026-11-13, on top of commit `08c255a34` with the fixture generator and its tests in the working tree; committed afterwards as `f34f7a548`, the generator's sha256 prefix is the same in the commit)

| Command | Result |
| :--- | :--- |
| `pwsh scripts/ci/tests/Test-CiScripts.ps1` with three new test cases for `scripts/perf/New-SyntheticFixture.ps1`: output equals manifest and is valid and identical on every run; verify mode reports every kind of change; refusals (non-empty folder, links, foreign or unreadable fixture files, bad seed) | 300 assertions passed. The test code has its own CRC-32, Adler-32 and PNG chunk reader, so the picture checksums are not checked with the generator's own code |
| 24 deliberate defects in the generator, one at a time, each followed by a harness run (seed ignored; culture-dependent sort; PNG CRC, Adler-32 modulus or zlib header wrong; width and height swapped; an image extension among the file extensions; time base; size distribution; manifest written inside the measured folder; `-Force` without the ownership check or through a link; verify not comparing contents, times, sizes, extra files, extra folders or the manifest digest; an empty folder refused; seed not validated; first content block a byte short; top byte of a digest number dropped; a foreign manifest overwritten; an unreadable fixture file counted as ours) | 24 of 24 caught; 0 invalid, 0 survived; the file was restored byte for byte (sha256 prefix `fbc384fa3fe45018`). One defect (the manifest written inside the folder) was caught only because the test crashed while reading the manifest, not by an assertion about it: an explicit assertion was added (301 in total), and that one defect was run again and caught by the new assertion |
| the harness after that change | 301 assertions passed |
| `pwsh scripts/ci/Test-PowerShellSyntax.ps1` | passed; the generator is among the scripts checked for Windows PowerShell 5.1 syntax (it was never run there) |
| `pwsh scripts/ci/Test-DocReferences.ps1` | all references resolve at the last run (607 references in 18 documents at that point; the number changes with every documentation edit and is not kept current here) |
| the generator run by hand on the four layouts, `-Verify` on the 50,000-file one, a changed seed, a second output folder | the digests, sizes and times are in `docs/PERFORMANCE_BUDGET.md`, section 2.1; the same layout and seed gave the same manifest digest in different folders and runs, and a different seed gave a different one |
| `dotnet build src/<project>/<project>.csproj --configuration Release -p:EnableWindowsTargeting=true -p:Platform=x64` for six upstream projects | `Files.SourceGenerators`, `Files.Shared` and `Files.Storage`: succeeded, 0 warnings, 0 errors. `Files.App.Controls`: failed in the XAML compiler (`XamlCompiler.exe`: "cannot execute binary file"). `Files.App.Server` and `Files.App.BackgroundTasks`: failed in `cswinrt.exe` (the same message). `Files.App` was not tried. Afterwards `git status` showed no change below `src` (outputs go to ignored `bin/` and `obj/`) and `src` and `tests` were still identical to the baseline |
| the three 7-Zip libraries tracked in the repository compared with the official releases | byte-identical; the method and the digests are in `docs/LICENSING.md`, section 5. The comparison used throwaway scripts that are not in the repository |

Mutation checks done earlier in this project and **not re-run for this table**: the tunnel and PostgreSQL tests caught 13 of 13 deliberately introduced defects in that code (recorded when the code was committed,
when the suites were smaller), the license script 5 of 5, the reference checker 8 of 8. A mutation that survived once exposed a real bug in the reference checker, which is why they are kept.

### A failed run and what it showed (2026-11-13, commit `fe3340c66`, clean working tree)

The Linux-job sequence of section 2 was run again at the end of the session and **did not pass**. The rows below say what happened, in order.

| What | Result |
| :--- | :--- |
| the sequence at `fe3340c66`: restore (locked), build, publish of the probe, NativeAOT gate | exit 0 each; the build had 0 warnings |
| `FilenQ.Connections.Tests` | **58 total, 57 succeeded, 1 failed**: `Many_concurrent_connections_share_one_tunnel`, an `IOException` ("Unable to read data from the transport connection: Connection reset by peer", caused by a `SocketException`) raised in the test's echo helper after 0.93 s |
| `FilenQ.Sql.PostgreSql.Tests`, `FilenQ.UpstreamCharacterization.Tests` | 48 of 48 and 11 of 11 |
| `Assert-TrxResults.ps1` on the library results | **failed**: 105 of 106 passed, "FilenQ.Connections.Tests.trx reports 1 failed … test(s)"; the gate on the upstream results passed; the lock files were unchanged |
| the failed test alone in 60 separate processes, then the whole `FilenQ.Connections.Tests` assembly 15 times | 60 of 60 and 15 of 15 passed. Together with the failing run and one probe run that is **1 failure in 77 executions** of that test |
| a loopback server written in Python with `listen(5)`, 20 clients connecting at once (one run each, `kern.ipc.somaxconn` 128) | the connect succeeded and the client was then reset or got a broken pipe: 2 of 20 when the server accepted at once, 9, 8 and 9 of 20 when it needed 10, 50 and 200 ms per accept; **0 of 20 with `listen(128)`** and a 200 ms accept delay |
| SSH.NET release 2026.0.0, read on GitHub (`ForwardedPortLocal.cs`, `ChannelDirectTcpip.cs`) | the forward listens with `Listen(5)`; `ProcessAccept` runs `channel.Open` and `channel.Bind()` inside the accept callback and `Bind` is a blocking read loop, so every open connection holds one thread-pool thread. The package was not decompiled |
| `filenq/spikes/FilenQ.Tunnel.Capacity`, four runs in separate processes | `docs/generated/tunnel-capacity-macos-arm64.txt`; summary in `docs/KNOWN_LIMITATIONS.md`, D5: connections beyond the pool's minimum thread count wait about half a second each, and bursts of 40 and 80 lose connections |
| the failing test with twenty connections and with six, interleaved, 30 runs each, while 12 busy `yes` processes loaded the 10-core Mac (load average 32.75 at the end; the processes were stopped afterwards) | **twenty connections: 16 failures in 30 runs, every one "Connection reset by peer". Six connections: 0 failures in 30 runs** |
| the whole sequence again at `843d938bf` (the commit with the six-connection test and the tool; the working tree differed from it only in six documents and the generated measurement file) | restore (locked), build (0 warnings), probe publish and NativeAOT gate: exit 0. `FilenQ.Connections.Tests` **58 of 58**, `FilenQ.Sql.PostgreSql.Tests` 48 of 48, `FilenQ.UpstreamCharacterization.Tests` 11 of 11, none skipped; the result gate: 106 of 106 and 11 of 11 executed and passed; lock files unchanged. This is one run: it shows that the suite passes, not that the test can no longer fail |
| both integration suites five times each at `40cae74d8` (documents only changed since the commit above), while 12 busy `yes` processes loaded the 10-core Mac (load average 29 at the end) | `FilenQ.Connections.Tests` 58 of 58 and `FilenQ.Sql.PostgreSql.Tests` 48 of 48 in every run, 10 runs, none failed. Run times were 24 to 31 s and 46 to 56 s (the run above without the load reported 19.7 s and 37.7 s of test time). A search for further load-sensitive tests, not proof that none exists: a Mac under CPU load is not a CI runner |
| the whole sequence once more at `2876020cb` (clean working tree, 08:32 to 08:34 UTC, 97 s in all; the commits since `843d938bf` add the Tmds.Ssh package to the capacity tool and change documents) | restore (locked): exit 0. Build: 0 warnings and 0 errors, and again with `--no-incremental`: 0 warnings and 0 errors. Probe publish (osx-arm64) and the NativeAOT gate: exit 0; the macOS link step prints clang module-cache notes and one `EXEC : warning` about a missing `.pcm` file ("Linking a static library that was built with -gmodules, but the module cache was not found"), as the log of an earlier run did, which is not an IL2xxx or IL3xxx analysis warning. `FilenQ.Connections.Tests` 58 of 58, `FilenQ.Sql.PostgreSql.Tests` 48 of 48, `FilenQ.UpstreamCharacterization.Tests` 11 of 11, none skipped, with `FILENQ_REQUIRE_INTEGRATION=1` and `FILENQ_REQUIRE_AOT_PROBE=1`; the result gate: 106 of 106 and 11 of 11 executed and passed; lock files unchanged. One run on one machine: it shows that the suites pass at this commit, and says nothing about Windows or GitHub Actions |

What this establishes: the failure is a capacity limit of the SSH.NET forward, which does the accepting (`SshTunnel` has no accept loop of its own), that a loaded machine reaches with twenty simultaneous connections; it is not a randomly flaky assertion. What it does not establish: how Windows and Linux behave
(the Linux job would pass slowly or fail, depending on its kernel's handling of a full accept queue; unmeasured), how many processors a CI runner has, or what real PostgreSQL traffic needs. The test now opens six connections, which is within the measured envelope; the capacity itself is
an open limitation (D5), not a solved one.

### Static checks of the pinned actions, beyond `actionlint` (2026-11-13, at commit `cec226804`)

A wrong commit SHA or a misspelled input fails a job on its first step, before any FilenQ code runs, so both were compared with GitHub's current data. The first row is a command; the second used a throwaway script that is not in the repository (it parsed the four workflows with Ruby's YAML reader, downloaded each action's `action.yml` at the pinned commit from `raw.githubusercontent.com` and compared).

| Check | Result |
| :--- | :--- |
| `git ls-remote --tags https://github.com/<owner>/<repo>.git refs/tags/<tag> 'refs/tags/<tag>^{}'` for the six pinned actions (`actions/checkout` v6.1.0, `actions/download-artifact` v8.0.2, `actions/setup-dotnet` v5.4.0, `actions/upload-artifact` v7.0.2, `microsoft/setup-msbuild` v3.0.0, `nick-fields/retry` v4.0.0) | all six tags resolve to exactly the SHA that the workflows pin |
| the `with:` keys of all 23 `uses:` steps against the inputs declared by the pinned action | every key is a declared input; both inputs that are required without a default (`path` of `upload-artifact`, `command` of `retry`) are given; no deprecated input is used. The check does not look at values or at what the actions do at run time |

### Tmds.Ssh measured with the capacity tool, and a host-key check (2026-11-13, commit `fb434e79c`)

| What | Result |
| :--- | :--- |
| `dotnet restore filenq/FilenQ.slnx --force-evaluate` after adding the package, then `--locked-mode` restore, then the Release build | exit 0 each; only the spike's lock file changed (16 lines); the build had 0 warnings and 0 errors. The license report for the spike's closure lists 7 packages, all declaring MIT |
| the tool with `--library tmds` on a tiny load | it connected through a `known_hosts` file that held the throwaway server's key; 4 of 4 burst connections and 3 of 3 held-open connections got their bytes back |
| seven runs in separate processes, three seconds apart: SSH.NET (bursts, 30 held open, 200 held open) and Tmds.Ssh (bursts, 30 held open, larger bursts, 200 held open) | `docs/generated/forward-library-comparison-macos-arm64.txt`. **Tmds.Ssh:** 0 of 3,420 burst connections failed in 45 rounds (the slowest round took 234 ms); of 200 connections held open none needed 100 ms or more (the slowest 11 ms) and the pool had 5 threads. **SSH.NET in the same session:** 76 of 400 failed in the burst of 80; of 200 held-open connections 190 needed 100 ms or more (the slowest 1008 ms) and the pool had 201 threads. One run per cell, one Mac |
| a throwaway single-file program (not in the repository; it referenced `FilenQ.TestSupport` and the package) with the same `sshd` and four `known_hosts` cases | right key: connected. A file with a different key (the real key's last bytes altered): refused, `ConnectFailedException` "UntrustedPeer ... is not trusted". Empty file: refused, same exception. With a `HostAuthentication` callback that returns true, the different-key file and the empty file both connected: a callback decides for keys that are changed or unknown, so a FilenQ callback must reject a changed key. The altered line may have been unparsable instead of mismatching; either way the connection failed closed |

### The semantic check of `Files.App` (2026-11-13, on top of commit `998b9c139`; the script and its baseline were in the working tree and are committed afterwards)

What `scripts/dev/Invoke-SemanticCheck.ps1` is and what it cannot see: `docs/WINDOWS_BUILD_AND_TEST.md`, section 7. The rows below are what was observed while it was built and tried. All on one macOS arm64 machine, SDK 10.0.404.

| What | Result |
| :--- | :--- |
| first design: one project with the C# of `Files.App`, `Files.App.Controls` and `Files.App.BackgroundTasks` in one compilation | `NETSDK1100` for the referenced projects until `EnableWindowsTargeting` was also passed on the command line. Then 921 errors without the `Microsoft.Windows.CsWinRT` package (`WinRT.DynamicWindowsRuntimeCastAttribute`, used about 450 times, is defined in it); with the package its target runs `cswinrt.exe` and fails (`MSB6003`, exit code 126) until `CsWinRTGenerateProjection=false` |
| the same design with the package and its projection step off | 23 errors and 5 warnings (15 distinct), all declaration errors: missing `Files.App.Server` types and `ContentExternalOutputLink`, and an ambiguity and a duplicate alias that come from the `global using` lists of two assemblies compiled as one. The compiler reports no method-body error while a declaration error exists, so this design would have been blind to the code that matters; it was abandoned |
| second design, three projects in order: `Files.App.Controls` and `Files.App.Server` as reference assemblies (no method bodies), then `Files.App` | the first run failed in `makepri.exe` (`MSB6003`, "exec format error") until `AppxGeneratePriEnabled=false`; my stand-in for `ContentExternalOutputLink` failed because `System` resolved to `Microsoft.UI.System` inside its namespace (fixed with `global::`). Then `Files.App` was compiled completely: 2105 errors, 1375 of them missing `Strings` members: the generator that makes that class recognizes only the Windows path text `en-US\Resources` (`docs/KNOWN_LIMITATIONS.md`, B9) and generated nothing |
| `Strings` rebuilt from `Resources.resw` by the script (1497 members), `ServerFactoryCache` stubbed, `Files.App.BackgroundTasks` left out | **723 errors, 27 warnings, 259 distinct**, about 25 s per run. I read all errors that are neither `InitializeComponent` nor the `x:Name` of the page's own XAML (21 distinct): `Bindings` (6), a type used where a field generated by XAML would stand (`CS0119`, `CS0120`), members reached through such a field (`CS1061`, `CS0165`) and one `BreadcrumbBar` ambiguity (`CS0104`); I did not trace each to a line of XAML. These are the tracked baseline |
| check against the baseline on the unmodified tree | 0 new diagnostics |
| mutation test (`TabBarItemParameter.cs`: a `string` returned as `int`, a nonexistent member of `Environment`, a dereference of a possibly null `string`; a new file with a `Strings` key that does not exist) | 4 new diagnostics reported, each with file, line and column (`CS0029`, `CS0117` twice, `CS8602`), exit 1; both files restored (the checksum of the edited file was equal before and after, the new file deleted) |
| baseline mode with the modified file in place | refused with exit 2 ("src/ differs from the upstream baseline tag") |

What this does not show: that a change that passes it compiles on Windows. Method bodies of the two reference-assembly projects, all `.xaml` and the generated code of XAML and cswinrt were not compiled.

### The profile library `FilenQ.Profiles` (2026-11-13, on top of commit `3752421ae`; the library, its tests and the workflow change were in the working tree and are committed afterwards)

All on one macOS arm64 machine, SDK 10.0.404. What the library is: `docs/ARCHITECTURE.md`, 2.3.

| What | Result |
| :--- | :--- |
| first build of the library | 3 analyzer errors, all real: `FileStreamOptions.UnixCreateMode` is unsupported on Windows (CA1416, two call sites; now set only behind `!OperatingSystem.IsWindows()`) and the store owned a disposable lock without being disposable (CA1001; the store is now `IDisposable`). Then 0 warnings |
| first build of the tests | 5 CA1861 (literal arrays in assertions; the rule is now off for test projects only, with the reason in `filenq/Directory.Build.props`) and 3 CA1416 in a test that reads Unix file modes (now behind a platform check) |
| first test run | 208 results, 206 passed, **2 failed, and the failure was a real defect**: `SecretRef.TryParse` returned false for a reference with an empty identity but left the half-parsed value in its `out` parameter. Fixed; then 208 of 208 |
| `dotnet test --project filenq/tests/FilenQ.Profiles.Tests/... --no-build --configuration Release` | 208 total, 208 succeeded, 0 failed, 0 skipped (110 test methods; `DataRow` rows count as results: `HostAddressTests` 43, `ProfileValidatorTests` 46, `SecretRefTests` 26, `ProfileStoreTests` 30, `ProfileStoreFileSafetyTests` 37, `ProfileStoreMigrationTests` 7, `ConnectionsConsistencyTests` 19). About 2 s of test time |
| the same 10 times, then 6 times while 12 busy `yes` processes ran on the 10-core machine (the one-minute load average read 4.0 at the start and 5.9 at the end, so the load was lower than the process count suggests) | 16 of 16 runs passed. A search for load-sensitive tests, not proof that none exists: a Mac is not a CI runner |
| mutation check, one defect at a time in `ProfileStore.cs`, each followed by a build and a full run of the profile tests; the file was restored from a copy and its sha1 compared each time | **A** write straight into the real file instead of temporary file and move: 7 tests failed, among them the reader that polls while another store writes. **B** no cross-process lock (each call locks a private file): 5 failed, among them concurrent adds through four stores and "exactly one of two updates wins". **C** the version check of an update skipped: 3 failed. **D** a change allowed over an unreadable or newer file: 17 failed. **E** the profile name written to the log: the first attempt **did not compile** (the analyzers CA1848 and CA1873 reject a direct logger call, which is itself a guard), and the 17 failures printed in that attempt came from the binary of D, so they are not evidence; with the analyzer rules switched off for that one line, 1 test failed, the log test written for it. **F** secrets of a removed or changed profile not deleted: 4 failed. Afterwards the suite passed again with 208 |
| the whole library sequence of `docs/WINDOWS_BUILD_AND_TEST.md`, section 7, with the new project and `FILENQ_REQUIRE_INTEGRATION=1`, `FILENQ_REQUIRE_AOT_PROBE=1` | restore (locked): exit 0; build with `--no-incremental`: 0 warnings, 0 errors; probe publish (osx-arm64) and the NativeAOT gate: exit 0; `FilenQ.Connections.Tests` 58 of 58, `FilenQ.Sql.PostgreSql.Tests` 48 of 48, `FilenQ.UpstreamCharacterization.Tests` 11 of 11, `FilenQ.Profiles.Tests` 208 of 208, none skipped; the result gates: 106 of 106, 11 of 11 and 208 of 208 executed and passed; no tracked lock file changed (`git status`), two new lock files were created by the first restore of the new projects. `--locked-mode` passed afterwards |
| the PostgreSQL suite without `FILENQ_AOT_PROBE_EXE` | 48 total, 44 succeeded, **4 skipped** (the tests that run the published probe report themselves inconclusive). This is why the sequence sets `FILENQ_REQUIRE_AOT_PROBE=1`: without it the result looks green |
| `actionlint` on the four workflows after the two new test steps and their gates were added to `filenq-ci.yml` | exit 0 (the first attempt failed: a step name with a colon followed by a space is not valid YAML) |

What this does not show: anything on Windows or on a CI runner (the Windows job of `filenq-ci.yml` has steps for this project and has never run), a crash or power loss during a write, a profile file on a network share, the speed of a write at any size, or that a test which passes could not be written to pass for a wrong reason: the six mutations show that the tests written against them can fail, not that nothing else is missing.

### The Windows secret store `FilenQ.Secrets.Windows` (2026-11-13, on top of commit `6a229ff29`; written, tested and committed afterwards)

All on one macOS arm64 machine, SDK 10.0.404. What the library is and what it is not: `docs/ARCHITECTURE.md`, 2.3, and `docs/DECISIONS/ADR-002-windows-secret-storage.md`. Facts about the Windows API were read from Microsoft's reference pages
of `CREDENTIALW`, `CredWriteW`, `CredReadW`, `CredDeleteW` and `CredFree`, and the five error codes the store reacts to were checked against Microsoft's published "System Error Codes" lists (5, 87, 1004, 1168, 1312, 2202).

| What | Result |
| :--- | :--- |
| first build of the test project | 2 analyzer errors: CA1001 (a test class owned a disposable fake) and CA1416 on `new WindowsSecretStore(null!)`, which overload resolution had bound to the public, Windows-only constructor (cast to the internal parameter type; this shows that the platform attribute really guards the public constructor). Then 0 warnings, including the source-generated P/Invoke code |
| first test run | 53 results: 36 passed, 17 skipped, 0 failed. The 17 are the tests of the real Credential Manager, which report themselves inconclusive off Windows. **No defect was found by the first run of the logic tests** (the library of the profile store, in contrast, had one) |
| the shared contract tests (13 methods of `filenq/tests/FilenQ.TestSupport/Secrets/SecretStoreContractTests.cs`) | run against three stores: the in-memory store (13 passed, in `FilenQ.Profiles.Tests`), the Windows store over a fake credential API (13 passed), and the Windows store over the real API (13 inconclusive here, never run) |
| mutation check, one defect at a time in `WindowsSecretStore.cs`, each followed by a build and a full run; the file was restored from a copy and its sha1 compared each time; every mutant built | **A** big-endian instead of little-endian on write: 10 tests failed. **B** the write buffer not cleared: 2 failed. **C** the read buffer not cleared: 1 failed. **D** the API called on the caller's thread: 1 failed, after 31 s (the test hangs until the fake's 30 s gate expires; that is the cost of the failure, not of the pass). **E** the logon-session error not mapped to `Unavailable`: 1 failed. **F** an empty secret accepted: 2 failed. **G** the length limit not enforced: 1 failed. **H** the target name put in the failure text: 6 failed. **J** an empty stored value returned as an empty string: 1 failed. **K** "not found" on read reported as a failure: 6 failed. **L** "not found" on delete reported as a failure: 3 failed. Afterwards the file was identical to the original |
| lock files | regenerated for the new projects; the diff is additive only (project references and `MSTest.TestFramework` for `FilenQ.TestSupport`, which now hosts the contract tests); `restore --locked-mode` passed afterwards |
| the whole library sequence of `docs/WINDOWS_BUILD_AND_TEST.md`, section 7, with the new project, `FILENQ_REQUIRE_INTEGRATION=1` and `FILENQ_REQUIRE_AOT_PROBE=1` | restore (locked): exit 0; build with `--no-incremental`: 0 warnings, 0 errors; probe publish (osx-arm64) and the NativeAOT warning gate: no warnings; `FilenQ.Connections.Tests` 58 of 58, `FilenQ.Sql.PostgreSql.Tests` 48 of 48, `FilenQ.UpstreamCharacterization.Tests` 11 of 11, `FilenQ.Profiles.Tests` 221 of 221, `FilenQ.Secrets.Windows.Tests` 53 results with 36 passed and 17 not executed; the result gates passed for the first four with `-FailOnNotExecuted` (each run gated on its own report: 58, 48, 11 and 221 executed) and for the fifth with an explanation of the 17 |
| the strict gate on the secret store results, as the Windows job uses it | exit 1, "17 test(s) were not executed ... but this job requires every test to run": on Windows the real-API tests cannot be skipped without failing the job |
| `actionlint` on `filenq-ci.yml` after the Linux and Windows steps for the new project were added | exit 0 |

What this does not show: **any call into the real Windows API.** That the imports bind, that Windows records a generic credential persisted for this computer only, that a missing credential gives error 1168, that a 1,280-character secret is stored, that it works from the packaged application,
under company policy or in a logon session without a credential set (a CI runner might not have one; error 1312). The layout test shows that the declaration agrees with Microsoft's field list, not that the field list agrees with the real header. The fake behaves as the documentation says,
and a documentation error would be copied into it. A mutation check shows that the tests written for the logic can fail, not that nothing else is missing.

## 3. What a status requires

The master prompt lists the values (`NOT STARTED`, `IN PROGRESS`, `BUILT UNTESTED`, `TESTED ON WINDOWS`, `VERIFIED`, `BLOCKED`) and says never to equate `BUILT UNTESTED` with `VERIFIED`. This is the project's reading of them.

| Status | Evidence required |
| :--- | :--- |
| `NOT STARTED` | no code |
| `IN PROGRESS` | code exists; the only evidence is from outside Windows (for example macOS tests) |
| `BUILT UNTESTED` | a Windows CI run compiled it; the run URL and commit are recorded; no Windows test covers it |
| `TESTED ON WINDOWS` | automated tests ran on Windows (executed, not skipped) or an authorized tester ran the acceptance steps; commit and report recorded; not every item below is shown |
| `VERIFIED` | each item of the master prompt's definition of done is shown on Windows with recorded evidence: the code, a usable interface, keyboard and accessibility, documented limitations, tests, Windows build evidence, no explorer regression, resource lifecycle, no raw secrets in logs, acceptance steps for the tester |
| `BLOCKED` | waiting for something that is named, with the person who can provide it |

## 4. Tests that do not exist yet

* Anything that exercises the application: no test starts the application and uses a FilenQ feature (no FilenQ feature is connected to it).
* The Windows paths of the scripts, in Windows PowerShell 5.1 and in PowerShell 7 on Windows. Every run so far used PowerShell 7.7.0; the runner images ship their own `pwsh`, whose version was not observed, and one version-dependent behavior has already been met (above).
* The sshd and PostgreSQL fixtures on Windows.
* Regression tests for explorer behavior (upstream has only the 13 Appium tests, and nothing has run).
* Long-running sessions, rapid open and close, weak network, suspend and resume, multi-monitor DPI, memory-leak checks (master prompt, section 9).

## 5. Per-milestone test plan

The closing evidence of each milestone is listed in `docs/IMPLEMENTATION_ROADMAP.md`. In every case the macOS or Linux library tests come first, then the Windows CI run, then the interactive test on an
authorized device with the checklist updated for that feature.
