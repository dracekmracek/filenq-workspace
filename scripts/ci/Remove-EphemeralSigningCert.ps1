# Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

<#
.SYNOPSIS
Best-effort cleanup of the ephemeral CI signing key. Never fails the job.

.DESCRIPTION
Removes the certificate (and its private key) from Cert:\CurrentUser\My and deletes the PFX file.
Run it in an `if: always()` step so the key is gone even when the build failed.
#>
[CmdletBinding()]
param(
    [string]$Thumbprint = '',
    [string]$PfxPath = ''
)

$ErrorActionPreference = 'Continue'
Set-StrictMode -Version 2.0

if ($env:OS -ne 'Windows_NT') {
    Write-Host 'Not a Windows host; nothing to remove.'
    exit 0
}

if ($Thumbprint -match '^[0-9A-Fa-f]{40}$') {
    $certPath = 'Cert:\CurrentUser\My\' + $Thumbprint.ToUpperInvariant()
    if (Test-Path -LiteralPath $certPath) {
        try {
            Remove-Item -LiteralPath $certPath -DeleteKey -Force
            Write-Host "Removed certificate $Thumbprint and its private key from the user store."
        }
        catch {
            Write-Warning ('Could not remove certificate: ' + $_.Exception.Message)
        }
    }
    else {
        Write-Host "Certificate $Thumbprint is not in the user store (already removed or never created)."
    }
}
elseif ($Thumbprint) {
    Write-Warning 'Thumbprint is not a 40-character hex string; skipped certificate removal.'
}

if ($PfxPath -and (Test-Path -LiteralPath $PfxPath)) {
    try {
        Remove-Item -LiteralPath $PfxPath -Force
        Write-Host 'Deleted PFX file.'
    }
    catch {
        Write-Warning ('Could not delete PFX: ' + $_.Exception.Message)
    }
}

exit 0
