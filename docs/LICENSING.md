# Licensing

Last updated: 2026-11-30 (milestone M0, in progress).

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

**The repository is public since 2026-11-29 (OWNER DECISION, recorded; no legal review has happened).** The owner chose a new **public** repository on the personal account,
`dracekmracek/filenq-workspace` (the GitHub-hosted Windows build was the way to get a Windows package from a Mac; public repositories have no minute limit for standard runners).
What that means, as facts and flags:

* **OBSERVED:** the repository holds upstream's source with its notices (`LICENSE-MIT`, `LICENSE-MPL`, `.github/NOTICE.md`) unchanged, and FilenQ's files with the header above. It has **no `LICENSE` file for the FilenQ-authored files and no `README.md`**,
  so no license is granted for them beyond what copyright law and the upstream licenses of the files they modify allow. Anyone can read and fork it, and a fork of a public repository is allowed by GitHub's terms.
* **OBSERVED:** the CI artifacts of a public repository can be downloaded by any signed-in GitHub user while they last (14 days for the tester package, 7 for the logs). The tester package holds the compiled app with
  its third-party components (section 4: LGPL, GPL with exception, MPL-1.1), so publishing it is the kind of distribution that the paragraph at the top asks to review first. **UNVERIFIED:** whether the notices of the package are enough.
  If that is not acceptable, the repository can be made private again in its settings (the runs then use the minutes of the account's plan) and the artifacts deleted; nothing in the code depends on the visibility.
* **OBSERVED:** the commit e-mail address of the history (`lukeadam3@gmail.com`) is visible in the public history; a scan of every reachable blob for token and key patterns found nothing (2026-11-29, only object ids were printed).
* **OWNER DECISION still open:** the license of the FilenQ-authored files and the name of the product (section 1). Until then the repository should not be advertised or given a README that suggests otherwise.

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
| 11 packages `Microsoft.WindowsAppSDK`, `.Base`, `.Foundation`, `.InteractiveExperiences`, `.WinUI`, `.Runtime`, `.AI`, `.ML`, `.DWrite`, `.Search`, `.Widgets`, plus `Microsoft.Windows.AI.MachineLearning` | `license.txt` whose first line is "MICROSOFT SOFTWARE LICENSE TERMS" | **Microsoft software license terms, not an open-source license.** Read in full on 2026-11-13; the clauses that matter for redistribution are summarized in section 4.1. `Microsoft.WindowsAppSDK.ML`, `.Widgets` and `Microsoft.Windows.AI.MachineLearning` are direct references of `Files.App`, but with `ExcludeAssets="all"` (`src/Files.App/Files.App.csproj:156-158`), so their files should not reach the app; this was read from the project file and **not checked in a built package** |
| `Microsoft.Windows.SDK.BuildTools.MSIX`, `Microsoft.Windows.SDK.BuildTools` | `sdk_license.txt` (Microsoft software license terms) / URL `https://aka.ms/WinSDKLicenseURL` | build-time tools, which the build restores and uses; they are not meant to be part of the app (not checked in a built package). **Read in full on 2026-11-13:** the MSIX package's `sdk_license.txt` (33,483 bytes, sha256 prefix `a7a5c7e7ff998558`) and the document that the other package's URL redirected to (`sdk_license.rtf` on `download.microsoft.com`, sha256 prefix `dd07eb178e00c6bb`; what a URL serves can change) are the same text word for word, apart from list markers and link formatting (a program compared them): the "Microsoft Software License Terms, Microsoft Windows Software Development Kit (SDK) for Windows 10", whose last line gives the identifier `WIN10SDK.RTM.AUG_2018_en-US`. Clause 1(a) allows use "to design, develop and test your programs that run on a Microsoft operating system", and the build-services clause allows installing the software on build machines or servers "solely for the purpose of" compiling, building, verifying and archiving your programs (the clause lists two further purposes). The text also defines "Distributable Code" (files named in REDIST.TXT lists) with requirements of the same kind as the Windows App SDK's: significant primary functionality, protective end-user terms, indemnity of Microsoft; whether any such file ends up in a build was not checked. The MSIX package's `NOTICE.txt` lists one third-party component, Newtonsoft.Json 13.0.3 (MIT) |
| `LibGit2Sharp.NativeBinaries` | `libgit2\libgit2.license.txt` | **libgit2 is GPL version 2 only, with a linking exception** that allows linking the compiled library into other programs and distributing the combination "without any restriction coming from the use of this file" (lines 1 to 22 of the shipped file). **The whole file (1483 lines) was read on 2026-11-13**: after the GPL text it reproduces the licenses of 17 bundled components: zlib, Clar (ISC), PCRE2 (BSD with its own notes), the winhttp definition files (**LGPL-2.1**), SHA-1 collision detection (MIT), wildmatch (BSD), OpenSSL headers (OpenSSL and SSLeay licenses), xoroshiro256** (public domain), RFC 6234 (IETF Trust BSD), an Android function (BSD), ntlmclient (MIT), Team Explorer Everywhere (Microsoft), LLVM (University of Illinois), Unicode Inc., sheredom/utf8.h (public domain), RFC 1320 (RSA Data Security) and llhttp (MIT). A distribution of that native library must carry the file whole |
| `SevenZipSharp` (direct) | nothing in a `license` element; the `copyright` element says "Markovtsev Vadim 2009, 2010, licensed under LGPLv3" | **LGPL-3.0, as the nuspec text says and as the source named by upstream confirms.** This is a package built by upstream and committed to the local feed (section 5). Its nuspec names the commit `9725bda53e1ee018b39a51c268a90c4905915926` and no URL. Upstream's About page links `files-community/SevenZipSharp` (`src/Files.App/ViewModels/Settings/AboutViewModel.cs:68`), and that commit exists there ("Enabled AOT", 2026-08-18). Its `license` file is the unmodified GNU LGPL-3.0 text (165 lines, 7,651 bytes, sha256 prefix `da7eabb7bafdf7d3`), **read in full on 2026-11-13**. Its readme calls the project a fork of squid-box's fork of tomap's fork of the original CodePlex project, which it describes as "released under LGPL v3.0", and lists its changes. The committed package holds only `lib/net10.0/SevenZipSharp.dll` (212,480 bytes) and the nuspec: **no license text and no source**. The DLL was not rebuilt from that commit and not decompiled; no resource name ending in `.sfx` appears among its strings (two strings mention SFX: `SFX_SCAN_LENGTH` and `SevenZipSfxValidationException`), so no embedded self-extractor module of the original project is evident. The duties are in section 4.2 |
| `Microsoft.Graphics.Win2D` 1.4.0 (direct) | URL only (`http://www.microsoft.com/web/webpi/eula/eula_win2d_10012014.htm`), and the nuspec requires license acceptance | on 2026-11-13 that address redirected to an unrelated Microsoft Learn page, so **the EULA that the package names cannot be read**. The source repository `microsoft/Win2D` carries an MIT license ("Copyright (c) Microsoft Corporation", `LICENSE.txt` on its default branch; GitHub's detector calls it "Other"). Which of the two governs the binary package is **unresolved** |
| `Microsoft.Web.WebView2` 1.0.3719.77 | `LICENSE.txt` | read in full: a three-clause BSD-style license (copyright Microsoft Corporation; source and binary redistributions keep the notice; no endorsement with Microsoft's name). The package's `NOTICE.txt` (3,894 bytes) lists third-party material. The WebView2 *runtime* is a separate Microsoft product that this file does not cover; its terms were not read |
| `MessageFormat` (direct) | nothing declared | the nuspec names the repository `github.com/jeffijoe/messageformat.net`; that repository's `LICENSE` is MIT, "Copyright (c) 2014 Jeff Hansen" (GitHub API, 2026-11-13). This is the repository's license, not something the package declares |
| `LibGit2Sharp` (direct), `Microsoft.Windows.CsWinRT` (direct), `OwlCore.Storage` | license files whose first line says MIT | read in full: each body equals the standard MIT text; copyright "LibGit2Sharp contributors", "Microsoft Corporation" and "2022 Arlo Godfrey" |

### 4.1 The Windows App SDK license terms (read in full on 2026-11-13; not legal advice)

The ten `Microsoft.WindowsAppSDK*` 2.6.5 packages of the restore carry one identical text (`license.txt`, 12,637 bytes, sha256 prefix `5b11e6347756e40f`). `Microsoft.WindowsAppSDK.ML` and
`Microsoft.Windows.AI.MachineLearning` carry the same text plus a clause 1(d) on "Third Party Materials" (open-source or proprietary components with their own licenses; the second package ships a
331 KB `ThirdPartyNotices.txt`); a word-level comparison found no other difference. What the text says, by clause:

| Clause | Content |
| :--- | :--- |
| 1(a) | install and use any number of copies "to develop and test your applications, solely for use on Windows" |
| 2(a) | the software may collect data and send it to Microsoft; many but not all scenarios can be switched off; where an app uses features that collect data from its users, the app's author must give users notice and comply with the law |
| 3(a)(i) | files that the Windows App SDK NuGet package places next to the application are redistributable, for framework-dependent and self-contained deployment |
| 3(b) | for code that is distributed: the application must add "significant primary functionality" to it; distributors and end users must agree to terms that protect that code and Microsoft "at least as much as this agreement"; the distributing party must **indemnify, defend and hold harmless Microsoft** against claims related to the distribution or use of the application, except claims based solely on unmodified distributable code |
| 3(c) | no use of Microsoft's trademarks that suggests endorsement; no license on the distributable code that would force disclosure or modification rights |
| 4 | no working around technical limitations, no reverse engineering (except as open-source terms require), no removal of Microsoft's notices, no sharing or publishing of the software other than distributable code |
| 8, 10 | for United States customers: binding individual arbitration and a class action waiver; courts of King County, Washington |

What follows for a FilenQ distribution (a reading, for item L2): end users must be given terms that protect the Microsoft code (3(b)), the distributing party takes on an indemnity (3(b)), and the app must say
what data its features collect (2(a)). Upstream's own end-user terms were not looked for.

Direct dependencies with a copyleft-style SPDX expression, declared in the package metadata:

| Package | Expression | Note |
| :--- | :--- | :--- |
| `TagLibSharp` 2.3.0 (direct, `Directory.Packages.props:42`) | LGPL-2.1-only | referenced as a separate NuGet assembly, but upstream publishes `Files.App` as a ReadyToRun *composite* (`docs/ARCHITECTURE.md`, section 1.1), which may change how the LGPL's relinking duty applies. **The LGPL-2.1 text and the library's file headers were read on 2026-11-13 (section 4.3).** Not yet assessed against a build or planned |
| `UTF.Unknown` 2.8.0 (direct, `Directory.Packages.props:43`) | MPL-1.1 (package metadata) | file-level copyleft for that library's own files. **The MPL-1.1 text and the library's file headers were read on 2026-11-13 (section 4.3):** most files also offer the GPL-2.0 or the LGPL-2.1 as an alternative |
| `Markdig` 0.38.0 (transitive) | BSD-2-Clause | notice required |

### 4.2 The LGPL-3.0 clauses for a combined work (the text was read in full on 2026-11-13; not legal advice)

`SevenZipSharp` is linked into `Files.App` as a library, so a distribution of the application is a "Combined Work" in the text's terms. What clause 4 of the LGPL-3.0 asks for when a Combined Work is conveyed:

| Clause | Content |
| :--- | :--- |
| 4 (opening) | the Combined Work may be conveyed "under terms of your choice that, taken together, effectively do not restrict modification of the portions of the Library contained in the Combined Work and reverse engineering for debugging such modifications" |
| 4(a), 4(b) | prominent notice with each copy that the Library is used in it and that the Library and its use are covered by the license; a copy of the GNU GPL and of the LGPL text goes with the Combined Work |
| 4(c) | if the Combined Work displays copyright notices during execution, the Library's copyright notice is among them, with a reference directing the user to the copies of the GPL and LGPL texts |
| 4(d) | either (0) convey the Minimal Corresponding Source under the LGPL and the Corresponding Application Code in a form that lets the user recombine or relink the Application with a modified Library, or (1) use "a suitable shared library mechanism": one that uses at run time a copy of the Library already present on the user's computer and works with a modified, interface-compatible version |
| 4(e) | Installation Information, only if section 6 of the GNU GPL would require it and only as far as needed to run a modified Combined Work (the GPL-3.0 text was not part of what was read; it is understood to concern consumer "User Products") |

What follows for a FilenQ distribution (a reading, for item L2; none of it has been assessed against a build):

* The notice and both license texts must travel with every copy (4(a), 4(b)). The application's own about or notice screen should carry the Library's copyright line and point to them (4(c)). Upstream's About page links the project (`src/Files.App/ViewModels/Settings/AboutViewModel.cs:68`); whether that satisfies 4(c) is not assessed.
* 4(d) is the open design question. Upstream publishes `Files.App` as a ReadyToRun composite (`docs/ARCHITECTURE.md`, section 1.1); whether a user could replace `SevenZipSharp.dll` with a modified, interface-compatible one, which 4(d)(1) needs, in such a build was not tested. The same question applies to `TagLibSharp` (LGPL-2.1-only; its text is read in section 4.3).
* End-user terms must not forbid modifying the Library or reverse engineering it to debug a modification, while the Windows App SDK terms require end users to accept terms that protect Microsoft's code and forbid reverse engineering of it (section 4.1, clauses 3(b) and 4). The two can only be reconciled by scoping each restriction to its own component. Microsoft's own build-tools package does that: its `NOTICE.txt` says "Notwithstanding any other terms, you may reverse engineer this software to the extent required to debug changes to any libraries licensed under the GNU Lesser General Public License."

### 4.3 TagLibSharp (LGPL-2.1) and UTF.Unknown (MPL-1.1): the texts and the sources (read on 2026-11-13; not legal advice)

Both packages were downloaded from nuget.org. The license texts and the file headers were read from the source repositories.

| | `TagLibSharp` 2.3.0 | `UTF.Unknown` 2.8.0 |
| :--- | :--- | :--- |
| In the package | `lib/net462` and `lib/netstandard2.0`, each with a `TagLibSharp.dll` (500,224 bytes; the two differ), a `.pdb` and an `.xml`. **No license text and no README** | `lib/net8.0`, `lib/net9.0`, `lib/net10.0` (`UtfUnknown.dll`, 256,512 bytes each) and `lib/netstandard2.0` (256,000 bytes), `.xml` files, `README.md` (8,552 bytes), `logo.png`. **No license text file** |
| Source state read | `mono/taglib-sharp`, tag `TaglibSharp-2.3.0.0`, commit `b5ae84f2e84087bf160bb0471420200dd2b5d809`. The nuspec names the repository but no commit: the tag was chosen by the version number, and the package's assemblies were not compared with a build of it | `CharsetDetector/UTF-unknown`, the commit `4654fbf0cdb47705e74a2c74bae20d486eb23fa8` that the nuspec names. The package's `README.md` is byte-identical to the repository's at that commit |
| License text | `COPYING`: GNU Lesser General Public License version 2.1, February 1999 (26,432 bytes, sha256 prefix `6095e9ffa777dd22`), read from the preamble through section 16 | `MPL-1.1.txt` from the repository's `license` folder (25,755 bytes, 470 lines, sha256 prefix `53692a2ed6c6a2c6`), read in full. The folder also holds a GPL-2.0 and an LGPL-2.1 text, which were not read |
| Headers of the `.cs` files of the library project | 251 files. **237 name "version 2.1" of the LGPL**: 233 without a "later version" option and 4 with one (`UrlBox.cs` and `TextBox.cs` under `Mpeg4/Boxes`, `IIMReader.cs` and `IIMTag.cs` under `IIM`). **9 carry an MIT permission notice** (`ICodec.cs`, `ReadOnlyByteVector.cs`, the four `NonContainer` files `File.cs`, `Tag.cs`, `StartTag.cs` and `EndTag.cs`, and the ID3v2 frames `PopularimeterFrame.cs`, `PlayCountFrame.cs` and `MusicCdIdentifierFrame.cs`). 5 carry no header (the ID3v2 event, chapter and table-of-contents files). The README says "released under the LGPL" | 177 files. **152 carry the Mozilla "MPL 1.1/GPL 2.0/LGPL 2.1" license block**, which ends: "If you do not delete the provisions above, a recipient may use your version of this file under the terms of any one of the MPL, the GPL or the LGPL". 25 carry no header: the Chinese, Japanese and Korean state-machine models and analysers, two UCS-2 models, the German IBM850 model, and `InputState.cs`, `ProbingState.cs`, `DetectionDetail.cs` and `DetectionResult.cs`. The README's License section gives the same three-way choice for the library as a whole |

**What the LGPL-2.1 asks of a distribution that contains `TagLibSharp`:**

| Section | Content |
| :--- | :--- |
| 5 | a "work that uses the Library" is outside the License in isolation, but "linking a 'work that uses the Library' with the Library creates an executable that is a derivative of the Library (because it contains portions of the Library)", and such an executable falls under section 6. Whether object code that uses only a library's header-file material is derived "is not precisely defined by law" |
| 6 (opening) | the combined work may be distributed "under terms of your choice, provided that the terms permit modification of the work for the customer's own use and reverse engineering for debugging such modifications" |
| 6 (notices) | prominent notice with each copy that the Library is used in it and covered by the License; a copy of the License; if the work displays copyright notices during execution, the Library's copyright notice among them, with a reference directing the user to the copy of the License |
| 6(a) to 6(e) | one of: (a) the Library's complete source with the changes used and, for an executable linked with the Library, the "work that uses the Library" as object code or source "so that the user can modify the Library and then relink"; (b) "a suitable shared library mechanism", meaning one that "uses at run time a copy of the library already present on the user's computer system, rather than copying library functions into the executable" and works with a modified, interface-compatible copy the user installs; (c) a written offer, valid for at least three years, for the materials of (a) at no more than the cost of distribution; (d) equivalent access to the materials from a designated place; (e) a check that the user already has them |
| 6 (closing) | the materials to be distributed need not include anything "normally distributed (in either source or binary form) with the major components (compiler, kernel, and so on) of the operating system", unless that component itself accompanies the executable. "It may happen that this requirement contradicts the license restrictions of other proprietary libraries that do not normally accompany the operating system. Such a contradiction means you cannot use both them and the Library together in an executable that you distribute." |
| 8, 10 | any other copying, modifying, sublicensing, linking or distributing is void and ends the licensee's rights; no further restrictions may be put on recipients' exercise of the rights |
| 2 | only if the Library were modified: the modified work must itself be a library, the changed files carry notices of the change and its date, and the whole is licensed at no charge under the License |

**What the MPL-1.1 asks of a distribution that contains `UTF.Unknown`:**

| Section | Content |
| :--- | :--- |
| 1.3, 1.5, 1.7 | "Covered Code" is the Original Code, Modifications and their combination; an "Executable" is Covered Code in any form other than Source Code; a "Larger Work" combines Covered Code "with code not governed by the terms of this License" |
| 3.1 | the Source Code version may be distributed only under the License (or a later version), with a copy of the License with every copy of the Source Code, and no terms that alter or restrict the recipients' rights in it |
| 3.2, 3.3 | only for **Modifications that the distributor creates or contributes**: they must be available in Source Code form to every recipient of an Executable, for at least twelve months (or six months after a later version), with a file that documents the changes and a statement that they derive from the Initial Developer's Original Code, naming the Initial Developer |
| 3.4 | duties of a Contributor: a `LEGAL` file when third-party intellectual property claims are known, and a representation that the Modifications are the Contributor's own creation or sufficiently licensed |
| 3.5 | the Exhibit A notice in each Source Code file; the License copied "in any documentation for the Source Code where You describe recipients' rights or ownership rights relating to Covered Code" |
| 3.6 | Covered Code may be distributed in Executable form "only if the requirements of Section 3.1-3.5 have been met for that Covered Code, and if You include a notice stating that the Source Code version of the Covered Code is available under the terms of this License, including a description of how and where You have fulfilled the obligations of Section 3.2". The notice must be conspicuous "in any notice in an Executable version, related documentation or collateral in which You describe recipients' rights relating to the Covered Code". The Executable may be under a license of the distributor's choice if that license "does not attempt to limit or alter the recipient's rights in the Source Code version"; terms that differ from the MPL must be made "absolutely clear" as offered by the distributor alone, and the distributor agrees to indemnify the Initial Developer and every Contributor for liability arising from those terms |
| 3.7 | a Larger Work may be distributed "as a single product", and "You must make sure the requirements of this License are fulfilled for the Covered Code" |
| 8.1, 8.2 | the License ends automatically for a breach not cured within 30 days of becoming aware of it; patent-litigation retaliation against an Initial Developer or Contributor |
| 13 | the Initial Developer may designate code "Multiple-Licensed", so that the user chooses among the alternative licenses named in the Exhibit A notice of the file (as the 152 headed files do) |

What follows for a FilenQ distribution (a reading, for item L2; none of it has been assessed against a build):

* **`TagLibSharp`, license text and notices.** The package ships no license text, so the distribution must add the LGPL-2.1 text, the notice that the Library is used and covered by it, and, if the application shows copyright notices at run time, the Library's own among them (section 6, notices). The nine files with an MIT permission notice add the condition that the copyright and permission notice be included "in all copies or substantial portions of the Software", which a notice file covers.
* **`TagLibSharp`, relinking.** Section 6(b) describes a library that stays a separate file the user can replace; 6(a) describes the materials needed to relink. A published folder with a separate `TagLibSharp.dll` has the shape of 6(b), while upstream's ReadyToRun composite build compiles the Library's code into one image (`docs/ARCHITECTURE.md`, section 1.1). Which one a FilenQ build produces, and whether a replaced `TagLibSharp.dll` is then used, was not tested. It is the same open question as clause 4(d) of the LGPL-3.0 in section 4.2.
* **`TagLibSharp`, the closing paragraph of section 6.** Its sentence about "other proprietary libraries that do not normally accompany the operating system" is the sharpest point of this section: if the Windows App SDK terms (section 4.1, clauses 3(b) and 4) and the LGPL's required end-user terms cannot be scoped each to its own component, the text says the two cannot be distributed together in one executable. Microsoft's own build-tools package shows one way to scope them (section 4.2, last bullet). No reading of this was found for upstream Files, which ships both; it is part of item L2 and could decide whether `TagLibSharp` stays.
* **`UTF.Unknown`, an unmodified library.** FilenQ creates no Modification of it, so 3.2 to 3.4 have nothing to attach to. What remains is the notice of 3.6 (the source is available under the MPL-1.1, and where: the commit that the package metadata names is the natural place) with the license text next to wherever the application describes the recipients' rights, and the sentence that FilenQ's own terms are offered by FilenQ alone. The MPL-1.1 text has no relinking or replacement clause, so the composite-image question of section 4.2 does not arise for this library.
* **`UTF.Unknown`, a patched library.** A patch to its files would be a Modification: 3.2 (publish the modified files under the MPL-1.1), 3.3 (a change log and the Initial Developer's name) and 3.5 (the Exhibit A notice in each file) apply from then on.
* **`UTF.Unknown`, the choice of license.** A recipient of the 152 headed files may use them under the MPL-1.1, the GPL-2.0 or later, or the LGPL-2.1 or later. The GPL does not fit a combination with code under other terms; the LGPL option brings the duties of the first table; the package metadata names only the MPL-1.1, which has the lighter duties for an unmodified binary. The 25 files without a header do not say which license they carry, while the README states the three-way choice for the library as a whole. Which license FilenQ relies on has to be written down once (item L2).
* **Not read here:** the GPL-2.0 and LGPL-2.1 texts that sit next to the MPL text in the `UTF.Unknown` repository, and the test data and examples of both repositories, which neither package contains.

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

Generated with the same script from the restored `obj/project.assets.json` of each project under `filenq/` (restored with the NuGet cache of the developer machine). All 22 distinct packages declare an SPDX expression (counted on 2026-11-13; the packages that came with the local terminal are in the paragraph after the table):
21 MIT and 1 `PostgreSQL` (Npgsql). **The PostgreSQL license was read on 2026-11-13** as it stands in the `LICENSE` file of `npgsql/npgsql` at the commit that the package's nuspec names (`d3768398c17877b3a916c3c4d87e8e11698991fc`; 903 bytes, sha256 prefix `2e1d9cc6ed4eb7fe`; first line "Copyright (c) 2002-2025, Npgsql"). It grants permission to use, copy, modify and distribute the software and its documentation for any purpose, without fee and without a written agreement, "provided that the above copyright notice and this paragraph and the following two paragraphs appear in all copies"; the two paragraphs disclaim liability for damages and all warranties. The package itself contains no license text (it declares the SPDX expression and a copyright element, "Copyright 2025 © The Npgsql Development Team", which is worded differently from the file's line), so a notice file must carry the text from the repository.

Packages in the closure of the libraries that would ship (`filenq/src/FilenQ.Connections`, `filenq/src/FilenQ.Sql.PostgreSql` and, since 2026-11-24, `filenq/src/FilenQ.Ftp`):

| Package | Version | Declared | Direct |
| :--- | :--- | :--- | :-: |
| `SSH.NET` | 2026.0.0 | MIT | yes |
| `BouncyCastle.Cryptography` | 2.7.0 | MIT | yes (since S4, Ed25519 key generation; it was transitive through `SSH.NET` before) |
| `Npgsql` | 10.0.3 | PostgreSQL | yes |
| `FluentFTP` | 55.1.0 | MIT | yes (since 2026-11-24, `FilenQ.Ftp`; before that only the upstream characterization tests referenced it) |
| `Microsoft.Extensions.Logging.Abstractions` | 11.0.0 | MIT | yes |
| `Microsoft.Extensions.DependencyInjection.Abstractions` | 11.0.0 | MIT | transitive |
| `System.Diagnostics.DiagnosticSource` | 11.0.0 | MIT | transitive |
| `Microsoft.NET.ILLink.Tasks` | 10.0.15 | MIT | yes; a build-time analyzer, not shipped |

**Added on 2026-11-24 (the FTP library): `FluentFTP` 55.1.0 is now in the closure of `FilenQ.Ftp`.** The nuspec declares the SPDX expression `MIT`, the authors "Robin Rodricks, Michael Stiemke, FluentFTP Contributors" and the copyright "Copyright (c) 2015 Robin Rodricks and FluentFTP Contributors". **The `LICENSE.TXT` of the package was read in full on 2026-11-24** (1,092 bytes, sha256 prefix `bb961fbe36659e8a`): it is the MIT license with that same copyright line, and it requires the copyright notice and the permission notice in all copies or substantial portions, so a notice file of a FilenQ distribution must carry them (not legal advice; the notice file does not exist yet. **Since slice F2 `FilenQ.Remote` references `FilenQ.Ftp` and `Files.App` references `FilenQ.Remote`**, so an application built from this tree carries FluentFTP, as upstream's own build already does; nothing is distributed today because nothing has been built for distribution or released, and the notice file is a condition of the first distribution). The package has no dependencies in the `net10.0` closure (it ships `net9.0`, `net8.0`, `net7.0`, `netstandard` and `net462` assets; `net9.0` is the one that `net10.0` takes), and `filenq/src/FilenQ.Ftp/packages.lock.json` records the resolved closure of four packages, all MIT: FluentFTP and the three that the logging package brings. FluentFTP is the same package at the same version that upstream Files already uses (`Directory.Packages.props:22`), and upstream's notice file has a section for it (`.github/NOTICE.md:186`) with the same copyright line and the MIT text; section 6 explains why a FilenQ distribution must still not reuse that file.

**The test server of the FTP tests is a program that is never distributed.** It is written in Python (`filenq/tests/FilenQ.TestSupport/Oracles/ftp_oracle.py`, FilenQ-authored) and uses packages that are installed only into a throwaway virtual environment on a developer machine or a CI runner, pinned with hashes (`filenq/tests/FilenQ.TestSupport/Oracles/ftp-oracle-requirements.txt`): `pyftpdlib` 2.2.0 (the `LICENSE` file of the package, read on 2026-11-24, is the MIT license, "Copyright (c) 2007 Giampaolo Rodola'"), `pyOpenSSL` 26.4.0 (metadata: "Apache License, Version 2.0"), `cryptography` 50.0.2 (`Apache-2.0 OR BSD-3-Clause`), `cffi` 2.1.1 (`MIT-0`), `pycparser` 3.12 (`BSD-3-Clause`), and `pyasyncore` and `pyasynchat` 1.0.5 (metadata: "Python Software Foundation License Version 2"; backports of two modules that Python removed from its standard library). These declarations come from the installed packages' metadata; their license files were not read except that of `pyftpdlib`. They are test tools and are not part of any product artifact.
**Added on 2026-11-27 (logins that ask questions): the test server of the SSH login tests is a program that is never distributed, and one package of it is LGPL.** It is written in Python (`filenq/tests/FilenQ.TestSupport/Oracles/ssh_oracle.py`, FilenQ-authored) and uses packages that are installed only into a throwaway virtual environment on a developer machine or a CI runner, pinned with hashes (`filenq/tests/FilenQ.TestSupport/Oracles/ssh-oracle-requirements.txt`): **`paramiko` 5.1.0 (metadata: `LGPL-2.1`; the `LICENSE` file of the package, read on 2026-11-27, is the GNU Lesser General Public License version 2.1 in 26,436 bytes, sha256 prefix `5fa25bf5f395fd26`, with the generic text of the Free Software Foundation)**, `bcrypt` 5.0.0 (metadata: `Apache-2.0`), `invoke` 3.0.3 (`BSD-2-Clause`), `PyNaCl` 1.6.2 (`Apache-2.0`), `cryptography` 50.0.2 (`Apache-2.0 OR BSD-3-Clause`, as for the FTP server), `cffi` 2.1.1 (`MIT-0`) and `pycparser` 3.12 (`BSD-3-Clause`). These declarations come from the installed packages' metadata; their license files were not read except that of `paramiko`. **paramiko is used only as a program that the tests start as a separate process and talk to over a socket on the loopback address; no FilenQ code links it, imports it into a FilenQ assembly, copies a file of it or ships it**, so the conditions of the LGPL about distributing a work that uses the library do not apply to anything that is distributed today (nothing is distributed today: nothing has been built for distribution or released). They are test tools and are not part of any product artifact; a distribution must not include `.tools`, the environment or the test assemblies, and this is not legal advice.
**Added on 2026-11-26 (the network tools): `FilenQ.NetworkTools` adds no package.** It uses the class library only (`System.Net.Sockets`, `System.Net.Security` and `System.Security.Cryptography.X509Certificates`), and its test project the packages that every FilenQ test project has. **One file of its tests holds a certificate that is not FilenQ's:** `SystemRootTrustTests.cs` embeds, as text, the public root certificate "ISRG Root X1" of Let's Encrypt (a name and a public key, which its issuer publishes for anybody to download), to show that the authorities of the operating system are used when no roots are given; the certificate is not a package, no license text of it was looked for, whether a copy of it in a test needs a notice was not examined, and this is not legal advice. The tests also call the program `openssl` (the LibreSSL of this Mac) as a second reader of certificates; it is found on the machine, never distributed, and no part of it is copied.
**Added on 2026-11-27 (the HTTP probe): `FilenQ.NetworkTools` still adds no package, and the probe is written from scratch** (no `HttpClient`, no HTTP library); it uses the class library only. **Two programs of other makers are used by its tests only, found on the machine, never distributed and never copied from:** `http.server` of Python's standard library (a script of this repository, `filenq/tests/FilenQ.TestSupport/Oracles/http_oracle.py`, drives it as a second implementation of HTTP; the script is FilenQ's own, no code of Python is copied into the repository, and it needs no package) and `curl` (run as a second client). Both are what the machine has, their licenses were not examined, and this is not legal advice. The test project holds no certificate, key or data that is not generated for each test.
**Added on 2026-11-27 (the DNS client): `FilenQ.NetworkTools` still adds no package, and the client is written from scratch** (no resolver library, no DNS library, no part of the resolver of the system for a query); it uses the class library only, and the RFCs that it follows are named where a rule comes from one. **One program of another maker is used by its tests only, found on the machine, never distributed and never copied from:** `dig` of BIND (run as a second reader of the same bytes, pointed at a scripted server on loopback; its output is compared with the client's after the white space has been made the same; no code of BIND is copied into the repository, and the tests need no package beyond the program itself). It is what the machine has (the Linux job installs the package `bind9-dnsutils`), its license was not examined, and this is not legal advice. The test project holds no zone, key or data that is not made for each test.

**Added on 2026-11-28 (the XAML symbol check): `Microsoft.CodeAnalysis.CSharp` 5.9.0, referenced by `FilenQ.XamlCheck` only.** `FilenQ.XamlCheck` is a development tool that nothing of the product references: it is not in the closure of `Files.App`, it is not packed (`IsPackable` is false) and nothing of it is copied into an installer or a test package. Its closure is three packages, all of which declare the SPDX expression `MIT` in their nuspec: `Microsoft.CodeAnalysis.CSharp` 5.9.0 (direct), `Microsoft.CodeAnalysis.Common` 5.9.0 and `Microsoft.CodeAnalysis.Analyzers` 5.9.0-1.26328.17 (analyzers only, not part of the output). The author is Microsoft and the copyright line is the one of Microsoft Corporation in each (read in the package cache on 2026-11-29). The central version is in `filenq/Directory.Packages.props`. Each package carries a `ThirdPartyNotices` file (`.rtf` for the first two, `.txt` for the analyzers) for the third-party code that it contains; **those were not read**, and nothing in this repository passes them on. The audit of NuGet advisories could not be queried offline; it runs in CI (`NuGetAudit` in `filenq/Directory.Build.props`).

Test and spike closures add 14 packages, all MIT: `MSTest.*` and `Microsoft.Testing.*` (4.5.3 and 2.5.3), `Microsoft.TestPlatform.ObjectModel`,
the NativeAOT compiler packages (`Microsoft.DotNet.ILCompiler`, `runtime.osx-arm64.Microsoft.DotNet.ILCompiler`), and `Tmds.Ssh` 0.26.0 (MIT, "Copyright Tom Deseyn"), the candidate SSH library that only the capacity spike references, with its analyzer-only dependency `Microsoft.CodeAnalysis.PublicApiAnalyzers` 5.6.0. It was never shipped and no license text of it was read beyond the nuspec. The test closure contains two telemetry packages, `Microsoft.ApplicationInsights` and
`Microsoft.Testing.Extensions.Telemetry`; they are test-only, and `scripts/dev/env.sh` sets the opt-out variables (`TESTINGPLATFORM_TELEMETRY_OPTOUT`, `DOTNET_CLI_TELEMETRY_OPTOUT`). Whether that opt-out is
honoured by every package was not tested.

**Added on 2026-11-22 (the local terminal): `Microsoft.Windows.CsWin32` 0.3.371, referenced by `FilenQ.Terminal.Windows` only, with `PrivateAssets="all"`.** It is a build-time source generator: the nuspec marks it a development dependency, declares MIT as an SPDX expression and names Microsoft as author and copyright holder; its `NOTICE.txt` (51,294 bytes) lists third-party components of the generator, the first being NuGet.Frameworks 5.6.0 (Apache-2.0), and was read only as far as that first entry. The same version is the one that upstream's `Directory.Packages.props` already pins for `Files.App` and `Files.Storage`, so this adds a project to a dependency that the product has already. The generator pulls three packages in (all `buildTransitive`): `Microsoft.Windows.SDK.Win32Metadata` 71.0.45-preview and `Microsoft.Windows.WDK.Win32Metadata` 0.13.25-experimental, which declare a license **file** (`sdk_license.txt`, and the two files are byte for byte the same: 28,670 bytes, sha256 prefix `0e97876eaa1fc795`), and `Microsoft.Windows.SDK.Win32Docs` 0.1.42-alpha, which declares only the URL `https://aka.ms/WinSDKLicenseURL` (the address whose document section 4 read). **The file was read in full on 2026-11-22 (not legal advice).** It is the "Microsoft Software License Terms, Microsoft Windows Software Development Kit (SDK) for Windows 10" (identifier `WIN10SDK.RTM.AUG_2018_en-US`): the same title and identifier as the text of section 4, and **not the same bytes** (33,483 there); the two were not compared word for word. Clause 1(a) allows use "to design, develop and test your programs that run on a Microsoft operating system" and 1(c) allows build machines and servers "solely for the purpose of" compiling, building, verifying and archiving (two more purposes follow). Under 2(a) only the files of REDIST.TXT lists are "Distributable Code", with requirements of the kind of the Windows App SDK's (significant primary functionality, protective end-user terms, indemnity of Microsoft), and Distributable Code may not be distributed to run on another platform than a Microsoft operating system. Clause 7 forbids publishing the software for others to copy and disclosing results of a benchmark of the software without Microsoft's written approval. **Not decided:** whether the declarations that the generator makes from the metadata and compiles into `FilenQ.Terminal.Windows.dll` are Distributable Code or the developer's own program, and whether any file of the three packages reaches a build output (`PrivateAssets` should keep it out; nothing was published or checked). No file of these packages is in the repository: they are restored into a NuGet cache. This goes to the review of L2 (item L11).

The central versions are in `filenq/Directory.Packages.props`. To regenerate any table: `pwsh scripts/ci/Get-PackageLicenses.ps1 -AssetsFile <project>/obj/project.assets.json`.

### 7.1 Files copied into the repository from npm packages (the terminal page)

Unlike the NuGet packages above, these are not restored by a build: their files are committed, because the page that shows the terminal has to work without a network (`docs/DECISIONS/ADR-003-terminal-rendering.md`, item 6).

| Package | Version | Declared | Files copied | Copyright lines of the license file |
| :--- | :--- | :--- | :--- | :--- |
| `@xterm/xterm` | 6.0.0 | MIT | `lib/xterm.js` (488,663 bytes, a minified bundle), `css/xterm.css`, `LICENSE` | 2017-2019 The xterm.js authors; 2014-2016 SourceLair Private Company; 2012-2013 Christopher Jeffrey |
| `@xterm/addon-fit` | 0.11.0 | MIT | `lib/addon-fit.js`, `LICENSE` | 2019 The xterm.js authors |
| `@xterm/addon-unicode11` | 0.9.0 | MIT | `lib/addon-unicode11.js`, `LICENSE` | 2019 The xterm.js authors |
| `@xterm/addon-web-links` | 0.12.0 | MIT | `lib/addon-web-links.js`, `LICENSE` | 2017 The xterm.js authors |

* **Where, and the record.** `src/Files.App/Assets/Terminal/vendor/`: nine files, each license text next to its package's files (`LICENSE-xterm.txt` and so on). `vendored-files.json` in the same folder records, for each package, the tarball address and the registry's `dist.integrity`, and for each file its place in the tarball, its size and its SHA-256. `.gitattributes` marks the folder `-text`, so that no checkout converts line endings and changes a hash.
* **What was checked, and when.** The four tarballs were downloaded from `registry.npmjs.org`. The SHA-512 of each tarball is the `dist.integrity` that the registry gives for it, and each copied file is byte-identical to the file in its tarball. The four `LICENSE` files were read: all four contain the MIT permission text (`Permission is hereby granted, free of charge, ...`) with the copyright lines of the table, and `xterm.js` carries the notice of the MIT license and Christopher Jeffrey's copyright in its own header. The comparison was repeated on 2026-11-22 with `scripts/ci/Test-VendoredTerminalAssets.ps1 -Online`: no difference.
* **What stays checked.** `scripts/ci/Test-VendoredTerminalAssets.ps1` (without `-Online`) runs in the FilenQ CI on Linux and Windows: every recorded file exists with its size and hash, no file is in the folder that is not in the record, every package has a license text that grants permission, and every integrity string is SHA-512. The script has tests in `scripts/ci/tests/Test-CiScripts.ps1` (it fails on a flipped bit, a missing, an extra and a hidden file, a license that grants nothing, a weak integrity string, a path in the record, and a missing or empty record). An update is done by changing the record and the files together and running the script with `-Online`.
* **What none of this proves.** The integrity string comes from the same registry as the tarball, so the check shows that the files are those the registry serves and that they have not changed since, not that the registry served what the authors published. The comparison with the project's own release or with its repository at the version's tag was **not made**, and neither were the npm provenance attestations of the packages. That the minified bundles are what the tagged sources build to was **not verified** either. The licenses were read as the texts stand; they are not a legal opinion (L2).
* **Not vendored.** `@xterm/addon-search`, `@xterm/addon-webgl` and the other addons that ADR-003 listed as candidates. No file of them is in the repository.
* **The notice file (L7)** that lists what is shipped does not exist yet; when it does, these four packages and their copyright lines belong into it. The license files travel with the files in the meantime.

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
| L2 | legal review, in particular LGPL / MPL / GPL-with-exception duties and the Microsoft software license terms. Two concrete questions came out of the readings: whether the closing paragraph of LGPL-2.1 section 6 (`TagLibSharp`) and the Windows App SDK terms (clauses 3(b) and 4) can be scoped each to its own component (section 4.3), and which of the MPL-1.1, GPL-2.0 or LGPL-2.1 FilenQ relies on for the 152 headed files of `UTF.Unknown` | owner |
| L3 | identify the exact 7-Zip releases behind the three DLLs and compare them with official files | agent; **done** (section 5): 25.01 for x86, 26.00 for x64 and arm64, byte-identical. Open: whether a version mix is intended, and Authenticode signatures of the installers |
| L4 | read the full license texts that were only read in part | agent; **mostly done** on 2026-11-13: Windows App SDK (section 4.1), WebView2, libgit2 (all 17 bundled components listed), LibGit2Sharp, CsWinRT, OwlCore.Storage. Also done later the same day: the `PostgreSQL` license of Npgsql (section 7), the LGPL-3.0 text of SevenZipSharp (sections 4 and 4.2), the Windows SDK build-tool terms (section 4), and the LGPL-2.1 text of `TagLibSharp` and the MPL-1.1 text of `UTF.Unknown` together with the file headers of both libraries' sources (section 4.3). **Still unread:** the WebView2 runtime terms (two guessed `aka.ms` short links lead to a search page, and Microsoft's WebView2 distribution page names no license text), the GPL-2.0 and LGPL-2.1 texts in the `UTF.Unknown` repository, and the 45 packages that only declare MIT |
| L5 | script the header statistics (section 3) so the numbers stop depending on a one-off snippet | agent; **done**: `scripts/ci/Get-LicenseHeaderStats.ps1` |
| L6 | replace branding before distribution (section 8) | agent after owner's decision on the name |
| L7 | generate a third-party notice file that is correct for what is actually shipped | agent |
| L8 | find where the 18 files with a .NET Foundation header (section 3) come from and whether `.github/NOTICE.md` covers them; add the attribution if it does not | agent; **research done** (section 3): Windows Community Toolkit 7.x; the notice has the right license text but names another repository. Open: the owner's and legal's view on sufficiency (L2), and the attribution in the FilenQ notice file (L7) |
| L9 | `src/Files.App/Utils/Shell/PreviewHandler.cs` credits `https://github.com/GeeLaw/PreviewHost/` (MIT, "Copyright 2018 by Gee Law" in the project's `LICENSE.md`, read on 2026-11-13), which the upstream notice file does not list. How much of that project the file contains was not assessed. The MIT text asks for its notice in "all copies or substantial portions"; the file is the precedent for hosting native windows that FilenQ's RDP work may build on | agent for the comparison, owner and legal for the decision; the cheap safe default is to carry the notice in FilenQ's notice file (L7) |
| L10 | xterm.js for the terminal page (`docs/DECISIONS/ADR-003-terminal-rendering.md`) | agent; **done for the files** (section 7.1): four packages vendored, license texts read, hashes recorded and checked by a script in CI. Open: the notice file (L7); a comparison with the authors' release or the tagged source; whether the minified bundles build from the tagged sources |
| L11 | the Win32 metadata packages behind CsWin32 for the local terminal (section 7) | agent; **read** on 2026-11-22. Open: the question for the review of L2 (generated declarations that are compiled into a shipped assembly under the Windows SDK terms), whether a file of the three packages reaches a build output, and the third-party notices in the generator's `NOTICE.txt` beyond the first entry |
