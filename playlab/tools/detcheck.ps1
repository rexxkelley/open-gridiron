# SPDX-License-Identifier: Apache-2.0
# Builds the determinism probe natively and for wasm32-unknown-unknown (both release), then
# compares the canonical bytes under Node. Exits non-zero on any build failure or mismatch (D-029).
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    # Native: pinned-digest test, which also writes target/tmp/detcheck-native.json + per-seed .bin.
    cargo test --release -p playlab-detcheck --test native
    if ($LASTEXITCODE -ne 0) { throw "native detcheck test failed ($LASTEXITCODE)" }

    cargo build --release -p playlab-detcheck --target wasm32-unknown-unknown
    if ($LASTEXITCODE -ne 0) { throw "wasm32 build failed ($LASTEXITCODE)" }

    node (Join-Path $PSScriptRoot 'detcheck.mjs') `
        'target/wasm32-unknown-unknown/release/playlab_detcheck.wasm' `
        'target/tmp/detcheck-native.json'
    if ($LASTEXITCODE -ne 0) { throw "native/wasm detcheck mismatch ($LASTEXITCODE)" }
}
catch {
    Write-Error $_ -ErrorAction Continue
    exit 1
}
finally {
    Pop-Location
}
exit 0
