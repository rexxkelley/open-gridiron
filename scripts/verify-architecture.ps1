#Requires -Version 5.1
<#
.SYNOPSIS
Static architecture gate for the approved M0 project graph.

.DESCRIPTION
Checks the checked-in solution and project files without building them:
- Every application project exists, uses the expected SDK and reference set.
- Core projects (Contracts, Simulation, CLI, Tests) never reference the
  Godot client or a Godot assembly/package.
- The Contracts project has no package dependencies.
- Every solution member matches a project on disk and no extra project hides
  outside the solution.

The semantic checks in ArchitectureBoundaryTests remain part of the gate; CI
runs both. Exit code is nonzero on any failure. Requires PowerShell 5.1 or
PowerShell 7 (Windows or Linux).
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

function Get-ProjectDocument {
    param([string]$ProjectPath)

    return [xml](Get-Content -LiteralPath $ProjectPath -Raw)
}

function Get-ProjectItems {
    param(
        [xml]$Document,
        [string]$ItemName
    )

    return ,@($Document.SelectNodes("//*[local-name()='$ItemName']"))
}

function Get-ItemAttribute {
    param(
        $Item,
        [string]$AttributeName
    )

    $attribute = $Item.Attributes[$AttributeName]
    if ($null -eq $attribute) {
        return $null
    }

    return $attribute.Value
}

function Convert-ToRepoPath {
    param([string]$Path)

    $normalized = $Path.Replace('\', '/')
    if ($normalized.StartsWith("./")) {
        return $normalized.Substring(2)
    }

    return $normalized
}

# Approved consumer -> dependency direction from docs/architecture.md.
$approvedProjects = [ordered]@{
    "src/OpenGridiron.Contracts/OpenGridiron.Contracts.csproj" = @()
    "src/OpenGridiron.Simulation/OpenGridiron.Simulation.csproj" = @("OpenGridiron.Contracts")
    "src/OpenGridiron.Cli/OpenGridiron.Cli.csproj" = @("OpenGridiron.Contracts", "OpenGridiron.Simulation")
    "src/OpenGridiron.Client/OpenGridiron.Client.csproj" = @("OpenGridiron.Contracts", "OpenGridiron.Simulation")
    "tests/OpenGridiron.Tests/OpenGridiron.Tests.csproj" = @("OpenGridiron.Cli", "OpenGridiron.Contracts", "OpenGridiron.Simulation")
}

$coreProjects = @(
    "src/OpenGridiron.Contracts/OpenGridiron.Contracts.csproj",
    "src/OpenGridiron.Simulation/OpenGridiron.Simulation.csproj",
    "src/OpenGridiron.Cli/OpenGridiron.Cli.csproj",
    "tests/OpenGridiron.Tests/OpenGridiron.Tests.csproj"
)

foreach ($relativePath in $approvedProjects.Keys) {
    $projectPath = Join-Path $repoRoot $relativePath
    $projectName = [System.IO.Path]::GetFileNameWithoutExtension($projectPath)
    $projectDirectory = Split-Path -Parent $projectPath
    $expectedDependencies = @($approvedProjects[$relativePath] | Sort-Object)

    if (-not (Test-Path -LiteralPath $projectPath -PathType Leaf)) {
        Add-Check -Condition $false -Message "$relativePath exists"
        continue
    }

    Add-Check -Condition $true -Message "$relativePath exists"
    $document = Get-ProjectDocument -ProjectPath $projectPath
    $sdk = $document.DocumentElement.GetAttribute("Sdk")

    if ($relativePath -eq "src/OpenGridiron.Client/OpenGridiron.Client.csproj") {
        Add-Check -Condition ($sdk -like "Godot.NET.Sdk/*") -Message "$projectName uses the pinned Godot .NET SDK"
    }
    else {
        Add-Check -Condition ($sdk -notmatch "Godot") -Message "$projectName does not use a Godot SDK"
    }

    $references = Get-ProjectItems -Document $document -ItemName "ProjectReference"
    $actualDependencies = @(
        $references |
            ForEach-Object { Get-ItemAttribute -Item $_ -AttributeName "Include" } |
            Where-Object { $null -ne $_ } |
            ForEach-Object { [System.IO.Path]::GetFileNameWithoutExtension((Convert-ToRepoPath $_)) } |
            Sort-Object
    )

    $expectedLabel = if ($expectedDependencies.Count -eq 0) { "<none>" } else { $expectedDependencies -join ", " }
    Add-Check -Condition ((Compare-Object -ReferenceObject $expectedDependencies -DifferenceObject $actualDependencies | Measure-Object).Count -eq 0) `
        -Message "$projectName project references are exactly: $expectedLabel"

    foreach ($reference in $references) {
        $include = Get-ItemAttribute -Item $reference -AttributeName "Include"
        if ($null -eq $include) {
            Add-Check -Condition $false -Message "$projectName has a ProjectReference without Include"
            continue
        }

        $referencePath = Join-Path $projectDirectory (Convert-ToRepoPath $include)
        Add-Check -Condition (Test-Path -LiteralPath $referencePath -PathType Leaf) `
            -Message "$projectName reference target exists: $include"
    }

    $packageReferences = Get-ProjectItems -Document $document -ItemName "PackageReference"
    if ($relativePath -eq "src/OpenGridiron.Contracts/OpenGridiron.Contracts.csproj") {
        Add-Check -Condition ($packageReferences.Count -eq 0) -Message "Contracts has no package dependencies"
    }
}

foreach ($relativePath in $coreProjects) {
    $projectPath = Join-Path $repoRoot $relativePath
    $projectName = [System.IO.Path]::GetFileNameWithoutExtension($projectPath)
    $text = Get-Content -LiteralPath $projectPath -Raw

    Add-Check -Condition ($text -notmatch "(?i)Godot") -Message "$projectName project file contains no Godot reference"
    Add-Check -Condition ($text -notmatch "(?i)OpenGridiron\.Client") -Message "$projectName project file contains no GPL client reference"
}

# Solution membership must match exactly the approved set.
$solutionPath = Join-Path $repoRoot "OpenGridiron.sln"
Add-Check -Condition (Test-Path -LiteralPath $solutionPath -PathType Leaf) -Message "OpenGridiron.sln exists"

if (Test-Path -LiteralPath $solutionPath -PathType Leaf) {
    $solutionProjects = @(
        Get-Content -LiteralPath $solutionPath |
            ForEach-Object {
                if ($_ -match '^Project\("\{[^}]+\}"\)\s*=\s*"[^"]+",\s*"([^"]+\.csproj)"') {
                    Convert-ToRepoPath $Matches[1]
                }
            } |
            Sort-Object
    )
    $expectedSolutionProjects = @($approvedProjects.Keys | Sort-Object)

    Add-Check -Condition ((Compare-Object -ReferenceObject $expectedSolutionProjects -DifferenceObject $solutionProjects | Measure-Object).Count -eq 0) `
        -Message "Solution contains exactly the approved projects"
}

$discoveredProjects = @(
    Get-ChildItem -LiteralPath (Join-Path $repoRoot "src"), (Join-Path $repoRoot "tests") -Recurse -Filter "*.csproj" -File |
        ForEach-Object { Convert-ToRepoPath $_.FullName.Substring($repoRoot.Length + 1) } |
        Where-Object { $_ -notmatch '(^|/)(bin|obj|\.godot)/' } |
        Sort-Object
)
$expectedDiscoveredProjects = @($approvedProjects.Keys | Sort-Object)

Add-Check -Condition ((Compare-Object -ReferenceObject $expectedDiscoveredProjects -DifferenceObject $discoveredProjects | Measure-Object).Count -eq 0) `
    -Message "No unapproved project files exist under src/ or tests/"

Write-Host ""
Write-Host "Architecture gate: $script:checkCount checks, $($script:failures.Count) failure(s)."

if ($script:failures.Count -gt 0) {
    foreach ($failure in $script:failures) {
        Write-Host "  - $failure" -ForegroundColor Red
    }

    exit 1
}

Write-Host "OPENGRIDIRON_ARCHITECTURE_OK"
exit 0
