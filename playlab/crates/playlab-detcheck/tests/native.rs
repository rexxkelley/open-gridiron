// SPDX-License-Identifier: Apache-2.0
//! Native side of the determinism check. Pins the hashes (so debug, release and any future
//! toolchain/libm change are caught here) and writes them for `tools/detcheck.mjs`.

use playlab_core::detcheck::SEEDS;
use playlab_detcheck::detcheck;

// First recorded on x86_64-pc-windows-msvc (debug); detcheck.ps1 checks release and wasm32 match.
// A change here means the workload, the toolchain or libm changed results: treat it as a review item.
const PINNED: [u64; SEEDS.len()] = [
    0xbfeef3fa5a438bc0,
    0x89ad0cf3d8727922,
    0x535ea6b9c43ebb9d,
    0x5953b5d5d8ca6055,
    0x4ba5958d4353a32f,
];

#[test]
fn native_hashes_are_pinned_and_exported() {
    let hashes: Vec<u64> = SEEDS.iter().map(|&s| detcheck(s)).collect();

    let rows: Vec<String> = SEEDS
        .iter()
        .zip(&hashes)
        .map(|(s, h)| format!("  {{ \"seed\": \"{s}\", \"hash\": \"{h:016x}\" }}"))
        .collect();
    let path = std::path::Path::new(env!("CARGO_TARGET_TMPDIR")).join("detcheck-native.json");
    std::fs::write(&path, format!("[\n{}\n]\n", rows.join(",\n"))).unwrap();
    println!("wrote {}", path.display());

    for (i, h) in hashes.iter().enumerate() {
        assert_eq!(*h, PINNED[i], "seed {} hash {h:#018x}", SEEDS[i]);
    }
}
