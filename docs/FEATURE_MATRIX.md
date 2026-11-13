# Feature matrix

Last updated: 2026-11-13 (milestone M0, in progress).

One row per capability of the master prompt (features F1 to F8) and of the owner's kickoff message. **Upstream** says what the adopted Files code has, where the audit established it (`docs/ARCHITECTURE.md`);
"not audited" means nobody has looked. **FilenQ state** uses the project vocabulary: `NOT STARTED`, `IN PROGRESS`, `BUILT UNTESTED`, `TESTED ON WINDOWS`, `VERIFIED`, `BLOCKED`. No row is `BUILT UNTESTED` or higher,
because **nothing has been built or tested on Windows**. "Library, macOS tests" means a UI-independent library whose tests passed on macOS; it is not connected to the application.

## F1 Explorer

| Capability | Upstream | FilenQ state | Milestone |
| :--- | :--- | :--- | :-: |
| Tabs, dual panes, sorting, shell context menus, drag and drop, archives | present (the explorer is Files itself) | inherited and unmodified; never run by us | M0 smoke test |
| Tags | present (stored by the out-of-process server) | inherited | |
| Details and preview pane | present, with two modes: details and preview | inherited | |
| Shelf | present (a pane in the main page) | inherited | M7 |
| Command palette | present (a mode of the omnibar) | inherited | |
| Colored tags, smart collections, saved searches, Quick Look, favorites for remote paths | not audited | NOT STARTED | M7 |
| UNC and SMB locations | not audited | NOT STARTED | M7 |

## F2 SFTP, SSH, FTP

| Capability | Upstream | FilenQ state | Milestone |
| :--- | :--- | :--- | :-: |
| FTP and FTPS browsing | present, with credentials sent unencrypted and no TLS request (`docs/SECURITY_MODEL.md`, F1) | not reused by FilenQ | |
| SFTP provider | **absent** | NOT STARTED | M2 |
| SSH host-key verification (unknown, changed, pinned) | absent | IN PROGRESS: library, macOS tests; no UI | M2 |
| SSH local port forwarding with loopback default | absent | IN PROGRESS: library, macOS tests; no UI | M2, M6 |
| Site manager, key and agent authentication, jump hosts | absent | NOT STARTED | M2 |
| Transfer queue, resume, atomic upload, conflict handling | absent for remote | NOT STARTED | M2 |
| Remote edit with a check for changes on the server | absent (FTP streams are non-seekable and no local-copy edit flow was found) | NOT STARTED | M2 |
| Folder compare and synchronization with a dry run | absent | NOT STARTED | M2 |
| SSH key generator in the details panel | absent | NOT STARTED | M2 |
| A Pageant-like key agent | absent | NOT STARTED; meaning to be decided (`docs/PRODUCT_SPEC.md`, section 8) | M2 |

## F3 Terminal

| Capability | Upstream | FilenQ state | Milestone |
| :--- | :--- | :--- | :-: |
| Embedded local terminals (PowerShell, CMD, WSL) | absent: "open terminal" starts an external terminal | NOT STARTED | M3 |
| Embedded SSH shell | absent | NOT STARTED | M3 |
| Tabs, panes, scrollback, search, process-tree cleanup | absent | NOT STARTED | M3 |

## F4 Databases

| Capability | Upstream | FilenQ state | Milestone |
| :--- | :--- | :--- | :-: |
| PostgreSQL session: certificate and name verified, bounded results, cancel reaches the server, read-only by default, usable through the SSH tunnel | absent | IN PROGRESS: library, macOS tests; no UI | M4 |
| SQL Server | absent | NOT STARTED | M4 |
| Object explorer, SQL editor, result grid, transactions, history, export | absent | NOT STARTED | M4 |
| Production indicator and confirmation of destructive statements | absent | NOT STARTED | M4 |

## F5 Remote Desktop

| Capability | Upstream | FilenQ state | Milestone |
| :--- | :--- | :--- | :-: |
| Embedded RDP sessions in tabs or tiles | absent | **BLOCKED** on the spike; feasibility is not established (`docs/rdp-embedding-feasibility.md`) | M5 |
| Saved endpoints, redirection policy, fullscreen, keyboard capture | absent | NOT STARTED | M5 |

## F6 Monitoring

| Capability | Upstream | FilenQ state | Milestone |
| :--- | :--- | :--- | :-: |
| Linux host metrics over SSH, Windows metrics over CIM or WinRM, dashboard | absent | NOT STARTED | M5 |

## F7 Network tools

| Capability | Upstream | FilenQ state | Milestone |
| :--- | :--- | :--- | :-: |
| Tunnel manager | absent | NOT STARTED (the library underneath exists, see F2) | M6 |
| HTTP and API client, TLS inspection, DNS and TCP tests | absent | NOT STARTED | M6 |
| VPN client orchestration | absent | NOT STARTED; must never change corporate VPN policy | M6 |

## F8 Productivity

| Capability | Upstream | FilenQ state | Milestone |
| :--- | :--- | :--- | :-: |
| File previews | present (preview pane, shell preview handlers) | inherited | |
| Inline editors, log tail, bounded large-file reads | not audited | NOT STARTED | M7 |
| Clipboard history (off by default, bounded, clearable) | not audited | NOT STARTED | M7 |
| Permission (ACL) editing in the details panel | switched off in the UI (`docs/SECURITY_MODEL.md`, F5) | NOT STARTED | M7 |

## Workspace (kickoff message)

| Capability | Upstream | FilenQ state | Milestone |
| :--- | :--- | :--- | :-: |
| Tool tabs that are not explorers (serialization, tear-off, sidebar tolerance) | only the explorer page implements the tab-content contract | IN PROGRESS: written, with one tab on it (Hosts); six upstream-owned files edited (`UPSTREAM.md`); **UNCOMPILED on Windows, UNTESTED**; while such a tab is selected the toolbar and the preview pane stay visible and inert (`docs/KNOWN_LIMITATIONS.md`, F2) | M1 |
| Four tiles on screen, connected to one host, saved locally | absent | NOT STARTED; design only; the explorer-in-a-tile question is open | M1 |
| Host profiles and layout presets | absent | IN PROGRESS: the model, the validation and a versioned, atomically written store exist as a library with 249 test results on macOS (`docs/ARCHITECTURE.md`, 2.3). A **Hosts tab** lists, filters, adds, edits and removes them and offers recovery when the file is unreadable (written, **UNCOMPILED on Windows, UNTESTED**, `docs/ARCHITECTURE.md`, 2.4.1); a host has no connections yet, no secret store is connected to it, a layout is only a stored key | M1 |
| Credential storage for saved passwords and key passphrases | upstream: Git credentials in `PasswordVault`, FTP credentials in memory | IN PROGRESS: a store on the Windows Credential Manager exists (`docs/DECISIONS/ADR-002-windows-secret-storage.md`, provisional); its logic is tested against a fake on macOS and **every call into the real Windows API is untested**; no UI uses it | M1 |
| Persisted settings, workspaces and history | the explorer persists its own settings and tab session | inherited; FilenQ storage not started | M1 |

## Platform and delivery

| Capability | Upstream | FilenQ state | Milestone |
| :--- | :--- | :--- | :-: |
| Windows x64 test package from CI | an upstream release pipeline exists and cannot run here | IN PROGRESS: workflow written, never run (`docs/WINDOWS_BUILD_AND_TEST.md`) | M0 |
| Signed distribution, update channel, notices | upstream's own, tied to its identity | NOT STARTED | M8 |
