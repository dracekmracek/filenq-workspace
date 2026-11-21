# Architecture

Last updated: 2026-11-21 (milestone M0, in progress; the SFTP storage items and the opening of their files, 2.4.2, were added).

This document has two halves. Part 1 describes the **adopted upstream baseline** (Files at `f6f35e7`, tag
`upstream-baseline-f6f35e7`) as it was read in the source. Part 2 is the **FilenQ design**: what is implemented and tested,
what is only a design, and which decisions are still open.

Evidence labels used throughout:

| Label | Meaning |
| :--- | :--- |
| **OBSERVED (code)** | read in the source; the citation is `path:line` |
| **OBSERVED (run)** | produced by a command or test that was actually executed; the commands are recorded in `docs/IMPLEMENTATION_STATUS.md` |
| **DESIGN** | a proposal. Nothing of it is compiled or tested |
| **UNVERIFIED** | claimed by the design or by documentation, not shown by evidence |

Nothing in this repository has been compiled or run **on Windows or on GitHub Actions** yet. Everything labelled OBSERVED (run)
was observed on macOS arm64. WinUI code cannot be built on macOS (OBSERVED (run): the XAML compiler and `cswinrt.exe` are Windows executables and could not be run; `Files.Storage` and two other libraries did compile; `docs/WINDOWS_BUILD_AND_TEST.md`, section 7), so every statement about WinUI behavior is read from source and
is not a runtime observation.

---

## Part 1. The upstream baseline

### 1.1 Projects and processes (OBSERVED, code)

C# file counts are `find <project> -name '*.cs'` excluding `obj` and `bin`. Line numbers into the files that `UPSTREAM.md` lists as edited by FilenQ are those of the tree as it is now, so they include the lines of FilenQ's hooks; the sentences describe what upstream's code does, and a hook is named where it changes that.

| Project | Kind | Role | C# files |
| :--- | :--- | :--- | ---: |
| `src/Files.App` | WinUI 3 app | the file manager; `IsTrimmable` and `IsAotCompatible` (`src/Files.App/Files.App.csproj:43-44`), **published as ReadyToRun composite, not NativeAOT** (`src/Files.App/Files.App.csproj:39-41`) | 899 |
| `src/Files.App.Controls` | WinUI control library | Sidebar, Omnibar, Toolbar, BreadcrumbBar, GridSplitter, StorageBar, BladeView | 102 |
| `src/Files.Storage` | library on OwlCore.Storage | Windows shell storables, folder watchers, file tags registry store; referenced by `Files.App` and `Files.App.Server` | 74 |
| `src/Files.Shared` | library | shared contracts, the `GeneratedRichCommand` attribute | 31 |
| `src/Files.SourceGenerators` | Roslyn generator | generates the command manager (`src/Files.SourceGenerators/Generators/CommandManagerGenerator.cs:7`) | 9 |
| `src/Files.App.Server` | **out-of-process WinRT server** | drives, locations, cloud detection, recycle bin, icons, jump list, pinned folders, update checks, settings store; **NativeAOT** (`src/Files.App.Server/Files.App.Server.csproj:26`), self-contained | 80 |
| `src/Files.App.BackgroundTasks` | in-proc activatable class | the update task | 1 |
| `src/Files.App.Launcher`, `src/Files.App.OpenDialog`, `src/Files.App.SaveDialog` | native C++ | launcher and Open/Save dialog integration | n/a |
| `tests/Files.InteractionTests` | Appium UI tests | drive an installed app | n/a |
| `tests/Files.App.UITests` | control gallery | references only `Files.App.Controls`; **no unit-test project exists** | n/a |

The server is registered in the package manifest as an out-of-process activatable server with eleven classes, single instance
(`src/Files.App/Package.appxmanifest:199-214`). It is the in-tree precedent for long-running work outside the UI process, and it owns
the settings files `user_settings.json` and `filetags.json` under `LocalFolder/settings`
(`src/Files.App.Server/Settings/SettingsStore.cs:11-12`, `:35`).

```
                 MSIX package
 +----------------------------------------------+      WinRT out-of-proc activation
 |  Files.App.exe  (WinUI 3, UI + all logic)    | <------------------------------------+
 |   MainWindow -> MainPage -> tabs / panes     |                                      |
 +----------------------------------------------+      +-----------------------------------+
 |  Files.App.BackgroundTasks (in-proc)         |      |  Files.App.Server.exe (NativeAOT) |
 |  Files.App.Launcher / Open+SaveDialog (C++)  |      |  drives, locations, tags, icons,  |
 +----------------------------------------------+      |  pinned folders, updates, settings|
                                                       +-----------------------------------+
```

### 1.2 UI composition (OBSERVED, code)

* `src/Files.App/Views/MainPage.xaml` stacks a `TabBar` (`:129`), the `NavigationToolbar` (`:137`) and a `SidebarView` (`:148`) whose
  inner content holds the selected tab's frame in a `ContentPresenter` (`:234`), the `InfoPane` with its splitter (`:243`, `:254`; the
  layout has both a row slot, `:181`, and a column slot, `:189`) and an optional `ShelfPane` (`:264`).
* A tab is a `TabBarItem` (`src/Files.App/UserControls/TabBar/TabBarItem.cs:12`): chrome plus its **own `Frame`**, created with
  `CacheSize = 0` and no navigation stack (`src/Files.App/UserControls/TabBar/TabBarItem.cs:80-84`). The content is a `Page` implementing
  `ITabBarItemContent` (`src/Files.App/UserControls/TabBar/ITabBarItemContent.cs:11`), chosen by `TabBarItemParameter.InitialPageType` and
  created with `ContentFrame.Navigate(...)` (`src/Files.App/UserControls/TabBar/TabBarItem.cs:64`). The interface requires `IsCurrentInstance`,
  a `TabBarItemParameter`, a `ContentChanged` event, tab drag-over and drop handlers, and `IDisposable`.
* Tabs live in a static collection, `MainPageViewModel.AppInstances` (`src/Files.App/ViewModels/MainPageViewModel.cs:35`), and are created
  through `NavigationHelpers.AddNewTabByParamAsync` (`src/Files.App/Helpers/Navigation/NavigationHelpers.cs:90`). `TabBarItem.Unload()` detaches
  its handler and calls `Dispose()`, which disposes the content (`src/Files.App/UserControls/TabBar/TabBarItem.cs:89-125`).
* **Only `ShellPanesPage` implements `ITabBarItemContent` at the tab root** (`src/Files.App/Views/ShellPanesPage.xaml.cs:29`). It hosts one or
  two `ModernShellPage` panes (`src/Files.App/Views/Shells/ModernShellPage.xaml.cs:14`). "Home", "Release notes" and "Settings" are routes
  *inside* the shell page, not other tab root types.
* Selecting a tab makes `BaseTabBar` assign `IsCurrentInstance` to **every** tab content through the interface
  (`src/Files.App/UserControls/TabBar/BaseTabBar.cs:61`). The shell page's setter raises a static event
  (`src/Files.App/Views/ShellPanesPage.xaml.cs:251`, declared at `:258`), and `MultiPanesContext` clears its page when the current shell page is no
  longer current (`src/Files.App/Data/Contexts/MultiPanes/MultiPanesContext.cs:43-48`). So context-based file actions see "no active shell"
  while a non-shell tab is selected. This is read from code; no test or run confirmed it, and whether each action copes with a null shell was not audited.

### 1.3 Persistence (OBSERVED, code)

| Data | Where | Note |
| :--- | :--- | :--- |
| open tabs | `GeneralSettingsService.LastSessionTabList` (`src/Files.App/Services/Settings/GeneralSettingsService.cs:50`), written by `AppLifecycleHelper.SaveSessionTabs` (`src/Files.App/Helpers/Application/AppLifecycleHelper.cs:379`) | one JSON string per tab |
| user settings, file-tag definitions | JSON files owned by the server process (`src/Files.App.Server/Settings/SettingsStore.cs:11-12`) | read through `ServerSettingsDatabase` (`src/Files.App/Utils/Serialization/Implementation/ServerSettingsDatabase.cs:9`) |
| per-folder layout preferences | registry `Software\Files Community\<package>\v1\LayoutPreferences` (`src/Files.App/Helpers/Layout/LayoutPreferencesDatabase.cs:15`) | |
| file tags per file | registry under `HKCU\Software\Files Community` (`src/Files.Storage/Windows/Tags/FileTagRegistryStore.cs:17`) | |
| FTP credentials | static in-memory dictionary (`src/Files.App/Utils/Storage/Helpers/FtpManager.cs:10`) | never persisted and never in a vault |
| Git credentials | Windows `PasswordVault` (`src/Files.App/Helpers/CredentialsHelpers.cs:9`) | the only vault use found |

**Tab serialization is narrow.** `TabBarItemParameter.Serialize` accepts a `PaneNavigationArguments`, a string or null and throws for any other
parameter type (`src/Files.App/Data/Parameters/TabBarItemParameter.cs:22-28`). `Deserialize` has an allow-list of three page types and maps every
other name to `ShellPanesPage` (`src/Files.App/Data/Parameters/TabBarItemParameter.cs:46-53`; the arm at `:51` is FilenQ's, for its own tab kinds, 2.4.1). The same payload is used for session restore
(`src/Files.App/ViewModels/MainPageViewModel.cs:270`), for dragging a tab (`src/Files.App/UserControls/TabBar/TabBar.xaml.cs:186`, `:262`), and for
moving a tab into a new window (`src/Files.App/UserControls/TabBar/TabBar.xaml.cs:314`, `src/Files.App/MainWindow.xaml.cs:172`). A new tab kind has to go through all of them.

### 1.4 File access: two storage models (OBSERVED, code)

1. **The folder view runs on `BaseStorageFolder` / `BaseStorageFile`** (WinRT-shaped,
   `src/Files.App/Utils/Storage/StorageBaseItems/BaseStorageFolder.cs:13`). A path is resolved by trying, in this order, **Zip, FTP, Shell, System**
   (`src/Files.App/Utils/Storage/StorageBaseItems/BaseStorageFolder.cs:147`; FilenQ's hook on that line tries `sftp://` before Zip, 2.4.2). Local paths are enumerated with Win32; FTP is routed through the
   storage-folder object instead (`src/Files.App/ViewModels/ShellViewModel.cs:2316-2317`, `:2562`,
   `src/Files.App/Utils/Storage/Enumerators/UniversalStorageEnumerator.cs:13`). The view model branches on `FtpHelpers.IsFtpPath` in several places
   (`src/Files.App/ViewModels/ShellViewModel.cs:259`, `:1734`, `:1800`, `:2085`).
2. **`Files.Storage` on OwlCore.Storage** (`IFolder`, `IFile`). In `Files.App` only three files use it (`src/Files.App/GlobalUsings.cs`,
   `src/Files.App/Services/Storage/ServerTrashWatcher.cs`, `src/Files.App/Services/Storage/StorageDevicesService.cs`); it does **not** drive the folder view and
   contains no FTP.

FTP uses FluentFTP. The URL schemes `ftp://`, `ftps://` and `ftpes://` are recognized (`src/Files.App/Utils/Storage/Helpers/FtpHelpers.cs:27-29`) but
the scheme only selects the default port, 990 for `ftps://` and 21 otherwise (`src/Files.App/Utils/Storage/Helpers/FtpHelpers.cs:57`). There is no SFTP anywhere in upstream's `src/`; FilenQ's own SFTP library is under `filenq/src` (2.3), and the storage items that connect it to the folder view, with FilenQ's hook in the same function that recognizes the FTP schemes (`src/Files.App/Utils/Storage/Helpers/FtpHelpers.cs:30`), are written and not yet compiled for Windows (2.4.2).

What the code does for remote files:

* **Reading and writing a remote file uses non-seekable streams** over `OpenRead` / `OpenWrite`, with the connection disposed when the stream is
  (`src/Files.App/Utils/Storage/StorageItems/FtpStorageFile.cs:101-118`). Anything that needs random access, or an editor that expects a seekable file, cannot use these
  streams directly. A local-copy-then-upload-on-save flow, which the product needs for "open a remote file and edit it", **does not exist in the code read**.
* **The shell-accelerated operations hand FTP over to the built-in file operations**, each with its own guard: copy when the source or the destination is FTP or Zip
  (`src/Files.App/Utils/Storage/Operations/ShellFilesystemOperations.cs:48-53`), create (`:213`), rename (`:662`), delete when a source is FTP (`:358`), and move only when the
  **destination** is FTP or Zip (`:502`). The move guard does not test the source, so a move from an FTP source to a local destination is not diverted by it; what happens then was not
  determined (UNVERIFIED). The conflict check calls an FTP existence check (`src/Files.App/Utils/Storage/Operations/FilesystemHelpers.cs:733`).
* **Progress** is shown by the status center, which is in-memory and cancellable (`src/Files.App/ViewModels/UserControls/StatusCenterViewModel.cs:6`,
  `src/Files.App/Utils/StatusCenter/StatusCenterItem.cs:16`). It is **not** a durable or resumable transfer queue.
* **UNVERIFIED (not determined in this audit):** how an FTP folder refreshes after remote changes; how an FTP file is launched in an external application;
  whether drag-and-drop out of an FTP folder works.

**Security finding (OBSERVED, code and run).** Both FTP client factories end in `return new(host, credentials, port);`
(`src/Files.App/Utils/Storage/StorageItems/FtpStorageFolder.cs:381`, `src/Files.App/Utils/Storage/StorageItems/FtpStorageFile.cs:271`), and no file in `src/Files.App`
configures an encryption mode or certificate handling. A client built that way with the pinned FluentFTP 55.1.0 **sends the password in cleartext and never asks for TLS**,
even for `ftps://` and `ftpes://` URLs and even when the server offers TLS. This was observed against a synthetic local server
(`filenq/tests/FilenQ.UpstreamCharacterization.Tests/FtpTlsCharacterizationTests.cs`) on macOS. It was not observed inside the Files app, and the SChannel behavior on Windows is not yet observed.
Details and consequences: `docs/SECURITY_MODEL.md`.

### 1.5 Commands, details pane, permissions, terminal, hosting (OBSERVED, code)

* **Commands.** An action implements `IAction` (`src/Files.App/Actions/IAction.cs:6`) and carries `[GeneratedRichCommand]`; a source generator emits
  `CommandCodes` and the command manager. The command palette is an omnibar mode that lists commands marked `IsAccessibleGlobally`
  (`src/Files.App/ViewModels/UserControls/NavigationToolbarViewModel.cs:1281-1295`). Hotkeys are resolved in
  `MainPage.OnPreviewKeyDownAsync` (`src/Files.App/Views/MainPage.xaml.cs:272`). A new command means a new action class, resource strings and a rebuild.
* **Details pane.** The info pane has exactly two tabs, `Details` and `Preview` (`src/Files.App/Data/Enums/InfoPaneTabs.cs:9`). The details sections are fixed XAML bound to a
  property list; there is **no registry of sections** to plug into.
* **Permissions.** `StorageSecurityService` wraps the Windows security APIs with `GetOwner`, `SetOwner`, `GetAcl`, `AddAce` and `DeleteAce`
  (`src/Files.App/Services/Storage/StorageSecurityService.cs:16`; methods at `:19`, `:54`, `:96`, `:203`, `:304`). **The UI does not use them to edit:**
  `AccessControlEntry.IsEditable` is `IsSelected && !IsInherited && false` (`src/Files.App/Data/Items/AccessControlEntry.cs:30-31`), and both Security pages' `SaveChangesAsync` only
  return `true` (`src/Files.App/Views/Properties/SecurityPage.xaml.cs:36-37`, `src/Files.App/Views/Properties/SecurityAdvancedPage.xaml.cs:26-27`). There is no POSIX/chmod concept.
* **Terminal.** External only: `OpenTerminalAction` starts Windows Terminal (`src/Files.App/Actions/Open/OpenTerminalAction.cs:12`). No embedded terminal, no ConPTY, no terminal package.
* **Hosting non-XAML content.** WebView2 is used for the HTML preview and the release notes (`src/Files.App/UserControls/FilePreviews/HtmlPreview.xaml.cs`,
  `src/Files.App/Views/ReleaseNotesPage.xaml.cs`). There is **one native-window mechanism**: shell preview handlers run in a child window created with `WS_CHILD`
  and are placed in the XAML tree with a `ContentExternalOutputLink` and a placement visual (`src/Files.App/ViewModels/UserControls/Previews/ShellPreviewViewModel.cs:174-178`, `:236-243`,
  repositioned with `SetWindowPos` at `:95`). A search of `src` for `SwapChainPanel`, `DesktopWindowXamlSource`, `SetParent`, `AxHost`, `MsRdp`, `mstsc` and `ActiveX` finds no match.
* **Dependency injection.** `AppLifecycleHelper.ConfigureHost` (`src/Files.App/Helpers/Application/AppLifecycleHelper.cs:272`) registers almost everything as a singleton (76 `AddSingleton`
  calls, one `AddTransient`) and services are resolved with `Ioc.Default` (531 uses in `Files.App`).

### 1.6 Telemetry, updates and outbound hosts (OBSERVED, code; not a traffic capture)

* **Sentry** is initialized unless the build environment is `Dev` (`src/Files.App/App.xaml.cs:177-179`). The environment is `Dev` unless the literal `cd_app_env_placeholder` has been replaced by
  a valid environment name (`src/Files.App/Helpers/Application/AppLifecycleHelper.cs:74-77`). Only `.github/scripts/Configure-AppxManifest.ps1:164` replaces it, and only the four upstream
  `cd-*` workflows call that script. FilenQ's `windows-build.yml` does not, so a FilenQ test artifact runs as `Dev` and does not initialize Sentry. Any build that sets another environment would.
* **Update checks** in the server run only for the four CD environments (`src/Files.App.Server/Catalogs/UpdateCatalog.cs:58-61`) and name `files.community` / `cdn.files.community` hosts
  (`src/Files.App.Server/Catalogs/UpdateCatalog.cs:89`, `:98-99`).
* Host names appearing in C# string literals of `src/Files.App`, `src/Files.App.Server`, `src/Files.Storage` and `src/Files.Shared` are mostly help and documentation links:
  `github.com` (52 occurrences), `go.microsoft.com` (11), `learn.microsoft.com` (8), `files.community` (7), `cdn.files.community` (4). **This is a count of text, not an analysis of what the app sends at runtime.**
  No traffic was captured.

---

## Part 2. FilenQ design

### 2.1 Decisions

| # | Decision | State | Basis |
| :-: | :--- | :--- | :--- |
| D1 | Stay on upstream C# / .NET / WinUI 3 and merge deliberately; no rewrite | **provisional** | `docs/DECISIONS/ADR-001-framework.md`. Contingent on a real Windows build and on the tab and RDP spikes |
| D2 | FilenQ code lives under `filenq/` with its own build configuration, targets plain `net10.0`, and uses no WinUI type. **The one exception to "no Windows API"** is `FilenQ.Secrets.Windows`, whose native layer calls the Win32 credential functions | **decided, implemented** | no WinUI namespace in `filenq/src`; the only P/Invoke is in `filenq/src/FilenQ.Secrets.Windows/Credentials/NativeMethods.cs`; target framework `net10.0` (`filenq/Directory.Build.props:14`) everywhere, so that the code compiles and its logic is tested off Windows. Built and tested on **macOS only**; the Linux and Windows jobs exist in `.github/workflows/filenq-ci.yml` and have never run |
| D3 | Remote file providers implement `BaseStorageFolder` / `BaseStorageFile`, the seam the folder view really uses; FTP is the template | **DESIGN, UNVERIFIED** | 1.4. Needs a Windows compile; the OwlCore `IFolder` model does not drive the view |
| D4 | Credentials go to an OS secret store, never to settings, SQLite, logs or an in-memory static dictionary | **requirement; Windows Credential Manager chosen provisionally** | `docs/DECISIONS/ADR-002-windows-secret-storage.md`. The contract is `ISecretStore` and `SecretRef` in `FilenQ.Profiles`; implementations: in memory (tests) and `WindowsSecretStore` in `FilenQ.Secrets.Windows` (2.3). **The Windows store never ran on Windows** |
| D5 | Sessions (SSH, SQL, terminals) run in the UI process, async and cancellable; an out-of-process helper is added only if the RDP or thread-affinity spike demands it | **DESIGN** | the server project shows the packaging route and its constraints (NativeAOT, WinRT component) |
| D6 | No telemetry in any FilenQ build | **requirement** | Sentry must be removed or hard-disabled before any non-`Dev` identity ships |

### 2.2 Layering

```
Files.App (upstream-owned, changed as little as possible)              WinUI, Windows only
  +-- FilenQ adapters  (pages, controls, command wiring, storage items)  IN PROGRESS: the Hosts tab, and the
                                                                        SFTP storage items with the opening of
                                                                        their files (src/Files.App/Workspace);
                                                                        written, never built on Windows, never run
        +-- FilenQ libraries  (net10.0, no UI type; only the secret store calls a Windows API)
              FilenQ.Connections        SSH connector, tunnel, host keys    implemented, tested on macOS
                                        and key generation (OpenSSH files)
              FilenQ.Sftp               SFTP sessions on that connector     implemented, tested on macOS
              FilenQ.Remote             profile or address -> connected     implemented, tested on macOS
                                        SFTP session: host-key questions,
                                        secrets, session registry, listing
              FilenQ.Sql.PostgreSql     verified-TLS PostgreSQL session      implemented, tested on macOS
              FilenQ.Profiles           host profiles, secret references,   implemented, tested on macOS
                                        versioned store
              FilenQ.Secrets.Windows    Windows Credential Manager store    implemented; logic tested on macOS,
                                        (the one library with a Windows     never run on Windows
                                        API call, behind SupportedOSPlatform)
              (future) FTP, terminal, monitoring; the RDP host
                       (Windows only by nature)
```

A library never references WinUI, never reaches for `Application.Current`, and never writes to a UI collection. Adapters translate between library objects and view models;
that is also where bounded results reach the UI thread.

### 2.3 What the six implemented libraries guarantee (OBSERVED, run)

Shown by tests that ran on macOS: `FilenQ.Connections`, `FilenQ.Sftp` and `FilenQ.Remote` against a real OpenSSH `sshd`, `FilenQ.Sql.PostgreSql` against a real PostgreSQL 17 started per test, `FilenQ.Profiles` against the local file system, `FilenQ.Secrets.Windows` against a fake of the Windows credential API. Counts and commands are in `docs/IMPLEMENTATION_STATUS.md`.
None of it ran on Windows or on a CI runner.

* **`FilenQ.Connections`.** `SshTunnel` (`filenq/src/FilenQ.Connections/Ssh/SshTunnel.cs:49`) is a local forward with an explicit state machine (`SshTunnelState`). It listens on **loopback by default**; any
  other address needs `AllowNonLoopbackLocalAddress` (`filenq/src/FilenQ.Connections/Ssh/SshTunnelOptions.cs:19-25`, `:39`). Host-key identity is the exact wire blob. `HostKeyPolicy`
  (`filenq/src/FilenQ.Connections/HostKeys/HostKeyPolicy.cs:35`) yields `Trusted`, `UnknownHost`, `KeyChanged` or `PinMismatch`. An unknown host is refused before authentication
  and works after the user trusts the shown key; a pin overrides the store; a changed key cannot be approved through and needs an explicit forget; there is no "accept all" path.
  Failures are typed (`SshTunnelFailureReason`). Cancellation, disposal and server loss are covered by tests (`SshTunnelBehaviorTests`).
  The connection itself is a shared part, `SshConnector` (`filenq/src/FilenQ.Connections/Ssh/SshConnector.cs`), which the tunnel and `FilenQ.Sftp` both use. It offers **modern algorithms only** unless the options opt in to named legacy ones
  (`SshLegacyAlgorithms`: `DiffieHellmanSha1`, `RsaSha1HostKey`, `CbcCiphers`, `TripleDesCbc`, `HmacSha1`; SSH.NET offers all of them by default and `SshAlgorithmPolicy` removes what is not opted in), verifies the host key before any credential is sent,
  says why a connection failed (`SshConnectionFailureReason`; `NoCommonAlgorithm` names the usual cause, a server that needs a legacy opt-in), authenticates with a private key file or with a password that comes from a provider function, and reports the
  algorithms it negotiated and which legacy flags are in use (`SshNegotiatedAlgorithms`). A real OpenSSH `sshd` restricted to one old algorithm at a time is refused by default and reached with exactly the matching opt-in (`SshLegacyServerTests`).
  A private key's passphrase is asked for through a requester (at most three asks; the passphrase never reaches an error text or a log). `FileHostKeyStore` (`filenq/src/FilenQ.Connections/HostKeys/FileHostKeyStore.cs`) keeps the trusted host keys in one file: a change is read, applied and written under a lock file, so two processes cannot lose each other's change; it is written to a temporary file, flushed and moved over the old one, the list before the last change is kept as `.bak`, and **a file that cannot be read or understood is never replaced and nothing is trusted from it** (the connection fails). On Unix the file and its folder are for the user only; on Windows the store sets no access list (`docs/KNOWN_LIMITATIONS.md`, H2). `SshHostKeyProbe` learns the host key of a server without sending a credential.
  Not covered: keyboard-interactive and agent authentication. A profile's legacy flags are mapped to a connection by `FilenQ.Remote`.
  **Key generation** (`FilenQ.Connections.Keys`, S4a). `SshKeyGenerator` makes Ed25519 (through BouncyCastle: .NET has no Ed25519), ECDSA (P-256, P-384, P-521) and RSA (3072 and 4096 bits) key pairs from the random numbers of the operating system, on a pool thread when asked (`GenerateAsync`; the work cannot be stopped once begun). `GeneratedSshKey` gives the key as OpenSSH and `ssh-keygen` show it: the public line (`type blob comment`), the SHA-256 fingerprint, and the private key as an `openssh-key-v1` file (`OpenSshPrivateKeyWriter`, with `SshWireWriter` for the encodings of RFC 4251),
  unencrypted or with a passphrase of at least five characters: `bcrypt_pbkdf` (`BcryptPbkdf` on `BlowfishState`, OpenSSH's default of 16 rounds) derives the key and the counter, and `AesCounterMode` encrypts with `aes256-ctr`, the mode that OpenSSH uses for keys and for which .NET has no class; both blocks are written here and checked against vectors and against `ssh-keygen`. `SshKeyFiles` saves `name` and `name.pub`: a file is only ever created, never opened over; an existing file, a link (also one that leads nowhere) or a folder of that name stops the save before anything is written; the private file is for its owner alone from its first byte (`0600`; on Windows a protected access list with the owner alone); a file that a failed or canceled call made is removed again; and `CheckFileName` tells a typed name what is wrong with it while it is typed (empty, not a plain name, a character that Windows rejects, a device name such as `NUL`, also before a dot, a name that ends in `.pub`, too long). Nothing here logs (there is no logger), and the buffers that the code owns are cleared when they are no longer needed, best effort (`docs/KNOWN_LIMITATIONS.md`, J3).
  **Shown (macOS):** the saved files are read by the real `ssh-keygen` (the same public key, size and fingerprint; a wrong or missing passphrase is refused; a signature made with the key verifies against the public line) and by SSH.NET, and a real `sshd` that was told the public line accepts a login with the saved private file, for every kind with and without a passphrase. **Not shown:** anything on Windows (the access list), any server but OpenSSH, `.ppk` and agent use, and the user interface, which does not exist yet (`docs/KNOWN_LIMITATIONS.md`, J1 to J4).
  **Capacity is a limit, not a guarantee.** SSH.NET's forward is the only forwarding API it offers; it listens with a backlog of five and holds one thread-pool thread per open connection. On the development Mac, bursts of up to eight
  simultaneous connections were served in a few milliseconds; connections beyond the pool's minimum thread count waited about half a second each, and bursts of 40 and 80 lost connections in some rounds. A full test run failed once because of it. The numbers are in
  `docs/KNOWN_LIMITATIONS.md`, D5, the options in `docs/TECH_STACK.md`, section 4. Not measured on Windows or Linux.
* **`FilenQ.Sql.PostgreSql`.** `PostgreSqlSession` (`filenq/src/FilenQ.Sql.PostgreSql/PostgreSqlSession.cs:21`) verifies the certificate chain **and** the name on every connection; there is no option to weaken
  this (test `No_public_option_can_weaken_certificate_or_name_verification`). The password provider is not asked when verification fails (tests in `PostgreSqlTlsTests`). Every result is bounded
  (`QueryLimits`, `filenq/src/FilenQ.Sql.PostgreSql/QueryLimits.cs:9`). Cancelling a query, closing the tunnel, or disposing the session stops the statement on the server.
  `PostgreSqlTlsTrust` (`filenq/src/FilenQ.Sql.PostgreSql/PostgreSqlTlsTrust.cs:16`) offers `CustomRoots`, tested, and `SystemStore`, which has **no positive-path test** and,
  because it defers to Npgsql, lets `PGSSLROOTCERT` or `~/.postgresql/root.crt` replace the operating-system roots (documented in that file). The read-only default is a convenience, not a security boundary (test `The_read_only_guard_is_not_a_security_boundary`).
* **`FilenQ.Sftp`.** `SftpSession` (`filenq/src/FilenQ.Sftp/SftpSession.cs`) is an SFTP client on SSH.NET's `SftpClient` over the shared connector: it connects (the host key is checked before any credential is sent; legacy algorithms only by opt-in), browses
  (`ListAsync` streams entries as the server delivers them and describes a link as a link; `StatAsync` follows links), creates folders, deletes (a link is removed itself, never what it points to; a folder only with `recursive`, iteratively), renames and moves (never over an
  existing target unless asked), sets permission bits including setuid, setgid and sticky (`UnixPermissions` converts between the bits, octal and the `rwx` text of a permission editor) and modification times, and transfers files. A download goes to a part file that takes the
  final name when it is complete, and the next call resumes a canceled or failed one. An upload goes to a temporary file and is renamed over the target (atomically with OpenSSH's `posix-rename`; without the extension the old file is removed first, and the log says so), carries the
  permission bits of the file it replaces, and refuses to replace a file that somebody else changed since the caller read it (`ExpectedRemoteVersion`, the basis of remote edit), checked before the first byte and again before the swap.
  `RemoteEditSession` is one file's edit. It downloads the file into a working folder of its own (twelve hexadecimal digits, directly in the work folder; private to the user where the system has modes), tells whether the working copy differs from what was downloaded (size and time first, then a SHA-256) and saves it only when the file on the server still is the downloaded version, otherwise it is in conflict and the caller decides.
  The folder remembers the edit in two files of its own, so that a crash does not lose it: a **lock** (`.filenq-edit.lock`, opened exclusively for as long as an edit has the folder; the system lets go of it when the process ends, however it ends) and a **journal** (`.filenq-edit.json`: strict JSON of at most 64 KiB with the remote path, the version of the server's file, the SHA-256, size and time of the working copy at the last download or save, a note that names the login and when the edit was opened;
  anything that is not exactly what the session writes is not trusted). The journal is replaced atomically (a temporary file, then a replace) **before** a copy is handed to a program and after every save and every taking of the server's version. A failed write at the start fails the open, because an edit that could not be found again must not begin; after a save the change is made already and a journal that is one step behind costs no data,
  so the failure is noted and the write is tried again with the next change and when the session ends. `RemoteEditRecovery` finds the folders of earlier runs and says what each one holds: `Unsent` (changes that are not on the server), `Unchanged`, `CopyMissing`, `Unfinished` (a lock and no journal: the download was cut short), `Unreadable` (nothing is trusted that a session did not write: a damaged journal, a link, files of another origin, a copy that cannot be read) or `InUse` (somebody holds the lock);
  it removes a folder only when it has nothing to lose or a person decided. `RemoteEditSession.AttachAsync` takes a folder up again as a session that has no connection yet (`UseSessionAsync` gives it one), after looking at it again and only when the journal still names the same file and login. Limits of the recovery: `docs/KNOWN_LIMITATIONS.md`, I10.
  A remote path is validated (`SftpPath`: at most 4,096 bytes per path and 255 per name, no NUL, no `.` or `..` as the thing to delete or rename), and **a name that a server sends and that could lead out of the folder (empty, `.` or `..`, containing `/` or NUL, or longer than 255 bytes)
  is dropped before any path is built**; only the number of dropped names is logged. No call waits for a server that does not answer for longer than `SftpOptions.OperationTimeout`; a canceled call returns at once (a transfer: as soon as it has stopped); closing the session waits
  at most ten seconds for the network; a transfer that SSH.NET cannot be pulled out of is given up together with its connection (the session turns `Faulted` with `OperationTimedOut`; limits: `docs/KNOWN_LIMITATIONS.md`, G2); a lost connection is reported once (`Faulted`) and every later call
  fails as `ConnectionLost`. Failures are `SftpOperationException` with an `SftpFailureReason`; problems of the local file system stay `IOException`. Logs carry counts, states and reasons, never a path or a file name (test
  `No_log_message_at_any_level_contains_a_path_or_a_file_name_and_none_above_debug_could`).
  `ChangePermissionsAsync` (`filenq/src/FilenQ.Sftp/SftpSession.Permissions.cs`, S4b) changes the mode bits of one item or of a tree. What to change is a `PermissionChange` (`filenq/src/FilenQ.Sftp/PermissionChange.cs`): bits to set and bits to clear, which never overlap; an exact mode; the difference between two modes (only what a person edited); and execute bits that go only to folders and to items that have an execute bit already (the `X` of `chmod`), so that a tree is not made executable. `PermissionChangeOptions` say whether to recurse and which kinds to change (`PermissionTargets`: files, folders, both). The walk is iterative (a stack, not recursion), lists a folder through the handle that does not follow links, changes files while it lists and a folder after its content, except a folder that cannot be read: that one is changed first, once, and only when it is a target, so that it can be read at all.
  Links and other special files in a tree are left out and counted, never followed or changed; a link that is the item itself is resolved once by the server and the walk goes on in the real folder. A failure of one item (permission denied, a vanished item, a refusal) is counted and recorded with its path in the usual form, and the walk goes on; a lost connection, a timeout or a cancel ends the call instead. All failures are counted and the first thousand are kept. Progress is reported at most every 100 ms (the first and the last report always), a cancel is noticed at the next item, also when nothing has to be sent, and while a request waits for a server that does not answer, and the log says only the four counts. A change is by path and follows a link, so an entry that is replaced by a link while the walk runs makes the change land elsewhere (`docs/KNOWN_LIMITATIONS.md`, J6).
  Tests: 769 results from 487 test methods (`filenq/tests/FilenQ.Sftp.Tests`, 25 test classes), all passed at the last run on macOS. Against a real `sshd`: browsing and listing, links, permissions (also the change of a whole tree: links and pipes, folders that cannot be read, a folder that vanishes during the walk, a server that stops answering, a cancel, the counting of failures), create, delete and rename, downloads with resume, atomic and version-checked uploads, folder downloads and uploads, remote edit sessions with their journal and lock and the recovery of the folders that a crash left (a second process that holds a folder, a folder that cannot be listed, a damaged journal), a server that stops answering (its processes stopped with SIGSTOP), a slow link through a local relay, and a count of the files that the server's processes hold open after a canceled upload (`lsof`). Without a server: path validation, the local file name mapping, part file names, the transfer guard, hostile listings through a test seam, and that no log message contains a path or a file name. Mutation checks and their ledger: `docs/TEST_MATRIX.md`, section 2.
  **Not shown:** anything on Windows, on a server other than OpenSSH 10.5 on a Mac, over a real network, and everything listed in `docs/KNOWN_LIMITATIONS.md`, section G (among them: a stuck transfer costs its connection; a session is one connection, so a big transfer needs a session of its own; SSH.NET leaves a remote file open when the server
  refuses a write; a target name near the file system's limit fails because of the part file's name; nothing was designed or run for Windows' file names).
* **`FilenQ.Remote`.** The layer between a host profile (or a typed `sftp://` address) and a connected `SftpSession`. It holds no UI type and asks a person only through the interface `IRemoteInteraction` (confirm a host key, give a user name, a password, a key passphrase).
  `RemoteConnector` (`filenq/src/FilenQ.Remote/RemoteConnector.cs`) turns the SSH endpoint of a profile, or the address, into the options of a connection; a legacy algorithm is on only when the endpoint opts in (test `A_server_that_needs_an_old_cipher_is_reached_only_when_the_endpoint_says_so`).
  A host whose key is **known** is connected to directly and verified against the store. A host that is **unknown** is probed first (`SshHostKeyProbe` goes as far as the key exchange and sends no credential), and the person is asked about the key **before** a user name or password is asked or sent; a "no" is a
  `RemoteConnectionException` (`HostKeyDeclined`), stores nothing and sends nothing, a "yes" stores the key. A **changed** key is refused without a question; only `ForgetHostKeyAsync` followed by a new decision replaces it. A pinned fingerprint decides without a question and stores nothing, and a pin that does not match
  is refused even when the key is trusted. Secrets are read from `ISecretStore` when they are needed and once: a stored password is tried first without a question; a refused password is forgotten and asked for again, three passwords at most with the stored one counted; a typed password that the server accepted is kept for the life
  of the login (`RemoteCredentialCache`). A key's passphrase is asked for by the name of the key file only. A declined user name, password or passphrase is an `OperationCanceledException`, not an error. No secret reaches an error text or a log (`ServerAssert.NoSecretIsIn`). `RemoteFileSystemErrors.Translate` says a failure in the words of a local
  drive (not found, access refused, "already exists" as `ERROR_ALREADY_EXISTS`, timeout), which is what upstream's storage layer reads.
  `RemoteSessions` (`filenq/src/FilenQ.Remote/RemoteSessions.cs`) is the registry of logins: per login one **shared** session for browsing and up to three **transfer** sessions (limit 16), handed out as leases (`LeaseBrowsingAsync`, `LeaseTransferAsync`); simultaneous requests for one login share one connection attempt, so the person is asked once;
  a lost session is reported once (`SessionLost`) and replaced on the next lease; `DisconnectAsync` closes the sessions of a login, stops its connection attempt and forgets what was typed for it; `DisposeAsync` closes everything and waits at most fifteen seconds for what is still closing.
  `RemoteTargets` finds the saved profile that an address describes (host in canonical form, port and user name exactly; an address without a user name that several different users could mean matches none, so that the person is asked). `SftpUrl` reads an address in a strict form (percent-encoded, like a web address) and in the form
  a file manager uses (literal path, the root when there is none). `RemoteNaming` picks a free name for a new item (`a (1).txt`), `RemoteFolderListing` serves a folder page by page from one server listing and lets go of its session when nobody reads it, and `RemoteFailureMemory` lets a first failure answer a burst of calls for a short time
  (`docs/KNOWN_LIMITATIONS.md`, H6 to H8).
  What a file manager does with files, as library code that tests can reach: `RemoteCopy` downloads and uploads with the collision rules of a file manager (fail, replace, a generated name, open what is there), reports a copy between servers as one transfer of twice the size, and stages a stream or a server's file in a private work folder where a file is needed;
  `RemoteMove` moves and renames on a server with the same rules, and treats a rename that only changes the case of a name with care (through a temporary name, never over another item); `WorkArea` is the private local folder in which such a copy waits, removed as soon as its owner is done, with a sweep for what a crash left.
  `RemoteEditHost` keeps the files of servers that programs of this computer edit: a file is downloaded into a working copy (never more than 64 MiB), is open once however often it is asked for, is looked at every second, and its changes are sent back once the copy has rested for two seconds, never over what somebody else changed in the meantime
  (that is a conflict, and waits for a decision: replace the server's file, take the server's version, or keep the changes as a copy beside it, `RemoteEdit.SaveCopyBesideAsync`); a failed save is told once and tried again with growing delays (5 seconds, doubling, up to 2 minutes); a save that the server refuses because the user may not create a file next to the original leaves `RemoteEdit.CanWriteInPlace` true, and `AllowWriteInPlaceAsync`, which a caller calls only after a person agreed, switches that one edit to writing into the file and saves (a file that cannot be written either throws and the edit goes back to replacing it); `FlushAsync` sends everything before the application ends; a working copy with changes is never removed. After a crash the next start finds what the run left (`FindLeftoversAsync`), takes a folder up again as an edit of the login that its note names (`RecoverAsync`; `Describes` refuses a login whose host, port or user differs from the note, so that changes are never sent to a server that is guessed, and a file that is open already or a folder that is in use is refused as `AlreadyOpen` or `FolderInUse`) and removes a folder only on a person's decision (`DiscardLeftoverAsync`).
  `RemoteOpenPolicy` tells a document from a script (opened in an editor, never run) and from a program (refused), and `RemoteFailureDescription` words a failure for a person, for folders and for files.
  `PermissionEditor` (`filenq/src/FilenQ.Remote/PermissionEditor.cs`, S4b) is the state of the permission editor without the window: the permissions of one item as a person edits them (a box for each of read, write and execute of the owner, the group and the others, three special bits, an octal field that accepts typed text only while it is a mode), what applying the edit asks of the server (`PermissionRequest`: an edit of one item sets exactly what the editor shows; an edit of a folder that is recursive changes only what was edited, or sets the same everywhere, with the execute bits only where they are useful), and three warnings (everybody can change the item; the owner would be locked out; a program that runs with the rights of its owner or group). A window only shows this (2.4.3).
  `SshLoginEditor` is what a form that edits the SSH logins of a host needs and is not the form: it turns what a person typed (`SshLoginInput`) into a login that passes the rules of the profile store, with a message for each entry that is wrong (and a check that the user name and the folder can be carried by an `sftp://` address, because that is how a login is opened), and it saves a login in the order **secrets first, profile second**: the typed password or passphrase goes to the secret store under a reference of the login, the host is updated, and whatever fails afterwards (a conflict, a validation problem, the file, a cancellation) puts the secrets back as they were (the old value is read first; the putting back runs in reverse order and is not canceled by the caller's token; a failure of it is logged by its type). The profile store deletes the secrets that a changed or removed login no longer refers to. `SshLogins` lists the logins of a host and says what keeps one from being opened (an agent, keyboard-interactive authentication, a jump host: no code for them yet). `RemoteStart` finds the folder in which the files of a login are shown first: the login's start folder when the server has it as a folder, otherwise the folder the server starts in (`RemoteConnector` uses it for the connection's own start folder, so there is one rule).
  Tests: 922 results from 510 test methods (`filenq/tests/FilenQ.Remote.Tests`, 23 test classes): all of them passed on macOS with a case-sensitive volume for the temporary files; on the default volume of a Mac one case, a rename that changes only the case of a name, is not executed (`docs/TEST_MATRIX.md`, section 2). Against a real `sshd`: key login, the host key questions (unknown, changed, declined, pinned), stored and typed secrets, the three password attempts (the test server refuses every password), shared sessions (leases, the limit on transfer sessions, loss and replacement of a session) and listing by pages. Without a server: the `sftp://` address forms, resolving a saved host, failure memory, error translation, free names and the credential rules. Against a real `sshd` and a manual clock: the edit host (opening, saving after the delay, backing off, conflicts, flushing, the timer, taking up what an earlier run left, and, in nine tests, writing into the file after the person agreed: a folder that takes no new file, a file that refuses as well, what is allowed for one file and not for another), and the copy and move rules (also on a case-sensitive volume, and the progress of the two legs of a copy between servers). Against the in-memory secret store, a store that fails on demand and a real profile file: the login editor (93 results: what becomes of the entries, which secret is written, kept, replaced or deleted, and what a failed save leaves). Against a real `sshd`: the start folder (8 results, including a server that stops answering while the folder is looked at). Against a real `sshd`, the in-memory secret store and a real profile file: a login that the editor saved connects as it was saved (2 results: the passphrase of its key is read from the secret store and nobody is asked, the address of the login leads back to it and its files start in the folder that was chosen, and the passphrase is not in the profile file; a login saved to be asked for the passphrase asks once and keeps nothing). Without a server: the permission editor (114 results: the boxes, the octal and symbolic forms, the special bits, the choices for a folder, the warnings and the request that results). Mutation checks and their ledger: `docs/TEST_MATRIX.md`, section 2.
  **Not shown:** anything on Windows or on a server other than OpenSSH 10.5 on a Mac; **a successful password login** (the unprivileged test server cannot check a password); the Windows secret store behind the interface; everything in `docs/KNOWN_LIMITATIONS.md`, section H.
* **`FilenQ.Profiles`.** A `HostProfile` (`filenq/src/FilenQ.Profiles/HostProfile.cs:26`) holds the name, address, environment (development, test, production), labels, notes, default folder, a layout key and typed endpoints:
  SSH, RDP, PostgreSQL and SQL Server (`filenq/src/FilenQ.Profiles/Endpoints/ProfileEndpoint.cs:21`, written with a `kind` discriminator). **A profile cannot hold a secret.** Every password or passphrase field is a `SecretRef`
  (`filenq/src/FilenQ.Profiles/Secrets/SecretRef.cs:27`: profile, endpoint and purpose, written as a text key of the fixed prefix "filenq", the two identities and the purpose, separated by slashes), the value lives behind `ISecretStore`
  (`filenq/src/FilenQ.Profiles/Secrets/ISecretStore.cs:24`), and the validator refuses a reference that names another endpoint, so that one endpoint cannot be made to read another's secret. The only store implemented is in memory, for tests.
  The legacy SSH algorithms are a per-endpoint set of flags (`LegacySshAlgorithms`, default none): the data model of the owner's requirement that legacy servers stay reachable by explicit, visible opt-in. `RemoteConnector` of `FilenQ.Remote` maps the flags to the options of a connection; the application calls it through the remote session service (2.4.2, UNCOMPILED on Windows), and nothing in the application lets a person set or see the flags.
  `ProfileValidator` (`filenq/src/FilenQ.Profiles/Validation/ProfileValidator.cs:14`) returns every problem of a profile or of the whole set (unique identities and names, jump host and tunnel references that must exist and be SSH, no cycles, at most five jump hosts), and
  `ProfileLimits` bounds every list and text. `HostAddress` (`filenq/src/FilenQ.Profiles/Validation/HostAddress.cs:23`) writes an address in one canonical form and is stricter than the platform's parser on purpose: `1.2.3` and `010.1.1.1` are refused because
  a person and a resolver would read them as different hosts.
  `ProfileStore` (`filenq/src/FilenQ.Profiles/Storage/ProfileStore.cs:31`) keeps the profiles in one JSON file. A change is validated as a whole, written to a temporary file, flushed and moved over the real file, with the previous file kept as a backup (`WriteDocumentAsync`, `:317`);
  an update made from an older copy of a profile is a conflict, not a merge; a second window is kept out by an exclusive lock on a sidecar file (`AcquireFileLockAsync`, `:449`) and a change is applied to what is on disk after the lock is taken. A file that cannot be read or that a newer version wrote is **never overwritten**:
  the store reports it, refuses changes, and offers only to move it aside under a new name (`StartFreshAsync`) or to restore the backup. A migration runs in memory and the file is replaced by the next write, which first keeps the old file once. Logs carry counts and states, never a name, address, label, note or path.
  The project sets `IsAotCompatible`, so the analyzers check it for trim and AOT problems (the build has none); it is not part of the NativeAOT probe, so no native binary has run it.
  `HostListQuery` (`filenq/src/FilenQ.Profiles/HostListQuery.cs`) is the part of a host list that needs no user interface: which profiles to show for what the user typed (terms separated by spaces, each found in the name, the address or a label, ignoring case), in name order and
  cut to a given number of rows with the real counts kept, and the line that tells a host's connections and labels. It exists so that this logic is tested on every platform, and the Hosts tab (2.4.1) uses it.
  Tests: 250 results from 140 test methods (13 of them are the contract tests that every secret store runs, `filenq/tests/FilenQ.TestSupport/Secrets/SecretStoreContractTests.cs`; 28 results from 16 methods are `HostListQueryTests`), including a reader that polls while another store keeps writing (it fails when the write is not atomic), concurrent adds through four stores, and mutation checks of six defects in the store and of thirteen in `HostListQuery` (`docs/TEST_MATRIX.md`, section 2).
  **Not shown:** anything on Windows, where rename-over, sharing modes and the exclusive lock behave differently from Unix (the tests are in the Windows job of `.github/workflows/filenq-ci.yml`, which has never run); a crash or power loss in the middle of a write (the sequence is argued, not tested); a profile file on a network share or a synchronized folder;
  encryption of the file (it is plain JSON, protected only by the permissions of the user's data folder, and it describes the infrastructure, `docs/SECURITY_MODEL.md`, section 1).
* **`FilenQ.Secrets.Windows`.** `WindowsSecretStore` (`filenq/src/FilenQ.Secrets.Windows/WindowsSecretStore.cs:29`) implements `ISecretStore` over the Windows Credential Manager (`docs/DECISIONS/ADR-002-windows-secret-storage.md`, provisional): one generic
  credential per `SecretRef`, named by its key, holding the secret as UTF-16 (little endian) and persisted for this computer only. The Windows calls run on the thread pool, so no caller waits for them; buffers are cleared after use; failures are
  `SecretStoreException` with the Windows error code, and nothing about a secret, key or reference reaches a message or a log. The native layer (`filenq/src/FilenQ.Secrets.Windows/Credentials/NativeMethods.cs`, four source-generated imports and the
  `CREDENTIALW` structure) sits behind a seam, so the store's logic is tested everywhere with a fake. Shown on macOS: 36 test results pass, among them the same 13 contract tests as the in-memory store, the layout of the structure against the layout derived from
  Microsoft's field list (size 80 and every offset on a 64-bit process), the mapping of Windows errors, the clearing of buffers, that no caller waits for the API, and that no secret, key or reference is logged; eleven deliberately introduced defects were caught
  (`docs/TEST_MATRIX.md`, section 2). **Not shown, and this is the point:** every call into the real Windows API. The 17 tests that use the real Credential Manager report themselves inconclusive off Windows and have never run (`docs/KNOWN_LIMITATIONS.md`, D7).
* **NativeAOT.** `filenq/spikes/FilenQ.NativeAot.Probe` publishes both libraries as a native binary that runs the tunnel and the verified-TLS chain against real servers, with zero trim or AOT warnings
  for the reached code (observed on macOS arm64 only). Because upstream's main app is ReadyToRun, the point is not "Files requires it" but "FilenQ must not lower the AOT-compatibility bar and may run
  in a NativeAOT helper".

### 2.4 Extension points and hazards (OBSERVED facts, DESIGN consequences)

| What FilenQ needs | Existing hook | Hazard found in the code |
| :--- | :--- | :--- |
| a new **tab content kind** (workspace, terminal, RDP, SQL) | a `Page` implementing `ITabBarItemContent` and a new `InitialPageType` | **Handled for FilenQ's own kinds, written 2026-11-13, UNCOMPILED on Windows and UNTESTED (2.4.1):** the allow-list of 1.3 has one FilenQ arm; `NavigationHelpers.AddNewTabByParamAsync` creates such a tab without looking for a path; the sidebar's `PaneHolder` is cleared when the selected content is not a shell (`src/Files.App/Views/MainPage.xaml.cs:211-215`; upstream assigned it only for shells and never cleared it, so the sidebar kept following the shell of the tab that was left, and read the status bar view model through it at `:220`); the sidebar's Settings entry, item invocation and Properties flyout no longer assume a pane; the pane drop overlay ignores such tabs. **Still true while such a tab is selected:** the navigation toolbar and the preview pane stay visible and do nothing useful; sidebar actions that need a pane either open a new tab or do nothing; `as ShellPanesPage` casts are null-safe but silently skip their behavior (`src/Files.App/App.xaml.cs:275`, `src/Files.App/Helpers/Layout/LayoutHelpers.cs:16`, `:25`) and **were not audited one by one**. **Not a hazard as read:** `MultiPanesContext` clears when the shell is deselected (1.2) |
| an **embedded native window** (RDP) in a tab | the HWND + `ContentExternalOutputLink` technique (1.5) | a non-selected tab's `Frame` is detached from the tree (`src/Files.App/Views/MainPage.xaml:234`; the frame is created with `CacheSize = 0`), so the native window must be hidden, resized and restored together with the XAML tree and survive that cycle. **Untested** |
| **tool panels** beside the explorer | `InfoPane` and `ShelfPane` in `MainPage.xaml` as precedent | the info pane has two fixed tabs; a new panel means new rows, columns and visual states in `MainPage.xaml` |
| an **SFTP provider** | the `BaseStorageFolder` chain plus `UniversalStorageEnumerator`; FTP as template (D3); the libraries `FilenQ.Sftp` and `FilenQ.Remote` (2.3) | **Written 2026-11-21, UNCOMPILED on Windows and UNTESTED (2.4.2):** the `IsFtpPath` branches (1.4) were generalized to `sftp://` by thirteen small hooks (`UPSTREAM.md`); non-seekable streams are met by fetching the content into a private work folder; there is no durable or resumable transfer queue; FTP's security posture was not copied |
| **sidebar entries** for hosts | mirror the WSL section: `WSLDistroManager` (`src/Files.App/Utils/Global/WSLDistroManager.cs:10`), wired by hand in `SidebarViewModel` (`src/Files.App/ViewModels/UserControls/SidebarViewModel.cs:210`, `:337`, `:395`, `:685`) | not a plug-in interface; each section is wired by hand |
| **commands** and hotkeys | `IAction` + `[GeneratedRichCommand]` | generated code, rebuild required |
| SSH-key generator and **permission editor** in the details area | none | fixed XAML; the existing ACL editing is switched off in the UI and is Windows ACL only (no chmod) |
| **long-lived services** | the out-of-process server precedent | NativeAOT and WinRT-component constraints apply to anything added there |
| **embedded terminal** | none (external `wt.exe` only) | needs a renderer, ConPTY and process-tree ownership; nothing to extend |

### 2.4.1 The tab kind registry and the Hosts tab (code written 2026-11-13; UNCOMPILED on Windows, UNTESTED)

The first slice of milestone M1: the shell tolerates a tab that is not an explorer, proven by a tab that edits real, saved host profiles. Everything below was written by reading the upstream code and was compiled only by the semantic check on macOS
(`docs/WINDOWS_BUILD_AND_TEST.md`, section 7), which finds C# errors, not XAML errors, and does not run anything. The changes to upstream-owned files are listed in `UPSTREAM.md`.

* **The registry.** `NonShellTabKinds` (`src/Files.App/Workspace/NonShellTabKinds.cs`) lists the tab kinds that are not explorers: page type, header and icon glyph. A new kind is one entry plus a page that implements `ITabBarItemContent`. The upstream hooks ask the registry before they
  treat a tab's navigation parameter as a path (restore, drag, tear-off, window title, drop overlay); the registry also creates such a tab (`AddTab`) and finds an open one (`TrySelectExisting`).
* **The Hosts tab** (`src/Files.App/Workspace/Hosts/`). `HostsPage` is XAML written with `x:Bind` only, because the shipping application is NativeAOT (no reflection binding), over `HostsViewModel`. The list is a virtualized `ListView`, bounded at 500 rows with the true counts shown
  in a summary line, and filtered as the user types by `HostListQuery` (2.3). A host can be added, edited and removed (after a confirmation that says nothing changes on the server); a production host carries a badge. Reading and writing is asynchronous and is cancelled when the tab closes,
  and a change made in another window of the same process arrives through the store's `Changed` event. If the profile file cannot be read or was written by a newer version, the tab says so and offers only what the store allows (restore the backup, or move the file aside and start fresh): it never writes over it.
  The editor is a `ContentDialog` built in code; it edits name, address, environment, labels, notes and the default local folder and shows the store's validation messages without closing. **The RDP, PostgreSQL and SQL Server connections of a host are shown and kept but cannot be created or edited yet**; the SSH logins can (the next item).
* **SSH logins (S1b, 2026-11-21).** Each host row has two buttons. **SSH logins** opens a menu with an entry for each SSH login of the host (open its files, edit, remove) and "Add SSH login". **Open files** opens the files of the host's one openable login, offers a choice when there are several, says why when the host has logins and none of them can be opened, and shows the login dialog first when there is none (and then opens what was saved). `SshLoginDialog` (a `ContentDialog` built in code) collects the user name, the address (empty means the host's own), the port, the method (password or key file; an agent or keyboard-interactive login that a profile file holds is kept unless another method is chosen), for the password and for the key's passphrase "ask every time" or "save in the Windows Credential Manager" (a `PasswordBox` without a reveal button), the key file (with a file picker), the folder to open first, a name, and the five legacy algorithm flags behind an expander with a warning. It collects and nothing more: `SshLoginEditor` (2.3) decides what the entries mean and what is refused, and the dialog stays open with the message when a save is refused. "Open files" calls `SftpAccess.ResolveStartAsync`, which connects through the same questions as an address (host key, user name, password; 2.4.2), looks at the login's start folder on the server (`RemoteStart`) and returns the folder to open; the tab opens it in a new explorer tab. A declined question opens nothing and says nothing. While the connection is made the line under the filter shows the host's name with a progress ring. The login is found again by its address (host, port, user), so two hosts with an identical login are not told apart (`docs/KNOWN_LIMITATIONS.md`, F9).
* **Where the data is.** One `ProfileStore` per process (`HostProfileStore`) on `profiles.json` in a folder named FilenQ inside the application's local data folder (`ApplicationData.Current.LocalFolder`), plain JSON (`docs/KNOWN_LIMITATIONS.md`, D6). The Windows secret store (`HostProfileStore.Secrets`, one instance for the process) is connected to it: the profile store deletes the secrets that a changed or removed login no longer refers to, the SFTP connection of 2.4.2 reads from it,
  and the login dialog writes to it, only for a secret that the person chose to keep (`docs/SECURITY_MODEL.md`, section 3; `docs/KNOWN_LIMITATIONS.md`, F11).
* **How it is reached.** The command `OpenHostsAction` ("Hosts", category Open) opens the tab, or selects it when one is open. It is in the command palette; it has **no default shortcut** (one can be assigned in the settings). Nothing in the sidebar or the toolbar leads to it yet.
* **What it does not do.** No connection but an SSH login's files: no terminal, no tunnel, no database, no desktop. No drop target (`AllowStorageItemDrop` is off for this tab). The strings are English only: FilenQ's texts are not in upstream's resource file (`src/Files.App/Workspace/Hosts/HostsText.cs` is the one place to move them from).
  Keyboard use and screen reader names were written in (every control has a name, the row reads as "name, address, environment") and **never tried**.

### 2.4.2 The SFTP storage items and the opening of their files (code written 2026-11-21; UNCOMPILED on Windows, UNTESTED)

Five slices (S1, S2, S3, S3b and S3c) on top of the libraries of 2.3: they are the first code through which a person can use a server in the file manager. Everything below was written by reading the upstream code and was compiled only by the semantic check on macOS
(`docs/WINDOWS_BUILD_AND_TEST.md`, section 7), which finds C# errors, not XAML errors, and does not run anything. The thirteen files are in `src/Files.App/Workspace/Remote/` (dialogs are code, not XAML); the changes to upstream-owned files, every one of which acts only on a path that starts with `sftp://`, are in `UPSTREAM.md`.
What the code asks of the libraries has macOS tests (`docs/TEST_MATRIX.md`, section 2); what it asks of upstream and of WinUI has none.

* **S1, reaching a server.** An address `sftp://user@host:port/path`, typed in the address bar or taken from a saved host, is a location (`SftpPaths`, `SftpItemState`). `RemoteSessionService` creates the process's one set of connections on first use: the file of trusted host keys in the application's local data, the Windows secret store (`HostProfileStore.Secrets`, the one that the login dialog of 2.4.1 writes to; the connection only reads from it, and nothing saves a password that was typed at a question),
  the connector, the registry of sessions and the failure memory (three seconds, so that the burst of calls of one navigation is answered by one failure). `RemoteInteraction` is the connector's questions as dialogs: trust this key (with its fingerprints), which user name, which password, which passphrase. They are shown one at a time, each says which server it is about, and declining one is an answer, not an error.
  A server whose key has changed gets its failure shown in the folder view and a dialog that offers to forget the saved key (`RemoteFailureDialogs`); nothing else about a key can be approved from there.
* **S2, the folder and its items.** `SftpStorageFolder` and `SftpStorageFile` derive from upstream's `BaseStorageFolder` and `BaseStorageFile`. A folder is listed page by page (`RemoteFolderListing`; a link is shown as what it points to; sockets, devices and names with a backslash are not shown), its items have properties, and the usual operations work: create, rename, move, delete, and copy to and from this computer,
  other servers and archives (`RemoteCopy`, `RemoteMove`; a copy inside one server uses one transfer session, two logins are leased in a fixed order so that two copies in opposite directions cannot wait for each other). The content of a file is read by fetching it into a private work folder first (`WorkArea`; at most 64 MiB; removed when the stream is closed; folders left by a crash are swept after 24 hours),
  because the protocol cannot seek for a reader and what reads a file expects one. A file cannot be written in place: that fails with a message instead of pretending. Deleting on a server is always confirmed, and nothing there goes to the recycle bin. A folder that cannot be read is replaced by the "location unavailable" view, which says why.
* **S3, opening a file.** `NavigationHelpers.OpenFile` hands a path that starts with `sftp://` to `RemoteEditService.PrepareAsync` before it does anything else with it. A program (`.exe`, `.msi`, `.lnk`, ...) is refused with a message. Everything else is fetched into a working copy under `<local data>\FilenQ\edits` (`RemoteEditHost`, 2.3), the copy is marked as coming from the Internet (zone 3),
  and the rest of the opening goes on with the copy as with any local file: the registered program, or the picker. A script is opened with the system's `edit` verb and never run; where there is none, the picker is shown. The host then watches the copy and sends what a program saves; the person is told by a notice (once for each file) when the first save arrived and by a notice when a save failed (once for a run of failures).
  When the server's file changed in the meantime, a dialog asks what to do (keep the server's version and save mine as `name (my changes).ext` beside it, replace the server's file, decide later; the default button is the last, which changes nothing). When the window closes, `App.Window_Closed` first lets `RemoteEditService.FlushAsync` send what is still waiting (ten seconds at most; what could not be sent stays on disk, and a notice says where);
  the working copies without changes are removed when the process ends, those with changes are kept.
* **S3b, after a crash.** `App.OnLaunched` starts `RemoteEditService.RecoverAsync()` once and does not wait for it; three seconds later it looks at the working folder (`RemoteEditRecovery`). A copy without changes is taken up again when the login that its note names is known, so that a program that was still open can save into it, and is removed otherwise; a folder with nothing of value (a cut download, a copy that is gone) is removed;
  **changes that were not sent are never removed by the program on its own**: a dialog names the file and the server and offers to send the changes now (a save, with the conflict check of every save), to decide later, or to discard them (a second dialog asks again, and the default button of both keeps the changes). At most five such questions are asked at a start, then one notice says how many are left. A folder that cannot be trusted is reported with its path and the reason and is left alone;
  a copy whose server is no longer a saved login is reported with the path of its folder and is not sent anywhere. For a person who has never opened a file of a server the working folder does not exist and the look finds nothing; nothing in this can throw into the start (it catches and logs).
* **S3c, the bytes of a copy in the status center, and a question before writing into a file.** *Progress.* The card of a copy or a move in the status center takes its numbers from the progress that the file manager passes down, and upstream passes none to the single items (`CopyAsync(…, null, token)`); so a download showed nothing, and the token that the storage API hands to a file was never the one of the card's cancel button. `FilesystemOperations.CopyItemsAsync` and `MoveItemsAsync` (the two overloads for a list of storage items with their paths; one hook each, `UPSTREAM.md`) call `RemoteTransferProgress.Begin(progress, token, source.Count)`, which keeps the progress and the token of the card in an `AsyncLocal` for the rest of the call and for everything it starts. Where a transfer starts, `SftpStorageFile` (a read for a stream, a copy to a local folder, a copy to another server) and `SftpStorageFolder.CreateFileAsync` (an upload from a stream) call `RemoteTransferProgress.Enter(name, token)`. It gives the library an `IProgress<SftpTransferProgress>` that fills a `StatusCenterItemProgressModel` of its own (size, percentage held at 99.9 because a report of 100 makes the model claim that the whole operation succeeded, and the name of the file) and a token that is linked with the one of the card. With **one item** the card then shows the bytes, the speed and the name, and its cancel button stops a transfer that is under way; with **several items** the card counts items as before (a bar that went back to zero for each file would say less). A copy through the work area reports its two legs, the download into it and the upload from it, as one transfer of twice the size (`RemoteCopy.LegProgress`, tested on macOS). A transfer that no copy or move started (opening a file for editing, a preview, a thumbnail) finds no announcement and runs as before, with no progress. *Consent.* When the server refuses to create a file in the folder of the original (`PermissionDenied` while the upload goes to a new file next to it), `RemoteEdit.CanWriteInPlace` is true while the host raises `SaveFailed` as before. `RemoteEditService` then asks once for each opened file, through `RemoteInteraction.AskWriteInPlaceAsync` (a `ContentDialog` built in code, serialized with the other questions; only its primary button, "Write into the file", agrees; the default button, Enter and closing do not), and on a yes calls `RemoteEdit.AllowWriteInPlaceAsync`, which switches **that edit** to writing into the file (`RemoteEditSession.SetWriteInPlace`) and saves. A file that cannot be written either puts the edit back to replacing and tells the person that the changes are not on the server; the changes stay on this computer in every case. The decision is not remembered after the file is closed and there is no setting for all files. None of the S3c code of `Files.App` was built by the Windows toolchain or run: the semantic check compiles it, and that the `AsyncLocal` reaches the storage classes through `AsyncInfo.Run` and `FilesystemTasks.WrapNullable` is argued from the rules of the framework, not observed (`docs/KNOWN_LIMITATIONS.md`, I3 and I11).
* **What the slices do not do** is listed in `docs/KNOWN_LIMITATIONS.md`, section I: no progress and no cancel while a file is fetched for opening, no per-file bar for several items, a folder that a crash left can only be reported (not discarded from the dialog) when it cannot be trusted or its server is no longer known, writing into a file of a folder where the user cannot create files only after a question and with no setting for it, no archives or folders opened from a server, no FTP, and every statement here about WinUI is unverified.

### 2.4.3 The permission editor in the details pane (code written 2026-11-21, S4b; UNCOMPILED on Windows, UNTESTED)

The details pane (`InfoPane`, upstream) is where filenq.app shows the permissions of the selected item and where the owner wants them (`docs/PRODUCT_SPEC.md`, section 8). `RemotePermissionsView` (`src/Files.App/Workspace/Remote/RemotePermissionsView.cs`, built in code; its texts are in `PermissionText.cs`) is the editor for an item of a server. Two small hooks in `InfoPane` hold it (`UPSTREAM.md`): the XAML has an unnamed `ContentPresenter` whose content is bound with `x:Bind` to `RemotePermissionsRoot` (no member that only the XAML compiler generates is used from code), and the code-behind makes the view with its field and disposes it at `Unloaded`; `MainPage` loads the pane with `x:Load`, so a new pane and a new view are made each time it is shown. Compiled only by the semantic check on macOS, which does not see XAML.

* **What it follows.** `InfoPaneViewModel.SelectedItem`: the one selected item, or the folder that is open when nothing is selected (read from `InfoPaneViewModel`, not seen). For an item that is not at an `sftp://` path, for several items and for the root of a server the view is hidden (collapsed) and does nothing. After a selection it waits 250 ms (a list that is scrolled through selects an item every moment) and then asks `RemoteSessionService.IsOpenAsync`: only an open login is read, so that **selecting an item never asks for a password**; otherwise the panel says so and offers one button to connect and show.
* **What it shows.** One of six states (hidden, reading, not connected, failed, editing, applying). The rules are in `PermissionEditor` (2.3, tested): the nine boxes, the special bits, the octal and symbolic forms (while the typed octal is not a mode the boxes keep what they showed and nothing can be applied), what was edited, the choices for a folder (recursive or not; all, files only or folders only; the changed bits only or exactly these, with the execute bit only where it is useful) and the warnings. The numeric owner and group ids are shown and cannot be changed (`docs/KNOWN_LIMITATIONS.md`, J5).
* **What applying does.** One item is changed at once on the shared browsing session. A whole tree asks first (`RemoteInteraction.ConfirmAsync`, one dialog at a time like the others) and then runs `SftpSession.ChangePermissionsAsync` (2.3) on a **transfer session of its own** (`SftpAccess.RunTransferAsync`, as a transfer does), with the progress in the panel and a cancel button, so that browsing the same server goes on. When it ends the panel tells how many items changed, were as wanted already, were left out and failed (the first five failures are named, the others counted) and reads the item again. When the selection moved on during a change, the panel follows it when the change is done and names the item in its message. A change that is under way is not stopped when the pane goes away: it finishes, because half of a recursive change that nobody sees would be worse than all of it.
* **What it does not do** is in `docs/KNOWN_LIMITATIONS.md`, J5 to J12: no owner or group, no ACLs, no Windows access lists of items on this computer, no undo, a change by path that a replaced entry can lead astray, nothing measured on a large tree, and a panel that no XAML compiler, person or screen reader has met.

### 2.5 Workspace host: options (DESIGN; the M0-C1 spike is not done)

The product asks for several tool views visible at once (files, SSH, terminal, RDP, PostgreSQL). Three shapes fit the observed code:

| | Shape | Fits "4 panels in squares" | Main risk |
| :-: | :--- | :--- | :--- |
| A | one **workspace tab** whose root page (an `ITabBarItemContent`) hosts a grid of tiles, each tile one tool view | yes | the file tile needs the explorer inside a container that is not the tab root, while `MultiPanesContext` follows the shell page's `IsCurrentInstance` and several pieces assume the selected tab's content *is* a `ShellPanesPage` (2.4) |
| B | **one tab per tool** (terminal tab, RDP tab, SQL tab), arranged by the user | not without a later split view | the non-shell-content hazards of A, but no embedding of the file view |
| C | **panels around** the explorer, like the info pane and shelf | only one or two | cannot host RDP-sized content; every panel edits `MainPage.xaml` |

Direction (provisional): A and B both need the shell to **tolerate non-shell tab content** (serialization, sidebar pane holder; 2.4), so that comes first as a small independent change.
**State (2026-11-13):** that change and the first tool tab of shape B, the Hosts tab, are written (2.4.1), **UNCOMPILED on Windows and UNTESTED**. No tile host exists, so shape A and the explorer-in-a-tile question are as open as before.
A is built on top of it. Whether the file explorer can live inside a tile is **UNVERIFIED** and is the first thing the spike must answer. The spike can only be compiled on a Windows runner,
so any patch for it stays on a spike branch and is labelled uncompiled until CI has built it.

### 2.6 RDP

Upstream has nothing to extend (1.5). The constraints that follow from the code are in `docs/rdp-embedding-feasibility.md`. **Feasibility is not asserted anywhere in this repository.** The only claims
are that one HWND-in-WinUI mechanism exists in the code base (it mirrors a cloaked child window through an API that upstream itself marks as experimental, and it has only been read, not run) and is the first
candidate to test, and that a tab switch detaches the content's visual tree.

### 2.7 Rules every module follows

* I/O is async and cancellable; collections shown in the UI are virtualized and results are bounded (the bounds are part of the options type, not a UI concern).
* A session is disposed deterministically. Closing a tab disposes its content (1.2), so a tab-hosted session must implement `Dispose` correctly.
* Host keys and TLS certificates are verified; there is no unconditional accept; an unknown host is refused until the user confirms a shown fingerprint.
* No credential in Git, settings, SQLite, logs, the clipboard history or CI. Test fixtures use synthetic keys, certificates and passwords generated per run.
* The explorer stays the central experience: new views are tabs or panels of the explorer shell, never an external launcher.

### 2.8 Verification status

See `docs/IMPLEMENTATION_STATUS.md`. In short: the libraries are tested on macOS only and have never been built on Windows or Linux; the upstream FTP finding is observed on macOS; every WinUI statement above
is read from source, and the Hosts tab (2.4.1) and the SFTP storage items (2.4.2) are C# that the semantic check compiled on macOS (the Hosts tab's XAML was only read by a text-level check); **no Windows build, run or interactive test has happened.**
