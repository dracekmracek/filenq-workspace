# Upstream: how this repository relates to files-community/Files

Last updated: 2026-11-13.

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
FilenQ had only **added** files. From that commit on it lists exactly the six modified files below (and still no deleted or renamed one). Check it at any time:

```
git diff --name-status upstream-baseline-f6f35e7 HEAD | rg "^[MDR]"
```

The output must be the six `M` lines of this table and nothing else; this section must be updated, with the reason, whenever that stops being true. Every changed line carries a `// FilenQ` comment (an XML comment in the project file), so
`rg "FilenQ" src --glob "!src/Files.App/Workspace/**"` finds all of them. Together the six files have 40 added and 2 removed lines.

| File | Change | Why | Effect without a non-explorer tab (argued from the code; nothing was run) |
| :--- | :--- | :--- | :--- |
| `src/Files.App/Data/Parameters/TabBarItemParameter.cs` | +1 line in the `Deserialize` switch: a page type name that `NonShellTabKinds` knows is restored as that page (the other names still fall back to `ShellPanesPage`) | a saved session, a dragged tab and a tab moved to a new window must bring a Hosts tab back instead of turning it into an explorer | none: the extra arm matches nothing |
| `src/Files.App/Helpers/Navigation/NavigationHelpers.cs` | +12 lines: `AddNewTabByParamAsync` hands a page type that is a non-explorer tab kind to `NonShellTabKinds.AddTab` and returns; the window title code names such a tab by its header instead of looking up a path | every tab, restored, duplicated, reopened or torn off, is created through this method, and the rest of it assumes a folder path | none: `TryFind` is false for the three explorer page types |
| `src/Files.App/ViewModels/UserControls/SidebarViewModel.cs` | +7 / -2 lines: the sidebar's Settings entry and its item invocation open a new tab when the selected tab is not an explorer shell (instead of doing nothing); the sidebar's Properties flyout returns instead of throwing `InvalidOperationException("There is no active pane for sidebar properties.")` | with a Hosts tab selected the sidebar has no pane to act on | none: these branches run only when `PaneHolder` or its active pane is null |
| `src/Files.App/Views/MainPage.xaml.cs` | +5 lines: when the selected tab's content is not an `IShellPanesPage`, the sidebar's `PaneHolder` is set to null | upstream never cleared it, so the sidebar kept following the shell of the tab that was left (`docs/ARCHITECTURE.md`, 2.4) | none: every explorer tab takes the `if` branch above |
| `src/Files.App/Views/ShellPanesPage.xaml.cs` | +13 lines: the pane drop overlay refuses and ignores a dragged tab whose payload is a non-explorer tab kind | dropping a Hosts tab on an explorer must not try to open it as a pane (`NavigationParameter` is not a path) and must not close it as if it had been | none: the check is false for explorer tab payloads |
| `src/Files.App/Files.App.csproj` | +2 lines: a `ProjectReference` to `filenq/src/FilenQ.Profiles` | the Hosts tab reads and writes host profiles with that library | none at run time; **the effect on the Windows build (restore, `-warnaserror`, the lock file) is unverified** until a Windows run has built it |

New files in an upstream-owned directory: the nine files of `src/Files.App/Workspace/` (the tab kind registry, the Hosts page, its view model, texts, dialog, store location and the `OpenHostsAction` command). They are FilenQ-authored and carry FilenQ's header.
Nothing there is referenced by upstream code except through the five hooks above. **None of this was built on Windows or run** (`docs/IMPLEMENTATION_STATUS.md`); the C# was compiled on macOS by the semantic check (`docs/WINDOWS_BUILD_AND_TEST.md`, section 7) with no new diagnostic against the baseline.

Consequences for merging upstream: conflicts are now possible in the five C# files, and the likeliest place is `SidebarViewModel.cs`, a large file upstream edits often. A conflict is resolved by keeping upstream's code and re-adding the FilenQ lines.
The shared files of the tab model, `MainPage.xaml` and the storage chain (`docs/ARCHITECTURE.md`, section 2.4) are still untouched.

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
