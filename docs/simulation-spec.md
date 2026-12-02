# Simulation specification

## Match lifecycle and time

`OpenGridiron.Simulation.Kernel.MatchRunner` starts with an immutable snapshot at tick zero. The composition root supplies `ReplayMetadata` and either an explicit roster of `PlayerInitialization` values or calls `CreateDrill` for a seeded synthetic roster of zero through 22 players. Explicit rosters may use distinct player and entity IDs and share a controller across players. A null controller leaves a player unassigned. The runner copies and orders the roster and validates unique player and entity IDs. The shared `IMatchHost` exposes `Configuration`, `Snapshot` and `Submit`. `IMatchRunner.AdvanceOneTick()` commits one interval. The concrete `AdvanceTicks(count)` returns one result per commit and accepts counts from zero through 256. Snapshot readers may see each completed tick during a batch.

`SimulationConfiguration.Default` uses 60 Hz. Configuration accepts integer rates from 1 through 240 Hz and fixes the rate for the match. Simulation time at committed tick `n` is `n / rate` seconds, and the fixed delta is `1 / rate`. Rendering can accumulate wall time and request bounded catch-up. A headless driver can advance without pacing. A pause withholds advances and suspends input submissions at the driver. An empty tick still advances. The runner detects tick overflow before staging the step and checks the full range before starting a batch.

The driver serializes commands, advances, checkpoint capture, diagnostics reads and disposal. An overlap or reentry on those operations fails immediately with `InvalidOperationException`. Immutable `Snapshot`, `Metadata` and `Configuration` reads remain available independently. Disposal is idempotent when serialized, discards pending input and stops admission, advancement and checkpoint capture. A staged state validation failure leaves the last successful commit visible, increments the failure counter and faults the runner. The owner resets a drill by disposing the old instance and constructing a fresh one. Live admission or advancement selects live mode. The first successful replay advance selects replay mode on a fresh instance. Restoring a checkpoint starts directly in replay mode.

## Admission and command conflicts

An envelope has a schema version, match, controller, positive controller-local sequence, intended tick, player, and field-relative movement with sprint and optional facing lock. The passing drill accepts an optional typed ball action on the same per-player tick envelope.

1. The adapter supplies the registered submitting controller independently of the controller in the envelope. The host looks up the target player and its current authority binding.
2. Admission checks identifiers and sequence validity, version, match, submitting controller, tick window, increasing sequence, player and control binding, and finite axes in that order. The window is the next 1 through 8 ticks inclusive. Axes clamp individually to `[-1, 1]`; zero is canonical positive zero. Movement later caps the resulting desired vector magnitude at one to eliminate a diagonal speed bonus.
3. Successful admission records the highest admitted sequence per controller, shared across its targets and ticks. A rejected submission changes neither sequence nor queue nor world and returns a rejection reason. Within a tick, retain the greatest admitted sequence for each controller/player pair. A repeated sequence is rejected, even if the payload matches. A newer valid input can replace the intent for that tick, and superseded commands produce no event.
4. The sequence is an admission ordering key. Target ticks may be scheduled out of order, so executing tick order can differ from sequence order. The ring has eight buckets indexed by tick modulo eight. Each bucket can hold one command per bound player. A replacement consumes no extra slot. Fixed bindings allow one controller per player, so pending occupancy is capped at eight times the number of bound players. Sequence watermarks are stored only for controllers in the initialized roster.

A scheduled receipt acknowledges a queue write. At execution, the envelope must be canonical and belong to the match. The player must still exist and be controlled by that controller in the tick-start authority view, the intended tick must match, and the phase must permit movement. Errors are host diagnostics, and produce no gameplay event and no command-induced mutation. A consumed sequence remains consumed after an execution rejection. M0 has a single movement-enabled drill, with a fixed binding and no switching command.

## Authoritative tick order

1. **Collect.** Let `n = checked(committedTick + 1)`. The exclusive operation closes admission while it reads the bucket for `n`. Retain future buckets. Fixed bindings serve as the tick-start authority view. Clear the consumed bucket once the step is ready to commit.
2. **Validate.** Recheck scheduled moves for tick, control and legality against that view. For candidate traversal, use ascending player ID, controller ID and sequence. Registry invariants permit one movement controller per player per tick. Only the greatest valid sequence of that binding can affect a player, independently of collection traversal.
3. **Evaluate intent.** Take each winning move for this tick. With no command the desired movement is zero and sprint is off. The M1 backend brakes on neutral input. The M0 fixture stops immediately. Future AI policies can submit their intents under the same host rules.
4. **Advance systems.** Run the movement backend selected at construction in ascending entity ID. M1 integrates bounded planar velocity, turning and practice bounds from player capabilities and the fixed delta. M0 remains available for its 1 m/s pipeline fixture and legacy replay. [M1 movement contract](milestones/M1-movement-contract.md).
5. **Resolve outcomes.** Later contact and boundary resolution order candidates by time of impact or deterministic substep, then stable entity keys for ties. Rules consume those facts and decide outcomes before commit. Suppress post-whistle facts according to future rule scenarios. M0 exercises the movement intent path alone.
6. **Commit and order events.** Finalize the state for `n`. Emit one `MovementIntentApplied` per executed move in ascending player ID order, even if actual displacement is zero. Emit no event for implicit idle. Assign ordinals starting at zero. The event states that the intent took effect for the tick, so readers use the snapshot for the resulting pose.
7. **Build a consistent result.** Build and validate one immutable snapshot and event batch for `n` along with the normalized commands that actually executed, ordered by player ID. The runner may reuse immutable idle pose values across snapshots. Scratch arrays stay private. The runner retains the latest snapshot and fixed roster and keeps no tick history.
8. **Publish.** Update counters and atomically publish the snapshot once the result is complete. Return `StepResult` to the driver. To capture a checkpoint for that result, the serialized driver calls `CaptureCheckpoint()` or `ComputeStateHash()` before advancing again. Recording cadence and file I/O belong to the driver. A step invokes no external callbacks.

Determinism is a requirement for identical initialized inputs, content, applied command stream, build, backend, PRNG version, runtime and execution environment. Command arrival and wall-clock pacing are host inputs. Cross-platform comparisons can use normalized values and tolerances once available.

## Seeds, replay and checkpoint ownership

The `splitmix64-v1` algorithm starts each stream at its full unsigned 64-bit seed, including zero. It advances by `0x9E3779B97F4A7C15` modulo 2⁶⁴ and uses the SplitMix64 output permutation. The seeded drill consumes two world-generation draws per player in increasing player ID order. It converts each draw's upper 53 bits to `[0, 1)` for planar start-position jitter. Explicit rosters consume zero draws. The outcomes and intelligence streams retain their initial states. Checkpoint capture, snapshots, diagnostics and stepping consume no random draws in M0-04.

Replay metadata carries contract version, match ID, resolved configuration, gameplay content digest, versioned rules/backend/algorithm IDs, build and environment identities, and seeds. M0-05 wraps it in a separately versioned recording format. A recording captures the initial projection, a restorable initial state or versioned construction descriptor, tick-indexed normalized applied moves, committed events and checkpoint state/hashes. A presentation snapshot omits internal state required for resume.

For verification, `AdvanceReplayTick` feeds already recorded winners to the same tick transaction. It validates normalized command shape, match, tick, control, phase and unique ascending player IDs. It bypasses live arrival, lead-window and admission sequence checks, which permits replay of winning commands whose sequence numbers were admitted out of tick order. An invalid batch throws `ArgumentException` before staging any state. When AI starts consuming its own stream, playback must preserve that stream's recorded evolution or version a policy-recomputation mode before claiming hash parity.

The versioned `OGK1` checkpoint includes a metadata fingerprint, committed tick, all three PRNG states, and sorted player identities, controls, poses and physical inputs. Integers and IEEE 754 bits are encoded little-endian. `ComputeStateHash()` returns lowercase SHA-256 over these bytes. The checkpoint excludes live pending input, sequence watermarks and diagnostics. Restore validates the checkpoint against the caller-provided metadata and resumes the committed state for replay. Compare recorded hashes and ordered events, and check metadata compatibility with the current build and environment before exact resimulation. The [M0-04 handoff](milestones/M0-04-kernel.md) documents the encoding, validation and integration steps.

M1 uses `OGK2` with the same header layout and record order. It hashes practice runoff after the three field dimensions in the metadata fingerprint and appends height and ground traction to each player record. The backend ID selects the permitted checkpoint magic and player record size. Facing lock is a per-tick intent in the tape. The committed heading and velocity suffice to restore future movement.

The M2 passing drill derives internal receiver movement from the prior immutable state before M1 locomotion runs. The same writer then advances snap, holding, release, free flight and catch resolution. Publication includes receiver poses, the single football and ordered events in one commit. Passing replay reconstructs a versioned tick-zero scenario, recomputes route intent and seeded execution, then compares each canonical state hash and ordered event list. [M2 passing contract](milestones/M2-passing-contract.md).

The M3 contact drill (`m3-contact-v1`) follows the same two-stage pattern with an added contact stage between
locomotion and ball advancement. Scripted scenario intents are planned for every participant without an
admitted command this tick; locomotion proposes poses; `ContactGeometry.Detect` emits swept manifolds in
canonical fraction/slot order; blocking engagements, tackle attempts and wraps resolve in that order with
bounded, momentum-directed displacement; the passive solver separates every other overlapping pair; movement
finalizes with bounds clamping and balance recovery. Ball advancement reuses the M2 possession and football
physics helpers. Contested catches arbitrate by intersection fraction, catch distance then player ID; loose-ball
recovery by sweep fraction then player ID; the football is never owned twice. A downed carrier ends the
repetition (a fumble forced at the down moment is committed but cannot be returned within the repetition);
escaped carriers end via the documented contact-point clearance; down-by-contact officiating belongs to M6.
Seeded draws are consumed only at executed tackle attempts and sustains, contacts above the fumble evaluation
threshold, and evaluated contest and recovery candidates. Contact replay reconstructs tick zero from the
versioned `ContactOptions` and compares hashes and ordered events each tick. [M3 contact
contract](milestones/M3-contact-contract.md).

Detection uses a 3 mm contact slop (`ContactGeometry.ContactSlopMeters`, D-064). A pair whose start centers
are more than 3 mm inside the radius sum is interpenetrating and contacts at fraction zero. A pair inside the
radius sum by up to 3 mm is touching and contacts at fraction zero only while closing. A pair outside the
radius sum contacts only if its sweep reaches the 3 mm depth inside the tick, and it then reports the fraction
at which it first touched the radius sum. The physical effect is bounded at 3 mm. A resting or separating
touch inside the slop is not position-corrected, and a shallow graze registers one tick later if the pair
keeps closing. The solver's resting separations therefore sit away from every detection threshold.

`GetDiagnostics()` exposes tick and elapsed simulated time, entity count, buffer occupancy and capacity, admission and execution rejection counts and last reasons, superseded and applied counts, committed system executions and snapshots, replay ticks, checkpoint captures and state validation failures. Checkpoint capture includes captures made by hash requests. Counters are per runner instance. Initialization or restoration accounts for the first published snapshot.
