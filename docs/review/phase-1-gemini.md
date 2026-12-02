# Phase 1 Independent Review — Football Domain, Port Fidelity, Architecture & Coach UX

- **Branch / Commit reviewed:** `playlab/phase-1` (`fc13ba9..acb53f8`, review request `5957e66`)
- **Workspace:** `C:\Users\rexxs\Documents\open-gridiron-playlab`
- **Verification executed:**
  - Exported all 51 corpus traces into `playlab/goldens/out/` via `dotnet run --project src/OpenGridiron.Cli -c Release -- golden --corpus playlab/goldens/corpus.v1.json --out playlab/goldens/out --source-commit (git rev-parse HEAD)` (`GOLDEN OK cases=51`, 51/51 uncompressed SHA-256 hashes match `manifest.v1.json`).
  - Inspected all 51 exported traces (`10,723` ticks, `601` RNG draws) and all 5 Tier-1 vector tables (`splitmix64.json`, `numerics.json`, `libm.json`, `locomotion.json`, `ball.json`).
  - Ran `cargo test --workspace` in `playlab/` (16 passed, 0 failed).
  - Audited `MatchRunner`, `SplitMix64`, `PlayerLocomotion`, `PlayRuntime`, `ContactRuntime`, `OffenseCoordination`, `Quarterback`, `PlayOfficiating`, `FootballPhysics`, and `playlab/crates/**`.

---

## Executive Verdict

Phase 1 delivers a clean, capture-neutral C# diagnostic hook and a minimal, well-isolated `no_std` Rust core (`playlab-core` has zero C#/Godot coupling and proper Apache-2.0/`NOTICE` licensing). **However, Phase 1 has two blockers and several major gaps that should be closed before locking the Phase 2 port baseline:**

1. **Blocker — `detcheck` violates D-006/D-029** by comparing only a 64-bit FNV-1a hash instead of canonical bytes.
2. **Blocker — RNG draw-site attribution collapses 52.4% of all corpus draws (315/601)** onto a single helper line (`Quarterback.cs:668`) and omits actor attribution (D-008).
3. **Major football & corpus gaps** — zero interceptions, zero fumbles/recoveries, zero safeties/touchbacks, zero carrier out-of-bounds, zero QB scrambles, zero cross-coverage matchups (every play faces only 1 defense), an RB screen that never throws to the RB, an illegal-downfield bubble RPO, and inert hash spots (all 51 run at center).

---

## 1. Football Errors (with the Correct Rule)

### F-1 · **Major** · `shotgun-rb-screen` is neither authored nor executed as an RB screen (0/3 throws to the RB)
- **Where:** `content/base/plays/shotgun-rb-screen.offense.json:21-31`, `src/OpenGridiron.Simulation/Intelligence/OffenseCoordination.cs:276-282, 1149-1167`, traces `shotgun-rb-screen-cover1-blitz-{42,73,199}`.
- **Observed:**
  - All 5 OL are assigned `PassProtect` (no delayed OL release to form a screen convoy).
  - Across all 3 seeds, the QB **never targets the RB (player 2)** once: seed 42 ends in `QuarterbackSacked`; seeds 73 and 199 throw incomplete at tick 95 to player 4 (slot 3, the 18 m `Streak` clearout WR).
  - Root cause in C#: the RB's `Flat` route (`depthMeters: 2.2` added to alignment `x = -5.6 m`) keeps the RB behind the LOS (`x = -3.81 m` in play frame, `+3.81 m` world frame with `attackSign = -1`). `OffenseCoordination.cs:278-282` skips any receiver with `recPos.X < minReleaseX` (`2.2 * 0.38 = +0.836 m` *past* the LOS) during the primary window, and `deepFirst` on odd seeds ranks the 18 m `Streak` ahead of the RB.
- **Correct football rule / concept:** On an RB slip/tunnel screen, the RB releases **behind the line of scrimmage**; interior OL invite pass rushers upfield and then release downfield to build a 2–3 blocker wall (legal under NFL Rule 8-3-1 and NCAA Rule 7-3-10 because a pass caught **at or behind the line of scrimmage** is exempt from ineligible-receiver-downfield restrictions). The RB screen is the primary read, not the vertical clearout routes.

### F-2 · **Major** · `shotgun-bubble-rpo` violates RPO / Ineligible-Downfield legality
- **Where:** `content/base/plays/shotgun-bubble-rpo.offense.json:22-33`, traces `shotgun-bubble-rpo-cover3-{42,73,199}`.
- **Observed:** `kind: "Run"`, `concept: "RunPassOption"`, `readTargetSlot: 5`. All 5 OL have `RunBlock`, slot 5 runs `Flat` with `depthMeters: 2` (2 m *past* the LOS, > 2 yd), and slots 2–4 run full downfield routes (`Streak` 18 m, `Dig` 12 m, `Drag` 8 m) instead of perimeter stalk blocks.
- **Correct football rule:** Under NFL Rule 8, Section 3, Article 1 (1 yard) and NCAA Rule 7-3-10 (3 yards), run-blocking offensive linemen may not move downfield before a **forward pass thrown beyond the neutral zone** is released. A bubble RPO stays legal with run-blocking OL only when the bubble receiver stays **at or behind the LOS** (backward or behind-LOS screen pass) while the outside WR stalk-blocks the corner. Throwing a pass 2 m past the LOS behind run-blocking OL is an **Ineligible Receiver Downfield** foul (and note D-022).

### F-3 · **Major** · Zero turnovers, safeties, touchbacks, carrier out-of-bounds, or QB scrambles across all 51 golden cases
- **Where:** `playlab/goldens/corpus.v1.json`, `playlab/goldens/manifest.v1.json`, all 51 exported traces (`10,723` ticks).
- **Observed event totals across 51 cases:**
  - Terminal outcomes: `CarrierDowned` 23, `BallGrounded` 19, `QuarterbackSacked` 4, `BallOut` 4 (all incomplete passes flying OOB), `Touchdown` 1 (`pistol-pa-crossers-cover3-blitz-73`, via `SimultaneousCatch`).
  - `Interception`: **0** (`nextPossessionTeam` is `"Home"` in 51/51 cases).
  - `FumbleForced` / `BallRecovered`: **0**.
  - `Safety` / `Touchback`: **0** (zero backed-up cases; minimum `ownYards` in corpus is 25).
  - Carrier `OutOfBounds`: **0** (`PlayOfficiating.BoundarySpot` never runs).
  - `DecisionTrace.Scramble`: **0** (`Throw: 32, CheckDown: 3, Sack: 4, Handoff: 12`).
  - Rushing `Touchdown`: **0**; `TackleBroken`: only **2** (both on runs, 0 on YAC).
- **Correct football rule:** Possession changes (INT and fumble recovery + return), end-zone impetus (safety vs. touchback based on who supplied impetus and whether possession stayed in the end zone), forward progress vs. sideline boundary spot, and QB scramble rules past the LOS are core play-level scrimmage rules explicitly in port scope (D-013). None of them are tested by `corpus.v1.json`.

### F-4 · **Major** · Lateral hash spots are inert (`resolved.ballSpotYMeters = 0` on all 51 cases), eliminating field/boundary geometry
- **Where:** `src/OpenGridiron.Cli/GoldenTrace.cs:34`, `playlab/goldens/corpus.v1.json`, `docs/decisions.md` D-035.
- **Observed:** 33 of 51 cases declare `ballSpotYMeters: ±2.8194` (NFL pro hashes: ±9'3" from center, 18'6" apart), yet every case executes at center (`0`) because `PlayOptions` has no lateral ball-spot parameter.
- **Correct football rule:** Hash placement creates asymmetric field (wide) vs. boundary (short) spacing that governs 3×1 trips room, boundary isolation matchups, sideline compression on outs/corners/fades, and defensive field/boundary strength calls. While D-035 documents this intentionally, leaving all 51 goldens at center means **zero** golden coverage of sideline compression or asymmetric hash geometry, and downstream tools risk mistakenly stratifying by `case.ballSpotYMeters` instead of `resolved.ballSpotYMeters`.

### F-5 · **Minor** · `empty-choice` does not test a 5-read progression and drops a different receiver depending on seed parity
- **Where:** `content/base/plays/empty-choice.offense.json`, `src/OpenGridiron.Simulation/Intelligence/OffenseCoordination.cs:230, 1149-1167`, traces `empty-choice-cover1-{42,73,199}`.
- **Observed:** `unlockedReads` is capped at 4. Because `BuildProgressionOrder` sets `deepFirst = (seed & 1) == 1`, even seed `42` drops slot 2 (`Streak`, 16 m) as the unreachable 5th read, while odd seeds `73` and `199` drop slot 3 (`Out`, 8 m). All 3 runs end in incomplete passes (`tgt=5` on seed 42, `tgt=6` on seeds 73/199).
- **Correct football rule:** A 5-wide progression reads all 5 eligibles in concept order (e.g., 3-man concept side to 2-man backside alert), never silently discarding a receiver or flipping progression direction based on RNG seed parity. Already queued under D-014 for `reference-fixed`, but once fixed the corpus needs a seed/matchup that actually progresses to and throws the 5th read.

### F-6 · **Minor** · `GoldenTrace.Classify` hardcodes 1st-and-10 / neutral clock, omits `FumbleForced`, and emits `-0.0` yards on 14 incomplete passes
- **Where:** `src/OpenGridiron.Cli/GoldenTrace.cs:101-116`, `src/OpenGridiron.Simulation/Rules/PlayOfficiating.cs:193`, `src/OpenGridiron.Simulation/Contact/ContactRuntime.cs:683`, `playlab/goldens/manifest.v1.json`.
- **Observed:**
  - `GoldenTrace.Classify` hardcodes 1st-and-10 (or 1st-and-goal) and neutral Q1 clock, so 4th-down `TurnoverOnDowns` and late-game clock/OOB rules are never exercised.
  - `terminal.Events.LastOrDefault(...)` does not include `SimulationEventKind.FumbleForced`, and `ContactRuntime.cs:683` only emits `SimulationEventKind.Safety` for Team 1 (`owner.TeamId.Value == 1`), so a defensive-impetus safety ruled by `PlayOfficiating` would misclassify `outcome.eventKind` as `CarrierDowned`.
  - When `attackSign == -1` and a pass is incomplete (`spot.X == los`), `(spot.X - los) * -1 / 0.9144f` yields IEEE `-0.0f` (`"yardsFromLos": -0, "yardsFromLosb": "80000000"` in 14/51 manifest entries).
- **Correct football rule:** An incomplete pass yields exactly `0` yards (canonical `+0.0` per D-006); safeties apply to whichever team is downed in its own end zone after supplying impetus.

---

## 2. Port-Fidelity Concerns

### P-1 · **Blocker** · `detcheck` compares only a 64-bit FNV-1a hash, violating D-006 and D-029
- **Where:** `playlab/crates/playlab-detcheck/src/lib.rs:5-9`, `playlab/crates/playlab-detcheck/tests/native.rs:10-34`, `playlab/tools/detcheck.mjs:20-26`, `playlab/crates/playlab-core/src/detcheck.rs:15-23`, `docs/decisions.md` D-006 & D-029, `docs/golden-format.md:84`.
- **Issue:** D-006 explicitly states *"Native↔wasm compare canonical bytes, not just hashes"*, and `golden-format.md:84` repeats *"Rust native and wasm use identical canonical trace bytes for their separate determinism gate."* Instead, `playlab-detcheck` only exports `detcheck(seed: u64) -> u64` returning a non-cryptographic 64-bit FNV-1a hash.
  - On a native vs. wasm divergence, a 64-bit hash gives zero diagnostic visibility into which operation or iteration diverged.
  - Additionally, `detcheck::canonical_bytes` never exercises `NaN`, `±Infinity`, subnormals, `min_cs`/`max_cs` on `NaN`, `Vec3::normalize` of a zero vector, or `clamp_cs` on `f32` (only `f64` `clamp_cs` is called at line 53).
- **Fix:** Export the canonical byte slice (`ptr`, `len` in wasm linear memory, still zero `wasm-bindgen`) and compare raw bytes directly in `detcheck.mjs` (reporting the first differing byte offset on mismatch), and add edge-value inputs to `canonical_bytes`.

### P-2 · **Blocker** · RNG draw-site attribution collapses 52.4% of all corpus draws onto one helper line and omits actor attribution (D-008)
- **Where:** `src/OpenGridiron.Simulation/Passing/Quarterback.cs:638-641, 666-670`, `src/OpenGridiron.Simulation/Kernel/SplitMix64.cs:29-56`, `docs/golden-format.md:61`.
- **Evidence from all 51 traces (`601` total draws):**
  - `src/OpenGridiron.Simulation/Passing/Quarterback.cs:668`: **315 draws (52.4%)**
  - `src/OpenGridiron.Simulation/Contact/Tackling.cs:288`: **153 draws**
  - `src/OpenGridiron.Simulation/Contact/Tackling.cs:227`: **50 draws**
  - `src/OpenGridiron.Simulation/Contact/Fumbles.cs:193`: **42 draws**
  - `src/OpenGridiron.Simulation/Contact/ContestedCatching.cs:240`: **40 draws**
  - `src/OpenGridiron.Simulation/Contact/ContestedCatching.cs:251`: **1 draw**
- **Issue:** While `SplitMix64.NextUnitInterval` forwards `[CallerFilePath]/[CallerLineNumber]` correctly for direct callers, `Quarterback.BoundedNormal` does **not**. Every pass release invokes `BoundedNormal` 3 times (yaw at line 638, pitch at line 639, speedError at line 641), and `BoundedNormal` calls `NextUnitInterval()` 3 times on a single line (line 668), producing **9 indistinguishable `Quarterback.cs:668` entries on every throw tick**. The same helper-hiding pattern exists in `KickingPhysics.Normal`, `LiveKickPlay.Normal`, `KickReturnSimulation.Unit`, and `RosterGenerator.Jitter`.
- Furthermore, D-008 specifies `(tick, site_id, actor_id, value)`, yet `actor_id` is absent (`phase-1-request.md` notes this as a known gap). On ticks with multiple tackle attempts/sustains or multi-contact fumble checks, the draw log cannot tell which player consumed which draw.
- **Fix:** Forward caller file/line through `BoundedNormal` (and separate its 3 uniforms or tag index 0/1/2) and plumb an optional actor slot/ID into the ~7 scrimmage draw call sites before Phase 2 lockstep debugging begins.

### P-3 · **Major** · `docs/golden-format.md` contradicts D-001 on `state.latent` normativity and leaves tolerances / comparison rules underspecified
- **Where:** `docs/golden-format.md:56, 67-84`, `docs/decisions.md` D-001, D-004, D-006; `src/OpenGridiron.Simulation/Passing/FootballPhysics.cs:59-62`.
- **Issues:**
  1. **Normative vs. diagnostic latent state:** D-001 mandates every committed tick match on *"events, decisions, possession, **latent state** and the ordered RNG draw log."* Yet `golden-format.md:56` labels `state.latent` a *"diagnostic projection"* without partitioning normative fields (`PlayState.decision`, `ballHandler`, `scrambleCommitted`, `quarterbackCrossedLineOfScrimmage`, `forwardPassThrown`, `handoffTick`; `ContactState.statuses`, `balances`, `engagements`, `wraps`, `routeCursors`, `pending`, `deadline`, `releasedTick`, `repEndTick`, `cooldowns`, `stamina`, `carrierMove`, `tipCooldown*`) from diagnostic-only fields (`diagnostics`, `committedSnapshot`, `projection`, `passDiag`). Because `decision`, `statuses`, `engagements`, `wraps`, and `routeCursors` only exist under `state.latent`, treating `latent` as diagnostic would leave core sim state ungated.
  2. **Tier-2 tolerances vs. engine thresholds:** `FootballPhysics.cs:59-62` uses `GroundToleranceMeters = 1e-4`, `OutsideToleranceMeters = 1e-4`, `ContactSpeedToleranceMetersPerSecond = 1e-4`, and `ContactTimeToleranceSeconds = 1e-6`. Tier-2 tolerances (`1e-4` position, `2e-4` velocity, `2e-6` time) are **equal to or wider than** those branch thresholds. Without implementing D-004 near-boundary flagging (currently unimplemented) and explicitly listing the predicate families checked for the `1e-4` margin (roll vs. chance, QB window vs. `minWindowScore`, contact/catch/boundary/goal-line thresholds), Tier-2 lockstep will suffer unflagged branch flips in Phase 2.
  3. **Tier-1 tolerances loose on basic ops and silent on subnormals / quaternion sign / signed zero:**
     - `2e-6` relative (~16 ULPs of `f32`) is too loose for Tier-1 `numerics.json` basic arithmetic (`dot`, `length`, `normalize`, `distance`, `lerp`), which should be exact or ≤ 1–2 ULPs; `3e-7` absolute masks errors on subnormal inputs (`float.Epsilon`).
     - Quaternion comparison (`golden-format.md:74`) does not state whether `q` and `-q` must match sign or are treated as equivalent orientations.
     - Signed zero (`-0.0` vs `+0.0`) is ambiguous between D-006 ("Canonical +0.0") and `golden-format.md:67` ("Signed-zero bits are recorded for diagnosis").

### P-4 · **Major** · Scripted-defense capture is structurally sound, with two Phase-2 caveats and major unexercised sim code paths
- **Where:** `src/OpenGridiron.Simulation/Kernel/MatchRunner.cs:546-615`, `src/OpenGridiron.Simulation/Intelligence/PlayRuntime.cs:229-671`, `src/OpenGridiron.Simulation/Contact/ContactRuntime.cs:451-2768`.
- **Audit of Question 2 (Are `plannedIntents[11..21]` sufficient to script defense under D-011?):**
  - **Yes — no hidden `DefenseCoordination` logic executes after `Plan`.** `MatchRunner.BuildStep` captures `_intents`, `_contactIntents`, `_commanded`, `_catchIntents`, and `playAction` immediately after `PlayRuntime.Plan` (after world-frame conversion) and before locomotion. Every post-Plan defender interaction in `ContactRuntime.Advance` (block shedding, pass-rush fatigue, tackling, reach tackles, airborne catch/deflection/interception sweeps, and loose-ball recovery) depends solely on committed poses, `contactIntents[11..21]`, `PlayDefenseInputs` (all captured), `resolved.ratings`, and `rng`.
  - **Caveat A (unaligned `resolved.defense` vs. aligned `resolved.ratings`):** Confirmed on `shotgun-bunch-spot-cover2-42` (`strengthCall: "Flip"`): `resolved.defense.slots[0..2]` retain unflipped `y = -3.4, -1.1, +1.1`, while `resolved.ratings.slots[11..13]` and `initial.players[11..21]` hold the aligned/flipped positions `y = +3.4, +1.1, -1.1`. `docs/golden-format.md` must specify that Rust initializes scripted defenders from `initial.players[11..21]` + `resolved.ratings`, not raw `resolved.defense`.
  - **Caveat B (carrier sprint gate after capture):** `MatchRunner.cs:577-585` clears `_intents[carrierSlot].Sprint` after `diagnosticPlan` capture, gated on `Owner.Value <= 11` (offense only). Rust must mirror this exact gate (including not applying it to defender interception returns where `Owner > 11`).
- **Unexercised sim paths in the 51-case corpus:** Even with scripted defense, the corpus produces **0 draws** at `Fumbles.cs:301` (`EvaluateThrowHit`), **0 draws** at `Fumbles.cs:445` (`Recovery`), **0 draws** at `ContactRuntime.cs:834` (`ResolveCarrierMove` — offensive `ContactIntent` is only `None` or `Block` across all 10,723 ticks), **0** interceptions/returns, **0** carrier OOB spots, and **0** QB scrambles. Passing all 51 goldens would still leave large swaths of `ContactRuntime`, `Fumbles`, `CarrierMoves`, `OffenseCoordination`, and `PlayOfficiating` completely unverified at Tier 2.

### P-5 · **Major** · Capture neutrality holds, but `manifest.v1.json` records a non-reproducible `sourceCommit`
- **Where:** `src/OpenGridiron.Simulation/Kernel/{MatchRunner,SplitMix64,PlayerLocomotion}.cs`, `src/OpenGridiron.Cli/GoldenTrace.cs:17`, `playlab/goldens/manifest.v1.json:4`.
- **Audit of Question 1 (Capture neutrality):** Verified clean. `SplitMix64.Recorder` (`[ThreadStatic]`, null by default), `PlayerLocomotion`'s `observe` delegate (null on all sim paths), and `MatchRunner`'s `DiagnosticPlan` copy perform no arithmetic, ordering, or RNG mutation. `GoldenTrace.Write` enables `IncludeDecisionDiagnostics = true`, which allocates diagnostic snapshots per tick but is stripped by `PlayRuntime.EncodeForHash` and verified hash-neutral by `GoldenTraceTests`.
- **Provenance bug:** `playlab/goldens/manifest.v1.json:4` records `"sourceCommit": "fc13ba954ce5662202d477154678b86bbe48cdf1"` — the Phase 0 commit *before* the `golden` CLI command existed (`acb53f8`). Anyone checking out `sourceCommit` cannot run `OpenGridiron.Cli golden` to reproduce the manifest. Regenerate `manifest.v1.json` against the committed Phase 1 SHA (all 51 trace hashes are identical at `5957e66`).

### P-6 · **Minor** · Tier-1 vector verification is incomplete (`finalState`, `numerics.json`, `libm.json`, `FootballPhysics.Align`)
- **Where:** `playlab/crates/playlab-cli/src/main.rs:38-99`, `playlab/crates/playlab-core/src/num.rs:123, 180`, `tests/OpenGridiron.Tests/Golden/{GoldenVectorTests,GoldenMathVectors}.cs`, `src/OpenGridiron.Simulation/Passing/FootballPhysics.cs:75-112`.
- **Issues:**
  - `playlab-cli rng-vectors` ignores `finalState` in `splitmix64.json` and never verifies `SplitMix64::state_after`.
  - `numerics.json` and `libm.json` are committed and `playlab-core::num` already implements those ops, yet no Rust test or CLI verifies `playlab-core::num` against them; `num.rs:123, 180` still carry `// GOLDEN-PENDING: numerics.json` comments. (Direct inspection of `numerics.json` confirms **both** `Vector3.Lerp` and `Vector2.Lerp` match `fma(a, 1-t, b*t)` bitwise in 87/87 cases on .NET 10 x64 FMA; `docs/golden-format.md:98` and D-033 should note `Vector2.Lerp` too.)
  - `ball.json` covers `FootballPhysics.Step` (11 cases) and `PredictPosition` (4 cases), but omits `FootballPhysics.Align` (including its vertical-direction roll-reference fallback at `FootballPhysics.cs:94-102`).

---

## 3. Architecture Concerns

### A-1 · **Major** · `GoldenJson` serializes `PlayState.committedSnapshot` every tick, bloating traces by ~45% (~10 MB/play uncompressed)
- **Where:** `src/OpenGridiron.Cli/GoldenJson.cs:58-62`, `src/OpenGridiron.Simulation/Intelligence/PlayRuntime.cs:23`.
- **Evidence:** On `empty-choice-cover1-42` (221 ticks), uncompressed trace JSON is **10.35 MB** (1.17 MB gzipped), implying ~500+ MB uncompressed across 51 cases. On tick 0 (45,413 bytes), `state.latent.play.committedSnapshot` alone is **20,344 bytes (44.8%)** — a complete duplicate of the `MatchSnapshot` (22 players, ball, contact projection, 22 assignments, and 22 diagnostics) already serialized in `state`, `latent.contact`, and `latent.play.diagnostics`. `latent.contact.projection` adds another 2,153 bytes/tick of duplicated projection data.
- **Fix:** Exclude `PlayState.committedSnapshot` (just as `GoldenJson.cs:59` excludes `PlayState.contact`) and `ContactState.projection` from `latent`, cutting Phase 2 trace I/O and JSON parse time roughly in half with zero information loss.

### A-2 · **Major** · `playlab/clippy.toml` leaves C#-divergent `core`/`std` float methods unbanned
- **Where:** `playlab/clippy.toml:2-23`, `playlab/README.md:73`.
- **Issue:** `README.md:73` instructs authors to use `num::{min_cs, max_cs, clamp_cs, round_ties_even, canon_zero}` instead of Rust's `min`/`max`/`clamp`/`round`. However, `clippy.toml` does **not** ban:
  - `f32::min`, `f64::min`, `f32::max`, `f64::max`, `f32::clamp`, `f64::clamp` — all exist in `core` (available inside `#![no_std]` `playlab-core`!) and differ from .NET `Math.Min`/`Max`/`Clamp` on `NaN` and signed zero.
  - `f32::round`, `f64::round` (ties away from zero in Rust vs. ties-to-even in C#!), `f32::round_ties_even`, `f64::round_ties_even`, `f32::ceil`, `f64::ceil`, `f32::floor`, `f64::floor`, `f32::powi`, `f64::powi`, and remaining `std` transcendentals (`asin`, `atan`, `sin_cos`, `hypot`, `log2`, `log10`, `exp2`, `cbrt`, `exp_m1`, `ln_1p`) which can creep into `std` crates (`playlab-cli`, future `playlab-batch`/`playlab-server`) or unit tests.
  - Note also that the C# simulation uses `Math.Ceiling`/`MathF.Ceiling`, `MathF.CopySign`, `MathF.BitDecrement`, and `MathF.Sign`, which `playlab-core::num` does not yet wrap.
- **Fix:** Add `min`, `max`, `clamp`, `round`, `round_ties_even`, `powi`, `ceil`, `floor`, and the remaining `std` transcendentals to `clippy.toml`'s `disallowed-methods` now so Phase 2 enforces D-006 mechanically.

### A-3 · **Major** · `DrawSite` mixes test variants into core and `DrawRecorder` omits actor context (D-008)
- **Where:** `playlab/crates/playlab-core/src/rng.rs:6-18`.
- **Issue:** `DrawSite` embeds harness-only variants (`Detcheck = 1`, `VectorCheck = 2`) into the core `#[repr(u16)]` enum that is documented as *"never renumber, only append"*, and `DrawRecorder<'a> = Option<&'a mut dyn FnMut(DrawSite, u64)>` lacks the actor ID required by D-008 (`(tick, site_id, actor_id, value)`). Changing `next_u64` / `next_unit_interval` later will require touching every RNG call site across 17k LOC of ported simulation.
- **Fix:** Add `actor: Option<u8>` (or a small `DrawActor` type) to `DrawRecorder` and RNG draw methods now before Phase 2 starts, and reserve a dedicated ID band (e.g., `>= 0xF000`) or separate enum/tag for non-simulation test sites.

### A-4 · **Minor** · Workspace portability & tooling friction (`detcheck.ps1`, `README.md` path, missing `num` ops)
- **Where:** `playlab/tools/detcheck.ps1:9-17`, `playlab/crates/playlab-detcheck/tests/native.rs:27`, `playlab/README.md:45`, `playlab/crates/playlab-core/src/num.rs:124-187`.
- **Issues:**
  - `detcheck.ps1` is PowerShell-only and hardcodes `'target/tmp/detcheck-native.json'`, which breaks on custom `CARGO_TARGET_DIR` or non-PowerShell CI runners. A `playlab-cli detcheck` subcommand (or explicit output path passed to a small Node script) would be cross-platform.
  - `README.md:45` tells users running from `playlab/` to pass `../playlab/goldens/vectors/splitmix64.json`, which assumes the parent repo layout and breaks after PlayLab moves to its own repo (D-024); use `goldens/vectors/splitmix64.json`.
  - Workspace isolation (D-024) is otherwise **clean**: zero references to `playlab/` in C# `.csproj`/`.sln` or Godot files, `playlab/NOTICE` is accurate, `playlab-core` is `#![no_std]` + `#![forbid(unsafe_code)]` with only exact-pinned `libm = "=0.2.16"`.

---

## 4. Coach UX Gaps

### C-1 · **Major** · Corpus is 17 isolated 1×1 pairings with zero cross-coverage stress testing
- **Where:** `playlab/goldens/corpus.v1.json`.
- **Issue:** Every one of the 17 offensive plays is paired with **exactly one** defensive play (3 seeds each). Not a single offensive play is evaluated against two different coverages.
- **Why coaches care:** The primary PlayLab workflow is testing a play *across coverages* (e.g., Mesh vs. Cover 1, Cover 2, Cover 3, Quarters, 2-Man; Inside Zone vs. 4-3 light box vs. Cover 0 heavy box; RPO vs. 1-high vs. 2-high) to see which shell breaks the concept and which read answers each look. The corpus should include a core concept × coverage matrix (e.g., 4–5 staple concepts × 4–5 coverages) rather than 17 single-coverage pairs.

### C-2 · **Major** · Staple coverages and offensive situations already in `content/base/plays/` are missing from the corpus
- **Where:** `playlab/goldens/corpus.v1.json` vs. `content/base/plays/`.
- **Missing defenses already in the repo:**
  - **2-Man** (`dime-two-man`) — critical man-under/2-deep test for slants, mesh, levels, verticals.
  - **Pattern-match / Split-field / Robber** (`base-34-seam-match`, `dime-palms-look`, `nickel-split-field`, `nickel-robber-bracket`, `nickel-three-high-quarters`).
  - **Simulated pressures & fire zones** (`nickel-slot-fire-three`, `nickel-double-mug-sim-two`, `dime-single-mug-sim-three`, `dime-cross-pressure`).
  - **Situational fronts/shells** (`goal-line-bear`, `cover4-prevent`).
- **Missing offensive concepts/situations already in the repo:**
  - **Goal-line & short-yardage** (`goal-line-fade`, `goal-line-power`, `goal-line-qb-sneak` at opp 1–3 yd line; corpus stops at opp 9–10 yd line).
  - **Backed-up / own-end-zone** (own 1–5 yd line — 0 cases).
  - **Pre-snap motion / jet sweep** (`shotgun-jet-motion`, `shotgun-jet-sweep`).
  - **Rollout / bootleg play action** (`pistol-boot-flood`, `singleback-pa-boot`, `pistol-offset-boot-corner` — all 3 corpus PA plays are pocket PA).
  - **Designed QB runs** (`shotgun-qb-draw`, `shotgun-qb-sweep`).
  - **Two-minute / sideline outs** (`two-minute-out`, `empty-quick-outs`).
  - **Classic Cover-2/Cover-3 beaters** (`shotgun-smash`, `singleback-curl-flat`, `singleback-post-corner`, `singleback-y-cross`).

### C-3 · **Major** · Unrealistic 0% completion rates across six flagship pass concepts (12/35 = 34.3% overall)
- **Where:** `playlab/goldens/manifest.v1.json` and all 51 exported traces.
- **Evidence:** Six pass plays (`empty-choice`, `shotgun-rb-screen`, `singleback-play-action`, `shotgun-verticals`, `shotgun-dagger`, `shotgun-levels`) combine for **0 completions in 18 runs (0/18)**. `shotgun-slants` completes 2/3 only via RB checkdown (0/3 to a slant WR). Some of this is unrealistic 1×1 matchup pairing (e.g., slow-developing `shotgun-dagger` tested exclusively against `nickel-double-mug-cover0` blitz), some is the RB screen bug (F-1), and some is the `2.28×` full-field dispersion knob (D-017). A corpus where flagship passing concepts never complete a ball neither looks credible to a coach nor exercises catch/YAC/contested-catch mechanics adequately.

### C-4 · **Minor** · Minimal strength-flip pairing and no down-and-distance scenario metadata
- **Where:** `playlab/goldens/corpus.v1.json`, `src/OpenGridiron.Cli/GoldenTrace.cs:107-110`.
- **Issue:** Only one matchup (`shotgun-bunch-spot-cover2`, 3 seeds) sets `strengthCall: "Flip"`, without a paired `Auto` run on the same play+seed to verify strength-call symmetry. Down-and-distance is hardcoded to 1st-and-10 (or goal-to-go), whereas coaches evaluate situational calls (3rd-and-short, 3rd-and-long, 4th-and-1) that also affect `PlayOfficiating` outcomes (first downs, turnover on downs).

---

## Summary Table

| ID | Category | Severity | Short description |
|---|---|---|---|
| P-1 | Port fidelity | **Blocker** | `detcheck` compares only FNV-1a-64 hash instead of canonical bytes (violates D-006/D-029) |
| P-2 | Port fidelity | **Blocker** | 52.4% of RNG draws collapse to `Quarterback.cs:668` (`BoundedNormal`) + missing D-008 actor ID |
| F-1 | Football | **Major** | `shotgun-rb-screen` never throws to RB (0/3) and lacks OL screen-release structure |
| F-2 | Football | **Major** | `shotgun-bubble-rpo` violates RPO / Ineligible-Downfield legality (2 m past LOS + downfield routes + run-blocking OL) |
| F-3 | Football | **Major** | Corpus has 0 INTs, 0 fumbles/recoveries, 0 safeties/touchbacks, 0 carrier OOB, 0 QB scrambles |
| F-4 | Football | **Major** | All 51 cases run at center (`resolved.ballSpotYMeters = 0`), nullifying field/boundary hash geometry |
| P-3 | Port fidelity | **Major** | `golden-format.md` contradicts D-001 on `state.latent`, lacks D-004 predicate list, leaves quat sign / signed-zero / Tier-1 precision loose |
| P-4 | Port fidelity | **Major** | Scripted-defense capture is sound, but unaligned `resolved.defense` caveat + major unexercised sim paths remain |
| P-5 | Port fidelity | **Major** | `manifest.v1.json` records Phase 0 `sourceCommit` (`fc13ba9...`) before the exporter existed |
| A-1 | Architecture | **Major** | `PlayState.committedSnapshot` serialized every tick, inflating traces by ~45% (~10 MB/play) |
| A-2 | Architecture | **Major** | `clippy.toml` leaves `min`/`max`/`clamp`/`round`/`powi`/`ceil`/`floor` and other std transcendentals unbanned |
| A-3 | Architecture | **Major** | `DrawSite` mixes test variants into core enum; `DrawRecorder` omits D-008 actor ID |
| C-1 | Coach UX | **Major** | 17 isolated 1×1 pairings with zero cross-coverage matrix |
| C-2 | Coach UX | **Major** | Missing 2-Man, match/split-field, sim pressures, goal-line, backed-up, motion/jet, bootleg PA, QB runs, two-minute outs |
| C-3 | Coach UX | **Major** | Six flagship pass plays go 0/18 completions (12/35 = 34.3% overall) |
| F-5 | Football | **Minor** | `empty-choice` drops 5th read by seed parity (queued D-014) and goes 0/3 |
| F-6 | Football | **Minor** | `GoldenTrace.Classify` hardcodes 1st-and-10, omits `FumbleForced` / defensive safety, emits `-0.0` yards |
| P-6 | Port fidelity | **Minor** | `playlab-cli` ignores `finalState`, doesn't verify `numerics.json`/`libm.json`; `ball.json` omits `FootballPhysics.Align` |
| A-4 | Architecture | **Minor** | `detcheck.ps1` PowerShell/target-dir coupling; `README.md` relative path breaks after repo split (D-024) |
| C-4 | Coach UX | **Minor** | Only 1 flipped-strength case (unpaired with `Auto`) and no down-and-distance corpus metadata |
