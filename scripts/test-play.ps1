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
    & ./scripts/test-contact.ps1 -GodotExe $GodotExe -ResultsDirectory $ResultsDirectory
    if ($LASTEXITCODE -ne 0) { throw 'The M3 regression gate failed.' }

    $stage = Join-Path ([IO.Path]::GetTempPath()) ('opengridiron-m4-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $stage | Out-Null

    foreach ($shell in 'man', 'cover2', 'cover3') {
        $defenseId = switch ($shell) { 'cover2' { 'cover2' } 'cover3' { 'cover3' } default { 'cover1' } }
        $recording = Join-Path $stage "play-$shell.json"
        dotnet run --project src/OpenGridiron.Cli -c Release --no-build -- play --offense shotgun-slants --defense $defenseId --shell $shell --seed 42 --output $recording
        if ($LASTEXITCODE -ne 0) { throw "The headless play rehearsal failed for $shell." }
        dotnet run --project src/OpenGridiron.Cli -c Release --no-build -- play-verify $recording
        if ($LASTEXITCODE -ne 0) { throw "Play replay verification failed for $shell." }
    }

    dotnet run --project src/OpenGridiron.Cli -c Release --no-build -- practice --plays 100 --seed 7
    if ($LASTEXITCODE -ne 0) { throw 'The 100-play practice session failed.' }

    & $GodotExe --headless --path src/OpenGridiron.Client -- --play --play-check
    if ($LASTEXITCODE -ne 0) { throw 'Godot play check failed.' }

    & $GodotExe --headless --path src/OpenGridiron.Client -- --play --practice-check
    if ($LASTEXITCODE -ne 0) { throw 'Godot practice session check failed.' }

    Write-Host 'OPENGRIDIRON_PLAY_OK'
    Write-Host "Play replay evidence: $stage"
}
finally {
    Pop-Location
}
