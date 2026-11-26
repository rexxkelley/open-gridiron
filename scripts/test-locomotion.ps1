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
    & ./scripts/test-foundation.ps1 -GodotExe $GodotExe -ResultsDirectory $ResultsDirectory
    if ($LASTEXITCODE -ne 0) { throw 'The M0 regression gate failed.' }

    & $GodotExe --headless --path src/OpenGridiron.Client --import
    if ($LASTEXITCODE -ne 0) { throw 'Godot project import failed.' }

    $synthetic = & $GodotExe --headless --path src/OpenGridiron.Client -- --m1-check --require-rig
    $synthetic | Write-Host
    if ($LASTEXITCODE -ne 0 -or -not ($synthetic -contains 'OPENGRIDIRON_M1_CHECK_OK rig_available=True')) {
        throw 'Godot synthetic locomotion and rig check failed.'
    }

    $stage = Join-Path ([IO.Path]::GetTempPath()) ('opengridiron-m1-' + [guid]::NewGuid().ToString('N'))
    New-Item -Path $stage -ItemType Directory | Out-Null
    $scenarioPath = Join-Path $stage 'locomotion.scenario.json'
    $recording = Join-Path $stage 'locomotion.recording.json'
    $content = Join-Path $repo 'content/base'
    $scenario = Get-Content content/scenarios/m1-practice.json -Raw | ConvertFrom-Json
    $scenario.name = 'm1-cross-host-parity'
    $scenario.ticks = 1680
    $sequence = 0
    # Same fixture inputs as PracticeChecks.LocomotionIntent. Each driver constructs and admits its own commands.
    $scenario.inputs = @(foreach ($tick in 1..$scenario.ticks) {
        if ($tick -gt 120 -and $tick -le 240) { continue }
        $longitudinal = 0
        $lateral = 0
        $sprint = $true
        $keepFacing = $false
        if ($tick -le 120 -or $tick -gt 480) { $longitudinal = 1 }
        elseif ($tick -le 300) { $lateral = 1; $sprint = $false; $keepFacing = $true }
        elseif ($tick -le 360) { $longitudinal = -1; $keepFacing = $true }
        elseif ($tick -le 420) { $lateral = -1 }
        else { $lateral = 1 }
        $sequence++
        [ordered]@{ tick = $tick; player = 1; controller = 1; sequence = $sequence
            longitudinal = $longitudinal; lateral = $lateral; sprint = $sprint; keepFacing = $keepFacing }
    })
    [IO.File]::WriteAllText($scenarioPath, ($scenario | ConvertTo-Json -Depth 8))
    $identity = @('--build-id', 'm1-authored-practice-v1', '--environment-id', 'm1-client-practice-v1')
    dotnet run --project src/OpenGridiron.Cli -c Release --no-build -- record --scenario $scenarioPath --content $content --output $recording @identity
    if ($LASTEXITCODE -ne 0) { throw 'Recording the M1 scenario failed.' }
    dotnet run --project src/OpenGridiron.Cli -c Release --no-build -- verify $recording --content $content @identity
    if ($LASTEXITCODE -ne 0) { throw 'Verifying the M1 scenario failed.' }

    $authored = & $GodotExe --headless --path src/OpenGridiron.Client -- --m1-check --require-rig --content $content
    $authored | Write-Host
    if ($LASTEXITCODE -ne 0 -or -not ($authored -contains 'OPENGRIDIRON_M1_CHECK_OK rig_available=True')) {
        throw 'Godot authored locomotion and rig check failed.'
    }
    $tape = Get-Content -LiteralPath $recording -Raw | ConvertFrom-Json
    $pacedHashes = @(foreach ($line in $authored) {
        if ($line -match '^OPENGRIDIRON_M1_PACING fps=(30|60|120) ticks=1680 rig=(True|False) sha256=([0-9a-f]{64})$') {
            [PSCustomObject]@{ FPS = [int]$Matches[1]; Hash = $Matches[3] }
        }
    })
    if ($pacedHashes.Count -ne 3 -or ($pacedHashes.FPS -join ',') -ne '30,60,120' -or
        @($pacedHashes | Where-Object { $_.Hash -cne $tape.finalHash }).Count -ne 0) {
        throw 'The CLI replay and paced Godot runs committed different final checkpoints.'
    }

    Write-Host "OPENGRIDIRON_LOCOMOTION_OK: 22 players, 1680 ticks, matching CLI and Godot checkpoint at 30, 60 and 120 FPS."
    Write-Host "Replay evidence: $recording"
}
finally {
    Pop-Location
}
