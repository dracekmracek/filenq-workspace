# Windows build and test

How to get a Windows build of this repository, what each CI job proves, and how a tester installs it.
The developer works on macOS; WinUI 3, MSIX packaging and the C++ projects only build on Windows, so **every Windows build
happens in GitHub Actions** (workflow `Windows build`). Nothing in this document has been observed running yet:
see [IMPLEMENTATION_STATUS.md](IMPLEMENTATION_STATUS.md) for the current evidence.

## 1. One-time owner actions (nothing here has been done for you)

The agent that prepared this repository did not push anything and has no access to your GitHub account.

1. Create an empty GitHub repository for the project (private is fine).
2. Review `git log` and `git status`, then push `main` yourself. Pushing the tag `upstream-baseline-f6f35e7` is optional.
3. **Disable the upstream workflows that cannot work in your repository** (GitHub > Actions > select the workflow >
   `...` > Disable workflow). Their files are intentionally left untouched so upstream merges stay clean:

   | Upstream workflow | Why disable |
   | :--- | :--- |
   | `Files CD (Sideload Preview/Stable)`, `Files CD (Store Preview/Stable)` | manual only, but need upstream's signing and telemetry secrets |
   | `Format XAML` | reacts to a `/format` PR comment and, with a bot token, would push commits to PR branches |
   | `Files CI` | already skipped automatically (`github.repository_owner == 'files-community'`), leave it |

4. **Cost.** Public repositories use free hosted-runner minutes. In private repositories hosted Windows minutes have historically
   counted at a higher multiplier than Linux minutes and the free quota is limited; check current GitHub pricing before
   enabling the `push`/`pull_request` triggers. A full `build-x64` plus `smoke-test-x64` run is expected to take on the order of an
   hour of runner time, but **no run has been measured yet**. To avoid surprise bills, you can trigger only manually: remove the
   `push` and `pull_request` blocks from `.github/workflows/windows-build.yml`.

## 2. Running the build

GitHub > Actions > **Windows build** > Run workflow. Inputs:

| Input | Default | Meaning |
| :--- | :--- | :--- |
| `configuration` | `Release` | `Release` is the configuration upstream's own CI builds; we have not run it. `Debug` packaging is untested. |
| `run_interaction_tests` | on | install the artifact with our script, then run the upstream Appium smoke tests |
| `build_native_helpers` | off | also compile the C++ Launcher/OpenDialog/SaveDialog projects to validate the toolchain (not packaged) |
| `use_satori_gc` | on | upstream default. Turn off to build against the stock .NET runtime, e.g. to compare memory/pauses |

Automatic triggers: push to `main` and pull requests to `main` (documentation, spikes and `scripts/dev` are ignored).
Three more workflows are not part of the Windows build and have never run on GitHub either:
`Repository checks (Linux)` validates the workflow YAML, PowerShell syntax and the script tests whenever `scripts/**` or the FilenQ workflows change;
`FilenQ libraries` builds and tests the libraries under `filenq/` on Linux (real sshd and PostgreSQL) and on Windows (server-free tests only, because the fixtures are not ported; among them the profile store tests, which are the first test of how the profile file behaves on Windows: replace-by-rename, sharing modes, the exclusive lock, and the secret store tests, of which 17 use the real Windows Credential Manager and are required to run there, and the one test of the key files that only Windows can run: that the private key file which `SshKeyFiles` writes has a protected access list that names its owner alone (`SshKeyFilesTests`, category `WindowsOnly`; the Linux job and the macOS runs leave that category out, and the Windows job runs it);
`Documentation references` checks that the files and lines the documents cite exist. What they cover: `docs/TEST_MATRIX.md`.

## 3. What each job proves (and what it does not)

| Job | Green means | Does NOT mean |
| :--- | :--- | :--- |
| `Repository checks (Linux)` | workflow YAML parses and passes `actionlint`; PowerShell scripts parse, are ASCII and use a Windows PowerShell 5.1-compatible subset; the cross-platform script assertions pass (the count at the last local run is in `docs/TEST_MATRIX.md`) | anything about the Windows app or Windows-only cmdlets |
| `build-x64` | the solution restored, compiled (`-warnaserror`, as upstream) and was packaged into an MSIX bundle signed with an ephemeral self-signed certificate on a hosted Windows runner; the artifact was assembled | that the app starts, or works |
| `smoke-test-x64` | our installer script trusted the certificate, installed the package, and the **upstream** Appium tests (`SessionGetsInitialized` plus an Axe accessibility check) passed on the runner | RDP embedding, shell integration, DPI/multi-monitor, performance, correctness of any file operation |
| `native-helpers` (optional) | MSVC v145 and ATL exist on the runner and the five C++ projects compile in Release | that the helpers work, or that they are packaged |

A human test on a real Windows desktop is a separate, required step (see `WINDOWS_TEST_CHECKLIST.md`).

### Run summary

Each job writes a summary: machine description (OS, Visual Studio, MSVC), package file/size/SHA-256/identity/signer,
and the real test counters parsed from the TRX file. If something is missing there, it was not produced.

## 4. Artifacts

| Artifact | Contents | Retention |
| :--- | :--- | :--- |
| `filenq-windows-test-build-x64-<sha>-run<n>-a<attempt>` | the tester package (see section 5) | 14 days |
| `filenq-interaction-tests-x64-...` | compiled upstream UI tests used by the test job | 14 days |
| `filenq-build-logs-x64-...` | MSBuild binary logs (`.binlog`) and environment diagnostics | 7 days |
| `filenq-smoke-test-diagnostics-x64-...` | `appium.log` and `testResults.trx` | 14 days |

Binary logs can be opened with the MSBuild Structured Log Viewer. They may contain file paths and MSBuild properties;
do not publish them casually. No secrets are used by the workflow, and the signing key (PFX) is never uploaded.

## 5. The tester package and how to install it

The package is an **MSIX bundle signed with an ephemeral self-signed certificate** created for that single CI run.
This is a test-distribution mechanism, not a release signature:

* Windows only installs an MSIX when the signing certificate is trusted on the machine. The tester script adds the **public**
  certificate to `LocalMachine\TrustedPeople` after explicit consent (never to the Trusted Root store). That needs an elevated
  prompt once.
* The private key exists only on the CI runner during the job and is deleted at the end, so nobody can later sign new packages
  with it. The certificate expires after 90 days.
* For anything beyond a short-lived test (company devices, wider distribution) use a real code-signing identity
  (an enterprise CA certificate or Azure Artifact Signing). That is a later decision, scheduled in `docs/IMPLEMENTATION_ROADMAP.md` (M8).
* The same MSIX identity as upstream's Dev build is kept on purpose (`FilesDev`, publisher `CN=Files`, family name
  `FilesDev_ykqwq8d6ps0ag`): upstream's UI tests hard-code that application id. The identity differs from the Store build
  of Files, so the two should install side by side (not yet observed). Changing the identity is a deliberate later task,
  together with the tests.

The artifact contains `Install-FilenQTest.ps1`, `Uninstall-FilenQTest.ps1`, `RUN_WINDOWS.md` (generated, with the real identity,
commit and run URL), `BUILD_INFO.json`, `SHA256SUMS.txt`, the public `.cer`, the package and its dependency packages.
`RUN_WINDOWS.md` is the tester's instruction sheet and says plainly that the build is not yet human-tested.

An MSIX build of Files is **not** a portable unpackaged app: the application depends on package identity and a manifest-registered
out-of-process server, so an unpackaged self-contained build is not feasible without a deep rework (evidence in
[ARCHITECTURE.md](ARCHITECTURE.md)).

## 6. Troubleshooting a first run

Nothing in `windows-build.yml` has run on GitHub yet, so the first run may fail for reasons only the runner can reveal. Where to look:

1. `Machine diagnostics` steps and the `environment-*.txt` files: confirm Visual Studio, MSVC v145, ATL, SDK versions.
2. The failing step's log, then `restore.binlog` / `build-package.binlog` from the logs artifact.
3. Typical suspects, in order of likelihood:
   * a pinned tool or SDK version the runner image does not provide (`global.json` pins .NET SDK `10.0.403`);
   * the `-warnaserror` gate failing on a warning that upstream's own CI tolerates through a different toolchain patch level;
   * the `PublishWithSatoriGC` MSBuild SDK or its runtime packs failing to restore (re-run with `use_satori_gc` off to isolate);
   * Native AOT publishing of `Files.App.Server` needing MSVC/Windows SDK pieces that are missing;
   * the signing step: the manifest publisher must equal the certificate subject (the workflow reads it from the manifest);
   * `Add-AppxPackage` failures in the test job, with the hint text printed by `Install-FilenQTest.ps1`;
   * **FilenQ's own code in `Files.App`**, which no Windows compiler has seen (`UPSTREAM.md`, `docs/KNOWN_LIMITATIONS.md`, F1): the XAML of the Hosts page (`src/Files.App/Workspace/Hosts/HostsPage.xaml`) and the `x:Bind` code generated for it,
     the `ProjectReference` from `Files.App.csproj` to `filenq/src/FilenQ.Profiles` (a plain `net10.0` project inside a Windows application: restore, the `-warnaserror` gate, the lock files and `PublishReadyToRun` all pass through it), NativeAOT or
     CsWinRT warnings in the new classes, and the generated command manager (`OpenHostsAction` is found by a source generator). The C# was compiled off Windows by the semantic check (section 7), so an error here is more likely in the XAML, the project reference or the generators.
4. Send the failing step log and the diagnostics file back; do not "fix" by adding `continue-on-error`.

## 7. Local checks on macOS

Scripts, workflows and documents:

```bash
scripts/dev/bootstrap-tools.sh          # pinned, checksum-verified tools into .tools/ (git-excluded)
source scripts/dev/env.sh               # PATH + telemetry opt-out for this shell only
actionlint .github/workflows/windows-build.yml .github/workflows/repository-checks.yml \
           .github/workflows/filenq-ci.yml .github/workflows/docs-references.yml
pwsh -NoProfile -File scripts/ci/Test-PowerShellSyntax.ps1
pwsh -NoProfile -File scripts/ci/tests/Test-CiScripts.ps1
pwsh -NoProfile -File scripts/ci/Test-DocReferences.ps1
pwsh -NoProfile -File scripts/dev/Test-FilenQXaml.ps1     # FilenQ's own XAML pages against their C#, as text (below)
```

The libraries under `filenq/` (the same sequence the Linux job of `filenq-ci.yml` runs). The integration tests start an unprivileged OpenSSH `sshd` and a PostgreSQL server
on loopback with throwaway keys and certificates. They need `sshd` and `ssh-keygen` (found in the usual system locations, or set `FILENQ_TEST_SSHD` and `FILENQ_TEST_SSH_KEYGEN`) and the PostgreSQL
server binaries (Homebrew `postgresql@17` or `@16` and the Debian layout are searched, or set `FILENQ_TEST_PG_BIN`). With `FILENQ_REQUIRE_INTEGRATION=1` a missing tool fails the run instead of
skipping the test, and with `FILENQ_REQUIRE_AOT_PROBE=1` and `FILENQ_AOT_PROBE_EXE` a missing probe binary fails it too:

```bash
export FILENQ_REQUIRE_INTEGRATION=1 FILENQ_REQUIRE_AOT_PROBE=1 FILENQ_AOT_PROBE_EXE="$PWD/artifacts/aot-probe/FilenQ.NativeAot.Probe"
dotnet restore filenq/FilenQ.slnx --locked-mode
dotnet build filenq/FilenQ.slnx --no-restore --configuration Release
mkdir -p artifacts                      # git-ignored
dotnet publish filenq/spikes/FilenQ.NativeAot.Probe/FilenQ.NativeAot.Probe.csproj --configuration Release \
    -p:ProbeRuntimeIdentifier=osx-arm64 --output artifacts/aot-probe 2>&1 | tee artifacts/aot-publish.log
pwsh -NoProfile -File scripts/ci/Assert-NoAotWarnings.ps1 -LogPath artifacts/aot-publish.log -Title 'NativeAOT publish (osx-arm64)'
dotnet test --project filenq/tests/FilenQ.Connections.Tests/FilenQ.Connections.Tests.csproj --no-build --configuration Release -- --filter "TestCategory!=WindowsOnly"
dotnet test --project filenq/tests/FilenQ.Sftp.Tests/FilenQ.Sftp.Tests.csproj --no-build --configuration Release
dotnet test --project filenq/tests/FilenQ.Remote.Tests/FilenQ.Remote.Tests.csproj --no-build --configuration Release
dotnet test --project filenq/tests/FilenQ.Ftp.Tests/FilenQ.Ftp.Tests.csproj --no-build --configuration Release
dotnet test --project filenq/tests/FilenQ.Terminal.Tests/FilenQ.Terminal.Tests.csproj --no-build --configuration Release -- --filter "TestCategory!=WindowsOnly"
dotnet test --project filenq/tests/FilenQ.Sql.PostgreSql.Tests/FilenQ.Sql.PostgreSql.Tests.csproj --no-build --configuration Release
dotnet test --project filenq/tests/FilenQ.Databases.Tests/FilenQ.Databases.Tests.csproj --no-build --configuration Release
dotnet test --project filenq/tests/FilenQ.UpstreamCharacterization.Tests/FilenQ.UpstreamCharacterization.Tests.csproj --no-build --configuration Release
dotnet test --project filenq/tests/FilenQ.Profiles.Tests/FilenQ.Profiles.Tests.csproj --no-build --configuration Release
dotnet test --project filenq/tests/FilenQ.Secrets.Windows.Tests/FilenQ.Secrets.Windows.Tests.csproj --no-build --configuration Release
```

The SFTP tests also use `lsof` (found in `/usr/sbin` or `/usr/bin`) in one test that counts the files the server's processes hold open; without `lsof` that test reports itself inconclusive. They take between three and four minutes on the development machine (187 s, 196 s and 204 s in the three complete passing runs recorded in `docs/TEST_MATRIX.md`, section 2) and start one `sshd` per test (unprivileged, on loopback, throwaway keys); a few of them freeze and resume the server's connection processes, which only works for descendants of the `sshd` they started. Four of them check that a set-group-id bit sent to the server arrives; the system drops that bit when the group of the folder is not one of the user's groups, so they need `TMPDIR` to point at a folder of the user's own (the default of a macOS login does; without `TMPDIR` .NET uses `/tmp`, whose group is `wheel`) and report themselves inconclusive otherwise, which the strict gate turns into a failure on purpose.

The FTP tests (`FilenQ.Ftp.Tests`, 550 results) start a real FTP server, `pyftpdlib` with pyOpenSSL, written in Python and driven by `filenq/tests/FilenQ.TestSupport/Oracles/ftp_oracle.py`: `scripts/dev/bootstrap-tools.sh ftp` makes the throwaway environment `.tools/ftp-venv` from `filenq/tests/FilenQ.TestSupport/Oracles/ftp-oracle-requirements.txt` (the hash of every file is checked; `pip` needs the network once) and the fixture finds it there, or takes the interpreter from `FILENQ_TEST_FTP_PYTHON`. Without Python and the packages the tests that need the server report themselves inconclusive, and with `FILENQ_REQUIRE_INTEGRATION=1` they fail instead; the tests that use the scripted server and those that need none run anyway. They took 128 seconds in the last full run (`docs/TEST_MATRIX.md`, section 2, "FTP and FTPS, slice F1").

The remote layer tests start one `sshd` per test in the same way and take about two minutes. One of them (a rename that changes the case of a name only) needs a file system that tells `a` from `A`; the default volume of a Mac does not, and the test then reports itself inconclusive, which `Assert-TrxResults.ps1 -FailOnNotExecuted` correctly turns into a failed gate. To run it on a Mac, make a case-sensitive volume, point `TMPDIR` at it for one run and detach it afterwards (the Linux job needs nothing, its file system is case-sensitive):

```bash
hdiutil create -size 200m -type SPARSE -fs 'Case-sensitive APFS' -volname fqcs /tmp/fqcs.sparseimage
hdiutil attach -nobrowse -mountpoint /tmp/fqcs /tmp/fqcs.sparseimage
TMPDIR=/tmp/fqcs/ dotnet test --project filenq/tests/FilenQ.Remote.Tests/FilenQ.Remote.Tests.csproj --no-build --configuration Release
hdiutil detach /tmp/fqcs
```

Replace `osx-arm64` with the runtime identifier of the machine. The last run of this sequence and its exact results are in `docs/TEST_MATRIX.md`, section 2.

Three upstream libraries can also be compiled on macOS with the Windows targeting pack. This is a pre-check before a CI run (it catches errors in those libraries and in package resolution) and it is not Windows
evidence: no test exists for them and nothing is run.

```bash
source scripts/dev/env.sh
for p in Files.SourceGenerators Files.Shared Files.Storage; do
    dotnet build "src/$p/$p.csproj" --configuration Release -p:EnableWindowsTargeting=true -p:Platform=x64
done
```

What happened when each upstream library project was built that way (2026-11-13, macOS arm64, SDK 10.0.404, `Release`, `x64`; each build included its package restore):

| Project | Result |
| :--- | :--- |
| `Files.SourceGenerators` (`netstandard2.0`) | succeeded, 0 warnings, 0 errors |
| `Files.Shared` (`net10.0`) | succeeded, 0 warnings, 0 errors |
| `Files.Storage` (`net10.0-windows10.0.26100.0`) | succeeded, 0 warnings, 0 errors |
| `Files.App.Controls` (WinUI) | **failed**: the XAML compiler of `Microsoft.WindowsAppSDK.WinUI` 2.6.5 (`XamlCompiler.exe`, in its `net472` folder) answered "cannot execute binary file", and the build stopped with "XamlCompiler output file ... was not created" |
| `Files.App.Server`, `Files.App.BackgroundTasks` | **failed**: `cswinrt.exe` 2.3.1, a Windows executable, answered "cannot execute binary file" |
| `Files.App` | not tried: it depends on the projects that failed |

What follows for the work split, from these three cases only: a library without XAML or WinRT components, even one that targets Windows, compiled off Windows; the projects with XAML or a WinRT component did not. The C++ projects were not tried.

### The C# of `Files.App` without XAML: the semantic check (added 2026-11-13)

The failures in the table above stop at two Windows executables, the XAML compiler and `cswinrt.exe`. The C# itself can still be compiled by the SDK's own compiler if what those two tools
generate is left out, and what is new compared with a recorded baseline can be listed. That is what `scripts/dev/Invoke-SemanticCheck.ps1` does:

```bash
source scripts/dev/env.sh
pwsh -NoProfile -File scripts/dev/Invoke-SemanticCheck.ps1      # about 25 seconds once the packages are restored; exit 1 = new diagnostics
```

It generates three throwaway projects under `artifacts/semcheck` (git-ignored) and builds them in order, each with the NuGet packages of the real project:

1. `Files.App.Controls` as a reference assembly: the compiler compiles no method bodies, so a member generated from XAML cannot fail it. It must build with no error.
2. `Files.App.Server` as a reference assembly, standing in for the types that the real build projects from the Server's metadata. It must build with no error.
3. `Files.App` compiled completely, method bodies included, against 1 and 2, `Files.Shared`, `Files.Storage`, the `Files.SourceGenerators` analyzer and, since the Hosts tab, the FilenQ projects that `Files.App.csproj` references (the script reads the
   `ProjectReference` entries that point into `filenq/` and compiles those sources into the same run; a FilenQ XAML page gets a stub `InitializeComponent`, written to `artifacts/semcheck/FilenQXamlStubs.cs`).

Three things are stand-ins written by the script, because the real source is not available here: `ContentExternalOutputLink` (cswinrt generates it), `ServerFactoryCache` (a generator output that needs the cswinrt projection) and the
`Strings` class. The `Strings` class comes from a generator in `Files.SourceGenerators` that recognizes only Windows-style paths (`en-US\Resources`), so on macOS it generates nothing; the script rebuilds the class from `Resources.resw` with the same
naming rules (1497 members), which means a new `Strings.Key` is checked against the real resource file.

A tree of unmodified upstream is not free of errors in this setup: whatever the XAML compiler would have generated is missing. The baseline in `scripts/dev/semantic-check-baseline.tsv` (tracked) records what that looks like:
723 errors, 27 warnings, 259 distinct. I read the non-obvious ones: they are `InitializeComponent`, the `x:Name` fields of a page's own XAML, `Bindings` (generated for `x:Bind`), a type name used where the XAML compiler would
have declared a field of the same name, and members reached through such a field; I did not trace each one to a line of XAML. A run reports only what is not in the baseline or occurs more often than in it, and exits 1 in that case.
Baseline mode (`-Mode Baseline`) refuses to run when `src/` differs from the upstream baseline tag, so that a change cannot hide its own errors in the baseline; it must be regenerated after an upstream merge, with the same SDK and package versions.

Observed on 2026-11-13 (macOS arm64, SDK 10.0.404): on the unmodified tree a run reports 0 new diagnostics. A mutation test changed `TabBarItemParameter.cs` (a string returned as `int`, a nonexistent `Environment` member, a dereference of a
possibly null string) and added a file using a `Strings` key that does not exist; the run reported all four as new, with file, line and column, and the files were restored to the same checksum.

The same run ends with a second, separate check, `scripts/dev/Test-FilenQXaml.ps1`, which reads FilenQ's own XAML (`src/Files.App/Workspace`) as XML and its C# as text. It finds a handler that the code-behind does not have (by name; not its signature), an `x:Bind`
path whose first member does not exist in the page or in the `x:DataType` of a template, or that continues through FilenQ's types to a member that does not exist, a static `x:Bind` path to a missing member, a `{Binding}` (refused: reflection binding does not work in the
NativeAOT build), a `StaticResource` or `ThemeResource` key that no upstream XAML defines or uses, an `x:Class` without a partial class, an unknown `x:DataType`, and malformed XML. It refuses what it does not understand instead of passing it. Thirteen deliberate defects were all reported
(`docs/TEST_MATRIX.md`, "The workspace tab and the Hosts tab"). It checks no property name or value, control type, template part or layout, and it checks no upstream XAML. **A pass is not proof that the XAML compiles.**

What the semantic check does not do: it compiles no `.xaml` (the text check above is a different, weaker thing), so a misspelled property or control in XAML is invisible to it; it checks no method body of `Files.App.Controls` or `Files.App.Server` and does not compile
`Files.App.BackgroundTasks`; a new use of a member that the XAML compiler generates cannot be told apart from an old one with the same message (new code should not use `x:Name` members); it runs nothing. A pass is not a Windows
build and changes no status in `docs/IMPLEMENTATION_STATUS.md`. FilenQ UI written in C# is checked by it; FilenQ UI written in XAML gets only the text check.

These prove syntax, the cross-platform logic of the scripts and the behavior of the libraries on macOS only. WinUI, MSBuild packaging, certificate stores and
`Add-AppxPackage` cannot run on macOS.

## 8. Pinned versions in the workflow

| Item | Version | Source |
| :--- | :--- | :--- |
| Runner image | `windows-2025-vs2026` | same label as upstream CI |
| .NET SDK | `10.0.403` (roll-forward allowed) | upstream `global.json`, installed by `actions/setup-dotnet` |
| Target framework | `net10.0-windows10.0.26100.0`, minimum Windows 10.0.19041.0 | upstream `Directory.Build.props` |
| Windows App SDK / runtime | `2.6.5` | upstream `Directory.Packages.props`; the installer URL is derived from it |
| C++ toolset | `v145` (needs ATL) | upstream vcxproj files |
| GitHub Actions | pinned to commit SHAs with the tag in a comment | `.github/workflows/windows-build.yml` |
| Appium / driver | `appium@3`, `appium-windows-driver@6` (floating within the major) | same as upstream |

## 9. What a person should try on a Windows device: the terminal

Written 2026-11-22. **Nothing below has been done by anybody**: the terminal tab was never compiled on Windows, and the local shell never ran there (`docs/KNOWN_LIMITATIONS.md`, K10 and K20 to K26). CI can show that the solution builds and that the 7 tests of the real pseudo-console pass (the Windows job of `filenq-ci.yml`, step "Test - FilenQ.Terminal (the real pseudo-console ...)" and its strict gate); it cannot show that the tab draws a terminal. Use only synthetic hosts and your own computer (`docs/SECURITY_MODEL.md`); never a production host.

1. **Start.** Open the Hosts tab and press **Local terminal**. With one shell installed a tab opens at once, with several a menu lists them. Expected: a tab named after the shell with a prompt in the folder of your profile. Look for: the message "its files are missing from the installation" (K21), a WebView2 message, an empty tab.
2. **Typing and size.** Type a command and press Enter; resize the window and the splitter of the tab strip; run `[Console]::WindowWidth` in PowerShell, or `mode con` in Command Prompt. Expected: the answer matches what the tab shows, at every size.
3. **A full-screen program.** In WSL (or an SSH terminal on a test host): `vim`, `tmux` and `htop`. Expected: they draw correctly, keys and resizes reach them, and Ctrl+C ends what runs.
4. **A flood.** `Get-ChildItem C:\Windows -Recurse` or `type` of a large file. Expected: the window stays responsive, the tab does not freeze when you switch to another tab and back, and the output ends where the program ends. Write down what you saw if it did not.
5. **The end of the program.** Run `exit 3`. Expected: a notice "The program in the terminal ended with exit code 3." and a button **Start again** that starts a new shell. Run `exit` or `exit 0`: "The program in the terminal ended."
6. **Closing ends everything.** Start `ping -t 127.0.0.1` (or any long program) in the shell, close the tab without stopping it, and look in Task Manager. Expected: no `ping.exe`, no `powershell.exe` or `cmd.exe` of that terminal and no `conhost.exe` or `OpenConsole.exe` that it left behind. Do the same by closing the application.
7. **Restoring.** With two terminal tabs open, restart the application. Expected: the tabs come back as "This terminal is not started" (or "not connected" for SSH) with a button, and nothing starts or asks for a password by itself (K18); the button works.
8. **SSH.** Open a terminal on a synthetic test host (**Open terminal** on its row). Expected: the question about the host key before any password, the shell, a resize, and the notice "The connection to ... was lost." when the test server is stopped (K2: a server that is only frozen is not noticed).
9. **Paste, links and titles.** Paste three lines (a question with the text must appear), paste one word (no question), click a link printed by `echo http://example.com` with Ctrl held (a question with the address), set a title (`$Host.UI.RawUI.WindowTitle = 'x'`; the tab and the window title follow).
10. **The keyboard.** With the focus in the terminal: do the shortcuts of the application (new tab, close tab) work, can the focus be moved out of the terminal and back by keyboard, do Tab, the arrow keys, Alt combinations and an input method reach the program (K20).
11. **A computer without WebView2** (a clean virtual machine): expected: a message in the tab and no crash.
12. **Cost.** With one and then four terminals open and idle, write down the memory and the number of processes of the application in Task Manager (nothing about this was measured: ADR-003).

Report each step as done or failed, with what you saw. A step that fails is a bug to fix before the terminal is called anything above `BUILT UNTESTED`; what each status requires is in `docs/TEST_MATRIX.md`, section 3.

## 10. What a person should try on a Windows device: the SQL tab

Written 2026-11-22; steps 29 to 45 (the list of objects, the structure and the rows of a table) were added 2026-11-23 and steps 46 to 61 (the export of rows to a CSV file) 2026-11-24. **Nothing below has been done by anybody**: the SQL tab, its list of objects, structure and rows views, the dialog of a database and the buttons of the Hosts tab were never compiled by the XAML compiler and nobody has seen them (`docs/KNOWN_LIMITATIONS.md`, L1). Use a **synthetic PostgreSQL server that you may use** (a local one, or a container on a test machine), never a production database: the steps change data in step 6, in steps 20 to 28, in steps 29 to 45 (step 29 prepares their data with `psql`, steps 38, 39 and 44 change it with `psql` and steps 40 and 42 from the tab) and in steps 46 to 61 (step 46 prepares their data with `psql`; steps 47 to 60 write files into folders of the test machine, steps 51 and 57 change data from the tab, and step 58 needs an entry that is marked as production and is **synthetic**). CI can show only that the solution builds and that the library tests that need no server pass.

1. **Add a database.** In the Hosts tab press **Databases** on a host row, then **Add PostgreSQL database...** and fill in the database, the user name, the address (empty is the host's own) and the port; choose **Directly** (or **Through the SSH login ...** for a server behind an SSH test host). Expected: the dialog offers "Ask every time" (the default) or "Save in the Windows Credential Manager" for the password, with a box that stays disabled until saving is chosen, and says that the certificate is always checked; a missing user name or database is refused without closing the dialog; the entry appears in the menu of **Databases**.
2. **Connect.** Press **SQL** on the row. Expected: a tab "database on host", the status "Connecting to ...", a question for the password (and first for the host key when the database is behind an SSH test host), then "Ready." with READ-ONLY and the server version. A wrong password: asked again, up to three times, then a message that the server refused the login. A server whose certificate is not trusted: a message that says where to put the authority file, and nothing is sent.
3. **Run.** Type `select generate_series(1, 5000) as n, repeat('x', 100) as short_text` and press F5. Expected: a grid of 1,000 rows with a note that only the first 1,000 are shown, scrolling that stays smooth, columns that fit, a vertical scroll bar that can be reached (L1: it may sit out of sight at the right edge of a wide grid until the grid is scrolled sideways). Run `select repeat('x', 10000) as long_text`: one row, the cell cut at 4,096 characters with a note, and a preview of 200 characters on one line. Select the text of one statement of several and run it: only the selection runs. Press Ctrl+Enter: the same as F5.
4. **Stop.** Run `select pg_sleep(60)` and press **Stop**. Expected: the statement is stopped at once, the status says so, and the next statement runs.
5. **Several results.** Run `select 1; select 2, 3;`. Expected: a selector with two results; the grid follows the choice. With changes forbidden, run `create table filenq_probe (id int)`: the server refuses it (SQLSTATE 25006, read-only transaction) and the tab says so in the server's words.
6. **Allow changes.** Press **Allow changes**. Expected: a question that names the host; for a host marked Production you must type its name exactly and the button stays disabled until you do; **Keep read-only** (the default button) leaves the connection as it was. After **Allow changes**: the badge reads CAN CHANGE DATA and an `insert` into a table of your test database works. A transaction opened by `begin` in one run stays open in the next since slice L4 (steps 20 to 28).
7. **Copy.** Select rows with Ctrl+A, press Ctrl+C and paste into a text editor: tab-separated text of the selected rows. Expected: Windows clipboard history (Win+V) does not list it (L13).
8. **Cell details.** Tap a cell with a long value and one with NULL. Expected: the value in the box below; the NULL drawn faint and not mistaken for the text "NULL".
9. **Lost connection.** With the database behind an SSH test host, stop the SSH server while the tab is Ready. Expected: "The connection was lost." and a way to connect again; a statement that was running says it may or may not have been carried out. With a direct connection, stop the database server and run a statement: a failure in words, the window goes to the lost state and offers to connect again (L4, L10).
10. **Restoring.** With a SQL tab open, restart the application. Expected: the tab returns as "This SQL window is not connected" with a button, and nothing asks for a password by itself; the text of the editor is gone (L3).
11. **Closing.** Close a SQL tab while a statement runs. Expected: no question, the connection ends; look at the server's activity (`select * from pg_stat_activity`) to see that the session is gone.
12. **Edit and remove.** **Databases**, then the entry, then **Edit...** and **Remove...** (the entry goes, the database itself is not touched). Expected: an edited entry is used by the next connection of a tab that was already open (a tab connects from the host as it is saved when it connects).
13. **The keyboard and the screen reader.** Tab through the header, the editor, the grid and the buttons; every control should have a name; the grid should be usable without a mouse (L1).
14. **Cost.** With one and then four SQL tabs open on a table of 1,000 rows, write down the memory of the application and how long the grid takes to appear (nothing was measured).
15. **Save a password (slice K; the dialog, its texts and the question about a refused saved password are new code that was never compiled by the XAML compiler or seen).** In the dialog of a database choose "Save in the Windows Credential Manager", type the test password and save. Expected: an entry appears in the Windows Credential Manager (Windows Credentials) for this computer only (write down its name; it must not be an enterprise or roaming credential); the host file, the log and the clipboard do not contain the password; the password box has no button to show what was typed and is empty when the dialog is closed. This is the first write into `WindowsSecretStore` from this dialog: write down the exact text of every error ("The password or passphrase could not be saved in the Windows Credential Manager: ...").
16. **Connect with a saved password.** Press **SQL** on the row. Expected: no question for the password (for a database behind an SSH test host only the question for the key of the server, when it is not trusted yet). A server that trusts the login should never read the saved password (no test on macOS makes such a server; in the code the password is read only when the server asks for one).
17. **A saved password that the server refuses.** Change the password of the account on the test server. Expected: the tab asks, and the question says that the **saved** password was refused, that it stays saved until it is replaced with **Edit...** of the database, and that what is typed in the question is not saved; the next connection asks again; after **Edit...** with the new password saved, the next connection asks nothing.
18. **Saving without typing, replacing, forgetting.** For a new database (or one set to "Ask every time") choose "Save in the Windows Credential Manager" and leave the box empty: the dialog says to type the password or to choose "Ask every time", and saves nothing. For a saved database an empty box keeps the password and a typed one replaces it; choosing "Ask every time" and removing the database each delete the entry in the Credential Manager (check it after each step). Delete the saved entry by hand: the tab asks as for "Ask every time" and shows no error about saving.
19. **Change the address or the port of a database that has a saved password.** Expected, by design (L2): the password is kept. Write down whether the dialog shows that in any way, and what the tab does when the address is changed to a server with another certificate (it must refuse and send nothing).
20. **Begin, Commit and Roll back (slice L4; the buttons, the badges and the notices are new code that was never compiled by the XAML compiler or seen).** With a connection that may change data (step 6) and a test table (`create table filenq_probe (id int)`), press **Begin**. Expected: the badge IN A TRANSACTION appears, **Begin** is off, **Commit** and **Roll back** are on, **Allow changes** is off, and the status line says that the statement ran. Run `insert into filenq_probe values (1)` and then `select count(*) from filenq_probe`: the tab sees 1 row, while a **second session** (`psql` as the same user) sees 0 until **Commit** is pressed. After **Commit**: the badge goes, **Begin** and **Allow changes** are on again, and the second session sees 1. Repeat with `insert ... values (2)` and **Roll back**: the badge goes and the second session still sees 1 row.
21. **A transaction written in SQL (L4).** Run `begin;` alone: the badge appears as if the button had been pressed; run `commit;`: it goes. Run `begin; select 1/0;` as one run: the error is shown in the server's words and the badge reads TRANSACTION FAILED (a block that the person's own statement failed); **Begin** and **Commit** are off and **Roll back** is on; run `select 1`: a notice says that the transaction failed and nothing is sent; press **Roll back**: the badge goes.
22. **A statement that fails or is stopped inside a transaction (L4).** Press **Begin**, run `insert into filenq_probe values (10)`, then `select 1/0` as a run of its own: the error is shown, and the badge **stays** IN A TRANSACTION (the statement undid itself and not the transaction). Run `insert into filenq_probe values (11)` and press **Commit**: the second session sees the rows 10 and 11. Then **Begin**, `insert into filenq_probe values (20)`, `select pg_sleep(60)` and **Stop**: the statement stops at once and the badge stays; press **Roll back**: there is no row 20.
23. **Read-only mode (L4).** Connect without changing anything. **Begin** works; an `insert` inside the transaction is refused by the server (SQLSTATE 25006) and the badge stays IN A TRANSACTION; `select 1` works; **Roll back** works.
24. **Closing with a transaction open (L4).** Press **Begin**, run `insert into filenq_probe values (30)` and close the tab. Expected: no question; in the second session `select * from pg_stat_activity` no longer lists the session and there is no row 30. Do the same by closing the application.
25. **A connection that the server ends (L4, L10).** Press **Begin**, run `insert into filenq_probe values (31)`, and from the second session end the tab's session with `select pg_terminate_backend(pid) from pg_stat_activity where application_name = 'FilenQ' and pid <> pg_backend_pid()`. Expected: nothing changes in the tab while it is idle (a direct connection is not watched); run `select 1`: the status says that the connection was lost, the notice gives what the server said (terminating connection due to administrator command) and that the transaction that was open is gone, the badge goes, the buttons are off and **Connect** is offered; **Connect** makes a new session with no transaction, and `select count(*) from filenq_probe` shows no row 31. Repeat after `set idle_in_transaction_session_timeout = '5s'` in the tab and a **Begin**, waiting ten seconds: the next statement reports the loss in the server's words about the timeout.
26. **A transaction through an SSH test host (L4, L10).** With the database behind an SSH test host: **Begin**, `insert into filenq_probe values (32)`, then stop the SSH server. Expected: the tab says at once that the connection was lost and that the transaction is gone, and the second session sees no row 32.
27. **A transaction that is left open (L4).** **Begin**, an `insert`, and leave the tab alone for an hour (or set `idle_in_transaction_session_timeout` low): write down what the tab shows while the session waits and after the server ended it (nothing is shown until the next statement) and whether other sessions are held up by the open transaction (they are, for rows it locked).
28. **The grid after a rollback (L4).** After a **Roll back** the grid still shows the rows of the last result until the next run: write down whether that confuses.
29. **Prepare data for steps 30 to 45 (slice O3; with `psql` as a second session, not from the tab, which can stay read-only for these steps).** In the synthetic database, as the user of the database entry: `create schema filenq_t; create table filenq_t.items (id int primary key, name text not null, note text); insert into filenq_t.items select g, 'item ' || g, case when g % 10 = 0 then null else repeat('x', 300) end from generate_series(1, 5000) g; analyze filenq_t.items; create table filenq_t.loose (a int, b text); insert into filenq_t.loose select g, 'row ' || g from generate_series(1, 1000) g; create view filenq_t.late_items as select id, name from filenq_t.items where id > 4000; create sequence filenq_t.counter; create table filenq_t.empty_table (id int primary key); create table filenq_t.shrinking (id int primary key); insert into filenq_t.shrinking select generate_series(1, 300); create table filenq_t.doomed (id int primary key); create table filenq_t.wide (id int primary key, a text, b text, c text, d text, e text); insert into filenq_t.wide select g, repeat('w', 5000), repeat('w', 5000), repeat('w', 5000), repeat('w', 5000), repeat('w', 5000) from generate_series(1, 200) g; create table filenq_t.U&"fake\202Etxt.exe" (id int);` Without the last statement the steps still work, except the part of step 41 about the hidden character.
30. **The list of objects (slice O3c; the list, its texts and its keys are new code that was never compiled by the XAML compiler or seen).** Connect (step 2). Expected: left of the right-hand side a list named "Objects of the database" with a box "Filter by name", the **System** toggle and a refresh button above it; "Reading the objects..." while it reads; then the schemas of the user (`public` and `filenq_t`) and none of PostgreSQL's own; the splitter between the list and the right-hand side can be dragged; the right-hand side has the buttons **Query** and **Structure** and no **Rows** button yet.
31. **Open and close.** Open `filenq_t` with a click on the sign in front of its name, with a double tap on the name, or with the Enter or Right key; close it with the same click or tap, with Enter or with the Left key. Expected: "Reading..." below the schema for a moment, then the groups by kind (tables, views, sequences) with the number of their items; a group opens and closes the same way; a click, or a double tap, on a sign changes the line once and not twice; the line that has the focus keeps it, and the selection stays on the same object, while the list changes; the screen reader reads a line as "name, open" or "name, closed".
32. **Filter, System and refresh.** Open the schema and its groups, then type `item` in the filter box. Expected: about a third of a second after the last key the list narrows to the relations that match in the schemas that are open (`items` and `late_items`); something that matches nothing says "Nothing matches the filter."; an emptied box brings the list back with the same schemas open; a schema that is closed is not searched until it is opened (L23). Press **System**: `information_schema`, `pg_catalog` and the other schemas of PostgreSQL appear after the user's; press it again and they go. Press the refresh button: the list is read again and what was open stays open.
33. **Structure.** Select `items` with one click and press **Structure**. Expected: the title `filenq_t.items`, "Table", the owner, "About 5,000 rows, as the server estimates; the number of rows is not counted.", the size on disk, the columns `id`, `name` and `note` with their types and what is not null, the index `items_pkey` and the constraint "Primary key". Select `late_items`: its columns and "Query of the view" with the text of the query and its line breaks, and no indexes or constraints. Select `counter` (a sequence): no list of columns. Select `filenq_t` itself: "Schema" and its owner. With nothing selected: "Select a table, a view or a sequence in the list to see how it is made."
34. **The rows.** Open the rows of `items` with a double tap on its name, with Enter on it, or with **Show the rows** in its context menu (right click). Expected: the right-hand side switches to the rows; a button "Rows: items" (tooltip `filenq_t.items`) appears next to **Query** and **Structure**; the title `filenq_t.items`; 200 rows in a grid like that of step 3, with the NULLs of the `note` column faint; "Rows 1 to 200, and more after them." and the time; a tap on a cell shows its value in the box below the grid and Ctrl+C copies rows as in steps 7 and 8; **Query** and **Structure** show again what they showed. A sequence and a schema cannot be opened as rows: Enter on `counter` does nothing.
35. **Paging.** Press **Next page** twice, **Previous page** and **First page**; then choose 50, 500 and 1,000 in "Rows per page". Expected: "Rows 201 to 400, and more after them." and so on; **First page** and **Previous page** are off on the first page; at 200 rows per page the last page reads "Rows 4,801 to 5,000." and **Next page** is off; while a page is read, the page that was shown stays, dimmed, with a progress ring; a new page size starts at the first row of the page that was shown (the position text says which) and reads "Reading the rows..." until it arrives; **Read this page again** reads the page that is shown once more. Then press **Next page** as fast as you can ten times: it should end on a page that was asked for and never show a mixture of two pages; write down whether the buttons lag.
36. **A table without a key, and a view.** Open the rows of `loose` at 100 rows per page. Expected: a warning "The server promises no order of these rows: this has no primary key. When rows change while you go from page to page, a row can show up twice or not at all."; at 1,000 rows per page all the rows fit into one page and the warning goes. Open `late_items` at 200 rows per page: its 1,000 rows (4,001 to 5,000) page like those of a table, with the same warning, because a view has no key.
37. **Wide rows.** Open the rows of `wide` (200 rows of five columns of 5,000 characters) at 200 rows per page. Expected: a note that values were cut (a value is shown up to 4,096 characters, and the box below the grid says that a cut value was cut) and "The rows are so wide that only N of them fit into one page. The next page goes on right after them." with N below 200; **Next page** continues with the row after the last one that was shown (look at the `id` column: no row missing and none twice) and **Previous page** returns to exactly the page that was left. Write down how long a page takes and how the grid scrolls.
38. **An empty table, a table that goes away, rows that go away.** (a) Open `empty_table`: an empty grid and "The table has no rows." (b) Open `doomed`, run `drop table filenq_t.doomed;` in `psql` and press **Read this page again**: "This table is not there any more" and "It was dropped or renamed since it was opened. Refresh the list of objects."; press the refresh button of the list: `doomed` is gone from it. (c) Open `shrinking` at 100 rows per page and go to the second page (rows 101 to 200), run `delete from filenq_t.shrinking where id > 50;` in `psql` and press **Read this page again**: an empty grid and a warning "There are no rows from here on: rows were removed since the page before was read. Go back to the first page."; **First page** shows "Rows 1 to 50."
39. **A lock held by another session.** In `psql`: `begin; lock table filenq_t.items in access exclusive mode;` and leave it open. Open the rows of `items` (and select it for the structure). Expected: after about two seconds the rows view says that another session holds a lock on the relation (SQLSTATE 55P03) and offers **Try again**; the window and the other views stay responsive and nothing waits for the lock for minutes; the structure pane may fail in the same way, with its own words. In `psql`: `rollback;`, then **Try again**: the page is shown.
40. **A transaction in the tab (slices L4 and O3).** Press **Allow changes** and agree (the connection is made again: step 42), run `create table filenq_t.mine (id int primary key)`, press the refresh button of the list and open the rows of `mine`: no rows, "The table has no rows." Press **Begin** and run `insert into filenq_t.mine values (1)`. Expected: the rows view shows "A transaction is open in this window. These rows are what is saved on the server; what the transaction changed is not in them." at once; **Read this page again** still shows no row. Press **Commit**: the note goes at once, and after **Read this page again** the row 1 is shown.
41. **The name of an object.** Right-click `items` and choose **Copy the name**, paste into a text editor: `"filenq_t"."items"`. Look at the clipboard history (Win+V): the name is **not** in it. The table whose name holds a right-to-left override is listed as `fake\u{202E}txt.exe`, written out and not as a name that reads `fakeexe.txt`; the title of its rows view, the button "Rows: ..." and its structure show it the same way; **Copy the name** on it puts the real name, quoted, on the clipboard.
42. **When the window connects again (L24).** With a schema open in the list and a table open in the rows view, press **Allow changes** and agree (or press **Connect** after the loss of a connection, step 9). Expected, by design for now: the list is read again from the start with the schemas closed, the rows view is gone (the **Rows** button goes and the **Query** view is shown); write down whether that is acceptable. Then run `create table filenq_t.later (id int)` (the window may change data now): the list does not show `later` until the refresh button is pressed, and then it does (L21).
43. **Closing and restoring (slice O3).** Close the tab while the rows view is open: no question (step 11). Restart the application: the tab returns as "This SQL window is not connected" (step 10); after **Connect** the list is read and no table is open.
44. **Cost of the panes (L20, L22).** (a) In `psql`: `do $$ begin for i in 1..5000 loop execute format('create table filenq_t.many_%s (id int)', i); end loop; end $$;`, then press the refresh button and open `filenq_t` and its tables. Expected: the list ends with "Only the first 5,000 are listed. Type part of a name in the filter to find the others." and the filter finds the others; write down how long the list takes to appear, whether scrolling and typing in the filter letter by letter stay smooth, and the memory of the application. (b) Open the rows of `items` at 1,000 rows per page and the rows of `wide`; write down the time per page and whether the grid scrolls smoothly. (c) With four SQL tabs, each with a rows view open, write down the memory and the processes of the application, and how many sessions the user has in `pg_stat_activity`.
45. **The keyboard and the screen reader in the new panes.** Tab through the filter box, **System**, the refresh button, the list, the view buttons and, in the rows view, the buttons of the pages, the page size, refresh, close and the grid: every control has a name that the screen reader reads, the order of the focus follows the screen, the arrow keys move in the list and Enter acts as in step 31; write down what is read for a failure, a note and the position line.
46. **Prepare data for steps 47 to 61 (slice O4; with `psql` as a second session; the tab can stay read-only).** After step 29, in the synthetic database: `create table filenq_t.csv_probe (id int primary key, plain text, with_comma text, with_quote text, with_lines text, empty_text text, nothing text, formula text, amount numeric(12,2), moment timestamptz, tag text); insert into filenq_t.csv_probe values (1, 'plain', 'a,b', 'say "hi"', E'one\ntwo', '', null, '=HYPERLINK("http://example.invalid","x")', -12.50, '2026-11-23 10:00:00+00', E'\U0001F600 \u017Elu\u0165ou\u010Dk\u00FD k\u016F\u0148'), (2, '+1', ';', E'tab\there', E'cr\r\nlf', '', null, '@SUM(A1)', 5, '2026-01-01 00:00:00+00', '-5 apples'); create table filenq_t.many as select g as id, md5(g::text) as hash, repeat('x', 100) as pad from generate_series(1, 2000000) g; create table public.con (id int);` (`many` is about 290 MB as a file). Make two empty folders on the test machine, for example `C:\filenq-test\out` and `C:\filenq-test\locked`, and deny yourself writing in the second: `icacls C:\filenq-test\locked /deny "%USERNAME%:(WD,AD)"` (undo it in step 61).
47. **Export a table (slice O4c; the dialog, the buttons and the bar are new code that was never compiled by the XAML compiler or seen).** Connect (step 2; reading is enough). Right-click `csv_probe` in the list of objects and choose **Export to CSV...**; the rows view of a table has the same command as a button with the tooltip "Export all rows of this table to a CSV file". Expected: a dialog "Export to CSV" that says "All rows of "filenq_t"."csv_probe", as they are saved on the server."; a box "File" that holds `filenq_t.csv_probe.csv` in your Documents folder and a button "Choose folder..."; "Separator" (comma, semicolon, tab), "Line ends" (Windows (CR LF), Unix (LF)), and three boxes: "The first row holds the names of the columns" (on), "Start the file with a byte order mark" (off, with a note about Excel) and "Write text that starts with = + - or @ as text" (on, with a note); the buttons **Export** (the default) and **Cancel**. Press **Choose folder...**, choose `C:\filenq-test\out`: the box holds that folder and the same name. Press **Export**. Expected: a bar "Exporting "filenq_t"."csv_probe"" with a progress bar and **Stop** (two rows end it before you can look), then "Export finished" with "2 rows, N bytes, written to C:\filenq-test\out\filenq_t.csv_probe.csv." and a note that 4 values that start with = + - or @ were written as text, with **Show in folder** and **Close**; **Show in folder** opens a new explorer tab on the folder (the file is not selected: L32). Open the dialog again: it offers the folder you chose (the choice is kept until the application ends and is not saved: L33). The export of the table `con` of `public` (step 46) offers `_con.csv`, because Windows keeps `CON` for a device.
48. **What is in the file.** Open the file in an editor that shows bytes and line ends (not in Excel). Expected: no byte order mark; the first line `id,plain,with_comma,with_quote,with_lines,empty_text,nothing,formula,amount,moment,tag`; rows end with CR LF; in row 1 `a,b` in quotes, `say "hi"` in quotes with the quotes doubled, `one` and `two` on two lines inside quotes, the empty text as `""` and the NULL as nothing between two commas, the formula inside quotes with an apostrophe before the equals sign, `-12.50` with no apostrophe (a number is never changed), the time as the server writes it, and the accented letters and the emoji intact (UTF-8); in row 2 `'+1`, `;` with no quotes (the delimiter in use is the comma), `'@SUM(A1)` and `'-5 apples`. Compare with `select * from filenq_t.csv_probe` in `psql`.
49. **A file that is there, and the other formats.** Export `csv_probe` again to the same path. Expected: the dialog stays open and says "A file with this name exists." and shows a box "Replace it when the export is complete. If the export fails, the file stays as it is."; **Export** again without the tick does the same and writes nothing; with the tick it replaces the file. Then export with the semicolon, "Unix (LF)", no first row of names and the byte order mark. Expected: the file starts with the bytes EF BB BF, has no line of names, the values are separated by `;` (the `;` of row 2 is in quotes) and rows end with LF alone. Open both files in Excel (or the spreadsheet you use): the file with the mark shows the accented letters right; the guarded values show with their apostrophe and **no formula runs**; write down what each shows.
50. **The guard.** Export with the box "Write text that starts with = + - or @ as text" off. Expected: the formula and `+1` are written as they are, and the bar says nothing about values written as text. Do **not** open this file in a spreadsheet on a machine that matters; with `http://example.invalid` as the target it is harmless on the test machine. Numbers and dates are written the same with the box on or off.
51. **The result of a statement.** In the **Query** view run `select id, plain, formula from filenq_t.csv_probe order by id`. Expected: a button **Export** over the grid (tooltip "Run the statement of this result again and write all of its rows to a CSV file, not only the rows that are shown here."); the dialog says "All rows that the statement of this result returns. The statement is run again, read-only, so the rows can differ from those in the grid if the data changed since, or if the statement is not repeatable." and offers `query-result.csv`; the file has the three columns of both rows. Run `select * from filenq_t.many`: the grid shows 1,000 rows and says so; **Export** writes all 2,000,000 (step 54). Run two statements in one run, and `select 1; ` with a comment after it: write down which of them show the button (one statement does, with or without a closing semicolon; several do not). Run `select nextval('filenq_t.counter')` (the sequence of step 29; an `insert ... returning` shows no button, because a statement that changed rows is not offered), then press **Export**: the statement is run again in a read-only transaction, so the server refuses it (SQLSTATE 25006, in its words), no file is made, and `select last_value, is_called from filenq_t.counter` in `psql` shows that the first run advanced the sequence and the export did not (L28). Run `select now(), random()` and export it: the file holds other values than the grid (the statement runs again).
52. **A path that cannot be used.** In the dialog: an empty box and **Export**: "Enter the file to write."; `rows.csv`: "Enter the whole path of the file, such as C:\Users\you\Documents\rows.csv."; a path with the quotes that Explorer puts around a copied path ("Copy as path") works as the path inside them. Then, with the dialog accepting the path: a folder that does not exist (`C:\filenq-test\nothing\rows.csv`), the folder `C:\filenq-test\out` itself as the file, a file in `C:\filenq-test\locked`, and a file that Excel has open (export to its path with the replace box ticked). Expected for each: a notice in words that say what is wrong (the folder is missing, the target is a folder, access is denied, the file is in use by another program), found at once, no file made, nothing left in the folder and the file that Excel holds as it was; `pg_stat_activity` shows no statement of the export.
53. **Stopping.** Export `many` to `C:\filenq-test\out\many.csv` and press **Stop** after a few seconds. Expected: "The export was stopped" and "No file was kept. A file that was to be replaced is as it was."; no `many.csv` and no `.filenq-part` file in the folder; in `psql` `select pid, state, query from pg_stat_activity where state = 'active' and query like '%many%' and pid <> pg_backend_pid()` no longer shows the statement of the export a moment after. Export `many` to a path of an existing file with the replace box ticked and stop it: the old file is as it was.
54. **A long export, the window and the memory (L27, L31).** Export `many` and let it finish. Expected: the bar shows the rows, the size and the time about four times a second ("N rows, X MB, Y s so far."); the window stays usable: type in the query box, run `select 1`, open the rows of another table, scroll the list, work in another tab; the second export command does nothing while one runs and **Export** over a result is off; at the end "2,000,000 rows" and the size; the file has 2,000,001 lines (for example `(Get-Content -ReadCount 100000 C:\filenq-test\out\many.csv | ForEach-Object { $_.Count } | Measure-Object -Sum).Sum`). Write down the time, and the memory of the application in Task Manager before, during and after: it must not grow with the rows. For comparison, the library alone exported 472 MiB of six columns in 3.9 s on a Mac against a server in the same room, with a working set that did not grow (`docs/KNOWN_LIMITATIONS.md`, L31); this step is the first measurement of an export on Windows, with the interface and a real or local server, and there is no target to meet.
55. **Closing the tab or the application during an export (L33).** Start an export of `many` and close the tab; then again and close the application. Expected: no question, the export stops, no `.filenq-part` file and no target remain, and the statement is gone from `pg_stat_activity`.
56. **A connection that ends during an export.** Start an export of `many`. In `psql` end only its session: `select pg_terminate_backend(pid) from pg_stat_activity where state = 'active' and query like '%many%' and pid <> pg_backend_pid()`. Expected: the bar becomes a failure in the words of the database, nothing is kept, the tab stays ready and `select 1` runs. Start another and end every session of the application (step 25): the export fails in the words of the database and nothing is kept; the tab does not notice the loss before the next statement (step 25), and after **Connect** an export works. With the database behind an SSH test host, stop the SSH server during an export (step 26): the tab says at once that the connection was lost and the export is told as ended with the connection, not as a failure of the database; nothing is kept.
57. **What an export does not see (L27, L28).** (a) With changes allowed (step 40) press **Begin**, run `insert into filenq_t.mine values (99)` (the table of step 40), and export `mine` from the list: the file has no row 99 and the transaction is as it was (**Commit** and **Roll back** work). (b) Run `create temporary table probe_t (x int)`, `insert into probe_t values (1)` and `select x from probe_t`, then press **Export**: the export fails in the words of the server (the table does not exist: SQLSTATE 42P01) because it runs on another connection, and no file is made. (c) Run `set application_name = 'mine'` and then `select current_setting('application_name')`: the grid shows `mine`; press **Export**: the file has the value FilenQ (the `application_name` that the connections of the pool give themselves), because the export's connection has none of the settings of the tab.
58. **A production entry (L33).** With a **synthetic** entry whose host profile is marked as production (never a real production database), open the dialog of an export. Expected: it says "This is a production database. Nothing is changed in it, but the rows leave the server as a file on this computer."; an entry that is not production does not say it.
59. **Where the file goes (L30; optional).** Export `csv_probe` into a folder that a sync program watches (a folder of OneDrive): write down whether the program uploaded a file with the extension `.filenq-part` before the final one (it may) and that the final file is whole. Export to a folder on a network share, to a path longer than 260 characters, and to a small virtual disk that `many` fills (a VHD of 50 MB): write down what each does; expected on a full disk: a notice that the disk is full and no part file left.
60. **The keyboard and the screen reader in the dialog and the bar.** Tab through the dialog: the file box, **Choose folder...**, the separator, the line ends, the three boxes, **Export** and **Cancel**; every control has a name that the screen reader reads, Enter presses **Export** and Escape closes the dialog; the bar has **Stop**, **Show in folder** and **Close** with names and in the order of the screen; the button **Export** over a result and the export button of the rows view have names; both themes; write down what is wrong.
61. **Clean up.** Remove the folders and the denial (`icacls C:\filenq-test\locked /remove:d "%USERNAME%"`), and drop `filenq_t.csv_probe`, `filenq_t.many` and `public.con` when the synthetic database is not thrown away.

Report each step as done or failed, with what you saw. A step that fails is a bug to fix before the SQL tab is called anything above `BUILT UNTESTED`; what each status requires is in `docs/TEST_MATRIX.md`, section 3.
