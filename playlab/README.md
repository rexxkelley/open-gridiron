# PlayLab (Rust)

A deterministic Rust port of the OpenGridiron simulation. It is Apache-2.0; see `NOTICE`. Nothing in the C# solution or the Godot client references this directory (D-024).

| Crate | What it is |
|---|---|
| `crates/playlab-core` | A `no_std` sim core. Its only dependency is `libm`. Modules: `rng` (SplitMix64), `num` (math), `detcheck` (determinism workload). |
| `crates/playlab-cli` | Developer CLI. `rng-vectors` verifies core against the C# Tier-1 vectors. |
| `crates/playlab-detcheck` | A wasm32 `cdylib` that exports `detcheck(seed: u64) -> u64`. It does not use wasm-bindgen. CI uses it. |

## Build and test

The toolchain is pinned to Rust `1.96.0` in `rust-toolchain.toml`, with the `wasm32-unknown-unknown` target. Run from `playlab/`:

```sh
cargo fmt --check
cargo clippy --workspace --all-targets -- -D warnings
cargo test --workspace
cargo build --release -p playlab-detcheck --target wasm32-unknown-unknown
```

If 1.96.0 is installed under a different name, such as `stable`, set `RUSTUP_TOOLCHAIN=stable` instead of letting rustup download a new copy.

## Determinism check (D-029)

```powershell
pwsh playlab/tools/detcheck.ps1   # or: powershell -File playlab/tools/detcheck.ps1
```

The script does three things:
1. Runs the native release test, which asserts the pinned hashes and writes `target/tmp/detcheck-native.json`.
2. Builds the wasm32 module.
3. Runs `tools/detcheck.mjs` under Node 24, which compares every seed.

It exits non-zero on any build failure or mismatch.

The workload, `playlab_core::detcheck`, works like this:
- It makes 10,000 SplitMix64 draws and runs every `num` function, along with Vec2/Vec3 math.
- It writes each result into a byte buffer as little-endian raw bits. NaN is canonicalized, because wasm leaves NaN payloads unspecified.
- It hashes the buffer with FNV-1a 64.

## C# vector check

```sh
cargo run -p playlab-cli -- rng-vectors ../playlab/goldens/vectors/splitmix64.json
```

The command expects this schema. Each list is the sequence from a fresh `SplitMix64(seed)`:

```json
{ "cases": [ { "seed": "0x0",
               "draws": ["0xE220A8397B1DCDAF", "..."],
               "unitIntervals": [0.8833108082136426],
               "unitIntervalsBits": ["3fec4415072f63b9"] } ] }
```

Value formats:
- A u64 may be a JSON integer, a decimal string or a `0x` hex string.
- `unitIntervals` and `unitIntervalsBits` are each optional, and are compared bit-exactly.

The command exits with 0 when everything matches, 1 on a mismatch, and 2 on a usage error.

## Rules for core

These are enforced by `#![no_std]`, `#![forbid(unsafe_code)]` and `clippy.toml`:

- **No std float math.** `sin`, `cos`, `tan`, `atan2`, `acos`, `exp`, `powf`, `ln` and `sqrt` are banned on `f32`/`f64`. Use `playlab_core::num`, which wraps the pinned `libm`.
- **No `mul_add`.** Fusing changes the rounding. The one deliberate FMA is `num::Vec*::lerp`, which uses `libm::fmaf` because .NET 10 x64 `Vector3.Lerp` fuses; it is marked GOLDEN-PENDING.
- **No `HashMap`/`HashSet`.** Their iteration order is nondeterministic. Use `BTreeMap` or `Vec`.
- **No unsafe.** The only exception is the `#[unsafe(no_mangle)]` export in `playlab-detcheck`.
- **No `target-cpu=native` or target features, ever.**
- **No global or thread-local state.** RNG draws take a `DrawSite` and an optional caller-supplied recorder.
- **Match C# semantics.** Use `num::{min_cs, max_cs, clamp_cs, round_ties_even, canon_zero}`, not Rust's `min`/`max`/`clamp`/`round`, wherever the port mirrors C#.
