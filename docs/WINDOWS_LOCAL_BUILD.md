# Building on your own Windows PC (the first build)

How to build `src/Files.App` on a Windows PC that you are allowed to use, with Visual Studio, and how to get the result back to the agent.
This is the second way to a first Windows build; the first is the GitHub workflow in [WINDOWS_BUILD_AND_TEST.md](WINDOWS_BUILD_AND_TEST.md).
The owner chose this one first on 2026-11-29, then asked for the GitHub route the same day; **the GitHub build has since run green and produced an installable package**
(`docs/WINDOWS_BUILD_AND_TEST.md`, section 6), so this guide is now only a fallback, for example for a build with local changes.

**Status: nothing in this document or in `scripts/windows/Build-Local.ps1` has been run on Windows.** Both were written on macOS from the files of this
repository and from the upstream instructions (<https://files.community/docs/contributing/building-from-source>, read on 2026-11-29). The script was run
on a Mac only against a fake `vswhere` and a fake `MSBuild` (to check its own flow and the reading of MSBuild output), and its message parsing is
covered by `scripts/ci/tests/Test-CiScripts.ps1`. Where a step below is my inference and not a fact from a file, it says so.

A green build proves only that the code compiled and linked on that PC. It does not prove that the app starts or that any feature works.

## 1. What the PC needs (once)

Use a PC that belongs to you. On a company PC, ask first: Visual Studio licensing, Developer Mode and the installation of a test build can all be
restricted. The script changes no setting of the PC.

| Need | Why | Source |
| :--- | :--- | :--- |
| Windows 10 2004 (19041) or newer, Windows 11 recommended; about 25 GB free | the app targets 10.0.19041.0 and up | `Directory.Build.props` |
| **Visual Studio 2026 (18.x)**; the Community edition is free for private use, check the terms if a company is involved | the C++ projects pin the `v145` toolset, which I believe exists only in Visual Studio 2026 (inference: the upstream page lists "Visual Studio 2022 17.13 or later" and `v145` in the same breath); the CI image is `windows-2025-vs2026` | upstream page, `.github/workflows/windows-build.yml` |
| In the Visual Studio Installer: the workload **WinUI application development** and the workload **Desktop development with C++** | WinUI project support; the C++ toolchain | upstream page, `filenq/spikes/FilenQ.NativeAot.Probe/README.md` |
| Individual components: **Windows 11 SDK (10.0.26100.0)**, **MSVC Build Tools for x64/x86 (v145, or "Latest")**, **C++ ATL for latest v145 build tools (x86 and x64)** | `Files.slnx` holds C++ projects that pin `v145`; the app targets `net10.0-windows10.0.26100.0` | upstream page, `Directory.Build.props` |
| **.NET SDK 10.0.403 or newer** from <https://dotnet.microsoft.com/download/dotnet/10.0> | `global.json` asks for `10.0.403` with `rollForward` `latestMajor`; the SDK that ships inside Visual Studio can be older, and then every build stops at once | `global.json` |
| Internet access to `api.nuget.org` and `pkgs.dev.azure.com` | the restore downloads the packages, among them the Windows App SDK (2.6.5) and the Satori GC SDK | `nuget.config`, `Directory.Packages.props` |
| Developer Mode (Settings, For developers) | only to start the app from Visual Studio with F5, not to build it | upstream practice; Visual Studio asks for it |

Git is not needed when you use the zip below.

## 2. Get the source onto the PC

On the Mac the agent makes a zip of the tracked files of one commit (no `.git`, no secrets; about 19 MB as a zip and 46 MB unpacked, measured on the zip of `b31ac121c`): `artifacts/windows-source/FilenQ-source-<commit>.zip`.
It holds one folder, FilenQ, and in it a file `SOURCE_COMMIT.txt` that names the commit. Copy it by any way you trust (USB stick, a network share, a private cloud
folder); it is the private source code of the project, so not to a public place.

1. Right-click the zip, Properties, tick **Unblock** if it is offered, OK. (Files from a download are otherwise blocked from running scripts.)
2. Right-click, Extract All, and choose `C:\` as the target so that `C:\FilenQ\Files.slnx` exists.
   **Keep the path short** (`C:\FilenQ`): the longest tracked file of the repository has 124 characters below the root, and the build output adds roughly 70 more
   (my estimate, not measured), so a root such as `C:\Users\name\Desktop\FilenQ-source-<commit>\FilenQ` can reach the 260-character limit of Windows.
   Do not use a OneDrive or Dropbox folder.

## 3. Check, then build

Open PowerShell (the normal one, not as administrator) and run:

```powershell
cd C:\FilenQ
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\windows\Build-Local.ps1 -CheckOnly
```

`-ExecutionPolicy Bypass` applies to this one run only; it does not change the policy of the PC. The check takes about a minute and only reads.
Every line starts with a status:

* `OK`: fine.
* `INFO`: for your information (Developer Mode off is only a problem for F5).
* `WARN`: probably a problem, the build is still tried (the C++ toolchain lines come from `scripts/ci/Write-BuildDiagnostics.ps1`; a wrong WARN is possible
  because that script has never run on Windows either).
* `MISSING`: the build cannot start. Install what it names, then run the check again.

Then the build:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\windows\Build-Local.ps1
```

It restores `Files.slnx`, then builds `src\Files.App\Files.App.csproj` (Debug, x64), the same two entry points as the CI workflow, with the MSBuild of
Visual Studio. **The time is unknown**: nobody has measured it; expect the first run to take a long time (many packages, the XAML compiler), and the
output to be quiet for minutes. Options: `-Configuration Release`, `-WarningsAsErrors` (as the CI workflow builds), `-BinaryLog` (a `build.binlog` that
records the environment variables of the PC: never share it), `-OutputDirectory <folder>`.

Exit code: `0` built, `1` the restore or build failed, `2` something is missing, `3` the script itself failed (a bug of the script: it then writes `script-error.txt`).

## 4. Send the result back

The script writes into `C:\FilenQ\artifacts\windows-local`:

* `summary.txt`: the commit, the checks, the outcome, the step times, the count of errors and warnings by code. It contains no secret and no environment variable;
  the profile folder of your user is written as `%USERPROFILE%`.
* `errors.txt`: the distinct errors, one per line, with paths relative to the repository root (at most 400 lines).
* `environment.txt` (machine facts: Windows, CPU, memory, disks, Visual Studio instances, SDK folders), `restore.log`, `build.log`, `build-errors.log`,
  `build-warnings.log`: only on request.

**Paste `summary.txt` and `errors.txt` into the chat.** The agent then fixes the causes (not the symptoms) on the Mac, makes a new zip, and you run the script again.

## 5. If it builds: start the app

1. Open `Files.slnx` in Visual Studio 2026 (it can take a while to load the C++ projects).
2. Solution Explorer: right-click `Files.App`, Set as Startup Project. Toolbar: **Debug** and **x64**.
3. F5. Visual Studio may ask to turn on Developer Mode and takes a while to deploy the package the first time.
4. Does the explorer window open and show your drives? That alone is a result worth reporting (the inherited upstream explorer has not been run by us either).
5. Then follow `WINDOWS_TEST_CHECKLIST.md` and the sections 9 to 17 of [WINDOWS_BUILD_AND_TEST.md](WINDOWS_BUILD_AND_TEST.md) (Hosts, SFTP, terminal, SQL, transfers).
   Use only authorized test servers and your own data.

## 6. What to expect

* **Errors in the new code are likely.** The pages under `src/Files.App/Workspace` (Hosts, terminal, SQL, transfers, tiles, import) and the Windows-only libraries have
  never been through the XAML compiler or the C# compiler against WinUI. The macOS semantic check (`scripts/dev/Invoke-SemanticCheck.ps1`) found no diagnostic
  that upstream does not also have, and its last stage, the XAML symbol check, read all 110 `.xaml` files of `src/Files.App` and found no misspelled element, property,
  event or enumeration value (`docs/WINDOWS_BUILD_AND_TEST.md`, section 7). Neither is the XAML compiler, so they prove little about the first build.
* **The first run needs the internet and is slow.**
* **Warnings are not errors here.** The CI workflow builds with `-warnaserror`; this script does not, unless you pass `-WarningsAsErrors`.

## 7. Known stops and what they mean

| What you see | Likely cause | What to do |
| :--- | :--- | :--- |
| `A compatible .NET SDK was not found` or `global.json` in the message | the SDK is older than `10.0.403` | install the newest .NET 10 SDK, open a new PowerShell window, run the check |
| `Microsoft.Cpp.Default.props` not found, `v145`, `MSB8020`, `MSB4278` | the C++ toolset (Visual Studio 2026) or ATL is missing | Visual Studio Installer, Modify, add the C++ workload and the components of section 1 |
| `NU1301`, `NU1101`, `Unable to load the service index` | the PC cannot reach `api.nuget.org` or `pkgs.dev.azure.com` (a proxy, a firewall, VPN policy) | try another network; do not change company network or VPN policy to get around it, and do not put credentials into `nuget.config` |
| `The specified path, file name, or both are too long` | the folder is too deep | unpack into `C:\FilenQ` |
| `WMC` errors or `XamlCompiler.exe` exited with code | a XAML page does not compile | `errors.txt` has the page and the line; send it |
| the script stops with `script-error.txt` | a bug of `Build-Local.ps1` | send `script-error.txt` |

## 8. What the script does and does not do

It reads the registry values for long paths and Developer Mode, asks WMI for the Windows version and whether the PC is joined to a domain,
asks `vswhere.exe` for Visual Studio, runs `dotnet --version` in the repository,
sends one `HEAD` request each to the two NuGet feeds to see whether they can be reached, runs `scripts/ci/Write-BuildDiagnostics.ps1`, and runs the MSBuild of
Visual Studio twice. MSBuild writes into the folder of the repository (`bin`, `obj`) and the NuGet cache of your user. It starts no program of the repository,
installs nothing, writes no registry value, trusts no certificate, changes no policy and reads no credential.

What it cannot do: install Visual Studio or the SDK for you, sign or package the app (the signed test package comes from the CI workflow and
`scripts/windows/Install-FilenQTest.ps1`), or test the app.
