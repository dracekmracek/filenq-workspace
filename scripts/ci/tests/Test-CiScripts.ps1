# Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

<#
.SYNOPSIS
Cross-platform tests for the FilenQ CI/packaging PowerShell scripts (PowerShell 7+, any OS).

.DESCRIPTION
Tests the parts that do not need Windows: hashing/manifest helpers, publisher-id/package-family-name computation,
the PowerShell syntax gate (including that it actually FAILS on bad input), the installer's certificate validation
logic, the distribution-bundle script end-to-end on a synthetic bundle, the TRX summary, and a contract check that
every BUILD_INFO.json field the installer reads is written by the bundle script.

It does NOT test anything that needs Windows (Add-AppxPackage, certificate stores, MSBuild, WinAppRuntime). Passing
here says nothing about those; they are verified only by the Windows CI run and human testing.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$RepoRoot = Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $PSScriptRoot))
$CiDirectory = Join-Path $RepoRoot 'scripts/ci'
. (Join-Path $CiDirectory 'FilenQ.CI.Common.ps1')
Add-Type -AssemblyName System.IO.Compression.FileSystem

$script:passed = 0
$script:failures = New-Object System.Collections.Generic.List[string]
$tempRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('filenq-ci-tests-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $tempRoot | Out-Null
$pwshPath = (Get-Process -Id $PID).Path

function Assert-True {
    param([bool]$Condition, [string]$Message)
    if ($Condition) { $script:passed++ }
    else { $script:failures.Add($Message); Write-Host "    FAIL: $Message" -ForegroundColor Red }
}

function Assert-Equal {
    param($Expected, $Actual, [string]$Message)
    Assert-True (($Expected -ceq $Actual)) ("{0} (expected '{1}', actual '{2}')" -f $Message, $Expected, $Actual)
}

function Assert-Throws {
    param([scriptblock]$Script, [string]$Pattern, [string]$Message)
    $thrown = $null
    try { & $Script | Out-Null } catch { $thrown = $_.Exception.Message }
    if ($null -eq $thrown) { Assert-True $false "$Message (expected an exception, none thrown)" }
    else { Assert-True ($thrown -match $Pattern) ("{0} (exception '{1}' does not match '{2}')" -f $Message, $thrown, $Pattern) }
}

function Test-Case {
    param([string]$Name, [scriptblock]$Body)
    Write-Host ('TEST {0}' -f $Name)
    try { & $Body }
    catch {
        $script:failures.Add("$Name threw: $($_.Exception.Message)")
        Write-Host ('    ERROR: ' + $_.Exception.Message) -ForegroundColor Red
    }
}

function New-TestCertificate {
    param([string]$Subject = 'CN=Files', [switch]$NoCodeSigning, [switch]$AsCa, [int]$NotBeforeDays = -5, [int]$NotAfterDays = 30)
    $rsa = [System.Security.Cryptography.RSA]::Create(2048)
    $request = New-Object System.Security.Cryptography.X509Certificates.CertificateRequest($Subject, $rsa, [System.Security.Cryptography.HashAlgorithmName]::SHA256, [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $request.CertificateExtensions.Add((New-Object System.Security.Cryptography.X509Certificates.X509BasicConstraintsExtension($AsCa.IsPresent, $false, 0, $true)))
    $request.CertificateExtensions.Add((New-Object System.Security.Cryptography.X509Certificates.X509KeyUsageExtension([System.Security.Cryptography.X509Certificates.X509KeyUsageFlags]::DigitalSignature, $true)))
    if (-not $NoCodeSigning) {
        $oids = New-Object System.Security.Cryptography.OidCollection
        [void]$oids.Add((New-Object System.Security.Cryptography.Oid('1.3.6.1.5.5.7.3.3')))
        $request.CertificateExtensions.Add((New-Object System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension($oids, $true)))
    }
    $now = [DateTimeOffset]::UtcNow
    $created = $request.CreateSelfSigned($now.AddDays($NotBeforeDays), $now.AddDays($NotAfterDays))
    $publicBytes = [byte[]]$created.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Cert)
    $created.Dispose()
    $rsa.Dispose()
    [pscustomobject]@{
        Certificate = (New-Object System.Security.Cryptography.X509Certificates.X509Certificate2 -ArgumentList (, $publicBytes))
        PublicBytes = $publicBytes
    }
}

function New-SyntheticBundle {
    param([string]$Path, [string]$Name = 'FilesDev', [string]$Publisher = 'CN=Files', [string]$Version = '4.3.3.0', [string]$Architecture = 'x64')
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $Path) | Out-Null
    $manifest = @"
<?xml version="1.0" encoding="UTF-8"?>
<Bundle xmlns="http://schemas.microsoft.com/appx/2013/bundle" SchemaVersion="6.0.0.0">
  <Identity Name="$Name" Publisher="$Publisher" Version="$Version" />
  <Packages>
    <Package Type="application" Version="$Version" Architecture="$Architecture" FileName="Files.App_$Version`_$Architecture.msix" Offset="100" Size="100" />
    <Package Type="resource" Version="$Version" FileName="Files.App_$Version`_language-en.msix" Offset="200" Size="100" />
  </Packages>
</Bundle>
"@
    $zip = [System.IO.Compression.ZipFile]::Open($Path, 'Create')
    try {
        $entry = $zip.CreateEntry('AppxMetadata/AppxBundleManifest.xml')
        $writer = New-Object System.IO.StreamWriter($entry.Open())
        try { $writer.Write($manifest) } finally { $writer.Dispose() }
    }
    finally { $zip.Dispose() }
}

function Invoke-ScriptProcess {
    # Runs a script in a fresh pwsh process (like CI does) and returns its exit code and output.
    # Output is normalized (whitespace runs and the ' | ' gutter of PowerShell's concise error view collapsed) because
    # long error messages are wrapped at the console width, which would otherwise split the phrases the assertions
    # look for. None of the asserted phrases contain a pipe character.
    param([string]$ScriptPath, [string[]]$Arguments)
    $raw = & $pwshPath -NoProfile -File $ScriptPath @Arguments 2>&1 | Out-String
    $exitCode = $LASTEXITCODE
    $normalized = ($raw -replace '\s*\|\s*', ' ') -replace '\s+', ' '
    [pscustomobject]@{ ExitCode = $exitCode; Output = $normalized; RawOutput = $raw }
}

try {
    # ---------------------------------------------------------------------------------------------------------
    Test-Case 'publisher id / package family name match known Windows values' {
        Assert-Equal 'ykqwq8d6ps0ag' (Get-PublisherId -Publisher 'CN=Files') 'CN=Files (upstream interaction-test AUMID)'
        Assert-Equal '8wekyb3d8bbwe' (Get-PublisherId -Publisher 'CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US') 'Microsoft Corporation (Store apps)'
        Assert-Equal 'cw5n1h2txyewy' (Get-PublisherId -Publisher 'CN=Microsoft Windows, O=Microsoft Corporation, L=Redmond, S=Washington, C=US') 'Microsoft Windows (inbox apps)'
        Assert-Equal 'FilesDev_ykqwq8d6ps0ag' (Get-PackageFamilyName -IdentityName 'FilesDev' -Publisher 'CN=Files') 'package family name'
    }

    Test-Case 'path helpers' {
        $joined = Join-PathParts -Base 'base' -Part 'a', 'b', 'c.txt'
        Assert-Equal (Join-Path (Join-Path (Join-Path 'base' 'a') 'b') 'c.txt') $joined 'Join-PathParts'
        $base = Join-Path $tempRoot 'rel'
        New-Item -ItemType Directory -Force -Path (Join-Path $base 'x/y') | Out-Null
        Assert-Equal 'x/y/z.txt' (Get-RelativePathUnder -BaseDirectory $base -FullPath (Join-Path $base 'x/y/z.txt')) 'relative path uses forward slashes'
        Assert-Throws { Get-RelativePathUnder -BaseDirectory $base -FullPath (Join-Path $tempRoot 'elsewhere/file.txt') } 'not under' 'path outside base is rejected'
    }

    Test-Case 'SHA256SUMS write / read / verify' {
        $dir = Join-Path $tempRoot 'sums'
        New-Item -ItemType Directory -Force -Path (Join-Path $dir 'sub') | Out-Null
        [System.IO.File]::WriteAllText((Join-Path $dir 'a.txt'), 'alpha')
        [System.IO.File]::WriteAllText((Join-Path $dir 'sub/b.txt'), 'bravo')
        $sums = Join-Path $dir 'SHA256SUMS.txt'
        $count = Write-Sha256Sums -BaseDirectory $dir -OutputPath $sums -ExcludeRelativePath @('SHA256SUMS.txt')
        Assert-Equal 2 $count 'two files listed'
        $bytes = [System.IO.File]::ReadAllBytes($sums)
        Assert-True (-not ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB)) 'manifest has no UTF-8 BOM'
        Assert-True (-not ([System.Text.Encoding]::UTF8.GetString($bytes)).Contains("`r")) 'manifest uses LF only'
        $problems = Test-Sha256Sums -SumsPath $sums -BaseDirectory $dir
        Assert-Equal 0 @($problems).Count 'untouched files verify'
        [System.IO.File]::WriteAllText((Join-Path $dir 'a.txt'), 'tampered')
        $problems = @(Test-Sha256Sums -SumsPath $sums -BaseDirectory $dir)
        Assert-Equal 1 $problems.Count 'one problem after tampering'
        Assert-True ($problems[0] -like 'MISMATCH a.txt*') 'tampering is reported as MISMATCH'
        Remove-Item -LiteralPath (Join-Path $dir 'sub/b.txt')
        $problems = @(Test-Sha256Sums -SumsPath $sums -BaseDirectory $dir)
        Assert-Equal 2 $problems.Count 'mismatch + missing'
        Assert-True (($problems -join '|') -match 'MISSING  sub/b.txt') 'deleted file is reported as MISSING'
        [System.IO.File]::WriteAllText((Join-Path $dir 'bad.txt'), "not-a-hash  file`n")
        Assert-Throws { Read-Sha256Sums -Path (Join-Path $dir 'bad.txt') } 'Malformed' 'malformed manifest line is rejected'
    }

    Test-Case 'SHA256SUMS is accepted by the system sha256 tool' {
        $dir = Join-Path $tempRoot 'sums-cross'
        New-Item -ItemType Directory -Force -Path (Join-Path $dir 'Dependencies/x64') | Out-Null
        [System.IO.File]::WriteAllBytes((Join-Path $dir 'package.msixbundle'), [byte[]](1..200))
        [System.IO.File]::WriteAllBytes((Join-Path $dir 'Dependencies/x64/dep.appx'), [byte[]](5..99))
        Write-Sha256Sums -BaseDirectory $dir -OutputPath (Join-Path $dir 'SHA256SUMS.txt') -ExcludeRelativePath @('SHA256SUMS.txt') | Out-Null
        $tool = if (Get-Command sha256sum -ErrorAction SilentlyContinue) { @('sha256sum', '-c') } elseif (Get-Command shasum -ErrorAction SilentlyContinue) { @('shasum', '-a', '256', '-c') } else { $null }
        if ($null -eq $tool) { Write-Host '    (no sha256sum/shasum available; skipped)' }
        else {
            Push-Location $dir
            try { $result = & $tool[0] @($tool[1..($tool.Count - 1)]) 'SHA256SUMS.txt' 2>&1 | Out-String; $code = $LASTEXITCODE } finally { Pop-Location }
            Assert-Equal 0 $code ("system tool verifies the manifest: $result")
        }
    }

    Test-Case 'GitHub output/summary helpers' {
        $outFile = Join-Path $tempRoot 'github-output.txt'
        $env:GITHUB_OUTPUT = $outFile
        try {
            Add-GitHubOutput -Name 'one' -Value 'value-1'
            Assert-Throws { Add-GitHubOutput -Name 'bad' -Value "line1`nline2" } 'single line' 'multi-line outputs are rejected (injection guard)'
            $text = [System.IO.File]::ReadAllText($outFile)
            Assert-Equal "one=value-1`n" $text 'output written without BOM, LF terminated'
        }
        finally { Remove-Item Env:GITHUB_OUTPUT -ErrorAction SilentlyContinue }
        $summaryFile = Join-Path $tempRoot 'summary.md'
        $env:GITHUB_STEP_SUMMARY = $summaryFile
        try { Add-GitHubStepSummary -Line @('# T', '', 'row') } finally { Remove-Item Env:GITHUB_STEP_SUMMARY -ErrorAction SilentlyContinue }
        Assert-Equal "# T`n`nrow`n" ([System.IO.File]::ReadAllText($summaryFile)) 'summary keeps empty lines'
    }

    # ---------------------------------------------------------------------------------------------------------
    Test-Case 'syntax gate passes on the repository scripts' {
        $result = Invoke-ScriptProcess -ScriptPath (Join-Path $CiDirectory 'Test-PowerShellSyntax.ps1') -Arguments @()
        Assert-Equal 0 $result.ExitCode ("repository scripts pass the gate: " + $result.Output)
    }

    Test-Case 'syntax gate FAILS on PowerShell 7-only syntax, non-ASCII and parse errors' {
        $fakeRoot = Join-Path $tempRoot 'gate-root'
        New-Item -ItemType Directory -Force -Path (Join-Path $fakeRoot 'scripts/windows') | Out-Null
        $bad = @'
$a = $true ? 1 : 2
$b = $null ?? 3
$c = $null
$d = ${c}?.Length
Get-Process && Get-Date
1..3 | ForEach-Object -Parallel { $_ }
'{"a":1}' | ConvertFrom-Json -AsHashtable
Set-Content -Path x -Value y -Encoding utf8NoBOM
if ($IsWindows) { }
Join-String -InputObject 'x'
'@
        [System.IO.File]::WriteAllText((Join-Path $fakeRoot 'scripts/windows/bad.ps1'), $bad)
        $result = Invoke-ScriptProcess -ScriptPath (Join-Path $CiDirectory 'Test-PowerShellSyntax.ps1') -Arguments @('-Root', $fakeRoot, '-Compat51Path', 'scripts/windows/bad.ps1')
        Assert-Equal 1 $result.ExitCode 'bad file makes the gate fail'
        foreach ($expected in @('ternary', 'null-coalescing', 'null-conditional', 'pipeline chain', '-Parallel', '-AsHashtable', 'utf8nobom', 'IsWindows', 'Join-String')) {
            Assert-True ($result.Output -match [regex]::Escape($expected)) "gate reports '$expected'"
        }
        $nonAscii = "Write-Host 'caf" + [char]0x00E9 + "'`n"
        [System.IO.File]::WriteAllText((Join-Path $fakeRoot 'scripts/windows/bad.ps1'), $nonAscii)
        $result = Invoke-ScriptProcess -ScriptPath (Join-Path $CiDirectory 'Test-PowerShellSyntax.ps1') -Arguments @('-Root', $fakeRoot)
        Assert-Equal 1 $result.ExitCode 'non-ASCII file makes the gate fail'
        Assert-True ($result.Output -match 'non-ASCII') 'gate reports non-ASCII'
        [System.IO.File]::WriteAllText((Join-Path $fakeRoot 'scripts/windows/bad.ps1'), "if (`$true) { Write-Host 'unterminated'`n")
        $result = Invoke-ScriptProcess -ScriptPath (Join-Path $CiDirectory 'Test-PowerShellSyntax.ps1') -Arguments @('-Root', $fakeRoot)
        Assert-Equal 1 $result.ExitCode 'parse error makes the gate fail'
    }

    # ---------------------------------------------------------------------------------------------------------
    Test-Case 'installer certificate validation (functions extracted from Install-FilenQTest.ps1)' {
        $installPath = Join-Path $RepoRoot 'scripts/windows/Install-FilenQTest.ps1'
        $installAst = [System.Management.Automation.Language.Parser]::ParseFile($installPath, [ref]$null, [ref]$null)
        $function = $installAst.FindAll({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Get-CertificateUsageProblem' }, $true) | Select-Object -First 1
        Assert-True ($null -ne $function) 'Get-CertificateUsageProblem exists in the installer'
        Invoke-Expression $function.Extent.Text

        $good = New-TestCertificate
        $thumb = $good.Certificate.Thumbprint
        Assert-Equal 0 @(Get-CertificateUsageProblem -Certificate $good.Certificate -ExpectedThumbprint $thumb -ExpectedSubject 'CN=Files').Count 'valid certificate has no problems'
        $problems = (Get-CertificateUsageProblem -Certificate $good.Certificate -ExpectedThumbprint ('0' * 40) -ExpectedSubject 'CN=Files') -join '|'
        Assert-True ($problems -match 'thumbprint') 'thumbprint mismatch is detected'
        $problems = (Get-CertificateUsageProblem -Certificate $good.Certificate -ExpectedThumbprint $thumb -ExpectedSubject 'CN=Other') -join '|'
        Assert-True ($problems -match 'subject') 'subject mismatch is detected'
        $expired = New-TestCertificate -NotBeforeDays -20 -NotAfterDays -1
        $problems = (Get-CertificateUsageProblem -Certificate $expired.Certificate -ExpectedThumbprint $expired.Certificate.Thumbprint -ExpectedSubject 'CN=Files') -join '|'
        Assert-True ($problems -match 'expired') 'expired certificate is detected'
        $future = New-TestCertificate -NotBeforeDays 5 -NotAfterDays 30
        $problems = (Get-CertificateUsageProblem -Certificate $future.Certificate -ExpectedThumbprint $future.Certificate.Thumbprint -ExpectedSubject 'CN=Files') -join '|'
        Assert-True ($problems -match 'not valid before') 'not-yet-valid certificate is detected'
        $noEku = New-TestCertificate -NoCodeSigning
        $problems = (Get-CertificateUsageProblem -Certificate $noEku.Certificate -ExpectedThumbprint $noEku.Certificate.Thumbprint -ExpectedSubject 'CN=Files') -join '|'
        Assert-True ($problems -match 'Code Signing') 'missing code-signing EKU is detected'
        $ca = New-TestCertificate -AsCa
        $problems = (Get-CertificateUsageProblem -Certificate $ca.Certificate -ExpectedThumbprint $ca.Certificate.Thumbprint -ExpectedSubject 'CN=Files') -join '|'
        Assert-True ($problems -match 'CA certificate') 'CA certificate is refused'
    }

    # ---------------------------------------------------------------------------------------------------------
    $script:distCase = $null
    Test-Case 'New-DistributionBundle.ps1 end-to-end on a synthetic bundle' {
        $cert = New-TestCertificate
        $cerPath = Join-Path $tempRoot 'dist-input/signing.cer'
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $cerPath) | Out-Null
        [System.IO.File]::WriteAllBytes($cerPath, $cert.PublicBytes)
        $appx = Join-Path $tempRoot 'dist-input/AppxPackages'
        New-SyntheticBundle -Path (Join-Path $appx 'Files.App_4.3.3.0_Test/Files.App_4.3.3.0_x64.msixbundle')
        foreach ($arch in 'x64', 'x86', 'arm64') {
            New-Item -ItemType Directory -Force -Path (Join-Path $appx "Files.App_4.3.3.0_Test/Dependencies/$arch") | Out-Null
            [System.IO.File]::WriteAllBytes((Join-Path $appx "Files.App_4.3.3.0_Test/Dependencies/$arch/Microsoft.VCLibs.$arch.14.00.Desktop.appx"), [byte[]](1..50))
        }
        $out = Join-Path $tempRoot 'dist-output'
        $env:GITHUB_SHA = '0123456789abcdef0123456789abcdef01234567'
        $env:GITHUB_REPOSITORY = 'owner/filenq-test'
        $env:GITHUB_RUN_ID = '4242'
        $env:GITHUB_RUN_ATTEMPT = '1'
        try {
            $result = Invoke-ScriptProcess -ScriptPath (Join-Path $CiDirectory 'New-DistributionBundle.ps1') -Arguments @(
                '-AppxPackageDirectory', $appx, '-CertificatePath', $cerPath, '-ExpectedThumbprint', $cert.Certificate.Thumbprint,
                '-OutputDirectory', $out, '-RepoRoot', $RepoRoot)
        }
        finally { foreach ($name in 'GITHUB_SHA', 'GITHUB_REPOSITORY', 'GITHUB_RUN_ID', 'GITHUB_RUN_ATTEMPT') { Remove-Item "Env:$name" -ErrorAction SilentlyContinue } }
        Assert-Equal 0 $result.ExitCode ('bundle script succeeds: ' + $result.Output)

        foreach ($expectedFile in 'Files.App_4.3.3.0_x64.msixbundle', 'Dependencies/x64/Microsoft.VCLibs.x64.14.00.Desktop.appx', 'FilenQ-CI-Signing.cer', 'Install-FilenQTest.ps1', 'Uninstall-FilenQTest.ps1', 'BUILD_INFO.json', 'RUN_WINDOWS.md', 'SHA256SUMS.txt') {
            Assert-True (Test-Path -LiteralPath (Join-Path $out $expectedFile) -PathType Leaf) "output contains $expectedFile"
        }
        Assert-True (-not (Test-Path -LiteralPath (Join-Path $out 'Dependencies/arm64'))) 'arm64 dependency is not shipped'
        Assert-True (-not (Test-Path -LiteralPath (Join-Path $out 'Dependencies/x86'))) 'x86 dependency is not shipped'

        $info = [System.IO.File]::ReadAllText((Join-Path $out 'BUILD_INFO.json')) | ConvertFrom-Json
        Assert-Equal 1 $info.schema 'schema'
        Assert-Equal 'FilesDev' $info.package.identityName 'identity name'
        Assert-Equal 'CN=Files' $info.package.publisher 'publisher'
        Assert-Equal '4.3.3.0' $info.package.version 'version'
        Assert-Equal 'FilesDev_ykqwq8d6ps0ag' $info.package.packageFamilyName 'package family name'
        Assert-Equal 'FilesDev_ykqwq8d6ps0ag!App' $info.package.aumid 'AUMID equals the one hard-coded in the upstream interaction tests'
        Assert-Equal $cert.Certificate.Thumbprint $info.signing.thumbprint 'signing thumbprint'
        Assert-Equal 'https://aka.ms/windowsappsdk/2.6/2.6.5/windowsappruntimeinstall-x64.exe' $info.runtime.installerUrl 'runtime installer URL derived from Directory.Packages.props'
        Assert-Equal 'f6f35e798a81664d73aa0fbfdc6a223bd753909e' $info.source.upstreamBaselineCommit 'upstream baseline commit'
        Assert-Equal 'https://github.com/owner/filenq-test/actions/runs/4242' $info.build.runUrl 'run URL'
        Assert-Equal 'NOT_PERFORMED' $info.verification.windowsInteractiveTest 'honest verification status'
        Assert-True ($info.verification.summary -match 'NOT TESTED') 'summary says not tested'
        Assert-Equal 1 @($info.package.dependencies).Count 'exactly the x64 dependency is recorded'

        $runDoc = [System.IO.File]::ReadAllText((Join-Path $out 'RUN_WINDOWS.md'))
        Assert-True (-not ($runDoc -match '\{\{')) 'no unreplaced placeholders in RUN_WINDOWS.md'
        Assert-True ($runDoc.Contains('FilesDev_ykqwq8d6ps0ag!App')) 'RUN_WINDOWS.md contains the AUMID'
        Assert-True ($runDoc -match 'NOT tested by a human') 'RUN_WINDOWS.md states the build is untested'

        $problems = @(Test-Sha256Sums -SumsPath (Join-Path $out 'SHA256SUMS.txt') -BaseDirectory $out)
        Assert-Equal 0 $problems.Count ('SHA256SUMS.txt verifies the produced bundle: ' + ($problems -join '; '))
        Assert-True (-not ((Get-Content -LiteralPath (Join-Path $out 'SHA256SUMS.txt') -Raw) -match 'SHA256SUMS\.txt')) 'manifest does not list itself'

        $script:distCase = [pscustomobject]@{ Info = $info; Output = $out; AppxDirectory = $appx; CerPath = $cerPath; Certificate = $cert }
    }

    Test-Case 'New-DistributionBundle.ps1 rejects bad input' {
        if ($null -eq $script:distCase) { throw 'previous end-to-end case did not produce its inputs' }
        $case = $script:distCase

        $wrongThumb = Invoke-ScriptProcess -ScriptPath (Join-Path $CiDirectory 'New-DistributionBundle.ps1') -Arguments @(
            '-AppxPackageDirectory', $case.AppxDirectory, '-CertificatePath', $case.CerPath, '-ExpectedThumbprint', ('A' * 40), '-OutputDirectory', (Join-Path $tempRoot 'neg-thumb'), '-RepoRoot', $RepoRoot)
        Assert-True ($wrongThumb.ExitCode -ne 0 -and $wrongThumb.Output -match 'does not equal the expected thumbprint') ('wrong expected thumbprint is rejected: ' + $wrongThumb.Output)

        $badSubject = New-TestCertificate -Subject 'CN=SomethingElse'
        $badCer = Join-Path $tempRoot 'dist-input/bad-subject.cer'
        [System.IO.File]::WriteAllBytes($badCer, $badSubject.PublicBytes)
        $wrongSubject = Invoke-ScriptProcess -ScriptPath (Join-Path $CiDirectory 'New-DistributionBundle.ps1') -Arguments @(
            '-AppxPackageDirectory', $case.AppxDirectory, '-CertificatePath', $badCer, '-ExpectedThumbprint', $badSubject.Certificate.Thumbprint, '-OutputDirectory', (Join-Path $tempRoot 'neg-subject'), '-RepoRoot', $RepoRoot)
        Assert-True ($wrongSubject.ExitCode -ne 0 -and $wrongSubject.Output -match 'does not equal the package publisher') ('certificate subject that differs from the publisher is rejected: exit ' + $wrongSubject.ExitCode + ' output: ' + $wrongSubject.Output)

        $twoBundles = Join-Path $tempRoot 'two-bundles'
        New-SyntheticBundle -Path (Join-Path $twoBundles 'a/one.msixbundle')
        New-SyntheticBundle -Path (Join-Path $twoBundles 'b/two.msixbundle')
        $ambiguous = Invoke-ScriptProcess -ScriptPath (Join-Path $CiDirectory 'New-DistributionBundle.ps1') -Arguments @(
            '-AppxPackageDirectory', $twoBundles, '-CertificatePath', $case.CerPath, '-ExpectedThumbprint', $case.Certificate.Certificate.Thumbprint, '-OutputDirectory', (Join-Path $tempRoot 'neg-two'), '-RepoRoot', $RepoRoot)
        Assert-True ($ambiguous.ExitCode -ne 0 -and $ambiguous.Output -match 'exactly one') ('two candidate packages are rejected: ' + $ambiguous.Output)

        $noBundle = Join-Path $tempRoot 'no-bundle'
        New-Item -ItemType Directory -Force -Path $noBundle | Out-Null
        $missing = Invoke-ScriptProcess -ScriptPath (Join-Path $CiDirectory 'New-DistributionBundle.ps1') -Arguments @(
            '-AppxPackageDirectory', $noBundle, '-CertificatePath', $case.CerPath, '-ExpectedThumbprint', $case.Certificate.Certificate.Thumbprint, '-OutputDirectory', (Join-Path $tempRoot 'neg-none'), '-RepoRoot', $RepoRoot)
        Assert-True ($missing.ExitCode -ne 0 -and $missing.Output -match 'exactly one') ('no package is rejected: ' + $missing.Output)

        $armBundle = Join-Path $tempRoot 'arm-bundle'
        New-SyntheticBundle -Path (Join-Path $armBundle 'x/arm.msixbundle') -Architecture 'arm64'
        $wrongArch = Invoke-ScriptProcess -ScriptPath (Join-Path $CiDirectory 'New-DistributionBundle.ps1') -Arguments @(
            '-AppxPackageDirectory', $armBundle, '-CertificatePath', $case.CerPath, '-ExpectedThumbprint', $case.Certificate.Certificate.Thumbprint, '-OutputDirectory', (Join-Path $tempRoot 'neg-arch'), '-RepoRoot', $RepoRoot)
        Assert-True ($wrongArch.ExitCode -ne 0 -and $wrongArch.Output -match 'does not contain a x64') ('a bundle without the requested architecture is rejected: ' + $wrongArch.Output)
    }

    Test-Case 'contract: every BUILD_INFO.json field the installer/uninstaller read is written by the bundle script' {
        if ($null -eq $script:distCase) { throw 'previous end-to-end case did not produce its inputs' }
        $info = $script:distCase.Info
        foreach ($scriptName in 'Install-FilenQTest.ps1', 'Uninstall-FilenQTest.ps1') {
            $text = [System.IO.File]::ReadAllText((Join-Path $RepoRoot "scripts/windows/$scriptName"))
            $paths = [regex]::Matches($text, '\$info\.([A-Za-z][A-Za-z0-9]*(?:\.[A-Za-z][A-Za-z0-9]*)*)') | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique
            Assert-True ($paths.Count -gt 3) "$scriptName reads BUILD_INFO fields"
            foreach ($path in $paths) {
                $cursor = $info
                $found = $true
                foreach ($segment in $path.Split('.')) {
                    if ($null -ne $cursor -and ($cursor.PSObject.Properties.Name -contains $segment)) { $cursor = $cursor.$segment } else { $found = $false; break }
                }
                Assert-True $found "$scriptName reads `$info.$path and BUILD_INFO.json has it"
            }
        }
    }

    # ---------------------------------------------------------------------------------------------------------
    Test-Case 'TRX summary reports real counts and failures' {
        $trx = @'
<?xml version="1.0" encoding="UTF-8"?>
<TestRun id="x" xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
  <Results>
    <UnitTestResult testName="Passes" outcome="Passed" />
    <UnitTestResult testName="Breaks" outcome="Failed"><Output><ErrorInfo><Message>boom   went the
 thing</Message></ErrorInfo></Output></UnitTestResult>
  </Results>
  <ResultSummary outcome="Failed"><Counters total="2" executed="2" passed="1" failed="1" error="0" timeout="0" aborted="0" inconclusive="0" notExecuted="0" /></ResultSummary>
</TestRun>
'@
        $trxPath = Join-Path $tempRoot 'sample.trx'
        [System.IO.File]::WriteAllText($trxPath, $trx)
        $summaryFile = Join-Path $tempRoot 'trx-summary.md'
        $env:GITHUB_STEP_SUMMARY = $summaryFile
        try { $result = Invoke-ScriptProcess -ScriptPath (Join-Path $CiDirectory 'Write-TrxSummary.ps1') -Arguments @('-TrxPath', $trxPath, '-Title', 'Sample') }
        finally { Remove-Item Env:GITHUB_STEP_SUMMARY -ErrorAction SilentlyContinue }
        Assert-Equal 0 $result.ExitCode 'reporter exits 0'
        $summary = [System.IO.File]::ReadAllText($summaryFile)
        Assert-True ($summary -match '\| passed \| 1 \|') 'passed counter shown'
        Assert-True ($summary -match '\| failed \| 1 \|') 'failed counter shown'
        Assert-True ($summary -match '`Breaks` - boom went the thing') 'failed test and normalized message shown'
        $env:GITHUB_STEP_SUMMARY = (Join-Path $tempRoot 'trx-missing.md')
        try { $result = Invoke-ScriptProcess -ScriptPath (Join-Path $CiDirectory 'Write-TrxSummary.ps1') -Arguments @('-TrxPath', (Join-Path $tempRoot 'does-not-exist.trx')) }
        finally { Remove-Item Env:GITHUB_STEP_SUMMARY -ErrorAction SilentlyContinue }
        Assert-Equal 0 $result.ExitCode 'missing TRX does not crash'
        Assert-True (([System.IO.File]::ReadAllText((Join-Path $tempRoot 'trx-missing.md'))) -match 'No TRX report was produced') 'missing TRX is stated plainly, not shown as a pass'
    }

    Test-Case 'TRX gate: passes only when tests really ran, and fails closed otherwise' {
        function New-Trx {
            param([string]$Directory, [string]$Name, [int]$Total, [int]$Executed, [int]$Passed, [int]$Failed = 0, [int]$NotExecuted = 0)
            New-Item -ItemType Directory -Force -Path $Directory | Out-Null
            $xml = ('<?xml version="1.0" encoding="UTF-8"?><TestRun id="x" xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><ResultSummary outcome="Completed"><Counters total="{0}" executed="{1}" passed="{2}" failed="{3}" error="0" timeout="0" aborted="0" inconclusive="0" notExecuted="{4}" /></ResultSummary></TestRun>' -f $Total, $Executed, $Passed, $Failed, $NotExecuted)
            [System.IO.File]::WriteAllText((Join-Path $Directory $Name), $xml)
        }
        function Invoke-Gate {
            param([string]$Directory, [string[]]$Extra = @())
            $summaryFile = Join-Path $tempRoot ('gate-' + [Guid]::NewGuid().ToString('N') + '.md')
            $env:GITHUB_STEP_SUMMARY = $summaryFile
            try { $run = Invoke-ScriptProcess -ScriptPath (Join-Path $CiDirectory 'Assert-TrxResults.ps1') -Arguments (@('-ResultsDirectory', $Directory, '-Title', 'Gate') + $Extra) }
            finally { Remove-Item Env:GITHUB_STEP_SUMMARY -ErrorAction SilentlyContinue }
            $summaryText = ''
            if (Test-Path -LiteralPath $summaryFile) { $summaryText = [System.IO.File]::ReadAllText($summaryFile) }
            [pscustomobject]@{ ExitCode = $run.ExitCode; Output = $run.Output; Summary = $summaryText }
        }

        $clean = Join-Path $tempRoot 'gate-clean'
        New-Trx $clean 'a.trx' 10 10 10
        $result = Invoke-Gate $clean
        Assert-Equal 0 $result.ExitCode 'a clean report passes'
        Assert-True ($result.Summary -match '\| \*\*All reports\*\* \| \| \*\*10\*\* \| \*\*10\*\* \| \| \*\*0\*\* \|') 'the real totals are shown'
        Assert-True ($result.Summary -notmatch 'were not executed') 'no not-executed note when nothing was skipped'

        $skipped = Join-Path $tempRoot 'gate-skipped'
        New-Trx $skipped 'a.trx' 10 6 6 0 4
        $result = Invoke-Gate $skipped @('-NotExecutedExplanation', 'Fixtures are not ported.')
        Assert-Equal 0 $result.ExitCode 'skipped tests are allowed when the job says so'
        Assert-True ($result.Summary -match '4 test\(s\) were not executed\.\*\* Fixtures are not ported\.') 'skipped tests are named in the summary with the explanation, so green is not mistaken for full coverage'

        $result = Invoke-Gate $skipped @('-FailOnNotExecuted')
        Assert-Equal 1 $result.ExitCode 'skipped tests fail the job when every test must run'
        Assert-True ($result.Output -match '4 test\(s\) were not executed') 'the failure names the skipped count'

        $nothingRan = Join-Path $tempRoot 'gate-nothing-ran'
        New-Trx $nothingRan 'a.trx' 4 0 0 0 4
        $result = Invoke-Gate $nothingRan @('-NotExecutedExplanation', 'whatever')
        Assert-Equal 1 $result.ExitCode 'a run that executed nothing fails even when skipping is allowed'
        Assert-True ($result.Output -match 'executed no tests') 'the failure says that nothing ran'

        $failedDir = Join-Path $tempRoot 'gate-failed'
        New-Trx $failedDir 'a.trx' 10 10 9 1
        $result = Invoke-Gate $failedDir
        Assert-Equal 1 $result.ExitCode 'a failed test fails the gate even if the runner exit code was ignored'

        $result = Invoke-Gate (Join-Path $tempRoot 'gate-does-not-exist')
        Assert-Equal 1 $result.ExitCode 'no report means no evidence, so the gate fails'
        Assert-True ($result.Output -match 'No TRX report was found') 'the missing report is stated plainly'

        $mixed = Join-Path $tempRoot 'gate-mixed'
        New-Trx $mixed 'a.trx' 10 10 10
        New-Trx $mixed 'b.trx' 5 3 3 0 2
        $result = Invoke-Gate $mixed @('-FailOnNotExecuted')
        Assert-Equal 1 $result.ExitCode 'one report with skipped tests fails the whole gate'
        Assert-True ($result.Output -match '2 test\(s\) were not executed') 'skipped counts are summed over all reports'

        $broken = Join-Path $tempRoot 'gate-broken'
        New-Item -ItemType Directory -Force -Path $broken | Out-Null
        [System.IO.File]::WriteAllText((Join-Path $broken 'a.trx'), '<TestRun><oops')
        $result = Invoke-Gate $broken
        Assert-Equal 1 $result.ExitCode 'an unreadable report fails the gate'
        Assert-True ($result.Output -match 'not valid XML') 'the unreadable report is named'
    }

    Test-Case 'AOT warning gate: fails on IL warnings and on a log that proves no native compilation happened' {
        function Invoke-AotGate {
            param([string]$LogText, [switch]$NoFile)
            $logPath = Join-Path $tempRoot ('aot-' + [Guid]::NewGuid().ToString('N') + '.log')
            if (-not $NoFile) { [System.IO.File]::WriteAllText($logPath, $LogText) }
            $run = Invoke-ScriptProcess -ScriptPath (Join-Path $CiDirectory 'Assert-NoAotWarnings.ps1') -Arguments @('-LogPath', $logPath)
            [pscustomobject]@{ ExitCode = $run.ExitCode; Output = $run.Output }
        }

        # Shapes taken from real publish logs: ILC progress, benign C++ linker notes (not AOT analysis), and real IL warnings.
        $progress = "  Determining projects to restore...`n  Generating native code`n"
        $benign = "EXEC : warning : /var/folders/x/clang/ModuleCache/y.pcm: No such file or directory [/repo/p.csproj]`n  note: while processing /var/folders/x/clang/ModuleCache/y.pcm`n"
        $warnings = "ILC : Trim analysis warning IL2080: Some.Type.Method(Type): 'this' argument does not satisfy 'DynamicallyAccessedMemberTypes.PublicFields'`nILC : AOT analysis warning IL3050: Some.Type.Other(): Using member 'X' which has 'RequiresDynamicCodeAttribute'`nILC : Trim analysis warning IL2080: Some.Type.Third(Type): 'this' argument does not satisfy`n"

        $result = Invoke-AotGate ($progress + $benign)
        Assert-Equal 0 $result.ExitCode 'a log with native compilation and only benign linker notes passes'

        $result = Invoke-AotGate ($progress + $benign + $warnings)
        Assert-Equal 1 $result.ExitCode 'IL warnings fail the gate'
        Assert-True ($result.Output -match '3 trim/AOT analysis warning\(s\): IL2080 x2, IL3050 x1') 'the failure counts warnings per code'

        $result = Invoke-AotGate ($benign)
        Assert-Equal 1 $result.ExitCode 'a log without ILC progress fails: no warnings would mean nothing'
        Assert-True ($result.Output -match 'native compiler did not run') 'the failure says why'

        $result = Invoke-AotGate '' -NoFile
        Assert-Equal 1 $result.ExitCode 'a missing log fails'
    }

    Test-Case 'Windows-only scripts refuse to run elsewhere (and say why)' {
        if ($env:OS -eq 'Windows_NT') { Write-Host '    (running on Windows; skipped)'; return }
        $result = Invoke-ScriptProcess -ScriptPath (Join-Path $CiDirectory 'New-EphemeralSigningCert.ps1') -Arguments @('-PfxPath', (Join-Path $tempRoot 'x.pfx'), '-CerPath', (Join-Path $tempRoot 'x.cer'))
        Assert-True ($result.ExitCode -ne 0 -and $result.Output -match 'needs Windows') 'cert script fails fast off Windows'
        Assert-True (-not (Test-Path -LiteralPath (Join-Path $tempRoot 'x.pfx'))) 'no private key file is created'
        $result = Invoke-ScriptProcess -ScriptPath (Join-Path $RepoRoot 'scripts/windows/Install-FilenQTest.ps1') -Arguments @('-PackageDirectory', $tempRoot)
        Assert-True ($result.ExitCode -ne 0 -and $result.Output -match 'Windows only') 'installer fails fast off Windows'
        $result = Invoke-ScriptProcess -ScriptPath (Join-Path $CiDirectory 'Remove-EphemeralSigningCert.ps1') -Arguments @('-Thumbprint', ('A' * 40))
        Assert-Equal 0 $result.ExitCode 'cleanup script never fails the job'
    }
}
finally {
    Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host ''
Write-Host ('Assertions passed: {0}' -f $script:passed)
if ($script:failures.Count -gt 0) {
    Write-Host ('FAILED: {0} problem(s)' -f $script:failures.Count) -ForegroundColor Red
    $script:failures | ForEach-Object { Write-Host ('  - ' + $_) -ForegroundColor Red }
    exit 1
}
Write-Host 'All CI script tests passed.'
