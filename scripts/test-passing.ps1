# SPDX-License-Identifier: Apache-2.0

param(
    [string]$GodotExe = $env:OPENGRIDIRON_GODOT_EXE,
    [string]$ResultsDirectory
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($GodotExe)) {
    $GodotExe = 'C:/Program Files/Godot 4/Godot_v4.7.2-stable_mono_win64_console.exe'
}
if (-not (Test-Path -LiteralPath $GodotExe -PathType Leaf)) {
    throw 'Pass -GodotExe or set OPENGRIDIRON_GODOT_EXE to the pinned Godot .NET executable.'
}
$GodotExe = (Resolve-Path -LiteralPath $GodotExe).Path

Push-Location $repo
try {
    & ./scripts/test-locomotion.ps1 -GodotExe $GodotExe -ResultsDirectory $ResultsDirectory
    if ($LASTEXITCODE -ne 0) { throw 'The M1 regression gate failed.' }

    $stage = Join-Path ([IO.Path]::GetTempPath()) ('opengridiron-m2-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $stage | Out-Null
    $recording = Join-Path $stage 'passing.json'
    dotnet run --project src/OpenGridiron.Cli -c Release --no-build -- passing --output $recording
    if ($LASTEXITCODE -ne 0) { throw 'The headless passing rehearsal failed.' }
    dotnet run --project src/OpenGridiron.Cli -c Release --no-build -- passing-verify $recording
    if ($LASTEXITCODE -ne 0) { throw 'Passing replay verification failed.' }

    & $GodotExe --headless --path src/OpenGridiron.Client -- --passing --passing-check
    if ($LASTEXITCODE -ne 0) { throw 'Godot passing check failed.' }

    Write-Host 'OPENGRIDIRON_PASSING_OK'
    Write-Host "Passing replay evidence: $recording"
}
finally {
    Pop-Location
}
