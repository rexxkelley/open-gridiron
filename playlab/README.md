# PlayLab (Rust)

> **Deprecated.** The authoritative engine for PlayLab and the game is [OpenGridiron.Simulation](../src/OpenGridiron.Simulation). The Rust workspace and its golden tooling remain available to reproduce historical results. The [Coverage v2 port](../docs/coverage-v2.md#10-c-engine) and [D-082](../docs/decisions.md) describe the current direction.

A deterministic Rust port of the OpenGridiron simulation. It is Apache-2.0; see `NOTICE`. Nothing in the C# solution or the Godot client references this directory (D-024).

| Crate | What it is |
|---|---|
| `crates/playlab-core` | A `no_std` + `alloc` sim core. Default dependencies: `libm`, `serde`, `serde_json` (`alloc`, `float_roundtrip`). Optional non-default `ts` (`ts-rs`) and `json-schema` (`schemars`) features generate bindings without pulling `std` into default/wasm32 builds. Modules: `rng` (SplitMix64, C#-aligned `DrawSite`), `num` (math, `Vec2`/`Vec3`, `Quaternion`), `math` (injectable transcendental source: `LibmMath`, `TapeMath`), `detcheck` (determinism workload), `ruleset` (`Ruleset`, `Situation`, `FieldZone`), `schema` (v1 playbook loader, canonical serializer, migrator diagnostics), `kernel` (player state), `locomotion` (`PlayerLocomotion` port), `ball` (`FootballPhysics` port). |
| `crates/playlab-cli` | Developer CLI. `rng-vectors`, `numerics-vectors`, `libm-vectors`, `locomotion-vectors` and `ball-vectors` check core against the C# Tier-1 vectors; `draw-sites <trace.json.gz>` maps every C# trace draw site onto `rng::DrawSite`; `replay-stages <manifest.v5.json | trace.json.gz>` replays the locomotion, ball and pass-release stages of v5 traces against their math tape (P2-6, P2-10); `validate-plays <dir>` validates schema-v1 plays and prints the playable subset and migrator counts; `generate-schemas <out-dir>` emits TypeScript (`<out-dir>/ts/`) and JSON Schemas (`<out-dir>/json/`). |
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
- **NaN/±Inf rows** (fixed, appended in P2-4, D-060): all 36 ordered pairs of `{NaN, +Inf, -Inf, 1, -0, 0}` through `min_cs`/`max_cs` and all 42 non-panicking `(value, min, max)` cases through `clamp_cs`, in both f64 and f32, matching the documented .NET `Math`/`MathF` semantics.
- **Ball rows** (fixed, appended in P2-4, D-060): five fixed `ball::step` scenarios covering spiral flight (60 Hz and 30 Hz residual substep), ground bounce, roll, settling, in-flight wall contact, rolling wall contact and out-of-bounds start clamping.
- Each result is one op, written as little-endian raw bits. NaN is canonicalized, because wasm leaves NaN payloads unspecified. `Workload::ops` records each op's byte offset, row and label.
- Two FNV-1a 64 digests are pinned in `crates/playlab-detcheck/tests/native.rs`: one over the seeded rows (`PINNED_SEEDED`, unchanged since P1-B) and one over the whole buffer (`PINNED`). The full-buffer digests were re-pinned in P2-4 (D-060) because the NaN/±Inf and ball-step rows were appended to the workload (expanding each seed from the P1-E buffer to 644,572 bytes / 120,306 ops); no earlier ops changed.

## C# vector checks

```sh
cargo run -p playlab-cli -- rng-vectors goldens/vectors/splitmix64.json
cargo run -p playlab-cli -- numerics-vectors goldens/vectors/numerics.json
cargo run -p playlab-cli -- libm-vectors goldens/vectors/libm.json
cargo run -p playlab-cli -- locomotion-vectors goldens/vectors/locomotion.json
cargo run -p playlab-cli -- ball-vectors goldens/vectors/ball.json
cargo run -p playlab-cli -- draw-sites <trace.json.gz>
cargo run --release -p playlab-cli -- replay-stages goldens/out/manifest.v5.json [--stage locomotion|ball|release|all]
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

`numerics-vectors` checks `Vec2` (`length`, `lengthSquared`, `dot`, `distance`, `normalize`, `lerp`, `clamp` — 87/87 each), `Vec3` (`length`, `lengthSquared`, `dot`, `distance`, `normalize`, `lerp` — 87/87 each) and `Quaternion` (`createFromAxisAngle`, `multiply`, `normalize` — 6/6 each; `fromRotationMatrix` — 5/5) bit-exactly against `numerics.json`. Ops that core does not implement (`Vec3.clamp`, which the sim never calls, and the `vector3Lerp` candidate summary) are listed as skipped.

`libm-vectors` is informational (D-047). For each function and width, it reports the row count, bit-exact matches, and the max and mean ULP difference between `num` (libm) and .NET. NaN-vs-number disagreements are counted separately as `nanMismatch`. It exits 0 unless the file is malformed.

`locomotion-vectors` runs `locomotion::advance` on each C# `PlayerLocomotion.Advance` case. It reports the branch-set agreement (and whether the ordered branch sequences agree), then the exact-bit matches, max absolute error and max ULP error for position x/y, velocity x/y and heading. It fails on any branch-set mismatch, a position or velocity error above `1e-5`, or a heading error above `1e-9` rad.

`ball-vectors` runs `ball::step` on each C# `FootballPhysics.Step` case (`table.steps`) and `ball::predict_position` on each `PredictPosition` case (`table.predictions`). It checks phase and contact-kind agreement (`groundContact`, `outOfBounds`) and reports per-field exact-bit matches, max absolute error and max ULP error. It fails on a phase or contact-kind mismatch, a position error above `1e-5` m (`position`, `sweepStart`, `sweepEnd`, `prediction`) or a velocity error above `1e-4` m/s (`velocity`); orientation, angular velocity and `sweepSeconds` are reported without a gate.

`draw-sites` reads a C# golden trace (`.json.gz` or plain `.json`), validates every `ticks[].draws[]` entry (`site`, `actor` as `i32`, `value` as `u64`), maps each site name onto `rng::DrawSite` (which mirrors the C# `DrawSite` enum one-to-one in names and discriminants, D-060) and fails on any unknown site name.

The commands exit with 0 when everything matches, 1 on a mismatch or a malformed file, and 2 on a usage error.

## Kernel and locomotion (P2-2)

- **`kernel`** is a fixed-capacity struct-of-arrays for up to 22 players. It holds the entity/player/team IDs, the f32 position and velocity, the f64 heading and the f32 `PhysicalProperties`. Construction validates the same things the C# `PlayerSnapshot` and `PlayerPhysicalProperties` constructors and `ValidateInitialPlayer` do. Slots are sorted by player ID, and the ascending-entity-ID step order is computed once (`MatchRunner._entityOrder`, stable). The tick is an `i64` with a checked increment. `step` re-admits every `MoveIntent` with C#'s rules: a non-finite axis is rejected, each axis is clamped to [-1, 1], and -0 becomes +0. On any error `step` changes nothing. The step is `(f32)(1.0 / rate)`. Carrier burst is not wired into `step` yet; it comes from play state. **Nothing allocates after construction.** `tests/kernel_alloc.rs` installs a counting `#[global_allocator]`, steps 22 moving players for 600 ticks and asserts zero allocations. That test is the only `unsafe` code outside `playlab-detcheck`.
- **`locomotion`** ports `PlayerLocomotion.Advance` and `VelocityChange` with the C# constant names, expression shapes and widths. Pose math is f32 `Vec2`, and heading math is f64: `(float)Math.Cos(heading)`, `Math.Atan2` on widened floats, and `Math.Clamp(double offset, -turn, turn)`. It mirrors `MathF.Max`/`Min` and `Math.Clamp` through `num`. `normalize_heading_radians` uses `libm::fmod` (C# double `%`). The observer (`Option<&mut dyn FnMut(LocomotionBranch)>`) emits the same branches in the same order as C#. `PredicateMargins` is not ported.
- **`num::Vec2::clamp`** follows .NET 10 `Vector2.Clamp`, which is `Vector128.Clamp` = `Min(Max(value, min), max)` per component (dotnet/runtime release/10.0, `Vector128.cs`). It has no min <= max check and uses IEEE 754:2019 max/min. It is checked bit-exact on all `numerics.json` clamp rows by `numerics-vectors`. `Vec2` operators are component-wise, and `/` is a true division, not a multiply by the reciprocal.

Measured against `goldens/vectors/locomotion.json` (`dotnet-10.0.3-win-x64`, 200 cases):

```
locomotion-vectors OK: 200 cases; branch sets equal 200/200 (sequence-equal 200/200)
  position.x  exact 200/200  max |err| 0.000e0  max ulp 0
  position.y  exact 200/200  max |err| 0.000e0  max ulp 0
  velocity.x  exact 200/200  max |err| 0.000e0  max ulp 0
  velocity.y  exact 200/200  max |err| 0.000e0  max ulp 0
  heading     exact 198/200  max |err| 4.441e-16  max ulp 1  inexact: sweep-58, sweep-162
```

Both heading differences are `TurnReached` cases, where the new heading is the `atan2` of the stick direction. They are the 1-ULP `libm::atan2` vs UCRT gap from D-050. In both, the f32 `cos`/`sin` facing still rounds to the same value, so position and velocity are bit-exact. This holds for one tick only; free-running drift over many ticks is a Tier-2 question.

## Ball flight physics (P2-3)

- **`ball`** ports `FootballPhysics` (`step`, `advance_flight`, `try_find_contact`, `plane_contact_seconds`, `position_at`, `bounce`, `roll` with boundary clip, `rotate`, `align`, `predict_position` and `predict_landing`) using plain value structs (`BallSnapshot`, `BallStep`, `FootballProperties`) with zero allocation. All arithmetic is f32 with the C# expression shapes: the canonical `1/120 s` substep (`remaining -= substep`, preserving residual substeps at non-60 Hz tick rates) and implicit midpoint integration with two refinements and quadratic drag. Invalid inputs return `BallError` without computing.
- **`num::Quaternion` and `Vec3::cross`** follow .NET 10 `System.Numerics` (`dotnet/runtime release/10.0`, `Quaternion.cs` and `Vector3.cs`): `from_axis_angle`, `from_rotation_matrix`, Hamilton product `*`, `normalize`, `conjugate` and `transform`. Every `quaternions` and `rotations` row in `numerics.json` is verified bit-exact by `numerics-vectors`.

Measured against `goldens/vectors/ball.json` (`dotnet-10.0.3-win-x64`, 11 steps, 4 predictions):

```
ball-vectors OK: 11 steps, 4 predictions; phase + contact kind equal 11/11
  position        exact  33/33  max |err| 0.000e0  max ulp 0
  velocity        exact  33/33  max |err| 0.000e0  max ulp 0
  orientation     exact  44/44  max |err| 0.000e0  max ulp 0  (not gated)
  angularVelocity exact  33/33  max |err| 0.000e0  max ulp 0  (not gated)
  sweepStart      exact  33/33  max |err| 0.000e0  max ulp 0
  sweepEnd        exact  33/33  max |err| 0.000e0  max ulp 0
  sweepSeconds    exact  11/11  max |err| 0.000e0  max ulp 0  (not gated)
  prediction      exact  12/12  max |err| 0.000e0  max ulp 0
```

## Math source injection (P2-5, D-069)

Every transcendental in the play path comes from a generic `M: math::Math` argument: `locomotion::advance`, `Kernel::step`, `ball::step` (and its private `roll`/`rotate`) and `Quaternion::from_axis_angle`. `ball::predict_position`, `predict_landing` and `align` use only `sqrt`, which is correctly rounded and not taped.

- **`LibmMath`** is the production source. It is zero-sized (a compile-time assert), and each method is an `#[inline(always)]` call to the `num` wrapper, so the generic monomorphizes to the same direct `libm` calls as before, with no `dyn` and no allocation. Production and detcheck pass `&mut LibmMath`. `kernel_alloc` still passes, and the detcheck digests did not change. A release timing of 20,000 ticks of 22 players plus a ball (best of 15, native x64) gave 47.1 ms before and 47.2 ms after, with identical results.
- **`TapeMath<'a>`** replays a borrowed `&[TapeEntry]` with a cursor. Each call is checked bit for bit against the next entry's fn id, width and args, and the recorded result is returned. On a mismatch it records the **first** `Divergence { index, expected, actual }` and still returns the recorded result, so the harness can report instead of panicking. Past the end of the tape it records a divergence with `expected: None` and falls back to libm. A clean replay ends with `divergence() == None` and `cursor() == tape.len()`.

Tape wire format (the C# `SimMath` tape, P1-H, must use the same ids):

| `MathFn` (`u8`) | 0 | 1 | 2 | 3 | 4 | 5 | 6 | 7 | 8 |
|---|---|---|---|---|---|---|---|---|---|
| fn | `Sin` | `Cos` | `Tan` | `Atan2` | `Acos` | `Asin` | `Exp` | `Pow` | `Log` |

- **Width** (`u8`): `f32` (`MathF`) = 0, `f64` (`Math`) = 1.
- **Args** are raw IEEE bits, with an `f32` zero-extended to 64 bits. A unary function's second arg is 0. `Atan2` is `(y, x)` and `Pow` is `(x, y)`.
- **Result** uses the same bit encoding as the args.

Entries are in call order. Locomotion calls `atan2` (unless `keep_facing`), then `cos`, then `sin`, all f64. `from_axis_angle` calls `sinf` and then `cosf` for `float.SinCos`.

## Stage replay of v5 traces (P2-6, P2-10, D-071, D-072, D-075a)

`replay-stages` takes a v5 manifest (each case is read from `<dir>/<generation>/<file>`) or a single trace (`.json.gz` or `.json`). It replays the stages Rust has ported, each in isolation from the recorded inputs, using `TapeMath` over only that stage's `math[]` rows. Each tick is checked independently from committed trace state, so a divergence does not cascade.

- **Locomotion (stage 1).** For every tick, `locomotion::advance` runs per player in ascending entity order. Inputs are the previous committed `state.players` (`initial` for tick 1), the tick's `plannedIntents[].move` and `resolved.ratings.physicals`. The step is `(f32)(1.0 / tickRateHz)` and the bounds are `resolved.practiceHalfExtents`. Every field of `proposedPlayers` must be bit-exact: IDs, position and velocity x/y/z, and heading.
  - **Carrier stamina gate.** `plannedIntents` is captured *before* `MatchRunner`'s carrier stamina gate, so the harness reproduces the gate from the previous state:
    - the carrier is the owner (1..=11) of a `Possessed` ball;
    - it is rested when `latent.contact.stamina[slot] >= 0.2` (a null array counts as 1);
    - a tired carrier loses `sprint`;
    - burst is `commanded && rested`.
  - **Gate coverage.** No v4 case exercises the gate or burst: there are no tired-carrier ticks and no commanded rows. The synthetic test covers it.
- **Ball (stage 3, `FootballPhysics.Step`).** When the previous `state.ball` is `InFlight`, `Loose` or `Grounded`, `ball::step` runs once, mirroring `ContactRuntime.AdvanceFlight`/`AdvanceLoose`. The bounds are the full-field end line and sideline from `metadata.configuration.field`, and `dt` is `1f / tickRateHz`.
  - **Comparison.** Every step is compared bit-exactly with `tick.steppedBall`, `Step`'s output before catch, deflection or dead-ball rules rewrite it (D-075a). There are no tape-only ticks. A `steppedBall` without a stepping phase, or a stepping phase without one, is a divergence.
- **Release (stage 2 span `tick.releaseMath`).** On each tick where a pass launched, `passing_runtime::release` replays the throw path of `ContactRuntime.Release` with only that span of the tape:
  - inputs: the tick's committed `state.players` (contact-finalized; the releasing QB is never downed), `latent.contact.routeCursors` and `pending`, the previous ball's ID, `resolved.offense.assignments`, the LOS frame, `resolved.ratings` (physicals, quarterback) and the initial poses as route anchors;
  - the outcome stream is the previous `latent.contact.outcomeRandomState` advanced past the tick's draws before the first `QbDispersionYaw`, and those skipped draws must match it;
  - the launched ball must equal `state.ball` bit for bit, and the nine dispersion draws `(site, actor, value)` must equal the trace's.
  - **Preparation.** Every `PassPreparing` tick also checks `latent.contact.deadline == tick + quarterback::preparation_ticks(qb, rate)`.
  - **Report.** A case table lists each release: tick, target, route, style, tape entries, draws and result.
  - **Not covered.** The throw-hit strip before the launch is contact-stage work (no `releaseMath` when it fumbles). The lead prediction ports `ReceiverRoutes.PredictForPlay` only. The drill `PassingRuntime.Release` lead (canonical `Predict`), `Plan`/`PlanForPlay`/`Intercept`, and a release to an unassigned slot are not ported. `passing_runtime::arbitrate_catch` ports `PassingRuntime.AdvanceFree`'s lone-receiver arbitration, but the full-field corpus resolves catches through `ContestedCatching`, so it is covered by unit tests only.
- **Tape.** Every stage tape must be consumed exactly. A divergence reports the tick, the stage tape index, the `math[]` index, and the expected and actual calls. A leftover or exhausted tape fails. When the tape agrees but a field differs, the report names the tick, the player (or ball), the field and the expected and actual bits.
- **Errors.** Malformed input exits 1 with a message and never panics. This covers wrong format or version, bad hex, out-of-range ids, non-finite poses or replayed results, and count mismatches. A bad `--stage` exits 2.

Measured on `manifest.v5.json` (source `0d57587`, generation `generation-e4586942b591464e9d4ba3e4ffc7d54c`, 148 cases):

```
replay-stages OK: cases bit-exact 148/148
  locomotion: 625,856 poses, tape 1,545,943/1,545,943 consumed
  ball:       6,188 steps, all vs steppedBall, tape 12,376/12,376 consumed
  release:    80 launches exact (80 table rows), tape 6,245/6,245 consumed; 103 preparation deadlines
```

The 23 preparations without a launch ended before reaching the release (the rep ended or the windup was interrupted). Release targets by route: Slant 21, Flat 16, Streak 14, Dig 12, Corner 5, Out 5, Post 4, Curl 3. By style: Touch 48, Bullet 32. Under v4, 112 of those ball steps were tape-only.

## Rules for core

These are enforced by `#![no_std]`, `#![forbid(unsafe_code)]` and `clippy.toml`:

- **No std float math.** `sin`, `cos`, `tan`, `atan2`, `acos`, `exp`, `powf`, `ln` and `sqrt` are banned on `f32`/`f64`. Use `playlab_core::num`, which wraps the pinned `libm`. Sim code takes transcendentals from its `M: math::Math` argument (D-069), not from `num` directly. (`asin`/`asinf` are not yet in `clippy.toml`'s ban list, which is outside P2-5's paths.)
- **No C#-divergent float methods (D-047).** `min`, `max`, `clamp`, `round` and `powi` are banned on `f32`/`f64`. Use `num::{min_cs, max_cs, clamp_cs, round_ties_even, pow}` and their `f` variants.
- **No `mul_add`.** Fusing changes the rounding. The one deliberate FMA is `num::Vec*::lerp`, which uses `libm::fmaf` because .NET 10 x64 `Vector2.Lerp` and `Vector3.Lerp` fuse (confirmed by `numerics-vectors`).
- **No `HashMap`/`HashSet`.** Their iteration order is nondeterministic. Use `BTreeMap` or `Vec`.
- **No unsafe.** The only exceptions are the `#[unsafe(no_mangle)]` exports in `playlab-detcheck` and the counting `#[global_allocator]` in `crates/playlab-core/tests/kernel_alloc.rs`.
- **No `target-cpu=native` or target features, ever.**
- **No global or thread-local state.** RNG draws take a `DrawSite`, an `actor: i32` (`NO_ACTOR` = `-1` when none) and an optional caller-supplied recorder.
- **Match C# semantics.** Use `num::{min_cs, max_cs, clamp_cs, round_ties_even, canon_zero}`, not Rust's `min`/`max`/`clamp`/`round`, wherever the port mirrors C#.
