# PlayLab C# goldens

The exporter drives an AI-controlled, full-field 11v11 `PlayDrill` at 60 Hz. It captures the existing C# behavior from initialization through the first committed `PracticeRepEnded` event. The simulation and its existing replay hashes use the same tick path with or without capture.

## Regenerate v5

Run these PowerShell commands from the repository root with the pinned .NET SDK.

```powershell
dotnet build -c Release
dotnet test -c Release
./playlab/goldens/generate.ps1
./playlab/goldens/generate.ps1 -Out playlab/goldens/out/reproduction

dotnet run -c Release --project src/OpenGridiron.Cli -- golden --bench --corpus playlab/goldens/corpus.v5.json
```

Commit all changes that feed the exporter before running the script. It resolves HEAD and checks `git status --porcelain -- src content tests 'playlab/goldens/corpus*.json' Directory.Build.props Directory.Packages.props global.json`. An empty result permits it to pass `--tree-clean` and the full source commit to the Release CLI. The scope permits concurrent Rust edits under `playlab/crates` (D-054). The CLI trusts the caller's cleanliness check and performs no Git or shell calls. `--allow-dirty` is available for standalone local exports and records `treeClean: false` when `--tree-clean` is absent. The CLI accepts `--plays-root` for standalone exports, searches, and benchmarks. The script uses the repository's committed playbooks.

Compare the ordered `id`, `seed` and `sha256` fields of both generated manifests on the same environment before archiving one as `playlab/goldens/manifest.v5.json`. Each run creates a unique generation directory alongside its manifest. Locate a trace at `<output>/<generation>/<cases[i].file>`. The archived manifest retains the generation name from the producing run. The gzip files are generated artifacts under ignored `out/`. The CLI publishes the manifest by atomic replacement after installing all of the generation's files. Readers can finish reading a previous generation while a new run publishes. Interrupted runs can leave an unreferenced directory. A selected play that reaches 900 ticks without a terminal event aborts export before publication.

The CLI requires a v5 corpus for export. The v1 through v4 corpora and manifests and the Tier 1 vectors remain in the archive. The v1 manifest names a source commit that predates the exporter because it was generated from an uncommitted exporter patch. Its SHA-256 values cover v1 trace JSON. The state-hash fixture `p1-c-state-hashes.txt` was captured at `70d3ad2` on Windows x64 with .NET 10.0.3 and FMA. It hashes the ordered binary sequence of existing `ComputeStateHash()` digests from tick zero through the terminal tick for the first five v1 cases. The regression test checks state hashes tick by tick with diagnostic capture on and off on every environment, and additionally checks the pinned digest on the recorded environment. Instrumentation must never change the fixture. Only a `reference-fixed:` behavior change regenerates it, in that commit, with `OPENGRIDIRON_EXPORT_STATE_HASHES=1 dotnet test -c Release --filter FullyQualifiedName~GoldenHashTests`. P1-F (D-058(d)), the D-064 contact slop (`0aec9e7`), the Coverage v2 integration (`d7fe11f`, `141f1ed`) and the GF-26 bullet speed cap are the regenerations so far.

To regenerate the Tier 1 vector files:

```powershell
$env:OPENGRIDIRON_EXPORT_GOLDEN_VECTORS = '1'
dotnet test -c Release --filter FullyQualifiedName~TierOneVectorsCoverDeclaredBranches
Remove-Item Env:OPENGRIDIRON_EXPORT_GOLDEN_VECTORS
```

## Corpus and manifest

`corpus.v5.json` is `corpus.v4.json` with `schemaVersion: 5`: the same 148 cases and seeds. Only the trace format changed. A corpus has a `cases` array. Each case has a unique lowercase slug `id`, `offense` and `defense` playbook IDs, a u64 starting `seed`, `losXMeters`, `attackSign` (+1 or −1), and `notes`. `strengthCall` accepts `Auto` or `Flip` and defaults to `Auto`. Coordinates are read as f64, and the LOS is narrowed to the engine's f32 after validation. The CLI uses `FullField` and resolves roster profiles and strength from the play call. `ballSpotYMeters` is optional requested lateral metadata. The simulation anchors plays at center, recorded as `resolved.ballSpotYMeters: 0`.

The 128 matrix rows (notes beginning `Matrix:`) use the seeds published in the v3 manifest. They cross 8 concepts with 8 coverages at two seeds per cell. The positive attack starts at midfield, or at the opponent's 35-yard line for four Two-man matchups whose midfield geometry began with bodies exactly touching. The negative attack starts at the opponent's 10-yard line.

Five D-059 coverage rows (notes beginning `Coverage (D-059):`) add the following:

- two `Flip` strength calls (Shotgun Bunch Spot vs. Cover 2, one per attack sign)
- jet motion vs. a simulated pressure (Dime Single Mug Sim Three, `Flip`)
- jet sweep vs. a seam-match defense
- a designed QB draw vs. Nickel Slot Fire Three

Fifteen outcome-targeted rows name a verified outcome in `notes` and pin it with `targetOutcome`.

V4 pins the v3 manifest's published seed for each of the 148 cases (D-071). The exporter runs each pinned seed exactly once. A missing targeted outcome or a 900-tick timeout stops publication so the fixture can be investigated. Searches for replacements are explicit. GF-26 (bullet speed cap) moved `target-touchback` in `corpus.v6.json` from seed 378 to 950, the first hit of `golden --search shotgun-verticals dime-two-man touchback --los-x 40`. The other 147 v6 seeds are unchanged. The archived v3 to v5 files, the Tier 1 vectors and the deprecated Rust port (D-082) keep the behavior from before GF-26.

The manifest records each case ID, seed, outcome and SHA-256 of the uncompressed UTF-8 trace. It also records the corpus SHA-256, source commit, build and environment. Compare the OS, architecture, runtime and hardware indicators before comparing trace hashes.

Two clean Release generations at `416d7f5` reproduced all 148 v4 trace hashes on .NET 10.0.3 Windows x64 with FMA. Both generations totaled 1,046,488,687 uncompressed trace bytes and 169,074,781 gzip bytes. The manifests differed only in their generation directory names. Two clean v5 generations at `0d57587` likewise reproduced all 148 trace hashes, with manifests differing only in the generation name. Every case kept its v4 seed and outcome labels.

## Outcome coverage and seed search

```powershell
dotnet run -c Release --project src/OpenGridiron.Cli -- golden --search empty-choice cover2 fifth-read-completion --max-seeds 2000
dotnet run -c Release --project src/OpenGridiron.Cli -- golden --search singleback-play-action cover3-blitz safety --los-x -45
```

Search scans seeds from 0 through `N-1` in order and returns the first terminating hit for the requested outcome. Timeouts are skipped and counted. `--max-seeds` accepts 1 through 2,000 and defaults to 2,000. `--los-x` and `--attack-sign` default to 0 m and +1. Output includes the inspected count, timeouts, the selected case JSON for the corpus, and its outcome evidence. A miss exits with verification failure. `targetOutcome` uses enum names in corpus JSON and kebab-case names on the command line.

Outcome labels need evidence in the trace (D-059):

- A scramble run needs a pass play whose QB holds the ball under `DecisionTrace.Scramble` and then crosses the line of scrimmage still holding it, with no throw, handoff or sack.
- A play-action completion needs an offensive catch on a `PlayAction` or `Bootleg` pass, after an observed QB fake (`PlayActionFake` or `BootlegFake` within the sell ticks) and an observed fake-back mesh approach, both before pass preparation.
- A fifth-read result needs a fifth primary read selected on the committed pass-preparation tick and a completion to that receiver.
- A defensive breakup needs a pass-defense event followed by an incomplete ruling.
- A recovered forced fumble needs a recovery event after the forced fumble.

| Search outcome | Targeted fixture | Seed | Seeds inspected in v3 | V4 cases |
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

V3 searched beyond the default 2,000-seed window to find its scramble run and fifth-read completion. V4 retained all 15 targeted outcomes and every case's outcome labels at the published seeds.

## Trace v5

Each case file contains one compact JSON object with `format: "opengridiron.golden"` and `schemaVersion: 5`. V4 added the pre-contact player poses and the ordered math tape per tick (D-069, D-072). V5 adds the post-`Step` ball and the release's tape span (D-075a). Both are diagnostic captures through a thread-static observer that is null outside `AdvanceDiagnosticTick`, so state hashes are unchanged. The trace starts from the captured tick-zero state. The tape covers tick execution through the terminal tick.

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
| `proposedPlayers[]` | The same fields, bit encoding and player order as `state.players[]`, captured immediately after locomotion and before contact can change the poses. |
| `steppedBall` | The free ball exactly as `FootballPhysics.Step` returned it in `ContactRuntime.AdvanceFlight` or `AdvanceLoose`, in the `state.ball` projection, before catch, deflection, recovery or dead-ball rules replace it. Null on ticks without that step. |
| `releaseMath` | Half-open `{start, end}` indices into this tick's `math[]` covering the throw path of `ContactRuntime.Release`: from the hand origin through `Quarterback.Plan`, after any throw-hit strip check. All rows in the span are stage 2. Null when no pass launched this tick. |
| `plannedBallAction` | Effective ball intent after arbitration between the submitted and policy actions. |
| `progressionRead` | Selected primary read on this tick, or null. Includes tick, target ID and one-based read number. |
| `appliedCommands[]` | Admitted, normalized external commands in player order. The scripted corpus submits none. |
| `events[]` | Committed events in ordinal order, with event kind, tick and player ID. |
| `draws[]` | Ordered raw RNG draws for the tick. Each entry has `site`, `actor`, `value`, `file` and `line`. The semantic site is an enum name and actor is the player ID, or ?1 for a draw without one. The path and line are secondary C# diagnostics. The u64 `value` is the generator output before conversion by `NextUnitInterval`. |
| `math[]` | Ordered transcendental calls made during the tick. Each entry identifies its stage, function, width, argument bits and result bits. |

Coordinates follow ADR-019. The engine rotates play-frame offsets into world space for the pinned attack sign. Each floating field is a shortest round-trip JSON number followed by its raw IEEE-754 bits in a sibling with suffix `b`, for example `"x":1.25,"xb":"3fa00000"`. A scalar float array uses rows with `value` and `valueb`. Hex is lowercase, eight digits for f32 and sixteen for f64. Nonfinite Tier-1 edges are JSON strings (`"NaN"`, `"Infinity"`, `"-Infinity"`) with actual bits alongside. Parse u64 values as integers with full range, especially in JavaScript tooling.

### Math tape

Each `math` element is the fixed array `[stage, fn, width, arg0Bits, arg1Bits, resultBits]`. The first three fields are u8 numbers. Arguments and results are lowercase IEEE-754 hex strings of eight digits for f32 and sixteen for f64. Unary calls use JSON `null` for `arg1Bits`, which the Rust loader maps to zero. `Atan2` records `y` then `x`. `Pow` records the base then the exponent.

| Field | IDs |
| --- | --- |
| `stage` | Plan = 0, Locomotion = 1, Contact = 2, Ball = 3, Other = 4 |
| `fn` | Sin = 0, Cos = 1, Tan = 2, Atan2 = 3, Acos = 4, Asin = 5, Exp = 6, Pow = 7, Log = 8 |
| `width` | f32 = 0, f64 = 1 |

Locomotion covers the proposed movement updates. Contact includes tackle and catch arbitration, throw release and possession. Ball isolates the free-ball `FootballPhysics.Step` within contact and includes the orientation update. Stage filtering preserves the relative order of the retained entries. The axis-angle quaternion emits Sin then Cos, both f32 with the half-angle as the argument. The captured results come from the paired `MathF.SinCos` used by the [.NET quaternion implementation](https://github.com/dotnet/runtime/blob/v10.0.3/src/libraries/System.Private.CoreLib/src/System/Numerics/Quaternion.cs#L188-L195).

Tape size counts the uncompressed JSON `math` array values, including brackets and commas. The 148 plays contain 2,368,452 calls and 122,898,936 tape bytes.

| Per play | Minimum | Median | Mean | Maximum |
| --- | ---: | ---: | ---: | ---: |
| Entries | 6,254 | 15,848 | 16,003 | 37,727 |
| JSON bytes | 322,586 | 824,658 | 830,398 | 2,001,916 |

### Semantic draw sites

| Sites | Actor |
| --- | --- |
| `QbDispersionYaw`, `QbDispersionPitch`, `QbDispersionSpeed` | Passing QB. Each site consumes three uniforms in their existing order. |
| `CatchExecution`, `ContestedCatchExecution` | Catch candidate, or the first candidate in arbitration order for a mixed simultaneous group. |
| `TackleAttempt`, `SustainWrap` | Tackler. |
| `CarrierMoveCounter`, `ContactStrip`, `ThrowHitStrip` | Ball carrier or throwing QB. |
| `FumbleRecovery` | Player attempting recovery. |
| `WorldGenerationX`, `WorldGenerationY` | Player whose initial pose is being generated by the generic kernel fixture. |

The play's route and progression variation reads fixed seed bits directly. Blocking's shed comparison is deterministic and defense's rush-technique selection uses a stateless seed hash. Neither advances a SplitMix64 stream. Exhibition, kicking, strategy and roster generation use generic per-file sites outside the full-field play trace.

### Predicate margins

The collector receives `(tick, site, actor, value, threshold, scale)` for an evaluated predicate and computes `abs(value - threshold) / scale`. The scale is the site's explicit physical scale when it supplies one, otherwise `abs(threshold)`. A zero scale is an error: under D-056 a zero-valued threshold uses the physical scale of its operands, never an epsilon floor. Roll sites (a uniform draw against a chance) and tick fractions use 1. Sweep sites use the products of their operand lengths. `outcome.marginsBySite` retains the first minimum observation per site, including exempt sites. `outcome.minimumMargin` is the first minimum across the same site set used by v3. D-069 removes margin-based rejection. Near-threshold records remain diagnostic evidence for Tier 3.

A site is observed only where its comparison can change the result. For example, the alignment check runs only when reach and height already pass, the overlap check only for pairs that are not closing, and the discriminant check only when the closest approach falls inside the tick.

| Family | Sites and comparisons |
| --- | --- |
| Locomotion | `InputSpeedEpsilon` and `VelocitySpeedEpsilon` compare input magnitude and speed to 1e-5. `PlantPivotSpeed` and `ReversePivotSpeed` compare speed to 0.75 m/s. `ReverseAlignment` compares the target velocity's component along travel to −0.05 × target speed, skipped when the target is exactly zero. `ReversalToRestSpeed` compares speed to the planted speed on a reversal. `SprintAlignment` compares the facing alignment to 0.8 when sprint is requested. `TurnLimit` compares the absolute heading offset to the tick's turn allowance. |
| Catch | `CatchReach`, `CatchLowestHeight`, `CatchHighestHeight`, `CatchAlignment` and `CatchRelativeSpeed` cover the catch envelope. `CatchExecutionRoll` compares the draw to the catch chance. `CatchDeferFraction`, `CatchDeferDistance` and `CatchDeferClosing` cover the lone-receiver defer gates. `CatchCandidateFraction` and `CatchCandidateDistance` cover contested candidate ordering. `SimultaneousCatchWindow` compares candidate fraction gaps to the 1e-4 simultaneous window. `ContestedCatchRoll` compares each contested draw to its partition cutoff. |
| Tackle and fumble | `TackleReach` compares separation to arm reach at the live full-field reach-tackle gate (the `Tackling.Evaluate` site stays unreached because every manifold path passes `manifoldThisTick: true`). `TackleApproachAngle`, `TackleFacingCosine`, `TackleAttemptRoll` and `TackleBreakRoll` cover the tackle gates. `WrapReach` compares separation to wrap retention. `FumbleContactIntensity` and `FumbleThrowHitIntensity` compare intensity to the evaluation thresholds. `FumbleStripRoll`, `FumbleRecoveryReach` and `FumbleRecoveryRoll` cover the strip and recovery gates. |
| Blocking | `BlockEngagementReach` (engage and expiry), `BlockEngageLeverage`, `BlockTransitionLeverage`, `ShedRushMargin` (0.06), `BlockRushBalance` (sign, scale 1), `BlockRushPressure` (0.025) and `BlockRushPushback` (−shed threshold). |
| Contact geometry | `ContactStartsOverlapping` compares the start distance to radius sum − slop in metres (D-056, D-064), for pairs that are not closing. `ContactSweepApproaching` compares the approach dot product to zero, scaled by start length × travel length. `ContactSweepDiscriminant` compares the slop-depth discriminant to zero, scaled by 4 × travel² × (radius sum − slop)². `ContactSweepHitBound` compares the slop-depth reach fraction to 1. `ContactManifoldFraction` compares fractions during canonical ordering, and equal positive fractions report a zero margin. |
| Offense | `OffenseWindowRouteRelease`, `OffenseWindowSeparation`, `OffenseWindowPassRange` (22 m and 30 m), `OffenseWindowBulletSeparation`, `OffenseWindowAnticipationGap`, `OffenseWindowAnticipationSpeed`, `OffenseWindowScore`, `OffenseWindowRank`, `OffenseScrambleThrowSeparation`, `OffenseRpoRunScore` and `OffenseCheckdownSeparation` cover the throwing-window gates. |

| Sites omitted from the global minimum | Reason |
| --- | --- |
| `ContactFractionTieOverlap` | Both fractions are clamped to zero and slot order breaks the tie exactly (D-054). The preceding overlap test contributes to the global minimum. |
| `CatchCandidateFractionTieClamped` | Both catch fractions are clamped to exactly 0 or exactly 1. The tie falls through to `CatchCandidateDistance` and then to the player-ID order (D-054 applied to catch candidates). |
| `PlantStartCosine` (0.995), `PlantFullCosine` (0.87) | These clamp `t` for the C1-continuous smoothstep `t*t*(3-2*t)`, with zero derivative at both ends (D-055). Searching all uses of `plant` in `src/OpenGridiron.Simulation` found only heading steer, braking/planting and grip as gameplay consumers, all continuous at these endpoints. The `plant == 0` and `plant == 1` checks label the test-only locomotion observer, and no gameplay code branches on the plant value or clamped argument. |

### Historical overlap investigation and contact slop (D-064)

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

With the adopted rule, the resting mode sits 2–3 mm, at least 23× the band, inside the threshold. Near the threshold the density is flat, about 310–340 samples per 0.25 mm bin with no spike. These remaining samples were pairs in transit and v3 handled them by re-seeding (D-064(3)). The discriminant site dropped from 60/60 to 0/60. `OverlapPredicateIsNotEvaluatedAtTheSolversRestingSeparation` fails on the parent commit with relative margin 8.5e-8.

The physical effect is bounded by 3 mm. A resting or separating touch inside the slop is not position-corrected. A graze that ends less than 3 mm deep registers on the next tick if the pair is still closing. Over 1,000 seeds per matchup, outcome rates before and after the slop were close. Empty Choice vs. Cover 2 had 32 and 32 sacks and 59 and 58 interceptions. Inside Zone vs. Cover 3 had 84 and 78 broken tackles. Verticals vs. Cover 3 moved more: sacks went from 106 to 84, interceptions from 53 to 36 and broken tackles from 44 to 24. The seed-pinned scenario tests were re-pinned in `0aec9e7` with their assertions unchanged.

### Defense-policy parity exemptions

| Field | Exemption |
| --- | --- |
| `state.latent.play.diagnostics[*]` for player IDs 12?22, including the initial projection | Defender `reason` (including rush-move labels), `targetPlayer`, `aimPointMeters`, `score`, `pressureMeters` and `separationMeters`, plus their float bit siblings, describe the reference defense AI. D-011 and D-041 replay the defender's planned intents into Rust. V1 also duplicated these rows under `latent.play.committedSnapshot.intelligence.diagnostics[*]`. V2 emits the kept rows once. |

Phase 2 maps the remaining latent fields module by module and names any further exemptions with their reasons. Gameplay state, events, decisions, applied commands, RNG state, and ordered draw `site`, `actor` and `value` are parity inputs. Draw `file` and `line` identify the C# source location for diagnosis.

## Three-tier comparison

The rules below apply the [port plan](port-plan.md). For finite scalar values, compare with `abs(actual - expected) <= absolute + relative * abs(expected)`. For heading, use the magnitude of the shortest wrapped angular difference with the listed absolute tolerance. Signed-zero bits are recorded for diagnosis. Use the IEEE class for nonfinite edge cases, including the sign of infinity, with exact bits where specifically testing sign or an integer-derived result.

| Field | Tier 1 absolute + relative |
| --- | --- |
| Position, spot or sweep position (m) | 2e-5 + 2e-6 × magnitude |
| Velocity (m/s), angular velocity (rad/s) | 2e-5 + 2e-6 × magnitude |
| Wrapped heading (rad) | 2e-7 absolute |
| Quaternion components | 3e-6 + 2e-6 × magnitude |
| Fraction, intent, rating, other f32 unless specified | 3e-7 + 2e-6 × magnitude |
| Time (seconds) | 3e-7 + 2e-6 × magnitude |
| Other f64 unless specified | 3e-15 + 3e-14 × magnitude |
| Yards from LOS | 2e-5 + 2e-6 × magnitude |

1. **Unit vectors are tight.** Integer, RNG, and branch outputs match exactly. Float outputs use the Tier 1 tolerances. Every table lists the exercised branches. The exporter test verifies the selected branches, including observed locomotion control flow and the ball contact results. Advance each sample independently. Specialize the table for any future modules with distinct scales.
2. **Scenario traces require bit-exact lockstep (D-069).** Feed the recorded defender intents into Rust. `TapeMath` checks the stage's function, width and raw argument bits at each call, then returns the recorded result. Report the tick, stage and tape entry index of the first mismatch, with expected and actual call information. Require complete tape consumption and compare every in-scope state field, event, decision, command, RNG state and ordered draw at each tick, with zero tolerances and zero re-syncs. D-072 permits independent locomotion and ball-flight checks while the remaining modules are ported.
3. **Free-running Rust vs. C# compares outcome distributions for practical equivalence.** Use paired seeds and predeclared TOST margins per outcome metric. Stratify by matchup, actual hash and attack side. Size N from pilot variance, with at least 2,000 pairs for interception and sack metrics. Insufficient precision is inconclusive. Coverage v2 defense uses this tier for C# comparison.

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

### V5 runs

The v5 capture adds a null check per ball step and per release when no observer is installed. Three Release runs on .NET 10.0.3 Windows x64 timed 444 plays each with capture disabled: p50 13.474, 13.319 and 13.307 ms (median 13.319), and p95 54.717, 52.929 and 53.841 ms (median 53.841). The average was 192.22 ticks per play, the same as v4.

### V4 runs

Three Release runs on .NET 10.0.3 Windows x64 warmed the 148 pinned cases, then timed 444 plays each with capture disabled. The average was 192.22 ticks and 6,938,076 allocated bytes per play.

| Metric | Median of runs | Min–max |
| --- | ---: | ---: |
| Wall time p50 (ms/play) | 13.270 | 13.095–13.366 |
| Wall time p95 (ms/play) | 54.242 | 53.841–55.510 |
