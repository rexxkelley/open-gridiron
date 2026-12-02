// SPDX-License-Identifier: Apache-2.0
//! wasm32 export of the playlab-core determinism workload (D-029). No wasm-bindgen.
//! The `no_mangle` export below is the only unsafe attribute in the workspace.

/// FNV-1a 64 of the canonical workload bytes for `seed`.
#[unsafe(no_mangle)]
pub extern "C" fn detcheck(seed: u64) -> u64 {
    playlab_core::detcheck::detcheck(seed)
}
