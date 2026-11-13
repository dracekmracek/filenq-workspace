# Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.
#
# Shared helpers for the FilenQ CI scripts. Dot-source this file:
#   . (Join-Path $PSScriptRoot 'FilenQ.CI.Common.ps1')
#
# Compatibility rule: everything here must run on Windows PowerShell 5.1 AND PowerShell 7+
# (scripts/ci/Test-PowerShellSyntax.ps1 enforces the syntax part of that rule).

Set-StrictMode -Version 2.0

function Get-FileSha256Hex {
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)][string]$Path)

    (Get-FileHash -Algorithm SHA256 -LiteralPath $Path).Hash.ToLowerInvariant()
}

function Get-PublisherId {
    <#
    .SYNOPSIS
    Computes the 13-character publisher id used in MSIX package family names.
    .DESCRIPTION
    SHA-256 of the UTF-16LE publisher string, first 8 bytes, base32-encoded with the alphabet
    0123456789abcdefghjkmnpqrstvwxyz. Validated against the upstream Files interaction tests:
    'CN=Files' -> 'ykqwq8d6ps0ag'.
    #>
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)][string]$Publisher)

    $alphabet = '0123456789abcdefghjkmnpqrstvwxyz'
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $hash = $sha.ComputeHash([System.Text.Encoding]::Unicode.GetBytes($Publisher))
    }
    finally {
        $sha.Dispose()
    }

    $bitBuilder = New-Object System.Text.StringBuilder
    for ($i = 0; $i -lt 8; $i++) {
        [void]$bitBuilder.Append([Convert]::ToString([int]$hash[$i], 2).PadLeft(8, '0'))
    }
    [void]$bitBuilder.Append('0') # 64 bits -> pad to 65 = 13 groups of 5 bits
    $bits = $bitBuilder.ToString()

    $result = New-Object System.Text.StringBuilder
    for ($i = 0; $i -lt 65; $i += 5) {
        [void]$result.Append($alphabet[[Convert]::ToInt32($bits.Substring($i, 5), 2)])
    }
    $result.ToString()
}

function Get-PackageFamilyName {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$IdentityName,
        [Parameter(Mandatory = $true)][string]$Publisher
    )

    '{0}_{1}' -f $IdentityName, (Get-PublisherId -Publisher $Publisher)
}

function Join-PathParts {
    <#
    .SYNOPSIS
    Joins path segments with the host's separator (so scripts can be exercised on macOS/Linux as well as Windows).
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$Base,
        [Parameter(Mandatory = $true)][string[]]$Part
    )

    $result = $Base
    foreach ($segment in $Part) { $result = Join-Path $result $segment }
    $result
}

function ConvertTo-PortableRelativePath {
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)][string]$Path)

    $Path.Replace('\', '/')
}

function Get-RelativePathUnder {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$BaseDirectory,
        [Parameter(Mandatory = $true)][string]$FullPath
    )

    $base = [System.IO.Path]::GetFullPath($BaseDirectory).TrimEnd('\', '/')
    $full = [System.IO.Path]::GetFullPath($FullPath)
    if (-not $full.StartsWith($base, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Path '$FullPath' is not under '$BaseDirectory'."
    }
    ConvertTo-PortableRelativePath -Path $full.Substring($base.Length).TrimStart('\', '/')
}

function Write-Sha256Sums {
    <#
    .SYNOPSIS
    Writes a sha256sum-compatible manifest ("<hash> *<relative path>") for every file under a directory.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$BaseDirectory,
        [Parameter(Mandatory = $true)][string]$OutputPath,
        [string[]]$ExcludeRelativePath = @()
    )

    $files = Get-ChildItem -LiteralPath $BaseDirectory -Recurse -File |
        Sort-Object -Property FullName
    $lines = New-Object System.Collections.Generic.List[string]
    foreach ($file in $files) {
        $relative = Get-RelativePathUnder -BaseDirectory $BaseDirectory -FullPath $file.FullName
        if ($ExcludeRelativePath -contains $relative) { continue }
        $lines.Add(('{0} *{1}' -f (Get-FileSha256Hex -Path $file.FullName), $relative))
    }
    # LF line endings, UTF-8 without BOM: byte-identical on every platform and accepted by `sha256sum -c`.
    [System.IO.File]::WriteAllText($OutputPath, (($lines -join "`n") + "`n"), (New-Object System.Text.UTF8Encoding($false)))
    $lines.Count
}

function Read-Sha256Sums {
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)][string]$Path)

    $entries = @()
    foreach ($line in [System.IO.File]::ReadAllLines($Path)) {
        if ([string]::IsNullOrWhiteSpace($line)) { continue }
        if ($line -notmatch '^(?<hash>[0-9a-fA-F]{64}) [ *](?<path>.+)$') {
            throw "Malformed SHA256SUMS line: '$line'"
        }
        $entries += [pscustomobject]@{
            Hash         = $Matches['hash'].ToLowerInvariant()
            RelativePath = $Matches['path']
        }
    }
    # Callers wrap the result in @() so zero or one entries still behave as arrays.
    $entries
}

function Test-Sha256Sums {
    <#
    .SYNOPSIS
    Verifies every entry of a manifest. Returns one problem string per mismatch/missing file; empty array when all is well.
    #>
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$SumsPath,
        [Parameter(Mandatory = $true)][string]$BaseDirectory
    )

    $problems = @()
    foreach ($entry in @(Read-Sha256Sums -Path $SumsPath)) {
        $candidate = Join-Path $BaseDirectory ($entry.RelativePath.Replace('/', [System.IO.Path]::DirectorySeparatorChar))
        if (-not (Test-Path -LiteralPath $candidate -PathType Leaf)) {
            $problems += "MISSING  $($entry.RelativePath)"
            continue
        }
        $actual = Get-FileSha256Hex -Path $candidate
        if ($actual -ne $entry.Hash) {
            $problems += "MISMATCH $($entry.RelativePath) (expected $($entry.Hash), actual $actual)"
        }
    }
    # Callers wrap the result in @() so zero or one problems still behave as arrays.
    $problems
}

function Add-GitHubOutput {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$Name,
        [Parameter(Mandatory = $true)][string]$Value
    )

    if ([string]::IsNullOrEmpty($env:GITHUB_OUTPUT)) { return }
    if ($Value -match "[\r\n]") { throw "Output '$Name' must be a single line." }
    [System.IO.File]::AppendAllText($env:GITHUB_OUTPUT, ("{0}={1}`n" -f $Name, $Value), (New-Object System.Text.UTF8Encoding($false)))
}

function Add-GitHubStepSummary {
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)][AllowEmptyString()][string[]]$Line)

    if ([string]::IsNullOrEmpty($env:GITHUB_STEP_SUMMARY)) { return }
    [System.IO.File]::AppendAllText($env:GITHUB_STEP_SUMMARY, (($Line -join "`n") + "`n"), (New-Object System.Text.UTF8Encoding($false)))
}

function Invoke-LoggedGroup {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$Title,
        [Parameter(Mandatory = $true)][scriptblock]$Body
    )

    if ($env:GITHUB_ACTIONS -eq 'true') { Write-Host "::group::$Title" } else { Write-Host "=== $Title ===" }
    try { & $Body }
    finally { if ($env:GITHUB_ACTIONS -eq 'true') { Write-Host '::endgroup::' } }
}
