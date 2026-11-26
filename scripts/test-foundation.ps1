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

$stage = Join-Path ([IO.Path]::GetTempPath()) ('opengridiron-foundation-' + [guid]::NewGuid().ToString('N'))
New-Item -Path $stage -ItemType Directory | Out-Null

Push-Location $repo
try {
    dotnet restore OpenGridiron.sln --locked-mode
    if ($LASTEXITCODE -ne 0) { throw 'Locked restore failed.' }
    & ./scripts/test.ps1 -Configuration Release -NoRestore -GodotExe $GodotExe -ResultsDirectory $ResultsDirectory
    if ($LASTEXITCODE -ne 0) { throw "Build, tests or bootstrap smoke failed with exit code $LASTEXITCODE." }

    $recording = Join-Path $stage 'base-pack.recording.json'
    $content = Join-Path $repo 'content/base'
    $identity = @('--build-id', 'm0-09-content-fixture-v1', '--environment-id', 'm0-09-content-parity-v1')
    dotnet run --project src/OpenGridiron.Cli -c Release --no-build -- record --scenario content/scenarios/m0-09-base.json --content $content --output $recording @identity
    if ($LASTEXITCODE -ne 0) { throw 'Recording the content scenario failed.' }
    dotnet run --project src/OpenGridiron.Cli -c Release --no-build -- verify $recording --content $content @identity
    if ($LASTEXITCODE -ne 0) { throw 'Verifying the content scenario failed.' }

    $practice = & $GodotExe --headless --path src/OpenGridiron.Client -- --practice-check --content $content
    $practice | Write-Host
    if ($LASTEXITCODE -ne 0 -or -not ($practice -contains 'OPENGRIDIRON_PRACTICE_CHECK_OK')) {
        throw 'Godot content practice check failed.'
    }

    $track = Get-Content -LiteralPath $recording -Raw | ConvertFrom-Json
    $cliHashes = @($track.initialHash) + @($track.ticks | ForEach-Object hash)
    $nextTick = 0
    $godotHashes = @(foreach ($line in $practice) {
        if ($line -match '^OPENGRIDIRON_PRACTICE_HASH tick=(\d+) sha256=([0-9a-f]{64}) ') {
            if ([int]$Matches[1] -ne $nextTick) { throw 'Godot checkpoint output is out of order.' }
            $Matches[2]
            $nextTick++
        }
    })
    if ($cliHashes.Count -ne 4 -or $godotHashes.Count -ne 4 -or
        ($cliHashes -join ',') -cne ($godotHashes -join ',')) {
        throw 'CLI and Godot committed different canonical states.'
    }

    Write-Host "OPENGRIDIRON_FOUNDATION_OK: 22 players, matching hashes at ticks 0 through 3."
    Write-Host "Replay evidence: $recording"
}
finally {
    Pop-Location
}
