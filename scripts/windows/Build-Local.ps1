# Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.
#requires -Version 5.1

<#
.SYNOPSIS
Builds src\Files.App on this Windows PC with the MSBuild of Visual Studio and writes a short report that holds no secrets.

.DESCRIPTION
Written for the first build of this repository on a real Windows PC; the steps and what to expect are in
docs/WINDOWS_LOCAL_BUILD.md. It was written on macOS and has NOT been run on Windows yet.

What it does, in order:
  1. Checks that only read: Windows, the folder path, the .NET SDK that global.json asks for, Visual Studio and its MSBuild,
     the Windows 11 SDK, the C++ toolchain (through scripts\ci\Write-BuildDiagnostics.ps1), Developer Mode, the NuGet feeds.
  2. Restores Files.slnx and builds src\Files.App\Files.App.csproj with the MSBuild of Visual Studio (the same entry points
     that .github/workflows/windows-build.yml uses), unless -CheckOnly is given.
  3. Writes summary.txt and errors.txt into artifacts\windows-local (or -OutputDirectory). Paste both into the chat.

It never changes a system setting (no Developer Mode, no certificate, no execution policy, no registry write), never starts
the app and never reads or writes a credential. It needs network access to nuget.org and to the feeds in nuget.config.
The MSBuild binary log is optional (-BinaryLog) because that log records the environment variables of the machine.

Exit codes: 0 the build succeeded (or the checks passed with -CheckOnly), 1 the restore or the build failed,
2 something the build needs is missing.

.PARAMETER Configuration
Debug (default; what Visual Studio builds for F5) or Release (what the CI workflow builds; slower).
.PARAMETER Platform
x64 (default) or arm64.
.PARAMETER OutputDirectory
Where the reports go. Default: artifacts\windows-local under the repository.
.PARAMETER CheckOnly
Run the checks and stop (about a minute).
.PARAMETER WarningsAsErrors
Treat warnings as errors the way the CI workflow does. Off by default so that a first build lists the real errors only.
.PARAMETER BinaryLog
Also write build.binlog. It records environment variables: do not share it.
#>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Debug',
    [ValidateSet('x64', 'arm64')][string]$Platform = 'x64',
    [string]$OutputDirectory,
    [switch]$CheckOnly,
    [switch]$WarningsAsErrors,
    [switch]$BinaryLog
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$script:ExitCode = 0
$script:Report = New-Object System.Collections.Generic.List[string]
$script:Checks = New-Object System.Collections.Generic.List[object]

function Write-Report {
    param([string]$Text = '', [string]$Color = '')
    $script:Report.Add($Text)
    if ($Color) { Write-Host $Text -ForegroundColor $Color } else { Write-Host $Text }
}

function Add-Check {
    param([string]$Status, [string]$Name, [string]$Detail = '')
    $script:Checks.Add([pscustomobject]@{ Status = $Status; Name = $Name; Detail = $Detail })
    $color = 'Green'
    if ($Status -eq 'INFO') { $color = 'Gray' }
    if ($Status -eq 'WARN') { $color = 'Yellow' }
    if ($Status -eq 'MISSING') { $color = 'Red' }
    Write-Report ('[{0,-7}] {1} {2}' -f $Status, $Name, $Detail) $color
}

function Remove-PersonalPaths {
    param([string]$Text, [string]$RepositoryRoot = '')
    $result = $Text
    if ($RepositoryRoot) { $result = [regex]::Replace($result, [regex]::Escape($RepositoryRoot) + '[\\/]?', '', 'IgnoreCase') }
    if ($env:USERPROFILE) { $result = [regex]::Replace($result, [regex]::Escape($env:USERPROFILE), '%USERPROFILE%', 'IgnoreCase') }
    return $result
}

# One line of MSBuild output as an object, or $null when the line is no error / warning of the given kind.
function ConvertTo-BuildMessage {
    param([string]$Line, [ValidateSet('error', 'warning')][string]$Kind, [string]$RepositoryRoot = '')
    $pattern = '^\s*(?<where>.+?)\s*:\s*' + $Kind + '\s+(?<code>[A-Za-z]+[0-9]+)\s*:\s*(?<text>.*?)\s*$'
    $match = [regex]::Match($Line, $pattern)
    if (-not $match.Success) { return $null }
    $where = [regex]::Replace($match.Groups['where'].Value, '^\d+>', '')
    $text = [regex]::Replace($match.Groups['text'].Value, '\s+\[[^\]]*proj\]$', '')
    return [pscustomobject]@{
        Where = (Remove-PersonalPaths -Text $where -RepositoryRoot $RepositoryRoot)
        Code  = $match.Groups['code'].Value
        Text  = (Remove-PersonalPaths -Text $text -RepositoryRoot $RepositoryRoot)
    }
}

# The distinct messages of one kind in the order of first appearance (MSBuild prints each error twice: inline and in its summary).
function Get-DistinctBuildMessages {
    param([string[]]$Lines, [ValidateSet('error', 'warning')][string]$Kind, [string]$RepositoryRoot = '')
    $seen = New-Object 'System.Collections.Generic.HashSet[string]'
    $found = New-Object System.Collections.Generic.List[object]
    foreach ($line in $Lines) {
        $message = ConvertTo-BuildMessage -Line $line -Kind $Kind -RepositoryRoot $RepositoryRoot
        if ($null -eq $message) { continue }
        if ($seen.Add(('{0}|{1}|{2}' -f $message.Where, $message.Code, $message.Text))) { $found.Add($message) }
    }
    return $found.ToArray()
}

function Format-BuildMessage {
    param($Message)
    return ('{0}: {1}: {2}' -f $Message.Where, $Message.Code, $Message.Text)
}

function Format-CodeCounts {
    param($Messages, [int]$Top = 12)
    $groups = @($Messages | Group-Object -Property Code | Sort-Object -Property @{ Expression = 'Count'; Descending = $true }, @{ Expression = 'Name'; Descending = $false } | Select-Object -First $Top)
    if ($groups.Count -eq 0) { return 'none' }
    return (($groups | ForEach-Object { '{0} x{1}' -f $_.Name, $_.Count }) -join ', ')
}

function Invoke-Native {
    param([string]$FilePath, [string[]]$Arguments = @(), [string]$WorkingDirectory)
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    Push-Location -LiteralPath $WorkingDirectory
    try {
        $output = @(& $FilePath @Arguments 2>&1 | ForEach-Object { "$_" })
        $code = $LASTEXITCODE
    }
    finally {
        Pop-Location
        $ErrorActionPreference = $previous
    }
    return [pscustomobject]@{ ExitCode = $code; Output = $output }
}

# Runs MSBuild, shows its output and keeps a copy in a log file; returns the exit code.
function Invoke-MsBuild {
    param([string]$MsBuildPath, [string[]]$Arguments, [string]$LogPath, [string]$WorkingDirectory)
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    Push-Location -LiteralPath $WorkingDirectory
    try {
        & $MsBuildPath @Arguments 2>&1 | ForEach-Object { "$_" } | Tee-Object -FilePath $LogPath | ForEach-Object { Write-Host $_ }
        $code = $LASTEXITCODE
    }
    finally {
        Pop-Location
        $ErrorActionPreference = $previous
    }
    return $code
}

function Get-ProgramFilesX86 {
    $path = ${env:ProgramFiles(x86)}
    if ([string]::IsNullOrWhiteSpace($path)) { $path = $env:ProgramFiles }
    return $path
}

function Get-RegistryValue {
    param([string]$Path, [string]$Name)
    try { return (Get-ItemProperty -LiteralPath $Path -Name $Name -ErrorAction Stop).$Name }
    catch { return $null }
}

function Get-GlobalJsonSdk {
    param([string]$RepositoryRoot)
    try {
        $json = Get-Content -LiteralPath (Join-Path $RepositoryRoot 'global.json') -Raw | ConvertFrom-Json
        return ('{0} (rollForward {1})' -f $json.sdk.version, $json.sdk.rollForward)
    }
    catch { return '(global.json could not be read)' }
}

function Get-TargetWindowsVersion {
    param([string]$RepositoryRoot)
    try {
        $props = Get-Content -LiteralPath (Join-Path $RepositoryRoot 'Directory.Build.props') -Raw
        $match = [regex]::Match($props, '<TargetWindowsVersion>\s*([0-9.]+)\s*</TargetWindowsVersion>')
        if ($match.Success) { return $match.Groups[1].Value }
    }
    catch { }
    return '10.0.26100.0'
}

function Get-SourceCommit {
    param([string]$RepositoryRoot)
    $file = Join-Path $RepositoryRoot 'SOURCE_COMMIT.txt'
    if (Test-Path -LiteralPath $file) { return ((@(Get-Content -LiteralPath $file -TotalCount 3)) -join ' | ') }
    if ((Test-Path -LiteralPath (Join-Path $RepositoryRoot '.git')) -and (Get-Command -Name git -ErrorAction SilentlyContinue)) {
        $result = Invoke-Native -FilePath 'git' -Arguments @('rev-parse', '--short', 'HEAD') -WorkingDirectory $RepositoryRoot
        if (($result.ExitCode -eq 0) -and ($result.Output.Count -gt 0)) { return $result.Output[0] }
    }
    return '(unknown: no SOURCE_COMMIT.txt and no git history)'
}

# The newest Visual Studio with MSBuild, as an object (InstallationPath, Version, DisplayName, MsBuild), or $null.
function Get-VisualStudio {
    $vswhere = Join-Path (Get-ProgramFilesX86) 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (-not (Test-Path -LiteralPath $vswhere)) { return $null }
    $json = (& $vswhere -latest -prerelease -products '*' -requires Microsoft.Component.MSBuild -format json | Out-String)
    if ([string]::IsNullOrWhiteSpace($json)) { return $null }
    $instances = @($json | ConvertFrom-Json)
    if ($instances.Count -eq 0) { return $null }
    $instance = $instances[0]
    $msbuild = $null
    foreach ($relative in @('MSBuild\Current\Bin\amd64\MSBuild.exe', 'MSBuild\Current\Bin\MSBuild.exe')) {
        $candidate = Join-Path $instance.installationPath $relative
        if (Test-Path -LiteralPath $candidate) { $msbuild = $candidate; break }
    }
    if ($null -eq $msbuild) {
        $found = @(& $vswhere -latest -prerelease -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe')
        if (($found.Count -gt 0) -and (Test-Path -LiteralPath ([string]$found[0]))) { $msbuild = [string]$found[0] }
    }
    return [pscustomobject]@{
        InstallationPath = [string]$instance.installationPath
        Version          = [string]$instance.installationVersion
        DisplayName      = [string]$instance.displayName
        MsBuild          = $msbuild
    }
}

function Test-FeedReachable {
    param([string]$Uri)
    try {
        Invoke-WebRequest -Uri $Uri -Method Head -UseBasicParsing -TimeoutSec 20 | Out-Null
        return $true
    }
    catch {
        # Any HTTP answer (even 401 or 404) proves that the host can be reached.
        return ($null -ne $_.Exception.PSObject.Properties['Response']) -and ($null -ne $_.Exception.Response)
    }
}

function Write-TextFile {
    param([string]$Path, [string[]]$Lines)
    Set-Content -LiteralPath $Path -Value $Lines -Encoding UTF8
}

function Invoke-LocalBuild {
    param([string]$Configuration, [string]$Platform, [string]$OutputDirectory, [bool]$CheckOnly, [bool]$WarningsAsErrors, [bool]$BinaryLog)

    if ($env:OS -ne 'Windows_NT') {
        Write-Host 'This script runs on Windows only: it needs the MSBuild of Visual Studio.'
        $script:ExitCode = 2
        return
    }

    $repoRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
    if ([string]::IsNullOrWhiteSpace($OutputDirectory)) { $OutputDirectory = Join-Path $repoRoot 'artifacts\windows-local' }
    New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
    $reportDirectory = (Resolve-Path -LiteralPath $OutputDirectory).Path
    $solutionPath = Join-Path $repoRoot 'Files.slnx'
    $appProject = Join-Path $repoRoot 'src\Files.App\Files.App.csproj'
    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    $blockers = New-Object System.Collections.Generic.List[string]

    Write-Report ('FilenQ local Windows build, UTC {0}' -f (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ'))
    Write-Report ('Source: {0}' -f (Get-SourceCommit -RepositoryRoot $repoRoot))
    Write-Report ('Configuration {0}, platform {1}{2}' -f $Configuration, $Platform, $(if ($WarningsAsErrors) { ', warnings as errors' } else { '' }))
    Write-Report ''
    Write-Report '--- Checks (they only read) ---'

    if ((Test-Path -LiteralPath $solutionPath) -and (Test-Path -LiteralPath $appProject)) {
        Add-Check 'OK' 'Repository root' (Remove-PersonalPaths -Text $repoRoot)
    }
    else {
        Add-Check 'MISSING' 'Repository root' ('Files.slnx or src\Files.App\Files.App.csproj not found under ' + $repoRoot)
        $blockers.Add('repository layout')
    }

    $longPaths = Get-RegistryValue -Path 'HKLM:\SYSTEM\CurrentControlSet\Control\FileSystem' -Name 'LongPathsEnabled'
    if (($repoRoot.Length -gt 30) -and ($longPaths -ne 1)) {
        Add-Check 'WARN' 'Folder path is long' ('{0} characters and Windows long paths are not enabled; the deepest files of this repository are about 125 characters below the root and the build adds about 70 more. Unpack into a short folder such as C:\FilenQ.' -f $repoRoot.Length)
    }
    else {
        Add-Check 'OK' 'Folder path length' ('{0} characters' -f $repoRoot.Length)
    }
    if ($repoRoot -match 'OneDrive|Dropbox|Google ?Drive|iCloud|Box Sync') {
        Add-Check 'WARN' 'Folder is inside a synchronized folder' 'a sync client can lock files during the build; unpack outside it'
    }

    try {
        $os = Get-CimInstance -ClassName Win32_OperatingSystem
        Add-Check 'OK' 'Windows' ('{0} {1} (build {2}, {3}); PowerShell {4}' -f $os.Caption, $os.Version, $os.BuildNumber, $os.OSArchitecture, $PSVersionTable.PSVersion)
        $system = Get-CimInstance -ClassName Win32_ComputerSystem
        if ($system.PartOfDomain) {
            Add-Check 'WARN' 'This PC is joined to a domain' 'building here is only a local build; do not install or run test builds on a company PC without written authorization'
        }
    }
    catch { Add-Check 'WARN' 'Windows details' ('could not be read: ' + $_.Exception.Message) }

    $dotnet = Get-Command -Name dotnet -ErrorAction SilentlyContinue | Select-Object -First 1
    $sdkWanted = Get-GlobalJsonSdk -RepositoryRoot $repoRoot
    if ($null -eq $dotnet) {
        Add-Check 'MISSING' '.NET SDK' ('dotnet was not found on PATH; global.json asks for ' + $sdkWanted + '. Install the .NET 10 SDK from https://dotnet.microsoft.com/download/dotnet/10.0')
        $blockers.Add('.NET SDK')
    }
    else {
        $sdk = Invoke-Native -FilePath $dotnet.Source -Arguments @('--version') -WorkingDirectory $repoRoot
        if ($sdk.ExitCode -eq 0) {
            Add-Check 'OK' '.NET SDK chosen for this repository' ('{0}; global.json asks for {1}' -f ($sdk.Output | Select-Object -First 1), $sdkWanted)
        }
        else {
            Add-Check 'MISSING' '.NET SDK' ('global.json asks for {0} and `dotnet --version` fails here: {1}. Install the newest .NET 10 SDK from https://dotnet.microsoft.com/download/dotnet/10.0' -f $sdkWanted, (($sdk.Output | Select-Object -First 2) -join ' '))
            $blockers.Add('.NET SDK')
        }
    }

    $vs = $null
    try { $vs = Get-VisualStudio }
    catch { Add-Check 'WARN' 'Visual Studio query' ('vswhere failed: ' + $_.Exception.Message) }
    if ($null -eq $vs) {
        Add-Check 'MISSING' 'Visual Studio' 'not found by vswhere. Install Visual Studio 2026 (the Community edition is enough for private use) with the components listed in docs/WINDOWS_LOCAL_BUILD.md'
        $blockers.Add('Visual Studio')
    }
    elseif ($null -eq $vs.MsBuild) {
        Add-Check 'MISSING' 'MSBuild' ('Visual Studio {0} is installed at {1} but MSBuild.exe was not found in it' -f $vs.Version, $vs.InstallationPath)
        $blockers.Add('MSBuild')
    }
    else {
        Add-Check 'OK' 'Visual Studio' ('{0} {1}; MSBuild {2}' -f $vs.DisplayName, $vs.Version, $vs.MsBuild)
        $major = 0
        if ([int]::TryParse(($vs.Version -split '\.')[0], [ref]$major) -and ($major -lt 18)) {
            Add-Check 'WARN' 'Visual Studio is older than 2026' 'the C++ projects of this repository pin the v145 toolset, which comes with Visual Studio 2026 (18.x); the restore of Files.slnx is likely to fail'
        }
    }

    $windowsVersion = Get-TargetWindowsVersion -RepositoryRoot $repoRoot
    $sdkHeader = Join-Path (Get-ProgramFilesX86) ('Windows Kits\10\Include\{0}\um\Windows.h' -f $windowsVersion)
    if (Test-Path -LiteralPath $sdkHeader) { Add-Check 'OK' 'Windows SDK' $windowsVersion }
    else { Add-Check 'WARN' 'Windows SDK' ('{0} was not found under Program Files (x86)\Windows Kits\10; install the matching Windows 11 SDK in the Visual Studio Installer' -f $windowsVersion) }

    $environmentFile = Join-Path $reportDirectory 'environment.txt'
    try {
        & (Join-Path $repoRoot 'scripts\ci\Write-BuildDiagnostics.ps1') -OutputPath $environmentFile *> $null
        foreach ($line in @(Get-Content -LiteralPath $environmentFile | Where-Object { $_ -like '`[MISSING`]*' })) {
            Add-Check 'WARN' 'C++ toolchain' (([string]$line).Substring(9).Trim())
        }
    }
    catch { Add-Check 'WARN' 'Machine report' ('scripts\ci\Write-BuildDiagnostics.ps1 failed: ' + $_.Exception.Message) }

    $developerMode = Get-RegistryValue -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock' -Name 'AllowDevelopmentWithoutDevLicense'
    if ($developerMode -eq 1) { Add-Check 'OK' 'Developer Mode' 'on (needed to start the app from Visual Studio, not to build it)' }
    else { Add-Check 'INFO' 'Developer Mode' 'off; the build does not need it, starting the app from Visual Studio (F5) does. This script does not change it.' }

    foreach ($feed in @('https://api.nuget.org/v3/index.json', 'https://pkgs.dev.azure.com/dotnet/CommunityToolkit/_packaging/CommunityToolkit-Labs/nuget/v3/index.json')) {
        if (Test-FeedReachable -Uri $feed) { Add-Check 'OK' 'NuGet feed reachable' $feed }
        else { Add-Check 'WARN' 'NuGet feed not reachable' ($feed + ' (a proxy or firewall? the restore needs it)') }
    }

    $restoreCode = $null
    $buildCode = $null
    $restoreSeconds = 0
    $buildSeconds = 0
    $errors = @()
    $warnings = @()
    $outcome = 'NOT RUN'

    if ($blockers.Count -gt 0) {
        $outcome = 'NOT STARTED: ' + ($blockers -join ', ') + ' missing'
        $script:ExitCode = 2
    }
    elseif ($CheckOnly) {
        $outcome = 'CHECKS PASSED (-CheckOnly: nothing was built)'
    }
    else {
        $msbuild = $vs.MsBuild
        $errorsLog = Join-Path $reportDirectory 'build-errors.log'
        $warningsLog = Join-Path $reportDirectory 'build-warnings.log'
        $restoreLog = Join-Path $reportDirectory 'restore.log'
        $buildLog = Join-Path $reportDirectory 'build.log'
        foreach ($stale in @($errorsLog, $warningsLog, $restoreLog, $buildLog)) { Remove-Item -LiteralPath $stale -Force -ErrorAction SilentlyContinue }

        Write-Report ''
        Write-Report '--- Restore Files.slnx ---'
        $restoreArguments = @($solutionPath, '-t:Restore', "-p:Platform=$Platform", "-p:Configuration=$Configuration", '-v:minimal', '-nologo', '-m', '-nodeReuse:false')
        if ($Configuration -eq 'Release') { $restoreArguments += '-p:PublishReadyToRun=true' }
        if ($BinaryLog) { $restoreArguments += ('-bl:' + (Join-Path $reportDirectory 'restore.binlog')) }
        $step = [System.Diagnostics.Stopwatch]::StartNew()
        $restoreCode = Invoke-MsBuild -MsBuildPath $msbuild -Arguments $restoreArguments -LogPath $restoreLog -WorkingDirectory $repoRoot
        $restoreSeconds = [int]$step.Elapsed.TotalSeconds

        if ($restoreCode -eq 0) {
            Write-Report ''
            Write-Report '--- Build src\Files.App\Files.App.csproj ---'
            $buildArguments = @($appProject, '-t:Build', "-p:Configuration=$Configuration", "-p:Platform=$Platform", '-v:minimal', '-nologo', '-m', '-nodeReuse:false',
                "-flp1:LogFile=$errorsLog;ErrorsOnly;Encoding=UTF-8", "-flp2:LogFile=$warningsLog;WarningsOnly;Encoding=UTF-8")
            if ($WarningsAsErrors) { $buildArguments += @('-warnaserror', '-warnnotaserror:CS0612,CS0618,CS0672,IL2104') }
            if ($BinaryLog) { $buildArguments += ('-bl:' + (Join-Path $reportDirectory 'build.binlog')) }
            $step = [System.Diagnostics.Stopwatch]::StartNew()
            $buildCode = Invoke-MsBuild -MsBuildPath $msbuild -Arguments $buildArguments -LogPath $buildLog -WorkingDirectory $repoRoot
            $buildSeconds = [int]$step.Elapsed.TotalSeconds
        }

        $errorLines = @()
        foreach ($path in @($restoreLog, $errorsLog, $buildLog)) {
            if (Test-Path -LiteralPath $path) { $errorLines += @(Get-Content -LiteralPath $path) }
        }
        $errors = @(Get-DistinctBuildMessages -Lines $errorLines -Kind 'error' -RepositoryRoot $repoRoot)
        $warningLines = @()
        foreach ($path in @($warningsLog, $buildLog)) {
            if (Test-Path -LiteralPath $path) { $warningLines += @(Get-Content -LiteralPath $path) }
        }
        $warnings = @(Get-DistinctBuildMessages -Lines $warningLines -Kind 'warning' -RepositoryRoot $repoRoot)

        if ($restoreCode -ne 0) { $outcome = 'RESTORE FAILED'; $script:ExitCode = 1 }
        elseif ($buildCode -ne 0) { $outcome = 'BUILD FAILED'; $script:ExitCode = 1 }
        else { $outcome = 'BUILD SUCCEEDED' }
    }

    $errorLimit = 400
    $errorTexts = @($errors | Select-Object -First $errorLimit | ForEach-Object { Format-BuildMessage $_ })
    $errorFile = @('FilenQ local Windows build: distinct errors', ('Count: {0}. Paths are relative to the repository root.' -f $errors.Count), '') + $errorTexts
    if ($errors.Count -gt $errorLimit) { $errorFile += ('... and {0} more that are not listed here.' -f ($errors.Count - $errorLimit)) }
    if ($null -eq $restoreCode) { $errorFile += '(MSBuild did not run; see summary.txt)' }
    elseif ($errors.Count -eq 0) { $errorFile += '(no error was found in the MSBuild output)' }
    Write-TextFile -Path (Join-Path $reportDirectory 'errors.txt') -Lines $errorFile

    $apps = @()
    if ($outcome -eq 'BUILD SUCCEEDED') {
        $binDirectory = Join-Path $repoRoot 'src\Files.App\bin'
        if (Test-Path -LiteralPath $binDirectory) {
            $apps = @(Get-ChildItem -LiteralPath $binDirectory -Recurse -Filter 'Files.exe' -ErrorAction SilentlyContinue | Select-Object -First 3 | ForEach-Object { Remove-PersonalPaths -Text $_.FullName -RepositoryRoot $repoRoot })
        }
    }

    Write-Report ''
    Write-Report '--- Result ---'
    Write-Report ('Outcome: {0}' -f $outcome) $(if ($outcome -like 'BUILD SUCCEEDED*' -or $outcome -like 'CHECKS PASSED*') { 'Green' } else { 'Red' })
    if ($null -ne $restoreCode) { Write-Report ('Restore: exit {0}, {1} s' -f $restoreCode, $restoreSeconds) }
    if ($null -ne $buildCode) { Write-Report ('Build: exit {0}, {1} s' -f $buildCode, $buildSeconds) }
    if ($null -ne $restoreCode) {
        Write-Report ('Distinct errors: {0} (by code: {1})' -f $errors.Count, (Format-CodeCounts $errors))
        Write-Report ('Distinct warnings: {0} (by code: {1})' -f $warnings.Count, (Format-CodeCounts $warnings))
    }
    foreach ($app in $apps) { Write-Report ('Built: ' + $app) }
    Write-Report ('Total time: {0} s' -f [int]$clock.Elapsed.TotalSeconds)
    Write-Report ''
    if ($outcome -eq 'BUILD SUCCEEDED') {
        Write-Report 'What this proves: the code of this repository compiled and linked on this PC. It does not prove that the app starts or that any feature works.'
        Write-Report 'Next: open Files.slnx in Visual Studio, make Files.App the startup project, choose Debug and x64, press F5, then follow WINDOWS_TEST_CHECKLIST.md.'
    }
    elseif ($outcome -like 'CHECKS PASSED*') {
        Write-Report 'Next: run this script again without -CheckOnly.'
    }
    else {
        Write-Report 'Next: paste summary.txt and errors.txt (both in the folder below) into the chat.'
    }
    $script:Report.Add('Reports: ' + (Remove-PersonalPaths -Text $reportDirectory))
    Write-Host ('Reports: ' + $reportDirectory)
    Write-TextFile -Path (Join-Path $reportDirectory 'summary.txt') -Lines $script:Report.ToArray()
}

# Dot-sourcing the file (the tests do) defines the functions and runs nothing.
if ($MyInvocation.InvocationName -ne '.') {
    try {
        Invoke-LocalBuild -Configuration $Configuration -Platform $Platform -OutputDirectory $OutputDirectory -CheckOnly $CheckOnly.IsPresent -WarningsAsErrors $WarningsAsErrors.IsPresent -BinaryLog $BinaryLog.IsPresent
    }
    catch {
        # A bug of this script on a machine it has never run on must still leave something to paste into the chat.
        $script:ExitCode = 3
        $lines = @('The script itself stopped with an unexpected error (this is a bug of the script, not of the build):', (Remove-PersonalPaths -Text $_.Exception.Message), '', (Remove-PersonalPaths -Text ([string]$_.ScriptStackTrace)))
        $lines | ForEach-Object { Write-Host $_ -ForegroundColor Red }
        $errorDirectory = $OutputDirectory
        if ([string]::IsNullOrWhiteSpace($errorDirectory)) { $errorDirectory = Join-Path (Join-Path $PSScriptRoot '..\..') 'artifacts\windows-local' }
        try {
            New-Item -ItemType Directory -Force -Path $errorDirectory | Out-Null
            Write-TextFile -Path (Join-Path $errorDirectory 'script-error.txt') -Lines (@($script:Report.ToArray()) + @('') + $lines)
            Write-Host ('Paste script-error.txt from ' + $errorDirectory + ' into the chat.')
        }
        catch { Write-Host 'The error text could not be written to a file; copy it from this window.' }
    }
    exit $script:ExitCode
}
