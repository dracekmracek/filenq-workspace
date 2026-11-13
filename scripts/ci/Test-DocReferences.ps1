# Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

<#
.SYNOPSIS
Fails when a Markdown document points at a repository file, line or relative link that does not exist.

.DESCRIPTION
Documentation here makes claims about code by citing it (`src/Files.App/Foo.cs:42`). Code moves, so a citation that was right
when written silently becomes wrong. This gate catches the part a machine can check:

  * an inline-code span that starts with an entry of the repository root (src/, docs/, filenq/, .github/, ...) must exist,
    with exactly that letter case (a path that only works on a case-insensitive file system fails on Linux CI),
  * a line suffix (`path:12` or `path:12-20`) needs a FILE, and the lines must exist (start >= 1, end >= start, end <= line count),
  * a bare line suffix (`:30`) refers to the previous path reference in the same block (no blank line or heading between), and
    must not appear without one,
  * a relative Markdown link must resolve to an existing path inside the repository (fragments are ignored, external URLs skipped).

What it does NOT check: whether the cited line still says what the sentence claims. That needs a human, and the documents say so.

Skipped on purpose: fenced code blocks, spans containing spaces or glob/placeholder characters (* ? < > { } $ | \), spans whose first
segment is not a root entry (so `Foo/bar.cs` and `HKCU\Software` are prose, not references), and URLs. Only single-backtick spans are
read. A path that is mentioned but does not exist yet must therefore be written without backticks.
#>
[CmdletBinding()]
param(
    # Files, or directories searched recursively for *.md, relative to the repository root. The default is every document that
    # FilenQ owns: docs/, filenq/ (module and spike readmes) and UPSTREAM.md. Starter-kit and upstream documents are not scanned.
    [string[]]$Path = @('docs', 'filenq', 'UPSTREAM.md'),
    [string]$RepositoryRoot = ''
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

if ([string]::IsNullOrEmpty($RepositoryRoot)) { $RepositoryRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot) }
$RepositoryRoot = (Resolve-Path -LiteralPath $RepositoryRoot).Path.TrimEnd([char]'/', [char]'\')
$separator = [System.IO.Path]::DirectorySeparatorChar

# Whether a span LOOKS like a repository path is decided ignoring case, so `Src/a.cs` is checked (and fails) instead of being
# skipped as prose; whether it EXISTS is decided with the exact case.
$rootEntries = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
foreach ($entry in (Get-ChildItem -LiteralPath $RepositoryRoot -Force)) { [void]$rootEntries.Add($entry.Name) }

$listingCache = @{}
function Test-ExactEntry {
    # True when the directory holds an entry with exactly this name and letter case. Returns a [bool] on purpose: PowerShell
    # unrolls a collection returned from a function, so returning the name set itself would make the caller's .Contains() run
    # on an array (always case-sensitive), on a single string (a SUBSTRING test) or on $null (a crash for an empty directory).
    param([string]$Directory, [string]$Name)
    if (-not $listingCache.ContainsKey($Directory)) {
        $names = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::Ordinal)
        foreach ($entry in [System.IO.Directory]::EnumerateFileSystemEntries($Directory)) { [void]$names.Add([System.IO.Path]::GetFileName($entry)) }
        $listingCache[$Directory] = $names
    }
    return [bool]$listingCache[$Directory].Contains($Name)
}

function Resolve-ExactPath {
    # Returns the full path when every segment exists with exactly this letter case, otherwise $null.
    param([string]$Base, [string[]]$Segments)
    $current = $Base
    foreach ($segment in $Segments) {
        if ($segment.Length -eq 0 -or $segment -eq '.') { continue }
        if (-not [System.IO.Directory]::Exists($current)) { return $null }
        if (-not (Test-ExactEntry -Directory $current -Name $segment)) { return $null }
        $current = [System.IO.Path]::Combine($current, $segment)
    }
    return $current
}

$lineCountCache = @{}
function Get-LineCount {
    param([string]$File)
    if (-not $lineCountCache.ContainsKey($File)) { $lineCountCache[$File] = [System.IO.File]::ReadAllLines($File).Length }
    return $lineCountCache[$File]
}

$documents = New-Object System.Collections.Generic.List[string]
foreach ($item in $Path) {
    $full = Join-Path $RepositoryRoot $item
    if (Test-Path -LiteralPath $full -PathType Leaf) { $documents.Add((Resolve-Path -LiteralPath $full).Path) }
    elseif (Test-Path -LiteralPath $full -PathType Container) {
        foreach ($file in (Get-ChildItem -LiteralPath $full -Filter '*.md' -File -Recurse | Sort-Object FullName)) {
            if ($file.FullName -notmatch '[\\/](bin|obj|node_modules)[\\/]') { $documents.Add($file.FullName) }
        }
    }
    else { throw "Path not found: $item" }
}
# A gate that examined nothing must not pass.
if ($documents.Count -eq 0) { throw 'No Markdown documents found to check.' }

$problems = New-Object System.Collections.Generic.List[string]
$checked = 0

function Add-Problem {
    param([string]$Document, [int]$LineNumber, [string]$Message)
    $relative = $Document.Substring($RepositoryRoot.Length).TrimStart([char]'/', [char]'\').Replace('\', '/')
    $problems.Add(('{0}:{1}: {2}' -f $relative, $LineNumber, $Message))
}

function Test-LineRange {
    param([string]$Document, [int]$LineNumber, [string]$File, [string]$Display, [string]$Start, [string]$End)
    $count = Get-LineCount -File $File
    $first = [int]$Start
    $last = if ([string]::IsNullOrEmpty($End)) { $first } else { [int]$End }
    if ($first -lt 1) { Add-Problem $Document $LineNumber "line numbers start at 1: $Display"; return }
    if ($last -lt $first) { Add-Problem $Document $LineNumber "the line range ends before it starts: $Display"; return }
    if ($last -gt $count) { Add-Problem $Document $LineNumber "line $last does not exist; the file has $count lines: $Display" }
}

foreach ($document in $documents) {
    $documentDirectory = Split-Path -Parent $document
    $lines = [System.IO.File]::ReadAllLines($document)
    $fence = ''
    $lastFile = $null
    $lastDisplay = ''

    for ($i = 0; $i -lt $lines.Length; $i++) {
        $lineNumber = $i + 1
        $line = $lines[$i]

        $fenceMatch = [regex]::Match($line, '^\s*(`{3,}|~{3,})')
        if ($fenceMatch.Success) {
            $marker = $fenceMatch.Groups[1].Value.Substring(0, 1)
            if ($fence -eq '') { $fence = $marker } elseif ($fence -eq $marker) { $fence = '' }
            continue
        }
        if ($fence -ne '') { continue }
        if ($line.Trim().Length -eq 0 -or $line -match '^\s*#') { $lastFile = $null; continue }

        # Links are read from the line with its code spans removed, so a link-looking string inside code is not a link.
        $withoutCode = [regex]::Replace($line, '`[^`]*`', '')
        foreach ($link in [regex]::Matches($withoutCode, '\[[^\]]*\]\((?<target>[^)\s]+)(?:\s+"[^"]*")?\)')) {
            $target = $link.Groups['target'].Value
            if ($target -match '^(https?:|mailto:|#)') { continue }
            $checked++
            $targetPath = [System.Uri]::UnescapeDataString(($target -split '#')[0])
            if ($targetPath.Length -eq 0) { continue }
            $resolved = [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($documentDirectory, $targetPath.Replace('/', $separator)))
            if (-not ($resolved + $separator).StartsWith($RepositoryRoot + $separator, [System.StringComparison]::Ordinal)) {
                Add-Problem $document $lineNumber "link points outside the repository: $target"
            }
            elseif (-not ([System.IO.File]::Exists($resolved) -or [System.IO.Directory]::Exists($resolved))) {
                Add-Problem $document $lineNumber "link target does not exist: $target"
            }
        }

        foreach ($span in [regex]::Matches($line, '`(?<code>[^`]+)`')) {
            $code = $span.Groups['code'].Value.Trim()

            $bare = [regex]::Match($code, '^:(?<start>\d+)(?:-(?<end>\d+))?$')
            if ($bare.Success) {
                $checked++
                if ($null -eq $lastFile) { Add-Problem $document $lineNumber "line reference '$code' has no file reference before it in this block" }
                else { Test-LineRange $document $lineNumber $lastFile ($lastDisplay + $code) $bare.Groups['start'].Value $bare.Groups['end'].Value }
                continue
            }

            if ($code -match '[\s*?<>{}$|\\]' -or $code -match '://') { continue }
            $reference = [regex]::Match($code, '^(?<path>[^:]+?)(?::(?<start>\d+)(?:-(?<end>\d+))?)?$')
            if (-not $reference.Success) { continue }
            $referencePath = $reference.Groups['path'].Value
            $segments = $referencePath.TrimEnd('/') -split '/'
            if (-not $rootEntries.Contains($segments[0])) { continue }

            $checked++
            $resolved = Resolve-ExactPath -Base $RepositoryRoot -Segments $segments
            if ($null -eq $resolved) {
                Add-Problem $document $lineNumber "path does not exist (exact letter case): $referencePath"
                $lastFile = $null
                continue
            }
            $isFile = [System.IO.File]::Exists($resolved)
            if ($reference.Groups['start'].Success) {
                if (-not $isFile) { Add-Problem $document $lineNumber "a line suffix needs a file, but this is a directory: $code" }
                else { Test-LineRange $document $lineNumber $resolved $code $reference.Groups['start'].Value $reference.Groups['end'].Value }
            }
            if ($isFile) { $lastFile = $resolved; $lastDisplay = $referencePath }
            else { $lastFile = $null }
        }
    }
}

Write-Host ('Checked {0} reference(s) in {1} document(s).' -f $checked, $documents.Count)
if ($problems.Count -gt 0) {
    Write-Host ('{0} broken reference(s):' -f $problems.Count) -ForegroundColor Red
    foreach ($problem in $problems) { Write-Host ('  ' + $problem) -ForegroundColor Red }
    exit 1
}
Write-Host 'All documentation references resolve.'
