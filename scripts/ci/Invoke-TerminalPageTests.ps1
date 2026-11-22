# Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

<#
.SYNOPSIS
Runs the node tests of the terminal page (filenq/tests/FilenQ.TerminalPage.Tests) and fails unless they all ran and passed.

.DESCRIPTION
The page that shows the terminal (src/Files.App/Assets/Terminal) is JavaScript. Its tests use node's own test runner (node:test) and
fakes for the page's environment, so they need no package and no browser: only a Node.js of at least version 20, which the CI runners
ship with. They prove what the page's script does against those fakes. They do not run xterm.js and they do not run WebView2; that is
tested on Windows by a person.

The gate reads node's TAP report, not only its exit code: no test file, no test, or a test that was skipped or marked "todo" is a
failure, so a typing mistake in a file name cannot turn this into a green step that tested nothing.

.PARAMETER MinimumTests
The least number of tests that must have run. A file that stops loading would otherwise only lower the count.

.PARAMETER TestFolder
The folder with the *.test.cjs files. Defaults to filenq/tests/FilenQ.TerminalPage.Tests of this repository.
#>
[CmdletBinding()]
param(
    [int]$MinimumTests = 50,
    [string]$TestFolder
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
. (Join-Path $PSScriptRoot 'FilenQ.CI.Common.ps1')

if ([string]::IsNullOrEmpty($TestFolder)) {
    $repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
    $TestFolder = Join-PathParts -Base $repoRoot -Part @('filenq', 'tests', 'FilenQ.TerminalPage.Tests')
}

$problems = New-Object System.Collections.Generic.List[string]
$lines = New-Object System.Collections.Generic.List[string]
$lines.Add('### Terminal page tests (node)')
$lines.Add('')

$node = Get-Command -Name 'node' -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
if ($null -eq $node) {
    $problems.Add('node was not found on the path, so the page tests did not run.')
}
else {
    $version = (& $node.Source --version).Trim()
    $major = 0
    if ($version -notmatch '^v(\d+)\.' -or -not [int]::TryParse($Matches[1], [ref]$major) -or $major -lt 20) {
        $problems.Add("node $version is older than 20, which the tests need (node:test with the tap reporter).")
    }
    else {
        $files = @(Get-ChildItem -LiteralPath $TestFolder -Filter '*.test.cjs' -File | Sort-Object Name | ForEach-Object { $_.FullName })
        if ($files.Count -eq 0) {
            $problems.Add("There is no *.test.cjs file in '$TestFolder'.")
        }
        else {
            # Windows PowerShell 5.1 turns a native command's stderr into a terminating error when the preference is Stop.
            $previousPreference = $ErrorActionPreference
            $ErrorActionPreference = 'Continue'
            try {
                $report = & $node.Source --test --test-reporter=tap @files 2>&1 | ForEach-Object { [string]$_ }
                $exitCode = $LASTEXITCODE
            }
            finally {
                $ErrorActionPreference = $previousPreference
            }
            $report | ForEach-Object { Write-Host $_ }

            $tests = 0
            $passed = 0
            $failed = 0
            $skipped = 0
            $todo = 0
            foreach ($line in $report) {
                if ($line -match '^# tests (\d+)$') { $tests = [int]$Matches[1] }
                elseif ($line -match '^# pass (\d+)$') { $passed = [int]$Matches[1] }
                elseif ($line -match '^# fail (\d+)$') { $failed = [int]$Matches[1] }
                elseif ($line -match '^# skipped (\d+)$') { $skipped = [int]$Matches[1] }
                elseif ($line -match '^# todo (\d+)$') { $todo = [int]$Matches[1] }
            }

            $lines.Add(('node {0}: {1} test(s) in {2} file(s): {3} passed, {4} failed, {5} skipped, {6} todo.' -f $version, $tests, $files.Count, $passed, $failed, $skipped, $todo))
            $lines.Add('')

            if ($exitCode -ne 0) { $problems.Add("node exited with code $exitCode.") }
            if ($failed -ne 0) { $problems.Add("$failed test(s) failed.") }
            if ($skipped -ne 0 -or $todo -ne 0) { $problems.Add("$skipped test(s) were skipped and $todo marked todo; none may be.") }
            if ($tests -lt $MinimumTests) { $problems.Add("Only $tests test(s) ran; at least $MinimumTests are expected.") }
            if ($passed -ne $tests) { $problems.Add("$passed of $tests test(s) passed.") }
        }
    }
}

if ($problems.Count -gt 0) {
    $lines.Add('**Gate failed:**')
    $lines.Add('')
    foreach ($problem in $problems) { $lines.Add('* ' + $problem) }
    $lines.Add('')
}

Add-GitHubStepSummary -Line $lines.ToArray()

if ($problems.Count -gt 0) {
    foreach ($problem in $problems) { Write-Host ('::error::' + $problem) }
    exit 1
}

$lines | ForEach-Object { Write-Host $_ }
exit 0
