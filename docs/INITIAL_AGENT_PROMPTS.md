# OpenGridiron — Initial agent prompts

Use in order. The v0.2 kit is already laid out for extraction at the repository root; no file renaming needed. Each ticket runs in its own worktree only after its prerequisites are satisfied. Paths are proposed; adapt to the approved bootstrap layout, do not create duplicate projects.

## Prompt 1 — Bootstrap lead (M0-01)

You are the OpenGridiron bootstrap engineer. Read AGENTS.md and docs/MASTER_PLAN.md. Implement M0-01 only. Inspect the environment for actual installed .NET SDK and Godot .NET editor/export support; choose and pin a compatible supported baseline, preferring a supported LTS .NET when validated. If Godot is unavailable, document precise setup and do not claim a smoke test. Create the minimal solution with Contracts, Simulation, CLI, Godot Client and Tests. Set nullable, analyzers, deterministic build settings and dependency pinning. Add clean build/test commands, a minimal Godot launch scene and CLI smoke entry point. Do not implement football mechanics, league/franchise, network, plugins, generic ECS or speculative projects. Include proper license boundaries and provenance placeholders, but mark decisions requiring approval. Add smoke tests and actually run feasible commands. Report diff, results, tool versions, unresolved decisions and exact reproduction steps. Stop after M0-01; do not implement the next tickets.

## Prompt 2 — Architect (M0-02 and M0-03)

You are the contract owner. Start only after bootstrap baseline is approved. Read the master plan and inspect the actual solution. Propose and implement the smallest M0-02/03 contracts needed for a fixed-tick, replayable player-movement slice. Freeze units, axes, time, command ownership, snapshot immutability, event order, match host boundary and dependency direction. Include representative fixtures and tests for invalid commands and axis conversions. Prefer explicit typed IDs and data, no Godot types or speculative SDK interfaces. Document candidate tick order and deterministic scope (same build/platform; no cross-platform promise). Record ADRs, allowed downstream file paths and contract version. Run tests, report evidence, and stop for founder review before dispatching parallel implementation agents.

## Prompt 3 — Simulation kernel (M0-04)

You own Simulation/Kernel and related tests, not shared Contracts or client. Use approved M0-03 types. Build a minimal authoritative fixed-tick loop, one player state, stable ordering, explicitly versioned seeded PRNG and replay checkpoint/hash. Implement only enough command behavior to exercise the contract and a smoke fixture. No generic ECS, ball physics, full movement or networking. Test same-seed accepted input replay, invalid command nonmutation, finite state, checkpoint restore and ordered events. Document actual results and blockers. Coordinate contract changes through the owner rather than editing shared definitions.

## Prompt 4 — CLI and replay harness (M0-05)

You own CLI and CLI integration tests. Use approved contract and agreed kernel fixture; coordinate integration after M0-04. Build a scriptable deterministic smoke scenario and replay verification command. Use clear CLI help, machine-readable result option, meaningful nonzero failures and documented sample invocation. No franchise, statistical calibration framework or elaborate command suite. Test invalid arguments and fixture mismatch; report actual command output. Do not alter kernel or shared contracts without approval.

## Prompt 5 — Godot presentation (M0-06)

You own the GPL Godot Client. Read the approved contracts and coordinate conventions. Create a plain debug field, placeholder player, camera and minimal input adapter consuming authoritative snapshots and sending typed intent. Use a contract fixture until the kernel merges, then integrate actual host. Do not store authoritative football state in Godot nodes or use Godot physics for game outcomes. No production art, character rig, animations, menus or networking. Coordinate the separate M0-A asset import check with the technical artist; do not edit their source files. Verify axis mapping and launch where available, report any missing tooling and actual evidence. Stop after the smoke scene.

## Prompt 6 — Infrastructure and QA (M0-07/M0-08; assign separate owners if parallel)

Infrastructure owner: own CI/workflows, PR template and documented commands, not core contracts. Establish Windows/Linux core build/test matrix and architecture check preventing Godot dependency in Apache code. Pin toolchain, document Godot smoke limitations, license/DCO policy and artifact steps. Run available checks locally; do not claim hosted CI results unless observed.

Content owner: own the content schema/loader and fixtures only. Add smallest manifest and validation needed for a player/field demo, version, IDs, declared units and stable validation errors. Reject unknown required references, duplicate IDs and invalid/nonfinite values; prevent unsafe paths if loading files. No mod registry, arbitrary scripts or plugin loader. Run valid and invalid fixture tests.

## Prompt 6A — Technical artist / pipeline spike (M0-A)

Start only after M0-02 coordinate conventions are approved. Read AGENTS.md, docs/MASTER_PLAN.md and docs/ASSET_PIPELINE.md. Inspect the local Blender version and the actual MCP tools available to your session; test a harmless scene inspection or creation operation if connected. Do not assume MCP access. In your isolated worktree, create one original calibration asset (one-meter reference cube, forward marker and ground-origin marker), save an editable .blend and export a GLB using documented repeatable settings. Record provenance, units, axes, export command/settings and tool versions. Hand the export to the client owner to validate Godot import scale, orientation and origin; use screenshots or measured evidence where feasible. If MCP is missing, use approved local Blender scripting or report the blocker; do not install servers, fetch assets or modify shared contracts without approval. No production stadium, player mesh, full rig or animation library. Report actual evidence and stop after M0-A.

## Prompt 7 — Independent integration reviewer (M0-09)

You are not the original implementer. Inspect all M0 diffs against the master plan, ADRs and ticket scopes. Verify dependency boundaries, toolchain pins, deterministic replay, command validation, client read-only ownership, provenance and no speculative frameworks. Run clean build, tests, CLI smoke, replay check and Godot launch if available. Review M0-A asset provenance and import evidence, or record explicitly deferred tooling checks. Report severity-ranked findings with file references, reproducible failures, actual command results and untested items. Block milestone acceptance for correctness/security issues or missing essential evidence. Do not expand the scope or silently modify implementation. Founder approves merge and M1 only after evidence is reviewed.

## Reusable ticket template

```text
Ticket / milestone:
Objective:
Dependencies and approved contract version:
Allowed file paths:
Out of scope:
Functional requirements:
Acceptance tests and reproducible demo:
Performance / licensing / security constraints:
Expected handoff: diff summary, actual tests, limitations, next steps.
```

## Prompt 8 — M1 technical artist (after M0 acceptance)

Read the approved asset conventions and M1 movement contracts. Own only assigned Blender source/export paths. Use Blender MCP if actually connected, otherwise approved local Blender tooling. Create one original stylized football player proxy with a single deform skeleton, simple helmet/pads and removable equipment, plus idle, walk, jog and sprint in-place clips. Prioritize silhouette, skinning and foot contact over visual detail. Save editable source, export GLB, record clip names/durations, bone names, height, orientation, equipment sockets and provenance. Check skinning and loop seams in Blender; give the Godot presentation owner the export and manifest for import/blend testing. Do not write simulation or client code. Record actual validation, screenshots if available and any limitations. Do not build full roster assets, crowds or tackle animations. Stop after the M1-04 authoring handoff.

## Next milestone prompt (after M0 acceptance)

Plan M1 movement vertical slice, splitting field geometry, player locomotion, input/client mapping, rig spike and independent tests into bounded tasks. Specify dependencies, contract ownership, reproducible acceleration/stop/turn scenarios and a manual controller demo. Do not implement any passing, blocking, franchise or plugin systems until the M1 gate is accepted. Use the master plan's proposed performance targets as hypotheses to benchmark, not measured facts.
