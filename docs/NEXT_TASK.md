# Next task

Last updated: 2026-11-13.

## The next executable task (needs the repository owner)

**Run the workflows once and report the real results.** Nothing on the Windows side can progress until a real run exists, and the agent has no GitHub access and never pushes.

1. Create an empty GitHub repository (private is fine), review `git log` and `git status`, and push `main` yourself. Nothing has been pushed so far.
2. Disable the upstream workflows that cannot work in your repository (the list and the reasons: `docs/WINDOWS_BUILD_AND_TEST.md`, section 1).
3. Run the workflows in this order. The first three are cheap (Linux, minutes) and may reveal CI-only problems before the expensive run:
   1. **Documentation references** (`docs-references.yml`).
   2. **Repository checks (Linux)** (`repository-checks.yml`).
   3. **FilenQ libraries** (`filenq-ci.yml`): its Linux job runs the real `sshd` and PostgreSQL tests and the NativeAOT probe; its Windows job runs the server-free tests and the AOT publish. These are the first Linux and Windows
      runs of the libraries.
   4. **Windows build** (`windows-build.yml`) with the defaults (Release, interaction tests on). A full run is expected to take on the order of an hour; no run has been measured.
4. Send back for each run: the URL, which jobs were green or red, and for a red job the failing step log plus, for the Windows build, the `environment-after-setup.txt` file from the logs artifact.
5. If `build-x64` is green: download the `filenq-windows-test-build-x64-*` artifact to an **authorized** Windows device, follow `RUN_WINDOWS.md` inside it, and report with `WINDOWS_TEST_CHECKLIST.md`. Use only the explorer
   items of that checklist; no FilenQ feature is connected to the application yet.

6. Optional and cheap, with no application involved: on the same device, in Windows PowerShell 5.1 (and in PowerShell 7 if it is installed), run
   `scripts/perf/New-SyntheticFixture.ps1 -Layout Smoke -OutputRoot <a temporary folder>` from a repository checkout, then the same with `-Verify`, and report the manifest digest it prints. It must be
   `53e76372c2e5f44d8221baa52e2efc9062a82e72c142f826f8396fab713d41b2`. This is the first time any FilenQ script is tried in Windows PowerShell 5.1, and it tests the claim that the fixtures are identical on every
   machine (`docs/PERFORMANCE_BUDGET.md`, section 2.1).

Acceptance: a recorded `build-x64` run that is green, or a precise failure for the agent to fix; then the baseline may be labeled `BUILT UNTESTED`. A reported smoke test on a Windows device allows `TESTED ON WINDOWS`
for the baseline, and only then may core explorer behavior be changed (`docs/IMPLEMENTATION_ROADMAP.md`, M0 and M1).

## The agent's first task when the results arrive

Fix what the runs reveal, root cause first, never with `continue-on-error`, and re-run. Expect failures: nothing in these workflows has been executed anywhere (`docs/WINDOWS_BUILD_AND_TEST.md`, section 6).

## Decisions only the owner can make (none blocks the runs above)

* The license for FilenQ-authored files and the final product name (`docs/LICENSING.md`, L1 and L6).
* A legal review of the copyleft duties (`docs/LICENSING.md`, L2). One question could decide whether `TagLibSharp` stays in a FilenQ distribution: whether the closing paragraph of LGPL-2.1 section 6 and the Windows App SDK terms can be scoped each to its own component (section 4.3).
* What "Pageant" and filenq.app's permission editing should mean for this product (`docs/PRODUCT_SPEC.md`, section 8).
* Whether Windows 10 must be supported, how the application is distributed, and whether a windowed RDP fallback is acceptable (`docs/PRODUCT_SPEC.md`, section 8).
* An authorized Windows device and a synthetic RDP target for the spikes (`docs/rdp-embedding-feasibility.md`, section 4).
* Whether FilenQ must connect to old servers and network appliances that only speak legacy SSH algorithms (`ssh-rsa` with SHA-1, Diffie-Hellman groups, CBC ciphers, PuTTY `.ppk` keys), as PuTTY and WinSCP can. The answer decides the SSH library (`docs/KNOWN_LIMITATIONS.md`, E8).

## Work the agent can do without Windows, in this order

Each item is small, real and testable on macOS. None changes upstream-owned files.

1. Finish reading what is still unread (item L4): the 45 packages that only declare MIT, the GPL-2.0 and LGPL-2.1 texts in the UTF.Unknown repository, and the WebView2 runtime terms (no text has been found yet). The 7-Zip, Windows App SDK, WebView2, libgit2, Npgsql, SevenZipSharp (LGPL-3.0), Windows SDK build-tool, TagLibSharp (LGPL-2.1) and UTF.Unknown (MPL-1.1) texts are done. This item has little value left: the remaining texts are unlikely to change a decision.
2. Draft the third-party notice file (item L7) from the data in `docs/LICENSING.md`: the packages that would ship, the 7-Zip license text of the official installers, the Windows Community Toolkit and PreviewHost notices. Draft only: it is checked against what a real build ships once one exists.
3. Extend the SSH library evidence (item E8) from forwarding to SFTP and shells, without pretending to decide: small spikes that run the same transfers with `SSH.NET` and `Tmds.Ssh` against the throwaway `sshd` on macOS (one large file, many small files, progress, cancellation in the middle of a transfer, resume, memory), so that the owner's answer on legacy servers can be weighed against measured behavior. If `SSH.NET` stays, specify the host-level thread-pool setting and decide whether an own accept loop in front of its forward is worth its cost; the measurement of `Tmds.Ssh`'s forward shows what the alternative achieves (`docs/KNOWN_LIMITATIONS.md`, E8).

Done since the last update: the forward of `Tmds.Ssh` was measured with the capacity tool next to `SSH.NET`'s and its `known_hosts` handling was checked (`docs/KNOWN_LIMITATIONS.md`, E8; `docs/TEST_MATRIX.md`); the license texts of Npgsql, SevenZipSharp (LGPL-3.0), the Windows SDK build tools, TagLibSharp (LGPL-2.1) and UTF.Unknown (MPL-1.1) were read in full and summarized, with the file headers of the last two libraries' sources (`docs/LICENSING.md`, sections 4, 4.2, 4.3 and 7), and the pinned actions of the four workflows were compared with GitHub (`docs/TEST_MATRIX.md`, "Static checks of the pinned actions"); the capacity of one SSH tunnel was measured and a test that depended on it was fixed (`docs/KNOWN_LIMITATIONS.md`, D5; `docs/TEST_MATRIX.md`, "A failed run"); the license-header statistics are a script with tests (`scripts/ci/Get-LicenseHeaderStats.ps1`, item L5), and so is the generator for the synthetic folders of the performance
baseline (`scripts/perf/New-SyntheticFixture.ps1`, `docs/PERFORMANCE_BUDGET.md`, section 2.1). The three 7-Zip DLLs were identified and compared with the official releases (`docs/LICENSING.md`, section 5, item L3). The Microsoft, WebView2, libgit2 and several MIT license texts were read in full and summarized (`docs/LICENSING.md`, sections 4 and 4.1). The 18 files with a .NET Foundation header were traced to the Windows Community Toolkit 7.x (`docs/LICENSING.md`, section 3, item L8). The 59 headerless files were traced through git history and a text search, which found one more source that the upstream notice file does not list (item L9).

Deliberately **not** done yet, with the reason: a patch for the tab-host spike (milestone C1), the RDP experiment harness (steps S1 to S9) and ports of the test fixtures to Windows. All three need a Windows compile
loop to be more than guesses; writing WinUI or COM-interop code that nobody can compile produces no evidence and is likely to waste the tester's time. They start as soon as the first Windows run exists,
the harness on a `spike/...` branch so that the runner compiles it before any human is asked to run it.

## Explicitly not allowed yet

* Changing application code on `main` before the baseline has built and launched on Windows.
* Starting M1 or any feature work (SFTP, terminal, RDP tiles, PostgreSQL UI).
* Any UI, session or result that looks functional but is not backed by real code.
* Pushing, publishing or installing anything without the owner's explicit authorization.
