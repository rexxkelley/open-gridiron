#Requires -Version 5.1
[CmdletBinding()]
param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Debug",
    [switch]$NoRestore
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$solutionPath = Join-Path $repoRoot "OpenGridiron.sln"

$argsList = @("build", $solutionPath, "--configuration", $Configuration)
if ($NoRestore) {
    $argsList += "--no-restore"
}

Write-Host "Running: dotnet $($argsList -join ' ')"
& dotnet @argsList
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}
