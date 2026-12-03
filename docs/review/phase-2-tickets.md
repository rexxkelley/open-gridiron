# Phase 2 tickets

## P2-CSharp-Gameplay — Carry forward the PlayLab gameplay work

Build on `playlab/csharp-engine` in `playlab/csharp-gameplay`. P2-Hash owns lateral spots and game presentation, P2-Screen-RPO owns play and rules behavior, P2-Coverage-Matrix owns coverage installs and worked scenarios, and P2-Matchup-Report owns C# batch measurements and reproducible replays. Shared changes go through the integration owner. Use the existing single-writer match runner, fixed tick, rulesets and content loader.

P2-Calibration owns the full-field passing and carrier tuning in `ContactRuntime`. Measure an exhibition baseline first and compare the same seeds after tuning. Record completion rate, sacks, yards after catch and run production. Freeze the calibration values as named engine parameters and test all integrated changes through the CLI and game client.

## P2-Coverage-Live — Select and run Coverage v2 in the game

Connect the 13 built-in installs to practice, exhibition and the headless play command. Use the existing scrimmage play selection and typed intents. The local match runner binds the install from the final alignment, stages the planner alongside player and ball state, and commits it with the tick. Freeze the install identity in the replay digest. Existing CPU play selection keeps its established call pool.

Scope covers Coverage v2 and play composition in `src/OpenGridiron.Simulation/`, the client and CLI play selectors, and corresponding tests and documentation. Verify a complete Godot practice rep, an exhibition call and snap, live human override, both attack directions, and replay hash equality. Unauthored distributions use the install's base scrimmage assignments.

## P2-CSharp — Retire the Rust engine port

Implement D-082 on `playlab/csharp-engine` from the PlayLab branch. Keep the .NET simulation authoritative. Carry over the shipped Coverage v2 planner and its 13 installs. Reuse the existing C# locomotion, ball, passing, contact, rules and replay code and the fixes already landed on the PlayLab branch. Close the remaining Rust port tickets.

Paths are `src/OpenGridiron.Simulation/Intelligence/Coverage/`, `tests/OpenGridiron.Tests/Coverage/`, the test project's install fixture references, and the related README and decision documents. The port depends on standalone .NET, the existing movement and ball records, and the original authored installs. Its input is a host-supplied committed observation. Its output is movement, contact requests and structured decisions. The existing match runner and replay formats retain their current composition.

Acceptance covers loading and exercising all 13 installs, the four worked route concepts for Cover 1, Cover 3 Match and Quarters, atomic exchanges, red-zone geometry, awareness, green-dog commitment, rejected observations and per-step allocation. Run the .NET build, test suite, and the existing headless play demo. Full-play Coverage v2 integration was pending in Rust and remains a distinct change.

## Historical Rust tickets

Worktree `C:\Users\rexxs\Documents\open-gridiron-playlab`, branch `playlab/phase-1` (Phase 2 work starts here while Gate 1 closes; the branch is renamed at the gate). Read `AGENTS.md`, `docs/port-plan.md`, `docs/decisions.md` and `playlab/README.md` first. The core rules apply throughout: no std math, no HashMap/HashSet, no `mul_add`, no unsafe, `#![no_std]` + alloc in core, and clippy `-D warnings`.

## P2-11 — Contact part 1 + plan-stage split (D-080)

**Paths:**
- C#: `src/OpenGridiron.Simulation/**` (diagnostic hooks only, hash-neutral), `src/OpenGridiron.Cli/Golden*`, `tests/OpenGridiron.Tests/Golden/**`, `playlab/goldens/**`, `docs/golden-format.md`.
- Rust: `playlab-core/src/contact/**` (new) and `lib.rs` (module line), plus the CLI files `contact_cmd.rs` (new), `replay_cmd.rs` and `main.rs`; also `playlab/README.md`.

Commit with the `phase2:` prefix, staging explicit paths only.

1. **Plan-stage split.** Plan-stage math from defense planning (`DefenseCoordination` and friends) is tagged stage **5** (PlanDefense). Offense and other planning stays stage 0. This must be hash-neutral. Update the trace docs; `replay-stages` must keep ignoring 0 and 5. Regenerate as **corpus v6** with the same seeds, twice for reproducibility.
2. **C# Tier-1 vectors with math tape and draw logs**, each covering every declared branch:
   - `ContactGeometry.Detect`: 3 mm slop, start-overlap, sweep, graze/reach, fraction ordering, swept discs at mixed radii. About 200 cases.
   - The passive `ContactSolver`: 4 passes, restitution threshold, traction cap, KE guard. About 100 cases.
   - `ContestedCatching.Resolve`, including the fixed simultaneous group (D-073). About 150 cases.
   - `Fumbles.EvaluateThrowHit` and `Fumbles.Recovery`. About 80 cases.
3. **Rust ports**, bit-exact under TapeMath, with no allocation and with the fixed-capacity manifold buffer sized for the worst case (231 pairs; D-018). CLI checks: `contact-vectors` for each file, and they must be bit-exact on outputs, draws and branches.

**Gates:** all Rust gates, `replay-stages` v6 at 148/148, all older vector commands, and the full Release `dotnet test`.

## P2-9 — Coverage v2 interpreter (module 2.6 behavior)

**Paths:** `playlab-core/src/coverage/**`, `playlab-core/src/lib.rs` (module lines only), `playlab/content/coverages/**`, `docs/coverage-v2.md` (append "implemented as" notes only). Commit with the `phase2:` prefix, staging explicit paths only. Another agent edits other `playlab-core` files, the CLI, `src/` and `tests/`.

1. **Interpreter.** Implement the engine primitives from `coverage-v2.md` §§ numbering, recognition, ownership and leverage, with every rule from D-077.
   - Input: an immutable prior-tick observation: positions and velocities of all players (the kernel SoA), ball state, LOS, hash/ball spot, and ruleset.
   - Output: per-defender `MoveIntent` plus a typed decision record (owner, receiver id, rule fired, aim point).
   - State is a fixed-capacity struct carried between ticks: ownership, recognition dwell counters, green-dog commitment.
   - Requirements: no allocation per tick, deterministic tie order, generic over `M: Math`.
2. **Scenario tests** driven by synthetic offense trajectories built in tests, with no C# involvement. They cover the worked installs × 2×2 verticals, 3×1 trips, mesh and flat-wheel, for Cover 1, Cover 3 Match and Quarters, and assert:
   - receiver ownership at specific ticks;
   - nobody uncovered except where the doc says the coverage concedes it;
   - leverage side;
   - the switch only after acceptance;
   - a red-zone compressed drop;
   - reaction ticks varying with awareness.
3. **Encode the remaining worked coverages** as JSON in `playlab/content/coverages/`: Cover 0, Cover 2, 2-Man, Cover 3 Sky/Cloud, Cover 6, Tampa 2, a fire zone and Robber/Bracket. All must pass the validator, plus at least one scenario test each.

**Gates:** fmt, clippy -D warnings (including features), test, wasm32. Report the scenario table (coverage × concept → pass/fail) and any assumption that needed refinement.

## P2-10 — Pass release, per-tick catch arbitration, post-Step ball (module 2.4c; D-075a)

**Paths:**
- C#: `src/OpenGridiron.Cli/Golden*`, `MatchRunnerDiagnostics`/`MatchRunner` (diagnostic only), `tests/OpenGridiron.Tests/Golden/**`, `playlab/goldens/**`, `docs/golden-format.md`.
- Rust: `playlab-core/src/{passing_runtime,quarterback,catching}.rs`, `playlab-cli/src/{replay_cmd,passing_cmd}.rs`, `playlab/README.md`.

Commit with the `phase2:` prefix, staging explicit paths only.

1. **C# trace v5:** add the per-tick post-`Step` pre-contact ball (D-075a). It must be hash-neutral. Regenerate the corpus as v5 with the same seeds, from a scoped-clean tree, twice for reproducibility.
2. **Rust ports:** `Quarterback.PreparationTicks`, `EstimateFlightSeconds`, `PassingRuntime.Release` (lead prediction included; port `ReceiverRoutes.Predict` only as far as Release needs it, and note what remains) and per-tick catch arbitration (`AdvanceFree` ordering, earliest fraction, then roll).
3. **`replay-stages`:**
   - Ball ticks compare against the post-`Step` ball, so there are no tape-only ticks.
   - Add a `release` check: on each release tick, replay `Release` with the stage-tagged tape and compare the launched ball bit-exact.
   - Report a case table.

**Gates:** all Rust gates, plus `replay-stages` over v5 at 148/148 and the full Release `dotnet test`.

## P2-7 — QB throw planning, possession and catching (module 2.4b)

**Paths:**
- C#: `tests/OpenGridiron.Tests/Golden/**` (vector exporters only; no simulation code changes), `playlab/goldens/vectors/{quarterback,catching,possession}.json`.
- Rust: `playlab-core/src/{quarterback,catching,possession}.rs`, `lib.rs`, `num.rs` (additions only), and new CLI subcommands.

You may commit with the `phase2:` prefix, staging explicit paths only. Another agent edits `docs/coverage-v2.md` and `playlab-core/src/coverage/` concurrently.

**C# references:** `Passing/{Quarterback,Catching,Possession,PassingRuntime}.cs`, the ball-arrival part of `ReceiverRoutes.Predict` if `Quarterback.Plan` needs it, `docs/review/phase-0-notes/kernel-movement.md` §3.

1. **C# Tier-1 vectors** (test-project exporters, following the style of the existing `vectors/*.json`), with math tape entries per case (D-069) so the Rust replay is exact:
   - `Quarterback.Plan`: about 150 cases across styles, ranges and elevations, including the infeasible-`BestApproximation` branch and dispersion with all RNG draws recorded (site + actor).
   - `Catching.Check` + `Catching.Resolve`: about 200 cases covering every envelope branch (height band, reach, alignment, relative speed) and the roll.
   - `Possession`: snap/hold hand socket and snap reception, about 50 cases.

   Each file lists the branches it covers. Commit the exporter and the vector files.
2. **Rust ports** with exact expression shapes, generic over `M: Math`, with no allocation. RNG draws go through `SplitMix64` with C#-matching `DrawSite`s.
3. **CLI checks:** `quarterback-vectors`, `catching-vectors` and `possession-vectors`, replaying with `TapeMath`. They must be **bit-exact** on every output, every draw (site, actor, value) and every branch. Exit non-zero otherwise.

**Gates:** fmt, clippy -D warnings, test, wasm32, detcheck, all vector commands, `replay-stages` still 148/148. Paste the output.

## P2-8 — Coverage v2 design (module 2.6 design; D-011, D-012, D-016, D-025)

**Paths:** `docs/coverage-v2.md` (new), `playlab-core/src/coverage/**` (types only), `playlab-core/src/lib.rs` (add the module line only). You may commit with the `phase2:` prefix, staging explicit paths only. Another agent edits other `playlab-core` files and `tests/`.

This is a design ticket: write the doc and serde types; do **not** write simulation behavior yet.

1. **Doc.** `docs/coverage-v2.md` is a data-driven coverage model a coach would recognize:
   - **Receiver numbering:** #1/#2/#3 outside-in per side, backfield, and strength determination. Include how motion, trips/bunch and empty sets re-number.
   - **Per-defender responsibilities:**
     - man: technique (press, off, bail), leverage (inside, outside, head-up, trail) and help-aware leverage;
     - zone: a landmark relative to the LOS, hash and numbers, plus drop depth, width, eyes/key and carry rules;
     - pattern-match rules: "carry #2 vertical past 10 yards", "wall #2, take #3 to the flat", "MOD/MEG/Cone", Cover 3 "match" (Rip/Liz), Quarters (Read/Solo/Poach), Cover 2 "trap";
     - pass-off/exchange triggers;
     - blitz/rush: gap and path, contain, spy, green-dog, plus exchange (fire zone) rules.
   - **Triggers and the state machine:** route recognition (vertical, out, in, under), the depth and time thresholds, and what happens when no defender accepts a receiver.
   - **Ruleset-tagged applicability:** formats, roster size, field and hash.
   - A **worked example per coverage**: Cover 0, 1, 2, 2-Man, 3 (Sky/Cloud/Match), 4 (Quarters), 6, Tampa 2, a fire-zone pressure, and Robber/Bracket. Each lists every defender's job and how it responds to 2×2 verticals, 3×1 trips, mesh crossers and a flat-wheel.
   - **Validation rules:** every eligible receiver accounted for, no two deep defenders owning the same third unless intended, and so on.
   - **Engine primitives needed:** what the Rust engine must implement (observation inputs, outputs), kept deliberately small.
   - **Assumptions and ambiguities** listed for owner review (AGENTS rule: never resolve silently).
2. **Types.** Serde types for the coverage document (no_std + alloc; `ts`/`json-schema` features, mirroring the schema module), plus a validator implementing the doc's validation rules.
3. **Examples.** Encode at least Cover 1, Cover 3 Match and Quarters as JSON in `playlab/content/coverages/` (new directory), each passing the validator. Add a test that loads all three.

**Gates:** fmt, clippy -D warnings (also with `--features ts,json-schema`), test, wasm32. Paste the output.

## P2-6 — v4 trace replay harness: locomotion + ball stages (D-069, D-071, D-072)

**Paths:** `playlab/crates/**`, `playlab/README.md`. **Do not commit.** Another agent is committing C# and goldens.

**Trace v4 contract** (C# commit `416d7f5`; read `docs/golden-format.md` and `src/OpenGridiron.Cli/GoldenTrace.cs` / `GoldenJson.cs` to confirm):
- `tick.math` is an array of `[stage, fn, width, arg0Bits, arg1Bits|null, resultBits]`.
  - Bits are lowercase hex: 8 digits for f32, 16 for f64.
  - Stages: Plan=0, Locomotion=1, Contact=2, Ball=3, Other=4.
- `tick.proposedPlayers` holds the post-locomotion, pre-contact poses, in the same fields and order as `tick.state.players`.
- Ball stage = `FootballPhysics.Step` only.
- Files are `.json.gz` under `playlab/goldens/out/` once `manifest.v4.json` exists there.

1. **`playlab-cli replay-stages <manifest.v4.json | trace.json.gz> [--stage locomotion|ball|all]`.**
   - **Locomotion.** For each tick, take the previous tick's committed `state.players` (tick 0 = initial), the tick's planned intents (the same intents C# fed to locomotion; check `GoldenTrace` for which field) and each player's physical properties from the trace's resolved ratings. Run Rust `locomotion::advance` per player in ascending entity order with a `TapeMath` over that tick's **stage-1 entries only**, then compare every field bit-exactly with `proposedPlayers`.
     - Carrier burst: C# passes it for the ball carrier. Find where it is derived (`MatchRunner` carrier stamina gate) and reproduce it from trace state, or report the gap.
   - **Ball.** Wherever the trace has a ball `Step` input/output (check what P1-H recorded; if only the post-tick ball exists, report what is missing), replay with stage-3 entries and compare bit-exactly.
   - **Output.** Per case: ticks checked, the first divergence (tick, player, field, expected/actual bits, or tape index), and whether the tape was fully consumed for that stage. Overall: `cases bit-exact N/M`. Exit non-zero on any divergence.
   - **Errors.** No panics on bad input; malformed traces give clear errors.
2. **gzip.** Use `flate2` (pure-Rust backend, MIT/Apache; pin exactly) in `playlab-cli` only; core stays no_std.
3. **Tests.** Use a small synthetic v4 trace fixture built in a test (not a checked-in 5 MB file): one passing case, plus failing cases (a perturbed result bit, a missing tape entry).
4. If `playlab/goldens/out/manifest.v4.json` exists when you finish, run the harness over all cases and paste the summary. If it does not exist yet, say so; the lead will run it.

**Gates:** fmt, clippy -D warnings, test, wasm32 (core), detcheck. Paste the output.

## P2-5 — Math source injection (D-069)

**Paths:** `playlab/crates/**`, `playlab/README.md`. **Do not commit**; another agent is committing C# paths.

1. **`Math` trait.** In `playlab-core`, add `pub trait Math` with the transcendental functions core uses: `sin`, `cos`, `tan`, `atan2`, `acos`, `asin`, `exp`, `pow` and `log`, each in f32 and f64.
   - `LibmMath` (zero-sized) is the production implementation that delegates to the existing `num` wrappers.
   - `TapeMath<'a>` reads a borrowed slice of tape entries `(fn id, width, args bits, result bits)` with a cursor. It checks the fn id and args bit-for-bit and returns the recorded result. On a mismatch it records the first divergence (entry index, expected vs. actual) and returns the recorded result anyway, so the harness can report rather than panic.
2. **Threading.** Thread a generic `M: Math` through `locomotion::advance`, `Kernel::step` and every `ball` function that uses transcendentals (`Quaternion::create_from_axis_angle` included). Production call sites use `LibmMath`; it must stay zero-cost and no_std, with no dyn in the hot path and no allocation.
3. **The fn ids** must match the C# `SimMath` ids. They are not yet defined: define them here as a `#[repr(u8)] enum MathFn` with explicit discriminants, and document them in the README so the C# side (P1-H) mirrors them. Use this order: Sin=0, Cos=1, Tan=2, Atan2=3, Acos=4, Asin=5, Exp=6, Pow=7, Log=8. Width is `f32` = 0 or `f64` = 1.
4. **Tests.**
   - A unit test where `TapeMath` replays a tape produced by `LibmMath` and gives bit-identical results.
   - A test where a corrupted arg is detected at the right index.
   - All existing vector commands and detcheck stay green; detcheck uses `LibmMath`.

**Gates:** fmt, clippy -D warnings, test, wasm32, detcheck, all vector commands. Paste the output.

## P2-4 — Rust draw-site parity + detcheck/README catch-up (D-060)

**Paths:** `playlab/crates/**`, `playlab/tools/**`, `playlab/README.md`. **Do not commit.** Another agent is committing C# paths.

1. `DrawSite` in `playlab-core/src/rng.rs` mirrors the C# `DrawSite` enum one-to-one, with the same names and discriminants. Find it in `src/OpenGridiron.Simulation/Kernel/` (added in commit `4d9d582`).
   - Each draw records `(site, actor: i32, value)`, where actor is −1 when there is none.
   - Move the test variants out of the production enum.
   - Add a CLI check, `playlab-cli draw-sites <trace.json.gz>`, that maps every C# trace draw site name to the Rust enum and fails on an unknown name. Run it on a few traces generated with `playlab/goldens/generate.ps1`; if generation is blocked by a dirty tree, ask the lead.
2. detcheck:
   - Add rows that exercise `min_cs`, `max_cs` and `clamp_cs` with NaN and ±Inf operands, matching the documented .NET semantics.
   - Add ball steps (flight, bounce, roll, wall contact) to the workload.
   - Re-pin the digests and state in the README why they changed.
3. README: document the ball module, `ball-vectors`, the quaternion rows now checked by `numerics-vectors`, and remove the stale "skipped" note for `Vec2.clamp` from `numerics-vectors` by actually checking clamp rows there.

**Gates:** fmt, clippy -D warnings, test, wasm32, detcheck, all vector commands. Paste the output.

## P2-3 — Ball flight physics (module 2.4a)

**Paths:** `playlab/crates/playlab-core/src/ball.rs` (or `ball/`), `playlab-core/src/num.rs` (additions only: `Vec3` ops and `Quaternion` as needed), `playlab-core/src/lib.rs`, and new subcommands in `playlab/crates/playlab-cli/**`. **Do not commit.** Do not touch `src/`, `tests/` or `playlab/goldens/`.

**C# references:**
- `src/OpenGridiron.Simulation/Passing/FootballPhysics.cs` (all of it)
- the ball constants in `src/OpenGridiron.Contracts/PassingContracts.cs`
- `docs/review/phase-0-notes/kernel-movement.md` §3

1. **Port the full `FootballPhysics`:**
   - `Step`, `AdvanceFlight` (the canonical 1/120 s substep, float `remaining -= substep` accumulation, including the third-substep behavior at non-60 Hz rates);
   - the implicit midpoint with 2 refinements and quadratic drag;
   - `TryFindContact`, `PlaneContactSeconds`, `PositionAt`, `Bounce`, `Roll` and its boundary clip, `Rotate` and `Align`;
   - `PredictPosition` / `PredictLanding`.

   Keep exact expression shapes and widths. Quaternion ops (`CreateFromAxisAngle`, `Multiply`, `Normalize`, `CreateFromRotationMatrix`) must match `System.Numerics`: check the .NET 10 source, cite it, and cross-check against `numerics.json` quaternion/rotation rows, which must be bit-exact or explained. If .NET uses fused/SIMD paths (as Lerp did, D-033), replicate them with `libm::fmaf` and document it.
2. **Allocation and statics.** No allocation; the ball state is a plain struct.
3. **Tier-1 check: `playlab-cli ball-vectors <ball.json>`.** Report per-field exact counts and max abs/ULP errors, and agreement on branch/contact kind if the file records it. Exit non-zero if position error exceeds `1e-5` m or velocity error exceeds `1e-4` m/s, or if a contact kind disagrees. Report honestly; don't loosen thresholds.
4. Add the numerics quaternion rows to `numerics-vectors`, which currently skips them.

**Gates:** fmt, clippy -D warnings, test, the wasm32 build, detcheck, `ball-vectors` and `numerics-vectors`. Paste the output.

## P2-2 — Kernel state + locomotion (modules 2.2 and 2.3)

**Paths:** `playlab/crates/playlab-core/src/{kernel,locomotion}.rs` (or `kernel/`), `playlab-core/src/lib.rs`, `playlab-core/src/num.rs` (additions only), and new subcommands in `playlab/crates/playlab-cli/**`. **Do not commit.** Do not touch `src/`, `tests/` or `playlab/goldens/` (another agent is committing there).

**C# references:**
- `src/OpenGridiron.Simulation/Kernel/{PlayerLocomotion,MatchRunner,LocomotionProfiles,PlayerInitialization}.cs`
- `src/OpenGridiron.Contracts/{FieldCoordinates,Players,SimulationConfiguration}.cs`
- `docs/review/phase-0-notes/kernel-movement.md` §1–2 and §4 (rounding and mixed-width hazards)

1. **Kernel state.**
   - A fixed-capacity struct-of-arrays for at most 22 players: id, entity id, team, position `x`/`y` (f32), velocity `x`/`y` (f32), heading (f64), and physical properties (f32 fields as in C#).
   - The tick counter is i64 with checked increments.
   - Iteration is in ascending entity ID (the order is computed once at construction).
   - `MoveIntent { longitudinal, lateral, sprint, keep_facing }`, with C#'s admission normalization: clamp each axis to [−1, 1] and canonical +0.
   - **No allocation after construction.** Add a test with a counting `#[global_allocator]` in an integration test that steps 600 ticks with 22 moving players and asserts zero allocations.
2. **Locomotion.**
   - Port `PlayerLocomotion.Advance` and `VelocityChange` with **exact expression shapes and widths**: f32 vs f64, `(float)Math.Cos(heading)`, and `MathF.Max`/`Math.Clamp` via the `num` wrappers.
   - `Vector2.Clamp` semantics: check the .NET 10 source; it is `Min(Max(v, min), max)` per component. Write the wrapper and cite the source.
   - `FieldCoordinates.NormalizeHeadingRadians` uses double `%`, which is IEEE fmod: use `libm::fmod`.
   - Keep `PlayerLocomotion`'s constant names.
   - Add a `LocomotionBranch` observer mirroring C#: an `Option<&mut dyn FnMut(LocomotionBranch)>`.
3. **Tier-1 check: `playlab-cli locomotion-vectors <locomotion.json>`.** For each case:
   - **branch agreement**: the set of branches observed must equal the C# set, so report the count and list any mismatches;
   - exact-bit match counts per output field;
   - max absolute and max ULP error per field.

   Exit non-zero if any branch disagrees, or if any position/velocity error exceeds `1e-5` m or m/s, or any heading error exceeds `1e-9` rad. Expect small non-zero errors from libm (D-050); report them honestly and do not loosen thresholds silently. If they are exceeded, report the case, the field and the libm call responsible.
4. **Docs.** A README section documenting the module and the measured errors.

**Gates:** fmt, clippy -D warnings, test, the wasm32 build, detcheck, and `locomotion-vectors` against `playlab/goldens/vectors/locomotion.json`. Paste the actual output.

## P2-1 — Schema + ruleset (module 2.1)

**Paths:** `playlab/crates/playlab-core/src/schema/**`, `playlab/crates/playlab-core/src/ruleset.rs`, `playlab/crates/playlab-cli/**` (new subcommands only), `playlab/crates/playlab-core/Cargo.toml`, `playlab/Cargo.toml`/`Cargo.lock`, `playlab/schema/**` (generated TS and JSON Schema), `playlab/README.md`. **Do not commit** (another agent may be committing C# paths). Do not touch `src/`, `tests/`, `playlab/goldens/`.

**C# references** (read them, port the validation semantics):
- `src/OpenGridiron.Simulation/Intelligence/PlaybookLoader.cs`
- `src/OpenGridiron.Contracts/IntelligenceContracts.cs`
- `src/OpenGridiron.Contracts/FieldCoordinates.cs`
- `src/OpenGridiron.Simulation/Rules/RulesetCatalog.cs` and `RulesetDefinition` (find it)
- `docs/review/phase-0-notes/offense-playformat.md` §1

The data lives in `content/base/plays/*.json`: 85 files, offense and defense, schemaVersion 1.

1. **Types.** Rust types for the v1 play definition: slots, roles, alignment, assignments, route kinds, depth, zone/target fields, shell, motion, RPO and play-action fields — everything the loader accepts. Requirements:
   - Use `serde` derive (`default-features = false`, `alloc`).
   - Mirror C# strictness: unknown fields rejected, duplicate properties rejected, size and depth limits, the same range checks.
   - Enums are case-sensitive, **except** where the C# loader is case-insensitive (the `kind` enum, per the audit). Preserve that exactly and add a comment citing the C# line.
2. **Number parsing (D-007).** JSON numbers parse as f64, then narrow to f32 exactly as C# does. Integer fields must be validated as finite, in range and integral before any `as` cast. Test with values near an f32 rounding midpoint.
3. **PlayLab extensions (D-013, D-035, D-048).** A `Ruleset` struct, data-only:
   - field length between goal lines, end-zone depth, width, hash inset from the sideline;
   - players per side, minimum players on the line, eligible-numbering rule placeholder (an enum with one variant);
   - tick rate (fixed 60);
   - a `pro_2025()` preset whose geometry equals C# `FieldDimensions.Reference` and the 70 ft 9 in hash, with the values cross-checked in a test against the C# constants by value.

   Also a `Situation` struct: LOS X, attack sign, **ball lateral spot Y** (new; D-035), down, distance, field zone derived from LOS.

   Do **not** add other format presets; that is Phase 4.
4. **Loader + migrator diagnostics.** `load_play(bytes) -> Result<PlayDefinition, Diagnostics>` with stable diagnostic codes. Defense definitions load into a `LegacyDefense` type, used only for migration diagnostics and the C#-scripted golden replay. Two migrator rules (D-012):
   - Reject sparse slot IDs and man targets that reference the wrong side, with explicit codes.
   - Accept everything the stock files contain. Report how many of the 85 files trip each code, which should be 0.
5. **CLI.** `playlab-cli validate-plays <dir>` loads every file and prints per-file OK/diagnostic. It must load **all 85 definitions** (D-010), including the 7 kick-only ones, and report the playable subset.
6. **TypeScript + JSON Schema generation (brief §7).**
   - Use `ts-rs`, pinned exactly. Generation must not pull std into core: put derives behind a non-default `ts` feature and generate from `playlab-cli` or a test with `--features ts`.
   - Output goes to `playlab/schema/ts/`.
   - If `schemars` is cheap, also emit a JSON Schema to `playlab/schema/json/`; otherwise say so and skip it.
   - Licenses of new crates must be MIT/Apache; list them.
7. **Round-trip test.** Load → serialize → load gives an equal value for all 85 files. Canonical serialization must be stable: field order fixed, no map types.

**Gates (report actual output):**
- fmt, clippy -D warnings (including `--features ts`), test, wasm32 build of core;
- `validate-plays content/base/plays` with all 85 OK;
- ts generation, with the list of generated files;
- detcheck still passes.
