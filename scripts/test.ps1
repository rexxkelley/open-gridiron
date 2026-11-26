#Requires -Version 5.1
[CmdletBinding()]
param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Debug",
    [string]$GodotExe = $env:OPENGRIDIRON_GODOT_EXE,
    [string]$ResultsDirectory,
    [switch]$NoRestore,
    [switch]$SkipGodotSmoke
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$solutionPath = Join-Path $repoRoot "OpenGridiron.sln"
$testsProject = Join-Path $repoRoot "tests/OpenGridiron.Tests/OpenGridiron.Tests.csproj"
$cliProject = Join-Path $repoRoot "src/OpenGridiron.Cli/OpenGridiron.Cli.csproj"
$clientDir = Join-Path $repoRoot "src/OpenGridiron.Client"

$buildArgs = @("build", $solutionPath, "--configuration", $Configuration)
if ($NoRestore) {
    $buildArgs += "--no-restore"
}

Write-Host "==> Building OpenGridiron.sln ($Configuration)"
& dotnet @buildArgs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$testArgs = @("test", $testsProject, "--configuration", $Configuration, "--no-build", "--verbosity", "normal")
if (-not [string]::IsNullOrWhiteSpace($ResultsDirectory)) {
    $resultsPath = $ResultsDirectory
    if (-not [System.IO.Path]::IsPathRooted($resultsPath)) {
        $resultsPath = Join-Path $repoRoot $resultsPath
    }

    $testArgs += @("--logger", "trx;LogFileName=OpenGridiron.Tests.trx", "--results-directory", $resultsPath)
    Write-Host "==> Test results will be written to $resultsPath"
}

Write-Host "==> Running xUnit test suite"
& dotnet @testArgs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "==> Running CLI smoke check"
$cliOutput = & dotnet run --project $cliProject --configuration $Configuration --no-build -- --smoke
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$cliOutput | ForEach-Object { Write-Host $_ }
if (-not ($cliOutput -match "OPENGRIDIRON_CLI_SMOKE_OK:")) {
    throw "CLI smoke output did not contain expected OPENGRIDIRON_CLI_SMOKE_OK marker."
}

if ($SkipGodotSmoke) {
    Write-Host "==> Skipping Godot headless smoke check (-SkipGodotSmoke)"
    exit 0
}

if ([string]::IsNullOrWhiteSpace($GodotExe)) {
    $candidates = @(
        "C:\Program Files\Godot 4\Godot_v4.7.2-stable_mono_win64_console.exe",
        "C:\Program Files\Godot 4\Godot_v4.7.2-stable_mono_win64.exe"
    )
    foreach ($candidate in $candidates) {
        if (Test-Path $candidate) {
            $GodotExe = $candidate
            break
        }
    }
}

if ([string]::IsNullOrWhiteSpace($GodotExe) -or -not (Test-Path $GodotExe)) {
    Write-Warning "Godot 4 .NET executable not found. Pass -GodotExe or set OPENGRIDIRON_GODOT_EXE to run the Godot smoke launch."
    exit 0
}

Write-Host "==> Running Godot headless smoke launch via $GodotExe"
$godotOutput = & $GodotExe --headless --path $clientDir -- --smoke-exit 2>&1
$godotExit = $LASTEXITCODE
$godotOutput | ForEach-Object { Write-Host $_ }
if ($godotExit -ne 0) {
    throw "Godot headless smoke launch exited with code $godotExit."
}
if (-not ($godotOutput -match "OPENGRIDIRON_GODOT_SMOKE_OK:")) {
    throw "Godot smoke output did not contain expected OPENGRIDIRON_GODOT_SMOKE_OK marker."
}
Write-Host "==> All OpenGridiron verification checks passed."
