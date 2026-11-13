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

## 3. License headers in the adopted source (OBSERVED; ad-hoc count, to be scripted)

Method: all tracked `*.cs`, `*.xaml`, `*.cpp` and `*.h` files under `src` and `tests` (`git ls-files`); a file counts as MIT if one of its first 15 lines contains
`Licensed under the MIT License`, as MPL if it contains `SPDX-License-Identifier: MPL-2.0`. The counting was done with a one-off Python snippet that is not committed; making it a script
is on `docs/NEXT_TASK.md`. An earlier count in a working note gave 1383 files, so treat the numbers as indicative until scripted.

| Directory | MIT header | MPL-2.0 header | no header |
| :--- | ---: | ---: | ---: |
| `src/Files.App` | 758 | 201 | 34 |
| `src/Files.App.Controls` | 103 | 20 | 21 |
| `src/Files.App.Server` | 78 | 2 | 0 |
| `src/Files.Storage` | 43 | 30 | 1 |
| `src/Files.Shared` | 23 | 2 | 6 |
| `src/Files.App.OpenDialog` | 9 | 1 | 1 |
| `src/Files.App.SaveDialog` | 0 | 0 | 13 |
| `src/Files.SourceGenerators` | 9 | 0 | 0 |
| `src/Files.App.Launcher`, `src/Files.App.BackgroundTasks` | 4 | 0 | 0 |
| `tests/*` | 21 | 10 | 1 |
| **Total (1391 files)** | **1048** | **266** | **77** |

No file carries both identifiers. The 77 files without a header (13 of them are all of `src/Files.App.SaveDialog`) fall under whatever the root licenses say; their status was **not analysed**.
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

* `src/Files.App/7z.dll` (x86), `src/Files.App/7z64.dll` (x64), `src/Files.App/7zArm64.dll` (arm64). Their PE version resources say `ProductName` "7-Zip", `CompanyName` "Igor Pavlov". The x86 file says
  "Copyright (c) 1999-2025", the other two "1999-2026", so **they come from different 7-Zip releases**. Their provenance is not documented anywhere in the repository, and nobody compared them with official release files
  (**UNVERIFIED**). Upstream's notice file describes 7-Zip as GNU LGPL, with an "unRAR license restriction" for some code and a BSD 3-clause license for some code, and asks that binary redistributions
  reproduce the license information (`.github/NOTICE.md:19-29`, `:86`); that text says "Copyright (C) 1999-2022", **older than all three binaries**.
* `src/Files.App/Assets/Libraries/` is a committed local NuGet feed holding `LibGit2Sharp.0.999.32.nupkg`, `LibGit2Sharp.NativeBinaries.2.0.999.324.nupkg`, `SevenZipSharp.1.0.3.nupkg` and `Microsoft.UI.winmd`.
  Licenses of the first three are in section 4. The license of `Microsoft.UI.winmd` (Windows App SDK metadata) was not checked.

## 6. The upstream notice file is stale (OBSERVED)

`.github/NOTICE.md` lists LiteDB (`.github/NOTICE.md:106`), which no build file in the repository references. It does not mention six direct dependencies that are referenced in `Directory.Packages.props`:
`MessageFormat` (`:24`), `OwlCore.Storage` (`:31`), `Sentry` (`:32`), `Microsoft.Graphics.Win2D` (`:41`), `TagLibSharp` (`:42`) and `UTF.Unknown` (`:43`). A FilenQ distribution must not reuse it as its notice file.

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
| L3 | identify the exact 7-Zip releases behind the three DLLs and compare them with official files | agent (needs network) |
| L4 | read the full Microsoft license texts and the WebView2 / libgit2 files | agent, then legal |
| L5 | script the header statistics (section 3) so the numbers stop depending on a one-off snippet | agent |
| L6 | replace branding before distribution (section 8) | agent after owner's decision on the name |
| L7 | generate a third-party notice file that is correct for what is actually shipped | agent |
