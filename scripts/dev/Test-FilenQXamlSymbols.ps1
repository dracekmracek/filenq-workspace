# Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

<#
.SYNOPSIS
Reads the XAML of src/Files.App against the types of WinUI and of the application (FilenQ.XamlCheck, Roslyn), on a machine
that is not Windows.

.DESCRIPTION
The XAML compiler runs only on Windows, and the first thing it refuses is a misspelled element, property, event, attached
property or enumeration value. scripts/dev/Test-FilenQXaml.ps1 does not see those (it reads handlers, bindings and resource
keys as text). FilenQ.XamlCheck (filenq/src/FilenQ.XamlCheck) reads each .xaml file as XML and checks what it names against
the symbols of a Roslyn compilation of the application: the assemblies that stage 3 of scripts/dev/Invoke-SemanticCheck.ps1
references (the projection of WinUI, the Windows SDK, the packages, the FilenQ projects) and the C# files that stage 3
compiles. It reports, as compiler-style lines with a code XS000..XS011:

  * an element, or a type named by an attribute (TargetType, x:DataType, SourcePageType), that is not a type of its namespace;
  * a property, event, attached property or property element that the type does not have, or a property without a setter;
  * a value that does not fit the type of its property (booleans, numbers, enumerations and flags, thicknesses, corner radii,
    grid lengths, colors, brushes, font weights; a style, a template or an element written as text);
  * a markup extension that the XAML compiler does not know, or one that is not closed;
  * an event handler that is not a method of the page, or whose parameters or result do not fit the event;
  * a Setter whose property the style's target type has no dependency property for, and a value that does not fit it;
  * a namespace that WinUI does not read (clr-namespace:), an x:Class that is not declared, a name or a key used twice.

It does not build a page, resolve a resource, follow a binding or lay anything out, it accepts a type that has a converter it
does not know, and it never replaces the XAML compiler: a run without findings is NOT a build. It never writes a file in the
repository.

It needs the generated project of stage 3 of the semantic check (artifacts/semcheck/App/App.csproj), restored and built by
scripts/dev/Invoke-SemanticCheck.ps1, because it asks that project for its list of assemblies and sources.

.PARAMETER RepositoryRoot
The repository root (default: two levels above this script).

.PARAMETER AppProject
The generated project of stage 3 (default artifacts/semcheck/App/App.csproj below the repository root).

.PARAMETER Path
XAML files and folders, relative to the repository root (default: all of src/Files.App).

.EXAMPLE
pwsh -NoProfile -File scripts/dev/Invoke-SemanticCheck.ps1        # builds the project that this script needs
pwsh -NoProfile -File scripts/dev/Test-FilenQXamlSymbols.ps1
pwsh -NoProfile -File scripts/dev/Test-FilenQXamlSymbols.ps1 -Path src/Files.App/Workspace
#>
[CmdletBinding()]
param(
    [string]$RepositoryRoot = (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)),
    [string]$AppProject = '',
    [string[]]$Path = @('src/Files.App')
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$RepositoryRoot = (Resolve-Path -LiteralPath $RepositoryRoot).Path
if ([string]::IsNullOrEmpty($AppProject)) {
    $AppProject = Join-Path (Join-Path (Join-Path (Join-Path $RepositoryRoot 'artifacts') 'semcheck') 'App') 'App.csproj'
}
if (-not (Test-Path -LiteralPath $AppProject)) {
    Write-Host "The generated project $AppProject does not exist. Run scripts/dev/Invoke-SemanticCheck.ps1 first." -ForegroundColor Red
    exit 2
}

$workDirectory = Join-Path (Split-Path -Parent (Split-Path -Parent $AppProject)) 'xamlcheck'
New-Item -ItemType Directory -Force -Path $workDirectory | Out-Null

# 1. The assemblies and the C# files that stage 3 is compiled from. The projects it references are not built again: the
#    semantic check built them, and only the paths of their outputs are needed.
$properties = @('-p:Configuration=Release', '-p:Platform=x64', '-p:EnableWindowsTargeting=true', '-p:BuildProjectReferences=false')
$answer = & dotnet msbuild $AppProject -nologo -v:q @properties -t:ResolveAssemblyReferences -getItem:ReferencePath -getItem:Compile 2>&1
if ($LASTEXITCODE -ne 0) {
    Write-Host 'MSBuild could not list the assemblies and sources of the generated project (was the semantic check run, and did it restore?):' -ForegroundColor Red
    $answer | Select-Object -First 20 | ForEach-Object { Write-Host "  $_" }
    exit 2
}
$items = (($answer | ForEach-Object { "$_" }) -join "`n") | ConvertFrom-Json
$projectDirectory = Split-Path -Parent $AppProject
function Get-FullPath {
    param($Item)
    $identity = [string]$Item.Identity
    if ([System.IO.Path]::IsPathRooted($identity)) { return $identity }
    return [System.IO.Path]::GetFullPath($identity, $projectDirectory)
}
$references = @($items.Items.ReferencePath | ForEach-Object { Get-FullPath $_ })
$sources = @($items.Items.Compile | ForEach-Object { Get-FullPath $_ } | Where-Object { Test-Path -LiteralPath $_ })
if ($references.Count -eq 0 -or $sources.Count -eq 0) {
    Write-Host "The generated project listed $($references.Count) assemblies and $($sources.Count) sources; that is not a project that was restored and built." -ForegroundColor Red
    exit 2
}
$referencesFile = Join-Path $workDirectory 'references.txt'
$sourcesFile = Join-Path $workDirectory 'sources.txt'
Set-Content -LiteralPath $referencesFile -Value $references -Encoding UTF8
Set-Content -LiteralPath $sourcesFile -Value $sources -Encoding UTF8

# 2. The checker.
$checkerProject = Join-Path $RepositoryRoot 'filenq/src/FilenQ.XamlCheck/FilenQ.XamlCheck.csproj'
$built = & dotnet build $checkerProject --configuration Release --nologo -v:q -clp:ErrorsOnly 2>&1
if ($LASTEXITCODE -ne 0) {
    Write-Host 'FilenQ.XamlCheck did not build:' -ForegroundColor Red
    $built | Select-Object -First 20 | ForEach-Object { Write-Host "  $_" }
    exit 2
}
$checkerAssembly = Join-Path (Split-Path -Parent $checkerProject) 'bin/Release/net10.0/FilenQ.XamlCheck.dll'

# 3. The run. Exit code 0: no finding; 1: findings; 2: the command line or an input was wrong.
$inputs = @($Path | ForEach-Object { Join-Path $RepositoryRoot $_ })
& dotnet $checkerAssembly --references $referencesFile --sources $sourcesFile --root $RepositoryRoot @inputs
exit $LASTEXITCODE
