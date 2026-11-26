# OpenGridiron architecture

Contracts v1 and the M0 implementation are integrated at baseline `89acdfb`; ADR-018 through ADR-021 remain proposed for founder approval. The [master plan](MASTER_PLAN.md) remains the product roadmap. Its ratified ADR-001 through ADR-017 are elaborated by the [M0 decisions](adr/README.md). The [simulation specification](simulation-spec.md) defines tick behavior, the [coordinate ADR](adr/019-field-coordinates-and-time.md) defines space and time, and the [handoff](milestones/M0-handoff.md) assigns downstream work and records current status.

## Modules and allowed dependencies

Arrows point from a consumer to its direct project dependency. All projects target the M0-01 .NET baseline.

```mermaid
flowchart LR
    Client[Godot Client] --> Simulation
    Client --> Contracts
    CLI --> Simulation
    CLI --> Contracts
    Simulation --> Contracts
    Tests --> CLI
    Tests --> Simulation
    Tests --> Contracts
```

| Module | Responsibility and ownership |
|---|---|
| `OpenGridiron.Contracts` | Contract owner. BCL-only typed values, shared input validation, read models and host capabilities. The project has no project or NuGet dependencies. Version 1 is implemented. |
| `OpenGridiron.Simulation` | Simulation owner directs the single writer. `Kernel.MatchRunner` implements the fixed-tick authority, typed admission, ordered commits, seeded streams, checkpoints and hashes. `Content.ContentPackLoader` validates versioned content and resolves immutable match inputs. `Kernel.PlayerLocomotion` implements the M1 backend and `Kernel.DrillMovement` preserves the M0 fixture. Ball, contact, rules and intelligence remain future modules. |
| `OpenGridiron.Cli` | CLI owner composes and drives the same authority in a headless process. It currently offers `simulate`, `record`, `replay`, `verify`, `inspect` and `benchmark`, handles file I/O, diagnostics and exit codes, and keeps replay on the live kernel path. |
| `OpenGridiron.Client` | Presentation owner composes a local authority at the application entry point. The practice scene consumes snapshots, maps keyboard/gamepad intent to typed commands, owns interpolation, animation, the camera and field visuals, and keeps the capsule fallback. |
| `OpenGridiron.Tests` | Ticket owners add scoped tests. The suite covers contracts, kernel, CLI, content and architecture boundaries. Infrastructure owns shared tooling and the CI matrix. Independent reviewers verify gate evidence. |
| `content/` and loader | Content owner validates versioned data before creating match inputs. The M0-08 loader is implemented under `Simulation/Content/`; `content/base/` is a validated field/player/manifest pack. The artist owns Blender source and exported art under `content/assets/`. |

The Apache-2.0 projects and tests are independently buildable from their own project entry points. Godot and the GPL client stay on the presentation side of the dependency boundary. Original documentation and art follow CC BY 4.0 and the provenance policy. See [license boundaries](../LICENSES/README.md) for release decisions still pending.

## Authority and controller ownership

One match has one authoritative writer for gameplay state, control assignments, rule state and deterministic random state. The host and kernel live in the same process and are driven from a serialized execution lane. Local Godot uses a fixed-step driver and headless CLI can advance ticks as fast as it can drain them. A future dedicated server composes the same authority with a transport adapter. All three share command timing and execution semantics.

The composition root holds `IMatchRunner`. Input and state consumers depend on `IMatchHost` and immutable committed results. Registration assigns each input source a `ControllerId`; an explicit binding authorizes movement of a `PlayerId`. Humans, bounded AI policies and future remote players all submit movement intent through authority-controlled bindings. A future transport binds the authenticated session to the submitting controller before passing along an envelope. The C# interface expresses capabilities for trusted in-process code. A transport or host boundary is required for untrusted callers.

`OpenGridiron.Simulation.Kernel.MatchRunner` implements both consumer and driver capabilities for M0. A match is constructed from an explicit roster of `PlayerInitialization` values or from the seeded `CreateDrill` roster of zero through 22 players. Live and replay entry points share one commit path. The drill uses fixed controller bindings, orders movement in ascending entity ID and events in ascending player ID, and publishes immutable projections in player ID order. The composition root owns pacing, reset by replacement and replay checkpoint cadence. The M0-05 CLI and M0-06 practice client both drive this runner rather than a parallel simulation. See the [kernel handoff](milestones/M0-04-kernel.md) for entry points and measured costs.

The M0-05 CLI wraps live commits in a versioned recording, then restores and re-executes recorded winners through `AdvanceReplayTick`. The M0-06 practice client keeps `IMatchRunner` at the composition and pacing seam, submits typed input through `IMatchHost`, and presents only committed snapshots. The M0-08 content loader sits beside the kernel: it validates bytes and resolves a `ResolvedContentPack` before match creation. M0-09 uses `ContentDrill.Create` at both composition sites, assigning match-local controller IDs and passing metadata, field configuration and the immutable roster to the same `MatchRunner`.

Scene nodes render the pose in the latest snapshots and may interpolate between two committed ticks. They send field-relative movement from keyboard or gamepad input. They derive neither player positions for the kernel nor gameplay outcomes from Godot/Jolt. Visual root motion, IK and ragdolls act on the presentation subtree. Committed events drive HUD, audio and later broadcast, and finalized summaries can eventually be consumed by a league module.

## Implemented M0 integration

The M0 vertical slice is intentionally narrow:

- **Contracts and kernel.** Version 1 movement contracts, a fixed-rate authority, bounded admission, seeded `splitmix64-v1` streams, checkpoints, canonical hashes and ordered `MovementIntentApplied` events. The drill moves at a planar 1 m/s scale with instant velocity and heading changes; acceleration, speed limits, boundaries, collision, ball, rules and AI are not implemented.
- **CLI.** Deterministic drill simulation, recording, strict replay verification, inspection and benchmark measurement. Format v1 stores no per-tick snapshots beyond the initial and final projections; intermediate ticks are compared through commands, events and hashes.
- **Client.** A debug field, 22 capsule players, camera, keyboard/gamepad movement, sprint intent, pause, single-step and reset. The headless practice check drives the same controller and compares committed state with direct kernel advances. The optional content-backed practice mode uses validated authored packs. The calibration GLB is validated in a disposable Godot project.
- **Content.** A bounded manifest plus field and player resources, schema documents, stable diagnostics, an immutable resolved projection and a deterministic gameplay digest. The loader performs no script evaluation, network access, registry lookup or plugin loading.
- **Assets.** Original M0-A calibration geometry and a player proxy with editable Blender sources, reproducible export scripts and measured Godot import evidence. The proxy is not a production rig and is not staged into the client.
- **Verification.** Local Windows build, tests, CLI smoke, Godot smoke, practice parity, architecture and license gates pass at the documented baseline. Hosted CI, Linux Godot, desktop export packaging and cross-platform bitwise replay remain unverified.

These implemented pieces do not approve ADR-018 through ADR-021, resolve licensing decisions or accept the M0 gate; those remain founder decisions.

## M1 locomotion and character presentation

The Godot practice driver and CLI can select `m1-locomotion-v1` in the same `MatchRunner`. The backend uses validated player capabilities, field layout and fixed delta to integrate ground-plane movement. Its checkpoint format pins practice runoff and the new physical inputs. The client observes immutable committed pose pairs and chooses visual gait, playback and camera state outside the tick. [Movement contract and ownership](milestones/M1-movement-contract.md).

## M2 offline passing practice

`PassingDrill` composes the existing `MatchRunner` with one ball and a bounded practice roster. Receiver movement is submitted internally as typed movement intent and processed by M1 locomotion. Ball resolution runs after movement and shares the same atomic publication. Godot consumes the football pose and passing events through the same immutable snapshots used by headless replay. [Passing contract and ownership](milestones/M2-passing-contract.md).

## Internal extension boundaries

- The reference movement module consumes bounded intent and player capabilities. Future ball and contact modules consume authoritative inputs and return ordered facts or proposals. The kernel applies state transitions, and rules arbitrate legal outcomes. Keep replacement seams internal until an alternate backend has a testable consumer and versioned capability, state and replay contracts.
- Future intelligence reads a bounded, immutable prior-tick observation owned by the simulation and emits typed commands. Assignments and utility scoring precede optional learned policies. The full presentation snapshot is unsuitable as a competitive AI observation. Policy versioning, diagnostic traces and observation APIs belong to later slices.
- Interactive L0 and headless L1 use the same kernel with different pacing and consumers. L2 fidelity, Internet protocol and timing, dynamic plugins and persistent league state each require a later milestone and a separate gate.
- Loaded data is immutable for a run. A loader validates schema, units, ranges, references and paths, then resolves data to the types used at match construction. Gameplay content is pinned by version and digest. Gameplay and cosmetic content have separate ownership and compatibility requirements.
