# Feature matrix

Last updated: 2026-11-22 (milestone M0, in progress).

One row per capability of the master prompt (features F1 to F8) and of the owner's kickoff message. **Upstream** says what the adopted Files code has, where the audit established it (`docs/ARCHITECTURE.md`);
"not audited" means nobody has looked. **FilenQ state** uses the project vocabulary: `NOT STARTED`, `IN PROGRESS`, `BUILT UNTESTED`, `TESTED ON WINDOWS`, `VERIFIED`, `BLOCKED`. No row is `BUILT UNTESTED` or higher,
because **nothing has been built or tested on Windows**. "Library, macOS tests" means a UI-independent library whose tests passed on macOS. "UNCOMPILED" means code of `Files.App` that only the semantic check on macOS compiled (C# without the XAML compiler) and that nobody ran.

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
| SFTP library: browse (streamed), create, delete (links are never followed), rename, permission bits (of one item or of a whole tree, links and special files left out), modification times, resumable download, atomic version-checked upload, whole-folder download and upload (links skipped, names mapped for the local side) | absent | IN PROGRESS: library `FilenQ.Sftp`, macOS tests against a real `sshd`; used by the storage items of the next rows, never built on Windows (`docs/KNOWN_LIMITATIONS.md`, section G) | M2 |
| Connecting a saved host or an `sftp://` address to an SFTP session: the questions about an unknown or changed host key, user name, password and key passphrase, secrets from the secret store, one shared and a few transfer sessions per login, translation of failures for the file manager, free names for new items, a folder read page by page | absent | IN PROGRESS: library `FilenQ.Remote`, macOS tests against a real `sshd`; the questions are dialogs in `RemoteInteraction` (UNCOMPILED, never seen), **a successful password login was never tested**, never built on Windows (`docs/KNOWN_LIMITATIONS.md`, sections H and I) | M2 |
| SFTP provider for the folder view (`BaseStorageFolder`): an `sftp://` address in the address bar or of a saved host opens a folder; list by pages, properties, create, rename, move, delete, copy to and from this computer and other servers, read for a preview | **absent** | IN PROGRESS, **UNCOMPILED on Windows, UNTESTED**: `SftpStorageFolder` and `SftpStorageFile` (`src/Files.App/Workspace/Remote`) with thirteen small hooks in upstream files (`UPSTREAM.md`); the card of the status center shows the bytes of a copy or a move of one item and its cancel button stops the transfer (several items count items; **not compiled or seen on Windows**), no transfer queue; what the rest of the file manager does for such a folder was not checked command by command (`docs/KNOWN_LIMITATIONS.md`, section I) | M2 |
| SSH host-key verification (unknown, changed, pinned) | absent | IN PROGRESS: library (tunnels and SFTP), a file store of trusted keys and a probe that learns a key without sending a credential, macOS tests; the question whether to trust an unknown key (with its fingerprints) and the offer to forget a changed one are dialogs of the SFTP storage items (UNCOMPILED, never seen), nothing lists or removes trusted keys, and the store was never run on Windows (`docs/KNOWN_LIMITATIONS.md`, H2) | M2 |
| SSH local port forwarding with loopback default | absent | IN PROGRESS: library, macOS tests; no UI | M2, M6 |
| Legacy servers and appliances (old key exchange, CBC ciphers, SHA-1 MAC, SHA-1 RSA host keys) as an explicit per-host opt-in | absent | IN PROGRESS: library, macOS tests against a real `sshd` restricted to each old algorithm; `FilenQ.Remote` maps the flags of a profile to a connection (macOS test against a real `sshd`), and no UI shows the opt-in (`docs/SECURITY_MODEL.md`, section 3) | M2 |
| Site manager, key and agent authentication, jump hosts | absent | IN PROGRESS: login with a private key file or a password exists in the library. The Hosts tab has a dialog that adds, changes and removes the SSH logins of a host, and an "Open files" button that opens a login's folder in a new tab: the logic (`SshLoginEditor`, `RemoteStart`) has macOS tests against a real `sshd`; the dialog, the buttons and the wiring are **UNCOMPILED on Windows, UNTESTED** (`docs/KNOWN_LIMITATIONS.md`, F8 to F11). **Login with an SSH agent** (the agent slice: the keys of an agent that speaks the OpenSSH agent protocol, through `SSH_AUTH_SOCK` or the pipe of the Windows OpenSSH agent) works in the library and the remote layer for files, terminals and forwards, also through jump hosts, with macOS tests against a real `ssh-agent` and `sshd`; the method "SSH agent" of the login dialog is **UNCOMPILED on Windows, UNTESTED**, and nothing ran on Windows (`docs/KNOWN_LIMITATIONS.md`, section M). Keyboard-interactive login is NOT STARTED (a login that uses it is listed and kept but cannot be opened). **Jump hosts: the library and the remote layer open a login through a chain of up to five of them** (macOS tests against real `sshd` processes on loopback, `docs/KNOWN_LIMITATIONS.md`, H11), **and the login dialog has a list "Connect through" in which one is chosen** (slice J2: what the list offers is worked out by `JumpHostChoices` from the rules of the profile store and has macOS tests, while the list and its texts are **UNCOMPILED on Windows, UNTESTED**, F10). The host-key pin of a login cannot be edited in the tab, and PuTTY `.ppk` keys are untested | M2 |
| Transfer queue, resume, atomic upload, conflict handling | absent for remote | IN PROGRESS: resume, atomic upload, detection of a changed remote file and the policy for files that exist at the destination (fail, skip, replace) are in the library (macOS tests); a folder transfer is serial on one connection; the transfer queue is NOT STARTED | M2 |
| Opening a file of a server in the program for its kind and saving it back: a double-click fetches a working copy, a program edits it, what it saves is sent to the server by itself, a change that somebody else made on the server is never overwritten without a question | absent (FTP streams are non-seekable and no local-copy edit flow was found) | IN PROGRESS: the library side (`RemoteEditSession`, `RemoteEditHost`, `RemoteOpenPolicy`: a private working copy, change detection by size, time and SHA-256, automatic save after two quiet seconds with growing retries, conflict resolution, flush before exit, and a journal and a lock in each working folder so that the next start finds what a crash left and offers to send it; macOS tests against a real `sshd`) and `RemoteEditService` in `Files.App` (**UNCOMPILED on Windows, UNTESTED**). Programs of a server are refused, scripts are opened in an editor and never run, the copy is marked as downloaded. A save that the server refuses because the user may not create files in the folder ends in a question whether to write into the file itself, which only a person who agrees gets (`RemoteEdit.AllowWriteInPlaceAsync`; macOS tests against `sshd` for the library, the dialog **UNCOMPILED, UNTESTED**). **No progress and no cancel while the file is fetched for opening, no list of open edits, no way to discard from the dialog a folder that a crash left and that cannot be trusted, no setting for writing in place** (`docs/KNOWN_LIMITATIONS.md`, G11, H10 and I3, I5 to I13) | M2 |
| Folder compare and synchronization with a dry run | absent | NOT STARTED | M2 |
| SSH key generator in the details panel | absent | IN PROGRESS: the library `FilenQ.Connections.Keys` exists (Ed25519, ECDSA P-256, P-384 and P-521, RSA 3072 and 4096; OpenSSH private key files with an optional passphrase and the public line; a file is only ever created and never replaced; reading a public key line or a `.pub` file strictly, with the fingerprint that `ssh-keygen -l` prints; macOS tests: the saved files are read by the real `ssh-keygen` and by SSH.NET, and a real `sshd` accepts a login with them; **the Windows access list of the private file never ran**), and so does the install of a public key into `~/.ssh/authorized_keys` of a server (`SftpSession.InstallPublicKeyAsync`: no duplicate, safe modes, an atomic version-checked replace; a real `sshd` refuses the key before and accepts it after). The section of the details pane (`SshKeyView`: make a key pair and save it, see the key just made or a selected local `.pub` file, copy the public key, **Install on a server…** after a question that names the file) is written in C# and is **UNCOMPILED on Windows and UNTESTED**; the XAML compiler has not seen the `x:Bind` that holds it. No `.ppk`, no key import, and the section does not add a key to an agent | M2 |
| Permission editor for remote files (bits, octal, `rwx` text, setuid, setgid, sticky, a whole folder tree) | absent (upstream's Windows ACL editing is switched off, F5 below) | IN PROGRESS, **UNCOMPILED on Windows, UNTESTED**: the rules and the recursive change are in the libraries (`UnixPermissions`, `PermissionEditor`, `SftpSession.ChangePermissionsAsync`; macOS tests against a real `sshd`); the panel in the details pane (`RemotePermissionsView`, two hooks in `InfoPane`) was written by reading the upstream code and compiled only by the semantic check; owner and group are shown and cannot be changed (`docs/KNOWN_LIMITATIONS.md`, J5); items on this computer are not covered | M2, M7 |
| A Pageant-like key agent | absent | IN PROGRESS in one direction: **FilenQ signs in with the keys of an agent that speaks the OpenSSH agent protocol** (the Windows OpenSSH agent and the password managers that stand in for it, `ssh-agent` on a Unix system), macOS-tested against a real `ssh-agent`; nothing ran on Windows. **Pageant's own transport and an agent of FilenQ's own that holds keys for other programs are NOT STARTED**; what "Pageant" should mean is still to be decided (`docs/PRODUCT_SPEC.md`, section 8; `docs/KNOWN_LIMITATIONS.md`, M2) | M2 |

## F3 Terminal

| Capability | Upstream | FilenQ state | Milestone |
| :--- | :--- | :--- | :-: |
| Embedded local terminals (PowerShell, CMD, WSL) | absent: "open terminal" starts an external terminal | IN PROGRESS: the session `ConPtySession` and the fixed catalog of shells (PowerShell 7, Windows PowerShell, CMD, WSL, Git Bash) are tested on macOS against a fake console; the Windows calls (`FilenQ.Terminal.Windows`: ConPTY, a job object for the process tree, built through CsWin32) were **built on macOS and never run**; the **Local terminal** button of the Hosts tab and the tab that shows the shell are **UNCOMPILED on Windows, UNTESTED**. No "open a terminal here" from the explorer, no profiles, no WSL distribution choice (`docs/KNOWN_LIMITATIONS.md`, K23 to K26) | M3 |
| Embedded SSH shell | absent | IN PROGRESS: the **session library** `FilenQ.Terminal` (a shell with a pseudo-terminal on a connection of its own, bytes in and out, a bounded output queue with flow control, resize, end and loss detection, cancel that never holds the caller) and `RemoteConnector.ConnectTerminalAsync` (host key and secrets asked as for SFTP) were tested on macOS against a real `sshd`; the **Open terminal** button of a host and the tab are **UNCOMPILED on Windows, UNTESTED**, and the page has never been loaded in a WebView2 (`docs/KNOWN_LIMITATIONS.md`, sections K and K10 to K22) | M3 |
| The renderer: xterm.js in a WebView2, paste, title and link rules, scrollback, search | absent | IN PROGRESS: chosen provisionally in ADR-003. Written: the bridge (the host side tested on macOS, the page side tested in Node against a fake of xterm.js), the vendored xterm.js 6.0.0 with three addons (`docs/LICENSING.md`, 7.1) and the WebView2 surface (**UNCOMPILED, UNTESTED**). **Nothing was measured** and the page never ran in a browser. No search, no themes beyond light and dark, no settings | M3 |
| Tabs, panes, process-tree cleanup | absent | IN PROGRESS: a terminal tab kind with the connection, the questions, the end of a session and the closing written (**UNCOMPILED on Windows, UNTESTED**); the process tree of a local shell is held by a job object that was never run; no panes or tiles (the workspace tile host is not written) | M3 |

## F4 Databases

| Capability | Upstream | FilenQ state | Milestone |
| :--- | :--- | :--- | :-: |
| PostgreSQL session: certificate and name verified, bounded results, cancel reaches the server, read-only by default, usable through the SSH tunnel | absent | IN PROGRESS: the library `FilenQ.Sql.PostgreSql` (57 results on macOS against a real PostgreSQL 17 with TLS, also through a real tunnel) and, on top of it, `FilenQ.Databases`: a saved host's database is connected directly or through an SSH server with the host-key rules of every other SSH connection, the certificate always checked against a name, and the password read from the secret store or asked for only when the server asks (418 results on macOS against a real PostgreSQL and a real `sshd`). **Never built or run on Windows** | M4 |
| The databases of a host in the Hosts tab: add, edit, remove, open a SQL window | absent | IN PROGRESS, **UNCOMPILED on Windows, UNTESTED**: the editor's logic is `PostgreSqlEndpointEditor` (34 results against a real profile store); the dialog and the buttons were compiled only by the semantic check (`docs/ARCHITECTURE.md`, 2.4.6; `docs/KNOWN_LIMITATIONS.md`, L1) | M4 |
| SQL editor and result grid | absent | IN PROGRESS, **UNCOMPILED on Windows, UNTESTED**: a plain monospaced editor (no highlighting, no completion), run the selection or all of the text, stop, a grid of at most 1,000 rows, 16 results and 4,096 characters of a cell, the details of a cell and copy as tab-separated text. What it decides is in `SqlWorkbench` and its helpers, tested on macOS; the page only draws it (L1, L6, L11) | M4 |
| Production indicator and the question before changes | absent | IN PROGRESS: a connection is read-only until the person agrees; a click for most hosts, the name of the host typed for a production host; a badge for production. The logic is tested on macOS, the dialog is UNCOMPILED. Read-only is a convenience, not a boundary, and a statement is **not analyzed** (L5) | M4 |
| Confirmation of destructive statements (a `DROP`, a `DELETE` without `WHERE`) | absent | NOT STARTED: only the change of mode is asked about | M4 |
| Saved database passwords | absent | IN PROGRESS: the library saves a database password through the secret store (`EndpointSecrets`, `PostgreSqlEndpointEditor`) and the connector uses it, tested on macOS with the in-memory store and a real PostgreSQL 17 (26 more test results; 78 mutation checks, all caught); "Ask every time" stays the default. The dialog (choice and password box) and its texts are **UNCOMPILED on Windows and UNTESTED**, and no password was ever written to the real Credential Manager from it. The password follows the endpoint, not its address, and a server may ask for it in clear inside the verified TLS (L2) | M4 |
| SQL Server | absent | NOT STARTED | M4 |
| Object explorer, transactions across runs, history and saved scripts, export to a file, editing in the grid | absent | NOT STARTED (L3, L4, L6) | M4 |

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
| Host profiles and layout presets | absent | IN PROGRESS: the model, the validation and a versioned, atomically written store exist as a library with 250 test results on macOS (`docs/ARCHITECTURE.md`, 2.3). A **Hosts tab** lists, filters, adds, edits and removes them and offers recovery when the file is unreadable (written, **UNCOMPILED on Windows, UNTESTED**, `docs/ARCHITECTURE.md`, 2.4.1); since S1b the SSH logins of a host can be added, changed, removed and opened from the tab (UNCOMPILED, UNTESTED; see the site manager row), the other kinds of connection (RDP, PostgreSQL, SQL Server) are shown and kept but not created or opened, a layout is only a stored key | M1 |
| Credential storage for saved passwords and key passphrases | upstream: Git credentials in `PasswordVault`, FTP credentials in memory | IN PROGRESS: a store on the Windows Credential Manager exists (`docs/DECISIONS/ADR-002-windows-secret-storage.md`, provisional); its logic is tested against a fake on macOS and **every call into the real Windows API is untested**; the SFTP connection of `Files.App` reads from it, and the login dialog and the database dialog of the Hosts tab write to it when the person chooses "save in the Windows Credential Manager" (all UNCOMPILED on Windows and UNTESTED: the first real write into the store will be on Windows). The library keeps a profile and its secrets consistent for both dialogs with one planner and committer (`EndpointSecrets`): a secret is written before the profile and put back when the profile cannot be saved (29 test results of its own, the tests of both editors, and mutation checks; two tests against a real `sshd` connect with a saved passphrase and with one that is asked for, and three against a real PostgreSQL connect with a saved password); a password typed at a question is not saved | M1 |
| Persisted settings, workspaces and history | the explorer persists its own settings and tab session | inherited; FilenQ storage not started | M1 |

## Platform and delivery

| Capability | Upstream | FilenQ state | Milestone |
| :--- | :--- | :--- | :-: |
| Windows x64 test package from CI | an upstream release pipeline exists and cannot run here | IN PROGRESS: workflow written, never run (`docs/WINDOWS_BUILD_AND_TEST.md`) | M0 |
| Signed distribution, update channel, notices | upstream's own, tied to its identity | NOT STARTED | M8 |
