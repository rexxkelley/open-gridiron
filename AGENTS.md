# OpenGridiron agent instructions

Read `docs/MASTER_PLAN.md`, relevant ADRs and the active ticket before editing. The project is a Godot C# presentation client backed by an authoritative, standalone .NET football simulation. The first goal is enjoyable 11v11 practice, followed by full exhibition games. Long-term extensibility is not permission to implement speculative systems.

## Non-negotiable boundaries

- Core, contracts and server must not depend on Godot or the GPL client. Maintain license boundaries: Apache-2.0 simulation/SDK, GPLv3 official client, CC BY 4.0 original art/docs, exceptions documented. No unlicensed assets, copied game code or unauthorized official branding.
- Single authoritative writer; renderer and network clients submit typed intents and consume snapshots/events. No visual physics deciding catches, tackles or scores. No AI directly mutating world state.
- Fixed tick and explicit seeded random streams; stable order and tie breaks. No wall clock, unbounded I/O, async mutation or nondeterministic iteration inside simulation step. Internal SI units, coordinate conventions in ADRs.
- Validate all external data/commands. No arbitrary script evaluation, untrusted native plugin execution, hidden external calls or mandatory AI services.
- Keep main playable. Only add abstractions needed by current vertical slice or approved contract. No empty speculative projects, mass reformatting or sweeping refactors.

## Blender and asset work

- Read `docs/ASSET_PIPELINE.md` before authoring or importing assets. MCP is optional authoring tooling, never a runtime dependency. Verify actual MCP capabilities; do not claim tool access, visual inspection or export/import success without evidence.
- Technical artist owns `content/assets/source/`, `content/assets/export/` and assigned provenance entries. Presentation engineer owns Godot import and animation runtime. Coordinate shared rig and axis changes with the contract owner.
- Use original or verified-license assets only. Preserve `.blend` sources, relative dependencies and reproducible exports; record provenance and attribution. Never silently download external models, textures or scripts or run unreviewed generated scripts outside the ticket scope.
- Animation follows authoritative state; visual root motion, IK and ragdolls never write gameplay state. Keep the capsule fallback functional.

## Work protocol

1. State ticket ID, scope, dependencies, paths and acceptance tests. If conflict or missing contract, report it rather than silently inventing a shared interface.
2. Work on a dedicated Git branch/worktree. Edit only owned paths. Contract changes require explicit owner approval. Do not merge main or publish releases unless explicitly authorized.
3. Add focused unit/scenario/invariant tests; preserve existing behavior outside task. For hot paths report measured performance or explain why unavailable. Do not weaken tests to make a change pass.
4. Run relevant build, tests and demo commands, reporting actual output and failures. If Godot or a runtime is unavailable, state it; never report a test as passed without executing it.
5. Update docs, fixtures, license provenance and ADRs if relevant. No package addition without justification and license review.
6. Submit a compact handoff: summary, files changed, tests executed/results, acceptance evidence, known limitations, compatibility impact and proposed next ticket. Reviewer independently checks the diff and tests.

## Review checklist

- Does the change meet the ticket rather than expand scope?
- Is state ownership correct, with no rendering-to-simulation mutation?
- Are commands/inputs validated and snapshots safe from external mutation?
- Is behavior reproducible on the declared build? Are events ordered and rules consistent?
- Is the football behavior credible and testable? Are edge cases covered?
- Are dependencies/licensing and performance acceptable? Are tests actually run?
- Is there an executable demo or reproducible fixture that demonstrates the feature?

When in doubt, choose the smaller working implementation and record the tradeoff. Do not create future functionality merely to use available tokens.
