# Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

<#
.SYNOPSIS
Creates a short-lived, self-signed code-signing certificate for ONE CI run.

.DESCRIPTION
The certificate exists only to let MSBuild produce a signed MSIX that a tester can sideload after explicitly
trusting the PUBLIC certificate. Security properties of this design:
  * the private key (PFX) is written to a path the caller chooses OUTSIDE every artifact-upload directory,
    and is deleted by Remove-EphemeralSigningCert.ps1 at the end of the job (always());
  * only the public .cer is ever uploaded or distributed;
  * the key is never reused across runs and expires after -ValidDays, so a leaked/forgotten trust entry cannot
    be used to sign new packages after the CI job is gone;
  * the PFX has an empty password because MSBuild's property bag (and therefore binary logs) would otherwise
    record a password; the file's only protection is the runner's per-job temp directory.

The subject MUST equal the Publisher in src/Files.App/Package.appxmanifest (currently 'CN=Files'), otherwise
the package cannot be signed or installed. This is not a production signing identity.

.PARAMETER Subject
Certificate subject; must match the manifest Publisher.
.PARAMETER PfxPath
Destination of the private key (PFX, empty password). Keep it outside uploaded directories.
.PARAMETER CerPath
Destination of the public certificate (safe to distribute).
.PARAMETER ValidDays
Certificate lifetime in days (1..365).
#>
[CmdletBinding()]
param(
    [string]$Subject = 'CN=Files',
    [Parameter(Mandatory = $true)][string]$PfxPath,
    [Parameter(Mandatory = $true)][string]$CerPath,
    [ValidateRange(1, 365)][int]$ValidDays = 90,
    [string]$FriendlyName = 'FilenQ CI ephemeral signing certificate'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
. (Join-Path $PSScriptRoot 'FilenQ.CI.Common.ps1')

if ($env:OS -ne 'Windows_NT') {
    throw 'New-EphemeralSigningCert.ps1 needs Windows (New-SelfSignedCertificate / certificate store).'
}

foreach ($path in @($PfxPath, $CerPath)) {
    $directory = Split-Path -Parent $path
    if ($directory -and -not (Test-Path -LiteralPath $directory)) {
        New-Item -ItemType Directory -Force -Path $directory | Out-Null
    }
}

$notAfter = (Get-Date).AddDays($ValidDays)

# Same certificate shape upstream Files uses for its CI packages: code-signing EKU, non-CA, digital-signature key usage.
$cert = New-SelfSignedCertificate `
    -Type Custom `
    -Subject $Subject `
    -KeyUsage DigitalSignature `
    -KeyAlgorithm RSA `
    -KeyLength 2048 `
    -HashAlgorithm SHA256 `
    -FriendlyName $FriendlyName `
    -NotAfter $notAfter `
    -CertStoreLocation 'Cert:\CurrentUser\My' `
    -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}')

[System.IO.File]::WriteAllBytes($PfxPath, $cert.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Pfx))
[System.IO.File]::WriteAllBytes($CerPath, $cert.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Cert))

$notAfterUtc = $cert.NotAfter.ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
Write-Host ('Created ephemeral signing certificate: subject={0} thumbprint={1} notAfterUtc={2}' -f $cert.Subject, $cert.Thumbprint, $notAfterUtc)
Write-Host ('Public certificate : ' + $CerPath)
Write-Host ('Private key (PFX)  : ' + $PfxPath + '  (never upload this file)')

Add-GitHubOutput -Name 'thumbprint' -Value $cert.Thumbprint
Add-GitHubOutput -Name 'subject' -Value $cert.Subject
Add-GitHubOutput -Name 'not-after-utc' -Value $notAfterUtc
