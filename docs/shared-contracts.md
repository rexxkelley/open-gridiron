# Shared contracts · version 1

The public types in [OpenGridiron.Contracts](../src/OpenGridiron.Contracts/) are available to the standalone host, CLI and client. Gameplay contract changes require the contract owner and a compatibility review. See the [simulation specification](simulation-spec.md) for behavior.

| Type | Scope and invariants |
|---|---|
| `MatchId` | Positive 32-bit identity allocated by the authority owner within its session. Scope routing and replay to the corresponding match. It is neither a content ID nor a network credential. |
| `EntityId`, `PlayerId`, `TeamId`, `ControllerId` | Distinct positive 32-bit match-local identities. A player is a participant, while its entity is the body represented in the world. Keep IDs stable and avoid reuse during a match. A default ID is invalid and composite boundaries reject it. Static content uses separate stable authored IDs resolved at initialization. |
| `SimulationTick`, `SimulationConfiguration`, `FieldDimensions` | Nonnegative 64-bit committed step number, including zero. Configuration schema v1 pins a rate and symmetric SI field dimensions. Field dimensions are the ground-plane geometry reference. |
| `FootballUnits`, `FieldCoordinates` | Conversion factors, proper world-vector mapping and heading/yaw conversion. See [coordinate ADR](adr/019-field-coordinates-and-time.md). |
| `PlayerPhysicalProperties` | Immutable match-start mass, maximum regular and sprint speeds, acceleration, braking and turn rate. Inputs are finite and positive with sprint cap at least regular cap. Content validation may impose tighter sport-specific ranges. Keep these values with player initialization. |
| `PlayerSnapshot`, `MatchSnapshot` | Immutable player projection with entity, player, team, position, velocity and heading. Vectors are finite value copies and heading is in `[−π, π)`. Players are non-null, ordered by increasing player ID and unique by both player and entity ID. Tick zero is a valid snapshot. The authoritative player state is internal to Simulation. |
| `MoveIntent`, `CommandEnvelope` | Immutable incoming movement values with match/controller/target identifiers, schema version, sequence and tick. The envelope may represent invalid ingress and must pass validation. Intent carries field-relative `X/Y`, sprint intent and the M1 optional `KeepFacing` modifier. |
| `PlayerControl`, `CommandValidation`, `CommandReceipt`, `CommandRejection` | Authority supplies the binding and admission state. A null binding means the target is unknown. A binding with no controller means an existing unassigned player. Admission returns a receipt and a normalized envelope on success. Recheck execution with the already-admitted envelope. A default receipt means malformed. |
| `SimulationEventKind`, `SimulationEvent`, `StepResult` | The current fact is `MovementIntentApplied`. Event identity is match from the enclosing snapshot, committed tick and zero-based ordinal. Within a step the ordinals are contiguous. Applied commands are canonical, share the match and tick and are unique and sorted by player. The producer emits matching movement facts for the applied commands. Result collections are immutable. |
| `IMatchHost`, `IMatchRunner` | A consumer can submit intent and read immutable configuration and snapshot. A trusted driver also advances one tick and gets the committed result. Lifecycle begins at a fully initialized tick-zero snapshot. |
| `ContractVersion`, `DeterministicSeeds`, `ReplayMetadata` | Gameplay contract v1. Three explicit unsigned 64-bit seed inputs and a metadata header pin compatibility for exact replay. SHA-256 is 64 lowercase hexadecimal digits. Rules, backend and PRNG IDs include their implementation revisions. Treat identity strings as opaque and compare ordinally. |

## Serialization and content

The [committed tick fixture](../tests/OpenGridiron.Tests/Contracts/Fixtures/committed-tick-v1.json) exercises .NET JSON constructor and field binding. Test options include `IncludeFields` for `System.Numerics.Vector3` and require constructor parameters and known members. The fixture is an example of the in-memory contracts for trusted tests. M0-05 defines its replay file encoding with strict size and value validation, including required vector components where serialized, and M2 owns the loopback wire format. The canonical state hash uses a separately specified encoding.

M1 extends the compatible constructors with optional height and ground traction for `PlayerPhysicalProperties`, and optional practice runoff for `SimulationConfiguration`. A zero runoff ends at the marked sidelines and end lines. `FieldLayout` provides yard-line conversion, hash positions and region classification from the configured dimensions. The M0 command and committed snapshot fixtures still use the original shapes. [M1 movement contract](milestones/M1-movement-contract.md).

M2 adds the optional typed `CommandEnvelope.Ball` beside movement. `MatchSnapshot.Passing` publishes one immutable ball and passing diagnostics when the drill enables it. The authority commits ball events in causal order and publishes one atomic match snapshot. The M0 and M1 scenarios retain their original command and checkpoint formats. [M2 passing contract](milestones/M2-passing-contract.md).

M3 adds the optional typed `CommandEnvelope.Contact` beside movement and the ball action, following the same
compatibility path: legacy movement and passing JSON omits it and old fixtures still bind. `MatchSnapshot.Contact`
publishes the immutable contact projection (per-player status and balance, active blocking engagements, rep
diagnostics) when a drill enables physical confrontation. New event kinds cover engagement, tackle, fumble,
recovery and contest facts; existing kinds are unchanged. The contact solver, tackle, block, contest and fumble
helpers are internal to `OpenGridiron.Simulation.Contact`. [M3 contact contract](milestones/M3-contact-contract.md).

M5 exhibition pre-snap adjustments (#17) extend `ExhibitionCommand` additively. `Audible` now admits only a play
whose shotgun/under-center family, role count and role-by-slot assignment match the prepared call, so a quick call
cannot substitute personnel. `HotRoute` carries a receiver slot and `RouteKind`; the authority validates pre-snap
phase, receiver eligibility, an existing pass-route assignment, one hot route per snap, the route family's bounded
depth and that the mirrored route stays inside the sideline, then commits a `HotRouteState` on the snapshot and
publishes the adjusted route assignment. `ProtectionSlide` carries `Left`, `Right` or `Center`, is accepted once per
snap on a prepared pass protection, and is committed as `ExhibitionSnapshot.ProtectionSlide`. Both adjustments also
appear on `PlayOptions` (`ProtectionSlide`) and in the protection read. Default `None`/null values are omitted from
serialization so legacy snapshots, play hashes and content digests retain their shape. New event kinds
`HotRouteChanged` and `ProtectionSlideChanged` are appended; existing enum values are unchanged. Play flip,
favorites, packages and substitutions remain #11.

M0-08 owns a small manifest for a player/field fixture. It includes an explicit supported schema version, stable pack ID and revision, gameplay resources and declared numeric units. Use an ordered set of normalized relative paths and resolved IDs to compute a deterministic gameplay digest from verified bytes. Freeze digest rules alongside the manifest version. Duplicate IDs, missing references, unsupported versions, nonfinite values, unit mismatches and unsafe paths fail before match creation. Keep authored field geometry in rules/fixture content and supply the resolved `FieldDimensions` to both the kernel and client through configuration. `FieldDimensions.Reference` is a bootstrap default. It defines neither a renderer mesh nor a complete professional rulebook.

Gameplay envelope version, resolved configuration schema version, content pack schema/version and replay file format are independent. Unknown major formats require explicit support before loading. Content changes yield a new gameplay digest, even when the schema version stays the same. During a run, the configuration and gameplay data remain fixed.
