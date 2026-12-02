# PlayLab Phase 0 — C# engine audit

Baseline: `main` @ `573de62`, branch `playlab/phase-0`. Source-only audit plus one full test run. Detail and file:line citations live in `docs/review/phase-0-notes/`:
[kernel-movement](review/phase-0-notes/kernel-movement.md) ·
[offense-playformat](review/phase-0-notes/offense-playformat.md) ·
[defense-ai](review/phase-0-notes/defense-ai.md) ·
[contact-outcomes](review/phase-0-notes/contact-outcomes.md) ·
[inventory](review/phase-0-notes/inventory.md).
This file is the summary. When the two disagree, the notes are more precise.

## 0. Corrections to the PlayLab brief

| Brief says | Actual |
|---|---|
| "Godot 4, C# engine" with play physics | The simulation is a **pure .NET 10 library** (`src/OpenGridiron.Simulation`, Apache-2.0, about 38k LOC). No Godot dependency, and architecture tests enforce that. Godot is only the GPL presentation client. |
| "deterministic headless sim" | True within one build/runtime/OS. **Cross-OS/arch bitwise parity was never established** (`docs/milestones/M0-04-kernel.md:38`, ADR-021). |
| Godot physics vs custom movement | **No Godot/Jolt physics affects outcomes.** `project.godot` selects Jolt, but no physics nodes exist. The tackle "ragdoll" is a client-only XPBD solver. |
| "play/playbook data format" | Exists (`content/base/plays/*.json`, schemaVersion 1, 57 offense + 26 defense). It is validated only in C#, with no JSON Schema file. |
| "defensive AI (zone + man)" | Exists, but coverage *behavior* is mostly C# heuristics. Data supplies alignment, assignment kind, target slot and zone landmark only. |

## 1. Architecture map

```
ExhibitionMatch (game admin, 60 Hz, 4 RNG streams, clocks, downs, penalties)
  └─ per snap: PlayDrill.Create → new MatchRunner (single writer)
       tick: collect cmds (asc PlayerId) → plan AI intents (PlayRuntime → Offense/DefenseCoordination)
             → PlayerLocomotion (asc EntityId) → ContactRuntime.Advance
                 (swept contact detect → block/tackle/wrap → passive solver → ball: snap/hold/release/
                  FootballPhysics.Step/catch-contest/fumble/recovery → clamp)  ← mutates poses in place
             → events → immutable MatchSnapshot → publish
  Kicking: KickingPhysics.Resolve (whole flight) or LiveKickPlay (per tick)
CLI: simulate/record/replay/verify (drill only), play(-verify), passing, contact, exhibition(-batch/-replay)
```

The PlayLab single-play scope is `MatchRunner` + `PlayRuntime` + `ContactRuntime` + `Passing` + `Intelligence`. Exhibition, Strategy, Stats, Teams and most of Kicking (about 18k LOC) are out of scope for v1.

## 2. Algorithms in plain terms

- **Movement.** Planar semi-implicit Euler in SI units. Position and velocity are f32 (`System.Numerics`), heading is f64. Turn rate shrinks with speed. A plant/grip model handles cuts. Side speed is capped at 63% and backpedal at 48%, and sprint needs heading alignment ≥ 0.8. Momentum survives a lowered cap. The only boundary is a practice-rectangle clamp.
- **Ball.** Implicit-midpoint integration with quadratic drag at fixed 1/120 s substeps (two per tick). There is no lift, Magnus or wind, and spin is cosmetic. The QB solves launch velocity with up to 9 correction iterations plus a golden-section flight-time search, then applies seeded dispersion (sum of 3 uniforms).
- **Contact.** Swept 2D discs (0.2–0.6 m), with manifolds sorted by (fraction, slot, slot). Blocks resolve with deterministic leverage scores and no RNG. Tackles take 1 draw per attempt/sustain plus 1 per active carrier move. Non-engaged pairs go through a 4-pass sequential-impulse solver.
- **Catch.** There is no precomputed catch point. A swept closest-approach envelope test runs each tick, and the earliest eligible fraction wins. Then there is one seeded roll per attempt (`Pow(quality, 0.35)`). Contested catches are ordered by (fraction, distance, PlayerId), and the defender residual drives PBU/INT.
- **Play end.** Downed, slide or dive, sack, out of bounds, TD, incompletion, or a tick/distance limit.
- **Offense.** Routes are 9 fixed polyline shapes scaled by `depthMeters`, with corner-speed braking. There are no option routes. QB reads unlock with time, **capped at 4 reads**, and scored throwing windows decide the throw. The QB has checkdown and scramble logic. Run blocking schemes are inferred from the carry zone. Pass protection uses 3-tier Hungarian matching.
- **Defense.** `DefenseCoordination` drives each defender from the prior committed tick.
  - **Man:** fixed or nearest target, with help-relative shade (0.45 m outside with post help, otherwise 0.50 m inside). Cushion and cut lag are reaction-scaled.
  - **Zones:** each defender picks its single best threat each tick. Seams are carried to about 11.8 m, then a `ZoneHandoff` is emitted.
  - **Missing:** pattern-match state, receiver numbering, and coordinated pass-off.
  - **Rush:** stunts come from a seeded ~25% end-crash/DT-loop.

## 3. Non-determinism sources (ranked)

1. **Platform libm.** `Math/MathF` `Atan2/Sin/Cos/Tan/Acos/Exp/Pow/Log` call the OS C runtime. `atan2/cos/sin` run on every moving player every tick and feed heading → speed caps, so ULP drift compounds.
2. **Hashes are .NET-JSON-dependent.** Play, contact and passing hashes plus content digests serialize with `System.Text.Json` (`"R"` formatting). Only the raw `OGK1/OGK2` checkpoint bytes are portable.
3. **Rounding.** About 20 `MathF.Round` sites use banker's rounding (half-to-even), while Rust `round()` is half-away-from-zero.
4. **Mixed f32/f64 expression shapes.** For example `(float)(1.0/rate)` vs `1f/rate`, and float accumulation in `AdvanceFlight`.
5. **`System.Numerics`.** `Vector`/`Quaternion` helper internals may use SIMD paths (UNVERIFIED). They must be reimplemented as explicit scalar code and golden-tested.
6. **RNG draw order is semantic.** Draws are conditional on events, so a tiny position difference can change the draw count and diverge the whole tail.

Clean areas: no wall clock, async, `Random`, `GetHashCode` or Dictionary/HashSet iteration in sim paths. Every unstable sort has a total tie-break. Three `OrderBy` sites without an explicit tie-break (PlayFlip, DepthChartResolver) are outside the PlayLab scope.

## 4. Pro-only hard-coding (blocks the multi-format goal)

- **Field.** `FieldDimensions.Reference` (NFL), the 70 ft 9 in hash, and re-hard-coded clamps (±22/23 m, 46/48/112 m) in `ReceiverRoutes` and `DefenseCoordination`. There is no college/NFHS hash. Defense ignores ball spot and hash.
- **Roster.**
  - 11 slots max, exactly 11 per side.
  - QB = slot 0/ID 1, offense = slots 0–10.
  - 7 on the line of scrimmage.
  - Eligibility is approximated by a box heuristic.
  - Sparse slot IDs resolve by index (bug).
- **Rules.**
  - `RulesetCatalog.Pro2025` exists, but a second tier of literals lives in code: 7-yd hold, 5/10-yd penalties, 35-ft uprights, the 900 s quarter, 60 Hz.
  - The catch in-bounds check is one interpolated torso point. There is no 1-foot vs 2-feet rule.
  - Not modeled: illegal contact, 12 men, OPI, roughing. `DefensiveHolding` is a dead enum value.
- **Formats with no path at all:** 5v5 flag (flag pull, no blocking, no rush/rush line), 7v7 (no rush, pass clock), 8-man (field 40 yd wide by 80 yd).

## 5. Known bugs and correctness gaps (candidates for `reference-fixed`)

| Sev | Area | Issue | Where |
|---|---|---|---|
| High | Defense | Dime Two Man safeties (y = ±11 with the `Man` shell) miss every deep branch, fall into underneath logic, and settle at about 10.5 m despite 18 m landmarks | `DefenseCoordination.cs:780-960` |
| High | Defense | No coordinated crosser pass-off or vertical ownership. Two defenders can cap one vertical while another runs free | `DefenseCoordination.cs:786-991` |
| High | Defense | Sparse slot IDs resolve by index, not identity | `PlaybookLoader.cs:346-465` |
| High | Offense | 5th primary receiver is unreachable (`unlockedReads` ≤ 4) | `OffenseCoordination.cs:230-242` |
| High | Offense | A behind-LOS `Scramble` trace falsely blocks forward passes | see offense notes §5 |
| High | Offense | `MotionTiming.AtSnap` teleports with zero snap velocity | see offense notes §5 |
| High | Contact | Scrimmage suppresses down-moment `TackleStrip` fumbles (`endedBeforeBall = scrimmage.HasValue`) | `ContactRuntime.cs:628` |
| High | Contact | `simultaneousCatchToOffense` uses the unscaled drill probability plus extra draws in full-field contests | contact notes §6 |
| High | Rules | A defensive fumble out of bounds through offense's end zone awards a touchback to the defense | contact notes §6 |
| Med | Offense | Play-local `endLineLimit = 46 m` breaks red-zone routes; systematic under-lead | offense notes §5 |
| Med | Defense | Fixed man help, generic robber/Palms, ball reaction can empty the shell, run fits are geometry presets | defense notes §3 |
| Med | Rules | `CheckFalseStart` is never wired; no detectors for defensive holding or intentional grounding | contact notes §4 |
| Low | Defense | Leash/clamp boundaries inconsistent (±23 vs ±24.384 m) | defense notes §3 |
| High* | Defense | *Added at Gate 0 review (Gemini).* Fixed `targetSlot` man assignments are re-aligned only for mirrored calls, so on left-strength formations nickel/dime DBs can start far from their man | `DefensiveStrength.cs:188` |
| Major* | Defense | *Added at Gate 0 review (Gemini).* Man cut lag is stateless and fires on any lateral stem (> 3.2 m/s at > 2.5 m depth), not just at the break | `DefenseCoordination.cs:703-712` |
| Major* | Ball/catch | *Added at Gate 0 review (Codex).* The catch test compares a ball sweep truncated at a boundary against a full-tick player sweep | `FootballPhysics.cs:425`, `Catching.cs:68` |

These are static findings and were not reproduced at runtime. Phase 1 must reproduce each with a failing fixture before fixing it on `reference-fixed`.

## 6. Test coverage

There are 1,240 test methods (1,066 Fact / 174 Theory) in 176 files. **`dotnet test` @ 573de62: 2,341 passed, 0 failed, 0 skipped, 5 m 48 s** (run by the inventory delegate). The contact/rules/catching subset ran 342/342 in 37 s.

Gaps:
- Dime Two Man halves
- crosser handoffs
- 5-wide progression
- `AtSnap` velocity
- red-zone end-line clamp
- scrimmage TackleStrip
- defense-fumble touchback
- sparse slot IDs
- non-11-man anything
- cross-OS hash comparison

## 7. Performance baseline (from repo docs, not re-measured)

- 22-player live contact: p50 90 µs/tick, about 10.8 KB/tick (Ryzen 7 5800H, .NET 10).
- A 6 s play is about 360 ticks, so roughly **30 ms per play** in C#.
- The exhibition also JSON-serializes and SHA-256 hashes state every tick. That cost is unmeasured and excluded from the numbers above.
