# Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

<#
.SYNOPSIS
Fails the job when the TRX reports show that the tests did not run the way the job promises.

.DESCRIPTION
Unlike Write-TrxSummary.ps1 (a reporter that never changes a job result) this is a gate. It reads every *.trx file in
-ResultsDirectory and fails when

  * there is no report at all, or a report executed no test (a green exit code from an empty run proves nothing),
  * any test failed, errored, timed out or was aborted (the test runner's exit code already covers this; it is checked
    again so that the gate does not depend on a runner flag),
  * -FailOnNotExecuted is set and any test was not executed. Use it where every prerequisite is expected to exist, so a
    skipped integration test can never pass silently.

Without -FailOnNotExecuted, tests that were not executed are allowed but are named in the step summary together with
-NotExecutedExplanation, so that a green job cannot be mistaken for full coverage.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$ResultsDirectory,
    [string]$Title = 'Test results',
    [switch]$FailOnNotExecuted,
    [string]$NotExecutedExplanation = ''
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
. (Join-Path $PSScriptRoot 'FilenQ.CI.Common.ps1')

function Get-Count {
    param([System.Xml.XmlElement]$Counters, [string]$Name)
    if (-not $Counters.HasAttribute($Name)) { return 0 }
    return [int]$Counters.GetAttribute($Name)
}

$problems = New-Object System.Collections.Generic.List[string]
$rows = New-Object System.Collections.Generic.List[string]
$totalExecuted = 0
$totalPassed = 0
$totalNotExecuted = 0

$reports = @()
if (Test-Path -LiteralPath $ResultsDirectory -PathType Container) {
    $reports = @(Get-ChildItem -LiteralPath $ResultsDirectory -Filter '*.trx' -File | Sort-Object Name)
}
if ($reports.Count -eq 0) {
    $problems.Add("No TRX report was found in '$ResultsDirectory', so there is no evidence that any test ran.")
}

foreach ($report in $reports) {
    $xml = New-Object System.Xml.XmlDocument
    try { $xml.Load($report.FullName) }
    catch {
        $problems.Add(('{0} is not valid XML: {1}' -f $report.Name, $_.Exception.Message))
        continue
    }

    $counters = $xml.SelectSingleNode("//*[local-name()='ResultSummary']/*[local-name()='Counters']")
    if ($null -eq $counters) {
        $problems.Add(('{0} has no ResultSummary/Counters element.' -f $report.Name))
        continue
    }

    $total = Get-Count $counters 'total'
    $executed = Get-Count $counters 'executed'
    $passed = Get-Count $counters 'passed'
    $bad = (Get-Count $counters 'failed') + (Get-Count $counters 'error') + (Get-Count $counters 'timeout') + (Get-Count $counters 'aborted')
    $notExecuted = (Get-Count $counters 'notExecuted') + (Get-Count $counters 'inconclusive')

    $totalExecuted += $executed
    $totalPassed += $passed
    $totalNotExecuted += $notExecuted
    $rows.Add(('| {0} | {1} | {2} | {3} | {4} | {5} |' -f $report.Name, $total, $executed, $passed, $bad, $notExecuted))

    if ($executed -eq 0) {
        $problems.Add(('{0} executed no tests (total {1}, not executed {2}).' -f $report.Name, $total, $notExecuted))
    }
    if ($bad -gt 0) {
        $problems.Add(('{0} reports {1} failed, errored, timed-out or aborted test(s).' -f $report.Name, $bad))
    }
}

if ($FailOnNotExecuted -and $totalNotExecuted -gt 0) {
    $problems.Add(('{0} test(s) were not executed (skipped or inconclusive), but this job requires every test to run.' -f $totalNotExecuted))
}

$lines = New-Object System.Collections.Generic.List[string]
$lines.Add('### ' + $Title)
$lines.Add('')
if ($rows.Count -gt 0) {
    $lines.Add('| Report | Total | Executed | Passed | Failed | Not executed |')
    $lines.Add('| :--- | ---: | ---: | ---: | ---: | ---: |')
    foreach ($row in $rows) { $lines.Add($row) }
    $lines.Add(('| **All reports** | | **{0}** | **{1}** | | **{2}** |' -f $totalExecuted, $totalPassed, $totalNotExecuted))
    $lines.Add('')
}
if (-not $FailOnNotExecuted -and $totalNotExecuted -gt 0) {
    $lines.Add(('**{0} test(s) were not executed.** {1}' -f $totalNotExecuted, $NotExecutedExplanation).TrimEnd())
    $lines.Add('')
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
