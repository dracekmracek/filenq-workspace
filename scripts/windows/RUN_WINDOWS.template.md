# FilenQ Workspace - Windows TEST build

**Status of this build: built by CI, NOT tested by a human on a Windows desktop.**
Nothing in this file proves the app works. The CI run linked below shows what the automated job actually did.

| Item | Value |
| :--- | :--- |
| What it is | `{{BASELINE_DESCRIPTION}}` |
| Package | `{{PACKAGE_FILE}}` (version `{{VERSION}}`, x64) |
| Package family name | `{{PFN}}` |
| App id (AUMID) | `{{AUMID}}` |
| Source commit | `{{COMMIT}}` |
| CI run | {{RUN_URL}} |
| Signed with | ephemeral self-signed certificate, thumbprint `{{THUMBPRINT}}`, valid until {{CERT_NOT_AFTER}} |
| Windows App SDK runtime needed | {{WINAPPSDK}} |

## Before you start

* Use an **authorized test device**. Do **not** install this on a company computer unless you have written authorization.
  The installer refuses domain-joined, Azure AD-joined and MDM-enrolled machines unless you pass `-AcknowledgeManagedDevice`.
* Windows 10 version 2004 (build 19041) or newer, x64 (ARM64 runs it under emulation).
* You need an **elevated** (Run as administrator) Windows PowerShell once, to trust the test certificate.
* Never connect this build to real production hosts or real credentials. Use local or synthetic test servers only.

## Install

Extract the whole artifact to a normal folder, then in an elevated **Windows PowerShell** window:

```powershell
Set-Location "<folder you extracted to>"
Get-ChildItem -Recurse | Unblock-File
Set-ExecutionPolicy -Scope Process -ExecutionPolicy RemoteSigned -Force   # affects this window only
.\Install-FilenQTest.ps1 -InstallWindowsAppRuntime
```

If your organization enforces a PowerShell execution policy by Group Policy, the `Set-ExecutionPolicy` line fails.
Do not work around that; use a different authorized test device.

What the installer does and does not do:

* verifies the files against `SHA256SUMS.txt` (detects corruption, not a malicious sender) and the certificate against `BUILD_INFO.json`;
* asks you to type `TRUST` before it adds the **public** certificate to `LocalMachine\TrustedPeople` (never the Trusted Root store);
* stops, before it changes anything, when a build of this package is already installed: Windows refuses a different build with the same version over it.
  Re-run with `-ReplaceExisting` (or run `Uninstall-FilenQTest.ps1` first); both delete the app's per-user data, so copy any logs you need first;
* with `-InstallWindowsAppRuntime`, downloads Microsoft's runtime installer (over 100 MB, no progress bar is shown on purpose), checks its Microsoft signature and runs it;
* installs the package and checks the installed identity;
* does **not** change any security setting, policy, developer mode or default app. Use `-WhatIf` to preview.

## What to try (smoke test)

1. Start the app from the Start menu (or `explorer.exe shell:AppsFolder\{{AUMID}}`).
2. Browse a few local folders, open a second tab, drag a file between two folders.
3. Open Settings, close the app, start it again.
4. Leave it idle for a minute and note CPU and memory in Task Manager.
5. Uninstall (below) and confirm it disappears.

Do **not** use Settings > Advanced > "default file manager" / "replace Open and Save dialogs" in this build.
Those features write to the registry and depend on native helper binaries that this CI build intentionally leaves out.

## What to send back

* Windows version (`winver`), CPU architecture, whether the device is physical or a VM.
* Which steps worked or failed, with screenshots that do not show private data.
* Log files from `%LOCALAPPDATA%\Packages\{{PFN}}\LocalState\` (`debug_*.log`). They can contain file paths; read them before sharing.

## Privacy

From reading the source, a build with this identity (`FilesDev`) should not start crash/analytics reporting and should not check for
updates. That has **not** been confirmed with a network capture, so treat it as unverified.

## Uninstall

```powershell
.\Uninstall-FilenQTest.ps1 -RemoveCertificate
```

Uninstalling deletes the app's per-user data, so copy any logs you need first. `-RemoveCertificate` also removes the test
certificate trust entry (elevated prompt required).
