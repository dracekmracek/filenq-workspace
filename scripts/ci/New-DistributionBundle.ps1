# Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

<#
.SYNOPSIS
Assembles the tester-facing artifact from the MSBuild package output.

.DESCRIPTION
Produces, in -OutputDirectory:
  <package>.msixbundle (or .msix)   the signed package, exactly as MSBuild produced it
  Dependencies\<arch>\*.appx        sideload framework dependencies for x64/neutral only
  FilenQ-CI-Signing.cer             PUBLIC certificate (the private key never leaves the build job)
  Install-FilenQTest.ps1, Uninstall-FilenQTest.ps1
  BUILD_INFO.json                   facts about this build (identity, signer, commit, CI run, honest status)
  RUN_WINDOWS.md                    run-specific instructions generated from scripts\windows\RUN_WINDOWS.template.md
  SHA256SUMS.txt                    sha256sum-compatible manifest of everything above

The package identity is read from the produced bundle itself, and the package family name is computed with the
documented publisher-id algorithm (validated against upstream's known value for CN=Files).

BUILD_INFO.json deliberately states that no human Windows test has happened. It must never be changed to claim
success on behalf of a test that did not run.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$AppxPackageDirectory,
    [Parameter(Mandatory = $true)][string]$CertificatePath,
    [Parameter(Mandatory = $true)][string]$ExpectedThumbprint,
    [Parameter(Mandatory = $true)][string]$OutputDirectory,
    [Parameter(Mandatory = $true)][string]$RepoRoot,
    [string]$Configuration = 'Release',
    [string]$Platform = 'x64',
    [string]$UseSatoriGC = 'true',
    [string]$CertificateNotAfterUtc = ''
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
. (Join-Path $PSScriptRoot 'FilenQ.CI.Common.ps1')
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Get-EnvOrDefault {
    param([string]$Name, [string]$Default = '')
    $value = [System.Environment]::GetEnvironmentVariable($Name)
    if ([string]::IsNullOrEmpty($value)) { $Default } else { $value }
}

function Get-PackageIdentity {
    <#
    .SYNOPSIS
    Reads Name, Publisher, Version (and architectures for bundles) from an .msixbundle or .msix without extracting it.
    #>
    param([string]$PackagePath)

    $zip = [System.IO.Compression.ZipFile]::OpenRead($PackagePath)
    try {
        $entryName = if ($PackagePath -match '\.(msixbundle|appxbundle)$') { 'AppxMetadata/AppxBundleManifest.xml' } else { 'AppxManifest.xml' }
        $entry = $zip.GetEntry($entryName)
        if ($null -eq $entry) { throw "Entry '$entryName' not found in $PackagePath" }
        $reader = New-Object System.IO.StreamReader($entry.Open())
        try { $xml = New-Object System.Xml.XmlDocument; $xml.LoadXml($reader.ReadToEnd()) } finally { $reader.Dispose() }
    }
    finally {
        $zip.Dispose()
    }
    $identity = $xml.SelectSingleNode("//*[local-name()='Identity']")
    if ($null -eq $identity) { throw "No Identity element in the manifest of $PackagePath" }
    $architectures = @($xml.SelectNodes("//*[local-name()='Package'][@Type='application']") | ForEach-Object { $_.GetAttribute('Architecture') } | Where-Object { $_ })
    [pscustomobject]@{
        Name          = $identity.GetAttribute('Name')
        Publisher     = $identity.GetAttribute('Publisher')
        Version       = $identity.GetAttribute('Version')
        Architectures = $architectures
    }
}

$RepoRoot = (Resolve-Path -LiteralPath $RepoRoot).Path
$AppxPackageDirectory = (Resolve-Path -LiteralPath $AppxPackageDirectory).Path
if (-not (Test-Path -LiteralPath $CertificatePath -PathType Leaf)) { throw "Certificate not found: $CertificatePath" }
if ($ExpectedThumbprint -notmatch '^[0-9A-Fa-f]{40}$') { throw 'ExpectedThumbprint must be a 40-character hex string.' }

# --- 1. Locate the package and its dependencies -------------------------------------------------------------------
$files = @(Get-ChildItem -LiteralPath $AppxPackageDirectory -Recurse -File)
$isDependencyPath = '[\\/]Dependencies([\\/]|$)'
$packages = @($files | Where-Object { $_.Extension -in '.msixbundle', '.msix' -and $_.DirectoryName -notmatch $isDependencyPath })
if ($packages.Count -ne 1) {
    throw ("Expected exactly one .msixbundle/.msix outside Dependencies, found {0}:`n  {1}" -f $packages.Count, (($packages | ForEach-Object { $_.FullName }) -join "`n  "))
}
$package = $packages[0]
$allDependencies = @($files | Where-Object { $_.Extension -in '.appx', '.msix' -and $_.DirectoryName -match $isDependencyPath })
$dependencies = @($allDependencies | Where-Object { $_.Directory.Name -in 'Dependencies', 'x64', 'neutral' })
$skippedDependencies = @($allDependencies | Where-Object { $dependencies -notcontains $_ })
Write-Host ('Package     : {0} ({1:N1} MiB)' -f $package.FullName, ($package.Length / 1MB))
Write-Host ('Dependencies: {0} used, {1} skipped (other architectures)' -f $dependencies.Count, $skippedDependencies.Count)

# --- 2. Identity, certificate and signature checks ----------------------------------------------------------------
$identity = Get-PackageIdentity -PackagePath $package.FullName
Write-Host ('Identity    : {0} | {1} | {2} | architectures: {3}' -f $identity.Name, $identity.Publisher, $identity.Version, ($identity.Architectures -join ','))
if ($identity.Architectures.Count -gt 0 -and ($identity.Architectures -notcontains $Platform)) {
    throw ('The bundle does not contain a {0} application package (found: {1}).' -f $Platform, ($identity.Architectures -join ', '))
}

$certificate = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2($CertificatePath)
if ($certificate.Thumbprint -ne $ExpectedThumbprint.ToUpperInvariant()) {
    throw ('Certificate file thumbprint {0} does not equal the expected thumbprint {1}.' -f $certificate.Thumbprint, $ExpectedThumbprint)
}
if ($certificate.Subject -ne $identity.Publisher) {
    throw ('Certificate subject "{0}" does not equal the package publisher "{1}"; the package cannot be installed with this certificate.' -f $certificate.Subject, $identity.Publisher)
}

$signatureNote = 'not checked (non-Windows host)'
if ($env:OS -eq 'Windows_NT') {
    $signature = Get-AuthenticodeSignature -LiteralPath $package.FullName
    if ($null -ne $signature.SignerCertificate) {
        if ($signature.SignerCertificate.Thumbprint -ne $certificate.Thumbprint) {
            throw ('The package is signed by {0}, not by the ephemeral certificate {1}.' -f $signature.SignerCertificate.Thumbprint, $certificate.Thumbprint)
        }
        $signatureNote = 'signer thumbprint matches the ephemeral certificate (Get-AuthenticodeSignature status: {0}; "UnknownError"/"NotTrusted" is expected before the certificate is trusted)' -f $signature.Status
    }
    else {
        $signatureNote = 'Get-AuthenticodeSignature returned no signer certificate; the CI install step is the real signature check'
        Write-Warning $signatureNote
    }
}
Write-Host ('Signature   : ' + $signatureNote)

# --- 3. Facts from the repository ---------------------------------------------------------------------------------
$manifestPath = Join-PathParts -Base $RepoRoot -Part 'src', 'Files.App', 'Package.appxmanifest'
$manifest = New-Object System.Xml.XmlDocument
$manifest.Load($manifestPath)
$applicationId = $manifest.SelectSingleNode("//*[local-name()='Application']").GetAttribute('Id')
$sourceIdentity = $manifest.SelectSingleNode("//*[local-name()='Identity']")
if ($sourceIdentity.GetAttribute('Name') -ne $identity.Name -or $sourceIdentity.GetAttribute('Publisher') -ne $identity.Publisher) {
    Write-Warning ('Source manifest identity ({0} / {1}) differs from the built package ({2} / {3}).' -f $sourceIdentity.GetAttribute('Name'), $sourceIdentity.GetAttribute('Publisher'), $identity.Name, $identity.Publisher)
}

$packagesProps = New-Object System.Xml.XmlDocument
$packagesProps.Load((Join-Path $RepoRoot 'Directory.Packages.props'))
$windowsAppSdkVersion = [string]$packagesProps.SelectSingleNode("//*[local-name()='PackageVersion'][@Include='Microsoft.WindowsAppSDK']").GetAttribute('Version')
if ([string]::IsNullOrWhiteSpace($windowsAppSdkVersion)) { throw 'Microsoft.WindowsAppSDK version not found in Directory.Packages.props.' }
$versionParts = $windowsAppSdkVersion.Split('.')
$runtimeInstallerUrl = 'https://aka.ms/windowsappsdk/{0}.{1}/{2}/windowsappruntimeinstall-x64.exe' -f $versionParts[0], $versionParts[1], $windowsAppSdkVersion

$upstreamBaseline = ([System.IO.File]::ReadAllLines((Join-PathParts -Base $RepoRoot -Part 'scripts', 'upstream-baseline.txt')) |
        Where-Object { $_ -and -not $_.TrimStart().StartsWith('#') } | Select-Object -First 1).Trim()

$packageFamilyName = Get-PackageFamilyName -IdentityName $identity.Name -Publisher $identity.Publisher
$aumid = '{0}!{1}' -f $packageFamilyName, $applicationId

# --- 4. Assemble the output directory ------------------------------------------------------------------------------
if (Test-Path -LiteralPath $OutputDirectory) { Remove-Item -LiteralPath $OutputDirectory -Recurse -Force }
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$OutputDirectory = (Resolve-Path -LiteralPath $OutputDirectory).Path

Copy-Item -LiteralPath $package.FullName -Destination (Join-Path $OutputDirectory $package.Name)
$dependencyRelativePaths = @()
foreach ($dependency in $dependencies) {
    $architectureFolder = if ($dependency.Directory.Name -eq 'Dependencies') { '' } else { $dependency.Directory.Name }
    $targetDirectory = Join-Path (Join-Path $OutputDirectory 'Dependencies') $architectureFolder
    New-Item -ItemType Directory -Force -Path $targetDirectory | Out-Null
    Copy-Item -LiteralPath $dependency.FullName -Destination (Join-Path $targetDirectory $dependency.Name)
    $dependencyRelativePaths += (Get-RelativePathUnder -BaseDirectory $OutputDirectory -FullPath (Join-Path $targetDirectory $dependency.Name))
}
Copy-Item -LiteralPath $CertificatePath -Destination (Join-Path $OutputDirectory 'FilenQ-CI-Signing.cer')
foreach ($scriptName in @('Install-FilenQTest.ps1', 'Uninstall-FilenQTest.ps1')) {
    Copy-Item -LiteralPath (Join-PathParts -Base $RepoRoot -Part 'scripts', 'windows', $scriptName) -Destination (Join-Path $OutputDirectory $scriptName)
}

$commit = Get-EnvOrDefault -Name 'GITHUB_SHA' -Default 'unknown'
$serverUrl = Get-EnvOrDefault -Name 'GITHUB_SERVER_URL' -Default 'https://github.com'
$repository = Get-EnvOrDefault -Name 'GITHUB_REPOSITORY' -Default 'unknown'
$runId = Get-EnvOrDefault -Name 'GITHUB_RUN_ID' -Default ''
$runUrl = if ($runId) { '{0}/{1}/actions/runs/{2}' -f $serverUrl, $repository, $runId } else { '(local build, no CI run)' }
$notAfter = if ($CertificateNotAfterUtc) { $CertificateNotAfterUtc } else { $certificate.NotAfter.ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ') }

$buildInfo = [ordered]@{
    schema       = 1
    kind         = 'filenq-windows-test-build'
    package      = [ordered]@{
        file              = $package.Name
        identityName      = $identity.Name
        publisher         = $identity.Publisher
        version           = $identity.Version
        architectures     = @($identity.Architectures)
        publisherId       = (Get-PublisherId -Publisher $identity.Publisher)
        packageFamilyName = $packageFamilyName
        applicationId     = $applicationId
        aumid             = $aumid
        sha256            = (Get-FileSha256Hex -Path $package.FullName)
        sizeBytes         = $package.Length
        dependencies      = @($dependencyRelativePaths)
    }
    signing      = [ordered]@{
        mode            = 'ephemeral-self-signed'
        subject         = $certificate.Subject
        thumbprint      = $certificate.Thumbprint
        notAfterUtc     = $notAfter
        certificateFile = 'FilenQ-CI-Signing.cer'
        signatureCheck  = $signatureNote
        privateKey      = 'generated on the CI runner for this run only; never uploaded; deleted at the end of the build job'
    }
    runtime      = [ordered]@{
        windowsAppSdkVersion = $windowsAppSdkVersion
        installerUrl         = $runtimeInstallerUrl
    }
    source       = [ordered]@{
        repository             = $repository
        commit                 = $commit
        ref                    = (Get-EnvOrDefault -Name 'GITHUB_REF' -Default 'unknown')
        upstreamBaselineCommit = $upstreamBaseline
        upstreamRepository     = 'https://github.com/files-community/Files'
    }
    build        = [ordered]@{
        configuration = $Configuration
        platform      = $Platform
        useSatoriGC   = ($UseSatoriGC -eq 'true')
        runUrl        = $runUrl
        runAttempt    = (Get-EnvOrDefault -Name 'GITHUB_RUN_ATTEMPT' -Default '')
        runnerImage   = ('{0} {1}' -f (Get-EnvOrDefault -Name 'ImageOS' -Default 'unknown'), (Get-EnvOrDefault -Name 'ImageVersion' -Default 'unknown'))
    }
    verification = [ordered]@{
        summary                = 'BUILT BY CI - NOT TESTED BY A HUMAN ON A WINDOWS DESKTOP'
        windowsInteractiveTest = 'NOT_PERFORMED'
        note                   = 'This file is written before any test runs and must not be read as a test result. See the CI run for what the automated jobs did.'
    }
}
[System.IO.File]::WriteAllText((Join-Path $OutputDirectory 'BUILD_INFO.json'), (($buildInfo | ConvertTo-Json -Depth 8) + "`n"), (New-Object System.Text.UTF8Encoding($false)))

# --- 5. Generated instructions ------------------------------------------------------------------------------------
$template = [System.IO.File]::ReadAllText((Join-PathParts -Base $RepoRoot -Part 'scripts', 'windows', 'RUN_WINDOWS.template.md'))
$replacements = [ordered]@{
    '{{BASELINE_DESCRIPTION}}' = ('FilenQ Workspace repository build; see docs/IMPLEMENTATION_STATUS.md for how it differs from upstream Files at ' + $upstreamBaseline.Substring(0, 7))
    '{{PACKAGE_FILE}}'         = $package.Name
    '{{VERSION}}'              = $identity.Version
    '{{PFN}}'                  = $packageFamilyName
    '{{AUMID}}'                = $aumid
    '{{COMMIT}}'               = $commit
    '{{RUN_URL}}'              = $runUrl
    '{{THUMBPRINT}}'           = $certificate.Thumbprint
    '{{CERT_NOT_AFTER}}'       = $notAfter
    '{{WINAPPSDK}}'            = $windowsAppSdkVersion
}
foreach ($key in $replacements.Keys) { $template = $template.Replace($key, [string]$replacements[$key]) }
if ($template -match '\{\{[A-Z_]+\}\}') { throw ('Unreplaced placeholder in RUN_WINDOWS.md: ' + $Matches[0]) }
[System.IO.File]::WriteAllText((Join-Path $OutputDirectory 'RUN_WINDOWS.md'), $template, (New-Object System.Text.UTF8Encoding($false)))

# --- 6. Integrity manifest (last, covers everything above) --------------------------------------------------------
$sumsPath = Join-Path $OutputDirectory 'SHA256SUMS.txt'
$count = Write-Sha256Sums -BaseDirectory $OutputDirectory -OutputPath $sumsPath -ExcludeRelativePath @('SHA256SUMS.txt')
Write-Host ('SHA256SUMS.txt lists {0} files.' -f $count)

Add-GitHubOutput -Name 'package-file' -Value $package.Name
Add-GitHubOutput -Name 'package-sha256' -Value $buildInfo.package.sha256
Add-GitHubOutput -Name 'package-family-name' -Value $packageFamilyName
Add-GitHubOutput -Name 'aumid' -Value $aumid
Add-GitHubOutput -Name 'package-version' -Value $identity.Version

Add-GitHubStepSummary -Line @(
    '### Package',
    '',
    '| Item | Value |',
    '| :--- | :--- |',
    ('| File | `{0}` ({1:N1} MiB) |' -f $package.Name, ($package.Length / 1MB)),
    ('| SHA-256 | `{0}` |' -f $buildInfo.package.sha256),
    ('| Identity | `{0}` / `{1}` / {2} |' -f $identity.Name, $identity.Publisher, $identity.Version),
    ('| Package family name | `{0}` |' -f $packageFamilyName),
    ('| Signer | ephemeral self-signed, `{0}` |' -f $certificate.Thumbprint),
    ('| Dependencies bundled | {0} |' -f $dependencies.Count),
    ('| Status | **built by CI - not tested by a human on Windows** |'),
    ''
)
