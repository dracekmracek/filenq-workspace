# Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

<#
.SYNOPSIS
Reports the license metadata that every package in a restored project's closure declares about itself.

.DESCRIPTION
Reads the resolved package closure from -AssetsFile (obj/project.assets.json, written by `dotnet restore`) and, for each
package in it, the .nuspec that NuGet extracted into the package folder. It reports what the package DECLARES:

  Expression  an SPDX expression in <license type="expression">. Machine readable; it still needs a policy decision.
  File        <license type="file">: the license text ships inside the package. Its first line is shown to speed up review.
  UrlOnly     only the deprecated <licenseUrl> exists. Needs manual review.
  None        the nuspec declares no license. Needs manual review.
  Unknown     the package folder or its nuspec could not be found.

What this is not: it does not read license texts to decide anything, it cannot see code that a package vendors without
declaring it, and a declaration can be wrong. The output is the input of a review, not legal clearance. Native code and
runtime packs that a project pulls in are packages too and show up here like any other.

The nuspec is untrusted input: its license-file path is only followed when it stays inside the package folder, and XML is
parsed without any external resolver.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$AssetsFile,
    [string]$PackagesDirectory = '',
    [ValidateSet('Markdown', 'Json')][string]$Format = 'Markdown',
    [string]$OutputPath = ''
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

function Get-FirstLine {
    # First non-empty line of a text file, bounded in both bytes read and characters returned.
    param([string]$Path)
    $stream = [System.IO.File]::OpenRead($Path)
    try {
        $buffer = New-Object byte[] 4096
        $read = $stream.Read($buffer, 0, $buffer.Length)
        $text = [System.Text.Encoding]::UTF8.GetString($buffer, 0, $read)
    }
    finally { $stream.Dispose() }
    foreach ($line in ($text -split "`r?`n")) {
        $trimmed = $line.Trim()
        if ($trimmed.Length -gt 0) {
            if ($trimmed.Length -gt 80) { return $trimmed.Substring(0, 80) + '...' }
            return $trimmed
        }
    }
    return ''
}

function Read-NuspecLicense {
    param([string]$PackageFolder)

    if (-not (Test-Path -LiteralPath $PackageFolder -PathType Container)) {
        return [pscustomobject]@{ Kind = 'Unknown'; License = '(package folder not found)'; Detail = '' }
    }
    $nuspec = Get-ChildItem -LiteralPath $PackageFolder -Filter '*.nuspec' -File | Select-Object -First 1
    if ($null -eq $nuspec) {
        return [pscustomobject]@{ Kind = 'Unknown'; License = '(nuspec not found)'; Detail = '' }
    }

    $xml = New-Object System.Xml.XmlDocument
    $xml.XmlResolver = $null
    $xml.Load($nuspec.FullName)

    # The nuspec namespace differs between schema versions, so match on local names.
    $licenseNode = $xml.SelectSingleNode("/*[local-name()='package']/*[local-name()='metadata']/*[local-name()='license']")
    $urlNode = $xml.SelectSingleNode("/*[local-name()='package']/*[local-name()='metadata']/*[local-name()='licenseUrl']")

    if ($null -ne $licenseNode) {
        $text = $licenseNode.InnerText.Trim()
        $type = $licenseNode.GetAttribute('type')
        if ($type -eq 'file') {
            $detail = ''
            $separator = [string][System.IO.Path]::DirectorySeparatorChar
            # Nuspecs are written on Windows and routinely use backslashes (LibGit2Sharp.NativeBinaries does). Normalize BEFORE
            # the containment check: on Unix a backslash is an ordinary file-name character to .NET, so checking first and
            # normalizing later would let "..\..\x" pass the check and then be read as "../../x".
            $relative = $text.Replace('\', $separator).Replace('/', $separator)
            $folderFull = [System.IO.Path]::GetFullPath($PackageFolder).TrimEnd([char]'/', [char]'\') + $separator
            $candidate = [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($folderFull, $relative))
            if (-not $candidate.StartsWith($folderFull, [System.StringComparison]::Ordinal)) {
                $detail = '(license path points outside the package; not read)'
            }
            # The same .NET API that Get-FirstLine uses; Test-Path applies its own path normalization and can disagree.
            elseif ([System.IO.File]::Exists($candidate)) { $detail = Get-FirstLine -Path $candidate }
            else { $detail = '(declared license file is missing from the package)' }
            return [pscustomobject]@{ Kind = 'File'; License = $text; Detail = $detail }
        }
        # NuGet's default type is "expression"; an unrecognized type is reported as it is, not guessed.
        if ($type -eq 'expression' -or [string]::IsNullOrEmpty($type)) {
            return [pscustomobject]@{ Kind = 'Expression'; License = $text; Detail = '' }
        }
        return [pscustomobject]@{ Kind = 'Unknown'; License = ('(license type "{0}")' -f $type); Detail = $text }
    }

    if ($null -ne $urlNode -and $urlNode.InnerText.Trim().Length -gt 0) {
        return [pscustomobject]@{ Kind = 'UrlOnly'; License = '(url only)'; Detail = $urlNode.InnerText.Trim() }
    }
    return [pscustomobject]@{ Kind = 'None'; License = '(none declared)'; Detail = '' }
}

if (-not (Test-Path -LiteralPath $AssetsFile -PathType Leaf)) { throw "Assets file not found: $AssetsFile" }
$assets = Get-Content -LiteralPath $AssetsFile -Raw | ConvertFrom-Json -AsHashtable
if (-not $assets.ContainsKey('libraries')) { throw "Not a NuGet assets file (no 'libraries'): $AssetsFile" }

if ([string]::IsNullOrEmpty($PackagesDirectory)) {
    $folders = @()
    if ($assets.ContainsKey('packageFolders')) { $folders = @($assets['packageFolders'].Keys) }
    if ($folders.Count -eq 0) { throw 'The assets file lists no package folder; pass -PackagesDirectory.' }
    $PackagesDirectory = $folders[0]
}

# Which project and which targets this closure was resolved for: a win-x64 restore can differ from an arm64 one.
$projectName = ''
if ($assets.ContainsKey('project') -and $assets['project'].ContainsKey('restore') -and $assets['project']['restore'].ContainsKey('projectName')) {
    $projectName = [string]$assets['project']['restore']['projectName']
}
$targets = @()
if ($assets.ContainsKey('targets')) { $targets = @($assets['targets'].Keys | Sort-Object) }

$direct = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
if ($assets.ContainsKey('projectFileDependencyGroups')) {
    foreach ($group in $assets['projectFileDependencyGroups'].Values) {
        foreach ($entry in $group) { [void]$direct.Add(([string]$entry -split '\s+')[0]) }
    }
}

$packages = New-Object System.Collections.Generic.List[object]
foreach ($key in ($assets['libraries'].Keys | Sort-Object)) {
    $library = $assets['libraries'][$key]
    if ($library['type'] -ne 'package') { continue }
    $slash = $key.LastIndexOf('/')
    $id = $key.Substring(0, $slash)
    $version = $key.Substring($slash + 1)
    $license = Read-NuspecLicense -PackageFolder (Join-Path $PackagesDirectory ([string]$library['path']))
    $packages.Add([pscustomobject]@{
            Id      = $id
            Version = $version
            Direct  = $direct.Contains($id)
            Kind    = $license.Kind
            License = $license.License
            Detail  = $license.Detail
        })
}

$kinds = 'Expression', 'File', 'UrlOnly', 'None', 'Unknown'
$counts = [ordered]@{}
foreach ($kind in $kinds) { $counts[$kind] = @($packages | Where-Object { $_.Kind -eq $kind }).Count }

if ($Format -eq 'Json') {
    $output = [pscustomobject]@{
        AssetsFile        = (Split-Path -Leaf $AssetsFile)
        Project           = $projectName
        Targets           = $targets
        PackagesDirectory = $PackagesDirectory
        PackageCount      = $packages.Count
        Counts            = $counts
        Packages          = $packages
    } | ConvertTo-Json -Depth 5
}
else {
    function ConvertTo-Cell {
        param([string]$Text)
        return ($Text -replace '\|', '\|' -replace "[`r`n]+", ' ')
    }
    $lines = New-Object System.Collections.Generic.List[string]
    $directCount = @($packages | Where-Object { $_.Direct }).Count
    if ($projectName.Length -gt 0) { $lines.Add(('# Package licenses declared in the resolved closure of `{0}`' -f $projectName)) }
    else { $lines.Add(('# Package licenses declared in `{0}`' -f (Split-Path -Leaf $AssetsFile))) }
    $lines.Add('')
    if ($targets.Count -gt 0) {
        $lines.Add(('Resolved for: {0}.' -f (($targets | ForEach-Object { '`' + $_ + '`' }) -join ', ')))
        $lines.Add('')
    }
    $lines.Add(('{0} packages ({1} direct). Declared as: SPDX expression {2}, license file {3}, URL only {4}, nothing {5}, unknown {6}.' -f
            $packages.Count, $directCount, $counts['Expression'], $counts['File'], $counts['UrlOnly'], $counts['None'], $counts['Unknown']))
    $lines.Add('')
    $lines.Add('This lists what each package declares. It is the input of a license review, not legal clearance.')
    $lines.Add('')

    $review = @($packages | Where-Object { $_.Kind -ne 'Expression' })
    $lines.Add('## Needs manual review (no SPDX expression declared)')
    $lines.Add('')
    if ($review.Count -eq 0) { $lines.Add('None.') }
    else {
        $lines.Add('| Package | Version | Direct | Declared | Detail |')
        $lines.Add('| :--- | :--- | :-: | :--- | :--- |')
        foreach ($p in $review) {
            $lines.Add(('| {0} | {1} | {2} | {3} | {4} |' -f (ConvertTo-Cell $p.Id), $p.Version, $(if ($p.Direct) { 'yes' } else { '' }), (ConvertTo-Cell $p.License), (ConvertTo-Cell $p.Detail)))
        }
    }
    $lines.Add('')

    $lines.Add('## By SPDX expression')
    $lines.Add('')
    $lines.Add('| License expression | Packages |')
    $lines.Add('| :--- | ---: |')
    foreach ($group in ($packages | Where-Object { $_.Kind -eq 'Expression' } | Group-Object -Property License | Sort-Object -Property @{ Expression = 'Count'; Descending = $true }, Name)) {
        $lines.Add(('| {0} | {1} |' -f (ConvertTo-Cell $group.Name), $group.Count))
    }
    $lines.Add('')

    $lines.Add('## All packages')
    $lines.Add('')
    $lines.Add('| Package | Version | Direct | Declared |')
    $lines.Add('| :--- | :--- | :-: | :--- |')
    foreach ($p in ($packages | Sort-Object -Property Id, Version)) {
        $lines.Add(('| {0} | {1} | {2} | {3} |' -f (ConvertTo-Cell $p.Id), $p.Version, $(if ($p.Direct) { 'yes' } else { '' }), (ConvertTo-Cell $p.License)))
    }
    $output = ($lines -join "`n") + "`n"
}

if ([string]::IsNullOrEmpty($OutputPath)) { $output }
else {
    [System.IO.File]::WriteAllText($OutputPath, $output, (New-Object System.Text.UTF8Encoding($false)))
    Write-Host ('Wrote {0} ({1} packages).' -f $OutputPath, $packages.Count)
}
