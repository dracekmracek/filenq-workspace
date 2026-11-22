# Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

<#
.SYNOPSIS
Checks that the third-party files of the terminal page are, byte for byte, the files that were recorded when they were vendored.

.DESCRIPTION
The terminal page (src/Files.App/Assets/Terminal) runs xterm.js and three of its addons. Their files are copied from the npm registry's
tarballs and recorded in vendor/vendored-files.json: package, version, tarball address, the registry's integrity string (sha512), and for
each copied file its path in the tarball, its name here, its size and its SHA-256.

Without -Online the script checks the folder against the record, offline: every recorded file exists and has the recorded size and hash,
nothing else is in the folder (a file that nobody recorded is a file that nobody reviewed), and every package has its license text. It
cannot say that the record itself is right.

With -Online it also downloads each tarball, checks that its SHA-512 is the recorded integrity string, and that each file of the folder
is identical to the file in the tarball. That is how the files were checked when they were vendored, and how to check them again after an
update. It says what the registry serves now, not that the registry was right then: an independent source for the same files (the
project's own release, or its repository at the tag) is a check that this script does not make.

.PARAMETER Folder
The vendor folder. Defaults to src/Files.App/Assets/Terminal/vendor of this repository.

.PARAMETER Online
Also compare with the tarballs of the registry (needs network access and a tar command).
#>
[CmdletBinding()]
param(
    [string]$Folder,
    [switch]$Online
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
. (Join-Path $PSScriptRoot 'FilenQ.CI.Common.ps1')

if ([string]::IsNullOrEmpty($Folder)) {
    $repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
    $Folder = Join-PathParts -Base $repoRoot -Part @('src', 'Files.App', 'Assets', 'Terminal', 'vendor')
}

$problems = New-Object System.Collections.Generic.List[string]
$lines = New-Object System.Collections.Generic.List[string]
$lines.Add('### Vendored terminal assets')
$lines.Add('')

$manifestPath = Join-Path $Folder 'vendored-files.json'
$checkedFiles = 0
$checkedPackages = 0

if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) {
    $problems.Add("The record '$manifestPath' does not exist, so nothing can be checked.")
}
else {
    $manifest = [System.IO.File]::ReadAllText($manifestPath) | ConvertFrom-Json
    $recorded = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::Ordinal)
    [void]$recorded.Add('vendored-files.json')

    $packages = @($manifest.packages)
    if ($packages.Count -eq 0) {
        $problems.Add('The record lists no package.')
    }

    foreach ($package in $packages) {
        $checkedPackages++
        $label = '{0} {1}' -f $package.name, $package.version
        $hasLicense = $false

        foreach ($entry in @($package.files)) {
            $checkedFiles++
            [void]$recorded.Add([string]$entry.file)

            if ([string]$entry.file -match '[\\/]' -or [string]$entry.file -eq '..') {
                $problems.Add("$label records a file name that is a path: '$($entry.file)'.")
                continue
            }

            $path = Join-Path $Folder ([string]$entry.file)
            if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
                $problems.Add("$label records '$($entry.file)', which does not exist.")
                continue
            }

            $info = Get-Item -LiteralPath $path
            if ($info.Length -ne [int64]$entry.bytes) {
                $problems.Add("'$($entry.file)' has $($info.Length) bytes, the record says $($entry.bytes).")
            }

            $hash = Get-FileSha256Hex -Path $path
            if ($hash -cne [string]$entry.sha256) {
                $problems.Add("'$($entry.file)' has SHA-256 $hash, the record says $($entry.sha256).")
            }

            if ([string]$entry.file -like 'LICENSE*') {
                $hasLicense = $true
                $text = [System.IO.File]::ReadAllText($path)
                if ($text.IndexOf('Permission is hereby granted', [System.StringComparison]::Ordinal) -lt 0) {
                    $problems.Add("'$($entry.file)' does not look like the text of a license that grants permission.")
                }
            }
        }

        if (-not $hasLicense) {
            $problems.Add("$label has no license file in the record.")
        }

        if ($package.integrity -notmatch '^sha512-[A-Za-z0-9+/]+={0,2}$') {
            $problems.Add("$label records an integrity string that is not sha512: '$($package.integrity)'.")
        }
    }

    foreach ($file in Get-ChildItem -LiteralPath $Folder -Force -Recurse | Where-Object { -not $_.PSIsContainer }) {
        $relative = Get-RelativePathUnder -BaseDirectory $Folder -FullPath $file.FullName
        if (-not $recorded.Contains($relative)) {
            $problems.Add("'$relative' is in the folder and not in the record.")
        }
    }

    if ($Online) {
        $tempRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('filenq-vendored-' + [Guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Force -Path $tempRoot | Out-Null
        try {
            foreach ($package in $packages) {
                $label = '{0} {1}' -f $package.name, $package.version
                $tarball = Join-Path $tempRoot (([string]$package.name -replace '[^A-Za-z0-9.-]', '_') + '.tgz')

                try {
                    Invoke-WebRequest -Uri ([string]$package.tarball) -OutFile $tarball -UseBasicParsing -TimeoutSec 120
                }
                catch {
                    $problems.Add("$label could not be downloaded from $($package.tarball): $($_.Exception.Message)")
                    continue
                }

                $sha512 = [System.Security.Cryptography.SHA512]::Create()
                try {
                    $stream = [System.IO.File]::OpenRead($tarball)
                    try { $integrity = 'sha512-' + [Convert]::ToBase64String($sha512.ComputeHash($stream)) }
                    finally { $stream.Dispose() }
                }
                finally { $sha512.Dispose() }

                if ($integrity -cne [string]$package.integrity) {
                    $problems.Add("$label : the tarball has integrity $integrity, the record says $($package.integrity).")
                    continue
                }

                $extracted = Join-Path $tempRoot (([string]$package.name -replace '[^A-Za-z0-9.-]', '_') + '-files')
                New-Item -ItemType Directory -Force -Path $extracted | Out-Null
                & tar -xzf $tarball -C $extracted
                if ($LASTEXITCODE -ne 0) {
                    $problems.Add("$label : tar could not unpack the tarball (exit code $LASTEXITCODE).")
                    continue
                }

                foreach ($entry in @($package.files)) {
                    $source = Join-Path $extracted ([string]$entry.source)
                    if (-not (Test-Path -LiteralPath $source -PathType Leaf)) {
                        $problems.Add("$label : the tarball has no '$($entry.source)'.")
                        continue
                    }

                    if ((Get-FileSha256Hex -Path $source) -cne (Get-FileSha256Hex -Path (Join-Path $Folder ([string]$entry.file)))) {
                        $problems.Add("'$($entry.file)' is not the file '$($entry.source)' of $label.")
                    }
                }
            }
        }
        finally {
            Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

if ($problems.Count -eq 0) {
    $mode = if ($Online) { 'offline against the record, and online against the registry tarballs' } else { 'offline against the record only' }
    $lines.Add(('{0} file(s) of {1} package(s) match the record ({2}).' -f $checkedFiles, $checkedPackages, $mode))
    $lines.Add('')
}
else {
    $lines.Add('**Check failed:**')
    $lines.Add('')
    foreach ($problem in $problems) { $lines.Add('* ' + $problem) }
    $lines.Add('')
}

Add-GitHubStepSummary -Line $lines.ToArray()
$lines | ForEach-Object { Write-Host $_ }

if ($problems.Count -gt 0) {
    foreach ($problem in $problems) { Write-Host ('::error::' + $problem) }
    exit 1
}
exit 0
