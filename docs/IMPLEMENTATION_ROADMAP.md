# Implementation roadmap

Last updated: 2026-11-25 (milestone M0, in progress).

This roadmap follows `CURSOR_MASTER_PROMPT.md` (sections 9 to 12). It lists what each milestone is for, what has to be true before it starts, the smallest first vertical slice, the evidence that closes it,
and how it is rolled back. Current state per module: `docs/IMPLEMENTATION_STATUS.md`. The next task: `docs/NEXT_TASK.md`.

## Rules that apply to every milestone

* **One milestone at a time, in order.** A later milestone does not start until the previous gate holds by observed evidence. Preparing designs and UI-independent libraries that a spike needs is allowed;
  features are not. **Exception, by the owner's instruction of 2026-11-13** (`docs/NEXT_TASK.md`, "Owner decisions"): M1 and later slices are built before the M0 gate is met, with Windows testing deferred to the end. The gate itself is not changed and not claimed; whatever is built under the exception is labeled `UNCOMPILED` / `UNTESTED` until CI and the owner's tests say otherwise.
* **Smallest end-to-end slice first**, real behavior only: no placeholder UI, no handler that looks functional but does nothing, no simulated SQL, SSH or RDP session.
* **Evidence vocabulary:** `NOT STARTED`, `IN PROGRESS`, `BUILT UNTESTED`, `TESTED ON WINDOWS`, `VERIFIED`, `BLOCKED`. "Compiled on CI" is not "tested on Windows"; `VERIFIED` is reserved for features that were
  tested as described in `docs/TEST_MATRIX.md`.
* **Every gate is closed by a report** in the format of master prompt section 12 (commit, branch, implemented, tests on macOS, Windows CI run and result, Windows interactive test status, limitations, blockers).
* **Changes to upstream-owned files** are small, listed in `UPSTREAM.md` and covered by a test or a manual check.
* Nothing is pushed, released or installed on a company machine without the owner's explicit authorization.

## M0 Baseline and feasibility (IN PROGRESS)

Goal: a real, buildable baseline, and honest answers to the three feasibility questions before any deep change.

| Gate item (master prompt) | State |
| :--- | :--- |
| The baseline compiles on Windows CI | **NOT MET.** The workflow is written and lint-clean; it has never run |
| A demonstrably testable artifact, or a documented signing/distribution blocker | **NOT MET.** The packaging path is written and tested only on synthetic input |
| An explorer smoke test on Windows before core behavior is modified | **NOT MET.** No Windows test has happened |
| Architecture and RDP blockers are recorded | **PARTIAL.** Architecture is documented from code reading, the RDP experiments are planned, none has been run |

Work inside M0:

| Task | State |
| :--- | :--- |
| A: adopt upstream, audit architecture, licensing and dependencies | done locally (`UPSTREAM.md`, `docs/ARCHITECTURE.md`, `docs/LICENSING.md`) |
| B: reproducible Windows CI build and test package | written, never run (`docs/WINDOWS_BUILD_AND_TEST.md`) |
| C1: tab-host spike | design only (`docs/ARCHITECTURE.md`, 2.5); no patch, no compile |
| C2: RDP spike | plan only (`docs/rdp-embedding-feasibility.md`); no code, no experiment |
| C3: SSH tunnel and PostgreSQL spike | done and tested on **macOS only** (`filenq/`) |
| D: documentation set | in progress |

Rollback: nothing in M0 changes upstream-owned files; everything FilenQ added can be removed by deleting the added paths (`UPSTREAM.md`).

**M0 closes when all four gate items are met and the owner has read the report.** The first two need a GitHub repository and a Windows runner; the third needs an authorized Windows device. None can be done from the macOS
development machine.

## Cross-cutting tracks

| Track | What | Needed before | Notes |
| :--- | :--- | :--- | :--- |
| Performance baseline | measure the **unmodified** baseline on the same Windows hardware (method in `docs/PERFORMANCE_BUDGET.md`) | any change to core explorer behavior (M1) | needs a Windows machine; no number exists today |
| Credential storage | ADR-002 written (provisional: Windows Credential Manager) and the store written; **confirm on Windows** (the 17 native tests, the packaged application, a company-managed device) | the first persisted secret reaches a user (M2) | `docs/DECISIONS/ADR-002-windows-secret-storage.md`; `docs/SECURITY_MODEL.md`, F2 |
| Licensing | owner chooses the license for FilenQ-authored files; legal review; third-party notice file | any distribution | `docs/LICENSING.md`, items L1 to L7 |
| Branding | replace upstream names, identity and publisher before any build with another identity | any distribution | `docs/LICENSING.md`, section 8 |
| Telemetry | remove or hard-disable Sentry | any non-`Dev` identity | `docs/SECURITY_MODEL.md`, F3 |
| CI | run the four FilenQ workflows and the Windows build, fix what they reveal | M0 gate | none has run |

## Milestones after M0

Each row describes the plan, not the state: all are `NOT STARTED`.

### M1 Workspace foundation

* **Goal:** independent tool tabs or tiles, layouts, host profiles, settings persistence, navigation integration.
* **Starts when:** M0 gate met; performance baseline recorded or consciously deferred by the owner; the tab-host spike has a result.
* **First slice:** make the shell **tolerate non-explorer tab content** (session serialization, tear-off, the sidebar's pane holder; `docs/ARCHITECTURE.md`, 2.4), proven by a tab that shows and edits real, persisted host profiles
  (no connections yet).
* **Progress (2026-11-27, slice H1, started before the gate, under the owner's override of the order):** the layout of the tiles of one screen exists as a library, `FilenQ.Workspace` (19 files, 1,952 lines of C#, no package, no UI type): a tree of at most 16 tiles that are split in columns or rows and edited (split, close, drop, swap, resize, equalize, focus, zoom, change of content) by functions that return a new layout or say why they refuse, arranged into pixel rectangles, with the zones of a tile that another can be dropped on, the drag of a divider and the focus by direction, presets such as four squares, and a bounded, versioned text form that can hold no password. 394 test results on macOS from 223 test methods, among them 150 runs of 100 random edits with fixed seeds, and mutation checks of 342 definitions (333 caught, 9 classified). **Nothing in the application uses it, nothing is saved, nothing was built on Windows, and whether the explorer can live in a tile is open**; the next slices are the connection of tiles to one host (H2, a library) and the tile host in the application (H3, UNCOMPILED) (`docs/KNOWN_LIMITATIONS.md`, section X).
* **Closes when:** serialization tests pass; Windows CI is green; on a Windows device the profile survives restart, a tab can be dragged and torn off without a crash, and explorer tabs behave as before (regression checklist).
* **Rollback:** revert the merge; the profile store is versioned and a failed migration keeps the previous file.

### M2 SFTP / SSH

* **Goal:** a real SFTP provider, site manager, transfers between local and remote, remote edit with change detection, recovery from failures.
* **Starts when:** M1 closed; credential-storage ADR accepted.
* **First slice:** a read-only SFTP folder, implemented through the storage seam the folder view uses (`docs/ARCHITECTURE.md`, 1.4), against a synthetic local SSH server, with the host-key prompt (the policy exists in `filenq/src/FilenQ.Connections`).
* **Progress (2026-11-21, started before M1 closed, under the owner's override of the order):** the library part exists and has macOS tests: the shared SSH connector with the legacy-algorithm opt-in, the file store of trusted host keys and the host-key probe (`filenq/src/FilenQ.Connections`), the generator of SSH key pairs and of OpenSSH key files (`FilenQ.Connections.Keys`, S4a), the SFTP session (`filenq/src/FilenQ.Sftp`: browse, create, delete, rename, permissions, resumable download and atomic version-checked upload; the whole-folder download and upload with the mapping of remote names to safe local ones, and the remote edit session with change detection and conflict resolution, were written there and moved to `FilenQ.RemoteFiles` in slice F2) and the remote layer (`filenq/src/FilenQ.Remote`: a saved host or an `sftp://` address becomes a connected session, with the questions about the host key, user name, password and key passphrase behind an interface, a registry of one shared and a few transfer sessions per login, translation of failures for the file manager, free names for new items and a folder read page by page). Under the same override the first three slices of the adapter in `Files.App` were written, **UNCOMPILED on Windows and UNTESTED** (`docs/ARCHITECTURE.md`, 2.4.2; `docs/KNOWN_LIMITATIONS.md`, section I): S1, the dialogs that answer the questions of a connection and the one set of connections of the process; S2, `RemoteStorageFolder` and `RemoteStorageFile` (`SftpStorageFolder` and `SftpStorageFile` until slice F3) with their hooks in nineteen upstream-owned files (`UPSTREAM.md`, counted with S3b and S3c); S3, opening a file of a server in a program and sending back what it saves (the library side is `RemoteEditHost`, `RemoteOpenPolicy`, `RemoteCopy` and `RemoteMove`, with macOS tests); S3b, the recovery of working copies after a crash (each working folder keeps a journal and a lock; three seconds after the start the folders are looked at; changes that were not sent are offered to be sent and are never thrown away without two answers; the library side is `RemoteEditRecovery`, `RemoteEditSession.AttachAsync` and `RemoteEditHost.RecoverAsync`, with macOS tests, and the dialogs are UNCOMPILED on Windows and UNTESTED); S3c, the bytes of a copy or a move of one item in the card of the status center with a cancel button that stops the transfer, and a question before a save that the server refuses is made by writing into the file itself (the library side has macOS tests; the dialog, the adapter and the two hooks in `FilesystemOperations` are UNCOMPILED on Windows and UNTESTED). The SSH logins of a host can be added, changed, removed and opened from the Hosts tab (S1b, 2026-11-21: the logic has macOS tests, the dialog, the buttons and the use of the Windows secret store are UNCOMPILED on Windows and UNTESTED); the permissions of an item of a server can be shown and changed in the details pane, also for a whole folder tree (S4b, 2026-11-21: the library side, `SftpSession.ChangePermissionsAsync` and `PermissionEditor`, has macOS tests against a real `sshd`; the panel and its two hooks in `InfoPane` are UNCOMPILED on Windows and UNTESTED); the details pane also has an SSH key section that makes a key pair, shows a key that was made or a selected local `.pub` file, copies the public key and installs it on a server after a question (S4c and S4d, 2026-11-21: the library side, `SshPublicKey`, `AuthorizedKeys`, `SftpSession.InstallPublicKeyAsync` and `SshKeyForm`, has macOS tests against a real `ssh-keygen` and `sshd`; `SshKeyView` and its two more lines in `InfoPane` are UNCOMPILED on Windows and UNTESTED); the transfer queue and a progress display for the download that opens a file for editing do not exist. Nothing ran on Windows (`docs/KNOWN_LIMITATIONS.md`, sections G, H and I).
* **Progress, FTP and FTPS (2026-11-25, slices F1, F2 and F3):** the library `FilenQ.Ftp` has macOS tests (623 results against a real `pyftpdlib` server and a scripted one): explicit TLS by default, a certificate accepted by a pin or by chain and name and never by a handler that says yes, browsing, operations on single entries and the transfer of single files with a part file and a temporary file. **Since F2 and F3 the application uses it.** `FilenQ.RemoteFiles` is the protocol-neutral file session, with one folder transfer, one edit session and one permission walk for SFTP and FTP; `FilenQ.Remote` connects a saved FTP login or a typed `ftpes://`, `ftps://` or `ftp-insecure://` address with the certificate of the server decided before any password is asked for and the certificates that a person trusted kept in a store; the Hosts tab adds, changes, removes and opens FTP logins; and the storage items of the folder view serve both protocols. All of it has macOS tests against a real `sshd` and `pyftpdlib` **except the application side, which is UNCOMPILED on Windows and UNTESTED**. **Upstream's own FTP items no longer answer for these addresses**; the folder transfer is not called by the application and there is no queue (`docs/KNOWN_LIMITATIONS.md`, sections N and O).
* **Progress, permissions over both protocols and the import of hosts (2026-11-25, slices N1, I1 and I2):** the permission pane of the details pane works over any session that has the feature `Permissions`, so FTP gets it too (the walk over FTP is by path and not safe against somebody who can write in the tree: `docs/KNOWN_LIMITATIONS.md`, P4). The Hosts tab has an **Import...** dialog for the hosts of an OpenSSH configuration, PuTTY sessions and WinSCP sites, and for the host keys of a `known_hosts` file (`FilenQ.Profiles.Import`, `FilenQ.Connections` and `FilenQ.Remote.HostImports`; the OpenSSH and `known_hosts` readers are compared with the real `ssh -G` and `ssh-keygen`; nothing is written before the person has seen the plan, and a WinSCP site without encryption is added only after a box in the review step is ticked, which the service enforces). The dialog and the registry readers are UNCOMPILED on Windows and UNTESTED, and the mapping of PuTTY and WinSCP was never compared with a real export (`docs/KNOWN_LIMITATIONS.md`, section Q).
* **Progress, the transfer queue and the synchronization of folders (2026-11-25, slices T1 and Y1):** `TransferManager` in `FilenQ.Remote` runs transfers between this computer and servers on lanes, each holding a session of its own (three per login and eight in all), in the order they were added, with cancel, a retry by itself for a lost connection or a timeout, a retry by a person that leaves what arrived alone, resume of a download in its part file, progress, speed and time left, and tells its changes one at a time. `FilenQ.RemoteFiles.Sync` compares a folder of this computer with a folder of a server and says what a synchronization would do (a dry run), then does it and checks every file again before it acts. Both have macOS tests, against a real `sshd` and a real FTP server over TLS for the paths that matter, and were put through mutation checks (`docs/TEST_MATRIX.md`, section 2). **The Transfers tab, the commands that start a download, an upload or a synchronization, and the synchronization dialog are UNCOMPILED on Windows and UNTESTED**, are in the command palette only, and the explorer's own copy and drag do not use the queue (`docs/KNOWN_LIMITATIONS.md`, section R).
* **Progress, logins that ask questions (2026-11-27, slice K1):** `FilenQ.Connections` has keyboard-interactive logins (a person answers the questions of an SSH server through a function; the texts are cleaned and bounded, nothing is asked before the host key was verified, a person who gives no answer ends the login and nothing is sent) and combined logins (a key or a password, then a code), and a password login was tested against a server that checks passwords for the first time (118 new results, 40 of them against a throwaway SSH server that is a test tool only; the NativeAOT probe runs the logins). **Slice K2 (the next bullet) put the questions in the connector and the dialogs, and slice K3 (the one after) lets a profile hold a combined login; OpenSSH with PAM, Windows and a CI runner were never involved** (`docs/KNOWN_LIMITATIONS.md`, section W).
* **Progress, the questions of a server in the connector and in the dialogs (2026-11-27, slice K2):** a login that uses keyboard-interactive can be opened for files, a terminal, the forward of a database and as a jump host; the person is asked in a dialog (one round at a time, the words of the server as plain text, a box for each question), nothing that is typed is kept, a person who declines ends the login with nothing sent, and such a login is given three minutes (14 new results in `FilenQ.Connections.Tests` (5 in `KeyboardInteractiveRouteTests` and 9 in `SshLoginTimeoutTests`) and 7 more in `FilenQ.Remote.Tests` (12 in `RemoteConnectorQuestionsTests` and 6 in `RemoteCredentialLogicTests`, less the tests of the refusal that went with the code); mutation checks of 20 definitions, 19 caught and 1 equivalent). **The dialogs are UNCOMPILED on Windows and UNTESTED, files and a terminal behind a login that asks were not run against a server that asks, and OpenSSH with PAM, Windows and a CI runner were never involved** (`docs/KNOWN_LIMITATIONS.md`, W11 to W15).
* **Progress, combined logins in a profile and in the dialog (2026-11-27, slice K3):** a saved SSH login can say that the server asks its questions after the password, the key or the agent was accepted (`SshEndpoint.ThenQuestions`: the rule of `ProfileValidator` refuses it on a login that is questions already, the login editor and the form carry it, the file stays at version 1 and has the property only when it is true), and `RemoteConnector` joins the two into one login (`CombinedAuthentication`) for files, a terminal, the forward of a database and jump hosts: the code is asked only when the server wants it, is never saved, and a refused code is not asked for again, while a refused password is asked for again until the server has put its questions (21 new results in `FilenQ.Remote.Tests` (9 in `RemoteConnectorCombinedLoginTests`, 5 in `RemoteCredentialLogicTests` and 7 in `SshLoginEditorTests`) and 2 in `FilenQ.Profiles.Tests` (one of the rule in `ProfileValidatorTests` and one of the file in `ProfileStoreTests`), 9 of them against the throwaway SSH server; mutation checks of 20 definitions, all caught, one of the first round only after a test was written for it). **The box of the login dialog is UNCOMPILED on Windows and UNTESTED, the import of hosts does not set it, and OpenSSH with PAM, Windows and a CI runner were never involved** (`docs/KNOWN_LIMITATIONS.md`, W16 to W20).
* **Closes when:** provider tests pass against the fixture on Linux and Windows; a Windows interactive test covers unknown-host, changed-host-key, listing, cancellation and disconnect; transfer and edit slices each have their own tests.
* **Rollback:** the provider is registered behind a setting; removing the registration restores upstream behavior.

### M3 Terminal

* **Goal:** local and SSH terminals in tabs, resizing, Unicode, working directory awareness.
* **Starts when:** M1 closed; the decision on the terminal rendering component is written down (**written 2026-11-21 as a provisional ADR: `docs/DECISIONS/ADR-003-terminal-rendering.md`; the owner has not confirmed it**). Work began before M1 closed, under the owner's instruction to build the application code now (`docs/NEXT_TASK.md`, "Owner decisions").
* **Order of slices (changed 2026-11-21):** the SSH session library first, because it can be tested here against a real `sshd` (T-a1, done: `FilenQ.Terminal`, macOS only); then the bridge between a session and a page (T-a2, done), the connection logic of `RemoteConnector` made generic so that a terminal asks like SFTP does (T-b, done), the vendored page and the tab with the "Open terminal" action of a host (T-c, done, UNCOMPILED on Windows and UNTESTED), and the ConPTY session with the catalog of shells and the "Local terminal" button (T-d, done, UNCOMPILED on Windows and UNTESTED).
* **Progress (2026-11-22, started before M1 closed, under the owner's override of the order):** the libraries are written and tested on macOS (`FilenQ.Terminal`: the SSH session against a real `sshd`, the bridge host against fakes, `ConPtySession` against a fake console; counts and mutation checks: `docs/TEST_MATRIX.md`, section 2); the page's scripts are tested in Node against a fake of xterm.js; xterm.js 6.0.0 and three addons are vendored with recorded hashes (`docs/LICENSING.md`, 7.1). **Nothing was built on Windows, and the page never ran in a browser**: the tab, the WebView2 surface and the hooks in upstream-owned files are UNCOMPILED (`UPSTREAM.md`), and the Windows calls of the pseudo-console (`FilenQ.Terminal.Windows`) compiled on macOS and never ran. The measurements that ADR-003 asks for (a flood of 100 MB, `vim`/`tmux`/`htop`, key latency with one and four terminals, memory, a screen reader, a computer without WebView2) have not been made. The tests that start a real shell are written (`ConPtyWindowsTests`) and wait for Windows (`docs/KNOWN_LIMITATIONS.md`, K23).
* **First slice (original wording, still the goal for local shells):** one local shell through ConPTY in a tab, with resize and a proven clean-up of the process tree when the tab closes.
* **Closes when:** automated process-tree and disposal tests on Windows CI; interactive test of rapid open/close, resizing, paste of large text, Unicode.
* **Rollback:** the terminal tab type is removed from the tab allow-list.

### M4 Databases

* **Goal:** PostgreSQL and MSSQL: object tree, editor, results, transactions, read-only mode, SSH forwarding.
* **Starts when:** M1 closed; M2's SSH site and credential handling exist if forwarding is used. **Work began before M1 closed, under the owner's instruction to build the application code now** (`docs/NEXT_TASK.md`, "Owner decisions").
* **First slice:** connect through the existing tunnel and library, run a bounded read-only query, show the result in a virtualized grid. MSSQL needs its own library with the same TLS rules (no `TrustServerCertificate=true`).
* **Order of slices (as done, 2026-11-22):** S5a, the libraries prepared for a database behind an SSH server (a tunnel made from the options of a connection, the TLS name of an endpoint, a forward through `RemoteConnector`); S5b, `FilenQ.Databases` (a saved host's database connected directly or through an SSH server, with the questions and the failures in words); S5c, the logic of a SQL window (`SqlWorkbench`: states, one request at a time, consent before changes, bounded views of a result, the tab target); S5d, the editor of a PostgreSQL endpoint in the Hosts tab and the SQL tab. All four are done for PostgreSQL; the tab and the dialog are **UNCOMPILED on Windows and UNTESTED**. After them: slice K (saved database passwords) and slice L4 (a connection that belongs to the tab, with Begin, Commit and Roll back). Then O1 (the catalog reader), O2 (the logic of an object tree), O3 (the page reader, the logic of a table viewer and the panes of the SQL tab: the list of objects, the structure and the rows of a table) and O4 (the export of a table or of the result of a statement to a CSV file: a stream of rows in the library, the logic of an export, and the dialog, the buttons and the bar in the SQL tab); next, if the owner wants it, O5 (a refresh of the tree after a statement that changes the catalog, and a search across schemas).
* **Progress (2026-11-23):** the libraries are written and tested on macOS against a real PostgreSQL 17 with TLS and a real `sshd` (`FilenQ.Databases` 1181 results; `FilenQ.Sql.PostgreSql` 481 results; mutation checks of `SqlWorkbench`, of the endpoint editor, of the saved-password question of the connector, of the transaction code, of the catalog reader, of the object explorer, of the page reader, of the table viewer and of the export, 1,284 rows in the ledger before slice O4 and 486 more with it; counts and what was not mutation-checked: `docs/TEST_MATRIX.md`, section 2). **Nothing was built on Windows** and the tab has never been seen: the first Windows build is where its XAML is compiled for the first time (`docs/KNOWN_LIMITATIONS.md`, L1). A connection that belongs to a tab with Begin, Commit and Roll back exists (slice L4: the library tested on macOS, the buttons and badges UNCOMPILED on Windows and UNTESTED). The catalog of a database is read by a library (slice O1: schemas, relations, columns, indexes, constraints, tested on macOS), and the logic of an object tree over it exists (slice O2: lazy reads, a filter on the server, the details of the selected relation, answers that are no longer wanted dropped; tested on macOS). Since slice O3 a table is read page by page by a library (the page reader), the logic of a table viewer exists (both tested on macOS), and the SQL tab has a list of objects, a structure pane and a rows view (**UNCOMPILED on Windows and UNTESTED**; nobody has seen them: L1, L22 to L26). Since slice O4 a table, or the result of a statement run again, can be exported to a CSV file (the stream, the logic and the file layer tested on macOS; the dialog, the buttons and the bar **UNCOMPILED on Windows and UNTESTED**: L27 to L34; slice O4d measured the export on one Mac and replaced a slow reading of text, L31). Not started: SQL Server, an export in a format other than CSV, history and saved scripts (L3), paging of the results of a statement (L6), sorting and filtering of the rows of a table, editing in the grid, highlighting and completion. A saved database password exists in the library and in the dialog of a database (slice K; the dialog is UNCOMPILED on Windows and UNTESTED, and the Credential Manager was never written from it: L2).
* **Closes when:** library tests on Windows CI; interactive test of cancel, network loss, bounded results and the production indicator.
* **Rollback:** the database tab type is removed from the tab allow-list.

### M5 RDP and monitoring

* **Goal:** an embedded RDP session as validated by the spike; host monitoring and a dashboard.
* **Starts when:** the RDP spike has a result and ADR-002 is written (`docs/rdp-embedding-feasibility.md`, 6). **BLOCKED until then.**
* **First slice:** one session using the approach the spike selected, with the lifecycle criteria of the spike.
* **Closes when:** the spike's criteria hold in the product on an authorized Windows device, including focus, DPI and overlays.
* **Rollback:** the RDP tab type is removed; sessions are never auto-started.

### M6 Network administration tools

* **Goal:** HTTP/API client, TLS, DNS and TCP utilities, a tunnel manager, controlled vendor VPN integration.
* **Starts when:** M2 closed (tunnels share the SSH layer). **Started before that, on the owner's override of the order (2026-11-13; `docs/NEXT_TASK.md`, "Owner decisions"):** M2 is not closed.
* **First slice:** the tunnel manager over the existing tunnel library, listing real tunnels with state and the host-key policy. **Built instead, first (slice W1, 2026-11-26, library only, macOS tests, no window):** the TCP check and the TLS inspector, which need no decision on how saved tunnel definitions are kept (`docs/KNOWN_LIMITATIONS.md`, S3). **Built second (slice W2, 2026-11-27, library only, macOS tests, no window):** the HTTP probe (TLS by FilenQ's rules and no option that accepts a failing certificate; redirects under rules that include a refusal to be led from the internet into the local network; headers that identify the caller kept from another origin; one persistable form without secrets, with a test). **Built third (slice W4, 2026-11-27, libraries only, macOS tests, no window):** the tunnel manager, and the design for its saved definitions that the first slice had waited for: a tunnel is a kind of endpoint of a host (no seventh store, no secret of its own, a login of any host to go through), started and stopped through the connector of every SSH connection, on the loopback address only, without reconnecting by itself. **Built fourth (slice W3, 2026-11-27, library only, macOS tests, no window):** the DNS client: its own wire format over UDP and then TCP with EDNS and its fallback, a reader of messages that is strict and bounded, the answer written as `dig` writes it and compared with `dig`, the servers of the system without a resolver of the system, and one form that may be kept and holds no answer. Next: a tab for each tool (W5, UNCOMPILED when written).
* **Closes when:** tests per tool; sensitive headers are excluded from persisted logs (test).
* **Constraint:** VPN integration never changes corporate VPN policy; it is limited to what an authorized, documented client interface allows and needs the owner's approval first.
* **Rollback:** each tool is a separate tab type and can be removed individually.

### M7 Explorer enhancements

* **Goal:** clipboard history, Quick Look, safe previews and editors, search, smart collections, Shelf and favorites.
* **Starts when:** M1 closed. Compare with what upstream already provides (it has a shelf and preview panes) before building anything.
* **First slice:** chosen after that comparison; no duplicate of an upstream feature.
* **Closes when:** explorer performance is compared with the recorded baseline.
* **Rollback:** each enhancement is behind its own setting.

### M8 Hardening and delivery

* **Goal:** deployment choices, update strategy, code signing, a performance regression suite, notices, manual, real-world smoke tests.
* **Starts when:** M1 to M7 closed or consciously descoped by the owner; license and branding items closed.
* **Closes when:** a signed package installs on an authorized device, the regression suite runs in CI, the third-party notice file is generated and reviewed, and the final acceptance scenarios of master prompt section 11 are walked through.
* **Rollback:** a release is withdrawn by the owner; no automatic update exists until this milestone.

## Dependencies at a glance

```
M0 gate ──► M1 ──┬─► M2 ──┬─► M4 (forwarding)
                 │        └─► M6
                 ├─► M3
                 ├─► M4
                 ├─► M7
                 └─► M5 (also needs the RDP spike result)
M1..M7 ──► M8
```

## What is deliberately not on this list

Multi-monitor RDP, a plugin system, cloud sync of settings, and anything that touches production hosts. They need the owner's explicit decision and a documented threat analysis before they enter a milestone.
