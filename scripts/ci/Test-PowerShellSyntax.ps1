# Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

<#
.SYNOPSIS
Static quality gate for the FilenQ PowerShell scripts (runs under PowerShell 7 on any OS).

.DESCRIPTION
Checks, for every *.ps1 under scripts/:
  1. it parses without errors;
  2. it is pure ASCII (Windows PowerShell 5.1 reads BOM-less files as ANSI, so non-ASCII characters corrupt strings);
  3. for the scripts that must run on Windows PowerShell 5.1 (-Compat51Path), it uses no PowerShell 7-only syntax or
     cmdlet parameters (ternary, ??, ?., &&/||, ForEach-Object -Parallel, ConvertFrom-Json -AsHashtable, ...);
  4. for the same scripts, every namespace-qualified .NET type they name exists. A wrong namespace parses fine and fails only
     when the line runs, which for the Windows scripts is on a Windows machine (the tester installer once named
     System.Security.Cryptography.X509Store instead of System.Security.Cryptography.X509Certificates.X509Store).

This is a syntax check. It does NOT prove the scripts behave correctly on Windows.
#>
[CmdletBinding()]
param(
    [string]$Root = (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)),
    [string[]]$Compat51Path = @('scripts/windows/Install-FilenQTest.ps1', 'scripts/windows/Uninstall-FilenQTest.ps1', 'scripts/windows/Build-Local.ps1', 'scripts/ci/FilenQ.CI.Common.ps1', 'scripts/ci/Test-InstallerRoundTrip.ps1', 'scripts/perf/New-SyntheticFixture.ps1')
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$failures = New-Object System.Collections.Generic.List[string]
$scriptsRoot = Join-Path $Root 'scripts'
$scriptFiles = @(Get-ChildItem -LiteralPath $scriptsRoot -Recurse -File -Filter '*.ps1' | Sort-Object -Property FullName)
Write-Host ('Checking {0} PowerShell files under {1}' -f $scriptFiles.Count, $scriptsRoot)

$ps7OnlyParameters = @{
    'foreach-object'      = @('parallel')
    'convertfrom-json'    = @('ashashtable', 'depth')
    'convertto-json'      = @('escapehandling')
    'get-content'         = @('asbytestream')
    'invoke-webrequest'   = @('skipcertificatecheck', 'skiphttperrorcheck', 'sslprotocol')
    'invoke-restmethod'   = @('skipcertificatecheck', 'skiphttperrorcheck', 'sslprotocol')
    'sort-object'         = @('stable')
}
$ps7OnlyCommands = @('join-string', 'test-json', 'get-error')
$ps7OnlyVariables = @('iswindows', 'islinux', 'ismacos', 'iscoreclr')
$ps7OnlyEncodings = @('utf8nobom', 'utf8bom')

function Find-Ps7OnlySyntax {
    param([System.Management.Automation.Language.Ast]$Ast)

    $hits = New-Object System.Collections.Generic.List[string]
    foreach ($node in $Ast.FindAll({ param($candidate) $true }, $true)) {
        $line = $node.Extent.StartLineNumber
        $typeName = $node.GetType().Name
        switch ($typeName) {
            'TernaryExpressionAst' { $hits.Add("line ${line}: ternary operator ( ? : )") }
            'PipelineChainAst' { $hits.Add("line ${line}: pipeline chain operator ( && or || )") }
            'BinaryExpressionAst' { if ("$($node.Operator)" -eq 'QuestionQuestion') { $hits.Add("line ${line}: null-coalescing operator ( ?? )") } }
            'AssignmentStatementAst' { if ("$($node.Operator)" -in 'QuestionQuestionEquals', 'QuestionDotEquals') { $hits.Add("line ${line}: null-coalescing assignment ( ??= )") } }
            'MemberExpressionAst' { if (($node.PSObject.Properties.Name -contains 'NullConditional') -and $node.NullConditional) { $hits.Add("line ${line}: null-conditional member access ( ?. )") } }
            'InvokeMemberExpressionAst' { if (($node.PSObject.Properties.Name -contains 'NullConditional') -and $node.NullConditional) { $hits.Add("line ${line}: null-conditional method call ( ?. )") } }
            'IndexExpressionAst' { if (($node.PSObject.Properties.Name -contains 'NullConditional') -and $node.NullConditional) { $hits.Add("line ${line}: null-conditional index ( ?[ ] )") } }
            'VariableExpressionAst' { if ($node.VariablePath.UserPath.ToLowerInvariant() -in $ps7OnlyVariables) { $hits.Add("line ${line}: PowerShell 6+ automatic variable `$$($node.VariablePath.UserPath)") } }
            'CommandAst' {
                $commandName = $node.GetCommandName()
                if ($commandName) {
                    $lower = $commandName.ToLowerInvariant()
                    if ($lower -in $ps7OnlyCommands) { $hits.Add("line ${line}: PowerShell 7-only command $commandName") }
                    $parameterNames = @($node.CommandElements | Where-Object { $_ -is [System.Management.Automation.Language.CommandParameterAst] } | ForEach-Object { $_.ParameterName.ToLowerInvariant() })
                    if ($ps7OnlyParameters.ContainsKey($lower)) {
                        foreach ($parameterName in $parameterNames) {
                            if ($ps7OnlyParameters[$lower] -contains $parameterName) { $hits.Add("line ${line}: $commandName -$parameterName is PowerShell 7-only") }
                        }
                    }
                    $elements = @($node.CommandElements)
                    for ($i = 0; $i -lt $elements.Count - 1; $i++) {
                        $element = $elements[$i]
                        if ($element -is [System.Management.Automation.Language.CommandParameterAst] -and $element.ParameterName -eq 'Encoding') {
                            $valueText = "$($elements[$i + 1].Extent.Text)".Trim('"', "'").ToLowerInvariant()
                            if ($valueText -in $ps7OnlyEncodings) { $hits.Add("line ${line}: -Encoding $valueText is PowerShell 7-only") }
                        }
                    }
                }
            }
        }
    }
    $hits.ToArray()
}

function Find-UnresolvedTypes {
    param([System.Management.Automation.Language.Ast]$Ast)

    # Only namespace-qualified names: a script may define a type of its own with Add-Type, and that has no namespace to get wrong.
    $names = New-Object 'System.Collections.Generic.SortedSet[string]'
    foreach ($node in $Ast.FindAll({ param($candidate) $candidate -is [System.Management.Automation.Language.TypeExpressionAst] -or $candidate -is [System.Management.Automation.Language.TypeConstraintAst] }, $true)) {
        [void]$names.Add($node.TypeName.FullName)
    }
    foreach ($node in $Ast.FindAll({ param($candidate) $candidate -is [System.Management.Automation.Language.CommandAst] }, $true)) {
        if ($node.GetCommandName() -ne 'New-Object') { continue }
        foreach ($element in @($node.CommandElements | Select-Object -Skip 1)) {
            if ($element -is [System.Management.Automation.Language.StringConstantExpressionAst]) { [void]$names.Add($element.Value); break }
        }
    }

    $unresolved = New-Object System.Collections.Generic.List[string]
    foreach ($name in $names) {
        if ($name.IndexOf('.') -lt 0) { continue }
        $found = $null
        try { $found = [System.Management.Automation.LanguagePrimitives]::ConvertTo($name, [type]) } catch { $found = $null }
        if ($null -eq $found) { $unresolved.Add($name) }
    }
    $unresolved.ToArray()
}

foreach ($file in $scriptFiles) {
    $relative = $file.FullName.Substring($Root.TrimEnd('\', '/').Length).TrimStart('\', '/').Replace('\', '/')

    $bytes = [System.IO.File]::ReadAllBytes($file.FullName)
    $nonAscii = @($bytes | Where-Object { $_ -gt 127 }).Count
    if ($nonAscii -gt 0) { $failures.Add("${relative}: contains $nonAscii non-ASCII byte(s)") }

    $tokens = $null
    $parseErrors = $null
    $ast = [System.Management.Automation.Language.Parser]::ParseFile($file.FullName, [ref]$tokens, [ref]$parseErrors)
    if ($parseErrors -and $parseErrors.Count -gt 0) {
        foreach ($parseError in $parseErrors) { $failures.Add(('{0}: line {1}: {2}' -f $relative, $parseError.Extent.StartLineNumber, $parseError.Message)) }
        continue
    }

    if ($Compat51Path -contains $relative) {
        foreach ($hit in @(Find-Ps7OnlySyntax -Ast $ast)) { $failures.Add("${relative}: $hit") }
        foreach ($typeName in @(Find-UnresolvedTypes -Ast $ast)) { $failures.Add("${relative}: the .NET type [$typeName] does not exist (wrong namespace?)") }
        Write-Host ('  parsed + 5.1-compat + types checked: {0}' -f $relative)
    }
    else {
        Write-Host ('  parsed: {0}' -f $relative)
    }
}

if ($failures.Count -gt 0) {
    Write-Host ''
    Write-Host 'FAILURES:' -ForegroundColor Red
    $failures | ForEach-Object { Write-Host ('  ' + $_) -ForegroundColor Red }
    exit 1
}
Write-Host ''
Write-Host 'PowerShell syntax gate passed.'
