# Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

<#
.SYNOPSIS
Fails when a NativeAOT publish log contains trim/AOT analysis warnings, or when it shows no evidence that the native
compiler ran at all.

.DESCRIPTION
ILC prints one line per warning, for example "ILC : Trim analysis warning IL2080: ..." or "... AOT analysis warning IL3050: ...".
Any IL warning means that code reachable from the probe may break in an AOT-compiled process, so the job fails and a human
decides (fix it, or document why it is acceptable). Nothing is allow-listed here.

The check for ILC's own progress line matters as much: if PublishAot were silently ignored, the publish would be an ordinary
one that has no AOT warnings, and "no warnings" would be a false green. (This really happens: a misspelled property or an
unapplied edit gives a normal managed publish with exit code 0.)

The progress line is printed only when ILC actually runs. An incremental publish that finds its native object up to date skips
ILC and prints nothing, and so does "--no-incremental". A fresh CI checkout always runs ILC. Locally, delete the probe's obj/
directory before publishing if you want to run this gate on the log.

Other warnings (for example the C++ linker's module-cache notes on macOS) are not AOT analysis results and are ignored.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$LogPath,
    [string]$Title = 'NativeAOT publish',
    [string]$NativeCompilerEvidence = 'Generating native code'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
. (Join-Path $PSScriptRoot 'FilenQ.CI.Common.ps1')

$problems = New-Object System.Collections.Generic.List[string]
$lines = New-Object System.Collections.Generic.List[string]
$lines.Add('### ' + $Title)
$lines.Add('')

if (-not (Test-Path -LiteralPath $LogPath -PathType Leaf)) {
    $problems.Add("The publish log '$LogPath' does not exist, so there is no evidence about AOT warnings.")
}
else {
    $text = [System.IO.File]::ReadAllText($LogPath)

    if ($text.IndexOf($NativeCompilerEvidence, [System.StringComparison]::Ordinal) -lt 0) {
        $problems.Add("The log does not contain '$NativeCompilerEvidence', so the native compiler did not run and 'no warnings' would mean nothing.")
    }

    $found = [System.Text.RegularExpressions.Regex]::Matches($text, 'warning (IL\d{4}):')
    if ($found.Count -gt 0) {
        $byCode = @{}
        foreach ($match in $found) {
            $code = $match.Groups[1].Value
            if ($byCode.ContainsKey($code)) { $byCode[$code]++ } else { $byCode[$code] = 1 }
        }
        $summary = ($byCode.Keys | Sort-Object | ForEach-Object { '{0} x{1}' -f $_, $byCode[$_] }) -join ', '
        $problems.Add(('{0} trim/AOT analysis warning(s): {1}. Read the publish log artifact.' -f $found.Count, $summary))
    }
    else {
        $lines.Add('No trim/AOT analysis warnings (IL2xxx/IL3xxx) were reported for the code reachable from the probe.')
        $lines.Add('')
    }
}

if ($problems.Count -gt 0) {
    $lines.Add('**Gate failed:**')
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
