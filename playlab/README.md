# PlayLab (Rust)

A deterministic Rust port of the OpenGridiron simulation. It is Apache-2.0; see `NOTICE`. Nothing in the C# solution or the Godot client references this directory (D-024).

| Crate | What it is |
|---|---|
| `crates/playlab-core` | A `no_std` + `alloc` sim core. Default dependencies: `libm`, `serde`, `serde_json` (`alloc`, `float_roundtrip`). Optional non-default `ts` (`ts-rs`) and `json-schema` (`schemars`) features generate bindings without pulling `std` into default/wasm32 builds. Modules: `rng` (SplitMix64), `num` (math), `detcheck` (determinism workload), `ruleset` (`Ruleset`, `Situation`, `FieldZone`), `schema` (v1 playbook loader, canonical serializer, migrator diagnostics). |
| `crates/playlab-cli` | Developer CLI. `rng-vectors`, `numerics-vectors` and `libm-vectors` check core against the C# Tier-1 vectors; `validate-plays <dir>` validates schema-v1 plays and prints the playable subset and migrator counts; `generate-schemas <out-dir>` emits TypeScript (`<out-dir>/ts/`) and JSON Schemas (`<out-dir>/json/`). |
| `crates/playlab-detcheck` | A wasm32 `cdylib` that exports `detcheck_bytes(seed: u64) -> usize`, `detcheck_ptr() -> *const u8` and the digest `detcheck(seed: u64) -> u64`. It does not use wasm-bindgen. CI uses it. |

## Build and test

The toolchain is pinned to Rust `1.96.0` in `rust-toolchain.toml`, with the `wasm32-unknown-unknown` target. Run from `playlab/`:

```sh
cargo fmt --check
cargo clippy --workspace --all-targets -- -D warnings
cargo clippy -p playlab-core --all-targets --features ts,json-schema -- -D warnings
cargo test --workspace
cargo build -p playlab-core --target wasm32-unknown-unknown
cargo build --release -p playlab-detcheck --target wasm32-unknown-unknown
cargo run -p playlab-cli -- validate-plays ../content/base/plays
cargo run -p playlab-cli -- generate-schemas schema
```

If 1.96.0 is installed under a different name, such as `stable`, set `RUSTUP_TOOLCHAIN=stable` instead of letting rustup download a new copy.

## Determinism check (D-029)

```powershell
pwsh playlab/tools/detcheck.ps1   # or: powershell -File playlab/tools/detcheck.ps1
```

The script does three things:
1. Runs the native release test. It asserts the pinned digests and writes `target/tmp/detcheck-native.json` (seeds, digests and the op-index table) plus one `detcheck-native-<seed>.bin` per seed.
2. Builds the wasm32 module.
3. Runs `tools/detcheck.mjs` under Node 24. For every seed it calls `detcheck_bytes`, copies the buffer out of wasm memory and compares it byte for byte with the native `.bin` (D-040). On a mismatch it prints the first differing byte offset, the op index, its row and label, and both ops' bytes.

It exits non-zero on any build failure or mismatch.

The workload, `playlab_core::detcheck`, works like this:
- **Seeded rows:** 10,000 SplitMix64 draws drive every `num` function, along with Vec2/Vec3 math.
- **Edge rows** (fixed, appended): ±0, subnormals, the normal boundary, huge and tiny magnitudes through every scalar function (including f32 `clamp_cs`); zero, negative-zero, subnormal, tiny, huge and mixed vectors through dot, length, distance and normalize (zero-length normalize included); and `lerp` at t = 0, -0, 1, 0.5, -1, 2, a subnormal and the largest value below 1.
- Each result is one op, written as little-endian raw bits. NaN is canonicalized, because wasm leaves NaN payloads unspecified. `Workload::ops` records each op's byte offset, row and label.
- Two FNV-1a 64 digests are pinned: one over the seeded rows (unchanged since P1-B) and one over the whole buffer.

## C# vector checks

```sh
cargo run -p playlab-cli -- rng-vectors goldens/vectors/splitmix64.json
cargo run -p playlab-cli -- numerics-vectors goldens/vectors/numerics.json
cargo run -p playlab-cli -- libm-vectors goldens/vectors/libm.json
```

`rng-vectors` expects this schema. Each list is the sequence from a fresh `SplitMix64(seed)`:

```json
{ "cases": [ { "seed": "0x0",
               "draws": ["0xE220A8397B1DCDAF"],
               "finalState": "0x9E3779B97F4A7C15",
               "unitIntervals": [0.8833108082136426],
               "unitIntervalsBits": ["3fec4415072f63b9"] } ] }
```

Rules:
- A u64 may be a JSON integer, a decimal string or a `0x` hex string.
- `draws` must be non-empty. `finalState` is required and must equal the state after the draws.
- `unitIntervals` and `unitIntervalsBits` are each optional. When present they must have as many entries as `draws`, and they are compared bit-exactly.

`numerics-vectors` checks every `Vec2`/`Vec3` op that core implements (length, length squared, dot, distance, normalize, lerp) bit-exactly against the `vector2`/`vector3` results of each case. Ops that core does not implement (clamp, quaternions, rotation matrices, the lerp candidate summary) are listed as skipped.

`libm-vectors` is informational (D-047). For each function and width, it reports the row count, bit-exact matches, and the max and mean ULP difference between `num` (libm) and .NET. NaN-vs-number disagreements are counted separately as `nanMismatch`. It exits 0 unless the file is malformed.

The commands exit with 0 when everything matches, 1 on a mismatch or a malformed file, and 2 on a usage error.

## Rules for core

These are enforced by `#![no_std]`, `#![forbid(unsafe_code)]` and `clippy.toml`:

- **No std float math.** `sin`, `cos`, `tan`, `atan2`, `acos`, `exp`, `powf`, `ln` and `sqrt` are banned on `f32`/`f64`. Use `playlab_core::num`, which wraps the pinned `libm`.
- **No C#-divergent float methods (D-047).** `min`, `max`, `clamp`, `round` and `powi` are banned on `f32`/`f64`. Use `num::{min_cs, max_cs, clamp_cs, round_ties_even, pow}` and their `f` variants.
- **No `mul_add`.** Fusing changes the rounding. The one deliberate FMA is `num::Vec*::lerp`, which uses `libm::fmaf` because .NET 10 x64 `Vector2.Lerp` and `Vector3.Lerp` fuse (confirmed by `numerics-vectors`).
- **No `HashMap`/`HashSet`.** Their iteration order is nondeterministic. Use `BTreeMap` or `Vec`.
- **No unsafe.** The only exceptions are the `#[unsafe(no_mangle)]` exports in `playlab-detcheck`.
- **No `target-cpu=native` or target features, ever.**
- **No global or thread-local state.** RNG draws take a `DrawSite` and an optional caller-supplied recorder.
- **Match C# semantics.** Use `num::{min_cs, max_cs, clamp_cs, round_ties_even, canon_zero}`, not Rust's `min`/`max`/`clamp`/`round`, wherever the port mirrors C#.
