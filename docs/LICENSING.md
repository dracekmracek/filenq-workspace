# Licensing

Last updated: 2026-11-13 (milestone M0, in progress).

**This document records facts and flags. It is not legal advice and it is not a clearance.** Nobody with legal training has reviewed it.
Where a license text was not read beyond its first lines, the entry says so. Obtain a legal review before distributing a build to anyone
outside the owner's own machines.

Labels: **OBSERVED** (read in a file or produced by a command that was run), **UNVERIFIED** (stated by someone else or remembered, not checked),
**OWNER DECISION** (the agent cannot decide it).

## 1. What FilenQ-authored files are licensed under

**OWNER DECISION, not yet made.** Every FilenQ-authored file carries the header `Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.`,
which points here and promises nothing else. Consequences the owner should weigh (UNVERIFIED legal reading, from the license texts' general shape):

* The upstream root license `LICENSE-MIT` permits closed-source derivative works if the copyright and permission notice are kept (`LICENSE-MIT:3` names the holder, "Files Community").
* `LICENSE-MPL` is file-level copyleft: a file that carries the MPL-2.0 identifier stays MPL-2.0 when modified and distributed. Section 3 shows where those files are.
  New files that FilenQ adds in separate files can carry another license.
* Several dependencies are LGPL, GPL-with-exception or MPL-1.1 (section 4). Shipping them brings notice, source-offer or relinking duties that must be planned, not assumed.

## 2. Upstream provenance (OBSERVED)

* Upstream: `files-community/Files` at commit `f6f35e798a81664d73aa0fbfdc6a223bd753909e`, local tag `upstream-baseline-f6f35e7`. The adoption procedure is in `UPSTREAM.md`.
* The root carries two license files, `LICENSE-MIT` and `LICENSE-MPL` (`LICENSE-MPL` is the Mozilla Public License 2.0). Neither is scoped to paths; the scope is stated per file in the headers.

## 3. License headers in the adopted source (OBSERVED; reproducible with a script)

`pwsh scripts/ci/Get-LicenseHeaderStats.ps1` counts the tracked `*.cs`, `*.xaml`, `*.cpp` and `*.h` files under `src` and `tests` (`git ls-files`) by what their first 15 lines say:
**MIT** if a line contains `Licensed under the MIT License`, **MPL** if a line contains `SPDX-License-Identifier: MPL-2.0`, **other header** if neither but a line looks like a license or copyright
statement, **none** otherwise. It reads text; what a header means legally is a question for L2. The script has tests in `scripts/ci/tests/Test-CiScripts.ps1`.
The numbers below were produced on 2026-11-13 on macOS. `src` and `tests` are identical to upstream's baseline at that moment (`git diff --name-only upstream-baseline-f6f35e7 HEAD -- src tests` lists nothing).

| Directory | Files | MIT header | MPL-2.0 header | other header | no header |
| :--- | ---: | ---: | ---: | ---: | ---: |
| `src/Files.App` | 993 | 758 | 201 | 0 | 34 |
| `src/Files.App.Controls` | 144 | 103 | 20 | 18 | 3 |
| `src/Files.App.Server` | 80 | 78 | 2 | 0 | 0 |
| `src/Files.Storage` | 74 | 43 | 30 | 0 | 1 |
| `src/Files.Shared` | 31 | 23 | 2 | 0 | 6 |
| `src/Files.App.OpenDialog` | 11 | 9 | 1 | 0 | 1 |
| `src/Files.App.SaveDialog` | 13 | 0 | 0 | 0 | 13 |
| `src/Files.SourceGenerators` | 9 | 9 | 0 | 0 | 0 |
| `src/Files.App.Launcher` | 3 | 3 | 0 | 0 | 0 |
| `src/Files.App.BackgroundTasks` | 1 | 1 | 0 | 0 | 0 |
| `tests/Files.App.UITests` | 22 | 14 | 7 | 0 | 1 |
| `tests/Files.InteractionTests` | 10 | 7 | 3 | 0 | 0 |
| **Total** | **1391** | **1048** | **266** | **18** | **59** |

No file carries both identifiers (the script has a column for it; it is 0).

**The 18 files with another header** are all in `src/Files.App.Controls`: 9 in `BladeView`, 6 in `GridSplitter`, 3 in `AdaptiveGridView`. Each begins with `// Licensed to the .NET Foundation under one or more agreements.` and
`// The .NET Foundation licenses this file to you under the MIT license.` They are therefore not simply "Files" files, and they are not covered by the sentence "falls under the root licenses". The upstream notice file
has one section named `.NET Community Toolkit` (source `https://github.com/CommunityToolkit/dotnet`, copyright "© .NET Foundation and Contributors", `.github/NOTICE.md:166-174`), and the build references twelve
Community Toolkit packages (`Directory.Packages.props:9-20`).

**Where the 18 files come from (OBSERVED on 2026-11-13; open item L8).** They are copies, with changes, of controls of the **Windows Community Toolkit 7.x** (repository `CommunityToolkit/WindowsCommunityToolkit`):

* Upstream commit `273c947c9` (2025-02-09, "Code Quality: Upgrade dependencies", pull request 16741 on `files-community/Files`) moved the application from the package `CommunityToolkit.WinUI.UI.Controls` 7.1.2 to the
  8.2 packages, and in the same commit the three controls appeared as source in `src/Files.App.Controls`. Before it, `src/Files.App/Files.App.csproj` referenced that 7.1.2 package and listed its `.Layout` and `.Primitives`
  assemblies for the trimmer. Neither the commit message nor the pull request text mentions the origin; the link is the package change in that very commit and the comparison below.
* The 20 files of the three folders (the 18 above plus `BladeView.xaml` and `GridSplitter.xaml`, which have no header) correspond one to one, by name, with files of `CommunityToolkit/WindowsCommunityToolkit`:
  `Microsoft.Toolkit.Uwp.UI.Controls.Layout/BladeView` (10 files), `.../Layout/GridSplitter` (7) and `Microsoft.Toolkit.Uwp.UI.Controls.Primitives/AdaptiveGridView` (3).
  The current `CommunityToolkit/dotnet` (571 paths) and `CommunityToolkit/Windows` (1572 paths) contain no `BladeView` or `AdaptiveGridView` sources; the `GridSplitter` of `CommunityToolkit/Windows` is a different structure
  (five files, named `GridSplitter.Helpers.cs` and `GridSplitter.Properties.cs` among them, no `GripperHoverWrapper.cs`, no XAML file).
* After removing blank lines and surrounding white space, the share of identical lines (twice the matching lines divided by the sum of both line counts) is between 0.74 and 0.99 for 18 of the 20 files;
  `BladeView.xaml` reaches 0.56 and `BladeItem.cs` 0.29 (Files' version is about twice as long). That measures textual similarity; it does not prove who wrote what.
  The sources were fetched from branch `main` of `CommunityToolkit/WindowsCommunityToolkit` on 2026-11-13 with throwaway scripts that are not in the repository.
* The license in `.github/NOTICE.md` has the same copyright line and, word for word, the same body as the `License.md` of `CommunityToolkit/WindowsCommunityToolkit` and of `CommunityToolkit/dotnet` (the only difference
  is Markdown emphasis around "AS IS"). **But its heading and source link name `CommunityToolkit/dotnet`, which contains none of these controls.** The license text is present; the attribution names the wrong repository
  for these files. Whether that is enough is a question for L2. A FilenQ notice file must name the Windows Community Toolkit for them (L7).

**The 59 files without any header:** `src/Files.App` 34, `src/Files.App.SaveDialog` 13 (all of it), `src/Files.Shared` 6, `src/Files.App.Controls` 3, `src/Files.App.OpenDialog` 1, `src/Files.Storage` 1 and
`tests/Files.App.UITests` 1. The root carries two license files that are not scoped to paths (section 2). What follows is **not a legal analysis**: it is what `git log --follow` and a text search of the 59 files
(for "copyright", "license", "derived from", "adapted from", "based on", "taken from", "copied from", "source:", "github.com", "microsoft.com", "(c)" and "stackoverflow") show, on 2026-11-13.

| Files | What was found |
| :--- | :--- |
| 2: `BladeView/BladeView.xaml`, `GridSplitter/GridSplitter.xaml` (in `src/Files.App.Controls`) | belong to the toolkit-derived controls above |
| 14: `src/Files.App.SaveDialog` (13), `src/Files.App.OpenDialog/resource.h` | added by a Files contributor (`24433cf5d`, 2021-10-01; `10b069006`, 2024-04-17). both `resource.h` files say in their second line that Visual C++ generated them, and `framework.h`, `targetver.h`, `pch.h` and `dllmain.cpp` read like the Visual Studio ATL project template (generated comments, in Italian in the SaveDialog project). `UndefInterfaces.h` is described in its first line as "undocumented interfaces declarations & helpers"; **where those declarations come from was not determined** |
| 10: `src/Files.App/UserControls/FilePreviews` (nine `.xaml.cs`, one `.xaml`) | the preview controls, added in 2021 (`aedb51ab3`, `e3294201d`) and 2023 (`2163d646b`); eight of the `.xaml.cs` carry the Visual Studio item-template comment "The User Control item template is documented at https://go.microsoft.com/fwlink/?LinkId=234236" |
| 1: `src/Files.App/Utils/Shell/PreviewHandler.cs` | **credits an external project** in its code: `/// Credits: https://github.com/GeeLaw/PreviewHost/` (`PreviewHandler.cs:16`). See item L9 below |
| 32: the rest (`src/Files.App` 23, `src/Files.Shared` 6, `src/Files.Storage` 1, `tests/Files.App.UITests` 1, `src/Files.App.Controls/GlobalHelper.cs` 1) | git history shows Files contributors; no external credit in the text. `GlobalHelper.cs` was created as `Util.cs` in `26a1f7d8a` (2025-03-16) and renamed in `bd2f5f11d`; it has no counterpart in the toolkit folders |

A search of all tracked `*.cs`, `*.xaml`, `*.cpp`, `*.h`, `*.csproj` and `*.props` files under `src` and `tests` for attribution phrases ("credit", "adapted from", "based on code", "borrowed", "copied from", "taken from",
"ported from", "inspired by", "stackoverflow.com", "gist.github", "source: http") found exactly two external credits: `src/Files.App/Helpers/NaturalStringComparer.cs:6` (credits
`https://github.com/GihanSoft/NaturalStringComparer`; the upstream notice file has a section for it, `.github/NOTICE.md:645`) and `PreviewHandler.cs:16`. Code that was copied without saying so cannot be found this way.

Practical consequence for FilenQ: a change to one of the 266 MPL files keeps that file MPL-2.0, so changes to the core of `Files.App` are likely to touch MPL files.

## 4. Third-party packages of the upstream app (OBSERVED, declared metadata only)

Source: the full table `docs/generated/upstream-files-app-package-licenses.md`, produced by `scripts/ci/Get-PackageLicenses.ps1` from a real restore of `src/Files.App/Files.App.csproj`
(`dotnet restore ... -p:Platform=x64 -p:RuntimeIdentifiers=win-x64 -p:EnableWindowsTargeting=true` on macOS arm64, exit 0, SDK 10.0.404). It lists **70 packages (39 direct)**. The restore resolved
`net10.0-windows10.0.26100.0` and its `win-x64` target only; other RIDs may add runtime packs. The script reports what a package *declares*; it does not read license texts to decide anything, and it cannot see
code that a package vendors without declaring it.

| Declared as | Packages |
| :--- | ---: |
| SPDX expression (MIT 45, BSD-2-Clause 1, LGPL-2.1-only 1, MPL-1.1 1) | 48 |
| license file shipped in the package | 18 |
| deprecated license URL only | 2 |
| nothing | 2 |

The 22 without an SPDX expression, with what was found:

| Package | Declared | What it means here |
| :--- | :--- | :--- |
| 11 packages `Microsoft.WindowsAppSDK`, `.Base`, `.Foundation`, `.InteractiveExperiences`, `.WinUI`, `.Runtime`, `.AI`, `.ML`, `.DWrite`, `.Search`, `.Widgets`, plus `Microsoft.Windows.AI.MachineLearning` | `license.txt` whose first line is "MICROSOFT SOFTWARE LICENSE TERMS" | **Microsoft software license terms, not an open-source license.** Whether and how an app may redistribute these is governed by those terms, which were **not read in full**. `Microsoft.WindowsAppSDK.ML`, `.Widgets` and `Microsoft.Windows.AI.MachineLearning` are *direct* dependencies of `Files.App`; for a file manager their purpose is unclear and they are a candidate for a dependency review (size and license surface) |
| `Microsoft.Windows.SDK.BuildTools.MSIX`, `Microsoft.Windows.SDK.BuildTools` | `sdk_license.txt` (Microsoft software license terms) / URL `https://aka.ms/WinSDKLicenseURL` | build-time tools; not redistributed in the app. Terms not read |
| `LibGit2Sharp.NativeBinaries` | `libgit2\libgit2.license.txt` | **libgit2 is GPL version 2 only, with a linking exception** that allows linking the compiled library into other programs and distributing the combination "without any restriction coming from the use of this file" (read from the first 22 lines of the shipped file). The rest of the file, which may list bundled components, was not read |
| `SevenZipSharp` (direct) | nothing in a `license` element; the `copyright` element says "Markovtsev Vadim 2009, 2010, licensed under LGPLv3" | **LGPL-3.0 as stated in the nuspec text.** This is a package built by upstream and committed to the local feed (section 5) |
| `Microsoft.Graphics.Win2D` (direct) | URL only, pointing to a 2014 Microsoft EULA page | the package metadata names an EULA; the license of the Win2D source itself was not checked. Treat as unclear |
| `Microsoft.Web.WebView2` | `LICENSE.txt`, first line "Copyright (C) Microsoft Corporation. All rights reserved." | terms not read beyond the first line |
| `MessageFormat` (direct) | nothing declared | the nuspec names the repository `github.com/jeffijoe/messageformat.net`; its license cannot be verified from the package |
| `LibGit2Sharp` (direct), `Microsoft.Windows.CsWinRT` (direct), `OwlCore.Storage` | license files whose first line says MIT | MIT by the first line; the texts were not read in full |

Direct dependencies with a copyleft-style SPDX expression, declared in the package metadata:

| Package | Expression | Note |
| :--- | :--- | :--- |
| `TagLibSharp` 2.3.0 (direct, `Directory.Packages.props:42`) | LGPL-2.1-only | referenced as a separate NuGet assembly, but upstream publishes `Files.App` as a ReadyToRun *composite* (`docs/ARCHITECTURE.md`, section 1.1), which may change how the LGPL's relinking duty applies. Not yet assessed or planned |
| `UTF.Unknown` 2.8.0 (direct, `Directory.Packages.props:43`) | MPL-1.1 | file-level copyleft for that library's own files |
| `Markdig` 0.38.0 (transitive) | BSD-2-Clause | notice required |

## 5. Binaries and local feed tracked in the repository (OBSERVED)

* `src/Files.App/7z.dll` (x86), `src/Files.App/7z64.dll` (x64), `src/Files.App/7zArm64.dll` (arm64). Their PE version resources say `ProductName` "7-Zip", `CompanyName` "Igor Pavlov".
  **Provenance, OBSERVED on 2026-11-13:** each file is **byte-identical** to the `7z.dll` inside the official installer of one release, extracted with the official `7zz` of release 26.00:

  | Tracked file | Size | SHA-256 | Identical to `7z.dll` of | Declared version, PE time stamp |
  | :--- | ---: | :--- | :--- | :--- |
  | `src/Files.App/7z.dll` | 1,316,352 | `51075af59f6696d5dc5446ba39fabfd0022628cdcfa41c80e7cb66e3bf4ee55d` | `7z2501.exe` (7-Zip 25.01, 32-bit) | 25.01, 2025-08-03 06:00 UTC |
  | `src/Files.App/7z64.dll` | 1,908,736 | `bbd705e3b58ca7677c1e9e67473f166a6712da034dcb567d571fbb67507a443f` | `7z2600-x64.exe` (7-Zip 26.00) | 26.00, 2026-02-12 10:00 UTC |
  | `src/Files.App/7zArm64.dll` | 1,769,472 | `b5ac136ed5d8d1b67fe10c50b2a0c9cf6c01f9ccc3b082bc8411ac728f62d1de` | `7z2600-arm64.exe` (7-Zip 26.00) | 26.00, 2026-02-12 10:00 UTC |

  The three files therefore come from two different releases, a version mix that nothing in the repository documents. "Official" here means the release assets of the GitHub project `ip7z/7zip` (the address
  `www.7-zip.org/a/...` redirects there), downloaded over HTTPS and checked against the SHA-256 digests that GitHub publishes for them. That proves the files are the published ones, not that the publisher's
  account is authentic; the installers' Authenticode signatures were not examined. The comparison was done with throwaway scripts that are not in the repository.
* **The license text that goes with those binaries** (`License.txt` inside the installers; identical in 25.01 and 26.00 except for the copyright years): for `7z.dll` the "GNU LGPL" (version 2.1 or later) for most of
  the code; the "GNU LGPL" with the "unRAR license restriction" for some code; the "BSD 3-clause License" for the LZFSE decoder (derived from Apple code) and the ZSTD decoder (written with Facebook's decoder as
  reference), copyright Apple, Facebook and Igor Pavlov; the "BSD 2-clause License" for the XXH64 code (derived from Yann Collet's code), copyright Yann Collet and Igor Pavlov. It states: "Redistributions in binary
  form must reproduce related license information from this file." The unRAR restriction forbids using that code to re-create the RAR compression algorithm.
  **Upstream's notice file covers less than that**: `.github/NOTICE.md` (the 7-Zip section is lines 7 to 105) says "Copyright (C) 1999-2022", names LGPL, LGPL with the unRAR restriction and BSD 3-clause for LZFSE only,
  and contains neither the ZSTD component nor the BSD 2-clause license for XXH64. A FilenQ distribution must reproduce the text from the installers, not this section.
* `src/Files.App/Assets/Libraries/` is a committed local NuGet feed holding `LibGit2Sharp.0.999.32.nupkg`, `LibGit2Sharp.NativeBinaries.2.0.999.324.nupkg`, `SevenZipSharp.1.0.3.nupkg` and `Microsoft.UI.winmd`.
  Licenses of the first three are in section 4. The license of `Microsoft.UI.winmd` (Windows App SDK metadata) was not checked.

## 6. The upstream notice file is stale (OBSERVED)

`.github/NOTICE.md` lists LiteDB (`.github/NOTICE.md:106`), which no build file in the repository references, and its 7-Zip section is older than the binaries it covers (section 5). It does not mention six direct dependencies that are referenced in `Directory.Packages.props`:
`MessageFormat` (`:24`), `OwlCore.Storage` (`:31`), `Sentry` (`:32`), `Microsoft.Graphics.Win2D` (`:41`), `TagLibSharp` (`:42`) and `UTF.Unknown` (`:43`). It also has no section for `GeeLaw/PreviewHost`, which `src/Files.App/Utils/Shell/PreviewHandler.cs:16` credits (item L9), and its `.NET Community Toolkit` section names a repository that does not contain the three vendored controls (section 3). A FilenQ distribution must not reuse it as its notice file.

## 7. FilenQ's own dependencies (OBSERVED)

Generated with the same script from the restored `obj/project.assets.json` of each project under `filenq/` (restored with the NuGet cache of the developer machine). All 20 distinct packages declare an SPDX expression:
19 MIT and 1 `PostgreSQL` (Npgsql). The text of that license was not read.

Packages in the closure of the two libraries that would ship (`filenq/src/FilenQ.Connections`, `filenq/src/FilenQ.Sql.PostgreSql`): 

| Package | Version | Declared | Direct |
| :--- | :--- | :--- | :-: |
| `SSH.NET` | 2026.0.0 | MIT | yes |
| `BouncyCastle.Cryptography` | 2.7.0 | MIT | transitive |
| `Npgsql` | 10.0.3 | PostgreSQL | yes |
| `Microsoft.Extensions.Logging.Abstractions` | 11.0.0 | MIT | yes |
| `Microsoft.Extensions.DependencyInjection.Abstractions` | 11.0.0 | MIT | transitive |
| `System.Diagnostics.DiagnosticSource` | 11.0.0 | MIT | transitive |
| `Microsoft.NET.ILLink.Tasks` | 10.0.15 | MIT | yes; a build-time analyzer, not shipped |

Test and spike closures add 13 packages, all MIT: `MSTest.*` and `Microsoft.Testing.*` (4.5.3 and 2.5.3), `Microsoft.TestPlatform.ObjectModel`, `FluentFTP` 55.1.0 (characterization tests only, never shipped),
and the NativeAOT compiler packages (`Microsoft.DotNet.ILCompiler`, `runtime.osx-arm64.Microsoft.DotNet.ILCompiler`). The test closure contains two telemetry packages, `Microsoft.ApplicationInsights` and
`Microsoft.Testing.Extensions.Telemetry`; they are test-only, and `scripts/dev/env.sh` sets the opt-out variables (`TESTINGPLATFORM_TELEMETRY_OPTOUT`, `DOTNET_CLI_TELEMETRY_OPTOUT`). Whether that opt-out is
honoured by every package was not tested.

The central versions are in `filenq/Directory.Packages.props`. To regenerate any table: `pwsh scripts/ci/Get-PackageLicenses.ps1 -AssetsFile <project>/obj/project.assets.json`.

## 8. Names, branding and trademarks

* The tree carries upstream's identity: `src/Files.App/Package.appxmanifest:18-25` has publisher `CN=Files`, display name "Files - Dev" and publisher display name "Yair A", and the update catalog names
  `files.community` and `cdn.files.community` (see `docs/ARCHITECTURE.md`, section 1.6). Icons and strings under `src/Files.App` are Files branding.
* No trademark or brand-usage policy was found in the repository's Markdown files (searched for "trademark", "brand guidelines", "logo"). **Whether "Files" is protected, and what the Files Community permits for a
  derived product, is UNVERIFIED** and must be settled with upstream before any distribution.
* **No trademark search was performed for "FilenQ"** (the owner's macOS app is filenq.app). That is a task for the owner.
* Before any distribution beyond the owner's own machines: replace the package identity, publisher, display names and icons; remove or replace the update endpoints and any `files.community` references;
  keep the upstream license and copyright notices; generate a notice file from section 4 and section 7 data.

## 9. Open items

| # | Item | Who |
| :-: | :--- | :--- |
| L1 | choose the license for FilenQ-authored files | owner |
| L2 | legal review, in particular LGPL / MPL / GPL-with-exception duties and the Microsoft software license terms | owner |
| L3 | identify the exact 7-Zip releases behind the three DLLs and compare them with official files | agent; **done** (section 5): 25.01 for x86, 26.00 for x64 and arm64, byte-identical. Open: whether a version mix is intended, and Authenticode signatures of the installers |
| L4 | read the full Microsoft license texts and the WebView2 / libgit2 files | agent, then legal |
| L5 | script the header statistics (section 3) so the numbers stop depending on a one-off snippet | agent; **done**: `scripts/ci/Get-LicenseHeaderStats.ps1` |
| L6 | replace branding before distribution (section 8) | agent after owner's decision on the name |
| L7 | generate a third-party notice file that is correct for what is actually shipped | agent |
| L8 | find where the 18 files with a .NET Foundation header (section 3) come from and whether `.github/NOTICE.md` covers them; add the attribution if it does not | agent; **research done** (section 3): Windows Community Toolkit 7.x; the notice has the right license text but names another repository. Open: the owner's and legal's view on sufficiency (L2), and the attribution in the FilenQ notice file (L7) |
| L9 | `src/Files.App/Utils/Shell/PreviewHandler.cs` credits `https://github.com/GeeLaw/PreviewHost/` (MIT, "Copyright 2018 by Gee Law" in the project's `LICENSE.md`, read on 2026-11-13), which the upstream notice file does not list. How much of that project the file contains was not assessed. The MIT text asks for its notice in "all copies or substantial portions"; the file is the precedent for hosting native windows that FilenQ's RDP work may build on | agent for the comparison, owner and legal for the decision; the cheap safe default is to carry the notice in FilenQ's notice file (L7) |
