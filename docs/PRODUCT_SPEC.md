# Product specification

Last updated: 2026-11-13 (milestone M0, in progress).

Sources: `CURSOR_MASTER_PROMPT.md` (authoritative), `IMPLEMENTATION_PLAN.md`, and the owner's kickoff message. This file states **what the product is meant to be**. What exists today is in
`docs/IMPLEMENTATION_STATUS.md`; the capability list with states is `docs/FEATURE_MATRIX.md`; the order of work is `docs/IMPLEMENTATION_ROADMAP.md`. Nothing described here exists yet beyond what those files say.

## 1. Statement

FilenQ Workspace is a Windows-first native desktop application whose center is an excellent local file explorer, extended with the tools a system administrator or developer uses on servers: SFTP and FTP file
management, embedded terminals, embedded Remote Desktop, PostgreSQL and SQL Server administration, host monitoring, and network tools. A **host profile** ties one server's file location, shell, desktop, databases,
tunnels and metrics together. It is not a website, a remote-desktop shell, a row of shortcut buttons or a mock-up.

It is built on the open-source Files explorer (`UPSTREAM.md`) and is inspired by the owner's macOS application filenq.app, but is required to go further on Windows: WinSCP, DBeaver, PuTTY and Pageant, and Windows
Remote Desktop in one place.

## 2. Users and situations

An administrator or developer who moves between several servers every day and today switches between a file manager, WinSCP, PuTTY, Remote Desktop, a database client and a browser. The final acceptance scenarios
(master prompt, section 11) are the concrete statement of what that person must be able to do, for example: browse a remote folder next to a local one and drag files both ways with progress and conflict handling;
open a database that is reachable only through an SSH tunnel; keep several RDP sessions in tabs; restore the whole workspace after a restart.

## 3. Principles

1. **The explorer stays central and excellent**, also when none of the administration modules is used. New views are tabs or panels of the explorer shell; never an external launcher, never a decorative sidebar.
2. **Honest state.** "Connected" means the handshake and authentication succeeded. No placeholder figures, sample results or fake sessions in operational views. A status in the project documents says `VERIFIED` only for what was tested.
3. **Secure by default.** Host keys and TLS certificates are verified; credentials live in an OS secret store; production hosts are visibly marked; destructive actions are confirmed. Details: `docs/SECURITY_MODEL.md`.
4. **Measured performance.** Virtualized lists, bounded results, cancellable I/O, deterministic disposal. Targets are set from measurements, not from hopes (`docs/PERFORMANCE_BUDGET.md`).
5. **Local-first.** Profiles, layouts and history are stored on the user's machine; no cloud service and no telemetry unless the owner approves one explicitly.
6. **Small, real slices.** Each capability is delivered end to end before the next starts (`docs/IMPLEMENTATION_ROADMAP.md`).
7. **Keep Files' conventions** rather than invent a different interface; improve them where the product needs it.

## 4. The workspace

* **Tabs and panels.** A tab can hold a file location, a remote host, an RDP session, a SQL editor, an API tool, a dashboard or a terminal. Closing a tab disposes its connections or visibly keeps them alive.
* **Tiles.** The owner's picture: several views on screen at once, arranged like squares, for example local files, a remote desktop, SSH connections, a terminal and a PostgreSQL connection, all connected to the same host
  and all saved locally. Whether a tile can hold the explorer, and whether the RDP view can live in a tile, are open technical questions with spikes planned (`docs/ARCHITECTURE.md`, 2.5; `docs/rdp-embedding-feasibility.md`).
* **Layout presets** (master prompt, section 5): `Files`, `SysAdmin`, `Database`, `Development`, `Monitoring`, plus user presets, persisted across restarts.
* **Host profile:** name, labels, environment (DEV, TEST or PROD), endpoints, references to credentials (never the secrets themselves), network path, default folders, preferred workspace, connection state. SSH, RDP and
  database logins are separate; no shared password is assumed.
* **Context.** Selecting a server shows what can be done with it: SFTP root, shell, terminal, RDP when configured, databases, metrics, logs, tunnels. A remote path is never confused with a local Windows path.

## 5. The owner's explicit requests and where they land

| Request in the kickoff message | Where it is planned | Note |
| :--- | :--- | :--- |
| a better file manager for Windows, "like WinSCP, DBeaver, PuTTY, Pageant, Windows Remote Desktop all in one" | M2 to M6 | Pageant-style key agent: **a client for agents that speak the OpenSSH agent protocol exists** (the Windows OpenSSH agent, `ssh-agent`, password managers that offer the same; macOS-tested, UNTESTED on Windows); Pageant's own transport and an own agent that holds keys for other programs need the owner's decision |
| drag and drop, including to and from remote folders | M2 | real transfer queue with progress and conflict handling; the explorer's existing drag and drop is the base |
| a file on an FTP/SFTP server opens natively, can be modified in the app, and is saved back | M2 | remote edit: download to a safe temporary location, detect a change on the server before upload, never overwrite silently (master prompt, F2) |
| SSH key generator in the details panel | M2 | the details panel is a real extension point (`docs/ARCHITECTURE.md`, 1.5); algorithm defaults and file permissions of the result need a security review |
| permission changes in the details panel, "like in filenq.app" | M7 | upstream's permission editing is switched off (`docs/KNOWN_LIMITATIONS.md`, B2). **Open:** how filenq.app behaves is not described anywhere in this repository; the owner needs to provide it |
| four panels in squares: local files, remote desktop, SSH, terminal, PostgreSQL; connected; saved locally | M1 for the framework, M3 to M5 for the content | see section 4 |
| "everything must be perfect without performance issues" | all | read as: measured budgets, bounded memory, no UI-thread blocking. No claim of perfection is made, and none can be tested |

## 6. Non-goals

* Running on macOS or Linux: the application is Windows-only. (FilenQ's libraries are portable by design, so that they can be tested on a Mac; that does not make the product cross-platform.)
* A full SSMS or DBeaver clone in the first iteration; multi-monitor RDP; a plugin system; synchronizing settings through a cloud service.
* Anything that changes corporate VPN policy or bypasses its controls; anything that touches production systems during development.
* Reproducing the RDP protocol by hand.

## 7. Quality attributes

| Attribute | Requirement | Where it is made testable |
| :--- | :--- | :--- |
| Performance | near the baseline's start-up and idle behavior when admin modules are unused (number to be set from measurements) | `docs/PERFORMANCE_BUDGET.md` |
| Security | the controls in master prompt section 8 | `docs/SECURITY_MODEL.md` |
| Reliability | cancellation, bounded results, disposal, recovery from network loss and suspend | `docs/TEST_MATRIX.md` |
| Usability | keyboard-first, a command palette, customizable shortcuts, high DPI, light and dark themes, accessibility | not started |
| Localization | Czech and English | upstream has a localization framework; FilenQ strings not started |
| Privacy | no telemetry, redacted logs, opt-in export | `docs/SECURITY_MODEL.md` |

## 8. Questions only the owner can answer

1. The license for FilenQ-authored files, and the final product name (`docs/LICENSING.md`).
2. How filenq.app's permission editing and details panel behave, so that the Windows version can match or improve on them.
3. What "Pageant" should mean here beyond what exists (a client for agents that speak the OpenSSH agent protocol, such as the Windows OpenSSH agent): support for Pageant's own transport, or an own key agent of FilenQ that holds keys for other programs.
4. Whether Windows 10 must be supported (upstream declares a minimum of 10.0.19041.0, which has not been tested) or only Windows 11.
5. How the application is to be distributed (signed MSIX through an own channel, the Microsoft Store, or portable), because it decides the signing and update work in M8.
6. Whether a windowed fallback for RDP (separate windows placed beside the tiles) is acceptable if embedding fails (`docs/rdp-embedding-feasibility.md`, approach D).
