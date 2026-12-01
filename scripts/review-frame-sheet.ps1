#Requires -Version 5.1
# Builds a 6x4 contact sheet (and an audio level readout) from a review capture movie. Needs ffmpeg.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Movie,
    [string]$Output,
    [int]$Columns = 6,
    [int]$Rows = 4,
    [int]$Width = 320
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$ffmpeg = Get-Command ffmpeg -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source
if (-not $ffmpeg) {
    $ffmpeg = Get-ChildItem (Join-Path $env:LOCALAPPDATA "Microsoft/WinGet/Packages") -Recurse -Filter ffmpeg.exe `
        -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty FullName
}
if (-not $ffmpeg) {
    throw "ffmpeg not found on PATH or in the WinGet packages folder (install: winget install Gyan.FFmpeg)."
}

$Movie = (Resolve-Path -LiteralPath $Movie).Path
if (-not $Output) { $Output = [System.IO.Path]::ChangeExtension($Movie, ".sheet.png") }

# Sample evenly across the clip so the sheet spans the whole run whatever its length.
# ffmpeg writes progress to stderr; Windows PowerShell 5.1 would treat that as a terminating error.
$ErrorActionPreference = "Continue"
$probe = & $ffmpeg -hide_banner -i $Movie 2>&1 | Out-String
if ($probe -notmatch "Duration: (\d+):(\d+):(\d+\.\d+)") { throw "Could not read the movie duration." }
$seconds = [int]$Matches[1] * 3600 + [int]$Matches[2] * 60 + [double]$Matches[3]
$tiles = $Columns * $Rows
$rate = ($tiles / $seconds).ToString("0.######", [System.Globalization.CultureInfo]::InvariantCulture)

& $ffmpeg -hide_banner -loglevel error -y -i $Movie -an `
    -vf "fps=$rate,scale=${Width}:-1,tile=${Columns}x${Rows}" -frames:v 1 $Output
if ($LASTEXITCODE -ne 0) { throw "ffmpeg failed to build the frame sheet." }
Write-Host "FRAME_SHEET $Output ($tiles tiles over $([math]::Round($seconds,1)) s)"

$volume = & $ffmpeg -hide_banner -i $Movie -vn -af volumedetect -f null NUL 2>&1 | Select-String "mean_volume|max_volume"
$volume | ForEach-Object { Write-Host "AUDIO $($_.Line.Trim())" }
