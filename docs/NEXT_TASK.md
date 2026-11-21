# Next task

Last updated: 2026-11-21.

## Owner decisions recorded on 2026-11-13 (given in the chat, in answer to three questions)

* **No CI run yet.** To "how should the first GitHub Actions run happen?" the owner answered "not yet: keep working locally first". Nothing is pushed.
* **Windows testing happens when the application is done.** The owner wrote (in Czech) to continue without tests on macOS and that they will do the tests on a Windows PC when the application is finished. The agent therefore builds the application's code now instead of waiting for a Windows result. It still compiles whatever can be compiled off Windows and keeps unit tests for the pure logic it adds, because that is the only compile check available, but it no longer builds macOS-only measurements or fixtures for their own sake.
* **Legacy SSH servers must stay reachable.** `SSH.NET` is the SSH library; legacy algorithms become an explicit per-host opt-in (`docs/KNOWN_LIMITATIONS.md`, E8; `docs/SECURITY_MODEL.md`, section 3).

What this changes and what it does not. The M0 gate is still **not met** and is not claimed. M1 and later slices are started on the owner's instruction instead of after a Windows run; this overrides the order in `docs/IMPLEMENTATION_ROADMAP.md` and in the master prompt, and it does not turn any gate item into a pass. Everything written from now on that touches WinUI or Windows is `UNCOMPILED` until a CI run has built it and `UNTESTED` until the owner has run it. The risk the owner accepted: the first CI run may report many compile errors at once, and a defect found late costs more than one found per slice. The agent keeps slices small and copies the patterns of the upstream code to limit it. When the owner pushes later, the order below applies unchanged.

## The next executable task for the owner (still valid, deferred by the owner)

**Run the workflows once and report the real results.** Nothing on the Windows side can progress until a real run exists, and the agent has no GitHub access and never pushes.

1. Create an empty GitHub repository (private is fine), review `git log` and `git status`, and push `main` yourself. Nothing has been pushed so far.
2. Disable the upstream workflows that cannot work in your repository (the list and the reasons: `docs/WINDOWS_BUILD_AND_TEST.md`, section 1).
3. Run the workflows in this order. The first three are cheap (Linux, minutes) and may reveal CI-only problems before the expensive run:
   1. **Documentation references** (`docs-references.yml`).
   2. **Repository checks (Linux)** (`repository-checks.yml`).
   3. **FilenQ libraries** (`filenq-ci.yml`): its Linux job runs the real `sshd` and PostgreSQL tests and the NativeAOT probe; its Windows job runs the server-free tests and the AOT publish. These are the first Linux and Windows
      runs of the libraries. The Windows job also runs the 17 secret store tests against the real Windows Credential Manager, and requires all of them to run. If they fail with Windows error 1312, the runner's logon session has no credential set:
      report it as that and do not skip the tests (`docs/DECISIONS/ADR-002-windows-secret-storage.md`).
   4. **Windows build** (`windows-build.yml`) with the defaults (Release, interaction tests on). A full run is expected to take on the order of an hour; no run has been measured.
4. Send back for each run: the URL, which jobs were green or red, and for a red job the failing step log plus, for the Windows build, the `environment-after-setup.txt` file from the logs artifact.
5. If `build-x64` is green: download the `filenq-windows-test-build-x64-*` artifact to an **authorized** Windows device, follow `RUN_WINDOWS.md` inside it, and report with `WINDOWS_TEST_CHECKLIST.md`. Use only the explorer
   items of that checklist and, since the Hosts tab exists, its section "Záložka Hosts". Its section "Složky na serveru" is for the SFTP storage items, the opening of their files and the recovery after a crash: they exist as code, but they are UNCOMPILED and UNTESTED and need a test SSH server (`docs/KNOWN_LIMITATIONS.md`, section I); no terminal, database or remote desktop feature is built.

6. Optional and cheap, with no application involved: on the same device, in Windows PowerShell 5.1 (and in PowerShell 7 if it is installed), run
   `scripts/perf/New-SyntheticFixture.ps1 -Layout Smoke -OutputRoot <a temporary folder>` from a repository checkout, then the same with `-Verify`, and report the manifest digest it prints. It must be
   `53e76372c2e5f44d8221baa52e2efc9062a82e72c142f826f8396fab713d41b2`. This is the first time any FilenQ script is tried in Windows PowerShell 5.1, and it tests the claim that the fixtures are identical on every
   machine (`docs/PERFORMANCE_BUDGET.md`, section 2.1).

Acceptance: a recorded `build-x64` run that is green, or a precise failure for the agent to fix; then the baseline may be labeled `BUILT UNTESTED`. A reported smoke test on a Windows device allows `TESTED ON WINDOWS`
for the baseline, and only then may core explorer behavior be changed (`docs/IMPLEMENTATION_ROADMAP.md`, M0 and M1).

## The agent's first task when the results arrive

Fix what the runs reveal, root cause first, never with `continue-on-error`, and re-run. Expect failures: nothing in these workflows has been executed anywhere (`docs/WINDOWS_BUILD_AND_TEST.md`, section 6), and the first Windows compile of FilenQ's code inside `Files.App` (the Hosts page, its XAML, the project reference to `FilenQ.Profiles`) is the likeliest place for the first errors (`docs/KNOWN_LIMITATIONS.md`, F1). The second likeliest is the SFTP adapter in `src/Files.App/Workspace/Remote` with its hooks in twelve upstream-owned files (`UPSTREAM.md`; `docs/KNOWN_LIMITATIONS.md`, I1): the semantic check compiled its C# on macOS, and it does not run the XAML compiler, the full set of analyzers of the real build or any code.

## Decisions only the owner can make (none blocks the runs above)

* The license for FilenQ-authored files and the final product name (`docs/LICENSING.md`, L1 and L6).
* A legal review of the copyleft duties (`docs/LICENSING.md`, L2). One question could decide whether `TagLibSharp` stays in a FilenQ distribution: whether the closing paragraph of LGPL-2.1 section 6 and the Windows App SDK terms can be scoped each to its own component (section 4.3).
* What "Pageant" and filenq.app's permission editing should mean for this product (`docs/PRODUCT_SPEC.md`, section 8).
* Whether Windows 10 must be supported, how the application is distributed, and whether a windowed RDP fallback is acceptable (`docs/PRODUCT_SPEC.md`, section 8).
* An authorized Windows device and a synthetic RDP target for the spikes (`docs/rdp-embedding-feasibility.md`, section 4).
* Answered on 2026-11-13: FilenQ must connect to old servers and network appliances that only speak legacy SSH algorithms, as PuTTY and WinSCP can (`docs/KNOWN_LIMITATIONS.md`, E8).

## The agent's plan (owner instruction of 2026-11-13: build now, test on Windows at the end)

Slices in order; each is real code, compile-checked as far as the platform allows, and labeled by what was and was not run. The state of each is in `docs/IMPLEMENTATION_STATUS.md`.

1. **Done (2026-11-13):** a dev harness that compiles the C# of `src/Files.App` on macOS without the XAML compiler and compares the errors with the tracked baseline, so that changes to upstream-owned files get a semantic check (`scripts/dev/Invoke-SemanticCheck.ps1`; how it works, what it cannot see and the evidence: `docs/WINDOWS_BUILD_AND_TEST.md`, section 7, and `docs/TEST_MATRIX.md`). **Run it before every commit that touches `src/Files.App`**; it checks no `.xaml`, so FilenQ UI is written in C# where that is practical.
2. M1, in slices:
   1. **Done (2026-11-13):** the host profile library `FilenQ.Profiles` under `filenq/src`: model, validation, a versioned store with atomic writes, the secret-reference contract and an in-memory secret store for tests. 208 test results on macOS, six deliberately introduced defects caught; never built on Windows (`docs/ARCHITECTURE.md`, 2.3; `docs/TEST_MATRIX.md`, section 2; `docs/KNOWN_LIMITATIONS.md`, D6).
   2. **Done (2026-11-13):** the secret store for Windows behind `ISecretStore`: `FilenQ.Secrets.Windows` on the Windows Credential Manager, with its decision record `docs/DECISIONS/ADR-002-windows-secret-storage.md` (provisional). It targets plain `net10.0`, so it compiles and its logic is tested on macOS against a fake. **Every call into the real Windows API is untested:** 17 tests wait for Windows (`docs/KNOWN_LIMITATIONS.md`, D7).
   3. **Done (2026-11-13), UNCOMPILED on Windows and UNTESTED:** a tab kind that is not an explorer, with the serialization and sidebar fixes of `docs/ARCHITECTURE.md`, 2.4 and 2.4.1. This is the first edit of upstream-owned files: six files, 40 lines added and 2 removed, each marked `// FilenQ` and listed in `UPSTREAM.md`;
      the semantic check reports no new diagnostic against its baseline (its first run found one real warning, which was fixed).
   4. **Done together with item 3, same labels:** the host list is the **Hosts tab** (`src/Files.App/Workspace/Hosts`): list, filter, add, edit, remove, recovery from an unreadable file, on the real store. It is XAML (with a text-level check, `scripts/dev/Test-FilenQXaml.ps1`) and not C# as planned, because a list that stays responsive with
      thousands of rows is what a `ListView` is for; the logic that could be separated is `HostListQuery` with tests. It has no connections, no secret store and no tile host: `docs/KNOWN_LIMITATIONS.md`, section F.
3. **M2, in slices (started 2026-11-21, again on the owner's override of the order):**
   1. **Done, macOS tests only:** the libraries. `FilenQ.Sftp`: an SFTP session on `SSH.NET` (browse, create, delete, rename, permissions, resumable download, atomic version-checked upload, whole-folder transfers with a mapping of remote names to safe local ones, a remote edit session with change detection and conflict resolution). `FilenQ.Remote`: from a saved host or an `sftp://` address to a connected session (host-key questions, secrets, a registry of sessions with limits), listing, naming, move, copy and the open policy. 677 and 793 test results against a real `sshd`; never built on Windows or Linux (`docs/ARCHITECTURE.md`, 2.3; `docs/TEST_MATRIX.md`, section 2; `docs/KNOWN_LIMITATIONS.md`, sections G and H).
   2. **Done, UNCOMPILED on Windows and UNTESTED:** the SFTP storage items in the explorer (a folder of a server, its files, and create, rename, move, delete and copy) and the opening of their files through a working copy that is sent back after a save, with conflict handling: `src/Files.App/Workspace/Remote` (twelve files) and small hooks in twelve more upstream-owned files, none of which acts on a path that does not start with `sftp://` (`docs/ARCHITECTURE.md`, 2.4.2; `UPSTREAM.md`; `docs/KNOWN_LIMITATIONS.md`, section I).
   3. **Done (2026-11-21): the library side tested on macOS, the dialogs and the start hook UNCOMPILED on Windows and UNTESTED:** S3b, crash-safe remote edits. Each working folder keeps a journal and a lock; the next start finds what a crash left (`RemoteEditRecovery`), takes a copy without changes up again, and offers to send changes that were not sent, never discarding them without two answers (`RemoteEditService.RecoverAsync`; `docs/ARCHITECTURE.md`, 2.3 and 2.4.2; `docs/KNOWN_LIMITATIONS.md`, I10). The hook in upstream-owned code is three lines in `App.xaml.cs` (`UPSTREAM.md`).
   4. **Done (2026-11-21): the library side tested on macOS, the dialog, the buttons and the wiring UNCOMPILED on Windows and UNTESTED:** S1b, the SSH logins of a host in the Hosts tab. Each host row has **Open files** (connects, asks what the connection needs, and opens the login's start folder in a new tab) and **SSH logins** (add, edit, remove). A login is edited in a dialog: user, address, port, password or key file, for the password and for the key's passphrase whether it is asked every time or kept in the Windows Credential Manager, the start folder, a name and the five legacy algorithm flags. What the entries mean and what is refused is `SshLoginEditor` in `FilenQ.Remote`: a secret is written before the profile and put back when the profile cannot be saved. The start folder is looked at on the server and replaced by the server's own folder when it cannot be shown (`RemoteStart`). **This is the first code that writes a secret anywhere, and it writes through `WindowsSecretStore`, which has never run on Windows** (`docs/SECURITY_MODEL.md`, section 3; `docs/KNOWN_LIMITATIONS.md`, F4, F8 to F11 and H3).
   5. **Next, each its own slice, in this order:** (a) S3c: show the progress of a download (`progress: null` today, `docs/KNOWN_LIMITATIONS.md`, I3) and offer writing in place only with the person's consent (I11); (b) S4: the permission editor and the SSH key generator in the details pane. FTP and FTPS, the transfer queue, the terminal and the rest follow (`docs/IMPLEMENTATION_ROADMAP.md`).
   Every step that touches WinUI or Windows stays `UNCOMPILED` until a CI run has built it. A first CI run is worth asking for again now that substantial Windows code exists (the owner's decision of 2026-11-13 was "not yet").
4. Later: terminal, SQL editor and MSSQL, RDP host, monitoring and network tools (`docs/IMPLEMENTATION_ROADMAP.md`).

Older list, kept for what remains of it:

1. Finish reading what is still unread (item L4): the 45 packages that only declare MIT, the GPL-2.0 and LGPL-2.1 texts in the UTF.Unknown repository, and the WebView2 runtime terms (no text has been found yet). The 7-Zip, Windows App SDK, WebView2, libgit2, Npgsql, SevenZipSharp (LGPL-3.0), Windows SDK build-tool, TagLibSharp (LGPL-2.1) and UTF.Unknown (MPL-1.1) texts are done. This item has little value left: the remaining texts are unlikely to change a decision.
2. Draft the third-party notice file (item L7) from the data in `docs/LICENSING.md`: the packages that would ship, the 7-Zip license text of the official installers, the Windows Community Toolkit and PreviewHost notices. Draft only: it is checked against what a real build ships once one exists.
3. Superseded in part by the owner's decision on legacy servers: the comparison of `SSH.NET` and `Tmds.Ssh` for SFTP and shells is not needed, and only `SSH.NET` is examined while the SFTP provider is built. What still stands: specify the host-level thread-pool setting and decide whether an own accept loop in front of `SSH.NET`'s forward is worth its cost; the measurement of `Tmds.Ssh`'s forward shows what the alternative achieves (`docs/KNOWN_LIMITATIONS.md`, D5 and E8).

Done since the last update of 2026-11-13: the SSH logins of a host in the Hosts tab (S1b), the two SFTP libraries, their tests and a measurement tool for them (`filenq/spikes/FilenQ.Sftp.Throughput`, `docs/generated/sftp-throughput-macos-arm64.txt`), the SFTP storage items and the opening of their files, the recovery of working copies after a crash (S3b), and mutation checks of the new code (`docs/TEST_MATRIX.md`, section 2). Done before that: the forward of `Tmds.Ssh` was measured with the capacity tool next to `SSH.NET`'s and its `known_hosts` handling was checked (`docs/KNOWN_LIMITATIONS.md`, E8; `docs/TEST_MATRIX.md`); the license texts of Npgsql, SevenZipSharp (LGPL-3.0), the Windows SDK build tools, TagLibSharp (LGPL-2.1) and UTF.Unknown (MPL-1.1) were read in full and summarized, with the file headers of the last two libraries' sources (`docs/LICENSING.md`, sections 4, 4.2, 4.3 and 7), and the pinned actions of the four workflows were compared with GitHub (`docs/TEST_MATRIX.md`, "Static checks of the pinned actions"); the capacity of one SSH tunnel was measured and a test that depended on it was fixed (`docs/KNOWN_LIMITATIONS.md`, D5; `docs/TEST_MATRIX.md`, "A failed run"); the license-header statistics are a script with tests (`scripts/ci/Get-LicenseHeaderStats.ps1`, item L5), and so is the generator for the synthetic folders of the performance
baseline (`scripts/perf/New-SyntheticFixture.ps1`, `docs/PERFORMANCE_BUDGET.md`, section 2.1). The three 7-Zip DLLs were identified and compared with the official releases (`docs/LICENSING.md`, section 5, item L3). The Microsoft, WebView2, libgit2 and several MIT license texts were read in full and summarized (`docs/LICENSING.md`, sections 4 and 4.1). The 18 files with a .NET Foundation header were traced to the Windows Community Toolkit 7.x (`docs/LICENSING.md`, section 3, item L8). The 59 headerless files were traced through git history and a text search, which found one more source that the upstream notice file does not list (item L9).

Until the owner's instruction of 2026-11-13, a patch for the tab-host spike (milestone C1), the RDP experiment harness (steps S1 to S9) and ports of the test fixtures to Windows were deliberately **not** done, because writing
WinUI or COM-interop code that nobody can compile produces no evidence. The instruction changes the order: the tab-host change now comes with M1 and is checked by the semantic compile harness (item 1 of the plan), the RDP harness and the
fixture ports stay later because their value is the Windows run itself.

## Explicitly not allowed

* Claiming that anything builds, starts or works on Windows without a CI result or a report from the owner.
* Any UI, session or result that looks functional but is not backed by real code.
* Changing upstream behavior silently: every change to a file under `src/` or `tests/` is small, listed in `UPSTREAM.md`, and can be switched off or reverted.
* Pushing, publishing or installing anything without the owner's explicit authorization.
