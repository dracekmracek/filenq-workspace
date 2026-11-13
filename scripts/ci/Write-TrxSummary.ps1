# Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

<#
.SYNOPSIS
Writes the real counts from a TRX test report into the GitHub step summary.

.DESCRIPTION
Reporter only: it never changes a job result. If no TRX exists it says so plainly instead of implying a pass.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$TrxPath,
    [string]$Title = 'Test results'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
. (Join-Path $PSScriptRoot 'FilenQ.CI.Common.ps1')

if (-not (Test-Path -LiteralPath $TrxPath -PathType Leaf)) {
    Add-GitHubStepSummary -Line @(('### ' + $Title), '', 'No TRX report was produced, so there are no test results to show. Check the job log and the diagnostics artifact.', '')
    Write-Host "No TRX report at $TrxPath"
    exit 0
}

$xml = New-Object System.Xml.XmlDocument
$xml.Load($TrxPath)
$summary = $xml.SelectSingleNode("//*[local-name()='ResultSummary']")
$counters = $xml.SelectSingleNode("//*[local-name()='ResultSummary']/*[local-name()='Counters']")
if ($null -eq $summary -or $null -eq $counters) {
    Add-GitHubStepSummary -Line @(('### ' + $Title), '', 'The TRX file has no ResultSummary/Counters element.', '')
    exit 0
}

$names = 'total', 'executed', 'passed', 'failed', 'error', 'timeout', 'aborted', 'inconclusive', 'notExecuted'
$lines = New-Object System.Collections.Generic.List[string]
$lines.Add('### ' + $Title)
$lines.Add('')
$lines.Add(('Overall outcome reported by the runner: **{0}**' -f $summary.GetAttribute('outcome')))
$lines.Add('')
$lines.Add('| Counter | Value |')
$lines.Add('| :--- | ---: |')
foreach ($name in $names) {
    if ($counters.HasAttribute($name)) { $lines.Add(('| {0} | {1} |' -f $name, $counters.GetAttribute($name))) }
}

$failed = @($xml.SelectNodes("//*[local-name()='UnitTestResult'][@outcome='Failed']"))
if ($failed.Count -gt 0) {
    $lines.Add('')
    $lines.Add('Failed tests (first 20):')
    $lines.Add('')
    foreach ($result in ($failed | Select-Object -First 20)) {
        $message = ''
        $messageNode = $result.SelectSingleNode(".//*[local-name()='ErrorInfo']/*[local-name()='Message']")
        if ($null -ne $messageNode) {
            $message = ($messageNode.InnerText -replace '\s+', ' ')
            if ($message.Length -gt 300) { $message = $message.Substring(0, 300) + '...' }
        }
        $lines.Add(('* `{0}` - {1}' -f $result.GetAttribute('testName'), $message))
    }
}
$lines.Add('')
Add-GitHubStepSummary -Line $lines.ToArray()
$lines | ForEach-Object { Write-Host $_ }
exit 0
