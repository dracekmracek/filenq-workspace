# Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.
#requires -Version 5.1

<#
.SYNOPSIS
CI only: exercises the tester installer and uninstaller on a Windows runner after the package has been installed once.

.DESCRIPTION
Run it on a Windows machine (a hosted runner) on which Install-FilenQTest.ps1 has already installed the package that
-PackageDirectory describes. It checks, in this order, and stops with a plain message at the first check that fails:
  1. the package is installed (the precondition, set up by the install step of the job);
  2. a second install WITHOUT -ReplaceExisting stops with the "already installed" message and changes nothing;
  3. Uninstall-FilenQTest.ps1 -WhatIf removes nothing;
  4. an install WITH -ReplaceExisting succeeds, and the package is installed again with the version of BUILD_INFO.json;
  5. Uninstall-FilenQTest.ps1 -RemoveCertificate removes the package and the certificate trust entry;
  6. Install-FilenQTest.ps1 -WhatIf installs no package and adds no certificate.
The machine ends as it was before the first install, except for the Windows App Runtime, which nothing here removes.

What a pass shows: those paths of the two scripts behave so on that runner, under the Windows PowerShell that runs this file.
What it does not show: the refusal on a managed device and the interactive TRUST question (CI passes -AcknowledgeManagedDevice
and -AcceptCertificateTrust), another machine, or anything about the application itself.

.PARAMETER PackageDirectory
Folder with the tester package (BUILD_INFO.json, Install-FilenQTest.ps1, Uninstall-FilenQTest.ps1, the bundle and the certificate).
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$PackageDirectory
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
. (Join-Path $PSScriptRoot 'FilenQ.CI.Common.ps1')

if ($env:OS -ne 'Windows_NT') { throw 'This script runs on Windows only (it installs and removes an MSIX package).' }

$PackageDirectory = (Resolve-Path -LiteralPath $PackageDirectory).Path
$installScript = Join-Path $PackageDirectory 'Install-FilenQTest.ps1'
$uninstallScript = Join-Path $PackageDirectory 'Uninstall-FilenQTest.ps1'
$info = [System.IO.File]::ReadAllText((Join-Path $PackageDirectory 'BUILD_INFO.json')) | ConvertFrom-Json
$thumbprint = [string]$info.signing.thumbprint

function Get-InstalledPackage {
    @(Get-AppxPackage -Name $info.package.identityName | Where-Object { $_.PackageFamilyName -eq $info.package.packageFamilyName })
}

function Get-TrustedCopy {
    $store = New-Object System.Security.Cryptography.X509Certificates.X509Store('TrustedPeople', 'LocalMachine')
    $store.Open('ReadOnly')
    try { @($store.Certificates.Find('FindByThumbprint', $thumbprint, $false)) }
    finally { $store.Close() }
}

$rows = New-Object System.Collections.Generic.List[string]
$failure = $null

function Write-CheckRow {
    param([string]$Name, [bool]$Passed, [string]$Detail)
    $mark = if ($Passed) { 'passed' } else { '**FAILED**' }
    $rows.Add(('| {0} | {1} | {2} |' -f $Name, $mark, $Detail))
    Write-Host ('[{0}] {1}: {2}' -f $(if ($Passed) { 'ok' } else { 'FAIL' }), $Name, $Detail)
    if (-not $Passed) { throw ('Check failed: {0} ({1})' -f $Name, $Detail) }
}

try {
    $before = @(Get-InstalledPackage)
    Write-CheckRow -Name '1. the package is installed (precondition)' -Passed ($before.Count -eq 1) -Detail ('{0} installed build(s): {1}' -f $before.Count, (($before | ForEach-Object { $_.PackageFullName }) -join ', '))
    $fullNameBefore = $before[0].PackageFullName

    $refusal = $null
    try { & $installScript -PackageDirectory $PackageDirectory -AcceptCertificateTrust -AcknowledgeManagedDevice -NonInteractive }
    catch { $refusal = $_.Exception.Message }
    $afterRefusal = @(Get-InstalledPackage)
    $refusedOk = ($null -ne $refusal) -and ($refusal -match 'already installed') -and ($afterRefusal.Count -eq 1) -and ($afterRefusal[0].PackageFullName -eq $fullNameBefore)
    $refusalShort = if ($null -eq $refusal) { 'the installer did not stop' } else { $refusal.Substring(0, [Math]::Min(90, $refusal.Length)) }
    Write-CheckRow -Name '2. a second install without -ReplaceExisting stops and changes nothing' -Passed $refusedOk -Detail $refusalShort

    & $uninstallScript -PackageDirectory $PackageDirectory -WhatIf
    $afterWhatIf = @(Get-InstalledPackage)
    Write-CheckRow -Name '3. uninstall -WhatIf removes nothing' -Passed ($afterWhatIf.Count -eq 1) -Detail ('{0} installed build(s) after it' -f $afterWhatIf.Count)

    & $installScript -PackageDirectory $PackageDirectory -AcceptCertificateTrust -AcknowledgeManagedDevice -NonInteractive -ReplaceExisting
    $afterReplace = @(Get-InstalledPackage)
    $replacedOk = ($afterReplace.Count -eq 1) -and ([version]$afterReplace[0].Version -eq [version]$info.package.version)
    Write-CheckRow -Name '4. install with -ReplaceExisting installs the build again' -Passed $replacedOk -Detail ('{0} installed build(s), version {1}' -f $afterReplace.Count, $(if ($afterReplace.Count -gt 0) { $afterReplace[0].Version } else { 'none' }))

    & $uninstallScript -PackageDirectory $PackageDirectory -RemoveCertificate
    $afterUninstall = @(Get-InstalledPackage)
    $trustedAfter = @(Get-TrustedCopy)
    Write-CheckRow -Name '5. uninstall -RemoveCertificate removes the package and the certificate' -Passed (($afterUninstall.Count -eq 0) -and ($trustedAfter.Count -eq 0)) -Detail ('{0} installed build(s), {1} trusted copy(ies) of the certificate' -f $afterUninstall.Count, $trustedAfter.Count)

    & $installScript -PackageDirectory $PackageDirectory -AcceptCertificateTrust -AcknowledgeManagedDevice -NonInteractive -WhatIf
    $afterDryRun = @(Get-InstalledPackage)
    $trustedDryRun = @(Get-TrustedCopy)
    Write-CheckRow -Name '6. install -WhatIf installs nothing and trusts nothing' -Passed (($afterDryRun.Count -eq 0) -and ($trustedDryRun.Count -eq 0)) -Detail ('{0} installed build(s), {1} trusted copy(ies) of the certificate' -f $afterDryRun.Count, $trustedDryRun.Count)
}
catch {
    $failure = $_.Exception.Message
}
finally {
    $lines = New-Object System.Collections.Generic.List[string]
    $lines.Add('### Installer round trip on the runner (second install, replace, uninstall)')
    $lines.Add('')
    $lines.Add('| Check | Result | Detail |')
    $lines.Add('| :--- | :--- | :--- |')
    foreach ($row in $rows) { $lines.Add($row) }
    $lines.Add('')
    if ($null -ne $failure) { $lines.Add('Stopped at the first failure: ' + $failure) }
    else { $lines.Add('All six checks passed on this runner. They do not cover a managed-device refusal, the interactive TRUST question, or another machine.') }
    $lines.Add('')
    Add-GitHubStepSummary -Line $lines.ToArray()
}

if ($null -ne $failure) { throw $failure }
