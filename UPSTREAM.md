# Upstream: how this repository relates to files-community/Files

Last updated: 2026-11-22 (the SQL tab and the databases of the Hosts tab, slice S5d: one more project reference in `Files.App.csproj`).

FilenQ Workspace is built on the open-source file manager **Files** (`https://github.com/files-community/Files`). The upstream source is adopted at the repository root, with its
history, and is meant to stay mergeable. This file records exactly what was adopted, what FilenQ has changed in it, and how to take upstream updates.

## Baseline (OBSERVED)

| | |
| :--- | :--- |
| Upstream | `https://github.com/files-community/Files` |
| Pinned commit | `f6f35e798a81664d73aa0fbfdc6a223bd753909e`, "Code Quality: Updated packages (#19138)", 2026-11-11 |
| Local tag | `upstream-baseline-f6f35e7` (7261 commits reachable) |
| Adoption commit | `aae9deae8997de3310a5b23bbbb5343bc59de127`, a merge with `--allow-unrelated-histories` that keeps the full upstream history and the owner's starter-kit commit |
| Provenance check | the owner-supplied `Files-main/` ZIP was compared with the pinned commit: 2446 regular files, raw git blob SHA-1 without filters, identical path set, plus the `CLAUDE.md` to `AGENTS.md` symlink |
| Collision | `.gitattributes` existed on both sides; upstream's version was taken (a superset of the starter kit's) |
| Remote | `upstream` points at the upstream repository; its **push URL is disabled** (`DISABLED_NEVER_PUSH_TO_UPSTREAM`), so nothing can be pushed there by mistake |

The upstream licenses, notices, `AGENTS.md` and `.editorconfig` are preserved unchanged. Licensing facts and open items: `docs/LICENSING.md`.

## What FilenQ changed in upstream-owned files (OBSERVED)

Until the commit that introduced the workspace tab kind (milestone M1, "a tab that is not an explorer"), `git diff --name-status upstream-baseline-f6f35e7 HEAD` listed **no modified, deleted or renamed file**:
FilenQ had only **added** files. It now lists exactly twenty-two modified files (and still no deleted or renamed one): the twenty-one of the three tables below, and `.gitattributes` (three lines, see the note after the tables). The twenty-one are six for the workspace tab kind (M1, which also carry the terminal tab: two of them, `NavigationHelpers.cs` and `Files.App.csproj`, changed again for it), thirteen more for
SFTP locations in the file list and the opening of their files (M2), and two for the details pane (S4b, the permission editor, and S4d, the SSH key section: the same two files, `InfoPane.xaml` and `InfoPane.xaml.cs`). Check it at any time:

```
git diff --name-status upstream-baseline-f6f35e7 HEAD | rg "^[MDR]"
```

The output must be the twenty-two `M` lines of the tables and the note and nothing else; this section must be updated, with the reason, whenever that stops being true. Every changed line carries a `// FilenQ` comment (an XML comment in the project file), so
`rg "FilenQ" src --glob "!src/Files.App/Workspace/**"` finds all of them (and the `.gitattributes` lines are a `#` comment that starts with "FilenQ"). Together the twenty-one files have 173 added and 11 removed lines, and `.gitattributes` has 3 more (`git diff --numstat --diff-filter=M upstream-baseline-f6f35e7` totals 22 files, 176 added and 11 removed).

### The workspace tab kind (M1, six files)

| File | Change | Why | Effect without a non-explorer tab (argued from the code; nothing was run) |
| :--- | :--- | :--- | :--- |
| `src/Files.App/Data/Parameters/TabBarItemParameter.cs` | +1 line in the `Deserialize` switch: a page type name that `NonShellTabKinds` knows is restored as that page (the other names still fall back to `ShellPanesPage`) | a saved session, a dragged tab and a tab moved to a new window must bring a Hosts tab back instead of turning it into an explorer | none: the extra arm matches nothing |
| `src/Files.App/Helpers/Navigation/NavigationHelpers.cs` | +18 lines for the tab kind: `AddNewTabByParamAsync` hands a page type that is a non-explorer tab kind to `NonShellTabKinds.AddTab` and returns; the window title code, before it looks at the argument as a path, names the selected tab by its own header when that tab is of such a kind and the argument is its parameter (a terminal tab's parameter is text, which the path branch would take for a path) (the further +13 lines are in the second table) | every tab, restored, duplicated, reopened or torn off, is created through this method, and the rest of it assumes a folder path | none: `TryFind` is false for the three explorer page types |
| `src/Files.App/ViewModels/UserControls/SidebarViewModel.cs` | +7 / -2 lines: the sidebar's Settings entry and its item invocation open a new tab when the selected tab is not an explorer shell (instead of doing nothing); the sidebar's Properties flyout returns instead of throwing `InvalidOperationException("There is no active pane for sidebar properties.")` | with a Hosts tab selected the sidebar has no pane to act on | none: these branches run only when `PaneHolder` or its active pane is null |
| `src/Files.App/Views/MainPage.xaml.cs` | +5 lines: when the selected tab's content is not an `IShellPanesPage`, the sidebar's `PaneHolder` is set to null | upstream never cleared it, so the sidebar kept following the shell of the tab that was left (`docs/ARCHITECTURE.md`, 2.4) | none: every explorer tab takes the `if` branch above |
| `src/Files.App/Views/ShellPanesPage.xaml.cs` | +13 lines: the pane drop overlay refuses and ignores a dragged tab whose payload is a non-explorer tab kind | dropping a Hosts tab on an explorer must not try to open it as a pane (`NavigationParameter` is not a path) and must not close it as if it had been | none: the check is false for explorer tab payloads |
| `src/Files.App/Files.App.csproj` | +14 lines in all: a `ProjectReference` to `filenq/src/FilenQ.Profiles` (the Hosts tab reads and writes host profiles with it) and, for SFTP locations, to `filenq/src/FilenQ.Remote` and `filenq/src/FilenQ.Secrets.Windows` (the Windows credential store that holds their passwords); for the terminal tab, two to `filenq/src/FilenQ.Terminal` (the SSH session, the bridge and the portable local session) and `filenq/src/FilenQ.Terminal.Windows` (the ConPTY calls, generated by CsWin32 inside that project) and a `Content Update` that copies `Assets\Terminal\**` (the xterm.js page) to the output folder like `Assets\Resources\**`; for the SQL tab, one to `filenq/src/FilenQ.Databases` (the connection to a PostgreSQL database, the logic of the SQL window and the editor of a database endpoint; it brings `FilenQ.Sql.PostgreSql` and Npgsql into the application, which the NativeAOT probe does not cover: `docs/KNOWN_LIMITATIONS.md`, L12) | the libraries are separate projects with their own build configuration | none at run time; **the effect on the Windows build (restore, `-warnaserror`, the lock file, NativeAOT and trimming of SSH.NET) is unverified** until a Windows run has built it |

### SFTP locations in the file list and the opening of their files (M2, thirteen more files)

An `sftp://user@host:port/path` address is a remote location like the FTP ones, with storage items of its own (`src/Files.App/Workspace/Remote`, below). The upstream code that treats a remote path specially, or that picks a storage item from a path,
is told about it in the places below; so are the places where a file is opened, where a file is moved from this computer to a server, and where the window closes. **Every hook acts only on a path that starts with `sftp://`, except the last row** (`FilesystemOperations.cs`), which runs for every copy and move and changes nothing unless a storage item of a server reads what it announces; a local, FTP or archive path takes the same branch as before. Checked by reading, nothing was run.

| File | Change | Why | Effect for a path that is not `sftp://` |
| :--- | :--- | :--- | :--- |
| `src/Files.App/Utils/Storage/Helpers/FtpHelpers.cs` | `IsFtpPath` is also true for an `sftp://` path | everything that treats a remote path specially (no shell operations, no icons from the shell, no folder watching, no path suggestions) then does so for SFTP as well | none: no FTP scheme is a prefix of `sftp://` |
| `src/Files.App/Utils/Storage/Helpers/StorageFileExtensions.cs` | `"sftp:/"` joins the set of schemes whose first path component the address bar does not show | the breadcrumb of an FTP location hides the scheme component; SFTP is shown the same way | none |
| `src/Files.App/Utils/Storage/StorageBaseItems/BaseStorageFolder.cs`, `.../BaseStorageFile.cs` | `SftpStorageFolder.FromPathAsync` / `SftpStorageFile.FromPathAsync` come first in the chain that turns a path into a storage item | a folder or file inside a folder named like an archive on a server must not be read as inside one | one prefix check returning null per lookup |
| `src/Files.App/Utils/Storage/StorageItems/FtpStorageFolder.cs`, `.../FtpStorageFile.cs` | `FromPathAsync` refuses an `sftp://` path | `IsFtpPath` is true for it now, and the FTP client must not be asked to connect to an SFTP server | none |
| `src/Files.App/Utils/Storage/Operations/FilesystemHelpers.cs` | an `sftp://` destination is asked of its server when a name conflict is checked; deleting items of a server is always confirmed, whatever the setting says, and the shell is not asked about a recycle bin for it | nothing on a server goes to the recycle bin or can be taken back | `onServer` is false: the same expression as before |
| `src/Files.App/ViewModels/UserControls/NavigationToolbarViewModel.cs` | a typed `sftp://` address is not offered path suggestions | a suggestion would connect, and possibly ask for a password, on a keystroke | none |
| `src/Files.App/Helpers/Navigation/NavigationHelpers.cs` | +13 lines in `OpenFile` (of the 31 that this file has in all): a file at an `sftp://` path is not handed to the shell with its address; `RemoteEditService.PrepareAsync` fetches it into a working copy on this computer and the rest of the opening goes on with that copy as with any local file (a program of a server is refused, a script is opened in an editor and never run) | the shell would hand the address to whatever program is registered for the scheme; the working copy is how a file of a server is opened and edited, and what a program saves in it is sent back | none: the branch needs an `sftp://` path |
| `src/Files.App/Helpers/Win32/Win32Helper.Process.cs` | +9 lines: a program is not started for an `sftp://` path that was not fetched into a working copy first; the person is told that the command needs the file itself (running it, printing it) and to copy it to this computer first | the shell would hand the address to whatever program is registered for the `sftp` scheme | none |
| `src/Files.App/Utils/Storage/StorageItems/SystemStorageFile.cs` | +5 lines in `MoveAsync`: after the copy of a file of this computer into a folder of a server, the original is deleted | upstream copies and keeps the original for every destination that is not a local folder ("Move unsupported, copy but do not delete original"), which would turn a move to a server into a copy | none: the test is `destFolder is SftpStorageFolder`; the line above it is upstream's. **A conflict is possible here when upstream edits the method** |
| `src/Files.App/App.xaml.cs` | +6 lines in two places. In `Window_Closed` (+3): `RemoteEditService.FlushAsync()` is awaited before the wait for file operations, so that the changes of files of servers that are being edited are sent before the window is gone. In `OnLaunched` (+3), after the application components are initialized: `RemoteEditService.RecoverAsync()` is started and not awaited; it waits three seconds and then looks at the working copies that an earlier run left behind (S3b) | a program that is still open can hold changes that were saved a second ago and have not been sent yet; a run that was killed can have left changes that were never sent | none: the first returns at once when no file of a server was opened, the second finds an empty or missing working folder and ends (and nothing in it can throw into the start: it catches everything and logs) |
| `src/Files.App/ViewModels/ShellViewModel.cs` | a folder of a server that could not be read shows why (unreachable, host key changed, access refused, declined) in the "location unavailable" view, in the two places that set it after the listing | the file list would show an empty folder, or the "password required" text meant for archives | the new branch tests `rootFolder is SftpStorageFolder` |
| `src/Files.App/Utils/Storage/Operations/FilesystemOperations.cs` | +6 lines (S3c): in `CopyItemsAsync` and `MoveItemsAsync`, the overloads for a list of `IStorageItemWithPath`, right after the first progress report, `RemoteTransferProgress.Begin(progress, token, source.Count)` announces the progress sink and the token of the card of the status center for the rest of the call (each hook is a comment and a `using var` line) | the card of a copy takes its numbers from the progress that is passed down and upstream passes none to the single items, so a download from a server showed nothing and the cancel button did not reach a transfer that was under way | none for an item that is not on a server: only `SftpStorageFile` and `SftpStorageFolder` read the announcement; the cost is one `AsyncLocal` write and one small object per call. **A conflict is possible here when upstream edits the two methods** |

### The details pane: the permission editor and the SSH key section (S4b and S4d, the same two files)

The details pane (`InfoPane`) shows the permissions of the one selected item of a server and lets the person change them, like the details panel of filenq.app (`docs/PRODUCT_SPEC.md`, section 8). The editor is `src/Files.App/Workspace/Remote/RemotePermissionsView.cs`, built in code; the pane only holds it. **Every hook of the editor acts only for an item at an `sftp://` path**; for any other item, for several items and for the root of a server the editor sets itself to hidden (a collapsed panel). The second section, S4d, is `src/Files.App/Workspace/Remote/SshKeyView.cs`, also built in code and held the same way: a form that makes an SSH key pair, a view of a public key and "Install on a server". **It is not tied to a server:** the form is always shown (in a collapsed expander), because a key is made on this computer, and the view of a key appears for the key that was just made and for a selected local `.pub` file (an `sftp://` path is never read). Checked by reading, nothing was run.

| File | Change | Why | Effect for an item that is not on a server |
| :--- | :--- | :--- | :--- |
| `src/Files.App/UserControls/Pane/InfoPane.xaml` | +12 lines in all: S4b, +6, a `ContentPresenter` between the tags and the "open properties" button, whose `Content` is bound once (`x:Bind`) to `RemotePermissionsRoot`; S4d, +6, a second one right below it, bound the same way to `SshKeyRoot` | the details pane is where the permissions of the selected item and the keys belong; nothing in it is named, so no member that only the XAML compiler generates is used from code | S4b: none visible (the presenter holds a panel that is collapsed). S4d: **the pane shows one more section for every item: an "SSH keys" heading and a collapsed "Create a key" expander** (the one visible change for an item that is not on a server). **The XAML compiler has not seen either `x:Bind`** (macOS cannot run it) |
| `src/Files.App/UserControls/Pane/InfoPane.xaml.cs` | +15 lines in all: S4b, +8, the field `remotePermissions` (made with the field, from the singleton `InfoPaneViewModel`, so that it exists when `InitializeComponent` binds it), the internal property `RemotePermissionsRoot` that the XAML binds, and its `Dispose()` in `Root_Unloaded`; S4d, +7, the same three for `sshKeys` and `SshKeyRoot` | both views follow `SelectedItem` of the same view model as the pane and must stop doing so when the pane is gone (the pane is `x:Load`ed: a new instance is made each time it is shown) | two more subscriptions to `PropertyChanged` of the view model for the life of the pane. The handler of the editor returns at once for a path that is not `sftp://` (no request, no question); the handler of the key section reads a file only for a local path that ends in `.pub` (at most 16 KiB, after 250 ms), and does nothing else until the person uses the form |

### Vendored files of the terminal page (`.gitattributes`, +3 lines)

`.gitattributes` has a rule that sets `src/Files.App/Assets/Terminal/vendor/** -text`, so that no line-ending conversion touches the third-party files whose size and SHA-256 are recorded and compared with the npm packages they came from (`docs/LICENSING.md`, L10; `scripts/ci/Test-VendoredTerminalAssets.ps1`). It affects no file but those; upstream's own rules are unchanged.

New files in an upstream-owned directory: the eleven files of `src/Files.App/Workspace/` (the tab kind registry, the Hosts page, its row type, view model and texts, the three dialogs (a host, an SSH login, a PostgreSQL database), the store location and the `OpenHostsAction` command) and the seventeen files of `src/Files.App/Workspace/Remote/`
(the two storage item classes, their state and properties, the session service, the dialogs, the texts, `RemoteEditService`, which opens a file of a server and sends back what a program saved, `RemoteTransferProgress`, which joins the card of a copy in the status center with the transfer that it ends in,
`RemotePermissionsView` with its texts `PermissionText`, the permission editor of the details pane, and `SshKeyView` with its texts `SshKeyText`, the SSH key section of the same pane), the eight files of `src/Files.App/Workspace/Terminal/` (the terminal tab: the page of the tab, its run, the surface that hosts the WebView2, the dialogs of the host, the tab registration and the texts), the five files of `src/Files.App/Workspace/Sql/` (the SQL tab: the page of the tab with its XAML, the tab registration, the question for a password and the texts) and the folder `src/Files.App/Assets/Terminal/` with fourteen files (the page `terminal.html`, `terminal.css`, `terminal.js` and `bridge-core.js`, and under `vendor/` the ten files of xterm.js and three addons with their licenses and the record of their hashes: `docs/LICENSING.md`, 7.1). The FilenQ-authored files carry FilenQ's header; the vendored ones are third-party files and are kept byte for byte.
Nothing there is referenced by upstream code except through the hooks above. **None of this was built on Windows or run** (`docs/IMPLEMENTATION_STATUS.md`); the C# was compiled on macOS by the semantic check (`docs/WINDOWS_BUILD_AND_TEST.md`, section 7).

Consequences for merging upstream: conflicts are now possible in the twenty-two files, and the likeliest places are the large ones that upstream edits often: `SidebarViewModel.cs`, `ShellViewModel.cs`, `FilesystemHelpers.cs`, `FilesystemOperations.cs`, `NavigationHelpers.cs` and `App.xaml.cs`.
A conflict is resolved by keeping upstream's code and re-adding the FilenQ lines. The shared files of the tab model, `MainPage.xaml` and the rest of the storage chain (`docs/ARCHITECTURE.md`, section 2.4) are still untouched.

## Taking upstream updates

```
git fetch upstream
git switch -c merge-upstream-YYYYMMDD
git merge upstream/main
```

Do this on a branch, never directly on `main`, and then:

1. Resolve conflicts, keeping FilenQ's change as small as possible. List each conflicted file in the table above.
2. Run the FilenQ libraries workflow and the Windows build workflow on the branch. A merge is not accepted on a macOS-only check.
3. Run `scripts/ci/Test-DocReferences.ps1`. Upstream moves code, so documents that cite `src/...:line` will break; re-read each broken citation and fix it, do not just renumber it.
4. Re-run `scripts/ci/Get-PackageLicenses.ps1` on the new closure and compare with `docs/generated/upstream-files-app-package-licenses.md`; a new package without an SPDX expression needs review.
5. Read the diff of `Directory.Packages.props`, `global.json`, `nuget.config` and `src/Files.App/Package.appxmanifest` by hand (toolchain, dependencies and package identity).
6. Look at new files under `.github/workflows/`. Upstream workflows that publish or deploy must stay disabled in a FilenQ repository.
7. Re-run `filenq/tests/FilenQ.UpstreamCharacterization.Tests`. It pins facts about upstream behavior (the FTP client is built without TLS settings and FluentFTP's defaults leave credentials unencrypted);
   a failing test there means upstream changed something FilenQ relies on, which has to be understood before the merge is accepted.

## Upstream workflows in this repository

Upstream's `.github/workflows` files are present and unchanged: four `cd-*` workflows that publish releases, `ci.yml` and `format-xaml.yml`. They are not FilenQ's. When the repository is first pushed
to GitHub, the owner disables the ones that cannot work there: the four `cd-*` workflows and `format-xaml.yml`; `ci.yml` skips itself outside the upstream organization. The reasons are in
`docs/WINDOWS_BUILD_AND_TEST.md`, section 1. The agent does not push.
