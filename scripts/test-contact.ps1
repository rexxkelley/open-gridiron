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
    & ./scripts/test-passing.ps1 -GodotExe $GodotExe -ResultsDirectory $ResultsDirectory
    if ($LASTEXITCODE -ne 0) { throw 'The M2 regression gate failed.' }

    $stage = Join-Path ([IO.Path]::GetTempPath()) ('opengridiron-m3-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $stage | Out-Null

    foreach ($drill in 'open-field', 'carrier-contact', 'contested') {
        $recording = Join-Path $stage "contact-$drill.json"
        dotnet run --project src/OpenGridiron.Cli -c Release --no-build -- contact --drill $drill --seed 42 --carrier-speed 80 --output $recording
        if ($LASTEXITCODE -ne 0) { throw "The headless contact rehearsal failed for $drill." }
        dotnet run --project src/OpenGridiron.Cli -c Release --no-build -- contact-verify $recording
        if ($LASTEXITCODE -ne 0) { throw "Contact replay verification failed for $drill." }
    }

    $lineBattle = Join-Path $stage 'contact-line-battle.json'
    dotnet run --project src/OpenGridiron.Cli -c Release --no-build -- contact --drill line-battle --seed 7 --blockers 2 --defenders 2 --output $lineBattle
    if ($LASTEXITCODE -ne 0) { throw 'The headless line-battle rehearsal failed.' }
    dotnet run --project src/OpenGridiron.Cli -c Release --no-build -- contact-verify $lineBattle
    if ($LASTEXITCODE -ne 0) { throw 'Line-battle replay verification failed.' }

    & $GodotExe --headless --path src/OpenGridiron.Client -- --contact --contact-check
    if ($LASTEXITCODE -ne 0) { throw 'Godot contact check failed.' }

    Write-Host 'OPENGRIDIRON_CONTACT_OK'
    Write-Host "Contact replay evidence: $stage"
}
finally {
    Pop-Location
}
