# Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

<#
.SYNOPSIS
Counts the license headers of the tracked source files, per project directory.

.DESCRIPTION
Replaces the one-off snippet behind the numbers in docs/LICENSING.md, section 3, so that they can be reproduced.

Which files: the files tracked by git (git ls-files) below -Roots whose extension is in -Extensions, compared without regard to letter case.
Untracked and ignored files (build output, local experiments) are never counted. File contents are read from the working tree.

How a file is classified, looking only at its first -HeaderLines lines (a header further down does not count):
  Mit          a line contains 'Licensed under the MIT License'
  Mpl          a line contains 'SPDX-License-Identifier: MPL-2.0'
  Both         both of the above
  OtherHeader  neither, but a line looks like a license or copyright statement ('Licensed to', 'licenses this file',
               'Copyright', another SPDX identifier, 'Licensed under'); the first such line is kept as the evidence
  None         nothing of the above

Files are grouped by their first two path segments (src/Files.App); a file directly below a root is grouped under the root.
This script reads text. It does not decide what a header legally means; that needs a person, see docs/LICENSING.md.

Needs git on PATH and PowerShell 7 (it is run on macOS and Linux; Windows PowerShell 5.1 was not tried).
#>
[CmdletBinding()]
param(
    [string]$RepositoryRoot = '',
    [string[]]$Roots = @('src', 'tests'),
    [string[]]$Extensions = @('.cs', '.xaml', '.cpp', '.h'),
    [ValidateRange(1, 200)][int]$HeaderLines = 15,
    [ValidateSet('Markdown', 'Json')][string]$Format = 'Markdown',
    [string]$OutputPath = '',
    # Also list every file that is not simply Mit or Mpl.
    [switch]$ListFiles
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

if ([string]::IsNullOrEmpty($RepositoryRoot)) { $RepositoryRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot) }
$RepositoryRoot = (Resolve-Path -LiteralPath $RepositoryRoot).Path.TrimEnd([char]'/', [char]'\')

$mitText = 'Licensed under the MIT License'
$mplText = 'SPDX-License-Identifier: MPL-2.0'
$otherPattern = '(?i)licensed to |licenses this file|copyright|spdx-license-identifier|licensed under'

$extensionSet = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
foreach ($extension in $Extensions) { [void]$extensionSet.Add($extension) }

function Get-HeadLines {
    # The first $Count lines of a text file. A byte order mark is understood; the file handle is always released.
    param([string]$FullPath, [int]$Count)
    $lines = New-Object 'System.Collections.Generic.List[string]'
    $reader = New-Object System.IO.StreamReader($FullPath, $true)
    try {
        while ($lines.Count -lt $Count) {
            $line = $reader.ReadLine()
            if ($null -eq $line) { break }
            [void]$lines.Add($line)
        }
    }
    finally { $reader.Dispose() }
    return $lines
}

# --- the tracked files -----------------------------------------------------------------------------------------------
$listing = & git -C $RepositoryRoot -c core.quotepath=false ls-files -z -- @($Roots)
if ($LASTEXITCODE -ne 0) { throw "git ls-files failed (exit code $LASTEXITCODE). Is '$RepositoryRoot' a git repository?" }
$tracked = @(([string]($listing -join "`n")) -split "`0" | ForEach-Object { $_.Trim("`n") } | Where-Object { $_.Length -gt 0 })
$selected = @($tracked | Where-Object { $extensionSet.Contains([System.IO.Path]::GetExtension($_)) })
if ($selected.Count -eq 0) {
    throw ("No tracked file with extension {0} below {1} was found; refusing to report zeros." -f ($Extensions -join ', '), ($Roots -join ', '))
}

# --- classify -------------------------------------------------------------------------------------------------------
$groups = [ordered]@{}
$otherHeaders = @{}
$files = New-Object 'System.Collections.Generic.List[object]'
foreach ($relative in ($selected | Sort-Object { $_ } -CaseSensitive)) {
    $full = Join-Path $RepositoryRoot ($relative.Replace('/', [System.IO.Path]::DirectorySeparatorChar))
    if (-not [System.IO.File]::Exists($full)) { throw "A tracked file is missing from the working tree: $relative" }
    $head = Get-HeadLines -FullPath $full -Count $HeaderLines

    $hasMit = $false; $hasMpl = $false; $evidence = ''
    foreach ($line in $head) {
        if ($line.Contains($mitText)) { $hasMit = $true }
        if ($line.Contains($mplText)) { $hasMpl = $true }
        if ($evidence -eq '' -and $line -match $otherPattern) { $evidence = $line.Trim() }
    }
    if ($hasMit -and $hasMpl) { $class = 'Both' }
    elseif ($hasMit) { $class = 'Mit' }
    elseif ($hasMpl) { $class = 'Mpl' }
    elseif ($evidence -ne '') { $class = 'OtherHeader' }
    else { $class = 'None' }

    $segments = $relative.Split('/')
    if ($segments.Length -ge 3) { $group = $segments[0] + '/' + $segments[1] } else { $group = $segments[0] }
    if (-not $groups.Contains($group)) { $groups[$group] = [ordered]@{ Files = 0; Mit = 0; Mpl = 0; Both = 0; OtherHeader = 0; None = 0 } }
    $groups[$group].Files++
    $groups[$group][$class]++

    if ($class -eq 'OtherHeader') {
        if (-not $otherHeaders.ContainsKey($evidence)) { $otherHeaders[$evidence] = New-Object 'System.Collections.Generic.List[string]' }
        [void]$otherHeaders[$evidence].Add($relative)
    }
    if ($class -ne 'Mit' -and $class -ne 'Mpl') { [void]$files.Add([pscustomobject]@{ Path = $relative; Class = $class; Evidence = $evidence }) }
}

$total = [ordered]@{ Files = 0; Mit = 0; Mpl = 0; Both = 0; OtherHeader = 0; None = 0 }
foreach ($name in $groups.Keys) { foreach ($key in @($total.Keys)) { $total[$key] += $groups[$name][$key] } }

# --- report ----------------------------------------------------------------------------------------------------------
if ($Format -eq 'Json') {
    $report = [ordered]@{
        method = [ordered]@{ roots = $Roots; extensions = $Extensions; headerLines = $HeaderLines }
        total = $total
        groups = @($groups.Keys | ForEach-Object { [ordered]@{ group = $_; counts = $groups[$_] } })
        otherHeaders = @($otherHeaders.Keys | Sort-Object { $_ } -CaseSensitive | ForEach-Object { [ordered]@{ header = $_; count = $otherHeaders[$_].Count; files = $otherHeaders[$_].ToArray() } })
    }
    # ToArray(), not @($files): with PowerShell 7.7.0 (observed) the array subexpression throws "Argument types do not match"
    # for a List[object], empty or not.
    if ($ListFiles) { $report['files'] = $files.ToArray() }
    $text = ($report | ConvertTo-Json -Depth 6)
}
else {
    $out = New-Object System.Text.StringBuilder
    [void]$out.AppendLine('# License headers in tracked source files')
    [void]$out.AppendLine('')
    [void]$out.AppendLine(('Tracked files (git index) below {0} with extension {1}; contents read from the working tree. A file is classified by its first {2} lines only.' -f (($Roots | ForEach-Object { '`' + $_ + '`' }) -join ', '), (($Extensions | ForEach-Object { '`' + $_ + '`' }) -join ', '), $HeaderLines))
    [void]$out.AppendLine('`Mit`: a line contains "Licensed under the MIT License". `Mpl`: a line contains "SPDX-License-Identifier: MPL-2.0". `Other header`: neither, but a line looks like a license or copyright statement. `None`: nothing of that.')
    [void]$out.AppendLine('')
    [void]$out.AppendLine('| Group | Files | Mit | Mpl | Both | Other header | None |')
    [void]$out.AppendLine('| :--- | ---: | ---: | ---: | ---: | ---: | ---: |')
    foreach ($name in $groups.Keys) {
        $g = $groups[$name]
        [void]$out.AppendLine(('| `{0}` | {1} | {2} | {3} | {4} | {5} | {6} |' -f $name, $g.Files, $g.Mit, $g.Mpl, $g.Both, $g.OtherHeader, $g.None))
    }
    [void]$out.AppendLine(('| **Total** | **{0}** | **{1}** | **{2}** | **{3}** | **{4}** | **{5}** |' -f $total.Files, $total.Mit, $total.Mpl, $total.Both, $total.OtherHeader, $total.None))
    if ($otherHeaders.Count -gt 0) {
        [void]$out.AppendLine('')
        [void]$out.AppendLine('## Other headers')
        [void]$out.AppendLine('')
        [void]$out.AppendLine('| First matching line | Files | Example |')
        [void]$out.AppendLine('| :--- | ---: | :--- |')
        foreach ($header in ($otherHeaders.Keys | Sort-Object { $_ } -CaseSensitive)) {
            $shown = $header.Replace('|', '\|')
            [void]$out.AppendLine(('| {0} | {1} | `{2}` |' -f $shown, $otherHeaders[$header].Count, $otherHeaders[$header][0]))
        }
    }
    if ($ListFiles) {
        [void]$out.AppendLine('')
        [void]$out.AppendLine('## Files that are neither Mit nor Mpl')
        [void]$out.AppendLine('')
        [void]$out.AppendLine('| Class | File |')
        [void]$out.AppendLine('| :--- | :--- |')
        foreach ($item in $files) { [void]$out.AppendLine(('| {0} | `{1}` |' -f $item.Class, $item.Path)) }
    }
    $text = $out.ToString()
}

if ([string]::IsNullOrEmpty($OutputPath)) { Write-Output $text }
else {
    [System.IO.File]::WriteAllText($OutputPath, $text.TrimEnd() + "`n", (New-Object System.Text.UTF8Encoding($false)))
    Write-Host ("Wrote {0} ({1} files counted)." -f $OutputPath, $total.Files)
}
