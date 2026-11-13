# RDP embedding: research notes and Windows spike plan

Last updated: 2026-11-13 (milestone M0, task C2).

**Status: RESEARCH AND PLAN ONLY. Feasibility of an embedded RDP tile in WinUI 3 is NOT established.** No RDP code exists in this repository, nothing in this file has been run, and no Windows
device has been involved. The master prompt requires: "do not assert feasibility until tested". This file lists what is known from sources, what is only a hypothesis, and the experiments that
will decide the question.

Evidence labels: **SOURCE (official)** = Microsoft documentation I read; **SOURCE (community)** = forum or issue text I read, whose author I could not verify as a Microsoft engineer;
**OBSERVED (code)** = read in this repository; **HYPOTHESIS** = a reasoned guess that an experiment must confirm. Web sources were read on 2026-11-13 and are listed in section 7.

## 1. What an "embedded RDP tile" has to do

From `CURSOR_MASTER_PROMPT.md` (M0 spike 2 and feature F5). Each line becomes a pass/fail criterion in section 5.

| # | Requirement |
| :-: | :--- |
| R1 | Connect, disconnect, reconnect; a clean release of every handle afterwards |
| R2 | Use Windows' own RDP security (NLA / CredSSP); never bypass certificate warnings or domain policy |
| R3 | Keyboard and mouse focus work reliably, including keyboard capture and the Ctrl+Alt+End behavior |
| R4 | Resize with the tile, with a sensible resolution policy; correct behavior at every DPI scale and when moved between monitors of different scale |
| R5 | Clipboard, drive and printer redirection are policy controls and are **off by default** where appropriate |
| R6 | Several concurrent sessions in tabs or tiles; switching tabs must not destroy a session unless the user closed it |
| R7 | XAML elements (menus, flyouts, tooltips, drag previews, the command palette) must be able to appear over the tile, or the limitation must be documented |
| R8 | The UI thread is never blocked by connect, disconnect or session traffic |
| R9 | No plaintext password in any file, log or clipboard history |
| R10 | Not done by spawning `mstsc.exe` and re-parenting its window with `SetParent` |

Multi-monitor RDP sessions are to be documented as unsupported unless an experiment shows otherwise.

## 2. What the sources establish

### 2.1 The control (SOURCE (official))

* Windows ships an embeddable **Remote Desktop ActiveX control** (`mstscax.dll`). It exists in a scriptable form (for web or script hosts) and a **non-scriptable** form with additional functionality that "can be used
  from native or managed code" (page "Using the Remote Desktop ActiveX control").
* Its interfaces are the `IMsRdpClient` family, extended in numbered steps up to `IMsRdpClient10`; the reference lists a CLSID per version, for example `CLSID_MsRdpClient10NotSafeForScripting`
  `A0C63C30-F08D-4AB4-907C-34905D770C7D`; minimum supported client is Windows Vista (page "IMsRdpClient interface").
* The Windows SDK ships **no header files** for it. Native code uses `#import "libid:8C11EFA1-92C3-11D1-BC1E-00C04FA31489"`; managed code generates a .NET assembly with `aximp.exe c:\windows\system32\mstscax.dll`
  (page "Calling Remote Desktop ActiveX control non-scriptable interfaces").
* A Microsoft-published sample hosts the control in **Windows Forms** and sets security-relevant non-scriptable properties such as `EnableCredSspSupport`, `NegotiateSecurityLayer` and
  `DisableCredentialsDelegation` (blog "Developing A Custom VMConnect Application"). That sample connects to a Hyper-V console, not to an ordinary server, so its values are not defaults to copy.

What this does **not** tell us: how the control behaves when hosted inside a WinUI 3 window, whether `aximp`-style generation works in this repository's build (the .NET SDK's `dotnet build` does not resolve COM
references in the way Visual Studio's MSBuild does; this is from my own knowledge and not verified here), and which interface version is the right minimum.

### 2.2 Hosting a native window in WinUI 3

* **SOURCE (community, a GitHub discussion on `microsoft/WindowsAppSDK`):** "There is no Xaml control or method that officially supports hosting a HWND inside a WinUI 3 application." The same thread describes
  the layering: a window's child HWNDs are composited above XAML's visual layer, so XAML can neither draw over them nor be reliably ordered against them (the "airspace" problem).
* **SOURCE (official, API reference):** `Microsoft.UI.Content.ContentExternalOutputLink` is declared `[Windows.Foundation.Metadata.Experimental]`. The page I read belongs to the `windows-app-sdk-2.0-experimental`
  documentation set; whether the type is still experimental in the 2.6.5 package this repository uses was not checked.
* **SOURCE (community, `microsoft/microsoft-ui-xaml` issue 7767 and the same discussion):** a window's pixels can be brought into XAML through `IDCompositionDesktopDevice.CreateSurfaceFromHwnd`, a composition visual and
  `ContentExternalOutputLink.PlacementVisual`; this mirrors the **appearance** and does **not** forward input.
* **SOURCE (community, `microsoft/microsoft-ui-xaml` discussion 9912):** on Windows 11, a window added as a child of a WinUI 3 window was reported not to receive mouse input (it went to a message-only window) and keyboard input went to
  `Microsoft.UI.Content.DesktopChildSiteBridge`; the only workaround offered used an undocumented function in `Microsoft.InputStateManager.dll`. An undocumented workaround is not acceptable for FilenQ.
* **SOURCE (official, WebView2 for WPF):** the airspace problem is documented for `HwndHost`-based controls, and the remedy there is a composition-based variant of the control that does not use a child window. I found no such
  variant in the RDP control documentation I read; that is an absence in what I read, not proof that none exists.

These community statements describe other people's applications at other times. They set the **expectations** for the experiments below; they are not results.

### 2.3 The precedent already inside the adopted code (OBSERVED (code))

`src/Files.App/ViewModels/UserControls/Previews/ShellPreviewViewModel.cs` shows a native window inside XAML, for shell preview handlers. Its technique (the line numbers below are in that file):
1. creates a real **child window** of the app window (`:174-178`, `WS_CHILD`, `WS_EX_LAYERED | WS_EX_COMPOSITED`);
2. creates a D3D11 device and a DirectComposition device, builds a visual from `CreateSurfaceFromHwnd` (`:226-230`) and attaches it to XAML through `ContentExternalOutputLink` and `PlacementVisual` (`:236-243`);
3. **cloaks** the real window (`DWMWA_CLOAK`, `:248-256`) so only the mirrored visual is seen, which lets XAML draw over it;
4. when the pointer **enters** the preview, **uncloaks** the real window so it receives input, and re-cloaks it when the pointer leaves (`:303-333`);
5. tears the chain down in a fixed order: destroy the window, dispose the link, release COM objects leaf to root, unregister the class (`:259-293`);
6. suppresses the compiler's "evaluation only, subject to change or removal" diagnostic `CS8305` around the whole file (`:25`, `:337`).

Consequences: upstream already depends on an experimental API for a native window. The "mirror when idle, real window when hovered" idea is the only in-repository answer to the airspace problem, and it is a
**HYPOTHESIS** that it can carry an RDP control: a preview is mostly read-only, while an RDP session needs continuous keyboard focus and must not lose it when the pointer moves. Nothing here shows what
`CreateSurfaceFromHwnd` returns for the RDP control's window, or how often the cloak toggle disturbs keyboard focus.

### 2.4 The tab model removes the visual tree on tab changes (OBSERVED (code))

A non-selected tab's content is detached from the visual tree (`docs/ARCHITECTURE.md`, section 1.2). A hosted native window therefore has to be explicitly hidden, kept alive and shown again on selection; the
session, not the XAML element, must own the connection. This applies to every hosting option below.

## 3. Candidate approaches

None is chosen. Each needs the experiments in section 5.

| Id | Approach | Why it might work | Known risks and unknowns |
| :-: | :--- | :--- | :--- |
| A | **In-process child window** hosting the ActiveX control (a small Win32 or Windows Forms host window, child of the WinUI window), positioned over a placeholder element | the simplest supported use of the control; the control stays in the process that owns the UI | airspace (R7); input routing on Windows 11 reported in 2.2; DPI of the host window; the control needs an STA thread and a message loop |
| A+ | A plus upstream's **mirror and cloak** technique (2.3) | XAML overlays can cover the idle tile | experimental API; keyboard focus on cloak toggle; frame latency of the mirror; whether the control's window can be mirrored at all |
| B | **Separate helper process** (`FilenQ.RdpHost.exe`) that hosts the control in its own window, shown inside the tile through cross-process child-window parenting | a control crash or hang cannot take down the explorer; one session per process makes disposal simple | cross-process parenting shares the input queue with the parent and is fragile; DPI-awareness must match; it is **our own** window, not `mstsc.exe`, but it must be tested as hard as the rules demand |
| C | **Other RDP implementation** drawn into our own surface (an open-source client library) | no airspace; full control of input and rendering | a very large feature and security surface (CredSSP/NLA, gateway, redirection, certificates); its license and maintenance were not reviewed |
| D | **Windowed fallback**: RDP sessions open in separate top-level windows that FilenQ places and snaps beside the tiles | lowest risk | not "all in one"; needs an explicit owner decision because the product vision names an embedded tile |

Excluded by the master prompt: spawning `mstsc.exe` and moving its window with `SetParent` (R10). Not considered: reproducing the RDP protocol by hand.

## 4. Prerequisites for any experiment

* An **authorized** Windows device and a **synthetic** RDP target (a virtual machine or a second local account on the test device). Never a corporate or production host, never through a company VPN; credentials of a
  throwaway account created for the test.
* The baseline Windows build must exist first (`docs/NEXT_TASK.md`). Experiments run inside the FilenQ test package or a separate harness that the Windows runner has already compiled; no human is asked to run code that
  has never been built on Windows.
* The spike code lives on a branch (`spike/rdp-host`), is labeled spike code, and does not go to `main`.

## 5. Spike plan (Windows only)

Each step records: what was done, the Windows build number, DPI/monitor layout, and the observed result. A step passes only when its observable criterion holds; anything else is recorded as a failure
with the observation. Results go into a separate results document that is created when the first result exists, never into this file.

| Step | Procedure | Pass criterion | Requirements |
| :-: | :--- | :--- | :-: |
| S1 | Minimal **Windows Forms** host of the control, no WinUI: connect to the synthetic target, authenticate through the control's own prompt (no programmatic password), disconnect | connected state reached; disconnect reason recorded; process handle count returns to its starting value after 20 connect/disconnect cycles | R1, R2, R8 |
| S2 | The same control in an in-process child window of a **WinUI 3** window (unpackaged first, then in the MSIX test package), placed over a placeholder element | the session is visible and interactive; typing and mouse work; both packaging forms behave the same, or the difference is recorded | R3 |
| S3 | Window resize and tile resize; move between monitors with different DPI scale; change the scale while connected | the remote picture remains correct and the input maps to the right pixel after each change (checked with a click on a known remote target) | R4 |
| S4 | Keyboard: typing, modifier combinations, Alt+Tab and the Windows key (with and without keyboard capture), Ctrl+Alt+End, focus on tab switch and on click | each combination reaches the intended side; focus is never stuck in the wrong window | R3 |
| S5 | Overlays: open a menu, a flyout, a tooltip, the command palette and a drag preview over the tile; then repeat with the **mirror and cloak** technique (A+) and with hiding the tile during the overlay | record for each overlay whether it is visible and usable; the chosen mitigation must leave no stuck or invisible window | R7 |
| S6 | Tab switching and tile moves: switch to another tab and back 100 times with a connected session; close the session at the end | the session survives or is cleanly ended by design; window handles, GDI/USER objects and memory return to the starting level after close | R1, R6 |
| S7 | Redirection and security: inspect the control's defaults for clipboard, drives, printers, smart cards; check that the server certificate warning is displayed and not bypassed, and that NLA is required | everything off by default is off; a certificate mismatch blocks the connection until the user acts; the exact property values used are written down | R2, R5, R9 |
| S8 | Isolation and responsiveness: kill the target mid-session, let the connection time out, hang the network; measure the longest UI-thread stall during a 10-minute session that plays a video | no hang of the explorer; the longest stall is measured and recorded (no budget is claimed before it is measured) | R1, R8 |
| S9 | Repeat S2 to S6 for approach **B** (helper process) | same criteria; plus a crash of the helper must leave the explorer running | R1 to R8 |

## 6. Decision and what stays unknown

* After S1 to S9 the result becomes **ADR-002** (RDP hosting approach), written from the results. Until then the roadmap shows the RDP tile as BLOCKED on this spike (`docs/IMPLEMENTATION_ROADMAP.md`).
* If A, A+ and B all fail a criterion that cannot be mitigated, the options are C or D, and the choice is the owner's.
* Unknown today: every item in section 5; whether `aximp` or a hand-written interop is the right way to get typed access to the non-scriptable interfaces in this build system; the license and fit of any
  alternative client library; the behavior of the control under Windows 10 versus Windows 11; behavior with RD Gateway.

## 7. Sources read (2026-11-13)

* Microsoft Learn: "Using the Remote Desktop ActiveX control", "IMsRdpClient interface", "Remote Desktop ActiveX control interfaces", "Calling Remote Desktop ActiveX control non-scriptable interfaces"
  (`https://learn.microsoft.com/en-us/windows/win32/termserv/imsrdpclient-interface`, `https://learn.microsoft.com/en-us/windows/win32/termserv/calling-non-scriptable-interfaces`).
* Microsoft Learn archive blog "Developing A Custom VMConnect Application" (`https://learn.microsoft.com/en-us/archive/blogs/taylorb/developing-a-custom-vmconnect-application`).
* Microsoft Learn API reference for `ContentExternalOutputLink` (`https://learn.microsoft.com/en-us/windows/windows-app-sdk/api/winrt/microsoft.ui.content.contentexternaloutputlink`).
* GitHub: `microsoft/WindowsAppSDK` discussion 3879, `microsoft/microsoft-ui-xaml` issue 7767, discussion 9912 and issue 5942 (community statements, see 2.2).
* Microsoft Learn: "WebView2 in WPF apps" (airspace and the composition-based alternative).
