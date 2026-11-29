# Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.
#requires -Version 5.1

<#
.SYNOPSIS
Removes a FilenQ TEST build installed by Install-FilenQTest.ps1.

.DESCRIPTION
Removes the installed package. Uninstalling an MSIX app also deletes its per-user data under
%LOCALAPPDATA%\Packages\<package family name>, so copy any logs you want to keep BEFORE running this.

With -RemoveCertificate it also removes the test certificate from Cert:\LocalMachine\TrustedPeople
(needs an elevated prompt). It never touches any other certificate, the Windows App Runtime, or any policy.

.PARAMETER PackageDirectory
Folder that contains BUILD_INFO.json. Defaults to this script's folder.
.PARAMETER RemoveCertificate
Also remove the test certificate trust entry that Install-FilenQTest.ps1 added.
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$PackageDirectory = $PSScriptRoot,
    [switch]$RemoveCertificate
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

if ($env:OS -ne 'Windows_NT') { throw 'This script runs on Windows only.' }
if ($PSVersionTable.PSEdition -eq 'Core') { Import-Module -Name Appx -UseWindowsPowerShell -WarningAction SilentlyContinue }

$infoPath = Join-Path (Resolve-Path -LiteralPath $PackageDirectory).Path 'BUILD_INFO.json'
if (-not (Test-Path -LiteralPath $infoPath -PathType Leaf)) { throw ('BUILD_INFO.json not found next to this script: ' + $infoPath) }
$info = [System.IO.File]::ReadAllText($infoPath) | ConvertFrom-Json
if ($info.schema -ne 1) { throw ('Unsupported BUILD_INFO.json schema version: ' + $info.schema) }

$packages = @(Get-AppxPackage -Name $info.package.identityName | Where-Object { $_.PackageFamilyName -eq $info.package.packageFamilyName })
if ($packages.Count -eq 0) {
    Write-Host ('Package family {0} is not installed for this user.' -f $info.package.packageFamilyName)
}
foreach ($package in $packages) {
    if ($PSCmdlet.ShouldProcess($package.PackageFullName, 'Remove-AppxPackage (also deletes its per-user data)')) {
        Remove-AppxPackage -Package $package.PackageFullName
        Write-Host ('Removed ' + $package.PackageFullName)
    }
}

if ($RemoveCertificate) {
    $thumbprint = [string]$info.signing.thumbprint
    if ($thumbprint -notmatch '^[0-9A-Fa-f]{40}$') { throw 'BUILD_INFO.json contains an invalid certificate thumbprint.' }
    $store = New-Object System.Security.Cryptography.X509Certificates.X509Store('TrustedPeople', 'LocalMachine')
    $store.Open('ReadOnly')
    $trustedCopies = @($store.Certificates.Find('FindByThumbprint', $thumbprint, $false))
    $store.Close()
    if ($trustedCopies.Count -eq 0) {
        Write-Host 'The test certificate is not in LocalMachine\TrustedPeople.'
    }
    else {
        $principal = New-Object System.Security.Principal.WindowsPrincipal([System.Security.Principal.WindowsIdentity]::GetCurrent())
        if (-not $principal.IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)) {
            throw 'Removing a certificate from LocalMachine requires an elevated (Run as administrator) prompt.'
        }
        if ($PSCmdlet.ShouldProcess('Cert:\LocalMachine\TrustedPeople', ('Remove certificate ' + $thumbprint))) {
            $store.Open('ReadWrite')
            try { foreach ($certificate in $trustedCopies) { $store.Remove($certificate) } } finally { $store.Close() }
            Write-Host ('Removed certificate {0} from LocalMachine\TrustedPeople.' -f $thumbprint)
        }
    }
}
else {
    Write-Host 'The test certificate trust entry was left in place. Use -RemoveCertificate to remove it.'
}
