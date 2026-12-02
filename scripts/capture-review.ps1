#Requires -Version 5.1
# GF-01: reproducible AI-vs-AI review capture through Godot Movie Maker (1280x720 @ 30 fps, audio on).
# Fixed fixture (teams, seed, quarter length) lives in ReviewFinalCapture.cs; default is 7200 frames = 4 minutes.
[CmdletBinding()]
param(
    [string]$OutDir = (Join-Path (Split-Path -Parent $PSScriptRoot) "TestResults/review-capture"),
    [int]$Frames = 7200,
    [string]$Resolution = "1280x720",
    [string]$GodotExe = $env:OPENGRIDIRON_GODOT_EXE,
    [switch]$NoSheet
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($GodotExe)) {
    $GodotExe = "C:/Program Files/Godot 4/Godot_v4.7.2-stable_mono_win64_console.exe"
}
if (-not (Test-Path -LiteralPath $GodotExe -PathType Leaf)) {
    throw "Pass -GodotExe or set OPENGRIDIRON_GODOT_EXE to the pinned Godot .NET executable."
}

New-Item -ItemType Directory -Force $OutDir | Out-Null
$OutDir = (Resolve-Path -LiteralPath $OutDir).Path
$movie = Join-Path $OutDir "review.avi"

& dotnet build (Join-Path $repoRoot "OpenGridiron.sln") --configuration Debug --nologo -v q
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

# Window flags must come before "--"; everything after it is read by MainMenuRouter.
# Godot logs "ObjectDB leaked" warnings to stderr; Windows PowerShell 5.1 treats that as fatal under "Stop".
$ErrorActionPreference = "Continue"
& $GodotExe --path (Join-Path $repoRoot "src/OpenGridiron.Client") `
    --write-movie $movie --fixed-fps 30 --resolution $Resolution `
    -- --review-movie $OutDir --review-frames $Frames
$ErrorActionPreference = "Stop"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Get-Content (Join-Path $OutDir "capture-log.txt") | Select-String "^(fixture|final)"
if (-not $NoSheet) {
    & (Join-Path $PSScriptRoot "review-frame-sheet.ps1") -Movie $movie
}
