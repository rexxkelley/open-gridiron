#Requires -Version 5.1
<#
.SYNOPSIS
Practical source and dependency license policy gate.

.DESCRIPTION
Checks policy that can be verified from the repository without a network call:
- Every C# source file declares an SPDX identifier that matches its layer.
- Apache-2.0 core sources never claim a GNU license and vice versa.
- Every direct NuGet package and centrally pinned package is recorded in
  LICENSES/PROVENANCE.md.
- Every direct PackageReference has a central version pin.
- Required policy files are present.

The founder still owns canonical license texts and the pending client
GPL-3.0-only versus GPL-3.0-or-later decision. This gate only enforces what is
already committed. Exit code is nonzero on any failure.
#>
[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$script:checkCount = 0
$script:failures = New-Object 'System.Collections.Generic.List[string]'

function Add-Check {
    param(
        [bool]$Condition,
        [string]$Message
    )

    $script:checkCount++
    if ($Condition) {
        Write-Host "[PASS] $Message"
        return
    }

    $script:failures.Add($Message)
    Write-Host "[FAIL] $Message" -ForegroundColor Red
}

function Get-RelativePath {
    param([string]$FullName)

    return $FullName.Substring($repoRoot.Length + 1).Replace('\', '/')
}

function Get-ProjectItems {
    param(
        [xml]$Document,
        [string]$ItemName
    )

    return ,@($Document.SelectNodes("//*[local-name()='$ItemName']"))
}

function Get-IncludeValue {
    param($Item)

    $attribute = $Item.Attributes["Include"]
    if ($null -eq $attribute) {
        return $null
    }

    return $attribute.Value
}

$policyFiles = @(
    "LICENSES/README.md",
    "LICENSES/PROVENANCE.md",
    "NOTICE"
)

foreach ($relativePath in $policyFiles) {
    Add-Check -Condition (Test-Path -LiteralPath (Join-Path $repoRoot $relativePath) -PathType Leaf) `
        -Message "$relativePath exists"
}

$provenancePath = Join-Path $repoRoot "LICENSES/PROVENANCE.md"
$provenanceText = ""
if (Test-Path -LiteralPath $provenancePath -PathType Leaf) {
    $provenanceText = Get-Content -LiteralPath $provenancePath -Raw
}

$sourceFiles = @(
    Get-ChildItem -LiteralPath (Join-Path $repoRoot "src"), (Join-Path $repoRoot "tests") -Recurse -Filter "*.cs" -File |
        Where-Object { $_.FullName -notmatch '(\\|/)(bin|obj|\.godot)(\\|/)' } |
        Sort-Object FullName
)

$missingHeaders = New-Object 'System.Collections.Generic.List[string]'
$wrongLicenses = New-Object 'System.Collections.Generic.List[string]'

foreach ($file in $sourceFiles) {
    $relativePath = Get-RelativePath $file.FullName
    $header = (Get-Content -LiteralPath $file.FullName -TotalCount 3) -join "`n"
    $licenseId = $null

    if ($header -match '(?m)^\s*//\s*SPDX-License-Identifier:\s*([A-Za-z0-9.+-]+)\s*$') {
        $licenseId = $Matches[1]
    }

    if ($null -eq $licenseId) {
        $missingHeaders.Add($relativePath)
        continue
    }

    if ($relativePath.StartsWith("src/OpenGridiron.Client/")) {
        if ($licenseId -notin @("GPL-3.0-only", "GPL-3.0-or-later")) {
            $wrongLicenses.Add("$relativePath declares $licenseId instead of a GPL-3.0 identifier")
        }
    }
    elseif ($licenseId -ne "Apache-2.0") {
        $wrongLicenses.Add("$relativePath declares $licenseId instead of Apache-2.0")
    }
}

Add-Check -Condition ($missingHeaders.Count -eq 0) `
    -Message "All $($sourceFiles.Count) C# source files declare an SPDX identifier"
if ($missingHeaders.Count -gt 0) {
    foreach ($path in $missingHeaders) {
        Write-Host "  missing SPDX header: $path" -ForegroundColor Red
    }
}

Add-Check -Condition ($wrongLicenses.Count -eq 0) -Message "C# license identifiers match the layer boundaries"
if ($wrongLicenses.Count -gt 0) {
    foreach ($problem in $wrongLicenses) {
        Write-Host "  $problem" -ForegroundColor Red
    }
}

# Central package pins must be documented in the provenance log.
$packagesPropsPath = Join-Path $repoRoot "Directory.Packages.props"
$centralVersions = @{}
if (Test-Path -LiteralPath $packagesPropsPath -PathType Leaf) {
    $packagesProps = [xml](Get-Content -LiteralPath $packagesPropsPath -Raw)
    foreach ($version in (Get-ProjectItems -Document $packagesProps -ItemName "PackageVersion")) {
        $name = Get-IncludeValue $version
        if ($null -ne $name) {
            $centralVersions[$name] = $true
        }
    }
}

Add-Check -Condition ($centralVersions.Count -gt 0) -Message "Directory.Packages.props declares central package versions"

$unrecordedPackages = New-Object 'System.Collections.Generic.List[string]'
foreach ($packageName in ($centralVersions.Keys | Sort-Object)) {
    if ($provenanceText.IndexOf($packageName, [System.StringComparison]::OrdinalIgnoreCase) -lt 0) {
        $unrecordedPackages.Add($packageName)
    }
}

Add-Check -Condition ($unrecordedPackages.Count -eq 0) `
    -Message "Every centrally pinned package is recorded in LICENSES/PROVENANCE.md"
if ($unrecordedPackages.Count -gt 0) {
    foreach ($packageName in $unrecordedPackages) {
        Write-Host "  unrecorded package: $packageName" -ForegroundColor Red
    }
}

$projectFiles = @(
    Get-ChildItem -LiteralPath (Join-Path $repoRoot "src"), (Join-Path $repoRoot "tests") -Recurse -Filter "*.csproj" -File |
        Where-Object { $_.FullName -notmatch '(\\|/)(bin|obj|\.godot)(\\|/)' } |
        Sort-Object FullName
)

$missingPins = New-Object 'System.Collections.Generic.List[string]'
$undocumentedReferences = New-Object 'System.Collections.Generic.List[string]'

foreach ($projectFile in $projectFiles) {
    $project = [xml](Get-Content -LiteralPath $projectFile.FullName -Raw)
    $projectName = [System.IO.Path]::GetFileName($projectFile.Name)

    foreach ($reference in (Get-ProjectItems -Document $project -ItemName "PackageReference")) {
        $packageName = Get-IncludeValue $reference
        if ($null -eq $packageName) {
            continue
        }

        if (-not $centralVersions.ContainsKey($packageName)) {
            $missingPins.Add("$projectName references $packageName without a Directory.Packages.props pin")
        }

        if ($provenanceText.IndexOf($packageName, [System.StringComparison]::OrdinalIgnoreCase) -lt 0) {
            $undocumentedReferences.Add("$projectName references $packageName not recorded in LICENSES/PROVENANCE.md")
        }
    }
}

Add-Check -Condition ($missingPins.Count -eq 0) -Message "Every PackageReference has a central version pin"
if ($missingPins.Count -gt 0) {
    foreach ($problem in $missingPins) {
        Write-Host "  $problem" -ForegroundColor Red
    }
}

Add-Check -Condition ($undocumentedReferences.Count -eq 0) -Message "Every PackageReference is recorded in the provenance log"
if ($undocumentedReferences.Count -gt 0) {
    foreach ($problem in $undocumentedReferences) {
        Write-Host "  $problem" -ForegroundColor Red
    }
}

Write-Host ""
Write-Host "License policy gate: $script:checkCount checks, $($script:failures.Count) failure(s)."

if ($script:failures.Count -gt 0) {
    foreach ($failure in $script:failures) {
        Write-Host "  - $failure" -ForegroundColor Red
    }

    exit 1
}

Write-Host "OPENGRIDIRON_LICENSES_OK"
exit 0
