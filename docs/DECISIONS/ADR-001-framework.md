# ADR-001: Application framework and host

* Status: **PROVISIONAL**. Not confirmed by the owner, and contingent on the evidence listed under "What would confirm or reverse this".
* Date: 2026-11-13
* Deciders: the agent proposes; the repository owner decides.
* Related: `docs/ARCHITECTURE.md` (decision D1), `docs/rdp-embedding-feasibility.md`, `UPSTREAM.md`, `docs/LICENSING.md`.

## Context

FilenQ Workspace is meant to be a Windows-first file manager with SFTP, terminals, RDP and database tools built around the explorer. The master prompt says not to assume that forking Files is right, to run
spikes first, and to prefer upstream C# / .NET / WinUI 3 unless documented evidence justifies a different framework.

What is known (every item is a reading of the code or a macOS observation; **nothing has been built or run on Windows**):

* Upstream Files is a large, mature WinUI 3 application: 899 C# files in `Files.App`, 7261 commits of history in the adopted baseline, an out-of-process server, a folder view driven by a storage abstraction
  that already has an FTP provider (`docs/ARCHITECTURE.md`, 1.1 and 1.4).
* Its tab model, command system and details pane have usable extension points, and also hazards: only the explorer page implements the tab-content contract, and some code assumes the selected tab is an explorer
  (`docs/ARCHITECTURE.md`, 1.2 and 2.4).
* WinUI 3 has no officially supported control for hosting a native window, and the one in-repository mechanism relies on an experimental API (`docs/rdp-embedding-feasibility.md`, 2.2 and 2.3).
* The FilenQ libraries written so far (SSH tunnel with host-key policy, PostgreSQL session) are plain `net10.0` with no UI dependency and are tested on macOS (`docs/IMPLEMENTATION_STATUS.md`).
* On macOS, three upstream libraries (`Files.SourceGenerators`, `Files.Shared`, and `Files.Storage` with its Windows target framework) compile, while `Files.App.Controls`, `Files.App.Server` and `Files.App.BackgroundTasks` fail because the XAML compiler and `cswinrt.exe` cannot run there (`docs/WINDOWS_BUILD_AND_TEST.md`, section 7). The projects that contain XAML or WinRT components need a Windows runner to compile; the C++ projects and `Files.App` itself were not tried.

## Decision (provisional)

1. **Keep upstream Files as the host application** (C#, .NET 10, WinUI 3, Windows App SDK 2.6.5 as pinned upstream). The explorer remains the central experience.
2. **Build new capability as UI-independent .NET libraries** under `filenq/` and connect them to the host through thin adapters that implement the host's own seams (storage provider, tab content, actions). The two existing
   libraries follow this rule, and it is what keeps a later change of host affordable.
3. **Do not decide the hosting of native-window content (RDP, possibly a terminal control) here.** It is decided by the spikes and recorded in a later ADR, written from results.
4. **Merge upstream deliberately** (`UPSTREAM.md`), keeping FilenQ's changes to upstream-owned files small, listed and tested.

## Alternatives considered

| Alternative | For | Against (on current evidence) |
| :--- | :--- | :--- |
| New WinUI 3 application without Files | no upstream constraints | discards the explorer, the most valuable and most expensive part; nothing observed so far shows that Files cannot be extended |
| WPF host | an official `HwndHost` and mature ActiveX interop | the explorer UI would have to be rewritten; WPF's `HwndHost` has the same airspace problem (documented for WebView2 in WPF), so it is not a free win for overlays |
| Windows Forms host | natural ActiveX hosting | rewrite of the explorer; dated UI; no advantage for tiles or virtualization |
| Web technology shell (Electron, Tauri) | fast UI iteration | excluded by the master prompt ("not a browser website"); weak fit for shell integration and large file lists |
| Cross-platform UI toolkit (Avalonia, Uno) | portability | no upstream explorer; the RDP embedding problem is the same; portability is not a goal |

## Consequences

* Positive: the explorer, its performance work and its shell integration are inherited; new libraries stay testable on macOS and Linux; the upstream history stays intact.
* Negative: the product inherits WinUI 3's limits (airspace, experimental composition APIs) and upstream's choices (a non-default garbage-collector build supplied by the `PublishWithSatoriGC` MSBuild SDK,
  `src/Files.App/Files.App.csproj:4`, and a preview Windows SDK projection package, `Directory.Build.props:9`; both are recorded in `docs/KNOWN_LIMITATIONS.md`); every upstream merge needs a Windows build to be
  trusted; upstream's licenses and notices apply to the adopted files (`docs/LICENSING.md`).
* Risk accepted for now: upstream's FTP stack sends credentials unencrypted (`docs/SECURITY_MODEL.md`, F1); FilenQ does not reuse it for new remote providers.

## What would confirm or reverse this

Confirm (all required):

1. The baseline compiles on a Windows runner and the resulting package installs and starts on an authorized Windows device (M0 gate; `docs/IMPLEMENTATION_ROADMAP.md`).
2. The tab-host spike shows that a non-explorer tab, and an explorer inside a tile, are achievable with changes small enough to keep merging upstream (`docs/ARCHITECTURE.md`, 2.5).
3. The RDP spike finds at least one approach that meets its criteria, or the owner accepts the windowed fallback (`docs/rdp-embedding-feasibility.md`, 5 and 6).

Reverse or reconsider (any one):

* The baseline cannot be built or packaged on a Windows runner with reasonable effort.
* The tab-host spike requires pervasive changes to the selection and serialization path, so that merging upstream becomes impractical. What counts as "impractical" is the owner's judgment, to be made with the
  spike's diff in front of them.
* No RDP approach meets the criteria and the owner rejects the alternatives.
* Windows App SDK removes or changes an experimental API that upstream depends on and no replacement exists.
* Measured explorer performance in the baseline turns out worse than what the product needs. No measurement exists yet (`docs/PERFORMANCE_BUDGET.md`).

## Evidence quality

Code reading with line citations; macOS test runs for the FilenQ libraries; web documentation read on 2026-11-13. No Windows build, no CI run, no interactive test. This ADR is therefore a reasoned starting
position, not a validated result.
