# PlayLab C# goldens

The exporter drives an AI-controlled, full-field 11v11 `PlayDrill` at 60 Hz. It captures the existing C# behavior from initialization through the first committed `PracticeRepEnded` event. The simulation and its existing replay hashes use the same tick path with or without capture.

## Regenerate v3

Run these PowerShell commands from the repository root with the pinned .NET SDK.

```powershell
dotnet build
dotnet test
./playlab/goldens/generate.ps1
./playlab/goldens/generate.ps1 -Out playlab/goldens/out/reproduction

dotnet run -c Release --project src/OpenGridiron.Cli -- golden --bench --corpus playlab/goldens/corpus.v3.json
```

Commit all changes that feed the exporter before running the script. It resolves HEAD and checks `git status --porcelain -- src content tests 'playlab/goldens/corpus*.json' Directory.Build.props Directory.Packages.props global.json`. An empty result permits it to pass `--tree-clean` and the full source commit to the Release CLI. The scope permits concurrent Rust edits under `playlab/crates` (D-054). The CLI trusts the caller's cleanliness check and performs no Git or shell calls. `--allow-dirty` is available for standalone local exports and records `treeClean: false` when `--tree-clean` is absent. The CLI accepts `--plays-root` for standalone exports, searches, and benchmarks. The script uses the repository's committed playbooks.

Compare the ordered `id`, `seed` and `sha256` fields of both generated manifests on the same environment before archiving one as `playlab/goldens/manifest.v3.json`. Each run creates a unique generation directory alongside its manifest. Locate a trace at `<output>/<generation>/<cases[i].file>`. The archived manifest retains the generation name from the producing run. The gzip files are generated artifacts under ignored `out/`. The CLI publishes the manifest by atomic replacement after installing all of the generation's files. Readers can finish reading a previous generation while a new run publishes. Interrupted runs can leave an unreferenced directory. A selected play that reaches 900 ticks without a terminal event aborts export before publication.

Keep `corpus.v1.json`, `manifest.v1.json`, `corpus.v2.json`, `manifest.v2.json` and the Tier 1 vectors for history. The v2 corpus no longer selects under the v3 margin rules: every v2 candidate fails the D-056 overlap margin without the D-064 slop. The v1 manifest records a source commit that predates the exporter because it was made with the original uncommitted exporter patch. Its hashes are hashes of v1 trace JSON. The state-hash fixture `p1-c-state-hashes.txt` was captured at `70d3ad2` on Windows x64 with .NET 10.0.3 and FMA. It hashes the ordered binary sequence of existing `ComputeStateHash()` digests from tick zero through the terminal tick for the first five v1 cases. The regression test checks state hashes tick by tick with diagnostic capture on and off on every environment, and additionally checks the pinned digest on the recorded environment. Instrumentation must never change the fixture. Only a `reference-fixed:` behavior change regenerates it, in that commit, with `OPENGRIDIRON_EXPORT_STATE_HASHES=1 dotnet test -c Release --filter FullyQualifiedName~GoldenHashTests`. P1-F (D-058(d)) and the D-064 contact slop (`0aec9e7`) are the regenerations so far.

To regenerate the Tier 1 vector files:

```powershell
$env:OPENGRIDIRON_EXPORT_GOLDEN_VECTORS = '1'
dotnet test -c Release --filter FullyQualifiedName~TierOneVectorsCoverDeclaredBranches
Remove-Item Env:OPENGRIDIRON_EXPORT_GOLDEN_VECTORS
```

## Corpus and manifest

`corpus.v3.json` has `schemaVersion: 3` and a `cases` array. Each case has a unique lowercase slug `id`, `offense` and `defense` playbook IDs, a u64 starting `seed`, `losXMeters`, `attackSign` (+1 or −1), and `notes`. `strengthCall` accepts `Auto` or `Flip` and defaults to `Auto`. Coordinates are read as f64, and the LOS is narrowed to the engine's f32 after validation. The CLI uses `FullField` and resolves roster profiles and strength from the play call. `ballSpotYMeters` is optional requested lateral metadata. The simulation anchors plays at center, recorded as `resolved.ballSpotYMeters: 0`.

The 128 matrix rows (notes beginning `Matrix:`) are the v2 matrix with unchanged requested seeds. They cross 8 concepts with 8 coverages at two seeds per cell. The positive attack starts at midfield, or at the opponent's 35-yard line for four Two-man matchups whose midfield geometry began with bodies exactly touching. The negative attack starts at the opponent's 10-yard line.

Five D-059 coverage rows (notes beginning `Coverage (D-059):`) add the following:

- two `Flip` strength calls (Shotgun Bunch Spot vs. Cover 2, one per attack sign)
- jet motion vs. a simulated pressure (Dime Single Mug Sim Three, `Flip`)
- jet sweep vs. a seam-match defense
- a designed QB draw vs. Nickel Slot Fire Three

Fifteen outcome-targeted rows name a verified outcome in `notes` and pin it with `targetOutcome`.

The selector examines consecutive seeds from the requested seed and skips 900-tick timeouts (D-059). It advances the seed for any sub-threshold case while keeping the play call and geometry. It preserves distinct matrix seeds within each matchup and requires a targeted row's outcome to occur.

The manifest records the following:

- each row's `requestedSeed` and selected `seed`
- the source commit and SHA-256 of the corpus file bytes
- build and environment identities
- `rejectedCases`, `timedOutCases` and `rejectedCasesBySite`
- SHA-256 of each **uncompressed** UTF-8 trace

Rejection counts by site count each rejected seed once per failing site, so they may overlap. Compare the manifest's OS, architecture, runtime and hardware indicators before comparing trace hashes.

The committed v3 corpus publishes 148 cases from source `e682eff` with `treeClean: true`. On the recorded environment, 79 matrix rows and 3 coverage rows changed seed, through 293 rejected candidates and no timeouts. Rejections by site:

| Site | Rejected seeds |
| --- | ---: |
| `ContactStartsOverlapping` | 223 |
| `BlockRushBalance` | 76 |
| `PlantPivotSpeed`, `ReversePivotSpeed` | 55 each |
| `ContactSweepApproaching` | 29 |
| `SprintAlignment` | 19 |
| `CatchHighestHeight` | 16 |
| `TurnLimit` | 10 |
| `ContactSweepHitBound` | 7 |
| `ContactManifoldFraction` | 5 |
| `BlockTransitionLeverage` | 4 |
| `BlockRushPushback`, `CatchReach` | 2 each |
| `BlockEngagementReach`, `OffenseWindowPassRange` | 1 each |

Both generation runs reproduced all 148 `id`/`seed`/`sha256` triples. Each run totaled 749,239,085 uncompressed bytes and 81,915,565 gzip bytes, and took about 30 s.

## Outcome coverage and seed search

```powershell
dotnet run -c Release --project src/OpenGridiron.Cli -- golden --search empty-choice cover2 fifth-read-completion --max-seeds 2000
dotnet run -c Release --project src/OpenGridiron.Cli -- golden --search singleback-play-action cover3-blitz safety --los-x -45
```

Search scans seeds from 0 through `N-1` in order and returns the first terminating hit that passes the margin rule. Timeouts are skipped and counted. `--max-seeds` accepts 1 through 2,000 and defaults to 2,000. `--los-x` and `--attack-sign` default to 0 m and +1. Output includes the inspected count, timeouts, rejection counts by site, the selected case JSON for the corpus, and its outcome evidence. A miss exits with verification failure. `targetOutcome` uses enum names in corpus JSON and kebab-case names on the command line.

Outcome labels need evidence in the trace (D-059):

- A scramble run needs a pass play whose QB holds the ball under `DecisionTrace.Scramble` and then crosses the line of scrimmage still holding it, with no throw, handoff or sack.
- A play-action completion needs an offensive catch on a `PlayAction` or `Bootleg` pass, after an observed QB fake (`PlayActionFake` or `BootlegFake` within the sell ticks) and an observed fake-back mesh approach, both before pass preparation.
- A fifth-read result needs a fifth primary read selected on the committed pass-preparation tick and a completion to that receiver.
- A defensive breakup needs a pass-defense event followed by an incomplete ruling.
- A recovered forced fumble needs a recovery event after the forced fumble.

| Search outcome | Targeted fixture | Seed | Inspected | Corpus cases |
| --- | --- | ---: | ---: | ---: |
| `interception` | Shotgun Slants vs. Cover 2 | 3 | 4 | 5 |
| `pass-breakup` | Empty Choice vs. Cover 1 | 377 | 378 | 1 |
| `incompletion` | Empty Choice vs. Cover 1 | 3 | 4 | 40 |
| `forced-fumble-recovery` | Shotgun Outside Zone vs. Cover 1 | 185 | 186 | 2 |
| `sack` | Shotgun Verticals vs. Cover 3 Blitz | 11 | 12 | 28 |
| `quarterback-scramble-run` | Two-Minute Out vs. Cover 1 Blitz | 8111 | scan | 1 |
| `carrier-out-of-bounds` | Two-Minute Out vs. Cover 3 | 344 | 345 | 1 |
| `broken-tackle` | Shotgun Inside Zone vs. Cover 3 | 39 | 40 | 6 |
| `touchdown` | Shotgun Inside Zone vs. Dime Quarters, LOS 44.8 m | 2 | 3 | 12 |
| `fifth-read-completion` | Empty Choice vs. Cover 2 | 6472 | scan | 1 |
| `screen-running-back-completion` | Shotgun RB Screen vs. Cover 1 Blitz | 24 | 25 | 11 |
| `play-action-completion` | Singleback Play Action vs. Cover 3 | 10 | 11 | 4 |
| `play-action-completion` (bootleg) | Pistol Boot Flood vs. Cover 3 | 3 | 4 | (included above) |
| `safety` | Singleback Play Action vs. Cover 3 Blitz, LOS −45 m | 9 | 10 | 1 |
| `touchback` | Shotgun Verticals vs. Dime Two-Man, LOS 40 m | 378 | 379 | 2 |

Every outcome is covered, and none is unreachable. Two outcomes are rare under the current reference AI and needed seeds beyond the 2,000-seed search window. The corpus selector accepts any starting seed, so a 10,000-seed scan from seed 2000 was used for each.

- **Scramble run.** Two-Minute Out vs. Cover 1 Blitz produced 38 hits in 10,000 seeds. Seed 8111 was the only hit that passed the margins. Seeds 0–1999 of this matchup had 5 hits, all rejected on margins. LOS and attack-sign variants replay the same seed streams. Two-Minute Out vs. Cover 3 Blitz, Nickel Double Mug Cover 0, Dime Cross Pressure and Nickel Slot Fire Three, plus Shotgun Verticals vs. Cover 1 Blitz and Empty Choice vs. Cover 3 Blitz, had no hits in seeds 0–1999.
- **Fifth-read completion.** Empty Choice vs. Cover 2 produced 3 hits in seeds 2000–11999, and seed 6472 passed. Seeds 0–1999 found no hit against Cover 2 (either attack sign), Cover 1, Cover 3, Dime Quarters, Nickel Split-Field or Dime Two-Man, nor for Empty Quick Outs vs. Cover 2. Before the D-064 slop, seeds 0–999 had 1 hit; after it, seeds 0–11999 had 3. Both counts are too small to tell the rates apart.

## Trace v3

Each case file contains one compact JSON object with `format: "opengridiron.golden"` and `schemaVersion: 3`. V3 differs from v2 only in its margin evidence. Each `outcome.minimumMargin` and `outcome.marginsBySite` entry adds the `scale` used for normalization, and the site list grows by D-057 (below). The gameplay fields are unchanged.

| Field | Meaning |
| --- | --- |
| `case` | Selected case fields, including the final seed and requested lateral ball spot. |
| `metadata` | Runner replay metadata, including content digest, backend, tick configuration and seeds. The manifest identifies the exporter build and environment. |
| `resolved` | Full-field flag, effective LOS, attack sign, lateral anchor, strength selection, frozen play definitions, resolved slots, assignments and ability ratings. Also includes football and practice-bound parameters. For scripted defense initialization use `initial.players[11..21]` and `resolved.ratings`, which contain the strength-aligned positions. |
| `initial` | Detached state at tick zero. |
| `ticks[]` | Every committed tick, in ascending order, including the terminal tick. |
| `outcome` | Terminal event kind and officiator ruling from first-and-ten or goal-to-go with a neutral clock, plus outcome labels and predicate margin evidence. Home and Away map to the original offense and defense respectively. |

Each tick holds the following fields.

| Field | Meaning |
| --- | --- |
| `state.tick` | End-of-step tick number. |
| `state.players[]` | In player-ID order. Player and entity IDs are positive. Team 1 is offense and team 2 defense. Position and velocity components are f32 in m and m/s. Heading is an f64 in radians in [−π, π). |
| `state.ball` | Ball ID, phase, nullable owner, f32 world position, velocity, local-to-world quaternion and angular velocity. The quaternion maps the long axis from local +X. |
| `state.rng` | Committed u64 states of the outcomes, intelligence and world-generation streams. The latter two stay at their play initialization values. |
| `state.latent` | Internal committed `passing`, `contact` and `play` substates, with null for inactive backends. Full-field plays use the contact runtime for the ball. The play's contact state appears at `latent.contact`. V2 omits the duplicate `latent.play.committedSnapshot`. The gameplay fields are normative, subject to the named defense diagnostic exemptions below. |
| `plannedIntents[]` | A row for each slot immediately after Plan and before the carrier stamina sprint gate and locomotion. Slot is zero-based and `playerId.value` is the corresponding player ID. `move` uses world-relative axes, sprint and optional `keepFacing` (default false). `contact` carries action kind, target and aggressiveness. `commanded` and `catch` are the manual override and catch flags. Non-play captures default `catch` to false. Script defender rows (slots 11–21) into the Rust port. |
| `plannedBallAction` | Effective ball intent after arbitration between the submitted and policy actions. |
| `progressionRead` | Selected primary read on this tick, or null. Includes tick, target ID and one-based read number. |
| `appliedCommands[]` | Admitted, normalized external commands in player order. The scripted corpus submits none. |
| `events[]` | Committed events in ordinal order, with event kind, tick and player ID. |
| `draws[]` | Ordered raw RNG draws for the tick. Each entry has `site`, `actor`, `value`, `file` and `line`. The semantic site is an enum name and actor is the player ID, or ?1 for a draw without one. The path and line are secondary C# diagnostics. The u64 `value` is the generator output before conversion by `NextUnitInterval`. |

Coordinates follow ADR-019. The engine rotates play-frame offsets into world space for the pinned attack sign. Each floating field is a shortest round-trip JSON number followed by its raw IEEE-754 bits in a sibling with suffix `b`, for example `"x":1.25,"xb":"3fa00000"`. A scalar float array uses rows with `value` and `valueb`. Hex is lowercase, eight digits for f32 and sixteen for f64. Nonfinite Tier-1 edges are JSON strings (`"NaN"`, `"Infinity"`, `"-Infinity"`) with actual bits alongside. Parse u64 values as integers with full range, especially in JavaScript tooling.

### Semantic draw sites

| Sites | Actor |
| --- | --- |
| `QbDispersionYaw`, `QbDispersionPitch`, `QbDispersionSpeed` | Passing QB. Each site consumes three uniforms in their existing order. |
| `CatchExecution`, `ContestedCatchExecution` | Catch candidate, including a defender attempting an interception. |
| `TackleAttempt`, `SustainWrap` | Tackler. |
| `CarrierMoveCounter`, `ContactStrip`, `ThrowHitStrip` | Ball carrier or throwing QB. |
| `FumbleRecovery` | Player attempting recovery. |
| `WorldGenerationX`, `WorldGenerationY` | Player whose initial pose is being generated by the generic kernel fixture. |

The play's route and progression variation reads fixed seed bits directly. Blocking's shed comparison is deterministic and defense's rush-technique selection uses a stateless seed hash. Neither advances a SplitMix64 stream. Exhibition, kicking, strategy and roster generation use generic per-file sites outside the full-field play trace.

### Predicate margins

The collector receives `(tick, site, actor, value, threshold, scale)` for an evaluated predicate and computes `abs(value - threshold) / scale`. The scale is the site's explicit physical scale when it supplies one, otherwise `abs(threshold)`. A zero scale is an error: under D-056 a zero-valued threshold uses the physical scale of its operands, never an epsilon floor. Roll sites (a uniform draw against a chance) and tick fractions use 1. Sweep sites use the products of their operand lengths. `outcome.marginsBySite` retains the first minimum observation per site, including exempt sites. `outcome.minimumMargin` is the first minimum across eligible observations. A case is rejected when this relative margin is strictly below `1e-4`.

A site is observed only where its comparison can change the result. For example, the alignment check runs only when reach and height already pass, the overlap check only for pairs that are not closing, and the discriminant check only when the closest approach falls inside the tick.

| Family | Sites and comparisons |
| --- | --- |
| Locomotion | `InputSpeedEpsilon` and `VelocitySpeedEpsilon` compare input magnitude and speed to 1e-5. `PlantPivotSpeed` and `ReversePivotSpeed` compare speed to 0.75 m/s. `ReverseAlignment` compares the target velocity's component along travel to −0.05 × target speed, skipped when the target is exactly zero. `ReversalToRestSpeed` compares speed to the planted speed on a reversal. `SprintAlignment` compares the facing alignment to 0.8 when sprint is requested. `TurnLimit` compares the absolute heading offset to the tick's turn allowance. |
| Catch | `CatchReach`, `CatchLowestHeight`, `CatchHighestHeight`, `CatchAlignment` and `CatchRelativeSpeed` cover the catch envelope. `CatchExecutionRoll` compares the draw to the catch chance. `CatchDeferFraction`, `CatchDeferDistance` and `CatchDeferClosing` cover the lone-receiver defer gates. `CatchCandidateFraction` and `CatchCandidateDistance` cover contested candidate ordering. `SimultaneousCatchWindow` compares the first eligible opponent's fraction gap to 1e-4. `ContestedCatchRoll` compares each contested draw to its partition cutoff. |
| Tackle and fumble | `TackleReach` compares separation to arm reach at the live full-field reach-tackle gate (the `Tackling.Evaluate` site stays unreached because every manifold path passes `manifoldThisTick: true`). `TackleApproachAngle`, `TackleFacingCosine`, `TackleAttemptRoll` and `TackleBreakRoll` cover the tackle gates. `WrapReach` compares separation to wrap retention. `FumbleContactIntensity` and `FumbleThrowHitIntensity` compare intensity to the evaluation thresholds. `FumbleStripRoll`, `FumbleRecoveryReach` and `FumbleRecoveryRoll` cover the strip and recovery gates. |
| Blocking | `BlockEngagementReach` (engage and expiry), `BlockEngageLeverage`, `BlockTransitionLeverage`, `ShedRushMargin` (0.06), `BlockRushBalance` (sign, scale 1), `BlockRushPressure` (0.025) and `BlockRushPushback` (−shed threshold). |
| Contact geometry | `ContactStartsOverlapping` compares the start distance to radius sum − slop in metres (D-056, D-064), for pairs that are not closing. `ContactSweepApproaching` compares the approach dot product to zero, scaled by start length × travel length. `ContactSweepDiscriminant` compares the slop-depth discriminant to zero, scaled by 4 × travel² × (radius sum − slop)². `ContactSweepHitBound` compares the slop-depth reach fraction to 1. `ContactManifoldFraction` compares fractions during canonical ordering, and equal positive fractions report a zero margin and are rejected. |
| Offense | `OffenseWindowRouteRelease`, `OffenseWindowSeparation`, `OffenseWindowPassRange` (22 m and 30 m), `OffenseWindowBulletSeparation`, `OffenseWindowAnticipationGap`, `OffenseWindowAnticipationSpeed`, `OffenseWindowScore`, `OffenseWindowRank`, `OffenseScrambleThrowSeparation`, `OffenseRpoRunScore` and `OffenseCheckdownSeparation` cover the throwing-window gates. |

| Exempt margin sites | Reason |
| --- | --- |
| `ContactFractionTieOverlap` | Both fractions are clamped to zero and slot order breaks the tie exactly (D-054). The preceding overlap test is eligible for rejection. |
| `CatchCandidateFractionTieClamped` | Both catch fractions are clamped to exactly 0 or exactly 1. The tie falls through to `CatchCandidateDistance`, which is eligible, and then to the player-ID order (D-054 applied to catch candidates). |
| `PlantStartCosine` (0.995), `PlantFullCosine` (0.87) | These clamp `t` for the C1-continuous smoothstep `t*t*(3-2*t)`, with zero derivative at both ends (D-055). Searching all uses of `plant` in `src/OpenGridiron.Simulation` found only heading steer, braking/planting and grip as gameplay consumers, all continuous at these endpoints. The `plant == 0` and `plant == 1` checks label the test-only locomotion observer, and no gameplay code branches on the plant value or clamped argument. |

### Overlap margin and contact slop (D-064)

With D-056's physical-unit overlap margin, every candidate failed. The probe covered 150 seeds each of Empty Choice vs. Cover 2, three bootlegs (Pistol Boot Flood vs. Cover 3, Singleback PA Boot vs. Cover 2, Pistol Offset Boot Corner vs. Cover 1) and four scramble matchups, under the instrumentation committed in `d67bdc6`. It produced 393 targeted hits, and all 393 failed `ContactStartsOverlapping`. The signed gap `distance − radiusSum` at the predicate shows no float-noise spike at tangency:

| Gap (m), observations within 1 mm in failing hits | Count |
| --- | ---: |
| [−1e-3, −1e-4) | 121,956 |
| [−1e-4, −1e-5) | 5,019 |
| [−1e-5, −1e-6) | 537 |
| [−1e-6, −1e-7) | 80 |
| [−1e-7, 0) | 6 |
| [0, 1e-7) | 6 |
| [1e-7, 1e-6) | 78 |
| [1e-6, 1e-5) | 551 |
| [1e-5, 1e-4) | 4,297 |
| [1e-4, 1e-3) | 29,424 |

The counts grow about tenfold per decade, which is a flat density through zero. Penetration depth (`radiusSum − distance`) in 0.25 mm bins over 200 candidates shows where that density comes from. Depth peaks at 0.75–1.00 mm (25,850 samples), against 10,348 at 0.50–0.75 mm and 11,363 at 1.00–1.25 mm. A tail continues past 40 mm (max 869 mm). Of the observations within 1e-4 relative, 8,453 were passive-solver pairs (5,157 opponents and 3,296 teammates) and 405 were engaged blocks.

**Cause:** the cluster is systemic and comes from the passive solver's resting state. `ContactSolver.ResolveNormal` is fully inelastic below 0.5 m/s closing. `ApplyPositionCorrection` then removes `PositionCorrectionPercent = 0.8` of the end-pose overlap. Locomotion re-proposes the press every tick, so a pressing pair settles at about `0.25 × v × dt` inside the radius sum. That is 0.8 mm at 0.2 m/s. `Detect` rewinds each end pose by its velocity to get the sweep start, which jitters the start distance around that rest point. As a result, the "starts overlapping" predicate is evaluated on straddling pairs every tick. The same population also sat on the radius-sum graze boundary. Once D-057 instrumented `ContactSweepDiscriminant`, it rejected 60 of 60 Empty Choice candidates, before and after the first slop attempt. The practice-rectangle clamp acts only on out-of-bounds bodies and is not needed to explain the data.

**Decision:** D-064(2), a 3 mm contact slop (`ContactGeometry.ContactSlopMeters`, reference-fixed in `0aec9e7`). D-064 expected a sub-millimetre slop. The measured resting mode is itself about 1 mm deep, so a sub-millimetre slop cannot clear it by 10× the 1e-4 band (0.75–1.2 mm). Candidates failing the overlap margin, on 25 seeds × 8 rows:

| Variant | Failing / 200 |
| --- | ---: |
| D-056 as committed | 200 |
| Observe only non-closing pairs, no slop | 177 |
| 1 mm slop band | 145 |
| 3 mm slop band | 118 |
| 3 mm slop band plus slop-depth reach rule (adopted) | 119 |
| 10 mm slop band | 60 |

With the adopted rule, the resting mode sits 2–3 mm, at least 23× the band, inside the threshold. Near the threshold the density is flat, about 310–340 samples per 0.25 mm bin with no spike. These remaining samples are pairs in transit, so they are handled by re-seeding (D-064(3)). The discriminant site dropped from 60/60 to 0/60. `OverlapPredicateIsNotEvaluatedAtTheSolversRestingSeparation` fails on the parent commit with relative margin 8.5e-8.

The physical effect is bounded by 3 mm. A resting or separating touch inside the slop is not position-corrected. A graze that ends less than 3 mm deep registers on the next tick if the pair is still closing. Over 1,000 seeds per matchup, outcome rates before and after the slop were close. Empty Choice vs. Cover 2 had 32 and 32 sacks and 59 and 58 interceptions. Inside Zone vs. Cover 3 had 84 and 78 broken tackles. Verticals vs. Cover 3 moved more: sacks went from 106 to 84, interceptions from 53 to 36 and broken tackles from 44 to 24. The seed-pinned scenario tests were re-pinned in `0aec9e7` with their assertions unchanged.

### Defense-policy parity exemptions

| Field | Exemption |
| --- | --- |
| `state.latent.play.diagnostics[*]` for player IDs 12?22, including the initial projection | Defender `reason` (including rush-move labels), `targetPlayer`, `aimPointMeters`, `score`, `pressureMeters` and `separationMeters`, plus their float bit siblings, describe the reference defense AI. D-011 and D-041 replay the defender's planned intents into Rust. V1 also duplicated these rows under `latent.play.committedSnapshot.intelligence.diagnostics[*]`. V2 emits the kept rows once. |

Phase 2 maps the remaining latent fields module by module and names any further exemptions with their reasons. Gameplay state, events, decisions, applied commands, RNG state, and ordered draw `site`, `actor` and `value` are parity inputs. Draw `file` and `line` identify the C# source location for diagnosis.

## Three-tier comparison

The rules below apply the [port plan](port-plan.md). For finite scalar values, compare with `abs(actual - expected) <= absolute + relative * abs(expected)`. For heading, use the magnitude of the shortest wrapped angular difference with the listed absolute tolerance. Signed-zero bits are recorded for diagnosis. Use the IEEE class for nonfinite edge cases, including the sign of infinity, with exact bits where specifically testing sign or an integer-derived result.

| Field | Tier 1 absolute + relative | Tier 2 absolute + relative |
| --- | --- | --- |
| Position, spot or sweep position (m) | 2e-5 + 2e-6 × magnitude | 1e-4 + 2e-6 × magnitude |
| Velocity (m/s), angular velocity (rad/s) | 2e-5 + 2e-6 × magnitude | 2e-4 + 2e-6 × magnitude |
| Wrapped heading (rad) | 2e-7 absolute | 2e-5 absolute |
| Quaternion components | 3e-6 + 2e-6 × magnitude | 2e-5 + 2e-6 × magnitude |
| Fraction, intent, rating, other f32 unless specified | 3e-7 + 2e-6 × magnitude | 2e-5 + 2e-6 × magnitude |
| Time (seconds) | 3e-7 + 2e-6 × magnitude | 2e-6 + 2e-6 × magnitude |
| Other f64 unless specified | 3e-15 + 3e-14 × magnitude | 1e-9 + 1e-9 × magnitude |
| Yards from LOS | 2e-5 + 2e-6 × magnitude | 2e-4 + 2e-6 × magnitude |

1. **Unit vectors are tight.** Integer, RNG, and branch outputs match exactly. Float outputs use the Tier 1 tolerances. Every table lists the exercised branches. The exporter test verifies the selected branches, including observed locomotion control flow and the ball contact results. Advance each sample independently. Specialize the table for any future modules with distinct scales.
2. **Scenario traces require lockstep through the terminal tick.** Apply the Tier 2 tolerances to continuous state. Events, decisions, possession, commands, RNG states, and ordered draw sites, actors and values match exactly. Compare each committed tick with zero re-syncs. A re-sync is for diagnosing a later divergence. Replay the captured C# defender intents as inputs. An eligible predicate with a relative margin below 1e-4 triggers case replacement under D-004 and D-038.
3. **Outcome distributions require practical equivalence.** Use paired seeds and predeclared TOST margins per outcome metric. Stratify by matchup, actual hash and attack side. Size N from pilot variance, with at least 2,000 pairs for interception and sack metrics. Insufficient precision is inconclusive. Coverage v2 defense uses this tier for C# comparison.

Rust native and wasm use identical canonical trace bytes for their separate determinism gate.

## Tier 1 tables

| File | Rows |
| --- | --- |
| `splitmix64.json` | Six seeds including zero and u64 max. Each seed has 64 raw draws, 64 independent unit intervals from the same seed, the corresponding `unitIntervalsBits`, and the final RNG state. |
| `numerics.json` | Vector2 and Vector3 length, length squared, normalization, dot, distance, lerp and clamp. Quaternion axis-angle, multiplication, normalization and rotation matrix branches. The three spatial components of each lerp result are compared bitwise to four candidate evaluations. |
| `libm.json` | 200 f32 and 200 f64 inputs each for sin, cos, atan2, tan, acos, exp, pow, log, and sqrt. Row arguments `a` and `b` follow .NET call order. Atan2 uses `a = y` and `b = x`. |
| `locomotion.json` | 200 independent `PlayerLocomotion.Advance` inputs and outputs. Required branch labels and each row's observed branches are included. |
| `ball.json` | Step and position prediction, including swept ground bounce, immediate bounce, practice walls, roll, settling, elapsed sweep time and drag-free prediction. |

The vector files carry an environment ID. The SplitMix64 case list is at the root for the Rust verifier. For the remaining files, `table` contains the cases, groups and branch list.

On .NET 10.0.3 Windows x64 with FMA available, `Vector3.Lerp` matches the componentwise evaluation `FusedMultiplyAdd(a, 1f - t, b * t)` in all 87 rows, including all 86 finite rows. Unfused `a * (1f - t) + b * t` matches 57 rows, and `a + (b - a) * t` matches 27. Fusing the other product matches 45 rows. The result characterizes this runtime and hardware path. Use the exported values and tolerance for C# parity and keep the Rust native-to-wasm rule independent.

## Release benchmarks

### V1 reference run

Measured on an AMD Ryzen 7 5800H with Radeon Graphics, 8 cores and 16 logical processors, with the .NET 10.0.103 SDK and .NET 10.0.3 Windows x64 runtime. One corpus pass warmed 51 cases. Three subsequent passes yielded 153 samples. Timing includes runner creation and each committed tick through the whistle. Playbook loading, decision diagnostics, draw logging, trace serialization, match administration and post-play officiating are outside the sample. Wall time uses `Stopwatch` and allocation uses `GC.GetAllocatedBytesForCurrentThread`. Percentiles use nearest rank.

| Metric per play | Mean | p50 | p95 |
| --- | ---: | ---: | ---: |
| Wall time (ms) | | 20.372 | 67.139 |
| Committed ticks | 210.25 | 209 | 306 |
| Allocated bytes | 7,593,586 | 7,523,944 | 11,014,720 |

### V2 runs

Measured on the same Ryzen 7 5800H with .NET SDK 10.0.103 and .NET 10.0.3 Windows x64. Each Release run warmed all 141 selected cases, then timed 423 plays. Selection, diagnostic capture, officiating and serialization are outside the timed samples.

| Run | Wall time p50 (ms/play) | Wall time p95 (ms/play) |
| --- | ---: | ---: |
| 1 | 13.218 | 52.411 |
| 2 | 13.097 | 52.929 |
| 3 | 13.309 | 52.806 |
| Median | 13.218 | 52.806 |
| Min?max | 13.097?13.309 | 52.411?52.929 |

The run-to-run spreads were 0.212 ms at p50 and 0.518 ms at p95. Each run averaged 199.26 ticks per play (p50 192, p95 329) and about 7.19 MB allocated per play (p50 7,007,408 bytes, p95 11,844,632 bytes).

### V3 runs

These were measured on the same Ryzen 7 5800H with .NET 10.0.3 Windows x64, at commit `e682eff`. Each Release run warmed all 148 selected cases and then timed 444 plays. Selection, diagnostic capture, officiating and serialization are outside the timed samples. The hot path's added cost is one null check per instrumented predicate when no observer is installed. The D-064 slop adds one squared-distance comparison per pair, and no observer runs in the bench.

| Run | Wall time p50 (ms/play) | Wall time p95 (ms/play) |
| --- | ---: | ---: |
| 1 | 13.117 | 53.403 |
| 2 | 13.174 | 53.031 |
| 3 | 13.139 | 53.380 |
| Median | 13.139 | 53.380 |
| Min–max | 13.117–13.174 | 53.031–53.403 |

The run-to-run spreads were 0.057 ms at p50 and 0.372 ms at p95. Each run averaged 192.22 ticks per play (p50 184, p95 323) and about 6.94 MB allocated per play (p50 6,680,728 bytes, p95 11,429,392 bytes). The v2 medians were 13.218 ms at p50 and 52.806 ms at p95, over a different case set.
