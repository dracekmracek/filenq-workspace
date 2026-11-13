# Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

<#
.SYNOPSIS
Writes a bounded, secret-free description of the build machine.

.DESCRIPTION
Reports OS, hardware, installed .NET SDKs, Visual Studio / MSVC / ATL / Windows SDK and a few tool versions.
It never dumps environment variables (they may contain tokens).

Native-toolchain checks are file based (not Visual Studio component ids, which change between releases):
  * MSVC toolset directory, cl.exe and link.exe (link.exe is also needed by Native AOT publishing)
  * ATL header atlbase.h (required by the Files.App.OpenDialog / SaveDialog C++ projects)
  * the v145 platform toolset the C++ projects pin

With -RequireNativeToolchain the script exits non-zero when one of those is missing.
On non-Windows hosts it only prints what it can (used to smoke-test the script on a Mac).

.PARAMETER OutputPath
Where the full report is written (UTF-8, no BOM).

.PARAMETER RequireNativeToolchain
Fail when the C++ toolchain checks do not pass.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$OutputPath,
    [switch]$RequireNativeToolchain
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
. (Join-Path $PSScriptRoot 'FilenQ.CI.Common.ps1')

$script:report = New-Object System.Collections.Generic.List[string]
$script:missing = New-Object System.Collections.Generic.List[string]

function Write-Report {
    param([string]$Text = '')
    $script:report.Add($Text)
    Write-Host $Text
}

function Add-Check {
    param([string]$Name, [bool]$Ok, [string]$Detail = '')
    $status = if ($Ok) { 'OK     ' } else { 'MISSING' }
    Write-Report ('[{0}] {1} {2}' -f $status, $Name, $Detail)
    if (-not $Ok) { $script:missing.Add($Name) }
}

function Get-ToolVersionLine {
    param([string]$Command, [string[]]$Arguments = @('--version'))
    $found = Get-Command -Name $Command -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $found) { return '(not found)' }
    try {
        $output = & $found.Source @Arguments 2>&1 | Select-Object -First 3
        return (($output | ForEach-Object { "$_" }) -join ' | ')
    }
    catch {
        return ('error: ' + $_.Exception.Message)
    }
}

$onWindows = ($env:OS -eq 'Windows_NT')

Write-Report ('FilenQ build diagnostics, UTC {0}' -f (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ'))
Write-Report ('PowerShell {0} ({1})' -f $PSVersionTable.PSVersion, $PSVersionTable.PSEdition)
Write-Report ('Windows host: {0}' -f $onWindows)
Write-Report ''

Write-Report '--- Tools ---'
foreach ($tool in @(
        @{ Name = 'git'; Args = @('--version') },
        @{ Name = 'dotnet'; Args = @('--version') },
        @{ Name = 'msbuild'; Args = @('-nologo', '-version') },
        @{ Name = 'node'; Args = @('--version') },
        @{ Name = 'npm'; Args = @('--version') })) {
    Write-Report ('{0,-8} {1}' -f $tool.Name, (Get-ToolVersionLine -Command $tool.Name -Arguments $tool.Args))
}

if (Get-Command -Name dotnet -ErrorAction SilentlyContinue) {
    Write-Report ''
    Write-Report '--- dotnet --list-sdks (first 20) ---'
    & dotnet --list-sdks 2>&1 | Select-Object -First 20 | ForEach-Object { Write-Report "$_" }
}

$summaryOs = 'n/a'
$summaryVs = 'n/a'
$summaryMsvc = 'n/a'

if ($onWindows) {
    Write-Report ''
    Write-Report '--- Machine ---'
    $os = Get-CimInstance -ClassName Win32_OperatingSystem
    $summaryOs = '{0} {1} (build {2}, {3})' -f $os.Caption, $os.Version, $os.BuildNumber, $os.OSArchitecture
    Write-Report ('OS : ' + $summaryOs)
    $cpu = @(Get-CimInstance -ClassName Win32_Processor)
    $physical = ($cpu | Measure-Object -Property NumberOfCores -Sum).Sum
    $logical = ($cpu | Measure-Object -Property NumberOfLogicalProcessors -Sum).Sum
    Write-Report ('CPU: {0} | physical cores {1} | logical processors {2}' -f $cpu[0].Name.Trim(), $physical, $logical)
    Write-Report ('RAM: {0:N1} GiB total, {1:N1} GiB free' -f ($os.TotalVisibleMemorySize / 1MB), ($os.FreePhysicalMemory / 1MB))
    foreach ($drive in @(Get-PSDrive -PSProvider FileSystem | Where-Object { $null -ne $_.Used })) {
        Write-Report ('Disk {0}: {1:N1} GiB free of {2:N1} GiB' -f $drive.Name, ($drive.Free / 1GB), (($drive.Free + $drive.Used) / 1GB))
    }

    Write-Report ''
    Write-Report '--- Visual Studio / native toolchain ---'
    $programFilesX86 = ${env:ProgramFiles(x86)}
    $vswhere = Join-Path $programFilesX86 'Microsoft Visual Studio\Installer\vswhere.exe'
    $vsRoot = $null
    if (Test-Path -LiteralPath $vswhere) {
        $vsJson = (& $vswhere -all -prerelease -products * -format json | Out-String)
        $instances = @()
        if (-not [string]::IsNullOrWhiteSpace($vsJson)) { $instances = @($vsJson | ConvertFrom-Json) }
        foreach ($instance in $instances) {
            Write-Report ('VS instance: {0} | version {1} | prerelease {2} | {3}' -f $instance.displayName, $instance.installationVersion, $instance.isPrerelease, $instance.installationPath)
        }
        if ($instances.Count -gt 0) {
            $newest = $instances | Sort-Object -Property { [version]$_.installationVersion } -Descending | Select-Object -First 1
            $vsRoot = $newest.installationPath
            $summaryVs = '{0} {1}' -f $newest.displayName, $newest.installationVersion
        }
    }
    Add-Check -Name 'Visual Studio instance (vswhere)' -Ok ($null -ne $vsRoot) -Detail ([string]$vsRoot)

    if ($null -ne $vsRoot) {
        $msvcRoot = Join-Path $vsRoot 'VC\Tools\MSVC'
        $msvcVersions = @(Get-ChildItem -LiteralPath $msvcRoot -Directory -ErrorAction SilentlyContinue |
                Sort-Object -Property { [version]$_.Name } -Descending)
        Add-Check -Name 'MSVC toolset directory' -Ok ($msvcVersions.Count -gt 0) -Detail (($msvcVersions | ForEach-Object { $_.Name }) -join ', ')
        if ($msvcVersions.Count -gt 0) {
            $msvc = $msvcVersions[0].FullName
            $summaryMsvc = $msvcVersions[0].Name
            Add-Check -Name 'cl.exe (Hostx64\x64)' -Ok (Test-Path -LiteralPath (Join-Path $msvc 'bin\Hostx64\x64\cl.exe'))
            Add-Check -Name 'link.exe (Hostx64\x64)' -Ok (Test-Path -LiteralPath (Join-Path $msvc 'bin\Hostx64\x64\link.exe'))
            Add-Check -Name 'ATL header atlbase.h' -Ok (Test-Path -LiteralPath (Join-Path $msvc 'atlmfc\include\atlbase.h'))
        }
        $toolsetDirs = @(Get-ChildItem -LiteralPath (Join-Path $vsRoot 'MSBuild\Microsoft\VC') -Recurse -Directory -Filter 'v145' -ErrorAction SilentlyContinue |
                Where-Object { $_.FullName -match 'PlatformToolsets' })
        Add-Check -Name 'Platform toolset v145' -Ok ($toolsetDirs.Count -gt 0) -Detail (($toolsetDirs | Select-Object -First 2 | ForEach-Object { $_.FullName }) -join '; ')
    }

    $sdkInclude = Join-Path $programFilesX86 'Windows Kits\10\Include'
    $sdkVersions = @(Get-ChildItem -LiteralPath $sdkInclude -Directory -ErrorAction SilentlyContinue | ForEach-Object { $_.Name })
    Write-Report ('Windows SDK versions: ' + ($sdkVersions -join ', '))
}

$outputDirectory = Split-Path -Parent $OutputPath
if ($outputDirectory -and -not (Test-Path -LiteralPath $outputDirectory)) {
    New-Item -ItemType Directory -Force -Path $outputDirectory | Out-Null
}
[System.IO.File]::WriteAllLines($OutputPath, $script:report.ToArray(), (New-Object System.Text.UTF8Encoding($false)))

Add-GitHubStepSummary -Line @(
    '### Build machine',
    '',
    '| Item | Value |',
    '| :--- | :--- |',
    ('| OS | {0} |' -f $summaryOs),
    ('| Visual Studio | {0} |' -f $summaryVs),
    ('| MSVC toolset | {0} |' -f $summaryMsvc),
    ('| Missing native-toolchain pieces | {0} |' -f $(if ($script:missing.Count -eq 0) { 'none' } else { ($script:missing -join ', ') })),
    ''
)

if ($RequireNativeToolchain -and $script:missing.Count -gt 0) {
    Write-Error ('Required native toolchain pieces are missing: ' + ($script:missing -join ', '))
    exit 1
}
