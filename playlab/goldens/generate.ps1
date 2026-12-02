# SPDX-License-Identifier: Apache-2.0
param(
    [string]$Out = 'playlab/goldens/out'
)

$ErrorActionPreference = 'Stop'
Push-Location (Join-Path $PSScriptRoot '../..')
try {
    $head = git rev-parse --verify HEAD
    if ($LASTEXITCODE -ne 0) { throw 'Could not resolve Git HEAD.' }
    $dirty = git status --porcelain -- src content tests 'playlab/goldens/corpus*.json' Directory.Build.props Directory.Packages.props global.json
    if ($LASTEXITCODE -ne 0) { throw 'Could not check golden source paths.' }
    if ($dirty) { throw ('Golden source paths must be committed before generation.' + [Environment]::NewLine + ($dirty -join [Environment]::NewLine)) }

    dotnet run --configuration Release --project src/OpenGridiron.Cli -- golden --corpus playlab/goldens/corpus.v2.json --out $Out --source-commit $head --tree-clean
    if ($LASTEXITCODE -ne 0) { throw "Golden generation failed with exit code $LASTEXITCODE." }
}
finally {
    Pop-Location
}
