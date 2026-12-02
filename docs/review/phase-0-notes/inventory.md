# Phase 0 — Code Inventory (read-only)

**Worktree:** `C:\Users\rexxs\Documents\open-gridiron-playlab`
**Commit:** `573de62` (branch head at time of scan)
**Scope:** `src/OpenGridiron.Simulation`, `src/OpenGridiron.Contracts`
**Method:** `Select-String` (ripgrep-equivalent) literal/symbol sweeps + targeted file reads. No file was modified except this one. `dotnet test` executed once on `OpenGridiron.sln`.

---

## 1. Pro-rules / 11-man hard-coding

### 1.0 Where the rules actually live

There **is** a ruleset abstraction, and it is the pro rulebook by default:

| Where | Literal | Encodes |
|---|---|---|
| `Contracts/RulesContracts.cs:10` | `Id = "pro-2025-v1"` | default ruleset identity |
| `Contracts/RulesContracts.cs:10` | `Name = "Professional 2025"` | display name |
| `Contracts/RulesContracts.cs:11` | `"2025 NFL Official Playing Rules"` | pinned reference rulebook |
| `Simulation/Rules/RulesetCatalog.cs:13` | `Pro2025 { get; } = new()` | built-in singleton = the NFL defaults |
| `Simulation/Rules/RulesetCatalog.cs:59` | `ruleset.Id == Pro2025.Id` guard | modified rulesets must take a new ID |

`RulesetDefinition` (a data record, JSON round-trippable) carries the scalar rules. `ExhibitionMatch` reads `_config.Ruleset` for kickoff/touchback/try/clock/OT. **However**, a large second tier of rules is hard-coded in `const` fields, static `FieldDimensions.Reference` reads, and bare literals that never consult the ruleset. Those are the portability problem.

### 1.1 Field geometry

| file:line | literal | encodes | ruleset-driven? |
|---|---|---|---|
| `Contracts/FieldCoordinates.cs:81` | `100 * MetersPerYard` | goal line to goal line = 100 yd | no (compile-time `Reference`) |
| `Contracts/FieldCoordinates.cs:82` | `10 * MetersPerYard` | end zone depth = 10 yd | no |
| `Contracts/FieldCoordinates.cs:83` | `(160.0 / 3) * MetersPerYard` | width = 53⅓ yd (**≈48.77 m**) | no |
| `Contracts/FieldCoordinates.cs:122` | `4 * MetersPerInch` | painted yard-line width 4 in | no |
| `Contracts/FieldCoordinates.cs:125` | `2 * MetersPerFoot` | hash mark length 2 ft | no |
| `Contracts/FieldCoordinates.cs:128` | `70 * MetersPerFoot + 9 * MetersPerInch` | hash inbound edge **70 ft 9 in** from sideline (**23 yd 9 in**) | no |
| `Contracts/SimulationConfiguration.cs:15` | `DefaultPracticeRunoffMeters = 5` | practice runoff | n/a |
| `Contracts/SimulationConfiguration.cs:16` | `MaximumPracticeRunoffMeters = 20` | runoff cap | n/a |
| `Simulation/Rules/ScrimmageSpots.cs:21,24` | `50f` | midfield = 50 yd (yard↔world origin) | no |
| `Simulation/Rules/ScrimmageSpots.cs:9,10` | `FieldDimensions.Reference.*` | goal-line / sideline in meters (static readonly) | no |
| `Simulation/Exhibition/ExhibitionGameProgression.cs:18` | `GoalLineYards = 100f` | 100-yd field | no |
| `Simulation/Exhibition/ExhibitionGameProgression.cs:17` | `ChainLengthYards = 10f` | first-down chain 10 yd | no |
| `Simulation/Exhibition/ExhibitionMatch.Progression.cs:130,261,950` | `100 - spot` | 100-yd field assumption | no |
| `Simulation/Strategy/GameSituationEvaluator.cs:175,627,641` | `100f - los` / `100f` | 100-yd field in win-prob math | no |
| `Simulation/Strategy/SituationalCoach.cs:936` | `100f - losYards` | 100-yd field | no |
| `Simulation/Stats/ExhibitionStatsRecorder.cs:901` | `100 - los` | 100-yd field | no |
| `Simulation/Intelligence/DefenseCoordination.cs:31` | `FieldMaxX = 48.0f` | practice half-length, metres | no |
| `Simulation/Intelligence/DefenseCoordination.cs:32` | `FullFieldMaxX = 112.0f` | full-field half-length, metres | no |
| `Simulation/Intelligence/DefenseCoordination.cs:33` | `FieldMaxY = 23.0f` | half-width cap, metres (sideline = 24.38 m) | no |
| `Simulation/Intelligence/DefenseCoordination.cs:848,849,888,889` | `±23.0f` | zone lateral bounds, metres | no |
| `Simulation/Passing/ReceiverRoutes.cs:328` | `sidelineLimit = 22.0f` | **hard-coded sideline in metres** — duplicates `Field.SidelineYMeters` (24.384) | no |
| `Simulation/Passing/ReceiverRoutes.cs:329,334,339` | `endLineLimit = 46.0f` / `+5.5f` | **hard-coded end line in metres** — duplicates `Field.EndLineXMeters` (54.864) | no |
| `Simulation/Passing/ReceiverRoutes.cs:458-464` | `22.0f`, `46.0f` | same duplicated bounds | no |
| `Simulation/Intelligence/PreSnapReposition.cs:100` | `60`, `40` | alignment sanity box (not the reference field) | no |
| `Simulation/Passing/ForwardPassEligibility.cs:328` | `EndLineXMeters - 1.0f` | ad-hoc end-line inset | no |
| `Simulation/Passing/ForwardPassEligibility.cs:374` | `SidelineYMeters + 1.5f` | ad-hoc sideline overrun | no |

> Note: `48.77` and `53.3` do **not** appear as literals; the width is derived as `160/3` yd. There is **no 18 ft 6 in / 6.17 yd college hash** anywhere — the hash is the 70 ft 9 in pro placement on a 53⅓-yd field, and `HashMarkCenterYMeters` is `null` when the field is too narrow.

### 1.2 Player counts (11 / 22)

| file:line | literal | encodes |
|---|---|---|
| `Simulation/Intelligence/DefenseCoordination.cs:25` | `OffenseCount = 11` | 11-man offense assumption |
| `Simulation/Intelligence/PlayRuntime.cs:35` | `OffenseCount = 11` | same |
| `Simulation/Intelligence/OffensePolicy.Blocking.cs:10,11` | `OffenseSlotCount = 11`, `OpponentCount = 11` | 11v11 blocking |
| `Simulation/Intelligence/PlaybookLoader.cs:25` | `MaximumSlots = 11` | play definition slot cap |
| `Simulation/Intelligence/OffensePolicy.cs:625` | `> 11` | slot-count validation |
| `Simulation/Rules/AlignmentValidator.cs:27` | `players.Length == 11 && slots.Length == 11` | **11 men on the field, exactly** |
| `Simulation/Rules/AlignmentValidator.cs:57` | "seven on the line" | 7-on-line formation rule, hard-coded message/logic |
| `Simulation/Kicking/LiveKickPlay.cs:141` | `blockPlay.Slots.Count != 11` | 11-man place-kick protection |
| `Simulation/Strategy/PlayFlip.cs:102` | `play.Slots.Count != 11` | 11-slot mirror requirement |
| `Simulation/Teams/DepthChartResolver.cs:67` | `SlotOffset => IsOffense ? 0 : 11` | defense slots 11..21 |
| `Simulation/Teams/DepthChartResolver.cs:126` | `slots.Length > 11` | 11-man depth chart |
| `Simulation/Teams/DepthChartResolver.cs:198` | `!= 11` on both sides | 11v11 matchup |
| `Simulation/Exhibition/ExhibitionMatch.cs:261` | `.Take(11)` | 11 starters |
| `Simulation/Exhibition/ExhibitionMatch.cs:1279` | `entry.Slot < 11 ? offense : defense` | **side is encoded in slot index**, not a field |
| `Simulation/Exhibition/ExhibitionMatch.cs:1452` | `int slot = 11 + index` | defense slot base |
| `Simulation/Exhibition/ExhibitionMatch.cs:1722` | `Slots.Count != 11` + `Range(0, 11)` | play must have exactly slots 0..10 |
| `Simulation/Exhibition/ExhibitionMatch.cs:1725` | `TargetSlot >= 11` | assignment bound |
| `Simulation/Kernel/MatchRunner.cs:20` | `MaximumDrillPlayers = 22` | 22 = 11v11 drill cap |
| `Simulation/Kernel/MatchRunner.cs:516` | `Owner.Value: > 0 and <= 11` | **player ID 1..11 means offense** |
| `Simulation/Stats/ExhibitionStatsRecorder.cs:823` | `player.Value <= 11 ? Offense : Other` | same ID-range side encoding |
| `Simulation/Strategy/OpponentAdaptationTracker.cs:337` | `assignment.Player.Value > 11` | same |
| `Simulation/Kicking/LiveKickPlay.Kickoff.cs:68` | `int blocker = slot - 11` | kick-team slot base |
| `Simulation/Kicking/KickReturnSimulation.cs:19` | `CoverageCount = 6` | kick coverage unit = 6 |
| `Simulation/Content/ContentLimits.cs:28` | `MaximumSpeedMetersPerSecond = 11` | (false positive: speed, not players) |

> Structural finding: "which side is this player on" is derived from `PlayerId`/slot numeric range (`≤11` = offense) in at least four places rather than from a `TeamSide`/`Role` field. That is the deepest 11-man coupling and will resist any 9-man/7-man or 12-man variant.

### 1.3 Catch / inbounds rule

| file:line | construct | encodes |
|---|---|---|
| `Simulation/Contact/ContactRuntime.cs:2396-2420` | `InboundsCatchCount(...)` | a catch survives iff the **interpolated body position** at the catch fraction is `!IsOutsideField(...)` |
| `Simulation/Contact/ContactRuntime.cs:1754` | call site | applied after the ball step, skipped when the sweep ends dead at ≥1.0 fraction |
| `Simulation/Contact/ContestedCatching.cs` | contest resolution | catch quality / separation, no boundary rule |

> There is **no feet model at all**. No "one foot" (college) and no "two feet" (pro) rule; no body-part or toe-tap logic; no "survive the ground" completion rule. Catches are a single point-in-bounds test on the torso position. Any switch that keys on "two feet inbounds vs one" cannot be expressed in the current code shape — it needs a new concept, not a flag.

### 1.4 Penalties

`PenaltyKind` (`Contracts/RulesContracts.cs:52`) contains only: `None, FalseStart, Offside, DelayOfGame, IllegalFormation, OffensiveHolding, DefensiveHolding, DefensivePassInterference, IllegalForwardPass, IntentionalGrounding, KickoffOutOfBounds, KickoffShortOfLandingZone`.

| file:line | literal | encodes |
|---|---|---|
| `Simulation/Rules/PenaltyDetector.cs:15` | `5` | delay of game = 5 yd (hard-coded) |
| `Simulation/Rules/PenaltyDetector.cs:32-33` | `5`, `0.35 m` | false start = 5 yd; 0.35 m movement tolerance |
| `Simulation/Rules/PenaltyDetector.cs:78-79` | `5` | illegal forward pass = 5 yd |
| `Simulation/Rules/PenaltyDetector.cs:112` | `10` | offensive holding = 10 yd (hard-coded) |
| `Simulation/Rules/PlayOfficiating.cs` (illegal formation flag) | `5` | illegal formation = 5 yd |
| `Simulation/Rules/PenaltyEnforcer.cs:128` | `Yardage * ScrimmageSpots.Yard` | yd→m, then half-the-distance-to-goal cap |
| `Simulation/Rules/PenaltyDetector.cs:191` | spot foul | DPI = spot of foul (pro rule) |

> **Absent:** illegal contact (the "5 yards" defensive-contact foul), 12-men/too-many-on-field, roughing the passer, facemask, offensive pass interference, neutral-zone-infraction auto-first-down, and any 15-yard personal foul. `PenaltyKind.DefensiveHolding` exists in the enum but has **zero** references in `src/OpenGridiron.Simulation` (dead enum value). Penalty yardages are literals in the detector, not `RulesetDefinition` members.

### 1.5 Clock

| file:line | literal | encodes |
|---|---|---|
| `Contracts/RulesContracts.cs:12` | `900`, `40`, `25` | quarter 15 min, play clock 40 s, administrative 25 s |
| `Contracts/RulesContracts.cs:20` | `120`, `300` | 2-min warning; second-half out-of-bounds stop = 300 s (5 min) |
| `Contracts/RulesContracts.cs:21` | `120` | first-half out-of-bounds stop = 120 s (2 min) |
| `Simulation/Exhibition/ClockPolicy.cs:81` | `TwoMinuteWarningSeconds * _tickRateHz` | warning window from ruleset ✔ |
| `Simulation/Exhibition/ClockPolicy.cs:111-113` | quarter `2` / `>= 4` | which halves get the 2-min / 5-min out-of-bounds rule |
| `Simulation/Exhibition/ClockPolicy.cs:266` | `StandardPlayClockSeconds - 1` | accelerated-clock floor bound |
| `Simulation/Exhibition/ExhibitionMatch.cs:20` | `TickRateHz = 60` | **engine tick rate hard-coded as a const**, parallel to `SimulationConfiguration.TickRateHz` |
| `Simulation/Exhibition/ExhibitionMatch.Progression.cs:627` | `900f * TickRateHz` | **hard-coded 15-min quarter** in the AI runoff scale — ignores `Ruleset.QuarterLengthSeconds` |
| `Simulation/Exhibition/ExhibitionMatch.cs:21-30` | `2 * TickRateHz`, `1 * TickRateHz`, `5 * TickRateHz`, `TickRateHz / 2` | AI ready windows / kneel duration |

> The 40 s vs 25 s split is ruleset data. But `900f` at `Progression.cs:627` silently re-hard-codes the quarter length, so a shorter-quarter ruleset gets a wrong runoff scale.

### 1.6 Kicking

| file:line | literal | encodes |
|---|---|---|
| `Contracts/RulesContracts.cs:14` | `35`, `0`, `20` | kickoff from the 35; landing zone 0–20 |
| `Contracts/RulesContracts.cs:15` | `35`, `20` | fly touchback → 35; bounced touchback → 20 |
| `Contracts/RulesContracts.cs:16` | `40` | short-kickoff spot (penalty) |
| `Contracts/RulesContracts.cs:19` | `5.6388f` | **upright width 6.17 yd (18 ft 6 in)** in metres |
| `Contracts/RulesContracts.cs:19` | `3.048f` | crossbar height 10 ft in metres |
| `Simulation/Kicking/GoalpostGeometry.cs:14` | `35 * MetersPerFoot` | upright height 35 ft (pro); college is 30 ft — hard-coded, not in ruleset |
| `Simulation/Kicking/GoalpostGeometry.cs:13` | `PostRadiusMeters = 0.055f` | post radius |
| `Simulation/Kicking/KickingPhysics.cs:16` | `HoldDepthMeters = 7 * Yard` | **7-yard hold depth** behind the LOS |
| `Simulation/Kicking/KickReturnSimulation.cs:18` | `DynamicSetupYards = 40` | return setup depth |
| `Simulation/Kicking/KickReturnSimulation.cs:216` | `LegalTravelMeters = 10 * Yard` | onside kick must travel 10 yd |
| `Simulation/Kicking/KickoffSequence.cs:53` | `1.8f`, `7.5f` | return-pace heuristic |
| `Simulation/Exhibition/ExhibitionMatch.Kicking.cs:134` | `1.8f`, `7.5f` | duplicated return-pace heuristic |
| `Contracts/RulesContracts.cs:16` | `ExtraPointSpotYards = 15`, `TwoPointSpotYards = 2` | try spots (pro) ✔ |
| `Simulation/Exhibition/ExhibitionMatch.Progression.cs:120,129` | `ExtraPointSpotYards` / `TwoPointSpotYards` | try relocation from ruleset ✔ |

> The 6.17-ish upright width and 10-ft crossbar **are** in the ruleset (good). Upright height (35 ft), hold depth (7 yd), and onside travel (10 yd) are not.

### 1.7 Overtime

| file:line | literal | encodes |
|---|---|---|
| `Contracts/RulesContracts.cs:13` | `600`, `true`, `true` | OT period 10 min; both teams possess; ties allowed |
| `Contracts/RulesContracts.cs:21` | `2` | OT timeouts |
| `Simulation/Exhibition/OvertimePolicy.cs:21-36` | `OpeningTouchdown`, `AnsweringPossessionPending` | **pro 2025 rule**: opening TD owes the opponent a possession |
| `Simulation/Exhibition/OvertimePolicy.cs:127-134` | defensive score on opening possession ends game | pro rule |
| `Simulation/Exhibition/OvertimePolicy.cs:194-202` | sudden death after both possess, tie allowed | pro regular-season rule |
| `Simulation/Exhibition/ClockPolicy.cs:377-408` | `OvertimePeriodLengthSeconds * _tickRateHz`, `OvertimeTimeouts` | ✔ from ruleset |

> OT is ruleset-parameterised for duration/timeouts/ties, but the *shape* of OT (answer-possession vs college "each team gets one possession from the 25") is compiled into `OvertimePolicy` control flow; `OvertimeBothTeamsPossess=false` only short-circuits openings, it does not produce a college OT.

---

## 2. Determinism audit (`src/OpenGridiron.Simulation`)

Summary counts: `MathF.*` 557 calls · `Vector2/Vector3` 1785 mentions · `.OrderBy` 47 · `foreach` 187.

**Clean results** (zero occurrences anywhere in `Simulation` + `Contracts`):
`DateTime` · `Stopwatch` · `new Random(` / `Random.Shared` · `Task.` · `async` · `await` · `Parallel.` · `GetHashCode` · `Math.FusedMultiplyAdd`.

Randomness is a single hand-rolled `SplitMix64` (`Kernel/SplitMix64.cs`) seeded explicitly; seeds are derived per subsystem (`seed ^ 0xA8539F`, `seed ^ 0x1AEC2B`). No wall clock, no thread pool, no ambient RNG in the sim path.

### 2.1 Ordering constructs

| file:line | construct | sim-path? |
|---|---|---|
| `Kernel/MatchRunner.cs:140` | `.OrderBy(i => _roster[i].Pose.EntityId.Value)` — unique key | yes |
| `Kernel/MatchRunner.cs:418,478,525,537,557,576` | `foreach` over `CommandEnvelope[]` / `int[]` — dense arrays | yes |
| `Intelligence/PlaybookLoader.cs:116,130,138` | `.OrderBy(Slot)` — slot uniqueness validated | no (load) |
| `Intelligence/PlayDrill.cs:67,79,80,111` | `.OrderBy(Slot)` | yes |
| `Intelligence/PlayRuntime.cs:120` | `.OrderBy(ZoneCenter.Y)` — **distinctness enforced** (`Distinct().Count() != deep.Length → null`) | yes |
| `Intelligence/PreSnapReposition.cs:160,189` | `.OrderBy(Slot)` | yes |
| `Rules/AlignmentValidator.cs:111` | `.OrderBy(Y).ThenBy(Slot)` — tie broken | yes |
| `Rules/PenaltyDetector.cs:24,48` | `.OrderBy(Slot)` | yes |
| `Rules/PlayOfficiating.cs:241` | `foreach` over `ImmutableArray` history | yes |
| `Strategy/PlayFlip.cs:108` | `.OrderBy(Y)` — **no ThenBy**; Y collisions possible for symmetric alignments | yes |
| `Strategy/SituationalCoach.cs:71,78` | `foreach (KeyValuePair …)` over `IReadOnlyDictionary` — fills another dictionary; order-insensitive | yes |
| `Strategy/SituationalCoach.cs:448` | `.OrderBy(Family).ThenBy(Id, Ordinal)` — tie broken | yes |
| `Strategy/TeamStrengthProfile.cs:99` | `.OrderBy(DepthOrder).ThenBy(PlayerId)` — tie broken | yes |
| `Strategy/PlayCallerPublicInfo.cs:105,163` | `.OrderBy(Slot)` / `.OrderBy(Rank)` — Rank ties unbroken | unsure |
| `Stats/ExhibitionStatsRecorder.cs:75` | `.OrderBy(Team).ThenBy(Player)` — tie broken | yes |
| `Stats/PlayCallLog.cs:100` | `.OrderByDescending(Calls).ThenBy(PlayId, Ordinal)` — tie broken | yes |
| `Stats/GameReportExporter.cs:207,227,246,266` | `.OrderByDescending(yards/stats)` — no tie break; stable sort ⇒ source order | no (report) |
| `Teams/DepthChartResolver.cs:237,262` | `.OrderByDescending(KickerScore)` — no ThenBy; LINQ stable sort ⇒ roster order | yes |
| `Teams/DepthChartResolver.cs:287` | `.OrderBy(DepthOrder)` — no ThenBy | yes |
| `Teams/TeamValidator.cs:300,304` | `.OrderByDescending(score)` | no (load) |
| `Exhibition/ExhibitionMatch.cs:1712-1715` | `SortedDictionary<string,…>(StringComparer.Ordinal)` | yes |
| `Exhibition/ExhibitionFactory.cs:84` | `Dictionary<TeamSide,…>` — fixed 2 keys | yes |

### 2.2 Collections iterated or used in the sim path

| file:line | construct | sim-path? |
|---|---|---|
| `Kernel/MatchRunner.cs:24,25` | `Dictionary<PlayerId,int>`, `Dictionary<ControllerId,long>` — **lookup only**, never enumerated | yes |
| `Exhibition/ExhibitionMatch.cs:39-41` | `SortedDictionary` playbooks — ordered by design | yes |
| `Teams/FatigueTracker.cs:232,246,324` | `foreach` over `List<PlayerId>` — insertion order | yes |
| `Rules/PenaltyDetector.cs:50` | `HashSet<(PenaltyKind,PlayerId)>` — `Contains`/`Add` only | yes |
| `Stats/PlayCallLog.cs:43` | `Dictionary` enumerated, but final `.OrderBy/ThenBy` fully sorts | yes |
| `Strategy/GameFilmLedger.cs:25` | `HashSet` — membership only | yes |
| `Strategy/OpponentAdaptationTracker.cs:46` | `HashSet` — membership only | yes |
| `Content/*`, `Teams/TeamCatalog.cs` | `Dictionary`/`HashSet` with `StringComparer.Ordinal` — load/validate only | no |

### 2.3 Floating point

| construct | count | concern |
|---|---|---|
| `MathF.Sqrt` | 29 | IEEE-correct but libm/hardware dependent; .NET does not guarantee bit-identical across architectures |
| `MathF.Sin/Cos/Tan` | 21 | transcendental — **platform-varying**, used in kick launch, heading, lane math |
| `MathF.Pow/Exp/Acos/Atan` | 12 | transcendental — AI scoring paths (`CallConcepts`, `SituationalCoach`) |
| `MathF.BitDecrement/CopySign` | — | exact, deterministic |
| `Vector2/Vector3` (`System.Numerics`) | 1785 | hardware-accelerated SIMD; results are IEEE but operand order/FMA contraction can differ by JIT tier |
| `Math.Clamp/Max/Min` | — | exact |

> No `Math.FusedMultiplyAdd` usage, so no explicit contraction. The real cross-platform risk is the ~62 transcendental `MathF` calls plus implicit JIT vectorisation of `System.Numerics` loops. Within one binary on one machine the sim is bit-reproducible (the `ComputeStateHash`/`_historyHash` machinery and `MatchRunnerDeterminismTests` assert this); across architectures/CPUs it is not guaranteed.

---

## 3. Test inventory

Test files under `tests/OpenGridiron.Tests` (counts are `[Fact]` / `[Theory]` occurrences; each `[Theory]` expands by its `[InlineData]` rows at run time).

| Area | File | Fact | Theory | InlineData |
|---|---|---:|---:|---:|
| Cli | Cli\CalibrateCliTests.cs | 10 | 2 | 15 |
| Cli | Cli\CliBenchmarkTests.cs | 2 | 0 | 0 |
| Cli | Cli\CliFailureTests.cs | 14 | 0 | 0 |
| Cli | Cli\CliReplayAdmissionTests.cs | 2 | 1 | 2 |
| Cli | Cli\CliReplayFixtureTests.cs | 5 | 0 | 0 |
| Cli | Cli\CliTestSupport.cs | 0 | 0 | 0 |
| Cli | Cli\LocomotionRecordingTests.cs | 2 | 0 | 0 |
| Cli | Cli\PassingReplayTests.cs | 1 | 0 | 0 |
| Cli | Cli\PracticeCliTests.cs | 2 | 0 | 0 |
| ContactBlocking | ContactBlocking\BlockingEngageTests.cs | 9 | 0 | 0 |
| ContactBlocking | ContactBlocking\BlockingRushTests.cs | 5 | 0 | 0 |
| ContactBlocking | ContactBlocking\BlockingSustainTests.cs | 10 | 0 | 0 |
| ContactBlocking | ContactBlocking\BlockingTestHarness.cs | 0 | 0 | 0 |
| ContactBlocking | ContactBlocking\BlockingValidationTests.cs | 10 | 0 | 0 |
| ContactCatch | ContactCatch\ContestedCatchingCollectTests.cs | 10 | 0 | 0 |
| ContactCatch | ContactCatch\ContestedCatchingResolveTests.cs | 15 | 0 | 0 |
| ContactCatch | ContactCatch\ContestScenario.cs | 0 | 0 | 0 |
| ContactFumbles | ContactFumbles\ContactFumbleEvaluationTests.cs | 15 | 0 | 0 |
| ContactFumbles | ContactFumbles\FumbleCalibrationTests.cs | 1 | 0 | 0 |
| ContactFumbles | ContactFumbles\FumbleCases.cs | 0 | 0 | 0 |
| ContactFumbles | ContactFumbles\FumblePhysicsTests.cs | 3 | 0 | 0 |
| ContactFumbles | ContactFumbles\RecoveryTests.cs | 14 | 0 | 0 |
| ContactIntegration | ContactIntegration\CarrierMoveTests.cs | 10 | 0 | 0 |
| ContactIntegration | ContactIntegration\RuntimeIntegrationTests.cs | 6 | 0 | 0 |
| ContactIntegration | ContactIntegration\TippedPassScenarios.cs | 0 | 1 | 3 |
| ContactScenarios | ContactScenarios\ContactArbitrationTests.cs | 14 | 0 | 0 |
| ContactScenarios | ContactScenarios\ContactBenchmarks.cs | 2 | 0 | 0 |
| ContactScenarios | ContactScenarios\ContactCalibrationTests.cs | 6 | 0 | 0 |
| ContactScenarios | ContactScenarios\ContactScenario.cs | 0 | 0 | 0 |
| ContactScenarios | ContactScenarios\ContactSolverScenarios.cs | 9 | 2 | 24 |
| ContactSolver | ContactSolver\ContactGeometryTests.cs | 8 | 0 | 0 |
| ContactSolver | ContactSolver\ContactScenario.cs | 0 | 0 | 0 |
| ContactSolver | ContactSolver\ContactSolverBenchmarks.cs | 1 | 0 | 0 |
| ContactSolver | ContactSolver\ContactSolverTests.cs | 17 | 0 | 0 |
| ContactTackling | ContactTackling\TackleEligibilityTests.cs | 8 | 2 | 6 |
| ContactTackling | ContactTackling\TackleFixture.cs | 0 | 0 | 0 |
| ContactTackling | ContactTackling\TackleMeasurementsTests.cs | 1 | 0 | 0 |
| ContactTackling | ContactTackling\TackleOutcomeTests.cs | 11 | 0 | 0 |
| ContactTackling | ContactTackling\TackleRandomnessTests.cs | 6 | 0 | 0 |
| ContactTackling | ContactTackling\TackleSustainTests.cs | 6 | 0 | 0 |
| ContactTackling | ContactTackling\TackleValidationTests.cs | 6 | 0 | 0 |
| Content | Content\ContentIntegrationTests.cs | 4 | 0 | 0 |
| Content | Content\ContentPackLoaderTests.cs | 5 | 0 | 0 |
| Content | Content\ContentPackTestSupport.cs | 0 | 0 | 0 |
| Content | Content\ContentPackValidationTests.cs | 25 | 1 | 8 |
| Contracts | Contracts\CommandContractTests.cs | 6 | 1 | 3 |
| Contracts | Contracts\ContactContractTests.cs | 5 | 0 | 0 |
| Contracts | Contracts\FieldConventionTests.cs | 5 | 1 | 4 |
| Contracts | Contracts\M1FieldGeometryTests.cs | 10 | 5 | 48 |
| Contracts | Contracts\PassingContractTests.cs | 2 | 0 | 0 |
| Contracts | Contracts\SnapshotContractTests.cs | 4 | 0 | 0 |
| Contracts | Contracts\ValueAndSerializationTests.cs | 6 | 0 | 0 |
| Exhibition | Exhibition\AcceleratedClockTests.cs | 5 | 3 | 14 |
| Exhibition | Exhibition\AudibleHotRouteProtectionTests.cs | 8 | 0 | 0 |
| Exhibition | Exhibition\AuthoritativeConditionAndStatsTests.cs | 2 | 0 | 0 |
| Exhibition | Exhibition\ClockBoundaryTests.cs | 17 | 2 | 14 |
| Exhibition | Exhibition\DefensiveStrengthExhibitionTests.cs | 2 | 0 | 0 |
| Exhibition | Exhibition\ExhibitionCalibrationTests.cs | 2 | 0 | 0 |
| Exhibition | Exhibition\ExhibitionClockScenarios.cs | 0 | 9 | 42 |
| Exhibition | Exhibition\ExhibitionFactoryIntegrationTests.cs | 2 | 0 | 0 |
| Exhibition | Exhibition\ExhibitionMatchTests.cs | 5 | 0 | 0 |
| Exhibition | Exhibition\ExhibitionPerformanceTests.cs | 3 | 0 | 0 |
| Exhibition | Exhibition\FullFieldPlayTests.cs | 1 | 3 | 16 |
| Exhibition | Exhibition\FullGameLifecycleTests.cs | 14 | 0 | 0 |
| Exhibition | Exhibition\GameProgressionTests.cs | 15 | 6 | 22 |
| Exhibition | Exhibition\HomeFieldPressureExhibitionTests.cs | 4 | 0 | 0 |
| Exhibition | Exhibition\HurryUpPlayFlowTests.cs | 6 | 1 | 2 |
| Exhibition | Exhibition\LiveKickIntegrationTests.cs | 3 | 0 | 0 |
| Exhibition | Exhibition\LivePlaceKickIntegrationTests.cs | 6 | 1 | 5 |
| Exhibition | Exhibition\OnsideKickIntegrationTests.cs | 2 | 0 | 0 |
| Exhibition | Exhibition\OvertimeTests.cs | 17 | 1 | 2 |
| Exhibition | Exhibition\PlayFlipExhibitionTests.cs | 4 | 1 | 2 |
| Exhibition | Exhibition\ReturnCallIntegrationTests.cs | 9 | 2 | 5 |
| Exhibition | Exhibition\TimeoutAvailabilityTests.cs | 1 | 2 | 12 |
| Exhibition | Exhibition\VictoryKneelTests.cs | 6 | 0 | 0 |
| Foundation | Foundation\CliContentFailureTests.cs | 6 | 0 | 0 |
| Foundation | Foundation\CliContentIntegrationTests.cs | 5 | 1 | 2 |
| Foundation | Foundation\FoundationTestSupport.cs | 0 | 0 | 0 |
| IntelligenceDefense | IntelligenceDefense\BatchFiveDefenseScenarios.cs | 3 | 4 | 13 |
| IntelligenceDefense | IntelligenceDefense\DefensePolicyContractTests.cs | 9 | 2 | 4 |
| IntelligenceDefense | IntelligenceDefense\DefenseScenario.cs | 0 | 0 | 0 |
| IntelligenceDefense | IntelligenceDefense\DefensiveStrengthTests.cs | 8 | 3 | 12 |
| IntelligenceDefense | IntelligenceDefense\ManCoverageTests.cs | 11 | 0 | 0 |
| IntelligenceDefense | IntelligenceDefense\RushPursuitTests.cs | 12 | 1 | 2 |
| IntelligenceDefense | IntelligenceDefense\ZoneCoverageTests.cs | 10 | 0 | 0 |
| IntelligenceOffense | IntelligenceOffense\BlockAssignmentTests.cs | 0 | 1 | 2 |
| IntelligenceOffense | IntelligenceOffense\OffensePolicyRouteTests.cs | 6 | 0 | 0 |
| IntelligenceOffense | IntelligenceOffense\OffensePolicyScenario.cs | 0 | 0 | 0 |
| IntelligenceOffense | IntelligenceOffense\OffensePolicyValidationTests.cs | 2 | 0 | 0 |
| IntelligenceOffense | IntelligenceOffense\OffenseQuarterbackTests.cs | 10 | 0 | 0 |
| IntelligenceOffense | IntelligenceOffense\ProtectionSlideAssignmentTests.cs | 3 | 0 | 0 |
| IntelligencePlay | IntelligencePlay\GameplayFeelTests.cs | 6 | 1 | 3 |
| IntelligencePlay | IntelligencePlay\HandoffCarryAssistTests.cs | 3 | 3 | 0 |
| IntelligencePlay | IntelligencePlay\PlayActionFakeTests.cs | 2 | 4 | 5 |
| IntelligencePlay | IntelligencePlay\PlayActionRpoTests.cs | 9 | 5 | 6 |
| IntelligencePlay | IntelligencePlay\PlayIntegrationTests.cs | 7 | 0 | 0 |
| IntelligencePlay | IntelligencePlay\PracticePassLifecycleTests.cs | 4 | 1 | 2 |
| IntelligencePlay | IntelligencePlay\PreSnapMotionTests.cs | 13 | 2 | 2 |
| IntelligencePlay | IntelligencePlay\PreSnapRepositionTests.cs | 7 | 2 | 5 |
| IntelligencePlay | IntelligencePlay\RunPlayTests.cs | 3 | 0 | 0 |
| IntelligencePlay | IntelligencePlay\SimulationIntelligenceTests.cs | 8 | 1 | 2 |
| IntelligencePlaybook | IntelligencePlaybook\AuthenticPlaybookTests.cs | 13 | 3 | 18 |
| IntelligencePlaybook | IntelligencePlaybook\ExpandedPlaybookCatalogTests.cs | 1 | 3 | 17 |
| IntelligencePlaybook | IntelligencePlaybook\PlaybookDigestTests.cs | 13 | 3 | 17 |
| IntelligencePlaybook | IntelligencePlaybook\PlaybookLoaderTests.cs | 28 | 7 | 33 |
| IntelligencePlaybook | IntelligencePlaybook\PlaybookTestSupport.cs | 0 | 0 | 0 |
| IntelligenceScenarios | IntelligenceScenarios\BatchFiveOffenseScenarios.cs | 6 | 2 | 7 |
| IntelligenceScenarios | IntelligenceScenarios\ExpandedPlaybookScenarioTests.cs | 5 | 2 | 11 |
| IntelligenceScenarios | IntelligenceScenarios\PlayReadVariationTests.cs | 3 | 0 | 0 |
| IntelligenceScenarios | IntelligenceScenarios\PlayReplayTests.cs | 2 | 0 | 0 |
| IntelligenceScenarios | IntelligenceScenarios\PlayScenario.cs | 0 | 0 | 0 |
| IntelligenceScenarios | IntelligenceScenarios\PlayScenarioTests.cs | 0 | 1 | 0 |
| IntelligenceScenarios | IntelligenceScenarios\ProductionPlaybookTests.cs | 2 | 4 | 16 |
| Kernel | Kernel\KernelBenchmarks.cs | 1 | 0 | 0 |
| Kernel | Kernel\KernelFixtureTests.cs | 8 | 1 | 3 |
| Kernel | Kernel\MatchRunnerCommandAdmissionTests.cs | 9 | 0 | 0 |
| Kernel | Kernel\MatchRunnerDeterminismTests.cs | 6 | 0 | 0 |
| Kernel | Kernel\MatchRunnerLifecycleTests.cs | 11 | 2 | 6 |
| Kernel | Kernel\MatchRunnerMovementTests.cs | 6 | 1 | 5 |
| Kernel | Kernel\MatchRunnerReplayTests.cs | 8 | 0 | 0 |
| Kernel | Kernel\MatchRunnerScenario.cs | 0 | 0 | 0 |
| Kernel | Kernel\PassingAdmissionTests.cs | 4 | 0 | 0 |
| Kicking | Kicking\KickingPhysicsTests.cs | 8 | 3 | 16 |
| Kicking | Kicking\KickoffTimingTests.cs | 0 | 1 | 6 |
| Kicking | Kicking\KickPreviewTests.cs | 5 | 2 | 7 |
| Kicking | Kicking\LiveKickPlayTests.cs | 19 | 2 | 4 |
| Kicking | Kicking\LivePlaceKickTests.cs | 12 | 0 | 0 |
| Kicking | Kicking\OnsideRecoveryTests.cs | 9 | 0 | 0 |
| Kicking | Kicking\ReturnCallTests.cs | 5 | 0 | 0 |
| Kicking | Kicking\SpecialTeamsResolverTests.cs | 3 | 2 | 13 |
| Locomotion | Locomotion\LocomotionAccelerationTests.cs | 8 | 1 | 3 |
| Locomotion | Locomotion\LocomotionBenchmarks.cs | 1 | 0 | 0 |
| Locomotion | Locomotion\LocomotionBrakingAndTurnTests.cs | 9 | 0 | 0 |
| Locomotion | Locomotion\LocomotionFeelTests.cs | 4 | 6 | 0 |
| Locomotion | Locomotion\LocomotionMeasurementsTests.cs | 1 | 0 | 0 |
| Locomotion | Locomotion\LocomotionProfileAndBoundaryTests.cs | 11 | 0 | 0 |
| Locomotion | Locomotion\LocomotionReplaySoakTests.cs | 2 | 0 | 0 |
| Locomotion | Locomotion\LocomotionScenario.cs | 0 | 0 | 0 |
| Locomotion | Locomotion\LocomotionValidationTests.cs | 9 | 3 | 16 |
| PassingPhysics | PassingPhysics\FootballPhysicsAlignmentTests.cs | 2 | 1 | 0 |
| PassingPhysics | PassingPhysics\FootballPhysicsContactTests.cs | 12 | 0 | 0 |
| PassingPhysics | PassingPhysics\FootballPhysicsFlightTests.cs | 10 | 1 | 6 |
| PassingPhysics | PassingPhysics\FootballPhysicsValidationTests.cs | 11 | 0 | 0 |
| PassingPhysics | PassingPhysics\PhysicsCases.cs | 0 | 0 | 0 |
| PassingPossession | PassingPossession\PossessionTests.cs | 11 | 1 | 2 |
| PassingReceiver | PassingReceiver\CatchingTests.cs | 12 | 0 | 0 |
| PassingReceiver | PassingReceiver\PassingReceiverScenario.cs | 0 | 0 | 0 |
| PassingReceiver | PassingReceiver\ReceiverRoutesTests.cs | 7 | 0 | 0 |
| PassingScenarios | PassingScenarios\LivePassingAndEligibilityTests.cs | 3 | 4 | 8 |
| PassingScenarios | PassingScenarios\PassingBenchmarks.cs | 1 | 0 | 0 |
| PassingScenarios | PassingScenarios\PassingLifecycleTests.cs | 4 | 4 | 9 |
| PassingScenarios | PassingScenarios\PassingMeasurementsTests.cs | 3 | 0 | 0 |
| PassingScenarios | PassingScenarios\PassingOutcomeTests.cs | 12 | 0 | 0 |
| PassingScenarios | PassingScenarios\PassingReplayTests.cs | 5 | 0 | 0 |
| PassingScenarios | PassingScenarios\PassingRouteTests.cs | 4 | 3 | 15 |
| PassingScenarios | PassingScenarios\PassingScenario.cs | 0 | 0 | 0 |
| PassingThrow | PassingThrow\QuarterbackDispersionTests.cs | 6 | 0 | 0 |
| PassingThrow | PassingThrow\QuarterbackFixture.cs | 0 | 0 | 0 |
| PassingThrow | PassingThrow\QuarterbackFlightTimeTests.cs | 1 | 2 | 8 |
| PassingThrow | PassingThrow\QuarterbackPlanTests.cs | 10 | 2 | 12 |
| PassingThrow | PassingThrow\QuarterbackValidationTests.cs | 8 | 1 | 0 |
| Root | ArchitectureBoundaryTests.cs | 2 | 1 | 5 |
| Root | BootstrapSmokeTests.cs | 4 | 1 | 3 |
| Rules | Rules\DefensivePassInterferenceTests.cs | 2 | 2 | 6 |
| Rules | Rules\PassDefenseScenarios.cs | 1 | 1 | 11 |
| Rules | Rules\PlayOfficiatingTests.cs | 5 | 3 | 9 |
| Rules | Rules\RulesTests.cs | 4 | 5 | 17 |
| Stats | Stats\ExhibitionStatsRecorderTests.cs | 10 | 0 | 0 |
| Stats | Stats\GameReportExporterTests.cs | 4 | 0 | 0 |
| Stats | Stats\PlayCallLogTests.cs | 5 | 1 | 3 |
| Strategy | Strategy\AiDifficultyAndConceptTests.cs | 17 | 2 | 33 |
| Strategy | Strategy\HomeFieldPressureEvaluatorTests.cs | 4 | 4 | 17 |
| Strategy | Strategy\LateGameAiDecisionTests.cs | 5 | 0 | 0 |
| Strategy | Strategy\SituationalCoachTests.cs | 15 | 1 | 15 |
| Teams | Teams\DepthChartAndFatigueTests.cs | 14 | 3 | 4 |
| Teams | Teams\TeamCatalogTests.cs | 26 | 4 | 16 |

> 176 files total (152 with tests; 24 are test-support/scenario/fixture files with no `[Fact]`/`[Theory]`).

**Area totals (Fact + Theory methods):**

| Area | Files | Fact | Theory | Methods |
|---|---:|---:|---:|---:|
| Root | 2 | 6 | 2 | 8 |
| Cli | 9 | 38 | 3 | 41 |
| ContactBlocking | 5 | 34 | 0 | 34 |
| ContactCatch | 3 | 25 | 0 | 25 |
| ContactFumbles | 5 | 33 | 0 | 33 |
| ContactIntegration | 3 | 16 | 1 | 17 |
| ContactScenarios | 5 | 31 | 2 | 33 |
| ContactSolver | 4 | 26 | 0 | 26 |
| ContactTackling | 7 | 38 | 2 | 40 |
| Content | 4 | 34 | 1 | 35 |
| Contracts | 7 | 38 | 7 | 45 |
| Exhibition | 23 | 134 | 31 | 165 |
| Foundation | 3 | 11 | 1 | 12 |
| IntelligenceDefense | 7 | 53 | 10 | 63 |
| IntelligenceOffense | 6 | 21 | 1 | 22 |
| IntelligencePlay | 10 | 62 | 19 | 81 |
| IntelligencePlaybook | 5 | 55 | 16 | 71 |
| IntelligenceScenarios | 7 | 18 | 9 | 27 |
| Kernel | 9 | 53 | 4 | 57 |
| Kicking | 8 | 61 | 10 | 71 |
| Locomotion | 9 | 45 | 10 | 55 |
| PassingPhysics | 5 | 35 | 2 | 37 |
| PassingPossession | 1 | 11 | 1 | 12 |
| PassingReceiver | 3 | 19 | 0 | 19 |
| PassingScenarios | 8 | 32 | 11 | 43 |
| PassingThrow | 5 | 25 | 5 | 30 |
| Rules | 4 | 12 | 11 | 23 |
| Stats | 3 | 19 | 1 | 20 |
| Strategy | 4 | 41 | 7 | 48 |
| Teams | 2 | 40 | 7 | 47 |
| **Total** | **176** | **1,066** | **174** | **1,240** |

### 3.1 Test run

Command (executed once, verbatim):

```
dotnet test C:\Users\rexxs\Documents\open-gridiron-playlab\OpenGridiron.sln --nologo
```

Actual output (verbatim summary line):

```
Passed!  - Failed:     0, Passed:  2341, Skipped:     0, Total:  2341, Duration: 5 m 48 s - OpenGridiron.Tests.dll (net10.0)
```

| Metric | Value |
|---|---|
| Failed | 0 |
| Passed | 2,341 |
| Skipped | 0 |
| Total | 2,341 |
| Duration | 5 m 48 s |
| Exit | success (build + test, no warnings/errors captured in the tail) |

> 2,341 executed cases against 1,240 `[Fact]`/`[Theory]` methods — the delta is `[InlineData]` expansion (theories fan out into multiple cases). Baseline is green at commit `573de62`.

---

## 4. Summary

1. Rules are **nominally data-driven** (`RulesetDefinition`, `RulesetCatalog.Load/Save`) but default hard to `"pro-2025-v1"` / `"2025 NFL Official Playing Rules"`.
2. A second, unmanaged tier of rules lives in `const` fields and literals: 11 players, 100-yard field, 7-on-line, 7-yard hold, 35-ft uprights, penalty yardages.
3. Field size is derived once in `Contracts/FieldCoordinates.cs:81-83` (100 yd, 10 yd end zone, 53⅓ yd) — but `ReceiverRoutes.cs:328-329` and `DefenseCoordination.cs:31-33` re-hard-code 22/23/46/48/112 m independent of it.
4. Hash placement is pro-only (70 ft 9 in); there is no college 18 ft 6 in hash and `HashMarkCenterYMeters` goes `null` on narrow fields rather than re-placing.
5. **No inbounds feet rule exists.** Catches are a single interpolated torso point-in-bounds test; one-foot vs two-feet cannot be toggled — it must be built.
6. **No illegal contact.** `PenaltyKind` has 10 fouls, `DefensiveHolding` is dead code, and all penalty yardages (5/10) are literals in `PenaltyDetector`, not ruleset fields.
7. Clock is ruleset-driven except `ExhibitionMatch.TickRateHz = 60` and a hard-coded `900f` quarter at `ExhibitionMatch.Progression.cs:627`, which silently ignores a shortened quarter.
8. Determinism is strong: **zero** `DateTime`, `Stopwatch`, `Random`, `Task`, `async`, `Parallel`, `GetHashCode`; one seeded `SplitMix64`. Residual risk is 29 `MathF.Sqrt` + 33 transcendental `MathF` calls (21 Sin/Cos/Tan, 12 Pow/Exp/Acos/Atan) plus `System.Numerics` JIT variance across architectures.
9. Ordering is mostly sound (47 `OrderBy` sites, most keyed on unique slot/ID); the two unbroken ties in the sim path are `PlayFlip.cs:108` and `DepthChartResolver.cs:237/262` (stable sort saves them only while input order is stable).
10. Tests: **1,240 test methods** (1,066 `[Fact]`, 174 `[Theory]`) across 176 files; `dotnet test` = **2,341 passed, 0 failed, 0 skipped, 5 m 48 s** at `573de62`.
