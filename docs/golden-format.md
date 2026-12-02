# PlayLab C# goldens

The v1 exporter drives an AI-controlled, full-field 11v11 `PlayDrill` at 60 Hz. It captures the existing C# behavior from initialization through the first committed `PracticeRepEnded` event. The simulation and its existing replay hashes use the same tick path with or without capture.

## Regenerate

Run these PowerShell commands from the repository root with the pinned .NET SDK.

```powershell
dotnet build
dotnet test
dotnet run -c Release --project src/OpenGridiron.Cli -- golden --corpus playlab/goldens/corpus.v1.json --out playlab/goldens/out --source-commit (git rev-parse HEAD)
Copy-Item playlab/goldens/out/manifest.json playlab/goldens/manifest.v1.json

$env:OPENGRIDIRON_EXPORT_GOLDEN_VECTORS = '1'
dotnet test -c Release --filter FullyQualifiedName~TierOneVectorsCoverDeclaredBranches
Remove-Item Env:OPENGRIDIRON_EXPORT_GOLDEN_VECTORS

dotnet test --filter FullyQualifiedName~FiveCorpusCasesProduceIdenticalGoldenBytes
dotnet run -c Release --project src/OpenGridiron.Cli -- golden --bench --corpus playlab/goldens/corpus.v1.json
```

The CLI accepts `--plays-root` to locate the same content from a different working directory. Use a known source checkout or preserve its local patch together with the build identity. The regeneration command invokes Git and passes the object ID to the CLI. The initial v1 manifest was generated in the P1-A worktree with the exporter patch applied to the stated source commit.

## Corpus and manifest

`corpus.v1.json` has `schemaVersion: 1` and a `cases` array. Each case has a unique lowercase slug `id`, `offense` and `defense` playbook IDs, a u64 `seed`, `losXMeters`, `attackSign` (+1 or −1), and `notes`. `strengthCall` accepts `Auto` or `Flip` and defaults to `Auto`. Coordinates are read as f64 and the LOS is narrowed to the engine's f32 after validation. The exporter always sets `FullField`, including at midfield. It uses the roster profiles resolved from the called plays and their strength alignment.

`ballSpotYMeters` is optional metadata for the intended lateral hash/ball spot. The corpus pins the center and both pro hashes (±2.8194 m) as requests. `PlayOptions` and `ScrimmageFrame` have no lateral spot input. The engine anchors every case at the center, which the trace records as `resolved.ballSpotYMeters: 0`. The actual held ball can sit off that anchor at its hand socket. Treat these cases as center-spot runs when grouping outcomes. Empty Choice exercises a five-receiver authored concept with the existing four-read policy cap.

The exporter writes one gzip file per case. `manifest.json` lists the format version, source commit, build ID and configuration, environment ID, OS, architecture, runtime and hardware feature indicators. It records the SHA-256 of the input corpus bytes and the SHA-256 of each **uncompressed** UTF-8 trace. Compare environment metadata before comparing manifest hashes. The gzip files are generated artifacts under ignored `out/`. Keep the corpus, `manifest.v1.json` and the vector files in Git.

A play that reaches 900 ticks without a terminal event causes a nonzero exit and appears by case ID on stderr. The exporter stages files before publication and issues a new manifest only after all cases pass. The 51 v1 cases ended in 83–325 ticks.

## Trace v1

Each case file contains one compact JSON object with `format: "opengridiron.golden"` and `schemaVersion: 1`.

| Field | Meaning |
| --- | --- |
| `case` | Original corpus fields, including the requested lateral ball spot. |
| `metadata` | Existing runner replay metadata, including content digest, backend, tick configuration and seeds. The manifest identifies the actual exporter build and environment. |
| `resolved` | Full-field flag, effective LOS, attack sign, lateral anchor, strength selection, frozen play definitions, resolved player slots, assignments and physical, contact, catch, QB and intelligence ratings. Also includes football and practice-bound parameters. |
| `initial` | Detached state at tick zero. |
| `ticks[]` | Every committed tick, in ascending order, including the terminal tick. |
| `outcome` | Last recognized dead-ball-related event kind on the terminal tick, or `PracticeRepEnded` when no specific event appears. `yardsFromLos` and `nextPossessionTeam` come from the existing pro scrimmage officiator using first-and-ten or goal-to-go and a neutral clock. `ballPossessor` is the committed player's ID or null. `deadBallReason` and `tickCount` are also included. Home and Away map to the original offense and defense respectively. |

Each tick holds the following fields.

| Field | Meaning |
| --- | --- |
| `state.tick` | End-of-step tick number. |
| `state.players[]` | In player-ID order. Player and entity IDs are positive. Team 1 is offense and team 2 defense. Position and velocity components are f32 in m and m/s. Heading is an f64 in radians in [−π, π). |
| `state.ball` | Ball ID, phase, nullable owner, f32 world position, velocity, local-to-world quaternion and angular velocity. The quaternion maps the long axis from local +X. |
| `state.rng` | Committed u64 states of the outcomes, intelligence and world-generation streams. The latter two stay at their play initialization values. |
| `state.latent` | Internal committed `passing`, `contact` and `play` substates, with null for inactive backends. Full-field plays use the contact runtime for the ball. Nested `PlayState.Contact` appears once at `latent.contact`. This is a diagnostic projection. Treat the contents as versioned with the exporter. |
| `plannedIntents[]` | A row for each slot immediately after Plan and before the carrier stamina sprint gate and locomotion. Slot is zero-based and `playerId.value` is the corresponding player ID. `move` uses world-relative axes, sprint and optional `keepFacing` (default false). `contact` carries action kind, target and aggressiveness. `commanded` and `catch` are the manual override and catch flags. Script defender rows (slots 11–21) into the Rust port. |
| `plannedBallAction` | Effective ball intent after arbitration between the submitted and policy actions. |
| `appliedCommands[]` | Admitted, normalized external commands in player order. The v1 scripted corpus submits none. |
| `events[]` | Committed events in ordinal order, with event kind, tick and player ID. |
| `draws[]` | Ordered RNG calls on the committed tick. `site` is a repo-relative C# path and source line at the producing revision, using forward slashes. `value` is the raw u64 draw, including for `NextUnitInterval`. Three draws on one line produce three entries. D-030's v1 hook exposes site and value. D-008 actor attribution requires actor context from the callers and is currently unavailable. |

Coordinates follow ADR-019. The engine rotates play-frame offsets into world space for the pinned attack sign. Each floating field is a shortest round-trip JSON number followed by its raw IEEE-754 bits in a sibling with suffix `b`, for example `"x":1.25,"xb":"3fa00000"`. A scalar float array uses rows with `value` and `valueb`. Hex is lowercase, eight digits for f32 and sixteen for f64. Nonfinite Tier-1 edges are JSON strings (`"NaN"`, `"Infinity"`, `"-Infinity"`) with actual bits alongside. Parse u64 values as integers with full range, especially in JavaScript tooling.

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
2. **Scenario traces require lockstep through the terminal tick.** Apply the Tier 2 tolerances to continuous state. Events, decisions, possession, commands, RNG states, and ordered draw sites and values match exactly. Compare each committed tick with zero re-syncs. A re-sync is for diagnosing a later divergence. Replay the captured C# defender intents as inputs. A predicate within 1e-4 of its threshold is a reason to flag and replace the case under D-004. Near-boundary qualification still requires predicate-margin instrumentation or review.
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

## Release benchmark

Measured on an AMD Ryzen 7 5800H with Radeon Graphics, 8 cores and 16 logical processors, with the .NET 10.0.103 SDK and .NET 10.0.3 Windows x64 runtime. One corpus pass warmed 51 cases. Three subsequent passes yielded 153 samples. Timing includes runner creation and each committed tick through the whistle. Playbook loading, decision diagnostics, draw logging, trace serialization, match administration and post-play officiating are outside the sample. Wall time uses `Stopwatch` and allocation uses `GC.GetAllocatedBytesForCurrentThread`. Percentiles use nearest rank.

| Metric per play | Mean | p50 | p95 |
| --- | ---: | ---: | ---: |
| Wall time (ms) | | 20.372 | 67.139 |
| Committed ticks | 210.25 | 209 | 306 |
| Allocated bytes | 7,593,586 | 7,523,944 | 11,014,720 |
