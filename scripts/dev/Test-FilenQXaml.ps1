# Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

<#
.SYNOPSIS
Checks the XAML pages that FilenQ wrote (src/Files.App/Workspace) against their C#, as far as that is possible without the
XAML compiler, which only runs on Windows.

.DESCRIPTION
The XAML compiler is the first thing that fails on a typo in a page: a handler that does not exist, a binding to a member that
does not exist, a resource key that does not exist. None of that is visible to the C# semantic check
(scripts/dev/Invoke-SemanticCheck.ps1), and a Windows CI run is the only complete check. This script finds the commonest of
those mistakes earlier, on any machine, by reading the XAML as XML and the C# as text:

  * every .xaml file is well-formed XML and its x:Class is declared as a partial class in the code-behind file next to it;
  * every event attribute that names a handler (Click="Handler") finds a method of that name in the code-behind (or in a file
    that carries the page's name, such as WorkspacePage.Menus.cs, for a page split over several files);
  * every {x:Bind ...} path starts at a member that exists: in the page class, or, inside a DataTemplate with an x:DataType,
    in that type; later segments are followed through the declared member types as long as those types are FilenQ's own;
    a static path (prefix:Type.Member) names a public static member of a FilenQ type;
  * {Binding ...} is refused (a reflection binding does not work in the NativeAOT build; x:Bind is required);
  * every {StaticResource K} and {ThemeResource K} names a key that upstream XAML defines or already uses, so a page only
    uses keys that are known to exist in the application.

It is a text-level check with deliberately narrow rules. What it does not know it refuses (an unsupported binding form is a
finding, not a pass), so a false alarm is fixed by simplifying the code or by extending this script. It does not check
property names or values, control types, template parts or layout. A passing run is NOT proof that the XAML compiles.

.PARAMETER RepositoryRoot
The repository root (default: two levels above this script).

.PARAMETER FilenQXamlRoot
The directory, relative to the repository root, whose .xaml files are checked.

.EXAMPLE
pwsh -NoProfile -File scripts/dev/Test-FilenQXaml.ps1
#>
[CmdletBinding()]
param(
    [string]$RepositoryRoot = (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)),
    [string]$FilenQXamlRoot = 'src/Files.App/Workspace'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$RepositoryRoot = (Resolve-Path -LiteralPath $RepositoryRoot).Path
$checkedRoot = Join-Path $RepositoryRoot $FilenQXamlRoot
if (-not (Test-Path -LiteralPath $checkedRoot)) {
    Write-Host "Nothing to check: $FilenQXamlRoot does not exist."
    exit 0
}

$xamlNamespace = [System.Xml.Linq.XNamespace]::Get('http://schemas.microsoft.com/winfx/2006/xaml')
$xClass = $xamlNamespace + 'Class'
$xDataType = $xamlNamespace + 'DataType'
$xKey = $xamlNamespace + 'Key'

# Attributes whose value names a method of the code-behind. Anything else that is a plain word is a property value.
$eventAttributes = @(
    'Click', 'Loaded', 'Unloaded', 'TextChanged', 'SelectionChanged', 'ItemClick', 'Tapped', 'DoubleTapped', 'RightTapped',
    'DragOver', 'DragEnter', 'DragLeave', 'Drop', 'KeyDown', 'KeyUp', 'PreviewKeyDown', 'GotFocus', 'LostFocus',
    'PointerPressed', 'PointerReleased', 'PointerEntered', 'PointerExited', 'SizeChanged', 'Checked', 'Unchecked', 'Toggled',
    'ValueChanged', 'Opened', 'Closed', 'Closing', 'Opening', 'ContextRequested', 'ItemInvoked', 'QuerySubmitted', 'LayoutUpdated'
)

$problems = New-Object System.Collections.Generic.List[string]
function Add-Problem {
    param([string]$File, [int]$Line, [string]$Message)
    $relative = $File
    if ($relative.StartsWith($RepositoryRoot)) { $relative = $relative.Substring($RepositoryRoot.Length).TrimStart('/', '\') }
    $problems.Add(("{0}({1}): error XAMLCHK: {2}" -f ($relative -replace '\\', '/'), $Line, $Message))
}

function Get-Line {
    param($Node)
    $info = $Node -as [System.Xml.IXmlLineInfo]
    if ($null -ne $info -and $info.HasLineInfo()) { return $info.LineNumber }
    return 0
}

# --- Keys that upstream XAML defines or already uses ---------------------------------------------------------------------
$upstreamXaml = @(Get-ChildItem -LiteralPath (Join-Path $RepositoryRoot 'src') -Recurse -Filter '*.xaml' -File |
    Where-Object { -not $_.FullName.StartsWith($checkedRoot) -and $_.FullName -notmatch '[\\/](obj|bin)[\\/]' })
$provenKeys = New-Object 'System.Collections.Generic.HashSet[string]'
$keyDefinition = [regex]'x:Key="([^"]+)"'
$keyUse = [regex]'\{(?:StaticResource|ThemeResource)\s+([A-Za-z0-9_.]+)\s*\}'
# <StaticResource x:Key="A" ResourceKey="B" /> uses B as well; upstream aliases system brushes this way.
$resourceKeyUse = [regex]'ResourceKey="([^"]+)"'
foreach ($file in $upstreamXaml) {
    $text = [System.IO.File]::ReadAllText($file.FullName)
    foreach ($match in $keyDefinition.Matches($text)) { [void]$provenKeys.Add($match.Groups[1].Value) }
    foreach ($match in $keyUse.Matches($text)) { [void]$provenKeys.Add($match.Groups[1].Value) }
    foreach ($match in $resourceKeyUse.Matches($text)) { [void]$provenKeys.Add($match.Groups[1].Value) }
}

# --- The FilenQ C# that bindings are checked against -----------------------------------------------------------------------
$sources = @{}
foreach ($file in (Get-ChildItem -LiteralPath $checkedRoot -Recurse -Filter '*.cs' -File)) {
    $sources[$file.FullName] = [System.IO.File]::ReadAllText($file.FullName)
}

function Find-TypeSource {
    param([string]$TypeName)
    $pattern = '\b(?:class|record|struct|interface|enum)\s+' + [regex]::Escape($TypeName) + '\b'
    foreach ($entry in $sources.GetEnumerator()) {
        if ([regex]::IsMatch($entry.Value, $pattern)) { return $entry.Value }
    }
    return $null
}

# Returns @{ Found; Type; Static } for a public or internal member of a type's source.
function Find-Member {
    param([string]$Source, [string]$Name)
    $pattern = '(?m)^\s*(?:public|internal)\s+(?<modifiers>(?:(?:static|sealed|override|virtual|readonly|new|required|partial|async|abstract|event)\s+)*)(?<type>[A-Za-z_][\w<>\[\],\.\?]*(?:\s*<[^;{=()]*>)?\??)\s+' + [regex]::Escape($Name) + '\s*(?:\{|=>|=|;|\()'
    $match = [regex]::Match($Source, $pattern)
    if (-not $match.Success) { return @{ Found = $false; Type = ''; Static = $false } }
    return @{ Found = $true; Type = $match.Groups['type'].Value.Trim().TrimEnd('?'); Static = ($match.Groups['modifiers'].Value -match '\bstatic\b') }
}

function Get-ElementType {
    # The type name (without generic arguments) inside "ObservableCollection<HostRow>" is the collection, which is not FilenQ's.
    param([string]$Type)
    return ($Type -replace '<.*$', '').Trim()
}

function Test-BindPath {
    param([string]$File, [int]$Line, [string]$Path, [string]$PageClassName, [string]$ItemType, [hashtable]$Prefixes)

    if ($Path -match '[()]') {
        Add-Problem $File $Line "x:Bind function binding '$Path' is not supported by this check; use a property."
        return
    }
    $segments = $Path.Split('.')

    if ($segments[0] -match '^(?<prefix>[A-Za-z_]\w*):(?<type>[A-Za-z_]\w*)$') {
        # A static path: prefix:Type.Member
        $typeName = $Matches['type']
        $source = Find-TypeSource $typeName
        if ($null -eq $source) {
            Add-Problem $File $Line "x:Bind '$Path': the type '$typeName' is not one of FilenQ's types, so the member cannot be checked."
            return
        }
        if ($segments.Count -lt 2) { Add-Problem $File $Line "x:Bind '$Path' names a type, not a member."; return }
        $member = Find-Member $source $segments[1]
        if (-not $member.Found -or -not $member.Static) {
            Add-Problem $File $Line "x:Bind '$Path': '$typeName' has no public or internal static member '$($segments[1])'."
        }
        return
    }

    $currentType = if ([string]::IsNullOrEmpty($ItemType)) { $PageClassName } else { $ItemType }
    foreach ($segment in $segments) {
        $source = Find-TypeSource $currentType
        if ($null -eq $source) {
            # Refuse rather than pass: what follows a member of a foreign type cannot be checked here.
            Add-Problem $File $Line "x:Bind '$Path': '$segment' follows a member of type '$currentType', which is not one of FilenQ's types, so it cannot be checked."
            return
        }
        $member = Find-Member $source $segment
        if (-not $member.Found) {
            Add-Problem $File $Line "x:Bind '$Path': '$currentType' has no public or internal member '$segment'."
            return
        }
        $currentType = Get-ElementType $member.Type
    }
}

foreach ($xamlFile in (Get-ChildItem -LiteralPath $checkedRoot -Recurse -Filter '*.xaml' -File)) {
    $path = $xamlFile.FullName
    try {
        $document = [System.Xml.Linq.XDocument]::Load($path, [System.Xml.Linq.LoadOptions]::SetLineInfo)
    }
    catch {
        Add-Problem $path 0 ("the file is not well-formed XML: " + $_.Exception.Message)
        continue
    }

    $root = $document.Root
    $prefixes = @{}
    foreach ($attribute in $root.Attributes()) {
        if ($attribute.IsNamespaceDeclaration) { $prefixes[$attribute.Name.LocalName] = $attribute.Value }
    }

    $classAttribute = $root.Attribute($xClass)
    if ($null -eq $classAttribute) { Add-Problem $path (Get-Line $root) 'the root element has no x:Class.'; continue }
    $fullClass = $classAttribute.Value
    $className = $fullClass.Substring($fullClass.LastIndexOf('.') + 1)
    $namespaceName = if ($fullClass.Contains('.')) { $fullClass.Substring(0, $fullClass.LastIndexOf('.')) } else { '' }

    $codeBehindPath = $path + '.cs'
    if (-not (Test-Path -LiteralPath $codeBehindPath)) { Add-Problem $path (Get-Line $classAttribute) "there is no code-behind file '$([System.IO.Path]::GetFileName($codeBehindPath))'."; continue }
    $codeBehind = [System.IO.File]::ReadAllText($codeBehindPath)
    if ($codeBehind -notmatch ('namespace\s+' + [regex]::Escape($namespaceName) + '\b')) {
        Add-Problem $codeBehindPath 1 "the namespace '$namespaceName' of x:Class is not declared."
    }
    if ($codeBehind -notmatch ('partial\s+class\s+' + [regex]::Escape($className) + '\b')) {
        Add-Problem $codeBehindPath 1 "'$className' is not declared as a partial class."
    }

    # A page can be split over files that carry its name (WorkspacePage.Menus.cs next to WorkspacePage.xaml.cs): its handlers are looked for in all of them.
    $partialFiles = @(Get-ChildItem -LiteralPath ([System.IO.Path]::GetDirectoryName($path)) -File -Filter ([System.IO.Path]::GetFileNameWithoutExtension($path) + '.*.cs') | Where-Object { $_.FullName -ne $codeBehindPath })
    $pageText = $codeBehind
    foreach ($partialFile in $partialFiles) { $pageText += "`n" + [System.IO.File]::ReadAllText($partialFile.FullName) }

    foreach ($element in $document.Descendants()) {
        # The item type of the nearest DataTemplate above (or on) this element, if any.
        $itemType = ''
        $scope = $element
        while ($null -ne $scope) {
            if ($scope.Name.LocalName -eq 'DataTemplate') {
                $dataType = $scope.Attribute($xDataType)
                if ($null -ne $dataType) {
                    $itemType = ($dataType.Value -split ':')[-1]
                    break
                }
            }
            $scope = $scope.Parent
        }

        foreach ($attribute in $element.Attributes()) {
            if ($attribute.IsNamespaceDeclaration) { continue }
            $value = $attribute.Value.Trim()
            $line = Get-Line $attribute
            $name = $attribute.Name.LocalName

            if ($attribute.Name -eq $xDataType) {
                $typeName = ($value -split ':')[-1]
                if ($null -eq (Find-TypeSource $typeName)) { Add-Problem $path $line "x:DataType '$value': the type is not one of FilenQ's types." }
                continue
            }

            if ($value.StartsWith('{')) {
                if ($value -match '^\{Binding\b') {
                    Add-Problem $path $line "'$name' uses {Binding}, a reflection binding that does not work in the NativeAOT build; use {x:Bind}."
                }
                elseif ($value -match '^\{x:Bind\s+(?:Path=)?(?<path>[^,}\s]+)') {
                    Test-BindPath -File $path -Line $line -Path $Matches['path'] -PageClassName $className -ItemType $itemType -Prefixes $prefixes
                }
                elseif ($value -match '^\{(?:StaticResource|ThemeResource)\s+(?<key>[A-Za-z0-9_.]+)\s*\}$') {
                    if (-not $provenKeys.Contains($Matches['key'])) {
                        Add-Problem $path $line "resource key '$($Matches['key'])' is neither defined nor used by any upstream XAML file, so it is not known to exist."
                    }
                }
                continue
            }

            if ($eventAttributes -contains $name -and $value -match '^[A-Za-z_]\w*$') {
                $handler = '\b(?:void|Task(?:<[^>]*>)?)\s+' + [regex]::Escape($value) + '\s*\('
                if (-not [regex]::IsMatch($pageText, $handler)) {
                    Add-Problem $path $line "the handler '$value' of '$name' is not a method of $className."
                }
            }
        }
    }
}

if ($problems.Count -gt 0) {
    foreach ($problem in $problems) { Write-Host $problem -ForegroundColor Red }
    Write-Host ("FilenQ XAML check: {0} problem(s). This is a text-level check; a pass is not a Windows build." -f $problems.Count) -ForegroundColor Red
    exit 1
}

$checked = @(Get-ChildItem -LiteralPath $checkedRoot -Recurse -Filter '*.xaml' -File).Count
Write-Host ("FilenQ XAML check: {0} file(s), no problem found ({1} upstream resource keys known). This is a text-level check; a pass is not a Windows build." -f $checked, $provenKeys.Count)
exit 0
