# OpenGridiron architecture

M0-02 and M0-03 establish the architecture and version 1 movement contracts for founder review. The [master plan](MASTER_PLAN.md) remains the product roadmap. Its ratified ADR-001 through ADR-017 are elaborated by the [M0 decisions](adr/README.md). The [simulation specification](simulation-spec.md) defines tick behavior, the [coordinate ADR](adr/019-field-coordinates-and-time.md) defines space and time, and the [handoff](milestones/M0-handoff.md) assigns downstream work.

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
| `OpenGridiron.Contracts` | Contract owner. BCL-only typed values, shared input validation, read models and host capabilities. The project has no project or NuGet dependencies. |
| `OpenGridiron.Simulation` | Simulation owner directs the single writer. The host owns command admission, control bindings and scheduling. The kernel owns authoritative player state, outcomes, random streams and checkpoints. Movement, ball, contact, rules and intelligence can be internal namespaces as tickets require them. |
| `OpenGridiron.Cli` | CLI owner composes and drives the same authority in a headless process. Reads committed results and handles file I/O, diagnostics and exit codes. |
| `OpenGridiron.Client` | Presentation owner composes a local authority at the application entry point. Input maps to typed intent. Scene nodes consume snapshots and events, interpolate, and own camera, animation, audio and effects. |
| `OpenGridiron.Tests` | Ticket owners add scoped tests. Infrastructure owns shared tooling and the CI matrix. Independent reviewers verify gate evidence. |
| `content/` and future loader | Content owner validates versioned data before creating match inputs. M0 may put the loader under `Simulation/Content/`. The artist owns Blender source and exported art. |

The Apache-2.0 projects and tests are independently buildable from their own project entry points. Godot and the GPL client stay on the presentation side of the dependency boundary. Original documentation and art follow CC BY 4.0 and the provenance policy. See [license boundaries](../LICENSES/README.md) for release decisions still pending.

## Authority and controller ownership

One match has one authoritative writer for gameplay state, control assignments, rule state and deterministic random state. The host and kernel live in the same process and are driven from a serialized execution lane. Local Godot uses a fixed-step driver and headless CLI can advance ticks as fast as it can drain them. A future dedicated server composes the same authority with a transport adapter. All three share command timing and execution semantics.

The composition root holds `IMatchRunner`. Input and state consumers depend on `IMatchHost` and immutable committed results. Registration assigns each input source a `ControllerId`; an explicit binding authorizes movement of a `PlayerId`. Humans, bounded AI policies and future remote players all submit movement intent through authority-controlled bindings. A future transport binds the authenticated session to the submitting controller before passing along an envelope. The C# interface expresses capabilities for trusted in-process code. A transport or host boundary is required for untrusted callers.

M0-04 implements both capabilities with `OpenGridiron.Simulation.Kernel.MatchRunner`. Its live and replay entry points share one commit path. The current drill uses fixed controller bindings, orders movement by entity ID and publishes immutable projections in player ID order. The composition root owns pacing, reset by replacement and replay checkpoint cadence. See the [kernel handoff](milestones/M0-04-kernel.md) for entry points and measured costs.

Scene nodes render the pose in the latest snapshots and may interpolate between two committed ticks. They send field-relative movement from keyboard or gamepad input. They derive neither player positions for the kernel nor gameplay outcomes from Godot/Jolt. Visual root motion, IK and ragdolls act on the presentation subtree. Committed events drive HUD, audio and later broadcast, and finalized summaries can eventually be consumed by a league module.

## Internal extension boundaries

- The reference movement module consumes bounded intent and player capabilities. Future ball and contact modules consume authoritative inputs and return ordered facts or proposals. The kernel applies state transitions, and rules arbitrate legal outcomes. Keep replacement seams internal until an alternate backend has a testable consumer and versioned capability, state and replay contracts.
- Future intelligence reads a bounded, immutable prior-tick observation owned by the simulation and emits typed commands. Assignments and utility scoring precede optional learned policies. The full presentation snapshot is unsuitable as a competitive AI observation. Policy versioning, diagnostic traces and observation APIs belong to later slices.
- Interactive L0 and headless L1 use the same kernel with different pacing and consumers. L2 fidelity, Internet protocol and timing, dynamic plugins and persistent league state each require a later milestone and a separate gate.
- Loaded data is immutable for a run. A loader validates schema, units, ranges, references and paths, then resolves data to the types used at match construction. Gameplay content is pinned by version and digest. Gameplay and cosmetic content have separate ownership and compatibility requirements.
