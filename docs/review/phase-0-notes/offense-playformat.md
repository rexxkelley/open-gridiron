# Phase 0 Audit: Offense & Playbook Format

Read-only audit of offensive simulation, passing, and playbook data in `open-gridiron-playlab` for a planned Rust port.

---

## 1. Play / Playbook Data Format

### Versioning, Layout & Schemas
- **Playbook format**: JSON documents in `content/base/plays/` (84 total: 57 `*.offense.json`, 26 `*.defense.json`, plus 2 negative fixtures in `invalid/`).
- **No JSON Schema for playbooks**: `content/schemas/` only contains `manifest-v1.schema.json`, `field-v1.schema.json`, and `players-v1.schema.json` (M0-08 content pack). Playbooks are validated solely by `PlaybookLoader.cs` and `PlayDefinition.Validate()` (`IntelligenceContracts.cs:186-268`).
- **Versioning**: `schemaVersion` must equal `PlayDefinition.CurrentSchemaVersion` (`1`, `IntelligenceContracts.cs:123`; checked at `PlaybookLoader.cs:195-201`). Canonical digest prefix is `og-playbook-v1` (`PlaybookLoader.cs:20, 86-148`). Max document size is 256 KiB, strict JSON (no comments/trailing commas, max depth 32, duplicate/unknown keys rejected; `PlaybookLoader.cs:23, 33-38, 569-584`).

### Schema Fields (`PlaybookLoader.cs:184-490`, `IntelligenceContracts.cs:10-318`)
- **Root (`PlayDefinition`)**:
  - `id` (required): lowercase slug `[a-z0-9-]`, 1-64 chars, no leading/trailing `-` (`PlaybookLoader.cs:512-535`).
  - `schemaVersion` (required): `1`.
  - `name` (required): 1-80 chars, trimmed, no control chars (`PlaybookLoader.cs:540-557`).
  - `shotgun` (required `bool`): snap alignment flag.
  - `kind` (optional, default `Pass`): `Pass | Run` (`PlayKind`, `IntelligenceContracts.cs:26`).
  - `shell` (optional): `Man | Cover2 | Cover3` (`CoverageShell`, defense-only in practice).
  - `concept` (optional, default `Standard`): `Standard | PlayAction | Bootleg | RunPassOption` (`PlayConcept`, `IntelligenceContracts.cs:32`). Cross-checked against `kind` (`PlaybookLoader.cs:243-249`: `PlayAction`/`Bootleg` require `Pass`; `RunPassOption` requires `Run`).
  - `readTargetSlot` (optional, default `-1`, range `-1..21`): single receiver slot for RPO read (`PlaybookLoader.cs:232-241, 259-280`).
  - `motion` (optional array, **length must be exactly 1** if present, `PlaybookLoader.cs:296-322`): `{ slot, alignmentMeters: {x, y}, timing?: "Shift" | "AtSnap" }`.
  - `slots` (required array, 1..11 entries, `PlaybookLoader.cs:327-380`): `{ slot (0..21), role (PositionRole), alignmentMeters: {x, y}, eligible (bool) }`. At most one `Quarterback` (`PlaybookLoader.cs:373-377`); offense loader requires exactly one (`PlaybookLoader.cs:62-63, 492-510`). Alignment bounds: `|x| <= 60`, `|y| <= 40`.
  - `assignments` (required array, 1:1 with `slots`, `PlaybookLoader.cs:382-479`): `{ slot, kind (AssignmentKind), route? (RouteKind, default Slant), targetSlot? (-1..21), zoneCenter? ({x, y}), depthMeters? (-5..40) }`.

### How Football Concepts Are Expressed
- **Formations**: Not a first-class entity. Expressed per play by explicit `{x, y}` meter coordinates (LOS = `x: 0`, offense attacks `+X`, `+Y` is offense left) and `role`/`eligible` flags on all 11 `slots`.
- **Routes**: Closed 9-value enum `RouteKind` (`Slant, Streak, Curl, Out, Dig, Post, Corner, Flat, Drag`; `PassingContracts.cs:13`) plus a single scalar `depthMeters` used to scale canonical polylines (`ReceiverRoutes.cs:202-225`). **No option routes, choice routes, stem releases, or custom waypoints.**
- **Motion**: At most one `PlayMotion` entry with destination `alignmentMeters` and `timing` (`Shift` vs `AtSnap`), displacement clamped to `0.5m..12m`, destination `x <= 0`, and `AtSnap` cannot move forward (`IntelligenceContracts.cs:61-82, 275-317`).
- **Blocking assignments**: Only generic `PassProtect`, `RunBlock`, or `CheckRelease` on `assignments`—no gap/man/zone/pull/combo target is authored in JSON. Run lane is inferred from the `Carry` assignment's `zoneCenter` (`OffensePolicy.Blocking.cs:1036-1054`).
- **QB read progression**: **Not authored in JSON** (except `readTargetSlot` for RPOs). Derived at runtime from `PassRoute` `depthMeters` and match seed (`OffenseCoordination.cs:1142-1199`).

### Real Example (Trimmed): `content/base/plays/shotgun-doubles-rpo-slant.offense.json`
```json
{
  "id": "shotgun-doubles-rpo-slant",
  "schemaVersion": 1,
  "name": "Gun Doubles Slant RPO",
  "shotgun": true,
  "kind": "Run",
  "concept": "RunPassOption",
  "readTargetSlot": 5,
  "slots": [
    { "slot": 0, "role": "Quarterback", "alignmentMeters": { "x": -5.2, "y": 0 }, "eligible": false },
    { "slot": 1, "role": "RunningBack", "alignmentMeters": { "x": -5.75, "y": -1.65 }, "eligible": true },
    { "slot": 5, "role": "Receiver", "alignmentMeters": { "x": -1.23, "y": -7.65 }, "eligible": true },
    { "slot": 6, "role": "Center", "alignmentMeters": { "x": 0, "y": 0 }, "eligible": false }
  ],
  "assignments": [
    { "slot": 0, "kind": "Carry", "targetSlot": 1, "zoneCenter": { "x": 1.2, "y": 0.8 }, "depthMeters": 9 },
    { "slot": 1, "kind": "Carry", "zoneCenter": { "x": 1.2, "y": 0.8 }, "depthMeters": 9 },
    { "slot": 5, "kind": "PassRoute", "route": "Slant", "depthMeters": 4.5 },
    { "slot": 6, "kind": "RunBlock" }
  ]
}
```
*(Base pack distribution: 34 Pass [23 default + 11 explicit], 23 Run; 44 Standard, 6 PlayAction, 4 RunPassOption, 3 Bootleg; 2 motion plays: 1 `Shift`, 1 `AtSnap`.)*

---

## 2. Offense Algorithms in Plain Terms

### Route Running (`ReceiverRoutes.cs`, `PlayRuntime.cs:391-425`)
- **Geometry & scaling**: 9 fixed 4-to-5-point polylines authored for `+Y` (left) alignment (`ReceiverRoutes.cs:31-105`), mirrored in `Y` when `anchor.Y < 0` (`ReceiverRoutes.cs:731`). `ScaledWaypoints` scales `X` by `clamp(depthMeters / canonicalDepth, 0.55, 2.25)` and `Y` by `clamp(0.65 + 0.35 * scaleX, 0.8, 1.55)` for diagonal routes (`Post, Corner, Slant, Drag`; `ReceiverRoutes.cs:202-225`).
- **Break points & speed**: Cursor advances when within `ArrivalRadiusMeters = 0.45m` (`ReceiverRoutes.cs:20, 711-726`). At interior vertices, `CornerSpeed` computes turn angle via `MathF.Acos` and maps it to a step-function speed cap (`20, 6.5, 4.0, 2.6, 1.4, 0.7 m/s`; `ReceiverRoutes.cs:734-761`). Approach speed uses kinematic braking `sqrt(cornerSpeed^2 + 2 * braking * dist)` (`ReceiverRoutes.cs:389-396`).
- **Post-break continuation & zone sit**: Non-`Curl` routes continue past their last waypoint along the final segment vector, turning upfield if `|Y| > 22m` and capping at `X = 46m` (`ReceiverRoutes.cs:311-346`). `Curl` stops at the final point and shifts up to `1.8m` away from defenders within `2.6m` (`ZoneSitAdjustment`, `ReceiverRoutes.cs:347-360, 518-546`).
- **Ball tracking**: When targeted (or any eligible receiver within `7m` of a tipped pass, `PlayRuntime.cs:392-395`), `InterceptWithTime` samples `t = 0.06..3.00s` in `0.06s` steps against `FootballPhysics.PredictPosition`, picking the best chest-height (`0.72 * height`) reachable point (`ReceiverRoutes.cs:128-197`), then paces speed/braking to avoid overshooting (`ReceiverRoutes.cs:272-304`).

### QB Progression, Read Logic & Throw Decision (`OffenseCoordination.cs:100-415`)
- **Concept branches**: RPO (`PlanRunPassOption`, `717-811`), Bootleg (`PlanBootleg`, `840-908`), Play-Action fake sell (`140-147`, duration from `PlayActionFake.SellTicks`: `30..54` ticks, `PlayActionFake.cs:48-58`), and Designed Runs (kneel, RB handoff, QB draw/sweep, `150-168`).
- **Dropback & timing**: `ComputeConceptTiming` (`1050-1096`) buckets plays by shallowest/deepest route into quick (`<=6.5m`), intermediate, or deep (`>=17m`), setting `dropTicks` (20-86), `dropDepth` (3.3-6.7m), and `firstReadTick` (74-150, +8 on full field, adjusted by `ReactionSpeed`).
- **Pressure & hot reads**: `AnalyzePocketPressure` (`1483-1566`) computes nearest rusher, time-adjusted `effectivePressure = dist - closing * 0.12`, interior/left/right threats, and `trapped`. `FreeRusherArrivalSeconds` (`1573-1603`) triggers `hotRusher` based on QB `Awareness`. Urgent pressure unlocks all 4 reads immediately and relaxes window thresholds.
- **Safety shell read**: `ReadSafeties` (`1343-1362`) classifies committed defender positions into `Zero`, `MiddleOpen` (2-high), or `MiddleClosed` (1-high). Adds `Awareness * ShellReadBonus` (`1368-1384`) and `ReceiverTrust` (`±0.2`, `1414-1417`) only to **rank** already-open receivers, never to force throws below `minWindowScore`.
- **Sequential progression**: `BuildProgressionOrder` (`1142-1199`) sorts up to 5 `PassRoute` receivers by `depthMeters` (seed bit 0 flips `>=10m` routes to high-low). Reads unlock every `progressionDwell = clamp(round(24 - 10 * ReactionSpeed), 12, 24)` ticks, capped at 4 (`228-238`).
- **Window evaluation (`EvaluateThrowingWindow`, `1201-1337`)**: Predicts receiver position via `ReceiverRoutes.PredictForPlay`, estimates defender closing and throwing-lane congestion (`1.35m` half-width), rejects if `projectedSeparation < separationFloor` (`0.90m` urgent / `1.58 - 0.28 * RiskTolerance`), and scores `min(sep, 5.5)*0.85 + depthReward + anticipationBonus + progressionBonus - laneRisk*awareness - distancePenalty`. Style: `Lob` if deep & `>=30m`, `Bullet` if `<=22m` & tight/quick/urgent, else `Touch`.
- **Fallback chain**: Primary throw -> Checkdown (`CheckRelease` or released PA back, `322-340, 1421-1481`) -> Escape/Scramble (`342-361, 1700-1758`) -> Emergency hot release (`<=18m`, `sep >= 0.75m`, `365-405`) -> Hold/PocketPresence (climb/slide, `407-414, 1660-1698`).

### Throw Targeting, Lead & Ballistics (`Quarterback.cs`, `ContactRuntime.cs:1684, 2340-2391`)
- **Preparation**: `PreparationTicks` = `ceil((0.48 - 0.32 * ReleaseSpeed) * tickRateHz)` (`Quarterback.cs:45-56`).
- **Route lead**: `ContactRuntime` (`2340-2391`) runs a 3-pass fixed-point loop between `Quarterback.EstimateFlightSeconds` and `ReceiverRoutes.PredictForPlay`, converting the projected point into a synthetic constant velocity passed to `Quarterback.Plan`.
- **Ballistic solver (`Quarterback.cs:277-539`)**: Uses golden-section search (13 iters) to find minimum-speed flight time, binary search (18 iters) for minimum feasible time, then targets a style-specific flight time (`StyleFlightSeconds`, `425-466`: flat `Bullet`, driven-to-22°-arc `Touch`, driven-to-40°-arc `Lob`). `RequiredVelocity` (`481-539`) solves drag+gravity via 9 fixed-point residual iterations against `FootballPhysics.PredictPosition`. Unreachable aims fall back to a 3-stage elevation angle sweep (`BestApproximation`, `541-595`).
- **Lead & dispersion**: `Quarterback.Plan` (`139-179`) refines aim 3 times with `receiverVelocity * seconds * (0.55 + 0.45 * Anticipation)`, then applies `Disperse` (`603-670`): 3-uniform approximate normal (`BoundedNormal`) in yaw, pitch (`0.56x`), and speed, scaled by `Accuracy`, `Mechanics`, `MovingAccuracy`, `Footwork`, `OrientationSensitivity`, distance, `pressureFactor`, `styleFactor`, and `fullFieldDispersionScale` (`2.28f` in `ContactRuntime.cs:1688`).

### Catch Resolution (`Catching.cs`, `ContestedCatching.cs`)
- **Sweep & envelope (`Catching.Check`, `Catching.cs:42-168`)**: Sweeps ball `[from, to]` against moving player `[previous, current]` to find closest planar fraction `t in [0,1]`, clamped to vertical reach `[0.18m, height + 0.85 * reach]`. Rejects if `horizDist > reach (0.35..1.2m)`, out of height band, `alignment < cos(105°) = -0.2588` (outside `0.35m` body radius), or `relSpeed > 14 + 12 * tracking`. Quality = `0.4*horiz + 0.2*vert + 0.2*align + 0.2*speed`.
- **Base probability (`Catching.ExecutionChance`, `Catching.cs:191-197`)**: `clamp(clamp(hands*1.15, 0, 0.98) * (0.62 + 0.38 * quality^0.35) * (0.88 + 0.12 * tracking), 0, 0.98)`. Consumes exactly 1 `SplitMix64` draw per eligible attempt.
- **Contested arbitration (`ContestedCatching.cs:140-295`)**: Sorts all eligible non-downed players by `(fraction, distance, playerId)`. Contact-impaired player immediately ends the contest (`ContactIncompletion`, 0 draws). On full-field plays (`fullFieldContest == true`):
  - Offense with defender contester: `chance *= 0.50`.
  - Uncontested offense: `(1 - (1 - chance)^1.6) * TightWindowFactor(nearestDef, throwDist)` (`TightWindowFactor`, `395-408`, penalizes up to 45%-80% within `2.5..4.0m`).
  - Defender: `clamp(chance * 1.25, 0, 0.72)`.
  - Simultaneous catch (`|deltaFraction| <= 0.0001`): checks next opposite-side candidate; if both succeed, tie goes to offense (`243-258`).
  - Failed defender reuses the same draw's residual `(roll - chance)/(1 - chance)` for `ShouldDeflect` (`sqrt(hands) * (0.56 + 0.36*quality + 0.22*anticipation)`, cap `0.95`, `426-442`) and computes bounded `DeflectionVelocity` (`449-510`, speed retention `0.35..0.85`).

### Run Game & Pass Blocking Assignments (`OffensePolicy.Blocking.cs`)
- **Scheme inference**: No explicit blocking scheme in JSON. Inferred from play structure: `HasLeadBack` (FB with `RunBlock`, `793-807`), `IsPullGuard` (backside Guard when `hasLead && |lane.Y| in (2.5, 5]`, `809-811`), `isOutsideRun` (`!hasLead && |lane.Y| > 2.5m`, `58`), `isQbDraw` (`Shotgun && |lane.Y| <= 2.5m && HandoffSlot < 0`, `OffenseCoordination.cs:91-93`).
- **Multi-stage assignment (`AssignBlocks`, `32-392`)**:
  1. **Lock active engagements**: Keep existing `Contact.Engagements` so linemen don't abandon live blocks (`163-185`).
  2. **Pass protection (Hungarian matching)**: `AssignProtection` (`410-602`) groups unclaimed threats into 3 tiers (`LineRusher <= 2.2m`, `DepthRusher` closing `>1.5 m/s` within ~25°, `PossibleRusher`) and runs an exact O(n³) Hungarian algorithm (`MinimumCostMatching`, `653-733`) with `ProtectionSlide` biases (`Left/Right/Center`, `127-133`), `BigOnBigPremium` (OL over TE), and `CheckRelease` RB participation during ticks `< 41`.
  3. **Run blocking (greedy)**: Assigns remaining unique threats by lowest cost (`distance + 0.22*laneOffset + (lead/pull ? 0.95 : 0.28)*laneDist + outside/lead biases`, `141-159, 194-231`). Initial combo blocks restrict OL to `X <= 2.65m` before `ZoneClimbTick = 19` (`146-148`).
  4. **Double-team / help**: Unassigned OL (or spare pass protectors) double-team nearest pocket/run threat within `3.6m`, preferring unengaged rushers (`236-301`).
  5. **RB blitz pickup / chip**: `CheckRelease` RB picks up unblocked/beaten rushers or chips edge rushers before releasing at `CheckReleaseTicks = 42` (`305-391`).
- **Execution (`PlanAssignedBlock`, `816-997`)**: Parabolic pocket landmarks (`PocketSetLandmark`, `1026-1032`), QB-draw 14-tick pass-set sell (`859-871`), pulling-guard heel-clearing path (`873-881`), second-level climb when no defender is assigned (`894-903`), and leverage positioning (reach/seal on outside runs, drive/combo inside, inside-shoulder mirror in pass pro).

---

## 3. Data vs Hard-Coded in C# & Editor Gaps

| Concept | In JSON Data | Hard-Coded in C# |
|---|---|---|
| Formation | Per-slot `{x, y}`, `role`, `eligible`, `shotgun` | No reusable formation library, personnel groupings, or flip/mirror metadata |
| Routes | `RouteKind` (9 enum values) + `depthMeters` | All 9 polylines (`ReceiverRoutes.cs:31-105`), scaling clamps, corner speeds, `Curl` sit-only rule, post-break continuation |
| Hot Routes | None (runtime override via `WithRoute`) | Fixed route-to-depth table (`HotRouteRules.cs:106-118`) and 3 preference lists (`20-22`) |
| QB Progression | `readTargetSlot` (RPO only) | Entire progression order (`BuildProgressionOrder`), dropback depth/ticks (`ComputeConceptTiming`), read dwell, shell bonuses, bootleg flood order |
| Run Blocking | `RunBlock` kind + `Carry.zoneCenter` | Pull guard detection, lead-back detection, combo-to-climb tick (`19`), outside-zone threshold (`2.5m`), draw pass-set (`14` ticks), slide math |
| Pass Protection | `PassProtect` / `CheckRelease` | Parabolic pocket landmarks (`1026-1032`), 3-tier rusher classification, `CheckReleaseTicks = 42`, chip rules |
| Play-Action / Boot | `concept` enum + back `Carry` | Sell duration formula (`30..54` ticks), mesh offset, carry-out ticks (`36`), boot landmark (`±7.2m`), boot read/keep ticks (`42`/`102`) |
| Motion | 1 `PlayMotion` `{slot, alignmentMeters, timing}` | Pre-snap teleport only; no motion path, speed, or live-snap velocity |
| Ball Carrier | `Carry.zoneCenter` | 7-angle steering fan, cutback utility weights, `CarryAssistTicks = 45` |

### What a Coach-Facing Play Editor Would Need (Unsupported Today)
1. **Custom route trees & option/choice routes**: Arbitrary waypoints, break-point speeds/cuts, sit-vs-continue flag, stem release (inside/outside), and coverage-triggered option branches (e.g., squat vs bail, MOFO vs MOFC).
2. **Explicit QB progression & timing**: Ordered read list `[slot1, slot2, ...]`, alert/hot tags, dropback type (3/5/7-step, sprint-out, roll side/depth), and explicit checkdown priority.
3. **Explicit blocking schemes**: Assignment target/gap/technique (Base, Reach, Down, Pull-Kick, Pull-Wrap, Combo-to-LB, Wham, Slide-Left/Right, Half-Slide, Chip-and-Release) instead of guessing from `lane.Y` and `PositionRole.Fullback`.
4. **Reusable formations, personnel & strength**: Named formations, personnel packages (11, 12, 21, etc.), hash-relative/boundary-vs-field alignment, and play mirroring.
5. **Real motion**: Motion path, speed, orbit/jet/return/shift types, and snap-trigger timing relative to motion progress.
6. **Playbook metadata & situational tags**: Tags for down/distance, red zone, two-minute, hashes, and play-action/RPO pairings.
7. **Authoritative JSON Schema** for plays (currently absent from `content/schemas/`).

---

## 4. Pro-Only / 11-Man Hard-Coding

- **Player & slot counts**:
  - `PlaybookLoader.MaximumSlots = 11` (`PlaybookLoader.cs:25`), `PlayDefinition.Validate` requires `1..11` (`IntelligenceContracts.cs:190`), `PlayOptions.Validate` requires `UsesFullField => Offense.Slots.Count == 11` (`IntelligenceContracts.cs:627`).
  - `PlayRuntime.OffenseCount = 11` (`PlayRuntime.cs:35`), `OffensePolicy.OffenseSlotCount = 11`, `OpponentCount = 11` (`OffensePolicy.Blocking.cs:10-11`), `OffensePolicy.cs:67` (`playerSlot > 10`).
  - Slot bounds `0..21` and `PlayerId` `1..22` baked into `PlaybookLoader.cs:236, 311, 347, 411, 435`, `IntelligenceContracts.cs:40, 75, 94, 141, 238, 448, 513`, `HotRouteRules.cs:30`.
  - `AlignmentValidator.Inspect` (`AlignmentValidator.cs:27, 41, 112`) hardcodes **11 players, >=7 on LOS, <=4 in backfield** (blocks 8-man, 9-man, 7v7, 12-man Canadian).
- **Fixed slot indices & roles**:
  - Slot `0` / `PlayerId(1)` hardcoded as QB (`PlayRuntime.cs:36`, `PlayDrill.cs:19`, `OffensePolicy.cs:62, 662`, `OffenseCoordination.cs:116`, `ForwardPassEligibility.cs:67`).
  - Slot `1` / `PlayerId(2)` hardcoded as RB in `PlayActionFake.cs:50, 68`, `OffenseCoordination.cs:573, 628, 1046`, `OffensePolicy.Blocking.cs:1040`, `PlayRuntime.cs:575`.
  - Offense hardcoded as `TeamId(1)` in `PlayDrill.cs:155`, `AlignmentValidator.cs:24`, `OffenseCoordination.cs:1730`.
- **Field dimensions & hash marks**:
  - `FieldDimensions.Reference` (100 yd goal-to-goal = `91.44m`, 10 yd end zones = `9.144m`, 53⅓ yd width = `48.768m`; `FieldCoordinates.cs:80-83`) is read directly instead of using configured `SimulationConfiguration.Field` in `PlayDrill.cs:48`, `PlayRuntime.cs:95, 115`, `HotRouteRules.cs:59`, `ForwardPassEligibility.cs:307-308, 327-328, 373-374`, `IntelligenceContracts.cs:617`.
  - NFL hash marks hardcoded in `FieldLayout`: `70 ft 9 in` from sideline (`FieldCoordinates.cs:127-128`; college is 60 ft, HS is 53 ft 4 in).
  - Hardcoded field bounds in meters: `SidelineAvoidanceMeters = 22.2f` (`OffenseCoordination.cs:17`), `sidelineLimit = 22.0f` and `endLineLimit = 46.0f` (`ReceiverRoutes.cs:328-329, 458-465`).
- **Pro-specific rules & constants**:
  - **1-man motion, no forward motion at snap**: `IntelligenceContracts.cs:282-316` (CFL allows multiple backfield players in forward motion at snap).
  - **NFL tackle-box & intentional grounding**: `ForwardPassEligibility.cs:54-60, 121-164, 249-290` (`DefaultTackleBoxHalfWidthMeters = 3.2f`, `ReceiverInAreaRadiusMeters = 4.5f`, legal throwaway outside tackle box past LOS).
  - **60 Hz tick rate hardcoded** in `PlayDrill.cs:48` (`60`), `ReceiverRoutes.cs:25` (`1f / 60f`), `ForwardPassEligibility.cs:366` (`1f / 60f`), and tick-count constants throughout (`CarryAssistTicks = 45`, `CheckReleaseTicks = 42`, `ZoneClimbTick = 19`, `DrawSellTicks = 14`, `MinimumSellTicks = 30`, `MaximumSellTicks = 54`, `RunPassOptionReadTick = 18`, `BootlegReadAfterSellTicks = 42`, `BootlegKeepAfterSellTicks = 102`).

---

## 5. Known Bugs & Correctness Gaps

### High
1. **5th primary receiver is unreachable in normal QB progression** (`OffenseCoordination.cs:230, 237, 240-242`): `BuildProgressionOrder` collects up to 5 `PassRoute` slots, but `unlockedReads` is clamped to `4` (even on `urgentPressure` or `SafetyRead.Zero`). In 5-wide/empty formations, `progressionSlots[4]` is never evaluated in the primary read loop.
2. **Scramble behind LOS falsely triggers `PreviouslyCrossedLineOfScrimmage`** (`ForwardPassEligibility.cs:218-224` + `OffenseCoordination.cs:352`): When the QB commits to an escape lane behind the LOS, `DecisionTrace.Scramble` is published. `ForwardPassEligibility.Evaluate` treats `BallDecision == DecisionTrace.Scramble` as `crossedAndRetreated`, illegally blocking forward passes from behind the LOS.
3. **`MotionTiming.AtSnap` is a no-op at runtime** (`PreSnapMotion.cs:55-82`, `PlayDrill.cs:89, 155`): `CommitAuthoredMotion` teleports the player to `motion.AlignmentMeters` before roster construction and `BuildRoster` sets initial velocity to `Vector3.Zero`. Jet-sweep motion (`shotgun-jet-sweep.offense.json`) starts dead still at the snap.
4. **Unchecked `stackalloc` indexing on roster sizes > 11** (`OffensePolicy.Blocking.cs:61-74, 91`): `opponents[count]` (size 11) and `blockers[slot]` (size 11) have no bounds checks, even though `PlaySlot.Slot` is validated to `0..21` and `ContentPack` allows up to 64 players.

### Medium
5. **Hardcoded `endLineLimit = 46.0f` in play-local frame** (`ReceiverRoutes.cs:329, 460-464`): In full-field red-zone plays (e.g., LOS 10m from goal line), `X = 46m` is ~27m beyond the back of the end zone; receivers run out of bounds instead of respecting the actual end line.
6. **Hardcoded slot `1` / `PlayerId(2)` as RB and `TeamId(1)` as offense** (`PlayActionFake.cs:50, 68`, `OffenseCoordination.cs:573, 628, 1046, 1730`, `PlayRuntime.cs:575`, `OffensePolicy.Blocking.cs:1040`): Breaks if the back/fake-carrier is in another slot or if offense is Team 2.
7. **RPO tie-break ignores scores & LOS threshold mismatches authority** (`OffenseCoordination.cs:750, 767, 782-783`): When both run and throw are open, RPO uses a 1-bit seed coin flip `((seed ^ (readSlot * 17)) & 1) == 0` instead of comparing `throwScore` vs `runScore`; checks `qbPos.X >= -0.35f` instead of `ForwardPassEligibility.LineOfScrimmageCrossingEpsilonMeters` (`0.05f`); hardcodes `urgentPressure: false`.
8. **Backward-pass vs forward-pass `AlreadyThrown` & sack-zone inconsistency** (`PlayRuntime.cs:604-609, 633` vs `ForwardPassEligibility.cs:203-205, 152`): `ForwardPassEligibility` blocks future passes whenever `ReleaseVelocity != default` (even after a backward lateral), whereas `PlayRuntime` only sets `ForwardPassThrown` for forward velocity. Also `relativeX < 0f` (sack) vs `advance > 0.05f` (past LOS) leaves a 5 cm deadband.
9. **Dual/divergent offense policy codepaths** (`OffensePolicy.cs:48-284` vs `OffenseCoordination.cs` + `OffensePolicy.Blocking.cs`): Legacy `OffensePolicy.Plan` / `PlanQuarterback` remain public and tested alongside `OffenseCoordination` / `PlanForPlay` with different route scaling, dropback, and read rules.

### Low
10. **Systematic slight under-lead on route-projected throws** (`ContactRuntime.cs:2385-2388` + `Quarterback.cs:131, 166`): `ContactRuntime` passes a pre-projected chord velocity, which `Quarterback.Plan` multiplies by `leadFactor = 0.55 + 0.45 * Anticipation` (`0.955` at reference `0.9`), under-leading the projected point by ~4.5% (more for lower anticipation).
11. **`PredictForPlay` diverges slightly from `PlanForPlay`** (`ReceiverRoutes.cs:438-445` vs `263-269, 351-355`): `PredictForPlay` lacks the `passedEnd` dot-product transition and `ZoneSitAdjustment` on curls.
12. **Simultaneous catch ignores `fullFieldContest` modifiers for the 2nd candidate** (`ContestedCatching.cs:251` vs `217-238`): Second candidate uses raw `ExecutionChance` without the `0.50x`/`1.25x`/cap scaling applied to the first.
13. **Case-sensitivity mismatch in `PlaybookLoader`** (`PlaybookLoader.cs:211-217` vs `665-672`): `kind` is parsed case-insensitively (`ignoreCase: true`), while all other enums require exact PascalCase.
14. **Full-field alignment clamp not reflected in `EvaluateThrowingWindow` anchor** (`PlayRuntime.cs:410` vs `OffenseCoordination.cs:1229`): `PlanForPlay` uses clamped `_roster[slot].Pose.PositionMeters` while `EvaluateThrowingWindow` uses unclamped `receiverSlot.AlignmentMeters`.

---

## 6. Determinism Risks (Porting to Rust)

- **Collections / iteration**: **Clean.** Zero `Dictionary` iteration in hot simulation paths. `HashSet` is used only for uniqueness checks during load/validation (`PlaybookLoader.cs:337, 399, 571`, `IntelligenceContracts.cs:217, 228, 654`).
- **Sorting**: Generally deterministic with explicit tie-breakers:
  - Stable insertion sorts in `BuildProgressionOrder` (`OffenseCoordination.cs:1177-1191`, tie-break by slot) and `ContestedCatching.SortCandidates` (`ContestedCatching.cs:684-710`, tie-break by `Fraction`, `Distance`, `Player.Value`).
  - LINQ `OrderBy` in `PlayDrill.cs:67, 79-80, 111`, `PlaybookLoader.cs:116, 130, 138`, `HotRouteRules.cs:80` sort on unique `Slot` keys.
  - `PlayRuntime.ResolveDeepZoneLanes` (`PlayRuntime.cs:120-123`) sorts by `ZoneCenter.Y` and rejects duplicates, so order is unique.
  - `ForwardPassEligibility.EligibleReceivers` (`93`) sorts unique `PlayerId`s.
  - Hungarian matching (`OffensePolicy.Blocking.cs:653-733`) uses fixed index order (`<` strict comparisons), deterministic for identical floats.
- **Floating-point transcendental & rounding sensitivity (primary Rust port risk)**:
  - `MathF.Atan2`, `MathF.Cos`, `MathF.Sin` in `OffenseCoordination.cs:439, 451`; `MathF.Acos` in `ReceiverRoutes.cs:751`; `Math.Cos`/`Math.Sin`/`MathF.Tan`/`MathF.Cos`/`MathF.Sin` in `Quarterback.cs:241, 254, 477, 599-600, 643-644, 652`; `Math.Cos`/`Math.Sin`/`MathF.Pow` in `Catching.cs:105, 194`; `MathF.Pow` in `ContestedCatching.cs:230`.
  - Cross-platform `libm` / `f32`/`f64` trig and `powf` differences (1 ULP) can flip strict `<` thresholds in Hungarian matching, golden-section/bisection loops (`Quarterback.cs:321-410`), `MathF.BitDecrement` (`PlayRuntime.cs:134`), or RNG roll boundaries (`roll < chance`), causing replay divergence. For bit-identical cross-platform Rust determinism, use deterministic pure-Rust math (`libm` crate or fixed-point/custom polynomial approximations) and avoid FMA contraction (`-C target-feature` / `mul_add` differences).
- **Serialization-based state hashing**: `PlayRuntime.EncodeForHash` (`PlayRuntime.cs:699-717`) and `PlayDrill.ContentDigest` (`PlayDrill.cs:109-112`) hash `System.Text.Json` UTF-8 output (including `float` formatting). A Rust port must define a canonical binary/text hash format rather than matching .NET JSON float formatting unless byte-parity with C# replays is required.
- **`[ThreadStatic]` scratch buffer**: `ContestedCatching._sharedBuffer` (`ContestedCatching.cs:38-39`) is safe per-thread but must not leak across concurrent simulations in Rust (pass caller-owned slice/buffer).

---

## 7. Test Coverage of Offense

Total: **318 `[Fact]`/`[Theory]` tests** across 47 files directly covering offense, playbooks, and passing (plus exhibition/strategy integration):

| Suite (`tests/OpenGridiron.Tests/...`) | Files | Tests | What Is Covered |
|---|---:|---:|---|
| `IntelligencePlaybook/` | 5 | 71 | `PlaybookLoader` schema/validation/negative fixtures, canonical digest invariance, all 57+26 base catalog plays (`AuthenticPlaybookTests`, `ExpandedPlaybookCatalogTests`) |
| `IntelligenceOffense/` | 6 | 22 | Legacy `OffensePolicy` route/QB/validation, `AssignBlocks`, `ProtectionSlideAssignmentTests` |
| `IntelligencePlay/` | 10 | 81 | `PlayRuntime` integration, `RunPlayTests`, `HandoffCarryAssistTests`, `PlayActionFakeTests`, `PlayActionRpoTests`, `PreSnapMotionTests`, `PracticePassLifecycleTests`, `GameplayFeelTests` |
| `IntelligenceScenarios/` | 7 | 27 | Full 11v11 play scenarios, read variation, replay determinism (`PlayReplayTests`), production playbook sweeps |
| `PassingReceiver/` | 3 | 19 | `ReceiverRoutes` polylines/cursor/prediction, `Catching` envelope & execution probability |
| `PassingThrow/` | 5 | 30 | `Quarterback` ballistic solver, flight time, dispersion, validation |
| `PassingScenarios/` | 8 | 43 | End-to-end passing lifecycle, `ForwardPassEligibility`, throwaway/grounding, route/outcome/replay/benchmark tests |
| `ContactCatch/` | 3 | 25 | `ContestedCatching.Collect` ordering, `Resolve` deflections/interceptions/simultaneous catches |

**Notable coverage gaps**:
- No test for **5-wide / 5-route primary progression** (hides the `unlockedReads <= 4` cap bug).
- No test asserting **live snap velocity** on `MotionTiming.AtSnap` (only tests pre-snap relocation/validation).
- No test for **passing while scrambling behind the LOS** after `DecisionTrace.Scramble` is set.
- No test for **non-11-man** formations, **Team 2 on offense**, or **non-reference `FieldDimensions`** in `PlayRuntime`.
- No test for **red-zone post-break route continuation** hitting the actual end line vs hardcoded `46.0f`.
