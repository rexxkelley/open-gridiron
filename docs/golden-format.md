# PlayLab C# goldens

The exporter drives an AI-controlled, full-field 11v11 `PlayDrill` at 60 Hz. It captures the existing C# behavior from initialization through the first committed `PracticeRepEnded` event. The simulation and its existing replay hashes use the same tick path with or without capture.

## Regenerate v2

Run these PowerShell commands from the repository root with the pinned .NET SDK.

```powershell
dotnet build
dotnet test
./playlab/goldens/generate.ps1
./playlab/goldens/generate.ps1 -Out playlab/goldens/out/reproduction

dotnet run -c Release --project src/OpenGridiron.Cli -- golden --bench --corpus playlab/goldens/corpus.v2.json
```

Commit all changes that feed the exporter before running the script. It resolves HEAD and checks `git status --porcelain -- src content tests 'playlab/goldens/corpus*.json' Directory.Build.props Directory.Packages.props global.json`. An empty result permits it to pass `--tree-clean` and the full source commit to the Release CLI. The scope permits concurrent Rust edits under `playlab/crates` (D-054). The CLI trusts the caller's cleanliness check and performs no Git or shell calls. `--allow-dirty` is available for standalone local exports and records `treeClean: false` when `--tree-clean` is absent. The CLI accepts `--plays-root` for standalone exports, searches, and benchmarks. The script uses the repository's committed playbooks.

Compare the ordered `id`, `seed` and `sha256` fields of both generated manifests on the same environment before archiving one as `playlab/goldens/manifest.v2.json`. Each run creates a unique generation directory alongside its manifest. Locate a trace at `<output>/<generation>/<cases[i].file>`. The archived manifest retains the generation name from the producing run. The gzip files are generated artifacts under ignored `out/`. The CLI publishes the manifest by atomic replacement after installing all of the generation's files. Readers can finish reading a previous generation while a new run publishes. Interrupted runs can leave an unreferenced directory. A selected play that reaches 900 ticks without a terminal event aborts export before publication.

Keep `corpus.v1.json`, `manifest.v1.json` and the Tier 1 vectors for history. The v1 manifest records a source commit that predates the exporter because it was made with the original uncommitted exporter patch. Its hashes are hashes of v1 trace JSON. The state-hash fixture `p1-c-state-hashes.txt` was captured at `70d3ad2` on Windows x64 with .NET 10.0.3 and FMA. It hashes the ordered binary sequence of existing `ComputeStateHash()` digests from tick zero through the terminal tick for the first five v1 cases. The regression test checks state hashes tick by tick with diagnostic capture on and off on every environment, and additionally checks the pre-instrumentation digest on the recorded environment.

To regenerate the Tier 1 vector files:

```powershell
$env:OPENGRIDIRON_EXPORT_GOLDEN_VECTORS = '1'
dotnet test -c Release --filter FullyQualifiedName~TierOneVectorsCoverDeclaredBranches
Remove-Item Env:OPENGRIDIRON_EXPORT_GOLDEN_VECTORS
```

## Corpus and manifest

`corpus.v2.json` has `schemaVersion: 2` and a `cases` array. Each case has a unique lowercase slug `id`, `offense` and `defense` playbook IDs, a u64 starting `seed`, `losXMeters`, `attackSign` (+1 or ?1), and `notes`. `strengthCall` accepts `Auto` or `Flip` and defaults to `Auto`. Coordinates are read as f64 and the LOS is narrowed to the engine's f32 after validation. The CLI uses `FullField` and resolves roster profiles and strength from the play call. `ballSpotYMeters` is optional requested lateral metadata. The simulation anchors plays at center, recorded as `resolved.ballSpotYMeters: 0`.

The matrix crosses 8 concepts with 8 coverages at two seeds per cell. The positive attack starts at midfield, or at the opponent's 35-yard line for four Two-man matchups whose midfield geometry began with bodies exactly touching. The negative attack starts at the opponent's 10-yard line. Outcome-targeted rows name a verified outcome in `notes` and pin it with `targetOutcome`.

The selector examines consecutive seeds from the requested seed, advancing the seed for any sub-threshold case while keeping the play call and geometry. It preserves distinct matrix seeds within each matchup and requires a targeted row's outcome to occur. The manifest records each row's `requestedSeed` and selected `seed`, the source commit, SHA-256 of the corpus file bytes, build and environment identities, rejection counts, and SHA-256 of each **uncompressed** UTF-8 trace. Rejection counts by site count each rejected seed once per failing site, so they may overlap. Compare the manifest's OS, architecture, runtime and hardware indicators before comparing trace hashes. The committed corpus publishes 141 cases from 128 matrix rows and 13 targeted rows. On the recorded environment, 21 matrix rows changed seed through 26 rejected candidates. Their failing sites were `PlantPivotSpeed` and `ReversePivotSpeed` (15 each), `SprintAlignment` and `TurnLimit` (5 each), `CatchReach` (2), and `ContactStartsOverlapping` (1). Both generation runs reproduced all 141 trace hashes and totaled 739,746,512 uncompressed bytes and 80,694,623 gzip bytes each.

## Outcome coverage and seed search

```powershell
dotnet run -c Release --project src/OpenGridiron.Cli -- golden --search empty-choice cover2 fifth-read-completion --max-seeds 2000
dotnet run -c Release --project src/OpenGridiron.Cli -- golden --search singleback-play-action cover3-blitz safety --los-x -45
```

Search scans seeds from 0 through `N-1` in order and returns the first terminating hit that passes the margin rule. `--max-seeds` accepts 1 through 2,000 and defaults to 2,000. `--los-x` and `--attack-sign` default to 0 m and +1. Output includes the inspected count, timeouts, rejection counts by site, the selected case JSON for the corpus, and its outcome evidence. The 13 successful targeted searches rejected 232 candidates on margins. A miss exits with verification failure. `targetOutcome` uses enum names in corpus JSON and kebab-case names on the command line.

| Search outcome | Targeted fixture | Seed | Cases |
| --- | --- | ---: | ---: |
| `interception` | Shotgun Slants vs. Cover 2 | 15 | 4 |
| `pass-breakup` | Empty Choice vs. Cover 1 | 52 | 1 |
| `incompletion` | Empty Choice vs. Cover 1 | 0 | 32 |
| `forced-fumble-recovery` | Shotgun Outside Zone vs. Cover 1 | 185 | 1 |
| `sack` | Shotgun Verticals vs. Cover 3 Blitz | 0 | 30 |
| `quarterback-scramble-run` | No qualifying run in the bounded searches | | 0 |
| `carrier-out-of-bounds` | Two-Minute Out vs. Cover 3 | 182 | 1 |
| `broken-tackle` | Shotgun Inside Zone vs. Cover 3 | 23 | 6 |
| `touchdown` | Shotgun Inside Zone vs. Dime Quarters, LOS 44.8 m | 0 | 16 |
| `fifth-read-completion` | Empty Choice vs. Cover 2 | 170 | 1 |
| `screen-running-back-completion` | Shotgun RB Screen vs. Cover 1 Blitz | 1 | 13 |
| `play-action-completion` | Singleback Play Action vs. Cover 3 | 5 | 2 |
| `safety` | Singleback Play Action vs. Cover 3 Blitz, LOS ?45 m | 0 | 1 |
| `touchback` | Shotgun Verticals vs. Dime Two-Man, LOS 40 m | 45 | 1 |

The fifth-read result requires a fifth primary read selected on the committed pass-preparation tick and a completion to that receiver. A defensive breakup requires a pass-defense event followed by an incomplete ruling. A recovered forced fumble requires a recovery event after the forced fumble. A scramble run requires a committed scramble with QB possession and no subsequent throw, handoff or sack. Searches of seeds 0?1999 found no such run for Empty Choice against Cover 1 and Dime Two-Man, Shotgun Dagger against Nickel Split-Field, and Shotgun Verticals against Dime Quarters and Cover 4 Prevent. The Cover 4 Prevent search had one 900-tick timeout. Thirteen additional short searches varied concepts, coverages, field position and attack sign. Across all 15,200 scramble candidates, 3,277 had an ineligible margin and three timed out.

## Trace v2

Each case file contains one compact JSON object with `format: "opengridiron.golden"` and `schemaVersion: 2`.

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

The collector receives `(tick, site, actor, value, threshold)` for an evaluated predicate and computes `abs(value - threshold) / max(abs(threshold), 1e-6)`. `outcome.marginsBySite` retains the first minimum observation per site, including exempt sites. `outcome.minimumMargin` is the first minimum across eligible observations. A case is rejected when this relative margin is strictly below `1e-4`.

| Family | Sites and comparisons |
| --- | --- |
| Locomotion | `InputSpeedEpsilon`, `VelocitySpeedEpsilon` compare input magnitude and speed to 1e-5. `PlantPivotSpeed` and `ReversePivotSpeed` compare speed to 0.75 m/s. `ReverseAlignment` compares the component of target velocity along travel to ?0.05 ? target speed. `SprintAlignment` compares the facing alignment to 0.8 when sprint is requested. `TurnLimit` compares the absolute heading offset to the tick's turn allowance. |
| Catch eligibility | `CatchReach`, `CatchAlignment`, `CatchRelativeSpeed` compare geometry against the catch envelope. Alignment and speed are observed when the earlier eligibility checks allow them to decide the result. |
| Contact | `TackleReach` compares separation to reach plus closure when a manifold hasn't already established contact. `WrapReach` compares separation to the wrap retention range. `ShedRushMargin` compares rush margin to 0.06. `ContactStartsOverlapping` compares the original squared-distance-minus-squared-radius expression to zero. `ContactManifoldFraction` compares fractions during canonical ordering. Equal positive fractions report a zero margin and are rejected. |

| Exempt margin sites | Reason |
| --- | --- |
| `ContactFractionTieOverlap` | Both fractions are clamped to zero and slot order breaks the tie exactly (D-054). The preceding overlap test is eligible for rejection. |
| `PlantStartCosine` (0.995), `PlantFullCosine` (0.87) | These clamp `t` for the C1-continuous smoothstep `t*t*(3-2*t)`, with zero derivative at both ends (D-055). Searching all uses of `plant` in `src/OpenGridiron.Simulation` found only heading steer, braking/planting and grip as gameplay consumers, all continuous at these endpoints. The `plant == 0` and `plant == 1` checks label the test-only locomotion observer, and no gameplay code branches on the plant value or clamped argument. |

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
