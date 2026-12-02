// SPDX-License-Identifier: Apache-2.0
//! Native side of the determinism check. Pins the digests (so debug, release and any future
//! toolchain/libm change are caught here) and writes the canonical bytes plus the op-index table
//! for `tools/detcheck.mjs`, which diffs them byte for byte against wasm32 (D-040).

use playlab_core::detcheck::{SEEDS, fnv1a64, workload};
use playlab_detcheck::{detcheck, detcheck_bytes};

// Digests of the seeded section only, first recorded on x86_64-pc-windows-msvc (debug) in P1-B.
// They still hold after the edge rows were appended, proving the seeded bytes did not change.
const PINNED_SEEDED: [u64; SEEDS.len()] = [
    0xbfeef3fa5a438bc0,
    0x89ad0cf3d8727922,
    0x535ea6b9c43ebb9d,
    0x5953b5d5d8ca6055,
    0x4ba5958d4353a32f,
];

// Digests of the full buffer (seeded + edge + NaN/±Inf + ball rows), re-pinned in P2-4 when the
// NaN/±Inf `min_cs`/`max_cs`/`clamp_cs` rows and the ball-step scenarios were appended (D-060).
// P1-E values, over seeded + edge rows only: 2a4de7df0f807f19, b81b2972faf003f7,
// fa44942f8784db8c, d65a541b57a305f4, 450d8135481c302a. A change here means the workload, the
// toolchain or libm changed results: treat it as a review item.
const PINNED: [u64; SEEDS.len()] = [
    0x14842e30f410a335,
    0x9644212c40f204b3,
    0x47e260e13f2fb7b4,
    0x5bda8b9fdac58f1c,
    0xfe6994bd05e2e2b2,
];

#[test]
fn native_bytes_are_pinned_and_exported() {
    let dir = std::path::Path::new(env!("CARGO_TARGET_TMPDIR"));
    let first = workload(SEEDS[0]);
    let mut rows = Vec::new();
    let mut failures = Vec::new();
    for (i, &seed) in SEEDS.iter().enumerate() {
        let wl = workload(seed);
        assert_eq!(wl.ops, first.ops, "op table differs for seed {seed}");
        assert_eq!(detcheck_bytes(seed), wl.bytes.len());

        let bin = format!("detcheck-native-{seed}.bin");
        std::fs::write(dir.join(&bin), &wl.bytes).unwrap();
        let hash = detcheck(seed);
        rows.push(format!(
            "    {{ \"seed\": \"{seed}\", \"hash\": \"{hash:016x}\", \"bin\": \"{bin}\", \"len\": {} }}",
            wl.bytes.len()
        ));

        let seeded = fnv1a64(&wl.bytes[..wl.seeded_len]);
        if seeded != PINNED_SEEDED[i] {
            failures.push(format!("seed {seed} seeded digest {seeded:#018x}"));
        }
        if hash != PINNED[i] {
            failures.push(format!("seed {seed} full digest {hash:#018x}"));
        }
    }

    let ops: Vec<String> = first
        .ops
        .iter()
        .map(|op| format!("[{},{},\"{}\"]", op.offset, op.row, op.label))
        .collect();
    let path = dir.join("detcheck-native.json");
    std::fs::write(
        &path,
        format!(
            "{{\n  \"seeds\": [\n{}\n  ],\n  \"ops\": [{}]\n}}\n",
            rows.join(",\n"),
            ops.join(",")
        ),
    )
    .unwrap();
    println!("wrote {}", path.display());

    assert!(failures.is_empty(), "pinned digest mismatch: {failures:#?}");
}
