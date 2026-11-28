# ADR-021 · Versioned content and replay

**Status:** Proposed for founder review under M0-02/03.

## Decision

Keep gameplay contract revision, resolved simulation configuration schema, pack schema/version and replay file format distinct. Resolve and validate content once before constructing a match. Use data-only schemas with stable content IDs, declared units and deterministic references. Record the resolved configuration, gameplay content SHA-256, explicit random seeds and versioned rules/backend/algorithm, build and environment identities. Freeze inputs for the run.

Record canonical applied intents and committed outcomes. Exact replay verifies a compatible initialized state, build and environment using versioned checkpoints and a canonical state hash. Snapshot interpolation and future visual-only replay can use projections, with their own compatibility rules. See [seed and replay requirements](../simulation-spec.md#seeds-replay-and-checkpoint-ownership).

### Authored motion (#18)

Authored pre-snap motion is additive schema-v1 data (`PlayDefinition.Motion`). It participates in the playbook
digest but is committed to the execution alignment before the play runner is built: the frozen `PlayOptions`
carries the destination alignment and no pending motion. Replay identity therefore covers the alignment the
play actually executes from, while the authored digest still distinguishes a shift from a legal motion at the
snap. Documents without motion serialize and hash exactly as before. The manual motion command's accepted
destination is part of the re-prepared play identity and the exhibition state hash, so twin runs with the same
command stream compare equal.

### Offensive play mirror (#11)

An accepted `FlipOffensePlay` command commits a mirrored `PlayDefinition` before the snap. The authority always
mirrors the raw authored playbook entry, then applies any accepted manual motion, so rebuilding an audible, strength
flip or pre-snap command stream cannot double-mirror. The committed definition is published as
`ExhibitionSnapshot.OffenseFlip.CommittedPlay` and participates in the exhibition state hash through the snapshot.
Only the lateral component of slot alignments, assignment landmarks and authored motion changes; identities,
eligibility, assignment kinds, routes, targets and depths do not. A late, duplicate, malformed, defensive or AI
flip is rejected before the queued command is applied, leaving the selected play and committed alignment unchanged.

## Alternatives and consequences

The offline M2 tape reconstructs the passing drill from a versioned scenario and resolved attributes. Each tick records applied external input and compares its committed state hash and ordered events. Internal receiver movement is recomputed deterministically. The M0 and M1 checkpoint formats remain supported. [M2 replay commands](../cli.md#m2-headless-passing).

Recomputing policies from seed alone is smaller on disk but makes forensic replay sensitive to policy changes and adds policy evaluation to playback. Recording all raw attempts captures transport diagnostics, but would couple resimulation to arrival and supersession. Applied-intent recordings isolate deterministic execution. They require a trusted replay path, an initialization/checkpoint codec and explicit policy random-state handling when stochastic AI lands. Cross-architecture bitwise equivalence is outside the initial replay gate.

A generic data/plugin loader would expand the attack surface before a movement fixture needs it. A small explicit gameplay manifest is sufficient for M0-08. Content parsing and replay codec work stay with their downstream owners. Renderer and Blender imports can evolve under art provenance and compatibility checks separately.
