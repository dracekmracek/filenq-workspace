# Next task

Last updated: 2026-11-13.

## The next executable task (needs the repository owner)

**Run the Windows build once and report the real result.** Nothing else on the Windows side can progress until a real run exists.

1. Create a GitHub repository, review `git log`, push `main` yourself (the agent never pushes).
2. Disable the upstream workflows listed in [WINDOWS_BUILD_AND_TEST.md](WINDOWS_BUILD_AND_TEST.md) section 1.
3. Actions > **Windows build** > Run workflow with the defaults (Release, interaction tests on).
4. Send back: the run URL, which jobs were green/red, and for a red job the failing step log plus the
   `environment-after-setup.txt` file from the logs artifact.
5. If it is green: download the `filenq-windows-test-build-x64-*` artifact to an **authorized** Windows device and follow the
   `RUN_WINDOWS.md` inside it, then report using `WINDOWS_TEST_CHECKLIST.md`.

Acceptance: a recorded run where `build-x64` is green (or a precise failure to fix), and either a green `smoke-test-x64` or a
precise failure to fix. Only then may the status of the baseline become `BUILT UNTESTED` / `TESTED ON WINDOWS`.

## Work the agent can do in the meantime (no Windows needed)

In this order, each as a small, honest slice:

1. M0-C3: cross-platform SSH-tunnel + PostgreSQL spike with real tests (host-key policy, cancellation, bounded results).
2. M0-C1: workspace host design against the real extension points (`TabBarItem`, `ITabBarItemContent`, pane-hosted pages),
   as a design document plus a clearly-labelled **uncompiled** spike branch (never on `main`).
3. M0-C2: RDP embedding research and a standalone Windows test harness for the tester (no `SetParent` on `mstsc.exe`).
4. Finish the M0 documentation set and the final M0 report.

## Explicitly not allowed yet

* Changing application code on `main` before the baseline has built and launched on Windows.
* Starting M1 or any feature work (SFTP, terminal, RDP tiles, PostgreSQL UI).
* Any UI, session or result that looks functional but is not backed by real code.
