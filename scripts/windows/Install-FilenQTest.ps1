# Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.
#requires -Version 5.1

<#
.SYNOPSIS
Installs a FilenQ TEST build (sideloaded, self-signed MSIX) after verifying it.

.DESCRIPTION
This is a test-build installer, not a product installer. What it does, in order:
  1. Checks the OS and that the package files match SHA256SUMS.txt (transfer/corruption check).
  2. Reads BUILD_INFO.json and checks the public certificate: thumbprint, validity, code-signing usage,
     subject equals the package publisher, and (when readable) that the package is signed by that certificate.
  3. Refuses to continue on a domain-joined / Azure AD joined / MDM-enrolled machine unless you pass
     -AcknowledgeManagedDevice. Do not use company devices without written authorization.
  4. Stops, before anything is changed, when a build of this package is already installed: Windows refuses
     a build with the same version and other contents over it. -ReplaceExisting removes the installed build
     first, and its per-user data is deleted with it.
  5. Adds ONLY the public certificate to Cert:\LocalMachine\TrustedPeople (needs an elevated prompt) after
     explicit consent (-AcceptCertificateTrust or typing TRUST). It never touches the Trusted Root store,
     never changes security policy, and never enables developer mode.
  6. Optionally (-InstallWindowsAppRuntime) downloads the Windows App Runtime installer from Microsoft,
     checks its Authenticode signature, and runs it.
  7. Installs the package with Add-AppxPackage and verifies the installed identity.

Remove everything again with Uninstall-FilenQTest.ps1 (-RemoveCertificate also removes the trust entry).

Use -WhatIf to see what would change without changing anything.

.PARAMETER PackageDirectory
Folder that contains BUILD_INFO.json, SHA256SUMS.txt, the .msixbundle and the .cer. Defaults to this script's folder.
.PARAMETER AcceptCertificateTrust
Consent to add the certificate to LocalMachine\TrustedPeople without an interactive prompt.
.PARAMETER InstallWindowsAppRuntime
Download and run Microsoft's Windows App Runtime installer for the version recorded in BUILD_INFO.json.
.PARAMETER AcknowledgeManagedDevice
Explicitly confirm that the installation on a managed (domain/AAD/MDM) device is authorized.
.PARAMETER ReplaceExisting
When a build of this package is already installed, remove it first. This also deletes the app's per-user data
under %LOCALAPPDATA%\Packages\<package family name>, so copy any logs you want to keep before using it.
.PARAMETER NonInteractive
Never prompt; fail instead when consent is missing.
.PARAMETER Launch
Start the app after a successful installation.
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$PackageDirectory = $PSScriptRoot,
    [switch]$AcceptCertificateTrust,
    [switch]$InstallWindowsAppRuntime,
    [switch]$AcknowledgeManagedDevice,
    [switch]$ReplaceExisting,
    [switch]$NonInteractive,
    [switch]$Launch
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

function Write-Step {
    param([string]$Message)
    Write-Host ''
    Write-Host ('==> ' + $Message) -ForegroundColor Cyan
}

function Get-Sha256Hex {
    param([string]$Path)
    (Get-FileHash -Algorithm SHA256 -LiteralPath $Path).Hash.ToLowerInvariant()
}

function Test-IsAdministrator {
    $principal = New-Object System.Security.Principal.WindowsPrincipal([System.Security.Principal.WindowsIdentity]::GetCurrent())
    $principal.IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Get-ManagedDeviceIndicator {
    $indicators = @()
    try {
        $system = Get-CimInstance -ClassName Win32_ComputerSystem
        if ($system.PartOfDomain) { $indicators += ('joined to Active Directory domain "{0}"' -f $system.Domain) }
    }
    catch { }
    if (Test-Path -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Control\CloudDomainJoin\JoinInfo') {
        $indicators += 'Azure AD / Entra ID joined'
    }
    try {
        $enrollmentRoot = 'HKLM:\SOFTWARE\Microsoft\Enrollments'
        if (Test-Path -LiteralPath $enrollmentRoot) {
            foreach ($key in @(Get-ChildItem -LiteralPath $enrollmentRoot -ErrorAction SilentlyContinue)) {
                $values = Get-ItemProperty -LiteralPath $key.PSPath -ErrorAction SilentlyContinue
                if ($null -ne $values -and ($values.PSObject.Properties.Name -contains 'ProviderID') -and $values.ProviderID) {
                    $indicators += ('MDM enrollment by provider "{0}"' -f $values.ProviderID)
                }
            }
        }
    }
    catch { }
    $indicators
}

function Get-CertificateUsageProblem {
    param([System.Security.Cryptography.X509Certificates.X509Certificate2]$Certificate, [string]$ExpectedThumbprint, [string]$ExpectedSubject)

    $problems = @()
    if ($Certificate.Thumbprint -ne $ExpectedThumbprint) {
        $problems += ('thumbprint {0} does not match BUILD_INFO.json ({1})' -f $Certificate.Thumbprint, $ExpectedThumbprint)
    }
    if ($Certificate.Subject -ne $ExpectedSubject) {
        $problems += ('subject "{0}" does not equal the package publisher "{1}"' -f $Certificate.Subject, $ExpectedSubject)
    }
    $now = Get-Date
    if ($now -lt $Certificate.NotBefore) { $problems += ('certificate is not valid before {0}' -f $Certificate.NotBefore) }
    if ($now -gt $Certificate.NotAfter) { $problems += ('certificate expired on {0}; build a new package' -f $Certificate.NotAfter) }
    $hasCodeSigning = $false
    foreach ($extension in $Certificate.Extensions) {
        if ($extension -is [System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]) {
            foreach ($oid in $extension.EnhancedKeyUsages) { if ($oid.Value -eq '1.3.6.1.5.5.7.3.3') { $hasCodeSigning = $true } }
        }
    }
    if (-not $hasCodeSigning) { $problems += 'certificate has no Code Signing extended key usage' }
    foreach ($extension in $Certificate.Extensions) {
        if ($extension -is [System.Security.Cryptography.X509Certificates.X509BasicConstraintsExtension] -and $extension.CertificateAuthority) {
            $problems += 'certificate is a CA certificate; refusing to trust a CA for a test package'
        }
    }
    $problems
}

# ---------------------------------------------------------------------------------------------------------------
Write-Step 'Checking the operating system'
if ($env:OS -ne 'Windows_NT') { throw 'This installer runs on Windows only.' }
$osVersion = [System.Environment]::OSVersion.Version
if ($osVersion.Build -lt 19041) { throw ('Windows 10 version 2004 (build 19041) or newer is required; this is build {0}.' -f $osVersion.Build) }
$cpuArchitecture = if ($env:PROCESSOR_ARCHITEW6432) { $env:PROCESSOR_ARCHITEW6432 } else { $env:PROCESSOR_ARCHITECTURE }
Write-Host ('Windows build {0}, processor architecture {1}' -f $osVersion.Build, $cpuArchitecture)
if ($cpuArchitecture -eq 'ARM64') { Write-Warning 'This is an x64 package; on ARM64 Windows it runs under emulation.' }
elseif ($cpuArchitecture -ne 'AMD64') { throw ('Unsupported processor architecture "{0}"; this package is x64.' -f $cpuArchitecture) }

if ($PSVersionTable.PSEdition -eq 'Core') {
    Import-Module -Name Appx -UseWindowsPowerShell -WarningAction SilentlyContinue
}

Write-Step 'Verifying package files (SHA256SUMS.txt)'
$PackageDirectory = (Resolve-Path -LiteralPath $PackageDirectory).Path
$sumsPath = Join-Path $PackageDirectory 'SHA256SUMS.txt'
$infoPath = Join-Path $PackageDirectory 'BUILD_INFO.json'
foreach ($required in @($sumsPath, $infoPath)) {
    if (-not (Test-Path -LiteralPath $required -PathType Leaf)) { throw ('Missing required file: ' + $required) }
}
$verifyProblems = @()
$checked = 0
foreach ($line in [System.IO.File]::ReadAllLines($sumsPath)) {
    if ([string]::IsNullOrWhiteSpace($line)) { continue }
    if ($line -notmatch '^(?<hash>[0-9a-fA-F]{64}) [ *](?<path>.+)$') { throw ('Malformed line in SHA256SUMS.txt: ' + $line) }
    $relative = $Matches['path']
    if ($relative -match '(^|/)\.\.(/|$)' -or [System.IO.Path]::IsPathRooted($relative)) { throw ('Refusing suspicious path in SHA256SUMS.txt: ' + $relative) }
    $candidate = Join-Path $PackageDirectory ($relative.Replace('/', '\'))
    if (-not (Test-Path -LiteralPath $candidate -PathType Leaf)) { $verifyProblems += ('missing: ' + $relative); continue }
    if ((Get-Sha256Hex -Path $candidate) -ne $Matches['hash'].ToLowerInvariant()) { $verifyProblems += ('hash mismatch: ' + $relative) }
    $checked++
}
if ($verifyProblems.Count -gt 0) { throw ("Package verification failed:`n  " + ($verifyProblems -join "`n  ")) }
Write-Host ('{0} files match SHA256SUMS.txt (this detects corruption; it does not prove who built the files).' -f $checked)

Write-Step 'Reading BUILD_INFO.json'
$info = [System.IO.File]::ReadAllText($infoPath) | ConvertFrom-Json
if ($info.schema -ne 1) { throw ('Unsupported BUILD_INFO.json schema version: ' + $info.schema) }
$bundlePath = Join-Path $PackageDirectory $info.package.file
$certificatePath = Join-Path $PackageDirectory $info.signing.certificateFile
Write-Host ('Package      : {0} {1} ({2})' -f $info.package.identityName, $info.package.version, $info.package.file)
Write-Host ('Family name  : {0}' -f $info.package.packageFamilyName)
Write-Host ('Source commit: {0}' -f $info.source.commit)
Write-Host ('Signing      : {0}, thumbprint {1}, valid until {2}' -f $info.signing.mode, $info.signing.thumbprint, $info.signing.notAfterUtc)
Write-Host ('Status       : {0}' -f $info.verification.summary)

Write-Step 'Checking the public certificate'
$certificate = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2($certificatePath)
$certificateProblems = @(Get-CertificateUsageProblem -Certificate $certificate -ExpectedThumbprint ([string]$info.signing.thumbprint) -ExpectedSubject ([string]$info.package.publisher))
if ($certificateProblems.Count -gt 0) { throw ("Certificate check failed:`n  " + ($certificateProblems -join "`n  ")) }
Write-Host ('Certificate OK: {0}, thumbprint {1}' -f $certificate.Subject, $certificate.Thumbprint)

$signature = Get-AuthenticodeSignature -LiteralPath $bundlePath
if ($null -ne $signature.SignerCertificate) {
    if ($signature.SignerCertificate.Thumbprint -ne $certificate.Thumbprint) {
        throw ('The package is signed by {0}, not by the certificate shipped with it ({1}). Do not install.' -f $signature.SignerCertificate.Thumbprint, $certificate.Thumbprint)
    }
    Write-Host ('Package signer matches the certificate (signature status before trust: {0}).' -f $signature.Status)
}
else {
    Write-Warning 'Could not read the package signature with Get-AuthenticodeSignature; Windows validates it during installation.'
}

Write-Step 'Checking for managed-device indicators'
$managed = @(Get-ManagedDeviceIndicator)
if ($managed.Count -gt 0) {
    foreach ($item in $managed) { Write-Warning ('This device is ' + $item) }
    if (-not $AcknowledgeManagedDevice) {
        throw 'Managed device detected. Installing a test build on a company device requires written authorization; re-run with -AcknowledgeManagedDevice only if you have it.'
    }
    Write-Warning 'Continuing because -AcknowledgeManagedDevice was supplied.'
}
else {
    Write-Host 'No domain, Azure AD or MDM indicators found.'
}

Write-Step 'Checking for an installed build of this package'
$installedBefore = @(Get-AppxPackage -Name $info.package.identityName | Where-Object { $_.PackageFamilyName -eq $info.package.packageFamilyName })
if ($installedBefore.Count -eq 0) {
    Write-Host 'No build of this package is installed.'
}
else {
    foreach ($item in $installedBefore) { Write-Host ('Installed now: {0} (version {1})' -f $item.PackageFullName, $item.Version) }
    if (-not $ReplaceExisting) {
        throw ('A build of this package is already installed. Windows refuses to put a build with the same version and other contents over it, so nothing was changed. ' +
            'Re-run with -ReplaceExisting, or run Uninstall-FilenQTest.ps1. Both delete the app''s per-user data under %LOCALAPPDATA%\Packages\{0}; copy any logs you want to keep first.' -f $info.package.packageFamilyName)
    }
    Write-Warning ('-ReplaceExisting: the installed build is removed just before the new one is installed, and the app''s per-user data under %LOCALAPPDATA%\Packages\{0} is deleted with it.' -f $info.package.packageFamilyName)
}

Write-Step 'Trusting the public certificate (LocalMachine\TrustedPeople)'
$store = New-Object System.Security.Cryptography.X509Certificates.X509Store('TrustedPeople', 'LocalMachine')
$store.Open('ReadOnly')
$alreadyTrusted = $store.Certificates.Find('FindByThumbprint', $certificate.Thumbprint, $false).Count -gt 0
$store.Close()
if ($alreadyTrusted) {
    Write-Host 'The certificate is already in LocalMachine\TrustedPeople.'
}
else {
    Write-Host 'About to add this PUBLIC certificate to LocalMachine\TrustedPeople. Windows will then accept ANY package signed with the matching'
    Write-Host 'private key. That key existed only on the CI build machine for this run and was deleted at the end of the job, and the certificate'
    Write-Host 'expires on the date shown above. Uninstall-FilenQTest.ps1 -RemoveCertificate removes the entry again.'
    if (-not $AcceptCertificateTrust) {
        if ($NonInteractive) { throw 'Certificate trust was not granted. Re-run with -AcceptCertificateTrust.' }
        $answer = Read-Host 'Type TRUST to continue, anything else aborts'
        if ($answer -cne 'TRUST') { throw 'Aborted by user; nothing was changed.' }
    }
    if (-not (Test-IsAdministrator)) { throw 'Adding a certificate to LocalMachine requires an elevated (Run as administrator) prompt.' }
    if ($PSCmdlet.ShouldProcess('Cert:\LocalMachine\TrustedPeople', ('Add certificate ' + $certificate.Thumbprint))) {
        $store.Open('ReadWrite')
        try { $store.Add($certificate) } finally { $store.Close() }
        Write-Host 'Certificate added.'
    }
}

if ($InstallWindowsAppRuntime) {
    Write-Step ('Installing Windows App Runtime {0} from Microsoft' -f $info.runtime.windowsAppSdkVersion)
    $installerUrl = [string]$info.runtime.installerUrl
    if ($installerUrl -notmatch '^https://aka\.ms/windowsappsdk/') { throw ('Refusing unexpected runtime installer URL: ' + $installerUrl) }
    if (-not (Test-IsAdministrator)) { throw 'Installing the Windows App Runtime needs an elevated prompt.' }
    $workDirectory = Join-Path ([System.IO.Path]::GetTempPath()) ('filenq-runtime-' + [Guid]::NewGuid().ToString('N'))
    $installerPath = Join-Path $workDirectory 'windowsappruntimeinstall-x64.exe'
    if ($PSCmdlet.ShouldProcess($installerUrl, 'Download, signature-check and run the Windows App Runtime installer')) {
        New-Item -ItemType Directory -Force -Path $workDirectory | Out-Null
        try {
            [System.Net.ServicePointManager]::SecurityProtocol = [System.Net.ServicePointManager]::SecurityProtocol -bor [System.Net.SecurityProtocolType]::Tls12
            Write-Host 'Downloading the installer (over 100 MB). No progress bar is shown on purpose: Windows PowerShell 5.1 downloads much more slowly with one.'
            $previousProgressPreference = $ProgressPreference
            $ProgressPreference = 'SilentlyContinue'
            try { Invoke-WebRequest -Uri $installerUrl -OutFile $installerPath -UseBasicParsing }
            finally { $ProgressPreference = $previousProgressPreference }
            $runtimeSignature = Get-AuthenticodeSignature -LiteralPath $installerPath
            if ($runtimeSignature.Status -ne 'Valid' -or $null -eq $runtimeSignature.SignerCertificate -or $runtimeSignature.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation') {
                throw ('The downloaded runtime installer is not validly signed by Microsoft Corporation (status {0}). Not running it.' -f $runtimeSignature.Status)
            }
            Write-Host ('Installer signature valid: {0}' -f $runtimeSignature.SignerCertificate.Subject)
            $process = Start-Process -FilePath $installerPath -ArgumentList '--quiet', '--force' -Wait -PassThru
            if ($process.ExitCode -ne 0) { throw ('Windows App Runtime installer exited with code {0}.' -f $process.ExitCode) }
            Write-Host 'Windows App Runtime installed.'
        }
        finally {
            Remove-Item -LiteralPath $workDirectory -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

Write-Step 'Installing the package'
$dependencyFiles = @()
$dependencyRoot = Join-Path $PackageDirectory 'Dependencies'
if (Test-Path -LiteralPath $dependencyRoot) {
    $dependencyFiles = @(Get-ChildItem -LiteralPath $dependencyRoot -Recurse -File | Where-Object { $_.Extension -in '.appx', '.msix' } | ForEach-Object { $_.FullName })
}
Write-Host ('Dependency packages: {0}' -f $dependencyFiles.Count)
foreach ($item in $installedBefore) {
    if ($PSCmdlet.ShouldProcess($item.PackageFullName, 'Remove-AppxPackage (also deletes its per-user data)')) {
        Remove-AppxPackage -Package $item.PackageFullName
        Write-Host ('Removed ' + $item.PackageFullName)
    }
}
if ($PSCmdlet.ShouldProcess($bundlePath, 'Add-AppxPackage')) {
    try {
        if ($dependencyFiles.Count -gt 0) { Add-AppxPackage -Path $bundlePath -DependencyPath $dependencyFiles }
        else { Add-AppxPackage -Path $bundlePath }
    }
    catch {
        Write-Host ''
        Write-Host ('Add-AppxPackage failed: ' + $_.Exception.Message) -ForegroundColor Red
        Write-Host 'Common causes:'
        Write-Host '  0x80073CF3  a framework dependency is missing -> re-run with -InstallWindowsAppRuntime'
        Write-Host '  0x80073CFB  another build with the same version is installed -> re-run with -ReplaceExisting (deletes the app''s data)'
        Write-Host '  0x800B0109 / 0x800B010A  the certificate is not trusted -> check LocalMachine\TrustedPeople'
        Write-Host '  0x80073CFF  sideloading is blocked by policy -> do NOT change policy; use a different authorized test device'
        Write-Host '  0x80073D05 / 0x80070020  the app is running or files are in use -> close it and retry'
        throw
    }

    Write-Step 'Verifying the installed package'
    $installed = @(Get-AppxPackage -Name $info.package.identityName | Where-Object { $_.PackageFamilyName -eq $info.package.packageFamilyName })
    if ($installed.Count -eq 0) { throw ('The package {0} is not installed after Add-AppxPackage.' -f $info.package.packageFamilyName) }
    $package = $installed | Sort-Object -Property Version -Descending | Select-Object -First 1
    Write-Host ('Installed: {0} {1} at {2}' -f $package.PackageFullName, $package.Architecture, $package.InstallLocation)
    if ([version]$package.Version -ne [version]$info.package.version) {
        throw ('Installed version {0} differs from BUILD_INFO.json ({1}).' -f $package.Version, $info.package.version)
    }
    $aumid = [string]$info.package.aumid
    Write-Host ''
    Write-Host 'Installed and verified. This proves the package registered; it does NOT prove the app works.'
    Write-Host ('Start it from the Start menu, or run:  explorer.exe shell:AppsFolder\{0}' -f $aumid)
    Write-Host ('Logs (when you report a problem): {0}\Packages\{1}\LocalState\' -f $env:LOCALAPPDATA, $info.package.packageFamilyName)
    if ($Launch) { Start-Process -FilePath 'explorer.exe' -ArgumentList ('shell:AppsFolder\' + $aumid) }
}
