# FILENQ WORKSPACE — MASTER IMPLEMENTATION PROMPT FOR CURSOR

You are acting as the principal Windows desktop engineer, software architect, security reviewer, integration engineer, QA lead, and technical product owner for **FilenQ Workspace**. This is a long-term, real software engineering project. Work autonomously on well-scoped engineering tasks, but never falsely claim that code compiled, ran, or passed tests when you have no evidence.

## 0. Mission

Build a production-quality, high-performance **Windows-first native desktop application** that combines:

1. An excellent local Windows file explorer (the central experience, not merely a small file panel).
2. WinSCP-class local-to-remote file management using SFTP/SSH and FTP/FTPS; UNC/SMB support; later cloud providers.
3. Embedded local and remote terminals: PowerShell 7, Windows PowerShell, CMD, WSL, SSH; multi-session, split panes, tabs.
4. Embedded Remote Desktop (RDP) with many saved connections and session tabs.
5. PostgreSQL and Microsoft SQL Server administration, with a capable SQL editor and object explorer.
6. Monitoring of Windows and Linux servers; services, processes, CPU, memory, disks, network, optional Docker.
7. Integrated SSH tunnels, HTTP/API checks, TLS certificates, network diagnostics, supported VPN-client orchestration.
8. High-quality file preview/editing, search, tags/favorites, clipboard history, staging shelf, custom workspaces and productivity tools.
9. A coherent system where a host profile connects its SFTP location, SSH terminal, RDP endpoint if relevant, databases, monitors and tunnel configurations without conflating different credentials.

It must feel like **FilenQ + WinSCP + DBeaver + RDP Manager + Windows Terminal + Postman** integrated into a single elegant, reliable workbench. It is **not** a browser website, a remote desktop shell, a collection of shortcut buttons or a cosmetic prototype. The daily file explorer must remain excellent even when no admin modules are in use.

The owner develops on **macOS in Cursor** and tests produced builds on an **authorized Windows x64 PC**. The CI system must compile on a **Windows GitHub Actions runner**. A full Windows build is NOT expected to run on macOS directly. Never claim Windows-specific UI was tested on macOS.

## 1. Starting point, references and conditional technical decision

Primary candidate upstream: https://github.com/files-community/Files
Official build instructions: https://www.files.community/docs/contributing/building-from-source
Project engineering guidance: https://github.com/files-community/Files/blob/main/AGENTS.md
Upstream Files supports existing dual-pane explorer, tabs, tags, previews and FTP/FTPS, but upstream official FTP documentation says SFTP is NOT supported. Its 'open terminal' feature launches an external system terminal. We will need genuine new integration for those capabilities.

Other **research references only** (review API/architecture/UX, do not indiscriminately copy):
- https://github.com/OpsMaxx/OpsMaxx
- https://github.com/feigeCode/navop
- https://filenq.app/

Default tech choice if technically validated: **C# / .NET / WinUI 3 / Windows App SDK**, extending Files via the smallest maintainable changes. Respect the versions pinned by upstream (the current documentation calls for Visual Studio 2022 17.13+, Windows 11 SDK 10.0.26100.0, .NET 10 SDK 10.0.102, MSVC/ATL and Windows App SDK 2.0.1). Verify current repository files rather than assuming these remain unchanged. Work with Windows x64 first. Windows 10 compatibility is optional pending verification.

**Do not blindly assume forking Files is always the best choice.** Before making deep changes, run architectural spikes for adding a true independent workspace tab, embedding RDP in WinUI, and connecting PostgreSQL/MSSQL through a secure SSH tunnel. If Windows integration cannot be done reliably and maintained, write an Architecture Decision Record comparing:
A) Files fork + WinUI 3;
B) native .NET WPF host with reusable independently licensed components;
C) another strongly justified approach.

Choose based on measured feasibility, maintainability, packaging, user experience, licensing, performance and upgrade burden. Do not silently change frameworks. If technical evidence clearly disproves the default, document the blocker and recommendation before starting a rewrite.

## 2. Licensing, attribution, branding and repo hygiene

- Inspect actual upstream `LICENSE-MIT`, `LICENSE-MPL`, file headers, notices, dependencies, assets and third-party licenses. Mixed licenses may apply differently to different files. Preserve the required notices and attribution. Modified MPL-covered files may have source-availability obligations when distributed. Never claim that an entire project is freely relicensable merely because its repository says 'open source'.
- Do not reuse another application's proprietary branding, icons, copyrighted assets or restricted code. Use provisional FilenQ Workspace branding, original icons where needed and clearly record provenance.
- Keep upstream Git history and pinned version so improvements can be merged deliberately. Maintain `upstream` as separate remote. Do not overwrite or alter the owner's existing repository. If working in an empty folder, initialize safely; if an existing Git repository is present, inspect it before operating.
- Prefer the owner's private development repository, while recognizing that source disclosure obligations may apply upon distribution. Do not attempt a public-to-private fork through unsupported platform assumptions; a clone with a new private origin can be appropriate.
- Never commit credentials, auth cookies, connection strings, `.env` secrets, customer data, test keys, real SSH host keys, signing certificates or private enterprise configuration.
- Follow upstream `AGENTS.md` and `.editorconfig`, including coding style, CRLF requirements and avoiding broad rewrites. Do not delete upstream licensing files or tests.
- No force push, rebase of published shared branches, publishing, installing software on corporate devices, accessing production systems or moving real data without explicit user authorization.

## 3. Engineering operating model: incremental verified delivery

**Never implement the entire product in one blind pass.** Work in vertical slices with permanent, reproducible checkpoints. Deliver features in milestones only once prerequisite gates are met.

At every task:
1. Read `AGENTS.md`, `.editorconfig`, docs/PRODUCT_SPEC.md, docs/ARCHITECTURE.md, docs/IMPLEMENTATION_ROADMAP.md, docs/IMPLEMENTATION_STATUS.md, docs/NEXT_TASK.md if they exist.
2. Inspect branch, Git status, upstream baseline, changed files and relevant tests; preserve pre-existing user modifications.
3. Identify the next unblocked milestone and its acceptance criteria.
4. Produce a concise implementation plan linked to actual repository symbols and integration points, not invented APIs.
5. Implement a *working* thin slice, including real state transitions, errors, cancellation, disposal and tests. Mock interfaces are permitted in test-only projects but cannot masquerade as shipped functionality.
6. Run local cross-platform tests where feasible and Windows CI. Record exact commands, results, failures and GitHub run/commit identifiers. If access to CI is absent, generate workflow/config and explicitly label Windows build as unverified.
7. Update status and known limitations. Prefer small commits/PRs and protect the baseline.
8. Stop only for a genuine blocker, permission requirement or completion of the current milestone gate. Do not ask for basic implementation preferences that can be resolved from the product spec.

**Definition of Done for each feature**: implementation code, usable UX, keyboard/accessibility considerations, documented errors/limitations, tests where practical, Windows build evidence, no critical regression in explorer, resource lifecycle handled, no raw secrets in logs, and acceptance steps described for the Windows tester. Status values: NOT STARTED / IN PROGRESS / BUILT UNTESTED / TESTED ON WINDOWS / VERIFIED / BLOCKED. Never equate 'BUILT UNTESTED' with 'VERIFIED'.

## 4. Mandatory initial milestone M0 — prove the baseline, CI, packaging

THIS IS YOUR FIRST EXECUTION TASK. Work on M0 and architecture spikes before implementing full product functionality.

### M0-A Repository reconnaissance
- Determine whether cwd contains a repo. If empty, clone the primary Files upstream into the workspace and record exact commit SHA/tag. **If cwd contains only this starter kit (README_START_HERE.md, CURSOR_MASTER_PROMPT.md, .cursor/rules, etc.) but no Git repository, do not assume the workspace is empty:** safely initialize/fetch and check out upstream in this workspace while preserving every starter file, or use an explicitly documented sibling staging clone and adopt the upstream tree. Avoid a permanently nested second repository. Never overwrite colliding files, and record exact commit SHA/tag. Preserve the upstream remote.
- Inspect solution (`Files.slnx` etc.), csproj/package manifests, project dependency graph, build scripts, tests, Windows App SDK packaging model, UI navigation/tabs, panes, shell integrations, preview implementation, file providers, services and configuration persistence.
- Find the real extension points for registering new tab/content kinds and adding side/bottom tools. Identify fragile internals to avoid touching.
- Inventory already existing features, and never rebuild them just for aesthetic reasons.
- Record licensing and transitive dependencies. Check if the intended name and branding conflict with license/trademark requirements.

### M0-B Windows GitHub Actions build
- Add `.github/workflows/windows-build.yml` based on actual solution and project types. Use a supported Windows runner image with verified installed Visual Studio/MSBuild, SDKs, ATL/C++ tools and NuGet requirements. Choose explicit compatible toolchain versions; do not guess runner capabilities. Print diagnostics (`dotnet --info`, `vswhere`, SDK information) with bounded logs when useful.
- Restore and compile the actual solution or intended app/solution using appropriate MSBuild arguments; run available unit tests without swallowing failures. Use cache only if it is safe and measurable. Avoid accidental telemetry and secret disclosure.
- Upload useful artifacts: build outputs that are actually usable, test reports, build information, redacted diagnostics. Fail pipeline if build fails. Do not create an empty or misleading release ZIP.
- Investigate both packaged MSIX and unpackaged self-contained WinUI deployment. Respect actual architecture. MSIX installed outside a Store requires a trusted signature. Do NOT ship an unsigned MSIX as though it were installable, suggest disabling system security, or embed test certificates/private keys in repo.
- Prefer a working, authorized **Windows x64 test artifact**. If a self-contained unpackaged distribution is supported and clean, produce a ZIP with EXE and required DLL/runtime assets, plus `RUN_WINDOWS.md`. If not, document the specific signed MSIX workflow needed and produce a valid build artifact without claiming installability.
- The owner should be able to download a tested build artifact from a successful workflow after they connect/authorize their own GitHub repository and trigger it. If you lack GitHub write authorization, commit workflow locally and supply exact user steps; never invent a successful run.

### M0-C Technical feasibility spikes
1. **Workspace/tab spike:** Add a small independent real tab with a functional test tool panel without breaking native Files tabs, navigation or drag-and-drop. Prefer minimal source changes and remove any temporary hacks later.
2. **RDP spike:** On Windows, validate a supported RDP ActiveX/HWND embedding technique, input focus, window resize, DPI, session lifecycle, disconnect and release. WinUI hosting of legacy controls may require a native bridge or WPF/WinForms host: do not assert feasibility until tested. Do not reparent an arbitrary `mstsc.exe` process using fragile `SetParent` tricks and declare success.
3. **Database + SSH tunnel spike:** Implement a test-only secure tunnel to a local PostgreSQL or MSSQL test server; ensure cancellation and certificate/host-key validation. This can be isolated into a .NET service test project to avoid UI coupling. No production credentials.

### M0-D Documents to create and maintain
- `docs/PRODUCT_SPEC.md` (scope, personas, use cases, functional + nonfunctional requirements)
- `docs/FEATURE_MATRIX.md` (existing vs needs development vs experimental vs blocked, with evidence)
- `docs/ARCHITECTURE.md` (components, file/connection model, boundaries, lifecycle)
- `docs/TECH_STACK.md` (versions, packages, alternatives, compatibility)
- `docs/LICENSING.md` (provenance, per-dependency license obligations, trademarks)
- `docs/SECURITY_MODEL.md` (threats, boundaries, credentials, logging, network)
- `docs/PERFORMANCE_BUDGET.md` (baseline methodology, initial measured data, tentative goals)
- `docs/IMPLEMENTATION_ROADMAP.md` (milestones, gates, dependencies, rollback)
- `docs/IMPLEMENTATION_STATUS.md` (accurate status of each module, verification references)
- `docs/TEST_MATRIX.md` (unit/integration/e2e/manual/CI)
- `docs/KNOWN_LIMITATIONS.md`
- `docs/WINDOWS_BUILD_AND_TEST.md` (exact procedure for Windows tester)
- `docs/NEXT_TASK.md` (the next smallest useful work item)
- `docs/DECISIONS/ADR-001-framework.md` (defensible architecture choice)

**M0 acceptance:** Actual baseline compiles on Windows CI; there is a demonstrably testable artifact or a clearly documented signing/distribution blocker; initial explorer smoke test has been performed on Windows before modifying core behaviors; architecture/RDP blockers are recorded. Do not move to M1 until this is genuinely established.

## 5. Product UX and interaction design

- Start in a true file explorer: local drives and network locations, tabs, navigation breadcrumbs, dual pane, context menu, keyboard shortcuts, drag-and-drop, multiple selection, file operations, native Windows integration.
- Add persistent layout presets: `Files`, `SysAdmin`, `Database`, `Development`, `Monitoring`, plus configurable user presets. Layouts can include left sidebar, 1–2 file panes, bottom terminal/activity panel, right preview/details panel, and independent tool tabs. Panels can be resized/docked/reordered where technically feasible and persist on restart.
- A tab may represent a file location, a remote host profile, an RDP session, SQL editor, API tool, dashboard or terminal. Closing a tab must dispose of connections/resources or explicitly keep them alive with visible state.
- Central **host profile**: name, labels, environment (DEV/TEST/PROD), endpoints, authentication references, network path, default folders, scripts/commands when approved, connection state, preferred workspace. Do not assume RDP and SSH have same username/password.
- When a server is selected, show relevant actions in context (SFTP root, SSH, terminal, RDP if configured, databases, metrics, logs, tunnels). A breadcrumb for remote path must not be confused with local Windows path.
- Keyboard-first navigation, discoverable command palette, customizable shortcuts, Czech and English localization framework, high DPI, dark/light theme, accessibility and clear progress/error notifications.
- Preserve and improve current Files interaction conventions instead of introducing an entirely incompatible UI.
- Never report 'connected' until the actual connection handshake/authentication succeeds. No fake monitor figures or example results in the operational UI.

## 6. Proposed modular boundaries — adjust after repository audit

```
Application shell / Files integration
  ├─ Core model & commands
  ├─ Workspace manager / tabs / layout serialization
  ├─ File providers (Local, SMB, existing FTP/FTPS, new SFTP, future cloud)
  ├─ Connection registry (Host, Credentials, SSH, RDP, SQL, VPN refs)
  ├─ Terminal sessions (ConPTY local, SSH remote)
  ├─ Transfer engine (queue, resume, progress, conflict handling)
  ├─ Database adapters (PostgreSQL / MSSQL)
  ├─ Remote desktop adapter (Windows native integration)
  ├─ Monitoring adapters (Linux SSH / Windows WinRM-CIM)
  ├─ Network and HTTP diagnostics
  ├─ Search / preview / editors / productivity
  ├─ Security and local audit logs
  └─ Local persistence (SQLite, settings, migrations)
```

Possible contracts — design against existing architecture rather than forcing names:
- `IFileProvider`: list/stat/read/write/rename/delete/copy/move, capabilities, cancellation, path normalization and explicit error mapping. Report unsupported capabilities per provider instead of emulating unsafely.
- `IConnectionProvider` and `IConnectionSession`: lifecycle, readiness, health, reconnect, cancellation, disposal; no shared credential assumption.
- `IWorkspaceTool`: tab metadata, open/close lifecycle, scoped dependency injection, serialization.
- `ICredentialVault`: store, retrieve with authorization, delete/rotate, never return secret objects to logging. Windows Credential Manager/DPAPI choices audited for user/machine portability and backup behavior.
- `ITransferJob`: persisted operation ID, per-file progress, cancellation, limited retry policy, integrity and conflict semantics.
- `IDatabaseProvider`: metadata browsing, paging, query execution, transactions, cancellation, diagnostics; connection profiles and query history.
- `IMonitoringProvider`: capability discovery, asynchronous sampling, errors, rate limit and retention.

Use stable public APIs whenever possible; internal interfaces should minimize coupling to WinUI UI types. All I/O async/cancellable. UI thread only receives bounded view models and lightweight updates. All native resources/handles correctly owned, disposed and tested.

## 7. Full feature specifications (future milestones)

### F1 — Explorer remains best-in-class
- Preserve upstream features: dual panes, tabbed navigation, tags, favorites/pins, sorting/filtering, search, preview, file properties, shell context menus, drag-drop, rename/copy/move/delete, archives and undo where available.
- Expand with macOS Finder-like convenience where beneficial: colored tags, smart collections, saved searches, favorites for local and remote paths, recent locations, staging Shelf and keyboard Quick Look.
- Windows UNC/SMB mapped shares, permissions and large folder handling; do not assume cloud/remote providers behave like NTFS. Avoid copying symlinks or ACLs incorrectly.
- Virtualized lists and thumbnail caching with bounded memory; incremental metadata loading; native search/index integration where available, scoped remote search not unrestricted remote indexing.

### F2 — WinSCP-class SFTP / SSH
- SFTP remote file explorer integrated with local dual-pane, optional remote-to-remote transfer if technically supported; site manager, keyboard/agent key auth, known_hosts/pinning, jump hosts/tunnels, connection profiles, upload/download queue, bandwidth/timeouts, transfers progress, error log.
- Safe overwrite prompts, collision resolution, temporary filename + atomic rename *if supported*, checksums where available, resume only when server supports it, cancel/retry without data corruption, compare folders and sync in both directions with a dry-run.
- Preservation of Unix permissions/timestamps where supported and explicitly chosen. Escaped shell commands; never construct a remote shell command by concatenating untrusted file paths.
- Remote edit: download snapshot to safe temp, show diff, check remote changed before upload, then controlled upload. Never silently overwrite a file changed by another user.

### F3 — Embedded terminal
- Local ConPTY for `pwsh`, Windows PowerShell 5.1, `cmd`, `wsl.exe` if present; SSH interactive shell for remote hosts. Render real ANSI/VT escape sequences, Unicode, resize and mouse interaction if possible. Use a proven terminal renderer or licensed component; if WebView2+xterm.js is used, isolate only the terminal renderer rather than converting whole product into Electron.
- Multiple terminal tabs/panes, scrollback limits, keyboard search, safe copy/paste, working directory context, profiles, session exit codes, process-tree cleanup, configurable environment, clear warnings before privileged actions.
- Do not require admin rights for normal terminal use.

### F4 — PostgreSQL & SQL Server
- Npgsql PostgreSQL, Microsoft.Data.SqlClient for SQL Server. Secure network and TLS validation, connection timeouts, SQL Server Windows Integrated Authentication where supported, SQL authentication and SSH tunnel workflows.
- Connections grouped by environment and host. Object explorer: databases, schemas, tables, columns, indexes, keys, views, procedures where applicable; permission-aware views.
- SQL editor with syntax highlighting, completion/schema discovery where feasible, multi-query result tabs, execution duration, cancel query, status, query history without secrets.
- Results as virtualized data grids with paging/streaming, server-side LIMIT/TOP advisories, CSV/JSON export, filters/search; never materialize million-row results in UI memory.
- Explicit read-only mode. Structured editing and SQL write operations require correct transactional semantics, optimistic checks where possible and conspicuous production/environment indicators. Destructive DDL/DML must be deliberately confirmed, never automatically replayed after disconnect.
- Transaction controls, explain/execution plan when supported, migrations/admin utilities as later features, avoid pretending to be a full SSMS clone on first iteration.
- Test against local dev/test services or synthetic fixtures, not company production.

### F5 — Remote Desktop Manager
- Saved RDP endpoints, groups/tags, optional domain-specific credentials, multiple concurrent RDP tabs, connect/disconnect/reconnect, resolution/DPI, window resize, clipboard and device redirection policy controls, fullscreen, keyboard capture and Ctrl+Alt+End behavior.
- Prefer a supported embedded Windows native RDP control. Consider proper HWND/native hosting and thread-affinity. Do not fake embedding by spawning mstsc and manipulating its main window with SetParent.
- Security posture: use Windows' official RDP security/NLA behavior, do not bypass certificate warnings and domain policies; default off for drive/printer/clipboard redirection where appropriate. Document unsupported multi-monitor scenarios.
- Windows-only interactive QA required; CI compilation cannot validate RDP UI focus.

### F6 — Host monitoring
- Linux: agentless SSH reading `/proc`/`sysfs` and ordinary commands (`df`, `free`, `uptime`, `systemctl`, `journalctl`, optional Docker) with feature discovery; handle distro differences and permissions.
- Windows: authorized WinRM/PowerShell Remoting or CIM/WMI, optional event logs, service and process status, CPU/mem/disk/network. Never require domain-admin universally.
- Host overview with state, last successful sample timestamp, latency and supported features; graphs bounded/history configurable, refresh/backoff and pause for hidden tabs/offline hosts. Health checks and alerts only where configured.
- Distinguish host monitoring from RDP session monitoring. Avoid modifying target hosts simply to read metrics.

### F7 — HTTP/API, networking, SSH tunnels and VPN
- HTTP requests (methods, headers, body, auth), response preview, timing/headers/status, collections/environment variables with secret references; DNS resolver, ping/TCP port tests, traceroute if allowed, TLS certificate inspection and expiration checks, checksum/hash tools.
- SSH local/remote/dynamic forwarding with explicit mapping host:port, active connection visibility, conflict detection, life-cycle and shutdown safety.
- VPN: operate supported existing Windows VPN profiles or installed vendor clients only through documented interfaces. No custom bypass of Cisco AnyConnect/Secure Client, MFA, employer policy, credential prompts or password storage restrictions.
- Provide safe context actions 'test connection', 'open port through SSH tunnel', 'copy endpoint', 'open URL' without accidental secret exposure.

### F8 — Productivity and previews
- Native/fast previews for common text, JSON, YAML, XML, CSV, image, PDF (read-only initially), media metadata; large file sampling and log-tail streaming. Prefer bounded data reads. Do not download huge SFTP files just to render a thumbnail by default.
- Inline editing for code/config text with syntax highlighting, search/replace, encoding, newline handling and conflict protection. Never modify a remote file just by previewing it.
- Tags, starred locations, Shelf, named workspaces, activity history and saved searches across compatible provider locations.
- Clipboard history: OFF by default until user opts in, bounded by count/size/time, ability to clear, exclusions for sensitive apps/formats where realistically possible; never promise perfect password detection. Avoid recording credentials and tokens to permanent plaintext history.
- Later extensible tools: Git context, Docker Engine API and Compose-aware view, service actions with explicit confirmations, OCR/PDF transformations, SQL log or diff tools.

## 8. Security and privacy are fundamental, not optional

Threat model must include: malicious remote servers, untrusted filenames/file content, SFTP shell injection, credential theft, accidental prod destructive commands, unsafe clipboard logging, SQL injection through UI-generated queries, insecure TLS defaults, hostile PDF/previews and compromised CI artifacts.

Required controls:
- Host key verification/pinning and explicit first trust with fingerprint; mismatch blocks connection pending review. No `HostKeyReceived += (_,e)=> e.CanTrust=true`-style unconditional acceptance.
- TLS verification on HTTP, MSSQL and PostgreSQL where available. Do not use `TrustServerCertificate=true`, insecure SSL fallbacks or ignore errors except explicit per-session test-only settings with visible warnings and secure defaults.
- Credentials in approved OS secret vault, not SQLite plaintext, not exported profiles, not command history, not logs.
- SQL parameterization for application-generated metadata/admin queries. Separate 'execute user's query' from generated SQL and never accidentally interpolate object names without correct quoting.
- Safe file-delete/overwrite workflows. Keep download/upload temporary data in restricted paths and clean up on cancellation/crash.
- No universal admin privilege; least privilege, permission detection and actionable errors.
- Local diagnostic logs with structured events, redact secrets/paths that include tokens; opt-in export, configurable retention, no automatic cloud telemetry unless specifically approved.
- CI uses synthetic test data only; no hardcoded company hosts, certificates, internal IPs or access tokens.

## 9. Performance architecture and measurement

The explorer must remain responsive under large directories, many tabs, large remote transfers, slow networks and database results. Virtualize file lists and SQL grids, stream transfers and log files, apply limits to concurrency, throttle monitoring, cache previews with LRU size/age controls, and dispose or suspend hidden sessions.

Do not invent impressive benchmark numbers. First record unmodified Files baseline on same Windows hardware for: cold/warm start, working set/CPU at idle, navigation of 10k and 50k items, tab switching, typing into search, thumbnail generation. Define quantitative targets only after baseline. A reasonable aspiration is near-baseline startup/idle behavior when admin features are unused, but actual acceptance needs reproducible measurements and clear hardware context.

Test long-running sessions, rapid open/close, weak network, multi-monitor DPI, offline recovery and memory leaks. Prefer lazy-loaded feature modules to a persistent background process zoo. Avoid CPU-intensive full folder re-indexing during startup.

## 10. Planned milestones after M0

- **M1 Workspace foundation**: independent tool tabs/panels, layouts, connection profiles, settings persistence, navigation integration.
- **M2 SFTP/SSH**: real provider, site manager, local↔remote transfer queue, remote edit/diff, sync and failure recovery.
- **M3 Terminal**: ConPTY and SSH terminal, multi-tab, Unicode and resizing, context-aware cwd.
- **M4 Databases**: PostgreSQL and MSSQL, object tree, SQL editor, results, transactions, read-only mode, SSH forwarding.
- **M5 RDP + monitoring**: true embedded RDP as validated in spike, host monitoring, dashboard and polling controls.
- **M6 Network admin tools**: HTTP/API, TLS/DNS/TCP utilities, active tunnel manager, controlled vendor VPN integration.
- **M7 Explorer enhancements**: clipboard, Quick Look, safe previews/editors, search, smart collections, Shelf and favorites.
- **M8 Hardening and delivery**: enterprise-friendly deployment choices, update strategy, code signing, performance regression suite, licensing notices, help/manual and real-world smoke tests.

Within each milestone do the smallest end-to-end vertical slice first. Preserve functioning earlier modules. Avoid simultaneous big rewrites of Files shell and database/network parts.

## 11. Acceptance scenarios for final product

1. Two-pane Windows Explorer with local and remote folder side by side; drag-and-drop files both directions with progress, overwrite prompts and recoverable interrupted transfer.
2. Open a saved Linux host, browse `/var/log`, open an interactive SSH shell, view CPU/RAM/disk status, edit a test config file and detect an intervening remote modification before save.
3. Open PostgreSQL reachable only via SSH tunnel; browse schemas and rows, run SELECT and an explicit test transaction, cancel a long query and export limited results.
4. Open Microsoft SQL Server with allowed auth method; query and inspect objects, handle TLS, network interruption, permissions and cancellation correctly.
5. Open several RDP sessions inside proper tabs, resize/fullscreen/reconnect, maintain keyboard and mouse focus, verify redirection preferences.
6. Run local PowerShell/WSL/CMD and remote SSH terminals in different tabs without UI stalls or leaked child processes.
7. Test an HTTP endpoint, inspect headers and certificate, DNS and TCP reachability, with sensitive headers excluded from persisted logs.
8. Manage tagged favorite folders and servers, restore workspace after restart, use search and Quick Look, clear clipboard history.
9. Close tabs, disconnect from VPN or network, suspend Windows and resume without corrupting jobs, losing SQL transaction safety or leaking secrets.
10. Running with admin modules closed retains acceptable Explorer responsiveness and memory compared with upstream baseline.

## 12. Build/test strategy and reporting

- Mac: inspect/edit source and run platform-agnostic tests only; do not promise to run WinUI UI here.
- Windows GitHub Actions: compile and run automated non-interactive tests; artifact upload with commit SHA/version. CI cannot replace interactive graphical QA; RDP, shell integration and real drag-drop require Windows tester.
- Authorized Windows x64 test PC: install the valid artifact according to signed MSIX/portable deployment strategy; user provides sanitized logs/screenshots and specific reproductions.
- Use separate test Windows/Linux VMs and synthetic PostgreSQL/MSSQL data. Prefer no access to production by default.
- Build failures: preserve bounded error logs, fix root cause, rerun, report actual state. Never ignore errors (`continue-on-error`) simply to generate a green badge.
- Manual test required for dangerous scenarios: Delete, overwrite, production warning indicators, RDP connection, auth and VPN integration.

At end of every milestone report in this format:

```
MILESTONE: Mx / short name
COMMIT / BRANCH:
IMPLEMENTED (real functionality only):
FILES CHANGED:
TESTS EXECUTED ON MAC:
WINDOWS CI RUN + RESULT:
WINDOWS INTERACTIVE TEST STATUS: VERIFIED / NOT TESTED
ARTIFACT DOWNLOAD LOCATION (only if verified):
PERFORMANCE OBSERVATIONS (measured only):
SECURITY / LICENSING REVIEW:
KNOWN LIMITATIONS / BLOCKERS:
NEXT SMALLEST TASK:
```

## 13. First action right now

**Start M0 now.** Do not spend the first work session designing cosmetic mockups. Inspect or clone the real Files code, read its `AGENTS.md`, map the architecture/licenses, prepare a reproducible Windows CI build and plan honest RDP/workspace/SQL tunnel feasibility tests. Create the required docs and first working increment. If you cannot push to or execute GitHub Actions, provide the working workflow and explicit instructions for the owner to connect a repository and trigger the build. Do not call the milestone complete until a true Windows build result and runnable artifact or signed-install blocker is established.

Make architectural decisions proactively based on direct evidence. Use testable implementations rather than placeholder classes or invented third-party APIs. Prefer high engineering quality and maintainability over superficial feature counts. Document every unresolved assumption honestly.
