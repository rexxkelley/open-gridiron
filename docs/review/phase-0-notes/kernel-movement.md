# Phase 0 audit: kernel, movement, ball flight, determinism (read-only, for Rust/wasm port)

Scope: `Sim/Kernel/*`, `Sim/Passing/{FootballPhysics,PassingRuntime,Possession}.cs` (+ `Quarterback.cs`/`Catching.cs` where they decide arrival/catch), `Sim/Kicking/KickingPhysics.cs`, `Contracts` coordinate/unit types, `Cli`, and how `ExhibitionMatch` drives the tick.
Paths: `Sim` = `src/OpenGridiron.Simulation`, `Contracts` = `src/OpenGridiron.Contracts`, `Cli` = `src/OpenGridiron.Cli`.
Method: source read plus grep. **Nothing was built or run**; no measured numbers below are mine, they are quoted from `docs/milestones/*-measurements.md` and marked as such. Items I could not verify are tagged **UNVERIFIED**.

---

## 1. Architecture map of the tick

### Two nested loops
1. **Game tick**: `ExhibitionMatch.AdvanceOneTick` (`Sim/Exhibition/ExhibitionMatch.cs:557-621`), fixed 60 Hz (`const TickRateHz = 60`, `:20`). Wrapped in `lock (_gate)` (`:559`) with a re-entry flag `_advancing` (`:562-567`).
   Order: `before = Snapshot` -> clear `_tickEvents` -> `_tick++` (`:577`) -> if a queued game command exists `Apply(command)` then `TickClocks()` (`:580-587`), else `TickClocks()` and, if the phase did not change, `AdvancePhase()` (`:590-593`) -> `Publish()` (`:597`) -> append events and `Volatile.Write(_snapshot)` (`:604-606`) -> stats/coach observe (`:607-611`).
   `AdvancePhase` -> `AdvancePlay()` (`:935`) only while `ExhibitionPhase.LivePlay`.
2. **Play tick**: `MatchRunner.AdvanceOneTick` (`Sim/Kernel/MatchRunner.cs:245-257`). A **new `MatchRunner` is built per snap**: `PlayDrill.Create(options, new MatchId(++_playIdentity))` (`ExhibitionMatch.cs:1249`). `AdvancePlay` (`:1402-1427`) calls `_runner.AdvanceOneTick()`, then `_runner.ComputeStateHash()` every live tick (`:1409`), then chains `_historyHash = SHA256(_historyHash + _playHash)` (`:1410`).
   Kicking (kickoff/punt/FG) is a separate path: aggregate resolver `KickingPhysics.Resolve` (whole flight in one call) or `LiveKickPlay` (ADR-022, per-tick, 22 actors).

### Phase order inside one `MatchRunner` tick (`AdvanceLiveTick` `:431-469` -> `BuildStep` `:471-604` -> `Publish` `:606-620`)
| # | Phase | Where |
|---|---|---|
| 1 | Collect: bucket `scheduled[tick % 8]`, iterate slots ascending (= ascending PlayerId, roster sorted `:108`); re-validate each command vs tick/control/phase (`ValidateExecution`); invalid ones are dropped and counted | `MatchRunner.cs:433-458, 635` |
| 2 | Clear scratch (`_intents`, `_contactIntents`, `_commanded`, `_catchIntents`), map winners to per-slot intents; ball action = last winner with a ball action | `:473-496` |
| 3 | **Plan** (AI/route/scripted intents written into the same arrays): `PassingRuntime.PlanMovement` / `ContactRuntime.PlanMovement` / `PlayRuntime.Plan` | `:500-511`; `PassingRuntime.cs:72-99` |
| 4 | Carrier stamina gate: an exhausted carrier loses sprint (`HasBurst`) | `:515-523` |
| 5 | **Locomotion** per slot, ascending **EntityId** (`_entityOrder`, `:140`) -> proposed poses in `_nextPlayers` | `:525-532`; `PlayerLocomotion.Advance` |
| 6 | **Ball/contact advance** (reads previous snapshot + proposed poses): play: `PlayRuntime.Advance` (`:546`) -> `ContactRuntime.Advance` (`ContactRuntime.cs:451`: stamina/carrier move -> `BuildBodies` -> `ContactGeometry.Detect` swept manifolds -> per-manifold engagement / new engagement / wrap-or-tackle / passive list -> passive solver -> ball: snap, hold, release, `FootballPhysics.Step`, catch/contest, fumble, loose recovery -> clamp/balance). **Poses in `_nextPlayers` are mutated in place by contact**, so locomotion output is not final | `:534-587`; `ContactRuntime.cs:448-562` |
| 7 | Build events (`SimulationEvent(tick, ordinal = list index at add, kind, player)`); `MovementIntentApplied` first per applied command, then system events | `:536-545, 562, 580` |
| 8 | Build `MatchSnapshot` (validates, copies players to `ImmutableList`) and `StepResult(snapshot, events, appliedCommands)` | `:548-551`; `Contracts/MatchSnapshot.cs:16-41` |
| 9 | Publish: counters; swap `_passingState/_contactState/_playState = _next*`; `Volatile.Write(ref _snapshot)` | `:606-620` |

Any `ArgumentException` while staging -> `_faulted = true`, runner is dead (`:598-603`). Staged `_next*` fields are committed only in `Publish`; the old state stays visible on failure.

### State ownership
- Single writer: `MatchRunner` private fields. Guard: `Interlocked.CompareExchange` on `_activeOperation` (`:639-645`); a concurrent/re-entrant call throws. Reads of `Snapshot` are lock-free via `Volatile.Read` (`:162`).
- Sub-runtimes (`PassingRuntime`, `ContactRuntime`, `PlayRuntime`) are stateless wrappers; their state is an immutable record replaced each tick (`PassingState` `PassingRuntime.cs:11-13`, `ContactState`, `PlayState`). `SplitMix64` state is carried in those records (`OutcomeRandomState`).
- `ExhibitionMatch` owns game admin state (clock, score, down, phase, 4 RNG streams) behind `_gate`; it holds the per-play runner.
- Commands: admission ring of 8 buckets, `LeadTicks = MaximumInputLeadTicks` (`:21, 26`); per-controller monotonic sequence (`:206-228`). Replay bypasses admission (`AdvanceReplayTick` `:284-331`).

### Publication
- Snapshot/event: immutable `StepResult` returned to the driver; `ExhibitionCommit(before, after, events, playCommit)` (`ExhibitionMatch.cs:597`). No history kept in the runner; `ExhibitionMatch` keeps `_history` (`List<MatchSnapshot>`, `:54`) per play for rules.
- Hashes: kernel checkpoint bytes `OGK1/OGK2` (`Kernel/KernelCheckpoint.cs`) then, for practice/play backends, **System.Text.Json of `{options,state}` appended** (`PassingRuntime.cs:360-364`, `ContactRuntime.cs:2763-2767`, `PlayRuntime.cs:703+`), SHA-256 lower hex (`MatchRunner.cs:373`). Exhibition state hash = SHA-256 of System.Text.Json of a big anonymous object (`ExhibitionMatch.cs:1638-1688`).

---

## 2. Movement model

**Backends** (`MatchRunner.cs:15-18, 80`): `m0-04-drill-v1` (fixture: `DrillMovement.Advance`, instant 1 m/s, `Kernel/DrillMovement.cs:11-38`) and `m1-locomotion-v1` (`PlayerLocomotion`). Everything gameplay-relevant (passing/contact/play) runs on M1 locomotion (`_locomotion = BackendId != m0`, `:80`).

**Units/coordinates** (ADR-019, `docs/adr/019-field-coordinates-and-time.md`): SI (m, s, kg, rad). Right-handed, `+X` toward positive goal, `+Y` left of a player facing `+X`, `+Z` up, origin = field center at ground. Heading = right-hand rotation about `+Z` from `+X` toward `+Y`, `[-pi, pi)`; facing = `(cos h, sin h)`. Godot map `(x,y,z) -> (x,z,-y)` (`Contracts/FieldCoordinates.cs:14-18`). Field: goal lines +-45.72 m, end lines +-54.864 m, sidelines +-24.384 m (`FieldDimensions.Reference` `FieldCoordinates.cs:80`). Practice bounds = end line / sideline + runoff (default 5 m, max 20 m) via `PracticeHalfExtents` rounded **inward** to a float (`:204-217`); half extent must be <= 1024 m (`MatchRunner.cs:84`). Yard->m = 0.9144 (`FieldCoordinates.cs:8-12`).

**Tick rate**: default 60 Hz, max 240 (`Contracts/SimulationConfiguration.cs:16-17`). Exhibition hard-codes 60 (`ExhibitionMatch.cs:20`); `PlayDrill.Create` hard-codes 60 and runoff 5 m (`Sim/Intelligence/PlayDrill.cs:47-48`). `dt` passed to locomotion = `(float)Configuration.StepSeconds` = `(float)(1.0/rate)` (`MatchRunner.cs:514`; `SimulationConfiguration.cs:56`). `PassingRuntime` uses `1f / rate` (float division) instead (`PassingRuntime.cs:26`). Tick `n` = end of step n; time = `n/rate` (`SimulationConfiguration.cs:58`).

**Types**: pose = `Vector3` float position/velocity + **`double` heading** (`Contracts/Players.cs:79-116`); capability inputs all `float` (`PlayerPhysicalProperties`, `Players.cs:8-76`).

### Integration (`Kernel/PlayerLocomotion.cs:59-131`) - grounded planar semi-implicit Euler
Per player per tick, in this order:
1. Early out if input ~0 and velocity exactly zero (`:66-69`).
2. `speedFraction = clamp(|v| / maxSprint, 0, 1)`; `steering = 1 - 0.45*speedFraction` (`:71-72`, const `LateralGripAtFullSpeed=0.55`).
3. If input > 1e-5: `desired = input/|input|`; `cosine` between travel and desired (only if speed > 0.75 m/s) -> `plant = smoothstep((0.995 - cos)/(0.995-0.87))` (`:80-82, 194-198`).
4. **Heading** (unless `KeepFacing`): `offset = normalize(atan2(desired) - heading)`; max turn this tick = `turnRate * steer * dt` where `carve = 1 - 0.5*speedFraction`, `steer = max(carve, carve + (0.8 - carve)*plant)`; heading += clamp(offset, -turn, +turn), re-normalized (`:83-90`).
5. **Target velocity**: `facing=(cos h, sin h)` (float cast of double cos/sin, `:92`); `alignment = dot(facing, desired)`; forward cap = run max, or sprint max if `Sprint && alignment >= 0.8` (carrier burst: accel x1.18 when sprinting) (`:93-98`). Directional cap: `alignment>=0`: `cap*(0.63 + 0.37*alignment)`; `alignment<0`: `cap*(0.63 + 0.15*alignment)` (side 63%, reverse 48%) (`:100-103`). `target = desired * cap * min(|input|,1)`.
6. **Velocity change** (`VelocityChange` `:133-187`), budgets `accel*traction*dt` and `brake*traction*dt`:
   - near rest -> clamp-length toward target (`:139-142`);
   - no input -> straight-line brake, `-travel*braking`, snaps to zero if `speed <= braking` (`:146-150`);
   - reversal (`target . travel < -0.05|target|`, speed > 0.75) -> brake at planted grip (`:155-158`);
   - otherwise work in the target-line frame: grip cancels off-line velocity (`grip = braking*(carve + (planting-carve)*plant)`, `planting = 1 + 1.3*agility*plant`, `agility = min(turnRate/7, 1.25)`), drive along line limited by `accel*scale + 0.25*|cancel|` (`:160-174`); if over target speed, friction-ellipse split between slowing and cancelling (`:176-186`).
7. **Speed cap**: `max = min(sprintMax, max(prevSpeed, forwardCap))`; velocity rescaled if above (`:108-114`). Momentum from a previous sprint survives a lowered cap.
8. **Position**: `p += v * dt` (new velocity), `Vector2.Clamp` to `+-halfExtents`; on boundary contact the outward velocity component is zeroed (`:116-127`).
9. Output `PlayerSnapshot(.., position, velocity, heading)`; Z forced 0.

Caps/limits: validation range for capabilities (`:40-46`: run >= 0.1, sprint <= 30 m/s, accel/brake 0.1-40, turn 0.1-30). Reference athletes (m/s, m/s^2, rad/s): WR run 6.8 / sprint 9.5 / accel 6.2 / brake 7.5 / turn 7.2; OL 4.8/6.4/4.0/5.8/4.8 (`Kernel/LocomotionProfiles.cs:10-19`). Documented measured feel: `docs/milestones/M1-movement-contract.md` ("Implemented tuning and numerical limits").

Boundaries: only the practice-rectangle clamp above. Sidelines/end lines/rulings are rules-layer (`ADR-019`). No obstacle collision in locomotion; collisions come from the contact stage (phase 6) which then moves poses.

---

## 3. Ball flight model

**Constants** (`Contracts/PassingContracts.cs:76-79`): mass 0.411 kg, length 0.280, radius 0.086 m, g 9.80665, quadratic drag 0.0075, spiral 49 rad/s, restitution 0.42, ground friction 0.65. Limits: release speed <= 50 m/s, step speed <= 100 (`FootballPhysics.cs:32-41`).

### Integrator (`FootballPhysics.cs:455-477`)
- Canonical substep **1/120 s regardless of tick rate** (`:57`); 60 Hz tick = 2 chunks (`AdvanceFlight` `:407-453`, `MathF.Min(remaining, 1/120)`; `remaining -= substep` in float). `PredictPosition` and `Step` share the same chunk function.
- **Implicit midpoint, 2 fixed-point refinements**: `v_mid = v0 + 0.5h*(g + drag(v_mid))`, `drag(v) = -k|v|v`, `k = QuadraticDrag * (0.411 / mass)`; `x += v_mid*h`; `v += a(v_mid)*h`. No wind, no Magnus, no lift; spin is cosmetic (orientation only).
- Contact: within a chunk, each plane (ground at `z=radius`, 4 practice walls) is solved as a quadratic with the chunk's **constant** acceleration (`TryFindContact` `:479-510`, `PlaneContactSeconds` `:516-582`); first hit truncates the step (`SweepSeconds`), position evaluated with `x + v t + 0.5 a t^2` (`PositionAt` `:590-592`).
- Ground bounce: `v_h` loses `mu*(1+e)*impactSpeed`, `vz = e*impact` (0 if < 0.5 m/s), angular damping, rest snap below 0.2 m/s (`Bounce` `:594-626`). Rolling: constant decel `mu*g`, analytic stop distance/time, boundary clip, stop < 0.05 m/s (`Roll` `:293-405`).
- Orientation: axis-angle quaternion multiply + normalize (`Rotate` `:628-639`); `Align` builds a basis -> `CreateFromRotationMatrix` (`:75-112`). Orientation and angular velocity are in `BallSnapshot` and therefore in the JSON hash.

### Pass: how arrival point is computed
- `PassingRuntime.Release` (`:161-195`): origin = hand + 0.24*height up; target = receiver position + 0.72*height (`:169-170`) or explicit target; for a live receiver, lead = `PredictRouteVelocity` (`:197-210`): horizon = clamp(range / nominalSpeed(style), 0.15, 2), receiver projected via `ReceiverRoutes.Predict`, velocity `Lerp(v, (projected-pos)/horizon, 0.7)`.
- `Quarterback.Plan` (`Passing/Quarterback.cs:78+`): picks flight time then solves launch velocity: `RequiredVelocity` (`:481-539`) starts `v = delta/T + 0.5 g T z`, then up to 9 correction iterations using `FootballPhysics.PredictPosition` (`v += 0.85/T * residual`, stop at 0.005 m). Time search = golden section over [floor, ceiling] (13 iters) + two bisections (`:277-415`), then style time (`StyleFlightSeconds` `:425`). Infeasible -> `BestApproximation` angle search 17 samples x 2 refinements using `PredictLanding` (`:541-595`). Seeded dispersion via `Disperse`/`BoundedNormal` (three `NextUnitInterval` summed, `:603-670`).
- Cost note: one throw plan = dozens of full-flight predictions; it happens once per release tick (spike, not steady state).

### Catch / arrival resolution (`PassingRuntime.AdvanceFree` `:212-291`, `Catching.cs`)
- No precomputed catch point. Each tick the ball sweep `[SweepStart, SweepEnd]` (first separated segment of `Step`) is tested against each eligible receiver slot (2..6): `Catching.Check` computes the closest relative approach fraction `t*` in the receiver's frame (planar closest point, clamped to the reachable height band `[0.18 m, height + 0.85*reach]`), then distance/alignment/relative-speed envelope (`Catching.cs:36-165`). Earliest `Fraction` among eligible wins (`PassingRuntime.cs:241-245`). Contact point = `Lerp(SweepStart, SweepEnd, fraction)` (`:300`).
- Success = seeded roll: exactly one `NextUnitInterval` per eligible attempt (`Catching.cs:171-189`; chance formula uses `MathF.Pow(quality, 0.35)` `:194`). Failure -> loose ball at 0.28x velocity (`PassingRuntime.cs:301-308`). Timeouts: ground/out/10 s -> incomplete (`:254-266`).
- In `m3/m4` play mode contested catches are arbitrated in `Contact/ContestedCatching.cs` (spec `docs/simulation-spec.md:49-` : intersection fraction, catch distance, then player ID). Out of scope here.

### Snap/hold (`Passing/Possession.cs`)
Hand socket = pos + 0.20 fwd + 0.16 right + 0.58*height up using `MathF.Cos/Sin((float)heading)` (`:56-68`). Snap: launch-locked constant velocity `(hand - ball)/duration` (cap 12.5 m/s), single reception test 0.45 m (`:118-188`). Snap ticks `Round(seconds*rate)` away-from-zero (`:111`) but then `PassingRuntime.cs:110` re-rounds `MathF.Round(x*multiplier)` with default **ToEven**.

### Kicks (`Kicking/KickingPhysics.cs`)
- `Resolve` runs the **entire flight in one call** at fixed 1/120 s, max 1440 steps (12 s) (`:14-15, 21-44`), each step = one `FootballPhysics.Step`. Live place kicks use the same `StepBall` inside the 60 Hz tick (`:120`; `LiveKickPlay.PlaceKick.cs:527` -> 2 steps/tick).
- Launch (`:149-190`): speed = clamp((maxSpeed + 0.5*(technique-0.8) + speedError) * power, 0, 50); aim/elevation errors scale with accuracy/consistency; `launchAxis = heading*cos(el) + z*sin(el)`; spin 23-53 rad/s (cosmetic).
- Randomness: `Normal()` = Box-Muller in **double** (`Math.Sqrt(-2*Math.Log(1-u1))*Math.Cos(Tau*u2)`) then `(float)` (`:192-196`). Seed split: `random = SplitMix64(ctx.Seed); launch = SplitMix64(random.Next()); rush = SplitMix64(random.Next()); returnSeed = random.Next()` (`:25-28`).
- Landing/crossing: swept-segment plane crossing with `Vector3.Lerp` (`:91-103`), goalpost via `GoalpostGeometry.EvaluateCrossing`, doink deflection with restitution 0.56 (`:128-139`), block model `Rush.TryBlock` (`:453-489`).

---

## 4. Determinism

### RNG
- `SplitMix64` (`Kernel/SplitMix64.cs:17-38`): `state += 0x9E3779B97F4A7C15; z=state; z=(z^(z>>30))*0xBF58476D1CE4E5B9; z=(z^(z>>27))*0x94D049BB133111EB; return z^(z>>31)`. `NextUnitInterval = (Next()>>11) * 2^-53` (double). `StateAfter(seed,n) = seed + inc*n` (`:23`). Algorithm id `splitmix64-v1` pinned in metadata (`MatchRunner.cs:15, 681-683`).
- Kernel streams: `DeterministicSeeds{Outcomes,Intelligence,WorldGeneration}` (`Contracts/ReplayMetadata.cs:8`). Only WorldGeneration is consumed by the kernel itself (2 draws/player in `CreateDrill`, `MatchRunner.cs:180-195`). `PlayDrill` sets `Outcomes = frozen.Seed`, `Intelligence = seed ^ 0xA8539F`, `WorldGeneration = seed ^ 0x1AEC2B` (`PlayDrill.cs:53`) but the real draws come from `PlayOptions.Seed`-initialised states inside sub-runtimes.
- Pattern used everywhere: rebuild `new SplitMix64(state.OutcomeRandomState)`, draw, write `rng.State` back into the next immutable state (`PassingRuntime.cs:174-186, 297-316`). Draws are conditional (e.g. one per eligible catch attempt `Catching.cs:185-187`), so **draw count/order is part of the contract**.
- Exhibition: `seeds = SplitMix64(config.Seed)`; four streams `administration, plays, coach, kicks = SplitMix64(seeds.Next())` in that order (`Exhibition/ExhibitionMatch.Progression.cs:83-87`). Per play `Seed = _playsRandom.Next()` (`ExhibitionMatch.cs:1240`); per kick `_kickRandom.Next()` (`ExhibitionMatch.Kicking.cs:101, 185`); coach `_coachRandom.Next()` (`ExhibitionMatch.cs:887, 907, 1058, 1353`).

### Float usage
- Pose/velocity/ball/quaternions: `float32` via `System.Numerics` (`Vector2/3`, `Quaternion`). Heading, field dimensions, time, RNG unit interval, Box-Muller: `double` (policy/contact code under `Intelligence/`, `Contact/` not audited for width mix). Many `(float)Math.Cos(heading)` double->float casts (`PlayerLocomotion.cs:92`, `Catching.cs`, `Possession.cs:61-62` uses `(float)heading` then `MathF`).
- Mixed-width expressions that must be copied exactly: `MatchRunner.cs:187-188` (`(float)(-sign * double * (0.1 + 0.05*double))`), `PassingRuntime.cs:222` (`(tick - released - 1)/(float)rate + sweepSeconds`).
- No `FusedMultiplyAdd`, `Vector128/256`, `Avx/Sse`, `BitOperations`, `Unsafe`, `unchecked` float tricks in `Sim` (grep). `Directory.Build.props` sets `Deterministic` (build reproducibility only); the Simulation/Cli `.csproj` property groups contain no float/JIT/GC tuning flags (grep for `Tiered|Invariant|ServerGarbage|Optimize|FloatingPoint|ReadyToRun`: none). .NET RyuJIT does not auto-contract mul+add into FMA. **UNVERIFIED**: whether .NET 10 `Vector2/3/Quaternion` helpers (`Length`, `Dot`, `Normalize`, `Lerp`, `Transform`, `CreateFromAxisAngle`, `CreateFromRotationMatrix`) use SIMD/estimate paths whose association order differs between x64 and ARM64. Treat each as "must be golden-tested", not assumed equal to the textbook scalar formula.

### Transcendentals and other libm calls in Sim (grep counts, file : calls)
`MathF.Sqrt` is IEEE correctly-rounded (safe). Everything else below defers to the platform C runtime (UCRT on Windows, glibc/musl on Linux) and is **not** guaranteed bit-identical across OS/CPU/libm versions:

| Call | Locations that matter for the audited scope |
|---|---|
| `Math.Atan2`, `Math.Cos`, `Math.Sin` | `Kernel/PlayerLocomotion.cs:85, 92` (every moving player, every tick; feeds heading -> alignment -> speed cap) ; `Kernel/DrillMovement.cs:28` ; `Passing/Catching.cs` (facing) ; `Contact/CarrierMoves.cs` (Atan2) ; `Kicking/LiveKickPlay*.cs` |
| `MathF.Sin/Cos` | `Passing/Possession.cs:62` (hand), `Passing/Quarterback.cs` (`LaunchAtAngle`, dispersion), `Kicking/KickingPhysics.cs:183-184`, `Contact/ContactDrill.cs`, `Intelligence/OffenseCoordination.cs` |
| `MathF.Tan`, `MathF.Acos` | `Passing/Quarterback.cs:477` (`FlightSecondsForElevation`), `Passing/ReceiverRoutes.cs`, `Contact/Tackling.cs` |
| `Math.Log` + `Math.Sqrt` + `Math.Cos` | `Kicking/KickingPhysics.cs:194-195` (Box-Muller), `Kicking/LiveKickPlay.cs` |
| `MathF.Exp`, `MathF.Pow` | `Strategy/CallConcepts.cs`, `Strategy/SituationalCoach*.cs`, `Strategy/AiDifficultyProfile.cs`, `Passing/Catching.cs:194` (`Pow(quality, 0.35f)`) |
| `Quaternion.CreateFromAxisAngle` (calls sin/cos), `CreateFromRotationMatrix` | `FootballPhysics.cs:111, 637`, `Possession.cs:81` |

`FieldCoordinates.NormalizeHeadingRadians` uses `double %` (`FieldCoordinates.cs:26-43`): IEEE fmod, portable.

### Rounding / conversion hazards
- `MathF.Round(x)` default = **half-to-even**; Rust `f32::round` = half-away-from-zero. Un-moded call sites: `Contact/CarrierMoves.cs:81`, `Passing/PassingRuntime.cs:110`, `Exhibition/ExhibitionMatch.Kicking.cs:136`, `ExhibitionMatch.Progression.cs:514-515, 629-630`, `Intelligence/DefenseCoordination.cs:90-91, 350, 740`, `OffenseCoordination.cs:228, 1075`, `OffensePolicy.cs:124`, `PlayActionFake.cs:57`, `Kicking/KickoffSequence.cs:53`, `Kicking/KickReturnSimulation.cs:249`, `Kicking/LiveKickPlay.PlaceKick.cs:527`, `Teams/DepthChartResolver.cs:365-367`. Modes explicit (AwayFromZero): `Possession.cs:111`, `RosterGenerator.cs:536`, `TeamCatalog.cs:526`.
- `(int)float` truncation, `Math.Clamp` (throws if min>max), `checked(...)` tick/overflow arithmetic (`MatchRunner.cs:637`, `ExhibitionMatch.cs:577`) all need explicit Rust equivalents.
- Canonical zero: heading `== 0 ? 0 : h` (`Contracts/Players.cs:113`) and checkpoint requires positive zero; Rust must normalise `-0.0` the same.
- `float.CompareTo` used in sort comparers (NaN sorts first in .NET); inputs are validated finite, so NaN should not occur, but not proven everywhere.

### Hash text depends on .NET JSON number formatting
`System.Text.Json` shortest-round-trip float text, property order, and enum numbering are baked into `PassingRuntime/ContactRuntime/PlayRuntime.EncodeForHash` and `ExhibitionMatch.Publish`. Also `PlaybookLoader.cs:720` and `PlayDrill.cs:115, 124` build content digests with `ToString("R", Invariant)` -> `ContentSha256` -> metadata digest -> every kernel hash. A Rust port cannot reproduce these hashes without re-implementing the formatter; only the raw-byte `OGK1/OGK2` checkpoint (`KernelCheckpoint.cs:17-58`: `BinaryWriter` little-endian raw IEEE bits, strings as int32 length + UTF-16 code units) is portable.

### Iteration order / collections
- **No `foreach` over `Dictionary`/`HashSet`/`.Keys`/`.Values` in any step path I could find.** All `Dictionary<,>`/`HashSet<>` in `Sim` are used for lookup/uniqueness (`MatchRunner.cs:24-25` `_playerSlots`, `_sequences`; `KernelCheckpoint.cs:95`; `PenaltyDetector.cs:50, 140` `seen`; `DepthChartResolver.cs:132-134`; `FatigueTracker.cs:76-78` with a separate ordered `List<PlayerId> _players` `:79` used for iteration `:232, 246, 324`). Method: grepped `foreach .* in <dict-ish>`, `KeyValuePair`, `.Keys/.Values/.ToDictionary/.GroupBy/.Distinct` (only config/strategy/validation: `SituationalCoach.cs:71-82` enumerates the playbook `Dictionary` (built by `ToDictionary`, `ExhibitionFactory.cs:89-90`, .NET insertion order in practice but undocumented) **only to fill another keyed map**, so order-insensitive; `TeamValidator.cs:106`; `SituationalCoach.cs:449` `GroupBy` (stable first-seen order)). `Distinct().Count()` in `PlayRuntime.cs:123` only counts.
- LINQ `OrderBy`/`ThenBy` is a **stable** sort; used on slots/ids (list in grep; hot one: `ContactRuntime.cs:711` inside `Advance`). `Array.Sort`/`List.Sort` (introsort, **unstable**) sites all have total tie-breaks: `MatchRunner.cs:108` (unique PlayerId), `ContactRuntime.cs:722` (blocker, defender), `:2277` + `Fumbles.cs:408` (fraction, then PlayerId), `LiveKickPlay.cs:165` (id, team, selection order), `AlignmentValidator.cs:44` (Y, PlayerId), `ForwardPassEligibility.cs:93`, `RoleAbilityProfiles.cs:228`. Rust `sort_by` is stable so fine, but comparer float equality (`left.Fraction != right.Fraction`) must be reproduced exactly.
- `HashSet`/`Dictionary` key hashing: default struct/record hashing is not observable here because nothing enumerates. No `GetHashCode`, `RuntimeHelpers`, `Guid.NewGuid`, `Random` anywhere in `Sim` (grep, 0 hits).

### Wall clock / async / threads
- `Sim`: grep for `DateTime|Stopwatch|Environment.TickCount|Task.|async|await|Parallel.|Thread.|Random.Shared|new Random` = **0 hits**. Concurrency = `lock (_gate)` (`ExhibitionMatch.cs:37`) and the Interlocked guard.
- Outside: `Stopwatch` only in `Cli/DrillBenchmark.cs:57-64`; `Parallel.For` only in `Cli/ExhibitionCli.cs:166` (independent games); client `_Process` accumulator (`Client/scripts/ExhibitionController.cs:372-373`, max 4 ticks/frame, `:29`).
- Environment identity is baked into replay compatibility: `CliIdentity.cs:17-18` (`dotnet-{Environment.Version}-{RuntimeIdentifier}`), build id from assembly version (`:20-27`); `RecordingCodec.CheckCompatibility` (`Cli/RecordingCodec.cs:150-195`) rejects different build/env. Docs state cross-platform bitwise equality is **unverified** (`docs/milestones/M0-04-kernel.md:38`; ADR-021 "Cross-architecture bitwise equivalence is outside the initial replay gate"). CI runs `windows-latest` + `ubuntu-latest` test jobs (`.github/workflows/ci.yml:24-32`) but I saw no step that compares hashes across OS. Existing repeatability check: `exhibition-replay` runs two instances in one process and compares `StateHash` every tick (`Cli/ExhibitionCli.cs:240-250`).

---

## 5. Godot physics in gameplay: verified none

- `Sim`, `Contracts`, `Cli`: grep for `Jolt|PhysicsBody|RigidBody|CharacterBody|PhysicsServer|Area3D|CollisionShape|MoveAndSlide|Raycast|IntersectRay|using Godot` -> **0 hits**. Architecture boundary is test-enforced (`tests/OpenGridiron.Tests/ArchitectureBoundaryTests.cs`, CI `ci.yml:65-68`; I did not run it).
- `Client`: `project.godot:29-31` selects `3d/physics_engine="Jolt Physics"`, but grep over all `*.cs`, `*.tscn`, `*.tres` for `RigidBody|PhysicalBone|PhysicsServer3D|StaticBody3D|CollisionShape3D|Area3D|CharacterBody3D|PhysicsRayQuery|IntersectRay|_PhysicsProcess` -> **0 hits**. No node uses Jolt for gameplay.
- The "physics tackle" is a **custom presentation-only XPBD solver**, 240 Hz, "Never mutates authoritative simulation state or actor roots" (`Client/scripts/TackleFollowThrough.cs:15-22`), plus `TackleRagdollModifier : SkeletonModifier3D` (`:68`). Sim ticks are driven from `_Process` accumulator, outcomes only come from `ExhibitionMatch.AdvanceOneTick` (`ExhibitionController.cs:533`). Client -> sim coupling is typed inputs only (`SubmitLiveHumanInputs`, `TrySubmitGameCommand`).
- Port note: nothing Godot-physics-derived needs porting; the presentation XPBD tackle solver is client-only.

---

## 6. Existing replay/record format and what is headless-exportable today

### CLI surface (`Cli/Program.cs:85-104`)
`simulate`, `record`, `replay`, `verify`, `inspect`, `benchmark` (M0/M1 drill through `MatchRunner` only), plus `passing(-verify)`, `contact(-verify)`, `play(-verify)`, `practice`, `calibrate`, `exhibition`, `exhibition-batch`, `exhibition-replay`.

### `opengridiron.replay` v1 (`Cli/RecordingCodec.cs:13-14`, `Cli/RecordingDocument.cs`)
JSON, <= 64 MiB (`:15`). Content: metadata (contract, match id, config, content sha, rules/backend/build/env/prng ids, 3 seeds), `Initialization.Checkpoint` (base64 `OGK` tick-0 bytes, <= 4096 B), `InitialHash`, `InitialSnapshot` + `FinalSnapshot` (players only: id, pos, vel, heading), and per tick: `AppliedCommands` (move intent only: lon, lat, sprint, keepFacing), `Events` (tick, ordinal, kind string, player), `Hash` (SHA-256 of OGK state). **Intermediate snapshots are not stored**; ticks are verified by commands + events + hash. `replay`/`verify` restore the checkpoint, re-run `AdvanceReplayTick`, compare commands/events/hash each tick and report first divergence (`Cli/ReplayVerifier.cs:34-166`). Build/env mismatch -> exit code 4 (`CheckCompatibility`).
- Limits: this format only covers the drill backends (M0/M1) with move intents. Ball/contact/play have their own tapes (`PlayCli` `PlayTape{Options, InitialHash, Ticks[{Applied, Events, Hash}]}` `PlayCli.cs:235-238`; `passing`, `contact` similar). Exhibition CLI outputs a final report JSON + final `StateHash`, not a tick trace (`ExhibitionCli.cs:112-123`).
- Benchmark (`Cli/DrillBenchmark.cs`): ticks/s, p50/p95/p99, GC allocated bytes; **uses `MatchRunner.BackendId` (M0 drill), not locomotion or play** (`:41`).

### What a "golden replay" export (per-tick per-player positions + events + metrics, JSON) still needs
1. **A new command** (e.g. `golden`) that drives the real pipeline: `PlayDrill.Create` (scrimmage play, M4) and/or `ExhibitionMatch` with a fixed seed and scripted/AI commands; current `record` cannot (drill-only).
2. **Per-tick full snapshot**: `RecordingConvert.Snapshot` (`RecordingDocument.cs:166-178`) already serialises players (pos/vel/heading); add ball (`MatchSnapshot.Passing.Ball`: phase, owner, pos, vel, orientation, angular vel), contact projection, intelligence projection, and metrics (speed, accel, heading delta, ball-to-target distance, etc.). JSON float text from System.Text.Json is shortest round-trip, so parseable exactly as f32; for safety also emit raw `u32/u64` bit patterns for floats/doubles.
3. **RNG state per tick**: `OutcomeRandomState` etc. are `internal` (`PassingState`, `ContactState`, `PlayState`, `RandomStreamState` are internal; only `InternalsVisibleTo("OpenGridiron.Tests")` exists, `Kernel/SplitMix64.cs:6`). A tool in `Cli` cannot read them without a new IVT or a public diagnostics accessor. This is a contract/boundary decision for the owner, not something to add silently.
4. **Unit-level vectors** (isolate libm/Vector differences from compounding): `SplitMix64` stream, `PlayerLocomotion.Advance` input->output table, `FootballPhysics.Step/PredictPosition/PredictLanding`, `Quarterback.Plan`, `Catching.Check`, `KickingPhysics.Resolve`. All are `internal static`; they would live in the test project (already has IVT) or behind a new IVT.
5. **Portable state hash**: define a new binary canonical encoding (raw bits, fixed field order) for the full play state; current JSON hash cannot be reproduced outside .NET (section 4).
6. Include metadata: runtime id, OS, arch, .NET version, build id, so golden files record who produced them.
7. Pin tick-0 construction inputs (`PlayOptions` incl. playbook digests) since `ContentSha256` depends on `"R"` formatting.

---

## 7. Allocation behaviour per tick

Measured numbers below are **quoted from repo docs** (Windows x64, Ryzen 7 5800H, .NET 10.0.3, Release, tiered compilation off); I did not measure.
- Kernel drill: empty tick 144 B; 22-player idle tick 2,544 B (p50 2.7 us) (`docs/milestones/M0-04-kernel.md:68-76`). 22 moving players + 22 submissions: 11,304 B/tick, p50 9.3 us (M0-04) / p99 62.9 us for the M1 22-moving row, 53.5k ticks/s extended (`docs/milestones/M1-measurements.md:87-101`).
- M3 live contact: 22 players w/ collisions p50 90.2 us, p99 112.7 us, 10,826 B/tick; locomotion baseline 19,276 B/tick (`docs/milestones/M3-measurements.md:253-262`). `M5-measurements.md:49`: movement drill ~10.9 us/tick pacing.

Where the allocations come from (source read):
- `BuildStep`: `new List<SimulationEvent>()` per tick in each branch (`MatchRunner.cs:536, 557, 575`), `StepResult`, `winners` list (`:434`), `CommandEnvelope[]` copy on replay (`:302`), `Array.AsReadOnly` batches.
- `MatchSnapshot` ctor copies 22 players into `ImmutableList` and validates with a `HashSet<EntityId>` (`MatchSnapshot.cs:26-40`): ~2.4-2.5 KB/tick by the docs, "almost all" idle allocation.
- `ContactRuntime.Advance` copies state each tick: `[.. state.Statuses]`, `[.. state.Balances]`, `List<EngagementState>`, `List<WrapState>`, `List<ReengageCooldown>` (`:464-468`), `new float[roster.Length]` stamina (`:481`), LINQ `OrderBy.ThenBy` (`:711`), rebuilds `ImmutableArray`s into the next `ContactState` (`:722-732`). `PlayRuntime.Plan` uses `stackalloc` + scratch arrays (`:253-261`) to avoid heap in AI.
- `PassingRuntime`: `ImmutableArray<int>.Builder` only when a route cursor changes (`:81-96`).
- **Hash/serialization is the unmeasured big one**: `ExhibitionMatch.AdvancePlay` calls `ComputeStateHash()` every live tick (`:1409`) = `CaptureState` (checkpoint bytes + JSON of options+state) + SHA-256; `Publish()` serialises a large anonymous object to JSON + SHA-256 every game tick (`:1638-1688`). The kernel benchmark computes the hash only once at the end (`DrillBenchmark.cs`), so the published us/tick figures exclude it. I did not measure it.
- Per-release spike: throw planning (golden-section + bisection, each probe = full `PredictPosition`, up to 2400 substeps) (`Quarterback.cs:277-415`); kick aggregate resolve (<= 1440 steps) per kick.
- Rust implication: tick state can be fixed-size arrays (<= 22 players, 1 ball, <= 8 command slots); events into a reusable `Vec` with `clear()`; no per-tick heap needed for the kernel/ball. Policy/contact code is the volume (`Contact` 7.4k LOC, `Intelligence` 8.5k, `Kicking` 5.1k, `Passing` 3.7k, `Exhibition` 4.3k, `Strategy` 4.5k, `Teams` 2.2k, `Rules` 0.9k, `Kernel` 1.2k).

---

## 8. Port risks for Rust/wasm determinism (ranked)

1. **libm divergence (critical).** `sin/cos/atan2/tan/acos/exp/pow/log` are platform libm in .NET; Rust `std` also calls platform libm natively but uses `libm`/compiler-builtins on `wasm32-unknown-unknown`. Expect ULP-level differences vs C# and vs native Rust. `atan2/cos/sin` run every tick for every moving player (`PlayerLocomotion.cs:85, 92`), and heading gates speed caps, so ULP noise compounds within a play. Decide one reference implementation (recommend: pure-Rust, pinned `libm`-style functions in `f64` for heading math, no `std` transcendentals) and treat C# as a tolerance reference, not bit reference.
2. **Cross-implementation bitwise parity was never established even C#-to-C#** across arch/OS (`M0-04-kernel.md:38`). Set the gate as: Rust native == Rust wasm (bitwise, pure-Rust math) and Rust vs C# golden within tolerance (positions/ball ~1e-3 m over a play, event kinds/order/ticks exact until first chaotic divergence), plus per-function vectors that are tight.
3. **Hashes are .NET JSON-dependent** (section 4). New canonical binary hash required; C# `OGK` checkpoint is the only portable reference.
4. **`System.Numerics` semantics**: reimplement `Length/Normalize/Dot/Cross/Lerp/Clamp/Transform/Quaternion.*` as explicit scalar f32 code and golden-test each (**UNVERIFIED** whether .NET uses SIMD association/estimate paths; `Vector3.Lerp` formula and `Quaternion.CreateFromRotationMatrix` branches must match). Avoid `f32::mul_add`; keep no-fast-math; wasm default has no FMA contraction and Rust does not contract, good. Don't build with `-C target-cpu=native` / relaxed-simd.
5. **Rounding/cast semantics**: ToEven vs `round()` at ~20 sites (section 4); saturating `as` vs .NET casts for out-of-range/NaN; `Math.Clamp` throw behaviour; `checked` arithmetic; `float.CompareTo` NaN ordering; signed zero normalisation.
6. **Mixed f32/f64 evaluation order**: copy expression shapes verbatim, including `(float)(1.0/rate)` (`MatchRunner.cs:514`) vs `1f/rate` (`PassingRuntime.cs:26`; single-rounding vs double-rounding can differ), `(tick-...)/(float)rate` (`:222`), and `remaining -= substep` float accumulation in `AdvanceFlight` (exactly zero residual at 60 Hz since 1/60f = 2*(1/120f), but other rates create a third tiny substep).
7. **RNG consumption order is semantic**: conditional draws (`Catching.Resolve`, contact attempts/sustains, fumble evaluation, kick split order `KickingPhysics.cs:25-28`, exhibition stream split order `Progression.cs:83-87`). Port needs per-tick draw-count assertions in golden data.
8. **Ordering rules**: ascending PlayerId for commands/events, ascending EntityId for locomotion, stable sorts with explicit float tie-breaks; never use Rust `HashMap` iteration (random seed per process) in sim paths; use `Vec`/`BTreeMap`.
9. **Mutation of poses by the contact stage** after locomotion (in-place on `_nextPlayers`): port the 22-player buffer as in-out, not as separate immutable steps; keep previous snapshot read-only for the whole tick.
10. **wasm specifics**: NaN payload/sign is nondeterministic across hosts, so keep the current "reject non-finite" validation everywhere and never hash NaN; usize is 32-bit (use explicit `i64/u64` for ticks and RNG); no threads (the C# `Parallel.For` batch is outside the sim step); `stackalloc` -> fixed arrays; JSON content loading (`ContentPackLoader`, playbooks) will need `serde_json` with identical number parsing (`float.Parse` equivalence for f32 from decimal text must be round-to-nearest-even; Rust's parser is correct).
11. **Port size**: kernel+ball+kick are ~7k LOC of the 38k LOC `Sim`; the football behaviour (contact, intelligence, rules, exhibition) is where most state-machine and RNG-order risk lives. Phase 1 should port kernel+locomotion+ball first and prove vectors before touching `ContactRuntime`.
12. **Spec drift**: `docs/architecture.md:3` calls ADR-018..021 "proposed for founder approval" and `simulation-spec.md:5-9` describes M0 behaviour (`MaximumBatchTicks` 256, 8-tick lead). Code is authoritative where they disagree; I did not enumerate all disagreements.
