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

At commit `668e52c3e` (the last one before this document was written), `git diff --name-status upstream-baseline-f6f35e7 HEAD` lists **no modified, deleted or renamed file**.
FilenQ has only **added** files: 70 under `filenq/`, 18 under `scripts/`, 5 at the root, 3 under `docs/`, 3 under `.github/` and 1 under `.cursor/`.
Check it again at any time with the command above (`rg "^[MDR]"` on its output must print nothing); this section must be updated when that stops being true, with the reason for each exception.

Consequences: merging upstream is currently conflict-free by construction. This will change as soon as FilenQ touches shared files (the tab model, `MainPage.xaml`, the storage chain; see
`docs/ARCHITECTURE.md`, section 2.4), and every such change must be small, listed here, and covered by a test or a documented manual check.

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
