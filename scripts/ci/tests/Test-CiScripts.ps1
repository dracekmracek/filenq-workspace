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

# Helpers for the synthetic-fixture tests. The checksums are written again here, on purpose and independently of the generator's C#:
# a mistake in the generator's CRC-32 or Adler-32 must not be hidden by the same mistake in the check.
$script:sha256 = [System.Security.Cryptography.SHA256]::Create()
$script:crcTable = $null

function Get-Sha256Hex {
    param([byte[]]$Bytes)
    return ([System.BitConverter]::ToString($script:sha256.ComputeHash($Bytes))).Replace('-', '').ToLowerInvariant()
}

function Get-Crc32 {
    param([byte[]]$Bytes)
    if ($null -eq $script:crcTable) {
        $table = New-Object 'int64[]' 256
        for ($n = 0; $n -lt 256; $n++) {
            $c = [int64]$n
            for ($k = 0; $k -lt 8; $k++) {
                if (($c -band 1) -eq 1) { $c = [int64]3988292384 -bxor ($c -shr 1) } else { $c = $c -shr 1 }
            }
            $table[$n] = $c
        }
        $script:crcTable = $table
    }
    $crc = [int64]4294967295
    foreach ($b in $Bytes) { $crc = $script:crcTable[[int](($crc -bxor $b) -band 255)] -bxor ($crc -shr 8) }
    return ($crc -bxor [int64]4294967295)
}

function Get-Adler32 {
    param([byte[]]$Bytes)
    $a = [int64]1
    $b = [int64]0
    foreach ($value in $Bytes) {
        $a = ($a + $value) % 65521
        $b = ($b + $a) % 65521
    }
    return ($b * 65536 + $a)
}

function Read-FixtureManifest {
    param([string]$Path)
    $rows = New-Object System.Collections.Generic.List[object]
    foreach ($line in ([System.IO.File]::ReadAllText($Path, (New-Object System.Text.UTF8Encoding($false))).Split([char]"`n"))) {
        if ($line.Length -eq 0) { continue }
        $fields = $line.Split([char]"`t")
        [void]$rows.Add([pscustomobject]@{ Name = $fields[0]; Size = [int64]$fields[1]; Time = $fields[2]; Hash = $fields[3] })
    }
    return $rows.ToArray()
}

function Read-PngChunks {
    param([byte[]]$Bytes)
    $chunks = New-Object System.Collections.Generic.List[object]
    $position = 8
    while ($position -lt $Bytes.Length) {
        $length = [int](([int64]$Bytes[$position] * 16777216) + ([int64]$Bytes[$position + 1] * 65536) + ([int64]$Bytes[$position + 2] * 256) + [int64]$Bytes[$position + 3])
        $type = [System.Text.Encoding]::ASCII.GetString($Bytes, $position + 4, 4)
        $body = New-Object byte[] $length
        [System.Array]::Copy($Bytes, $position + 8, $body, 0, $length)
        $stored = ([int64]$Bytes[$position + 8 + $length] * 16777216) + ([int64]$Bytes[$position + 9 + $length] * 65536) + ([int64]$Bytes[$position + 10 + $length] * 256) + [int64]$Bytes[$position + 11 + $length]
        [void]$chunks.Add([pscustomobject]@{ Type = $type; Body = $body; Crc = $stored })
        $position += 12 + $length
    }
    return $chunks.ToArray()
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
        Assert-Equal 0 (@($problems).Count) 'untouched files verify'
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

        # A wrong namespace parses fine and fails only when the line runs (the tester installer named System.Security.Cryptography.X509Store).
        $wrongType = @'
$store = New-Object System.Security.Cryptography.X509Store('TrustedPeople', 'LocalMachine')
$right = New-Object System.Security.Cryptography.X509Certificates.X509Store('TrustedPeople', 'LocalMachine')
[System.Securty.Nope]::Thing()
'@
        [System.IO.File]::WriteAllText((Join-Path $fakeRoot 'scripts/windows/bad.ps1'), $wrongType)
        $result = Invoke-ScriptProcess -ScriptPath (Join-Path $CiDirectory 'Test-PowerShellSyntax.ps1') -Arguments @('-Root', $fakeRoot, '-Compat51Path', 'scripts/windows/bad.ps1')
        Assert-Equal 1 $result.ExitCode 'a type with a wrong namespace makes the gate fail'
        Assert-True ($result.Output -match [regex]::Escape('[System.Security.Cryptography.X509Store]')) 'gate names the type of New-Object that does not exist'
        Assert-True ($result.Output -match [regex]::Escape('[System.Securty.Nope]')) 'gate names the type of a type expression that does not exist'
        Assert-True ($result.Output -notmatch [regex]::Escape('[System.Security.Cryptography.X509Certificates.X509Store]')) 'gate does not report a type that exists'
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
        Assert-Equal 0 (@(Get-CertificateUsageProblem -Certificate $good.Certificate -ExpectedThumbprint $thumb -ExpectedSubject 'CN=Files').Count) 'valid certificate has no problems'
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
        Assert-Equal 1 (@($info.package.dependencies).Count) 'exactly the x64 dependency is recorded'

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

    Test-Case 'package license report: classifies what packages declare and never follows a hostile license path' {
        $fixture = Join-Path $tempRoot 'licenses'
        $packages = Join-Path $fixture 'packages'
        New-Item -ItemType Directory -Force -Path $packages | Out-Null

        function New-FixturePackage {
            param([string]$Id, [string]$Version, [string]$MetadataXml, [hashtable]$Files = @{}, [string]$Namespace = 'http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd')
            $folder = Join-Path $packages (Join-Path $Id.ToLowerInvariant() $Version)
            New-Item -ItemType Directory -Force -Path $folder | Out-Null
            $nuspec = '<?xml version="1.0"?><package xmlns="{0}"><metadata><id>{1}</id><version>{2}</version>{3}</metadata></package>' -f $Namespace, $Id, $Version, $MetadataXml
            [System.IO.File]::WriteAllText((Join-Path $folder ($Id.ToLowerInvariant() + '.nuspec')), $nuspec)
            foreach ($name in $Files.Keys) {
                $target = Join-Path $folder $name
                New-Item -ItemType Directory -Force -Path (Split-Path -Parent $target) | Out-Null
                [System.IO.File]::WriteAllText($target, $Files[$name])
            }
        }

        New-FixturePackage 'A.Expr' '1.0.0' '<license type="expression">MIT</license>'
        New-FixturePackage 'B.File' '2.0.0' '<license type="file">LICENSE.txt</license>' @{ 'LICENSE.txt' = "`n`nApache License`n Version 2.0`n" }
        New-FixturePackage 'C.Url' '3.0.0' '<licenseUrl>https://example.invalid/license</licenseUrl>' -Namespace 'http://schemas.microsoft.com/packaging/2012/06/nuspec.xsd'
        New-FixturePackage 'D.None' '4.0.0' ''
        New-Item -ItemType Directory -Force -Path (Join-Path $packages 'e.missing/5.0.0') | Out-Null
        # The nuspec is untrusted: "../../secret.txt" from the package folder resolves to a file outside the package.
        New-FixturePackage 'F.Hostile' '6.0.0' '<license type="file">../../secret.txt</license>'
        [System.IO.File]::WriteAllText((Join-Path $packages 'secret.txt'), "TOP SECRET LINE`n")
        # <license> wins; the deprecation placeholder URL that NuGet writes next to it must not change the result.
        New-FixturePackage 'G.Both' '7.0.0' '<license type="expression">BSD-3-Clause</license><licenseUrl>https://aka.ms/deprecateLicenseUrl</licenseUrl>'
        New-FixturePackage 'J.MissingFile' '9.0.0' '<license type="file">NOTHERE.txt</license>'
        # Found by running the script on real data: nuspecs written on Windows use backslashes (LibGit2Sharp.NativeBinaries).
        New-FixturePackage 'K.Backslash' '10.0.0' '<license type="file">sub\LICENSE.txt</license>' @{ 'sub/LICENSE.txt' = "MIT License`n" }
        # The same separator must not let a traversal through on Unix, where .NET treats a backslash as a file-name character.
        New-FixturePackage 'L.HostileBackslash' '11.0.0' '<license type="file">..\..\secret.txt</license>'
        New-FixturePackage 'M.Absolute' '12.0.0' ('<license type="file">{0}</license>' -f (Join-Path $packages 'secret.txt'))

        $assetsPath = Join-Path $fixture 'project.assets.json'
        $libraries = [ordered]@{
            'A.Expr/1.0.0'          = @{ type = 'package'; path = 'a.expr/1.0.0' }
            'B.File/2.0.0'          = @{ type = 'package'; path = 'b.file/2.0.0' }
            'C.Url/3.0.0'           = @{ type = 'package'; path = 'c.url/3.0.0' }
            'D.None/4.0.0'          = @{ type = 'package'; path = 'd.none/4.0.0' }
            'E.Missing/5.0.0'       = @{ type = 'package'; path = 'e.missing/5.0.0' }
            'F.Hostile/6.0.0'       = @{ type = 'package'; path = 'f.hostile/6.0.0' }
            'G.Both/7.0.0'          = @{ type = 'package'; path = 'g.both/7.0.0' }
            'H.Gone/8.0.0'          = @{ type = 'package'; path = 'h.gone/8.0.0' }
            'I.Project/1.0.0'       = @{ type = 'project'; path = 'i.project/i.project.csproj' }
            'J.MissingFile/9.0.0'   = @{ type = 'package'; path = 'j.missingfile/9.0.0' }
            'K.Backslash/10.0.0'    = @{ type = 'package'; path = 'k.backslash/10.0.0' }
            'L.HostileBackslash/11.0.0' = @{ type = 'package'; path = 'l.hostilebackslash/11.0.0' }
            'M.Absolute/12.0.0'     = @{ type = 'package'; path = 'm.absolute/12.0.0' }
        }
        $assetsObject = [ordered]@{
            version                     = 3
            targets                     = [ordered]@{ 'net10.0/win-x64' = @{}; 'net10.0' = @{} }
            project                     = @{ restore = @{ projectName = 'Fixture.App' } }
            libraries                   = $libraries
            projectFileDependencyGroups = @{ 'net10.0' = @('A.Expr >= 1.0.0', 'B.File >= 2.0.0') }
            packageFolders              = @{ ($packages + [System.IO.Path]::DirectorySeparatorChar) = @{} }
        }
        [System.IO.File]::WriteAllText($assetsPath, ($assetsObject | ConvertTo-Json -Depth 6))
        $script = Join-Path $CiDirectory 'Get-PackageLicenses.ps1'

        $jsonPath = Join-Path $fixture 'report.json'
        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-AssetsFile', $assetsPath, '-Format', 'Json', '-OutputPath', $jsonPath)
        Assert-Equal 0 $result.ExitCode 'the report succeeds; the package folder comes from the assets file'
        $report = Get-Content -LiteralPath $jsonPath -Raw | ConvertFrom-Json
        Assert-Equal 'Fixture.App' $report.Project 'the project name is taken from the assets file'
        Assert-Equal 'net10.0, net10.0/win-x64' (@($report.Targets) -join ', ') 'the resolved targets are reported, sorted'
        Assert-Equal 12 $report.PackageCount 'twelve packages are reported and the project reference is ignored'
        Assert-Equal 2 $report.Counts.Expression 'two packages declare an SPDX expression'
        Assert-Equal 6 $report.Counts.File 'six packages declare a license file'
        Assert-Equal 1 $report.Counts.UrlOnly 'one package declares only a URL'
        Assert-Equal 1 $report.Counts.None 'one package declares nothing'
        Assert-Equal 2 $report.Counts.Unknown 'a missing nuspec and a missing package folder are reported as unknown, never as fine'

        $byId = @{}
        foreach ($p in $report.Packages) { $byId[$p.Id] = $p }
        Assert-Equal 'Expression' $byId['A.Expr'].Kind 'expression kind'
        Assert-Equal 'MIT' $byId['A.Expr'].License 'expression text'
        Assert-True $byId['A.Expr'].Direct 'a package listed in projectFileDependencyGroups is direct'
        Assert-True (-not $byId['G.Both'].Direct) 'a package that is not listed is transitive'
        Assert-Equal 'File' $byId['B.File'].Kind 'file kind'
        Assert-Equal 'Apache License' $byId['B.File'].Detail 'the first non-empty line of the license file is shown'
        Assert-Equal 'UrlOnly' $byId['C.Url'].Kind 'url-only kind (older nuspec namespace is matched too)'
        Assert-Equal 'https://example.invalid/license' $byId['C.Url'].Detail 'the URL is shown for review'
        Assert-Equal 'None' $byId['D.None'].Kind 'none kind'
        Assert-Equal 'Unknown' $byId['E.Missing'].Kind 'folder without nuspec'
        Assert-Equal '(nuspec not found)' $byId['E.Missing'].License 'and it says why'
        Assert-Equal 'File' $byId['F.Hostile'].Kind 'hostile license path is still reported as a file license'
        Assert-True ($byId['F.Hostile'].Detail -match 'outside the package') 'but the path outside the package is flagged'
        Assert-True ($result.RawOutput -notmatch 'TOP SECRET' -and (Get-Content -LiteralPath $jsonPath -Raw) -notmatch 'TOP SECRET') 'a file outside the package is never read'
        Assert-Equal 'Expression' $byId['G.Both'].Kind '<license> wins over the deprecated URL'
        Assert-Equal 'BSD-3-Clause' $byId['G.Both'].License 'and the expression is the one reported'
        Assert-Equal 'Unknown' $byId['H.Gone'].Kind 'package folder that does not exist'
        Assert-True ($byId['J.MissingFile'].Detail -match 'missing from the package') 'declared license file that is not in the package'
        Assert-Equal 'MIT License' $byId['K.Backslash'].Detail 'a backslash path from a Windows-authored nuspec resolves on every OS'
        Assert-True ($byId['L.HostileBackslash'].Detail -match 'outside the package') 'a backslash traversal is refused on every OS'
        Assert-True ($byId['M.Absolute'].Detail -match 'outside the package') 'an absolute license path is refused'

        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-AssetsFile', $assetsPath)
        Assert-Equal 0 $result.ExitCode 'the markdown report succeeds'
        $markdown = $result.RawOutput
        Assert-True ($markdown -match 'resolved closure of `Fixture\.App`') 'the heading names the project'
        Assert-True ($markdown -match 'Resolved for: `net10\.0`, `net10\.0/win-x64`\.') 'the heading names the targets the closure was resolved for'
        $reviewStart = $markdown.IndexOf('## Needs manual review')
        $reviewEnd = $markdown.IndexOf('## By SPDX expression')
        Assert-True ($reviewStart -ge 0 -and $reviewEnd -gt $reviewStart) 'the markdown has the review and expression sections'
        $review = $markdown.Substring($reviewStart, $reviewEnd - $reviewStart)
        foreach ($name in 'B.File', 'C.Url', 'D.None', 'E.Missing', 'F.Hostile', 'H.Gone', 'J.MissingFile') {
            Assert-True ($review -match [regex]::Escape($name)) "$name needs manual review"
        }
        Assert-True ($review -notmatch 'A\.Expr' -and $review -notmatch 'G\.Both') 'packages with an SPDX expression are not in the review list'
        Assert-True ($markdown -match '\| MIT \| 1 \|') 'the expression table counts MIT'

        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-AssetsFile', (Join-Path $fixture 'nope.json'))
        Assert-True ($result.ExitCode -ne 0 -and $result.Output -match 'Assets file not found') 'a missing assets file fails'
        $notAssets = Join-Path $fixture 'not-assets.json'
        [System.IO.File]::WriteAllText($notAssets, '{}')
        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-AssetsFile', $notAssets)
        Assert-True ($result.ExitCode -ne 0 -and $result.Output -match 'Not a NuGet assets file') 'a JSON file that is not an assets file fails'
        $noFolder = Join-Path $fixture 'no-folder.json'
        [System.IO.File]::WriteAllText($noFolder, '{"libraries":{}}')
        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-AssetsFile', $noFolder)
        Assert-True ($result.ExitCode -ne 0 -and $result.Output -match 'lists no package folder') 'without a package folder the script asks for one instead of guessing'
    }

    Test-Case 'documentation reference gate: accepts real references and fails on every kind of broken one' {
        $repo = Join-Path $tempRoot 'docrefs-repo'
        New-Item -ItemType Directory -Force -Path (Join-Path $repo 'src/dir'), (Join-Path $repo 'docs'), (Join-Path $repo 'docs/empty') | Out-Null
        [System.IO.File]::WriteAllText((Join-Path $repo 'src/a.cs'), ((1..10 | ForEach-Object { "line $_" }) -join "`n") + "`n")
        [System.IO.File]::WriteAllText((Join-Path $repo 'src/dir/b.cs'), "one`ntwo`nthree`n")
        [System.IO.File]::WriteAllText((Join-Path $repo 'README.md'), "# readme`n")
        [System.IO.File]::WriteAllText((Join-Path $repo 'docs/other.md'), "# other`n")

        $ok = @(
            '# Title',
            '',
            'A file `src/a.cs`, a line `src/a.cs:3` and a range `src/a.cs:2-10`.',
            'Several on one line: `src/a.cs:1`, `:5`, `:7-9`.',
            'A directory `src/dir/` and a file in it `src/dir/b.cs:3`.',
            'A root file `README.md`, a link [other](other.md), with a fragment [x](other.md#section), [ext](https://example.com/x) and [anchor](#title).',
            'An empty directory is a valid target: `docs/empty/`.',
            'Prose, not references: `src/*.cs`, `Foo/bar.cs`, `HKCU\Software\Files`, `src/a b.cs`, `ssh://host:22`, `https://x/y.cs:3`.',
            '',
            '```text',
            '`src/missing.cs:999` inside a fenced block is ignored',
            '```'
        )
        [System.IO.File]::WriteAllText((Join-Path $repo 'docs/ok.md'), ($ok -join "`n") + "`n")

        # One broken reference per line, so the report can be checked line by line.
        $bad = @(
            '# Bad',                                  # 1
            '',                                       # 2
            'Missing `src/missing.cs`.',              # 3
            'Beyond the end `src/a.cs:11`.',          # 4
            'Backwards `src/a.cs:5-3`.',              # 5
            'Zero `src/a.cs:0`.',                     # 6
            'A directory with a line `src/dir/:3`.',  # 7
            'A real file, then a blank line: `src/a.cs`.', # 8
            '',                                       # 9
            'No file before `:4`.',                   # 10 (line 8 must not leak across the blank line)
            '',                                       # 11
            'A [broken link](nope.md).',              # 12
            'An [escaping link](../../outside.md).',  # 13
            'Wrong case `Src/a.cs`.',                 # 14
            'Wrong case deeper `src/A.cs:1`.',        # 15
            'Fine again `src/a.cs:3`.',               # 16
            # PowerShell unrolls a collection returned from a function. src/dir holds exactly ONE entry (b.cs): a leaked string
            # would make "b" a substring match, and an empty directory would leak $null and crash the script.
            'A prefix of the only entry `src/dir/b`.',          # 17
            'Inside an empty directory `docs/empty/none.md`.'   # 18
        )
        [System.IO.File]::WriteAllText((Join-Path $repo 'docs/bad.md'), ($bad -join "`n") + "`n")
        $script = Join-Path $CiDirectory 'Test-DocReferences.ps1'

        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-RepositoryRoot', $repo, '-Path', 'docs/ok.md')
        Assert-Equal 0 $result.ExitCode 'a document whose references all resolve passes'
        Assert-True ($result.Output -match 'Checked 12 reference\(s\) in 1 document\(s\)') 'it reports how many references it really checked'

        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-RepositoryRoot', $repo, '-Path', 'docs/bad.md')
        Assert-Equal 1 $result.ExitCode 'a document with broken references fails'
        $report = $result.RawOutput
        Assert-True ($report -match '(?m)docs/bad\.md:3: path does not exist') 'a missing file is reported on its line'
        Assert-True ($report -match '(?m)docs/bad\.md:4: line 11 does not exist; the file has 10 lines') 'a line beyond the end of the file is reported with the real length'
        Assert-True ($report -match '(?m)docs/bad\.md:5: the line range ends before it starts') 'a backwards range is reported'
        Assert-True ($report -match '(?m)docs/bad\.md:6: line numbers start at 1') 'line 0 is reported'
        Assert-True ($report -match '(?m)docs/bad\.md:7: a line suffix needs a file') 'a line suffix on a directory is reported'
        Assert-True ($report -notmatch 'docs/bad\.md:8:') 'a valid file reference is not reported'
        Assert-True ($report -match "(?m)docs/bad\.md:10: line reference ':4' has no file reference") 'a bare line reference does not borrow a file from before a blank line'
        Assert-True ($report -match '(?m)docs/bad\.md:12: link target does not exist: nope\.md') 'a broken relative link is reported'
        Assert-True ($report -match '(?m)docs/bad\.md:13: link points outside the repository') 'a link that escapes the repository is reported'
        Assert-True ($report -match '(?m)docs/bad\.md:14: path does not exist \(exact letter case\)') 'a wrong-case first segment is checked, not skipped as prose'
        Assert-True ($report -match '(?m)docs/bad\.md:15: path does not exist \(exact letter case\)') 'a wrong-case file name is reported'
        Assert-True ($report -notmatch 'docs/bad\.md:16:') 'a valid reference after the failures is not reported'
        Assert-True ($report -match '(?m)docs/bad\.md:17: path does not exist') 'a prefix of the only entry of a directory is not a match'
        Assert-True ($report -match '(?m)docs/bad\.md:18: path does not exist') 'a reference into an empty directory is reported instead of crashing'
        Assert-True ($report -match '12 broken reference\(s\)') 'every broken reference is counted, none hidden by the first failure'

        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-RepositoryRoot', $repo, '-Path', 'docs/empty')
        Assert-True ($result.ExitCode -ne 0 -and $result.Output -match 'No Markdown documents found') 'a gate that examined nothing fails instead of passing'
        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-RepositoryRoot', $repo, '-Path', 'docs/nothing-here')
        Assert-True ($result.ExitCode -ne 0 -and $result.Output -match 'Path not found') 'a path that does not exist fails'
    }

    Test-Case 'documentation reference gate: the default scope covers docs, filenq and UPSTREAM.md' {
        $repo = Join-Path $tempRoot 'docrefs-scope-repo'
        New-Item -ItemType Directory -Force -Path (Join-Path $repo 'docs/sub'), (Join-Path $repo 'filenq/mod') | Out-Null
        [System.IO.File]::WriteAllText((Join-Path $repo 'real.txt'), "x`n")
        $documents = @('docs/a.md', 'docs/sub/b.md', 'filenq/mod/c.md', 'UPSTREAM.md')
        $outside = Join-Path $repo 'NOTES.md'
        foreach ($document in $documents) { [System.IO.File]::WriteAllText((Join-Path $repo $document), "A fine reference: ``real.txt``.`n") }
        # Not an owned document: a broken reference in it must not be looked at.
        [System.IO.File]::WriteAllText($outside, "Not scanned: ``docs/never-written.md``.`n")
        $script = Join-Path $CiDirectory 'Test-DocReferences.ps1'

        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-RepositoryRoot', $repo)
        Assert-Equal 0 $result.ExitCode 'with no -Path the owned documents are scanned and pass'
        Assert-True ($result.Output -match 'Checked 4 reference\(s\) in 4 document\(s\)') 'all four owned documents are in the default scope, a root document that is not owned is not'

        foreach ($document in $documents) {
            $original = [System.IO.File]::ReadAllText((Join-Path $repo $document))
            [System.IO.File]::WriteAllText((Join-Path $repo $document), "A broken reference: ``docs/never-written.md``.`n")
            $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-RepositoryRoot', $repo)
            Assert-Equal 1 $result.ExitCode ("a broken reference in $document fails the default run")
            Assert-True ($result.RawOutput -match ('(?m)' + [regex]::Escape($document) + ':1: path does not exist')) ("the report names $document and its line")
            [System.IO.File]::WriteAllText((Join-Path $repo $document), $original)
        }
    }

    Test-Case 'license header statistics: classify tracked files by their first lines, group them, and fail rather than report zeros' {
        if ($null -eq (Get-Command git -ErrorAction SilentlyContinue)) { Assert-True $false 'git is needed for this test and was not found on PATH'; return }
        $script = Join-Path $CiDirectory 'Get-LicenseHeaderStats.ps1'
        $plain = New-Object System.Text.UTF8Encoding($false)
        $withBom = New-Object System.Text.UTF8Encoding($true)
        $mitLine = '// Copyright (c) Files Community. Licensed under the MIT License.'
        function Write-Fixture {
            param([string]$Repo, [string]$Relative, [string]$Text, $Encoding = $plain)
            $full = Join-Path $Repo $Relative
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $full) | Out-Null
            [System.IO.File]::WriteAllText($full, $Text, $Encoding)
        }
        $filler = { param([int]$Count) (1..$Count | ForEach-Object { "// filler $_" }) -join "`n" }

        $repo = Join-Path $tempRoot 'license-stats-repo'
        New-Item -ItemType Directory -Force -Path $repo | Out-Null
        & git -C $repo init -q
        Assert-Equal 0 $LASTEXITCODE 'the fixture repository can be created'

        Write-Fixture $repo 'src/ProjA/mit.cs' "$mitLine`nclass A {}`n"
        Write-Fixture $repo 'src/ProjA/mpl.cs' "// SPDX-License-Identifier: MPL-2.0`nclass B {}`n"
        Write-Fixture $repo 'src/ProjA/sub/deeper/both.cs' "// Licensed under the MIT License`n// SPDX-License-Identifier: MPL-2.0`n"
        Write-Fixture $repo 'src/ProjB/dotnet.cs' "// Licensed to the .NET Foundation under one or more agreements.`n// The .NET Foundation licenses this file to you under the MIT license.`n"
        Write-Fixture $repo 'src/ProjB/none.xaml' "<Page />`n"
        Write-Fixture $repo 'src/ProjB/late.cs' ((& $filler 15) + "`n// Licensed under the MIT License`n")      # the header starts on line 16
        Write-Fixture $repo 'src/ProjB/late-ok.cs' ((& $filler 14) + "`n// Licensed under the MIT License`n")           # ... and this one on line 15
        Write-Fixture $repo 'src/ProjB/bom.h' "// Licensed under the MIT License`n" $withBom
        Write-Fixture $repo 'src/ProjB/Upper.CS' "$mitLine`n"
        Write-Fixture $repo 'src/ProjB/empty.cs' ''
        Write-Fixture $repo 'src/ProjB/copyright-only.cs' "// Copyright (c) Someone`n"
        Write-Fixture $repo 'src/ProjB/other-spdx.cs' "// SPDX-License-Identifier: Apache-2.0`n"
        Write-Fixture $repo 'src/ProjB/pipe.cs' "// Licensed to the X | Y group`n"
        Write-Fixture $repo 'src/ProjB/notes.txt' "$mitLine`n"                       # tracked, but not a counted extension
        Write-Fixture $repo 'src/loose.cs' "$mitLine`n"                              # directly below the root
        Write-Fixture $repo 'tests/T1/t.cpp' "// SPDX-License-Identifier: MPL-2.0`n"
        Write-Fixture $repo 'other/outside.cs' "$mitLine`n"                          # not below a default root
        & git -C $repo add -A
        Assert-Equal 0 $LASTEXITCODE 'the fixture files can be tracked'
        Write-Fixture $repo 'src/ProjB/untracked.cs' "$mitLine`n"                    # created after git add: never counted

        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-RepositoryRoot', $repo, '-Format', 'Json', '-ListFiles')
        Assert-Equal 0 $result.ExitCode 'the statistics run on the fixture repository'
        $stats = $result.RawOutput | ConvertFrom-Json
        $total = $stats.total
        Assert-Equal 15 $total.Files 'tracked files with a counted extension below src and tests: untracked, other-extension and other-root files are excluded'
        Assert-Equal 5 $total.Mit 'MIT: plain, header on line 15, with a byte order mark, upper-case extension, directly below the root'
        Assert-Equal 2 $total.Mpl 'MPL-2.0 in a .cs and in a .cpp file'
        Assert-Equal 1 $total.Both 'a file with both identifiers is counted once, as Both'
        Assert-Equal 4 $total.OtherHeader 'a .NET Foundation header, a bare copyright line, another SPDX identifier and a line with a pipe character'
        Assert-Equal 3 $total.None 'a header on line 16, an empty file and a file without any header'
        Assert-Equal $total.Files ($total.Mit + $total.Mpl + $total.Both + $total.OtherHeader + $total.None) 'every file falls in exactly one class'

        $byGroup = @{}
        foreach ($entry in $stats.groups) { $byGroup[$entry.group] = $entry.counts }
        Assert-Equal 4 $byGroup.Count 'files are grouped by their first two path segments (a nested file belongs to its project, a root file to the root)'
        Assert-True ($byGroup['src'].Files -eq 1 -and $byGroup['src'].Mit -eq 1) 'a file directly below src is grouped under src'
        Assert-True ($byGroup['src/ProjA'].Files -eq 3 -and $byGroup['src/ProjA'].Both -eq 1 -and $byGroup['src/ProjA'].Mit -eq 1 -and $byGroup['src/ProjA'].Mpl -eq 1) 'a file three folders deep is counted in its project'
        Assert-True ($byGroup['src/ProjB'].Files -eq 10 -and $byGroup['src/ProjB'].Mit -eq 3 -and $byGroup['src/ProjB'].OtherHeader -eq 4 -and $byGroup['src/ProjB'].None -eq 3) 'the busiest project is counted class by class'
        Assert-True ($byGroup['tests/T1'].Files -eq 1 -and $byGroup['tests/T1'].Mpl -eq 1) 'tests are grouped like sources'

        $dotnet = @($stats.otherHeaders | Where-Object { $_.header -ceq '// Licensed to the .NET Foundation under one or more agreements.' })
        Assert-True ($dotnet.Count -eq 1 -and $dotnet[0].count -eq 1 -and $dotnet[0].files[0] -ceq 'src/ProjB/dotnet.cs') 'another header is reported with its first matching line and the file'
        $listed = @{}
        foreach ($entry in $stats.files) { $listed[$entry.Path] = $entry.Class }
        Assert-Equal 8 $listed.Count '-ListFiles names exactly the files that are neither Mit nor Mpl'
        Assert-Equal 'Both' $listed['src/ProjA/sub/deeper/both.cs'] 'a Both file is listed as Both'
        Assert-Equal 'None' $listed['src/ProjB/late.cs'] 'a header that starts after the examined lines is not a header'
        Assert-True (-not $listed.ContainsKey('src/ProjB/late-ok.cs')) 'a header on the last examined line counts'

        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-RepositoryRoot', $repo, '-Format', 'Json', '-HeaderLines', '16')
        $wider = ($result.RawOutput | ConvertFrom-Json).total
        Assert-True ($wider.Mit -eq 6 -and $wider.None -eq 2) 'a wider window finds the header on line 16, so the limit really is the parameter'

        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-RepositoryRoot', $repo, '-Roots', 'other')
        Assert-True ($result.ExitCode -eq 0 -and $result.RawOutput -match '(?m)^\| \*\*Total\*\* \| \*\*1\*\* \| \*\*1\*\* \| \*\*0\*\* \| \*\*0\*\* \| \*\*0\*\* \| \*\*0\*\* \|') 'the roots are a parameter: the file below other is counted when asked for, and only then'

        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-RepositoryRoot', $repo)
        Assert-True ($result.RawOutput -match '(?m)^\| `src/ProjB` \| 10 \| 3 \| 0 \| 0 \| 4 \| 3 \|') 'the Markdown table has one row per group with all six numbers'
        Assert-True ($result.RawOutput -match 'Licensed to the X \\\| Y group') 'a pipe character in a quoted header line cannot break the table'
        Assert-True ($result.RawOutput -notmatch 'Files that are neither') 'the per-file list appears only when asked for'

        $reportFile = Join-Path $tempRoot 'license-stats.md'
        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-RepositoryRoot', $repo, '-OutputPath', $reportFile)
        $bytes = [System.IO.File]::ReadAllBytes($reportFile)
        Assert-True ($result.ExitCode -eq 0 -and $bytes.Length -gt 0 -and -not ($bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB) -and $bytes[$bytes.Length - 1] -eq 10) '-OutputPath writes the report as UTF-8 without a byte order mark and with one final newline'

        # Failure modes: none of them may end in a report of zeros or a quiet success.
        $notRepo = Join-Path $tempRoot 'license-stats-not-a-repo'
        New-Item -ItemType Directory -Force -Path (Join-Path $notRepo 'src') | Out-Null
        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-RepositoryRoot', $notRepo)
        Assert-True ($result.ExitCode -ne 0 -and $result.Output -match 'git ls-files failed') 'a directory that is not a git repository is an error'

        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-RepositoryRoot', $repo, '-Roots', 'nothing-here')
        Assert-True ($result.ExitCode -ne 0 -and $result.Output -match 'refusing to report zeros') 'a scope without a single matching file is an error, not a table of zeros'

        # A repository in which every file is MIT: the lists of other headers and of listed files are empty (and must stay lists in JSON).
        $cleanRepo = Join-Path $tempRoot 'license-stats-clean'
        New-Item -ItemType Directory -Force -Path $cleanRepo | Out-Null
        & git -C $cleanRepo init -q
        Write-Fixture $cleanRepo 'src/P/a.cs' "$mitLine`n"
        & git -C $cleanRepo add -A
        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-RepositoryRoot', $cleanRepo, '-Format', 'Json', '-ListFiles')
        Assert-Equal 0 $result.ExitCode 'a repository without any other or missing header is reported, not crashed on'
        Assert-True ($result.RawOutput -match '"files":\s*\[\s*\]' -and $result.RawOutput -match '"otherHeaders":\s*\[\s*\]') 'nothing to list stays an empty list in the JSON'

        $goneRepo = Join-Path $tempRoot 'license-stats-gone'
        New-Item -ItemType Directory -Force -Path $goneRepo | Out-Null
        & git -C $goneRepo init -q
        Write-Fixture $goneRepo 'src/P/kept.cs' "$mitLine`n"
        Write-Fixture $goneRepo 'src/P/gone.cs' "$mitLine`n"
        & git -C $goneRepo add -A
        Remove-Item -LiteralPath (Join-Path $goneRepo 'src/P/gone.cs')
        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-RepositoryRoot', $goneRepo)
        Assert-True ($result.ExitCode -ne 0 -and $result.Output -match 'tracked file is missing from the working tree: src/P/gone\.cs') 'a tracked file that is gone from disk is an error naming the file'
    }

    Test-Case 'synthetic fixtures: the output is what the manifest says, valid, and identical on every run' {
        $script = Join-Path $RepoRoot 'scripts/perf/New-SyntheticFixture.ps1'
        $utf8 = New-Object System.Text.UTF8Encoding($false)
        # Recorded for generator version 1 and seed filenq-baseline-1. If this changes, the output changed: raise the generator version
        # and record the new digests in docs/PERFORMANCE_BUDGET.md.
        $goldenSmoke = '53e76372c2e5f44d8221baa52e2efc9062a82e72c142f826f8396fab713d41b2'

        $a = Join-Path $tempRoot 'fx-a'
        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-Layout', 'Smoke', '-OutputRoot', $a)
        Assert-Equal 0 $result.ExitCode 'the Smoke layout can be created'
        $folder = Join-Path $a 'Smoke'
        $manifestPath = Join-Path $a 'Smoke.manifest.tsv'
        $jsonPath = Join-Path $a 'Smoke.fixture.json'
        Assert-True ((Test-Path -LiteralPath $manifestPath -PathType Leaf) -and (Test-Path -LiteralPath $jsonPath -PathType Leaf)) 'the manifest and the fixture file lie beside the folder, not inside it'
        $meta = [System.IO.File]::ReadAllText($jsonPath, $utf8) | ConvertFrom-Json
        Assert-True ($meta.generator -ceq 'FilenQ.New-SyntheticFixture' -and $meta.generatorVersion -eq 1 -and $meta.layout -ceq 'Smoke' -and $meta.seed -ceq 'filenq-baseline-1' -and $meta.files -eq 120 -and $meta.images -eq 12) 'the fixture file names the generator, layout, seed and counts'
        Assert-Equal $goldenSmoke $meta.manifestSha256 'the Smoke manifest digest is the one recorded for generator version 1'
        Assert-Equal (Get-Sha256Hex ([System.IO.File]::ReadAllBytes($manifestPath))) $meta.manifestSha256 'the digest in the fixture file is the SHA-256 of the manifest file'

        $items = @(Get-ChildItem -LiteralPath $folder -Force)
        Assert-Equal 132 $items.Count 'the folder holds the 120 files and the 12 images and nothing else: manifest and JSON lie beside it, not inside'
        Assert-Equal 0 (@($items | Where-Object { $_.PSIsContainer }).Count) 'there is no sub-folder'
        $rows = @(Read-FixtureManifest $manifestPath)
        Assert-Equal 132 $rows.Count 'the manifest has one line per item'
        $ordered = $true
        for ($i = 1; $i -lt $rows.Count; $i++) { if ([string]::CompareOrdinal($rows[$i - 1].Name, $rows[$i].Name) -ge 0) { $ordered = $false } }
        Assert-True $ordered 'the manifest is sorted by ordinal comparison, so it does not depend on the culture of the machine'

        $wrongHash = @($rows | Where-Object { (Get-Sha256Hex ([System.IO.File]::ReadAllBytes((Join-Path $folder $_.Name)))) -cne $_.Hash })
        Assert-Equal 0 $wrongHash.Count 'every file has the SHA-256 that the manifest records'
        $wrongSize = @($rows | Where-Object { (New-Object System.IO.FileInfo (Join-Path $folder $_.Name)).Length -ne $_.Size })
        Assert-Equal 0 $wrongSize.Count 'every file has the size that the manifest records'
        $wrongTime = @($rows | Where-Object { (New-Object System.IO.FileInfo (Join-Path $folder $_.Name)).LastWriteTimeUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", [System.Globalization.CultureInfo]::InvariantCulture) -cne $_.Time })
        Assert-Equal 0 $wrongTime.Count 'every file has the modification time that the manifest records'

        $badName = @($rows | Where-Object { $_.Name -cnotmatch '^[^\\/:*?"<>|]+-\d{5}\.(txt|log|csv|json|xml|md|bin|dat|cfg|ini|yaml|tmp|png)$' })
        Assert-Equal 0 $badName.Count 'names are valid on Windows and macOS and use only the planned extensions'
        Assert-Equal 12 (@($rows | Where-Object { $_.Name -clike 'photo-*.png' }).Count) 'twelve images, named photo-NNNNN.png'
        Assert-Equal 120 (@($rows | Where-Object { $_.Name -cnotlike '*.png' }).Count) 'the other 120 items are files with text-like extensions, so no thumbnail or preview handler is triggered'
        Assert-True (@($rows | Where-Object { $_.Name -cmatch '[^\x00-\x7F]' }).Count -gt 0) 'some names use letters outside ASCII'
        Assert-Equal 0 (@($rows | Where-Object { -not $_.Name.IsNormalized([System.Text.NormalizationForm]::FormC) }).Count) 'such names are in composed form, which is what both file systems keep'
        Assert-True (@($rows | Where-Object { $_.Name -cnotlike '*.png' -and $_.Size -gt 32768 }).Count -eq 0 -and @($rows | Where-Object { $_.Name -clike '*.png' -and $_.Size -lt 100000 }).Count -eq 0) 'files are at most 32 KiB, images are real pictures (over 100 KB)'
        Assert-True (@($rows | Where-Object { [string]::CompareOrdinal($_.Time, '2023-01-01T00:00:00Z') -lt 0 -or [string]::CompareOrdinal($_.Time, '2025-01-01T00:00:00Z') -ge 0 }).Count -eq 0) 'modification times lie in the two years from 2023-01-01'
        Assert-True (@($rows | Select-Object -ExpandProperty Time -Unique).Count -gt 100) 'modification times differ from file to file, so sorting by date means something'

        # A picture: signature, three chunks, header fields, checksums by an independent implementation, an inflating zlib stream of the right size.
        $png = [System.IO.File]::ReadAllBytes((Join-Path $folder 'photo-00001.png'))
        Assert-Equal '89504E470D0A1A0A' (([System.BitConverter]::ToString($png, 0, 8)).Replace('-', '')) 'an image starts with the PNG signature'
        $chunks = @(Read-PngChunks $png)
        Assert-Equal 'IHDR,IDAT,IEND' (($chunks | ForEach-Object { $_.Type }) -join ',') 'an image has the three chunks of a minimal PNG'
        $header = $chunks[0].Body
        Assert-True ($header.Length -eq 13 -and $header[2] -eq 1 -and $header[3] -eq 64 -and $header[6] -eq 0 -and $header[7] -eq 240 -and $header[8] -eq 8 -and $header[9] -eq 2) 'the header says 320 x 240 pixels, 8 bits per channel, RGB'
        $crcWrong = @()
        foreach ($chunk in $chunks) {
            $covered = New-Object byte[] (4 + $chunk.Body.Length)
            [System.Text.Encoding]::ASCII.GetBytes($chunk.Type).CopyTo($covered, 0)
            [System.Array]::Copy($chunk.Body, 0, $covered, 4, $chunk.Body.Length)
            if ((Get-Crc32 $covered) -ne $chunk.Crc) { $crcWrong += $chunk.Type }
        }
        Assert-Equal 0 $crcWrong.Count 'the CRC-32 of every chunk agrees with an independent implementation'
        $zlib = New-Object System.IO.MemoryStream (, $chunks[1].Body)
        [void]$zlib.Seek(2, [System.IO.SeekOrigin]::Begin)
        $inflater = New-Object System.IO.Compression.DeflateStream($zlib, [System.IO.Compression.CompressionMode]::Decompress)
        $raw = New-Object System.IO.MemoryStream
        $inflater.CopyTo($raw)
        Assert-Equal (240 * (1 + 320 * 3)) $raw.Length 'the zlib stream inflates to 240 rows of a filter byte and 320 RGB pixels'
        $body = $chunks[1].Body
        $storedAdler = ([int64]$body[$body.Length - 4] * 16777216) + ([int64]$body[$body.Length - 3] * 65536) + ([int64]$body[$body.Length - 2] * 256) + [int64]$body[$body.Length - 1]
        Assert-Equal (Get-Adler32 $raw.ToArray()) $storedAdler 'the Adler-32 at the end of the zlib stream agrees with an independent implementation'

        # The same input everywhere: a second run, even into another place, writes the same bytes.
        $b = Join-Path $tempRoot 'fx-b'
        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-Layout', 'Smoke', '-OutputRoot', $b)
        Assert-Equal 0 $result.ExitCode 'a second run succeeds'
        Assert-Equal (Get-Sha256Hex ([System.IO.File]::ReadAllBytes($manifestPath))) (Get-Sha256Hex ([System.IO.File]::ReadAllBytes((Join-Path $b 'Smoke.manifest.tsv')))) 'the second run writes a byte-identical manifest'
        Assert-Equal ([System.IO.File]::ReadAllText($jsonPath)) ([System.IO.File]::ReadAllText((Join-Path $b 'Smoke.fixture.json'))) 'and an identical fixture file'
        $differs = @($rows | Where-Object { (Get-Sha256Hex ([System.IO.File]::ReadAllBytes((Join-Path (Join-Path $b 'Smoke') $_.Name)))) -cne $_.Hash })
        Assert-Equal 0 $differs.Count 'every file of the second run has the hash that the first run recorded'

        $c = Join-Path $tempRoot 'fx-c'
        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-Layout', 'Smoke', '-OutputRoot', $c, '-Seed', 'other-seed')
        $metaC = [System.IO.File]::ReadAllText((Join-Path $c 'Smoke.fixture.json'), $utf8) | ConvertFrom-Json
        Assert-True ($result.ExitCode -eq 0 -and $metaC.seed -ceq 'other-seed' -and $metaC.manifestSha256 -cne $goldenSmoke) 'another seed gives another fixture, and the fixture file records the seed'
        $namesC = @((Read-FixtureManifest (Join-Path $c 'Smoke.manifest.tsv')) | ForEach-Object { $_.Name })
        $namesA = @($rows | ForEach-Object { $_.Name })
        Assert-True (@(Compare-Object $namesA $namesC).Count -gt 0) 'and different names'
    }

    Test-Case 'synthetic fixtures: verify mode reports every kind of change and nothing else' {
        $script = Join-Path $RepoRoot 'scripts/perf/New-SyntheticFixture.ps1'
        $utf8 = New-Object System.Text.UTF8Encoding($false)
        $root = Join-Path $tempRoot 'fx-verify'
        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-Layout', 'Smoke', '-OutputRoot', $root)
        Assert-Equal 0 $result.ExitCode 'the fixture to be verified can be created'
        $folder = Join-Path $root 'Smoke'
        $manifestPath = Join-Path $root 'Smoke.manifest.tsv'
        $jsonPath = Join-Path $root 'Smoke.fixture.json'
        $verify = @('-Layout', 'Smoke', '-OutputRoot', $root, '-Verify')

        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments $verify
        Assert-True ($result.ExitCode -eq 0 -and $result.Output -match 'matches its manifest: 132 file\(s\)') 'an untouched fixture verifies'

        # Victims with plain ASCII names (the child process may print other characters differently) and some content.
        $rows = @(Read-FixtureManifest $manifestPath)
        $victims = @($rows | Where-Object { $_.Size -gt 0 -and $_.Name -cmatch '^[\x00-\x7F]+$' -and $_.Name -cnotlike '*.png' })
        $content = $victims[0].Name; $time = $victims[1].Name; $gone = $victims[2].Name; $grown = $victims[3].Name
        $path = Join-Path $folder $content
        $stamp = (Get-Item -LiteralPath $path).LastWriteTimeUtc
        $bytes = [System.IO.File]::ReadAllBytes($path)
        $bytes[0] = [byte](($bytes[0] + 1) % 256)
        [System.IO.File]::WriteAllBytes($path, $bytes)
        [System.IO.File]::SetLastWriteTimeUtc($path, $stamp)                       # same size, same time, one byte different
        [System.IO.File]::SetLastWriteTimeUtc((Join-Path $folder $time), (New-Object System.DateTime 2020, 1, 1, 0, 0, 0, ([System.DateTimeKind]::Utc)))
        Remove-Item -LiteralPath (Join-Path $folder $gone)
        $path = Join-Path $folder $grown
        $stamp = (Get-Item -LiteralPath $path).LastWriteTimeUtc
        $bytes = [System.IO.File]::ReadAllBytes($path)
        [System.IO.File]::WriteAllBytes($path, ($bytes + [byte]7))
        [System.IO.File]::SetLastWriteTimeUtc($path, $stamp)                       # one byte longer, same time
        [System.IO.File]::WriteAllText((Join-Path $folder 'stray.txt'), 'x')
        New-Item -ItemType Directory -Path (Join-Path $folder 'subfolder') | Out-Null

        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments $verify
        Assert-Equal 1 $result.ExitCode 'a changed fixture fails verification'
        $report = $result.RawOutput
        Assert-True ($report -match ('(?m)content differs: ' + [regex]::Escape($content))) 'a changed byte is found even when size and time are unchanged'
        Assert-True ($report -match ('(?m)modification time differs: ' + [regex]::Escape($time))) 'a changed modification time is found'
        Assert-True ($report -match ('(?m)missing file: ' + [regex]::Escape($gone))) 'a missing file is found'
        Assert-True ($report -match ('(?m)size differs: ' + [regex]::Escape($grown))) 'a changed size is found'
        Assert-True ($report -match '(?m)extra file: stray\.txt') 'an extra file is found'
        Assert-True ($report -match '(?m)unexpected folder: subfolder') 'an unexpected sub-folder is found'
        Assert-True ($report -match '6 problem\(s\) found') 'all six problems are counted, none hidden by the first'

        # -Force replaces a fixture that the script itself made, and nothing else is left over.
        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-Layout', 'Smoke', '-OutputRoot', $root, '-Force')
        Assert-Equal 0 $result.ExitCode '-Force regenerates a changed fixture of its own'
        Assert-True (-not (Test-Path -LiteralPath (Join-Path $folder 'stray.txt')) -and -not (Test-Path -LiteralPath (Join-Path $folder 'subfolder'))) 'the stray file and folder are gone'
        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments $verify
        Assert-Equal 0 $result.ExitCode 'the regenerated fixture verifies again'

        # The manifest and the fixture file are checked too.
        $manifestBytes = [System.IO.File]::ReadAllBytes($manifestPath)
        $edited = [byte[]]$manifestBytes.Clone()
        $edited[$edited.Length - 3] = [byte](($edited[$edited.Length - 3] + 1) % 256)   # inside the hash of the last line
        [System.IO.File]::WriteAllBytes($manifestPath, $edited)
        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments $verify
        Assert-True ($result.ExitCode -eq 1 -and $result.Output -match 'does not match the digest stored in the fixture file') 'an edited manifest is detected through its digest'
        [System.IO.File]::WriteAllBytes($manifestPath, $manifestBytes)
        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments $verify
        Assert-Equal 0 $result.ExitCode 'the restored manifest verifies again'

        $jsonText = [System.IO.File]::ReadAllText($jsonPath, $utf8)
        Remove-Item -LiteralPath $jsonPath
        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments $verify
        Assert-True ($result.ExitCode -eq 1 -and $result.Output -match 'missing:') 'a missing fixture file is a failure, not a pass'
        [System.IO.File]::WriteAllText($jsonPath, 'not json at all', $utf8)
        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments $verify
        Assert-True ($result.ExitCode -eq 1 -and $result.Output -match 'cannot be read') 'an unreadable fixture file is reported as a problem'
        [System.IO.File]::WriteAllText($jsonPath, $jsonText, $utf8)
    }

    Test-Case 'synthetic fixtures: refuse what they must not touch' {
        $script = Join-Path $RepoRoot 'scripts/perf/New-SyntheticFixture.ps1'
        $create = { param([string]$Root, [string[]]$More) Invoke-ScriptProcess -ScriptPath $script -Arguments (@('-Layout', 'Smoke', '-OutputRoot', $Root) + $More) }

        # A folder that is not empty and not ours: never modified, with or without -Force.
        $d = Join-Path $tempRoot 'fx-d'
        New-Item -ItemType Directory -Force -Path (Join-Path $d 'Smoke') | Out-Null
        [System.IO.File]::WriteAllText((Join-Path $d 'Smoke/keep.txt'), 'precious')
        $result = & $create $d @()
        Assert-True ($result.ExitCode -ne 0 -and $result.Output -match 'is not empty') 'an existing folder with content is refused'
        $result = & $create $d @('-Force')
        Assert-True ($result.ExitCode -ne 0 -and $result.Output -match 'does not say that') '-Force does not delete a folder that the script did not make'
        Assert-True (([System.IO.File]::ReadAllText((Join-Path $d 'Smoke/keep.txt')) -ceq 'precious') -and (@(Get-ChildItem -LiteralPath (Join-Path $d 'Smoke') -Force).Count -eq 1)) 'the content of that folder is untouched'
        Assert-True (-not (Test-Path -LiteralPath (Join-Path $d 'Smoke.manifest.tsv')) -and -not (Test-Path -LiteralPath (Join-Path $d 'Smoke.fixture.json'))) 'and no manifest or fixture file was written'

        # A fixture file that names another generator, or cannot be read, does not make the folder ours either.
        foreach ($foreign in @('{ "generator": "somebody-else" }', 'not json at all')) {
            [System.IO.File]::WriteAllText((Join-Path $d 'Smoke.fixture.json'), $foreign)
            $result = & $create $d @('-Force')
            Assert-True ($result.ExitCode -ne 0 -and $result.Output -match 'does not say that') ("-Force refuses when the fixture file says: $foreign")
        }
        Assert-True (([System.IO.File]::ReadAllText((Join-Path $d 'Smoke/keep.txt')) -ceq 'precious') -and (@(Get-ChildItem -LiteralPath (Join-Path $d 'Smoke') -Force).Count -eq 1)) 'the folder is still untouched after those refusals'

        # A manifest that somebody else wrote.
        $e = Join-Path $tempRoot 'fx-e'
        New-Item -ItemType Directory -Force -Path $e | Out-Null
        [System.IO.File]::WriteAllText((Join-Path $e 'Smoke.manifest.tsv'), 'somebody else')
        $result = & $create $e @()
        Assert-True ($result.ExitCode -ne 0 -and $result.Output -match 'was not made by this script') 'a manifest of unknown origin is not overwritten'
        Assert-True (([System.IO.File]::ReadAllText((Join-Path $e 'Smoke.manifest.tsv')) -ceq 'somebody else') -and -not (Test-Path -LiteralPath (Join-Path $e 'Smoke'))) 'it is intact and no folder was created'

        # An existing empty folder is fine.
        $f = Join-Path $tempRoot 'fx-f'
        New-Item -ItemType Directory -Force -Path (Join-Path $f 'Smoke') | Out-Null
        $result = & $create $f @()
        Assert-True ($result.ExitCode -eq 0 -and @(Get-ChildItem -LiteralPath (Join-Path $f 'Smoke') -Force).Count -eq 132) 'an empty folder is filled'

        # Not a file system root, and arguments that are validated.
        $result = & $create ([System.IO.Path]::GetPathRoot($tempRoot)) @()
        Assert-True ($result.ExitCode -ne 0 -and $result.Output -match 'root of a file system') 'the root of a file system is refused as an output root'
        $result = & $create (Join-Path $tempRoot 'fx-g') @('-Seed', 'bad seed!')
        Assert-True ($result.ExitCode -ne 0 -and $result.Output -match 'Seed') 'a seed with spaces or punctuation is refused'
        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-Layout', 'Huge', '-OutputRoot', (Join-Path $tempRoot 'fx-g'))
        Assert-True ($result.ExitCode -ne 0 -and -not (Test-Path -LiteralPath (Join-Path $tempRoot 'fx-g'))) 'an unknown layout is refused and nothing is created'

        # A link where the folder should be is not followed and not deleted through.
        if ($env:OS -eq 'Windows_NT') { Write-Host '    (running on Windows: the link case needs privileges and is skipped)'; return }
        $h = Join-Path $tempRoot 'fx-h'
        $result = & $create $h @()
        Assert-Equal 0 $result.ExitCode 'a fixture for the link case can be created'
        $elsewhere = Join-Path $tempRoot 'fx-elsewhere'
        New-Item -ItemType Directory -Force -Path $elsewhere | Out-Null
        [System.IO.File]::WriteAllText((Join-Path $elsewhere 'canary.txt'), 'alive')
        Remove-Item -LiteralPath (Join-Path $h 'Smoke') -Recurse -Force
        New-Item -ItemType SymbolicLink -Path (Join-Path $h 'Smoke') -Target $elsewhere | Out-Null
        $result = & $create $h @('-Force')
        Assert-True ($result.ExitCode -ne 0 -and $result.Output -match 'is a link') '-Force refuses to work through a link'
        Assert-True (([System.IO.File]::ReadAllText((Join-Path $elsewhere 'canary.txt')) -ceq 'alive')) 'what the link points to is untouched'
    }

    Test-Case 'vendored terminal assets: the folder matches its record, and every kind of difference is reported' {
        $script = Join-Path $CiDirectory 'Test-VendoredTerminalAssets.ps1'
        $realFolder = Join-PathParts -Base $RepoRoot -Part @('src', 'Files.App', 'Assets', 'Terminal', 'vendor')
        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @()
        Assert-True ($result.ExitCode -eq 0 -and $result.Output -match '9 file\(s\) of 4 package\(s\) match the record \(offline against the record only\)') 'the vendored folder of this repository matches its record'

        $copyCounter = 0
        $newCopy = {
            $script:copyCounter = $copyCounter + 1
            $folder = Join-Path $tempRoot ('vendor-copy-' + $script:copyCounter)
            New-Item -ItemType Directory -Force -Path $folder | Out-Null
            Get-ChildItem -LiteralPath $realFolder -File | ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $folder }
            $folder
        }
        $readRecord = { param($folder) [System.IO.File]::ReadAllText((Join-Path $folder 'vendored-files.json')) | ConvertFrom-Json }
        $writeRecord = { param($folder, $record) [System.IO.File]::WriteAllText((Join-Path $folder 'vendored-files.json'), ($record | ConvertTo-Json -Depth 10), (New-Object System.Text.UTF8Encoding($false))) }

        $folder = & $newCopy
        $bytes = [System.IO.File]::ReadAllBytes((Join-Path $folder 'xterm.js'))
        $bytes[100] = $bytes[100] -bxor 1
        [System.IO.File]::WriteAllBytes((Join-Path $folder 'xterm.js'), $bytes)
        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-Folder', $folder)
        Assert-True ($result.ExitCode -ne 0 -and $result.Output -match "'xterm.js' has SHA-256" -and $result.Output -notmatch 'bytes, the record says') 'one flipped bit is a hash problem and only that'

        $folder = & $newCopy
        [System.IO.File]::AppendAllText((Join-Path $folder 'xterm.css'), '/* x */')
        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-Folder', $folder)
        Assert-True ($result.ExitCode -ne 0 -and $result.Output -match "'xterm.css' has \d+ bytes, the record says 7112" -and $result.Output -match "'xterm.css' has SHA-256") 'a longer file is a size problem and a hash problem'

        $folder = & $newCopy
        Remove-Item -LiteralPath (Join-Path $folder 'addon-fit.js')
        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-Folder', $folder)
        Assert-True ($result.ExitCode -ne 0 -and $result.Output -match "records 'addon-fit.js', which does not exist") 'a missing file is reported'

        $folder = & $newCopy
        [System.IO.File]::WriteAllText((Join-Path $folder 'unreviewed.js'), 'alert(1)')
        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-Folder', $folder)
        Assert-True ($result.ExitCode -ne 0 -and $result.Output -match "'unreviewed.js' is in the folder and not in the record") 'a file that nobody recorded is reported'

        $folder = & $newCopy
        New-Item -ItemType Directory -Path (Join-Path $folder 'nested') | Out-Null
        [System.IO.File]::WriteAllText((Join-Path $folder 'nested/hidden.js'), 'alert(1)')
        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-Folder', $folder)
        Assert-True ($result.ExitCode -ne 0 -and $result.Output -match "'nested/hidden.js' is in the folder and not in the record") 'a file in a sub-folder is found too'

        $folder = & $newCopy
        $record = & $readRecord $folder
        $license = $record.packages[0].files | Where-Object { $_.file -eq 'LICENSE-xterm.txt' }
        [System.IO.File]::WriteAllText((Join-Path $folder 'LICENSE-xterm.txt'), 'All rights reserved.')
        $license.sha256 = Get-FileSha256Hex -Path (Join-Path $folder 'LICENSE-xterm.txt')
        $license.bytes = (Get-Item -LiteralPath (Join-Path $folder 'LICENSE-xterm.txt')).Length
        & $writeRecord $folder $record
        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-Folder', $folder)
        Assert-True ($result.ExitCode -ne 0 -and $result.Output -match "'LICENSE-xterm.txt' does not look like the text of a license") 'a license file that grants nothing is reported even when it matches the record'

        $folder = & $newCopy
        $record = & $readRecord $folder
        $record.packages[1].files = @($record.packages[1].files | Where-Object { $_.file -notlike 'LICENSE*' })
        & $writeRecord $folder $record
        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-Folder', $folder)
        Assert-True ($result.ExitCode -ne 0 -and $result.Output -match 'has no license file in the record') 'a package without a license is reported'

        $folder = & $newCopy
        $record = & $readRecord $folder
        $record.packages[0].integrity = 'sha1-abcdef'
        & $writeRecord $folder $record
        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-Folder', $folder)
        Assert-True ($result.ExitCode -ne 0 -and $result.Output -match 'records an integrity string that is not sha512') 'a weak or missing integrity string is reported'

        $folder = & $newCopy
        $record = & $readRecord $folder
        $record.packages[0].files[0].file = '../xterm.js'
        & $writeRecord $folder $record
        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-Folder', $folder)
        Assert-True ($result.ExitCode -ne 0 -and $result.Output -match 'records a file name that is a path') 'a recorded file name that climbs out of the folder is refused, not followed'

        $folder = & $newCopy
        Remove-Item -LiteralPath (Join-Path $folder 'vendored-files.json')
        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-Folder', $folder)
        Assert-True ($result.ExitCode -ne 0 -and $result.Output -match 'does not exist, so nothing can be checked') 'no record is a failure, not a pass'

        $folder = & $newCopy
        $record = & $readRecord $folder
        $record.packages = @()
        & $writeRecord $folder $record
        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-Folder', $folder)
        Assert-True ($result.ExitCode -ne 0 -and $result.Output -match 'The record lists no package') 'a record without packages is a failure, not a pass'
    }

    Test-Case 'terminal page tests gate: passes only when enough tests ran and none failed, was skipped or is marked todo' {
        $node = Get-Command -Name 'node' -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($null -eq $node) { Write-Host '    (node is not installed; skipped)'; return }

        $script = Join-Path $CiDirectory 'Invoke-TerminalPageTests.ps1'
        $newFolder = {
            param([string]$Name, [string]$Source)
            $folder = Join-Path $tempRoot ('page-' + $Name)
            New-Item -ItemType Directory -Force -Path $folder | Out-Null
            if ($Source) { [System.IO.File]::WriteAllText((Join-Path $folder 'sample.test.cjs'), $Source) }
            $folder
        }
        $header = "const test = require('node:test');`nconst assert = require('node:assert/strict');`n"

        $folder = & $newFolder 'good' ($header + "test('a', () => { assert.equal(1, 1); });`ntest('b', () => { assert.equal(2, 2); });`ntest('c', () => { assert.equal(3, 3); });`n")
        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-TestFolder', $folder, '-MinimumTests', '3')
        Assert-True ($result.ExitCode -eq 0 -and $result.Output -match '3 test\(s\) in 1 file\(s\): 3 passed, 0 failed, 0 skipped, 0 todo') 'three passing tests with a minimum of three pass'

        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-TestFolder', $folder, '-MinimumTests', '4')
        Assert-True ($result.ExitCode -ne 0 -and $result.Output -match 'Only 3 test\(s\) ran; at least 4 are expected') 'fewer tests than the minimum fail'

        $folder = & $newFolder 'failing' ($header + "test('a', () => { assert.equal(1, 1); });`ntest('b', () => { assert.equal(1, 2); });`n")
        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-TestFolder', $folder, '-MinimumTests', '1')
        Assert-True ($result.ExitCode -ne 0 -and $result.Output -match '1 test\(s\) failed') 'a failing test fails the gate'

        $folder = & $newFolder 'skipped' ($header + "test('a', () => { assert.equal(1, 1); });`ntest('b', { skip: true }, () => { });`n")
        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-TestFolder', $folder, '-MinimumTests', '1')
        Assert-True ($result.ExitCode -ne 0 -and $result.Output -match 'were skipped') 'a skipped test fails the gate'

        $folder = & $newFolder 'todo' ($header + "test('a', () => { assert.equal(1, 1); });`ntest('b', { todo: true }, () => { });`n")
        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-TestFolder', $folder, '-MinimumTests', '1')
        Assert-True ($result.ExitCode -ne 0 -and $result.Output -match 'marked todo') 'a todo test fails the gate'

        $folder = & $newFolder 'broken' ("this is not javascript`n")
        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-TestFolder', $folder, '-MinimumTests', '1')
        Assert-True ($result.ExitCode -ne 0) 'a file that does not load fails the gate'

        $folder = & $newFolder 'empty' $null
        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @('-TestFolder', $folder)
        Assert-True ($result.ExitCode -ne 0 -and $result.Output -match 'There is no \*.test.cjs file') 'a folder without test files fails the gate'

        $result = Invoke-ScriptProcess -ScriptPath $script -Arguments @()
        Assert-True ($result.ExitCode -eq 0 -and $result.Output -match 'passed, 0 failed, 0 skipped, 0 todo') 'the real page tests of this repository pass'
    }

    Test-Case 'Windows-only scripts refuse to run elsewhere (and say why)' {
        if ($env:OS -eq 'Windows_NT') { Write-Host '    (running on Windows; skipped)'; return }
        $result = Invoke-ScriptProcess -ScriptPath (Join-Path $CiDirectory 'New-EphemeralSigningCert.ps1') -Arguments @('-PfxPath', (Join-Path $tempRoot 'x.pfx'), '-CerPath', (Join-Path $tempRoot 'x.cer'))
        Assert-True ($result.ExitCode -ne 0 -and $result.Output -match 'needs Windows') 'cert script fails fast off Windows'
        Assert-True (-not (Test-Path -LiteralPath (Join-Path $tempRoot 'x.pfx'))) 'no private key file is created'
        $result = Invoke-ScriptProcess -ScriptPath (Join-Path $RepoRoot 'scripts/windows/Install-FilenQTest.ps1') -Arguments @('-PackageDirectory', $tempRoot)
        Assert-True ($result.ExitCode -ne 0 -and $result.Output -match 'Windows only') 'installer fails fast off Windows'
        $result = Invoke-ScriptProcess -ScriptPath (Join-Path $CiDirectory 'Test-InstallerRoundTrip.ps1') -Arguments @('-PackageDirectory', $tempRoot)
        Assert-True ($result.ExitCode -ne 0 -and $result.Output -match 'Windows only') 'installer round trip fails fast off Windows'
        $result = Invoke-ScriptProcess -ScriptPath (Join-Path $CiDirectory 'Remove-EphemeralSigningCert.ps1') -Arguments @('-Thumbprint', ('A' * 40))
        Assert-Equal 0 $result.ExitCode 'cleanup script never fails the job'
        $result = Invoke-ScriptProcess -ScriptPath (Join-Path $RepoRoot 'scripts/windows/Build-Local.ps1') -Arguments @('-CheckOnly', '-OutputDirectory', (Join-Path $tempRoot 'local-build'))
        Assert-True ($result.ExitCode -eq 2 -and $result.Output -match 'Windows only') 'local build script fails fast off Windows'
        Assert-True (-not (Test-Path -LiteralPath (Join-Path $tempRoot 'local-build'))) 'and writes nothing there'
    }

    Test-Case 'The local build script reads MSBuild output into short, distinct lines without personal paths' {
        . (Join-Path $RepoRoot 'scripts/windows/Build-Local.ps1')
        $root = 'C:\FilenQ'
        $project = '[C:\FilenQ\src\Files.App\Files.App.csproj]'
        $inline = "C:\FilenQ\src\Files.App\Views\Foo.xaml.cs(12,34): error CS0103: The name 'x' does not exist in the current context $project"
        $parsed = ConvertTo-BuildMessage -Line $inline -Kind 'error' -RepositoryRoot $root
        Assert-Equal 'src\Files.App\Views\Foo.xaml.cs(12,34)' $parsed.Where 'the path is relative to the repository root and keeps line and column'
        Assert-Equal 'CS0103' $parsed.Code 'the code of the error is read'
        Assert-Equal "The name 'x' does not exist in the current context" $parsed.Text 'the project at the end of the line is cut off'

        $parallel = ConvertTo-BuildMessage -Line "  1>C:\FilenQ\src\X.cs(1,1): error CS1002: ; expected $project" -Kind 'error' -RepositoryRoot $root
        Assert-Equal 'src\X.cs(1,1)' $parallel.Where 'the number of the node in front of a path is dropped'
        $noFile = ConvertTo-BuildMessage -Line 'MSBUILD : error MSB1009: Project file does not exist.' -Kind 'error' -RepositoryRoot $root
        Assert-Equal 'MSBUILD' $noFile.Where 'an error without a file keeps the tool as its place'
        $xaml = ConvertTo-BuildMessage -Line "XamlCompiler.exe : error WMC1110: Invalid binding path 'X' : Property 'X' can't be found on type 'Y'" -Kind 'error' -RepositoryRoot $root
        Assert-Equal "Invalid binding path 'X' : Property 'X' can't be found on type 'Y'" $xaml.Text 'a text that holds a colon stays whole'
        $restore = ConvertTo-BuildMessage -Line 'C:\FilenQ\Files.slnx : error NU1301: Unable to load the service index for source https://api.nuget.org/v3/index.json' -Kind 'error' -RepositoryRoot $root
        Assert-Equal 'NU1301' $restore.Code 'a restore error is read'

        $warning = 'C:\FilenQ\src\A.cs(5,6): warning CS8618: Non-nullable property ''P'' must contain a non-null value'
        Assert-True ($null -eq (ConvertTo-BuildMessage -Line $warning -Kind 'error' -RepositoryRoot $root)) 'a warning is no error'
        Assert-Equal 'CS8618' (ConvertTo-BuildMessage -Line $warning -Kind 'warning' -RepositoryRoot $root).Code 'and is a warning'
        foreach ($other in @('Build FAILED.', '    3 Error(s)', '', '   ', 'Time Elapsed 00:01:02.03')) {
            Assert-True ($null -eq (ConvertTo-BuildMessage -Line $other -Kind 'error' -RepositoryRoot $root)) ("a line that is no message is skipped: '{0}'" -f $other)
        }

        $lines = @($inline, 'C:\FilenQ\src\Z.cs(1,1): error CS1002: ; expected', 'Build FAILED.', $inline, 'MSBUILD : error MSB1009: Project file does not exist.')
        $distinct = @(Get-DistinctBuildMessages -Lines $lines -Kind 'error' -RepositoryRoot $root)
        Assert-Equal 3 $distinct.Count 'an error that MSBuild prints inline and again in its summary is listed once'
        Assert-Equal 'CS0103' $distinct[0].Code 'in the order of first appearance'
        $none = @(Get-DistinctBuildMessages -Lines @() -Kind 'error' -RepositoryRoot $root)
        Assert-Equal 0 $none.Count 'no lines, no errors'
        Assert-Equal 'CS0103 x2, CS1002 x1' (Format-CodeCounts @($parsed, $parsed, $parallel)) 'the codes are counted, the most frequent first'
        Assert-Equal 'none' (Format-CodeCounts @()) 'no messages are counted as none'

        $savedProfile = $env:USERPROFILE
        try {
            $env:USERPROFILE = 'C:\Users\someone'
            Assert-Equal '%USERPROFILE%\.nuget\x and src\a.cs' (Remove-PersonalPaths -Text 'C:\Users\someone\.nuget\x and C:\FilenQ\src\a.cs' -RepositoryRoot 'C:\FilenQ') 'the profile folder and the repository root are removed from a text'
        }
        finally { $env:USERPROFILE = $savedProfile }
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
# Explicit: the tests start child processes that exit non-zero on purpose, and the wrapper that GitHub puts around a pwsh step ends with
# "exit $LASTEXITCODE", so the last child's code would fail a run in which every assertion passed (seen on the runner, 2026-11-30).
exit 0
