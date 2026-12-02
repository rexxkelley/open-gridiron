// SPDX-License-Identifier: Apache-2.0
//! wasm32 export of the playlab-core determinism workload (D-029, D-040). No wasm-bindgen.
//! The `no_mangle` exports below are the only unsafe attributes in the workspace.

use std::sync::Mutex;

/// Last buffer produced by [`detcheck_bytes`]; Node reads it through [`detcheck_ptr`].
static BYTES: Mutex<Vec<u8>> = Mutex::new(Vec::new());

/// FNV-1a 64 of the canonical workload bytes for `seed` (the pinned summary).
#[unsafe(no_mangle)]
pub extern "C" fn detcheck(seed: u64) -> u64 {
    playlab_core::detcheck::detcheck(seed)
}

/// Runs the workload for `seed`, keeps its canonical bytes and returns their length.
#[unsafe(no_mangle)]
pub extern "C" fn detcheck_bytes(seed: u64) -> usize {
    let bytes = playlab_core::detcheck::canonical_bytes(seed);
    let len = bytes.len();
    *BYTES.lock().unwrap() = bytes;
    len
}

/// Address of the buffer from the last [`detcheck_bytes`] call (valid until the next call).
#[unsafe(no_mangle)]
pub extern "C" fn detcheck_ptr() -> *const u8 {
    BYTES.lock().unwrap().as_ptr()
}
