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

Acceptance: a recorded `build-x64` run that is green, or a precise failure for the agent to fix; then the baseline may be labeled `BUILT UNTESTED`. A reported smoke test on a Windows device allows `TESTED ON WINDOWS`
for the baseline, and only then may core explorer behavior be changed (`docs/IMPLEMENTATION_ROADMAP.md`, M0 and M1).

## The agent's first task when the results arrive

Fix what the runs reveal, root cause first, never with `continue-on-error`, and re-run. Expect failures: nothing in these workflows has been executed anywhere (`docs/WINDOWS_BUILD_AND_TEST.md`, section 6).

## Decisions only the owner can make (none blocks the runs above)

* The license for FilenQ-authored files and the final product name (`docs/LICENSING.md`, L1 and L6).
* What "Pageant" and filenq.app's permission editing should mean for this product (`docs/PRODUCT_SPEC.md`, section 8).
* Whether Windows 10 must be supported, how the application is distributed, and whether a windowed RDP fallback is acceptable (`docs/PRODUCT_SPEC.md`, section 8).
* An authorized Windows device and a synthetic RDP target for the spikes (`docs/rdp-embedding-feasibility.md`, section 4).

## Work the agent can do without Windows, in this order

Each item is small, real and testable on macOS. None changes upstream-owned files.

1. Write the deterministic generator for the synthetic folders that the performance baseline needs (`docs/PERFORMANCE_BUDGET.md`, section 2), with tests.
2. Find where the 18 files with a .NET Foundation header come from and whether the notice file covers them (item L8; needs network).
3. Identify the exact 7-Zip releases behind the three tracked DLLs (item L3; needs network).
4. Read the license texts that were only read in part (item L4).

Done since the last update: the license-header statistics are a script with tests (`scripts/ci/Get-LicenseHeaderStats.ps1`, item L5).

Deliberately **not** done yet, with the reason: a patch for the tab-host spike (milestone C1), the RDP experiment harness (steps S1 to S9) and ports of the test fixtures to Windows. All three need a Windows compile
loop to be more than guesses; writing WinUI or COM-interop code that nobody can compile produces no evidence and is likely to waste the tester's time. They start as soon as the first Windows run exists,
the harness on a `spike/...` branch so that the runner compiles it before any human is asked to run it.

## Explicitly not allowed yet

* Changing application code on `main` before the baseline has built and launched on Windows.
* Starting M1 or any feature work (SFTP, terminal, RDP tiles, PostgreSQL UI).
* Any UI, session or result that looks functional but is not backed by real code.
* Pushing, publishing or installing anything without the owner's explicit authorization.
