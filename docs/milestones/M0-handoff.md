# M0 implementation handoff

M0-01 bootstrap is the starting point. Review ADR-018 through ADR-021 and [Contracts v1](../shared-contracts.md) before dispatch. A work package owns only its listed paths. Propose shared API changes to the contract owner and pause dependent integration if the contract changes. The M0-03 committed tick JSON is a read-only fixture for adapter and codec development. It is independent of the runtime replay fixture.

## Status at documentation baseline

This table records the integrated state at `89acdfb`. It is not the M0-09
acceptance report and does not replace founder approval.

| Ticket | State | Evidence and remaining gap |
|---|---|---|
| M0-01 | Complete | Solution, pins, scripts, CLI and Godot smoke entry points are present and build locally. |
| M0-02/03 | Implemented; ADRs proposed | Contracts v1, coordinate and time conventions, dependency tests and fixtures exist. ADR-018 through ADR-021 still need founder approval. |
| M0-04 | Integrated | `MatchRunner`, seeded streams, checkpoints, hash fixtures and endurance/benchmark evidence are present. The drill remains a placeholder movement slice. |
| M0-05 | Integrated | `simulate`, `record`, `replay`, `verify`, `inspect` and `benchmark` are implemented; the checked-in fixture records and verifies with the pinned hash. Replay has no visual UI. |
| M0-06 | Integrated | The Godot practice scene renders the real authority, and `--practice-check` compares split frames with direct kernel advances. Capsules only; no content loading or production animation. |
| M0-07 | Implemented locally | Workflows, scripts, locks, architecture and license gates exist. Hosted GitHub runners have not executed the workflows. |
| M0-08 | Implemented as a library | The loader and base pack validate, resolve and hash content, and initialize the kernel in tests. The CLI/client composition is not wired yet. |
| M0-A | Evidence recorded | Original Blender sources, GLB exports, provenance and disposable Godot import checks exist. No production art or client staging. |
| M0-09 | In progress | Documentation consistency and independent combined verification are being prepared. The final report, gate acceptance and M1 handoff are lead/founder-owned. |

## M0-04 · Simulation kernel

The [M0-04 kernel handoff](M0-04-kernel.md) records the implemented entry points, replay fixture, measurement results and instructions for CLI and client integration.

- **Prerequisites and contracts** — Approved M0-02/03. Use `IMatchRunner`, `IMatchHost`, `SimulationConfiguration`, `PlayerPhysicalProperties`, `CommandValidation`, `StepResult`, `DeterministicSeeds` and `ReplayMetadata`.
- **Owned paths** — `src/OpenGridiron.Simulation/Kernel/**`, `tests/OpenGridiron.Tests/Kernel/**`. Publish construction and replay entry points from the kernel and record their use with the fixture handoff.
- **Responsibilities** — Initialize a deterministic one-player drill with an explicit binding and tick-zero snapshot. Implement serialized admission, bounded scheduling, trivial finite player advancement to exercise movement, ordered commits, a versioned seeded PRNG and restorable checkpoints with canonical hashes. The fixture specifies init inputs, positive and rejected submissions, expected event and tick outcomes, checkpoint and hash. Provide an applied-intent replay path to M0-05.
- **Prohibited changes** — Shared Contracts, Godot, CLI and content loader edits. Full M1 locomotion, ball, AI, collision, networking and generic framework work.
- **Acceptance** — Run the same fixture twice in one build/environment and compare canonical checkpoint hashes and ordered events. Check a different PRNG seed changes its known output stream. Restore a checkpoint and compare the suffix. Compare runs with and without rejected inputs, verify identical committed outputs, and test supersession, finite state and empty-tick progression. Include an out-of-order target-tick case for replay.

## M0-05 · Headless CLI and replay harness

- **Prerequisites and contracts** — Approved M0-03 for CLI and recording format design. Integrate and accept against M0-04's initialized match, checkpoint codec and applied-intent replay path. Consume `IMatchRunner`, `ReplayMetadata`, `StepResult` and structured events.
- **Owned paths** — `src/OpenGridiron.Cli/**`, `tests/OpenGridiron.Tests/Cli/**`. Keep checked-in CLI replay examples or inputs under `tests/OpenGridiron.Tests/Cli/Fixtures/**`.
- **Responsibilities** — Provide a scriptable seeded smoke drill and a replay verifier, version the recording format, enforce input bounds and metadata compatibility, and document sample invocations. Preserve the bootstrap `--smoke` entry point and expose an optional machine-readable result.
- **Prohibited changes** — Shared types, kernel or client changes. Network services, franchise, calibration and general replay UI.
- **Acceptance** — A seed-42 fixture records and verifies with exit zero and a reported matching hash. Two equal runs report the same committed output. An altered expected hash, incompatible header, malformed recording and invalid argument each fail nonzero with diagnostic output. Existing `--smoke` still exits zero with its marker.

## M0-06 · Godot presentation adapter

- **Prerequisites and contracts** — Approved M0-02 coordinates and M0-03. Start against a contract fixture. Integrate and accept against the real M0-04 host. Use `IMatchHost` for scene input and snapshots, `IMatchRunner` only at composition/pacing, `FieldCoordinates` and the configuration field.
- **Owned paths** — `src/OpenGridiron.Client/**`, including local scene/adapter checks. Coordinate import evidence with M0-A without editing its Blender source or export paths.
- **Responsibilities** — Build a debug field, capsule, camera and basic input loop. Derive geometry and scale from configuration, feed typed tick-addressed movement to the host and render the resulting pose. Limit catch-up work in the driver and retain the bootstrap smoke entry as a regression check.
- **Prohibited changes** — Shared contracts, kernel, CLI and art source edits. Godot-authoritative gameplay, production rig/animations, menus and networking.
- **Acceptance** — Headless launch prints its expected marker. Verify origin and both goal/end lines against the field-axis reference. Drive one input through the real authority, show a capsule moving to the mapped snapshot position, and demonstrate attempted invalid input cannot move it. Run an identical accepted-input scenario under different presentation pacing and compare committed core state.

## M0-07 · Infrastructure and quality gates

- **Prerequisites and contracts** — M0-01. Can start independently. Enforce the approved project graph and run Contracts v1 tests once available.
- **Owned paths** — `.github/workflows/**`, `.github/PULL_REQUEST_TEMPLATE.md`, `scripts/**`, `CONTRIBUTING.md`, `docs/TOOLCHAIN.md`, and shared build/dependency configuration or test project fixture wiring only as needed. Coordinate shared project settings and license policy with the founder and contract owner.
- **Responsibilities** — Pin the tested SDK/toolchain, establish Windows/Linux headless core jobs, use locked dependencies for CI, document dependency/license and DCO review and make the build/test/smoke commands reproducible. State the conditions for running the Godot smoke and collecting artifacts.
- **Prohibited changes** — Runtime behavior, shared API, gameplay and asset fixtures, and weakened acceptance thresholds. Pending founder license decisions stay with the founder.
- **Acceptance** — Show actual results from clean Windows and Linux core build/test jobs and an architecture gate. Run the CLI smoke on both. A deliberately bad dependency edge trips the gate. Record where Godot has actually launched and where its toolchain remains unavailable.

## M0-08 · Content validation

- **Prerequisites and contracts** — Approved M0-03. Resolve inputs to `SimulationConfiguration`, `FieldDimensions` and `PlayerPhysicalProperties`. Supply versioned rules and gameplay digest for `ReplayMetadata`.
- **Owned paths** — `src/OpenGridiron.Simulation/Content/**`, `content/base/**`, `content/schemas/**`, `tests/OpenGridiron.Tests/Content/**` and `docs/content-spec.md`. Keep independent of the kernel path.
- **Responsibilities** — Validate a versioned manifest and smallest fictional player/field pack. Bound data and path handling, resolve IDs, declare units and produce an immutable match input projection and stable digest. Coordinate M0-04 consumption of the validated values at integration.
- **Prohibited changes** — Shared API, kernel, Godot, CLI and asset directories. Registry, script or native plugin execution and generalized playbooks.
- **Acceptance** — Load the same valid fixture twice with identical resolved inputs and digest. Reject duplicate IDs, unresolved references, unsupported schema, incompatible units, structurally invalid or nonfinite measurements, and traversal paths with stable diagnostics. No partial pack is published on failure.

## M0-A · Blender MCP asset pipeline spike

- **Prerequisites and contracts** — Approved ADR-019, [asset pipeline](../ASSET_PIPELINE.md) and a dedicated authoring session. M0-03 and the kernel are independent of this spike.
- **Owned paths** — `content/assets/source/**`, `content/assets/export/**`, assigned entries in `LICENSES/PROVENANCE.md` and `docs/milestones/M0-A-evidence.md`. Godot import and staging belong to the M0-06 owner.
- **Responsibilities** — Verify available local Blender/MCP capabilities with a harmless action if connected. Create an original calibration asset only. Save editable source, export GLB with reproducible settings and provide origin, scale and direction marks. Record tool versions, settings and provenance.
- **Prohibited changes** — Gameplay contracts or Godot runtime, external asset downloads, production models and rigs, and MCP as a runtime requirement.
- **Acceptance** — Demonstrate one-meter dimensions, ground origin and forward/left markers in authoring, exported GLB and Godot import. Attach measurements or observable evidence and exact tool/settings. If a tool is missing, record the blocker and any manual/scripted evidence. A deferred art check leaves the capsule available.

## Integration order

The original dispatch order was:

1. M0-07 could proceed from M0-01. The founder reviews M0-02/03. M0-A could start once ADR-019 is approved.
2. M0-04, M0-05, M0-06 and M0-08 branch from the approved contract baseline and develop on separate paths. M0-05 and M0-06 use checked-in fixtures until M0-04 publishes the construction/tick entry point. M0-08 validates content independently and agrees with M0-04 on initialization inputs.
3. Integrate M0-04 before accepting the real CLI and presentation flows. Validate the M0-A import with the client owner. Route all contract changes through one owner.
4. M0-09 independently checks the integrated evidence for M0-04 through M0-08, reviews M0-A evidence and runs the combined gate. The founder approves the gate before M1.

At `89acdfb`, steps 1 through 3 are integrated in one branch, but the founder
review of ADR-018 through ADR-021 and the M0-09 independent gate remain open. Do
not describe integration as founder acceptance.

## Confirmed integration entry points

These commands were run locally against `89acdfb`; see
[TOOLCHAIN.md](../TOOLCHAIN.md) for observed counts and environment limits.

```powershell
dotnet restore OpenGridiron.sln --locked-mode
.\scripts\test.ps1 -Configuration Release -NoRestore -SkipGodotSmoke
.\scripts\test.ps1 -Configuration Release -NoRestore
.\scripts\verify-architecture.ps1
.\scripts\check-licenses.ps1
dotnet format OpenGridiron.sln --verify-no-changes --no-restore

$godot = 'C:/Program Files/Godot 4/Godot_v4.7.2-stable_mono_win64_console.exe'
& $godot --headless --path src/OpenGridiron.Client -- --practice-check
```

The CLI fixture commands and expected hash are in [cli.md](../cli.md). The
content pack is covered by the xUnit content tests; the CLI and client do not
load it yet. The M0-09 reviewer should still rerun the combined sequence
independently and record the actual output.

## Deferred or unverified at this baseline

- Founder approval of ADR-018 through ADR-021 and all licensing decisions.
- Hosted CI on `ubuntu-latest`/`windows-latest`; only local Windows and WSL runs exist.
- Linux Godot and desktop export packaging; the export-template directory is empty.
- Content-loader composition into the CLI/client, content overrides and runtime mods.
- Football mechanics beyond the movement drill: ball, contact, rules, AI, special teams, networking and franchise.
- Cross-platform bitwise replay. Compare normalized projections and event order when native identities differ.
