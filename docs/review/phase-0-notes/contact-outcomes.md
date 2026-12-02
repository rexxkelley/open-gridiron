# Phase 0 Audit: Contact, Catching & Rules Outcomes

Read-only audit of `src/OpenGridiron.Simulation/Contact/*`, `Passing/Catching.cs`, and `Rules/*` (plus caller wiring in `Kernel/MatchRunner.cs`, `Intelligence/PlayRuntime.cs`, `Exhibition/ExhibitionMatch.cs`, and `Contracts/RulesContracts.cs`) for the planned Rust port.

---

## 1. Collision & Contact Model

- **Shapes & bounds**: Players are 2D planar discs (`ContactValidation.Planar`, `CollisionRadiusMeters` in `[0.2, 0.6]` m) with `MassKilograms`, `GroundTraction`, `HeightMeters`, `Balance` in `[0, 1]`, and `ContactStatus` (`Open`, `Engaged`, `Wrapping`, `Wrapped`, `Stumbled`, `Downed`) (`src/OpenGridiron.Simulation/Contact/ContactTypes.cs:13-33`, `ContactGeometry.cs:239-319`, `Contracts/ContactContracts.cs:34`).
- **Swept detection (`ContactGeometry.Detect`)**:
  - Treats input `ContactBody` positions as locomotion-proposed **end-of-tick** poses, rewinds each center by `Velocity * TickSeconds` (`TickSeconds = 1/60` s hardcoded), clamps both start and end centers to `halfExtents` (`bounds`), and solves the quadratic for earliest touch `Fraction` in `[0, 1]` where center distance reaches `r1 + r2` (`ContactGeometry.cs:24, 110-187`).
  - Pre-existing overlaps (`startDelta^2 <= (r1+r2)^2`) get `Fraction = 0`.
  - Pair slots are normalized `FirstSlot < SecondSlot`, normal points `FirstSlot -> SecondSlot` at touch (`-normalize(touchDelta)`), and coincident centers use an 8-compass-direction hash `((firstSlot * 5 + secondSlot * 3) & 7)` (`ContactGeometry.cs:73-76, 130-132, 191-202`).
  - Manifolds are insertion-sorted canonically: `Fraction` asc, `FirstSlot` asc, `SecondSlot` asc (`ContactGeometry.cs:204-232`).
- **Passive solver (`ContactSolver.Solve`)**:
  - Runs only on `_passive` manifolds not consumed by blocking engagements or active/sustained tackles (`ContactRuntime.cs:544, 564-567`).
  - **Iterations**: `SolverIterations = 4` sequential passes over `manifoldStates` (`ContactSolver.cs:117-123`, `ContactTypes.cs:56`).
  - **Impulse**: Normal relative closing speed `> 0`; uses `PlayerRestitution = 0.05f` if closing `> 0.5 m/s`, else `0` (inelastic) (`ContactSolver.cs:27, 180-188`). Impulse is clamped by both bodies' remaining per-tick traction budget `mass * GroundTraction * 240 * dt` (4 m/s/tick per unit traction at 60 Hz) (`ContactSolver.cs:23, 189-191, 258-263`). Symmetric momentum-conserving velocity adjustments; balance loss `-applied * invMass * (1 - 0.6 * ContactStability) * 0.04f` (`ContactSolver.cs:29-30, 197-206`).
  - **Push resolution (`ApplyPositionCorrection`)**: Single pass over manifolds pushing each pair apart by `Overlap * 0.8f` split by inverse-mass share, then clamps each body's total position correction magnitude to `0.12 m` and balance delta to `[-0.5, 0]` (`ContactSolver.cs:130-166`, `ContactTypes.cs:53-54`).
  - **Energy guard**: Halves all velocity/balance deltas up to 24 steps (`factor *= 0.5f`) if post-solve KE exceeds pre-solve KE, zeroing if still above (`ContactSolver.cs:35, 214-241`).
- **Per-tick execution order (`ContactRuntime.Advance`)**:
  1. `ApplyStumbleRecovery`: `Stumbled -> Open` if `balance >= 0.6` (`ContactRuntime.cs:480, 2527-2536`).
  2. `AdvanceCarrierMove`: stamina update, dive glide/give-up, start/apply juke/spin/stiff-arm/truck/dive/slide (`ContactRuntime.cs:487, 741-807`).
  3. `BuildBodies` -> `ContactGeometry.Detect` (`ContactRuntime.cs:488-490`).
  4. Manifold loop (`0..manifoldCount-1`): compute max `carrierIntensity` -> `ResolveEngagement` (if engaged; falling through if disengaged/shed) -> `ResolveNewEngagement` -> `ResolveWrapOrAttempt` -> else append to `_passive` (`ContactRuntime.cs:496-545`).
  5. Pass-play hand-fight fallback for manual `Shed` intents when discs separated (`ContactRuntime.cs:549-562`).
  6. `_solver.Solve` on `_passive` (`ContactRuntime.cs:564-567`).
  7. `ResolveFullFieldReachTackles` (scrimmage open-field / YAC / pass-QB sack only, `ContactRuntime.cs:569-573, 1371-1445`).
  8. `ExpireSeparated` for engagements (`r1 + r2 + 0.55 m`) and wraps (`TackleReach + r1 + r2 + 0.55 m`) (`ContactRuntime.cs:575, 930-991`).
  9. `FinalizeMovement`: apply passive `_adjustments`, clamp velocities (wrapped `0.85x`, YAC `0.73x`, open-field >=7 m `0.85x`, else `1.1x` sprint cap), clamp balance + `+0.02` recovery if `adjustment.BalanceDelta == 0` (`ContactRuntime.cs:576, 2468-2525`).
  10. Rebuild `_bodies`, apply fall-forward lean (`<= 0.3 m`), check pre-ball play end, `AdvanceBall`, post-ball TD/Safety checks (`ContactRuntime.cs:580-696`).

---

## 2. Blocking, Tackling, Broken Tackles/YAC & Fumbles

- **Block engagement & shed (`Blocking.cs`, `ContactRuntime.cs`)**:
  - **0 RNG draws** (`Blocking.cs:15-18`; `ref SplitMix64` parameter is untouched).
  - `Engage`: triggered on manifold if one body has `Block` intent targeting the other and pair is not on 30-tick `ReengageCooldown` (`ContactRuntime.cs:94, 1113-1145`). Computes approach momentum transfer, optional positive-effort drive along blocker facing, initial `LeverageScore` (0.32 facing/position + 0.30 technique + 0.16 momentum + 0.12 balance + 0.10 strength), and `EngagementLeverage` (`Neutral` vs `+-0.08` thresholds) (`Blocking.cs:55-137, 315-361`).
  - `Sustain`: continues until `gap > r1 + r2 + 0.55 m`, either player is `Downed`, or `Shed` succeeds (`Blocking.cs:145-177`). Positive blocker aggressiveness drives along facing; negative anchors (`0.55 + 0.45 * anchor`, `anchorGuard`); velocity lateral cue redirects pair (`Blocking.cs:191-215, 380-420, 440-444`).
  - **Shed contest**: Defender `Shed` aggressiveness selects `Bull` (`<= -0.5`), `Speed` (`>= 0.5`), or `Rip` (between) (`Blocking.cs:422-427`). `RushMargin` scores attributes + mass edge + balance + leverage (`+-0.12`) - double-team (`0.14`) + `rushFatigueBonus` (scrimmage pass: ramps after 14 ticks up to `0.21` single / `0.08` double-team, `ContactRuntime.cs:1032-1035`) + `manualRush` timing/lane bonus (throttled every `rate/4` = 15 ticks, `ContactRuntime.cs:1038-1049`, `Blocking.cs:525-549`). If `margin > 0.06f` (`ShedThreshold`), defender sheds and pair enters 30-tick cooldown (`Blocking.cs:41, 239-251`, `ContactRuntime.cs:1064-1071`).
  - Displacements capped at `min(0.05 m, 1.5 m/s * dt)` and balance deltas at `+-0.05` (`Blocking.cs:22-31, 603-622`). In scrimmage, `DefenderAdvantage` + escaping outside blocker's frame sets `Restrained = true` for holding detection (`ContactRuntime.cs:1074-1095`).
- **Tackle resolution (`Tackling.cs`, `ContactRuntime.cs`)**:
  - **Eligibility (`Tackling.Check`)**: 0 RNG draws. Requires `Tackle` intent, carrier not `Downed`, tackler not `Downed`/`Stumbled` and `Balance >= 0.35`, within reach (`TackleReach + r1 + r2 + closing*dt` or `manifoldThisTick`), approach angle `<= 150°` (`2.618 rad`, bypassed if `allowChaseTackle` in open-field mode), and tackler facing cosine `>= -0.2588` (`105°`) (`Tackling.cs:39-47, 95-167`).
  - **Carrier moves before tackle (`CarrierMoves.cs`, `ContactRuntime.cs:827-869, 1302-1309`)**: Active `Juke`/`Spin`/`StiffArm`/`Truck` runs `CounterChance` (gated by `MaximumApproachAngleRadians`: 2.1 / 2.1 / 1.75 / 1.05 rad, timing curve in window, `CarrierMoves.cs:59-68, 226-256`, clamped `[0.05, 0.85]`) with **1 RNG draw**. On success (`roll < chance`), tackle is defeated (`BrokenByCarrier` or `Missed`), tackler becomes `Stumbled` (`-0.55` or `-0.40` balance). On fail, carrier loses `FailBalancePenalty` (`0.20..0.40`), may stumble (`< 0.35`), and tackle attempt still proceeds.
  - **Attempt (`Tackling.Attempt`)**: Consumes **1 RNG draw** after no-op checks (`None`, `CarrierDowned`, `DefenderImbalance`, `WrapHeld`). Styles by aggressiveness: `Wrap` (`<= -0.5`), `Power` (`>= 0.5`), `Standard`, or `Dive` (`Aggressiveness in [0.20, 0.5)` + sprint + speed >= 4 m/s, `ContactRuntime.cs:1462-1465`, `Tackling.cs:731-736`).
    - If another tackler already holds a wrap (`assisted` and `!dive`): calls `ResolveAssist` (still consumes 1 draw!) and auto-downs carrier (`TackleOutcome.Assisted`). Note: `dive` + `assisted` rolls `ExecutionChance` then also calls `ResolveAssist` (`Tackling.cs:229-242, 440-458`).
    - `ExecutionChance` inputs: `Frontality` (`angleControl`), `ClosingSpeed` (`speedControl`), `TackleTechnique`, `Grip`, `Balance`, tackler facing (`orientationQuality`), `Fraction` (`timingQuality`), `OverlapMeters`, `ReachFraction`, style multiplier, clamped `[0.05, 0.97]`, overridden to `1.0` if point-blank (`dist <= 0.75 * reach`, `closing <= 2.5`, `frontality >= 0`, `balance >= 0.6`, non-dive) (`Tackling.cs:614-653`).
    - Failed roll -> `Missed`, `Glancing`, or `CarrierStumbled` (`Tackling.cs:460-504`).
    - Successful roll -> computes `ContactDominance` (`drive / resistance`: tackler strength, technique, grip, balance, mass ratio, reduced-mass impact factor, angle, style vs carrier strength, balance, stability, momentum retention, ball security, speed) and `downScore = dominance * completionAuthority` (`Tackling.cs:548-553, 655-697`):
      - `BrokenByCarrier` if `!chaseDown` and `dominance < brokenFloor` (`0.32` / `0.18` open-field) or `< momentumBrokenFloor` (`0.46` / `0.26` open-field) when `carrierSpeed >= 3.5` (`Tackling.cs:57-70, 559-576`).
      - `Completed` (Downed) if `downScore >= threshold` (`0.92` / `0.68` open-field) and not `highSpeedHealthyCarrier` (`speed >= 6 && balance >= 0.65 && dominance < 1.12 / 0.72`) (`Tackling.cs:71-75, 578-593`).
      - Otherwise establishes `WrapState` (`DraggingCarrier` if `speed >= 3.5`, else `Wrapped`) with `GripTension` seeded by `SeedGripTension` (`* 0.75` if dive) (`Tackling.cs:595-611, 719-729`, `ContactRuntime.cs:1326-1330`).
  - **Sustain & YAC (`Tackling.Sustain`, `FinalizeMovement`)**: Consumes **1 RNG draw** per tick while wrapped. Decays `GripTension` by `(0.10 + 0.30*MomentumRetention + 0.10*speed/9) * dt` (`Tackling.cs:699-702`), reduces speed by `DraggingCarrierSpeedBleedMetersPerSecond` (`<= 0.12 m/s/tick`, `Tackling.cs:31, 392-408`), and applies `0.85x` cap in `FinalizeMovement` (`ContactRuntime.cs:2481-2485`). `breakChance` breaks wrap into `BrokenByCarrier` (open-field uses flank-angle factor, slope `0.11`, cap `0.18/tick`; drill uses slope `0.42`, cap `0.78`) (`Tackling.cs:66-69, 294-329`). Completes (`Downed`) when `nextCarrierBalance <= 0.35` (`0.45` open-field) and `carrierSpeed <= 2.5` (`4.5` open-field) (`Tackling.cs:33-37, 341-352`).
  - **YAC speed scaling**: `FinalizeMovement` caps carrier speed at `0.73x MaxSprintSpeed` after pass catch, `0.85x` past 7 m downfield on runs, `1.1x` otherwise (`ContactRuntime.cs:2488-2505`).
- **Fumbles & recovery (`Fumbles.cs`, `ContactRuntime.cs`)**:
  - `carrierIntensity = clamp(closing/5,0,1) * clamp(contactMass/(carrierMass*1.2),0,1) * (0.7 + 0.3*(1-carrierBalance))`, scaled by `0.65f` if `ProtectBall` (`ContactRuntime.cs:87, 511-515, 2593-2596`).
  - `EvaluateContact`: **1 RNG draw** if `intensity > 0.35f` (`ContactEvaluationThreshold`). Combines pressure curve `(p)^1.5`, exposure (`0.52..1.35`, penalizes blindside & right/ball-side hits, rewards frontal brace), `(1-BallSecurity)^1.5`, `(1 + 0.9*(1-Balance))`, tackler/shed technique, and `1.30x` if `carrierDowned`; capped at `0.95` (`Fumbles.cs:40, 74-77, 159-197`).
  - `EvaluateThrowHit`: **1 RNG draw** if `intensity > 0.55f` (`ThrowHitEvaluationThreshold`); uses QB `BallSecurity`, `Balance`, `ContactStability` (`Fumbles.cs:47, 284-305`).
  - Release velocity capped at `18 m/s`, spin at `12 rad/s` (`Fumbles.cs:54, 60, 199-238`).
  - `Fumbles.Recovery`: sweeps loose ball segment against non-downed in-bounds players (`reach = TackleReach + Radius`, `Fumbles.cs:420-424`, `ContactRuntime.cs:2234-2273`), filters `Balance >= 0.25` and `ReachMeters <= TackleReach * (0.85 + 0.15 * Anticipation)`, sorts by `(Fraction asc, PlayerId asc)`, and draws **1 RNG draw** per eligible candidate until first recovery (`chance` in `[0.02, 0.95]`) (`Fumbles.cs:63, 78-79, 382-463`).

---

## 3. Catch / Incompletion / Interception / PBU & Play End

- **Single-player catch geometry & roll (`Passing/Catching.cs`)**:
  - `Check`: sweeps `ball(from->to)` relative to `player(previous->current)`. Finds planar closest-approach `Fraction` in `[0, 1]`, clamped to the height interval `[0.18, Height + 0.85 * ReachMeters]` (`Catching.cs:24-25, 68-91`).
  - Rejects (`Eligible = false`) for `OutsideReach` (`horizontal > ReachMeters`), `BelowReach`, `AboveReach`, `PoorAlignment` (dot `< -0.2588` when outside `0.35 m` body radius), or `TooFast` (`relSpeed > 14 + 12 * Tracking`) (`Catching.cs:26-33, 106-142`).
  - `ExecutionChance = clamp(clamp(hands*1.15, 0, 0.98) * (0.62 + 0.38*quality^0.35) * (0.88 + 0.12*tracking), 0, 0.98)` (`Catching.cs:191-197`). `Resolve` consumes **1 RNG draw** iff `Eligible` (`Catching.cs:171-189`).
- **Contested catch, INT, PBU (`ContestedCatching.cs`, `ContactRuntime.cs:1742-1999`)**:
  - `PopulateCatchSweepParticipants`: skips QB, `TipCooldownPlayerSlot` (6 ticks after tip/drop, `ContactRuntime.cs:95, 1742`), ineligible offensive slots, and manual defenders in `KeepFacing` stance without `Catch` intent (`ContactRuntime.cs:2048-2054`, `ContactTypes.cs:125`). Marks `contactImpaired = Balance < 0.35 || Status == Stumbled` (`ContactRuntime.cs:88, 2067-2068`).
  - `InboundsCatchCount` filters out candidates whose interpolated catch pose is OOB (or `Fraction >= 1` on a ground/OOB tick) (`ContactRuntime.cs:2396-2432`). `ShouldDeferClosingCatch` defers rim catches (`Fraction >= 0.995`, `dist > 0.35/0.52`) by 1 tick if next tick brings ball >= 4 cm closer inbounds (`ContactRuntime.cs:2080-2139`).
  - `ContestedCatching.Collect` runs `Catching.Check` per participant and sorts by `(Fraction asc, Distance asc, PlayerId asc)` (`ContestedCatching.cs:335-360, 684-710`).
  - `ContestedCatching.Resolve`: iterates sorted candidates (`ContestedCatching.cs:203-295`):
    - If `contactImpaired` -> immediate `ContactIncompletion` (**0 draws**).
    - Computes `ExecutionChance`; in `fullFieldContest` (`scrimmage.HasValue`): contested offense `* 0.50`, uncontested offense `(1 - (1-c)^1.6) * TightWindowFactor(nearestDefender, throwDist)` (`window = 2.5..4.0 m`, penalty `0.45..0.80`), defender `clamp(c * 1.25, 0, 0.72)` (`ContestedCatching.cs:17-24, 217-238, 395-408`).
    - Consumes **1 RNG draw** (`roll < chance`):
      - Success: if `simultaneousCatchToOffense` (forward pass in scrimmage), checks opposing same-fraction (`|dF| <= 0.0001`) non-impaired candidates with extra draws (`ContestedCatching.cs:243-258`); awards `ContestedCatch` to offense if both succeed. Otherwise `Interception` (defender), `ContestedCatch` (>1 candidate), or `UncontestedCatch`.
      - Failure by offense: continues to next candidate (`ContestedCatching.cs:268-273`).
      - Failure by defender: reuses the same draw via `residual = (roll - chance)/(1 - chance)` in `ShouldDeflect` (`sqrt(hands) * (0.56[full]/0.42 + 0.36*quality + 0.22*anticipation)`, cap `0.95`). If true -> `PassDeflected` with reflected+scattered velocity (`retention 0.35..0.85`), sets 6-tick tip cooldown, keeps ball `InFlight` on forward pass (`ContestedCatching.cs:275-290, 410-510`, `ContactRuntime.cs:1890-1908`).
    - All fail -> `DroppedContest`: first drop on forward pass sets `BallPhase.Loose` (`0.28x` velocity) and `AdvanceLoose` waits for ground/OOB (`EndIncomplete`, no recovery); subsequent drop after tip keeps `BallPhase.InFlight` (`ContactRuntime.cs:1910-1943, 2213-2231`).
- **How a play ends (`ContactRuntime.cs`, `PlayRuntime.cs`, `PlayOfficiating.cs`)**:
  - **Down by contact / Give-up / Sack**: `ContactStatus.Downed` (from `Tackling.Attempt`/`Sustain` or `CarrierMoves` `Slide`/`Dive` -> `GiveUp` -> `CarrierGaveUp`) emits `CarrierDowned` and ends scrimmage rep (`ContactRuntime.cs:605, 615-629, 770-774, 800-820`). In `PlayRuntime.Advance`, if `PlayKind.Pass` and Player 1 (QB) has `CarrierDowned` behind LOS (`relativeX < 0`), inserts `QuarterbackSacked` right after `CarrierDowned` and sets `DecisionTrace.Sack` (`PlayRuntime.cs:627-652`).
  - **Out of bounds**: `IsOutsideField` on live carrier or `step.OutOfBounds` on in-flight/loose ball emits `BallOut` + `PracticeRepEnded` (`ContactRuntime.cs:630-637, 1766-1774, 2303-2310`).
  - **Touchdown**: `CrossedGoalInBounds` during run (`ContactRuntime.cs:606-614, 896-910`), at catch (`FinalizeCatch`, `ContactRuntime.cs:1969-1987`), or post-ball check (`ContactRuntime.cs:675-682`).
  - **Incomplete pass**: `step.GroundContact` or `OutOfBounds` on forward pass (`ContactRuntime.cs:1766-1789, 2216-2230`), or 10-second flight cap (`10 * rate`, `ContactRuntime.cs:1796-1803`).
  - **Limits**: `MaximumRepTicks = 1500` (25 s), `AfterCatchLimitTicks = 180` (non-scrimmage), `EscapeMeters = 8` (drills), or `LooseBallDeadSeconds = 6` (`ContactRuntime.cs:89-93, 644-658, 2312-2319`).
  - `PlayOfficiating.Rule` arbitrates terminal `PlayRuling` from history/events: incomplete pass (`DeadBallReason.IncompletePass` at LOS), TD (`GoalLine`), Safety/Touchback (`<= -Goal` with `StayedInEndZoneSincePossession`, or unowned fumble/release `>= Goal`), `ForwardProgress` (backtracks `Wrapped`/`Stumbled` frames + 1 free step when `DownByContact`), `BoundarySpot` lerp on OOB, forward-fumble-OOB spot at fumble X, 4th-down `TurnoverOnDowns` (`PlayOfficiating.cs:13-274`).

---

## 4. Rules, `RulesetCatalog`, Pro-Only Constants & Penalties Detected

- **`RulesetCatalog` (`Rules/RulesetCatalog.cs:10-58`, `Contracts/RulesContracts.cs:9-49`)**:
  - `Pro2025` (`Id = "pro-2025-v1"`, `SchemaVersion = 1`, `2025 NFL Official Playing Rules`). JSON loader (`<= 16 KB`, `MaxDepth = 8`, disallows unmapped/duplicate properties) rejects modified rules reusing `"pro-2025-v1"`.
  - Contains: `QuarterLengthSeconds = 900`, `StandardPlayClockSeconds = 40`, `AdministrativePlayClockSeconds = 25`, `TimeoutsPerHalf = 3`, `OvertimeTimeouts = 2`, `OvertimePeriodLengthSeconds = 600`, `OvertimeBothTeamsPossess = true`, `OvertimeAllowTies = true`, `KickoffSpotYards = 35`, `KickoffLandingZoneStartYards = 0`, `KickoffLandingZoneEndYards = 20`, `FlyTouchbackYards = 35`, `BouncedTouchbackYards = 20`, `ShortKickoffSpotYards = 40`, `ExtraPointSpotYards = 15`, `TwoPointSpotYards = 2`, `ScrimmageTouchbackYards = 20`, scoring points (`6, 3, 2, 1, 2, 2`), goalpost `WidthMeters = 5.6388f`, `CrossbarHeightMeters = 3.048f`, `TwoMinuteWarningSeconds = 120`, `FirstHalfOutOfBoundsSeconds = 120`, `SecondHalfOutOfBoundsSeconds = 300`.
- **Pro-only / hardcoded rule constants (outside `RulesetDefinition`)**:
  - `FieldDimensions.Reference`: `100 yd` goal-to-goal, `10 yd` end zones, `53.33 yd` (`160/3`) width (`Contracts/FieldCoordinates.cs:80-83`) — NFL/NCAA field, not high-school width (`53.33` vs HS hash marks) or Canadian field (`110 yd` / `20 yd` end zones).
  - **2-minute warning & OOB clock quarters**: Q2 and Q4/OT (`ClockPolicy.cs:85-86, 110-114`, `PenaltyEnforcer.cs:145-148`) — pro 2-minute warning and 2:00/5:00 OOB windows (NCAA stops clock on 1st downs under 2 min and uses different OOB rules).
  - **1-foot vs 2-foot catch**: Neither! Catch inbounds checks planar center pose `IsOutsideField` at `Opportunity.Fraction` (`ContactRuntime.cs:2420-2422`), no 2-feet-in-bounds check.
  - **Down by contact**: Any `CarrierDowned` ends play (`ContactRuntime.cs:615-629`) without requiring defender contact on `Dive`/`Slide` (both pro and NCAA down a slide/dive-to-give-up, though pro does not down a tripped un-touched runner unless giving up).
  - **DPI spot foul & 1-yd-line end-zone rule**: Enforced at `SpotOfFoul` (`>= previous`) or `Own 99` / half-distance from inside Own 98 (`PenaltyEnforcer.cs:69-86`), automatic 1st down — **pro-only** (NCAA caps DPI at 15 yards).
  - **4-down / 10-yard series & `MinimumSpotYards`**, halving distance to goal (`PenaltyEnforcer.cs:127-128`), `10-yd` offensive holding (`PenaltyDetector.cs:112`), `5-yd` false start/delay/illegal formation/offside/illegal forward pass (`PenaltyDetector.cs:15, 32, 78`, `AlignmentValidator.cs:55, 65`).
  - **7-on-line formation (`AlignmentValidator.cs:11-12, 41-50`)**: `LineToleranceMeters = 0.3f`, `NeutralZoneFrontMeters = 0.15f`, `>= 7` on LOS, `<= 4` in backfield, eligible ends.
  - **Quarterback kneel/spike** (`ExhibitionMatch.cs:30, 1482-1530`), **60 Hz fixed tick** (`ContactGeometry.cs:24`, `ExhibitionMatch.cs:20`).
- **Penalties defined vs actually detected**:
  - **Detected pre-snap / live**:
    - `DelayOfGame`: `PenaltyDetector.CheckDelayOfGame` (`PenaltyDetector.cs:13-16`, called `ExhibitionMatch.cs:1015`).
    - `IllegalFormation` & `Offside`: `AlignmentValidator.Inspect` (`AlignmentValidator.cs:14-73`, called `ExhibitionMatch.cs:1376`).
    - `IllegalForwardPass`: `PenaltyDetector.InspectLivePlay` when `PassReleased` has forward velocity and passer `> 0.3 m` past LOS (`PenaltyDetector.cs:72-82`).
    - `OffensiveHolding`: `PenaltyDetector.InspectLivePlay` when Team-1 engagement has `Restrained == true`, `DefenderAdvantage`, `duration > 90` ticks, and `IsRestrainedOutsideFrame` (`PenaltyDetector.cs:106-115, 122-136`).
    - `DefensivePassInterference`: `PenaltyDetector.InspectLivePlay` -> `InspectPassRestriction` when forward pass in flight to eligible receiver past LOS (prior to any ball touch), pass is `AimReachable` and `IsEarlyCatchablePass`, and defender restricts via `RestrictiveEngagement` or `CausedRestrictiveCollision` (`PenaltyDetector.cs:86-90, 138-258`).
    - `KickoffOutOfBounds` & `KickoffShortOfLandingZone`: detected in `ExhibitionMatch.Kicking.cs:352`.
  - **Defined but NOT detected in live play**:
    - `FalseStart`: `PenaltyDetector.CheckFalseStart` (`PenaltyDetector.cs:18-38`) exists and is unit-tested (`RulesTests.cs:60`), but is **never called** in `ExhibitionMatch.cs` or anywhere in `src/`.
    - `DefensiveHolding` & `IntentionalGrounding`: in `PenaltyKind` (`RulesContracts.cs:53-54`) and `PenaltyEnforcer` (`PenaltyEnforcer.cs:102` for grounding), **never detected** anywhere in `src/`.

---

## 5. Order Dependence, Tie-Breaks, Collections & RNG Sensitivity

- **Collections**: Zero `Dictionary` usage in `Contact/*`, `Passing/Catching.cs`, or `Rules/*`. Only one `HashSet<(PenaltyKind, PlayerId)>` (`seen` in `PenaltyDetector.cs:50, 140`), used strictly for `.Add`/`.Contains` membership and never iterated.
- **Canonical sorting & slot/PlayerId tie-breaks**:
  - `MatchRunner` sorts `_roster` by ascending `PlayerId.Value` (`MatchRunner.cs:108`), so `slot == PlayerId.Value - 1` is assumed everywhere (`ContactRuntime.cs:506, 1217, 1381, 2685`, `PlayOfficiating.cs:277`, `PenaltyDetector.cs:151, 281`). Locomotion iterates `_entityOrder` (`OrderBy EntityId.Value`, `MatchRunner.cs:140, 525`).
  - `ContactGeometry.Detect` sorts manifolds by `(Fraction, FirstSlot, SecondSlot)` and breaks coincident-center normals via `((firstSlot * 5 + secondSlot * 3) & 7)` (`ContactGeometry.cs:191-232`).
  - `ContestedCatching.Collect`/`Resolve` sorts by `(Fraction, Distance, PlayerId.Value)` (`ContestedCatching.cs:700-710`) — no team priority on exact ties except `simultaneousCatchToOffense`.
  - `Fumbles.Recovery` sorts by `(Fraction, PlayerId.Value)` (`Fumbles.cs:459-463`, `ContactRuntime.cs:2754-2761`) — exact tie goes to lower `PlayerId`.
- **Sequential iteration / multi-contact order dependence**:
  - `ContactSolver.Solve`: 4 Gauss-Seidel passes over `manifoldStates` in canonical order (`ContactSolver.cs:117-123`). Because impulses clamp per-body against `ImpulseBudget` (`ContactSolver.cs:189-191`) and immediately mutate `state` velocities, multi-contact pileups depend on canonical manifold order (`Fraction`, `FirstSlot`, `SecondSlot`).
  - `ContactRuntime.Advance` manifold loop (`ContactRuntime.cs:496-545`):
    - Strictly-greater `intensity > carrierIntensity` (`ContactRuntime.cs:517`) picks the earliest canonical manifold's defender on exact intensity tie for `Fumbles.EvaluateContact` angle/technique.
    - Same-tick double-team creation (`ContactRuntime.cs:1008-1017, 1142`): 1st blocker manifold engages without `doubleTeamed`, 2nd blocker manifold adds 2nd engagement; `doubleTeamed` takes effect on tick +1.
    - `ResolveFullFieldReachTackles` (`ContactRuntime.cs:1395-1444`) iterates defenders in **ascending `slot` order** (`0..roster.Length-1`), so lower `PlayerId` attempts/completes first and early-exits the loop.
  - `CarrierMoves.ResolveSide` (`CarrierMoves.cs:148-163`): keeps strictly-closer (`distance < best`) opponent in `players` iteration order; defaults to right (`+1`) on tie/empty.
  - `AlignmentValidator.Inspect` (`AlignmentValidator.cs:60-70`) and `PenaltyDetector.CheckFalseStart` (`PenaltyDetector.cs:25-35`) stop on the first offending player in `Players`/slot order; `PenaltyEnforcer.Resolve` picks `ruling.Penalties.First(flag => flag.DeadBallFoul == deadBall)` (`PenaltyEnforcer.cs:51`).
  - `PlayOfficiating.Rule` (`PlayOfficiating.cs:37-51`) keeps the **last** matching `SimulationEvent` of each kind in `events` order.
- **RNG draw order sensitivity (`SplitMix64`, `OutcomeRandomState`)**:
  - Single RNG state threaded sequentially per tick (`ContactRuntime.cs:463`):
    1. Manifold loop (`Fraction`, `FirstSlot`, `SecondSlot`): per eligible tackle attempt: 1 draw if active carrier move (`ContactRuntime.cs:834`), 1 draw for `Tackling.Attempt` (even on `ResolveAssist` or point-blank `chance = 1`, `Tackling.cs:227, 646-652`) OR 1 draw for `Tackling.Sustain` (`Tackling.cs:288`).
    2. `ResolveFullFieldReachTackles` (ascending `slot`): same 1+1 draws per eligible defender until `Downed`.
    3. `AdvanceBall`:
       - Throw release (`Release`): 1 draw for `EvaluateThrowHit` if `carrierIntensity >= 0.55` (`ContactRuntime.cs:1631-1633`), then `Quarterback.Plan` dispersion draws (`ContactRuntime.cs:1684-1688`).
       - Held/preparing contact: 1 draw for `EvaluateThrowHit` (`> 0.55`) or `EvaluateContact` (`> 0.35`) (`ContactRuntime.cs:1582-1586`).
       - `AdvanceFlight` (`ContestedCatching.Resolve`): 1 draw per non-impaired candidate in `(Fraction, Distance, PlayerId)` order until catch/INT/deflection (`ContestedCatching.cs:240`), plus **extra draw(s)** in `simultaneousCatchToOffense` (`ContestedCatching.cs:251`) when candidate `i` succeeds and opposing candidate `j` shares `Fraction`.
       - `AdvanceLoose` (`Fumbles.Recovery`): 1 draw per eligible candidate in `(Fraction, PlayerId)` order until first recovery (`Fumbles.cs:445`).
  - **Porting warning**: Any change to slot assignment, manifold sort, `ResolveAssist` short-circuit, or simultaneous-catch loop shifts all downstream `SplitMix64` draws.

---

## 6. Known Bugs & Correctness Gaps

### High
1. **Down-moment fumbles are suppressed in all scrimmage/exhibition plays (`ContactRuntime.cs:628, 1582`)**: When a tackle downs the carrier (`downed == true`), `endedBeforeBall = scrimmage.HasValue;` sets `repEnded = true` before `AdvanceBall`. `AdvanceBall` gates fumble evaluation on `!repEnded` (`ContactRuntime.cs:1582`), so `Fumbles.EvaluateContact(..., carrierDowned: true)` **never runs** on a downing tackle in scrimmage/exhibition (only in non-scrimmage drills). This breaks the `TackleStrip` path (`Fumbles.cs:120-124, 184`).
2. **Simultaneous catch uses unscaled drill catch probability in full-field mode & breaks 1-draw-per-candidate invariant (`ContestedCatching.cs:217-258`)**: Under `fullFieldContest: true`, candidate `i` uses modified `chance` (e.g., `0.50x` or `clamp(1.25x, 0, 0.72)`), but when `simultaneousCatchToOffense: true` checks opposing candidate `j` at line 251, it calls raw `ExecutionChance(other.Opportunity, skills[otherIndex])`, bypassing full-field contested penalties/caps and consuming an extra RNG draw inside candidate `i`'s branch.
3. **Defense fumble through offense's end zone awards touchback to defense (`PlayOfficiating.cs:149-157`)**: If defense intercepts/recovers, runs toward offense's end zone (`direction = -attackSign`), and fumbles out of bounds through offense's end zone (`spot.X * direction >= Goal`), line 154 sets `possessor = ScrimmageSpots.Other(offense)` (the defense!) instead of `ScrimmageSpots.Other(possessor)`, letting the fumbling defense keep the ball on a touchback.

### Medium
4. **Hardcoded `1/60` s rewind in `ContactGeometry.Detect` vs variable `rate` (`ContactGeometry.cs:24, 117-118`, `ContactRuntime.cs:103`)**: `ContactGeometry.TickSeconds` is `1f / 60f`, ignoring `_dt = 1f / rate` used by `ContactSolver` and `ContactRuntime` (breaks sweep geometry if `rate != 60`). Similarly `PenaltyDetector.InspectLivePlay` hardcodes `> 90` ticks (`PenaltyDetector.cs:108`) instead of `1.5 * rate`.
5. **Passive `ContactSolver` reads stale `_bodies` & `FinalizeMovement` grants `+0.02` balance recovery after active contact damage (`ContactRuntime.cs:488, 566, 2521-2523`)**: `ApplyPair` mutates `players`, `statuses`, and `balances` during the manifold loop, but `_solver.Solve(_bodies, ...)` uses pre-loop `_bodies` (affecting players in both an engagement/tackle and a passive collision, or a just-shed pair falling through at line 1071). Also, `FinalizeMovement` adds `+0.02` `BalanceRecoveryPerTick` whenever `adjustment.BalanceDelta == 0` (passive solver), even if the player just lost balance from a tackle or block!
6. **Three declared penalties are unwired/unimplemented in live exhibition (`PenaltyDetector.cs:18`, `Contracts/RulesContracts.cs:53-54`)**: `CheckFalseStart` is never called by `ExhibitionMatch`; `DefensiveHolding` and `IntentionalGrounding` have enum variants, UI strings, and (for grounding) `PenaltyEnforcer` safety logic (`PenaltyEnforcer.cs:102`), but zero detection logic anywhere.
7. **Null-dereference hazard in `ContactRuntime.Release` (`ContactRuntime.cs:1655-1658, 2440`)**: `ValidPass` permits `action.Receiver is null` (for free-aim throws), and `Release` evaluates `state.Pending.TargetMeters ?? receiver!.PositionMeters + ...`. If both `Receiver` and `TargetMeters` are null (e.g., direct `ContactRuntime` caller bypassing `CommandValidation`), `Release` throws `NullReferenceException`.
8. **Missing football rules**: No second-forward-pass check or ineligible-downfield check (`PenaltyDetector.cs:72-82`); `ForwardProgress` does not apply on OOB when driven backward while wrapped (`PlayOfficiating.cs:72-76, 100-103`); `AlignmentValidator.Inspect` & `CheckFalseStart` assume `Players` array is pre-sorted by slot matching `offense.Slots` (`AlignmentValidator.cs:24-39`, `PenaltyDetector.cs:24-35`); `ContactRuntime.cs:683` only emits `SimulationEventKind.Safety` for `TeamId == 1`.

### Low
9. **Dead code & minor asymmetries**:
   - `ContactRuntime.cs:1331-1335`: `if (existing >= 0)` inside `if (attempt.WrapEstablished)` is unreachable because `Tackling.Attempt` routes all `assisted` successes through `ResolveAssist`, which returns `WrapEstablished = false` (`Tackling.cs:229-242, 440-458`).
   - `ContactRuntime.cs:1441` passes `Fraction = 1f` on reach tackles, making `Tackling.ResolveFailedAttempt`'s `late = Fraction > 0.88f` (`Tackling.cs:477`) always true so failed reach tackles never report `CarrierStumbled`.
   - `ContactRuntime.cs:1631` uses `>= ThrowHitEvaluationThreshold` (`0.55f`) while `Fumbles.EvaluateThrowHit` uses `<= ThrowHitEvaluationThreshold` (`Fumbles.cs:284`).
   - `TipCooldownPlayerSlot` is never cleared on cooldown expiry (`ContactRuntime.cs:1808-1810`), so a previously tipped pass behaves as `TipCooldownPlayerSlot >= 0` on later drops (`ContactRuntime.cs:1781, 1912`).
   - `ContactRuntime.cs:1583-1586` mixes post-tackle `_bodies[ownerSlot]` (rebuilt at line 580) with pre-tackle `carrierContact` (captured at line 520).
   - Validation bounds differ across modules (`Mass <= 500` in `Blocking`/`Fumbles` vs `1000` in `ContactGeometry`/`Tackling`; `Radius <= 1` / `10` vs `[0.2, 0.6]`).
   - `PenaltyEnforcer.Resolve` picks only `.First(...)` matching flag (`PenaltyEnforcer.cs:51`), so multiple simultaneous same-team live fouls drop the rest.

---

## 7. Test Coverage

Executed `dotnet test tests/OpenGridiron.Tests/OpenGridiron.Tests.csproj --no-build --filter "FullyQualifiedName~Contact|FullyQualifiedName~Rules|FullyQualifiedName~CatchingTests"` — **342/342 passed** (0 failed, 0 skipped, 37 s).

| Suite | Files | `[Fact]` / `[Theory]` cases | Focus |
|---|---|---|---|
| `ContactSolver` | `ContactGeometryTests.cs`, `ContactSolverTests.cs`, `ContactSolverBenchmarks.cs` | 8 + 17 + 1 (26) | Swept first-touch, coincident fallback, canonical order, restitution, momentum, KE guard, traction budget |
| `ContactBlocking` | `BlockingEngageTests.cs`, `BlockingRushTests.cs`, `BlockingSustainTests.cs`, `BlockingValidationTests.cs` | 9 + 5 + 10 + 10 (34) | Initial leverage, bull/speed/rip rush, double-team, manual rush, shed, input validation |
| `ContactTackling` | `TackleEligibilityTests.cs`, `TackleOutcomeTests.cs`, `TackleRandomnessTests.cs`, `TackleSustainTests.cs`, `TackleValidationTests.cs`, `TackleMeasurementsTests.cs` | 16 + 11 + 6 + 6 + 6 + 1 (46) | Approach/facing/reach checks, wrap/drag/power/dive, 1-draw & 0-draw invariants, gang assist, calibration |
| `ContactCatch` | `ContestedCatchingCollectTests.cs`, `ContestedCatchingResolveTests.cs` | 10 + 15 (25) | Arbitration order, 1-draw invariant, contact impairment, PBU deflection velocity, simultaneous catch |
| `ContactFumbles` | `ContactFumbleEvaluationTests.cs`, `FumbleCalibrationTests.cs`, `FumblePhysicsTests.cs`, `RecoveryTests.cs` | 15 + 1 + 3 + 14 (33) | Threshold 0-draw, blindside/ball-side exposure, throw-hit strip, release bounds, recovery ordering |
| `ContactIntegration` | `CarrierMoveTests.cs`, `RuntimeIntegrationTests.cs`, `TippedPassScenarios.cs` | 10 + 6 + 4 (20) | Juke/spin/stiff-arm/truck/dive/slide, overlap separation, simultaneous tackler monotonicity, engaged fumble, 30-tick cooldown, live tipped pass |
| `ContactScenarios` | `ContactArbitrationTests.cs`, `ContactCalibrationTests.cs`, `ContactSolverScenarios.cs`, `ContactBenchmarks.cs` | 14 + 6 + 35 + 2 (57) | Canonical order proofs, multi-contact pileups, calibration cohorts, throughput benchmarks |
| `PassingReceiver` | `CatchingTests.cs` | 12 | Swept reach/height/alignment/speed checks, quality, 1-draw execution |
| `Rules` | `RulesTests.cs`, `PlayOfficiatingTests.cs`, `DefensivePassInterferenceTests.cs`, `PassDefenseScenarios.cs` | 26 + 17 + 10 + 13 (66) | Ruleset JSON validation, alignment/offside, holding, DPI (end-zone & exhibition flow), OOB/TD/safety/touchback/forward-progress, 11v11 pass-defense cohort |

**Coverage gaps observed**:
- No test exercises down-moment `TackleStrip` fumbles in `scrimmage.HasValue` (exhibition/full-field) mode — masking High Bug #1.
- No test exercises `PlayOfficiating.Rule` when defense recovers/intercepts and fumbles OOB through offense's end zone — masking High Bug #3.
- `PenaltyDetector.CheckFalseStart` is tested standalone (`RulesTests.cs:60`) with no `ExhibitionMatch` integration test (masking Medium Gap #6); `DefensiveHolding` and `IntentionalGrounding` have no detection tests.
- No `ContactRuntime` test runs at `rate != 60` Hz (masking Medium Gap #4).
