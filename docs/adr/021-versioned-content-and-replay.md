# ADR-021 · Versioned content and replay

**Status:** Proposed for founder review under M0-02/03.

## Decision

Keep gameplay contract revision, resolved simulation configuration schema, pack schema/version and replay file format distinct. Resolve and validate content once before constructing a match. Use data-only schemas with stable content IDs, declared units and deterministic references. Record the resolved configuration, gameplay content SHA-256, explicit random seeds and versioned rules/backend/algorithm, build and environment identities. Freeze inputs for the run.

Record canonical applied intents and committed outcomes. Exact replay verifies a compatible initialized state, build and environment using versioned checkpoints and a canonical state hash. Snapshot interpolation and future visual-only replay can use projections, with their own compatibility rules. See [seed and replay requirements](../simulation-spec.md#seeds-replay-and-checkpoint-ownership).

## Alternatives and consequences

The offline M2 tape reconstructs the passing drill from a versioned scenario and resolved attributes. Each tick records applied external input and compares its committed state hash and ordered events. Internal receiver movement is recomputed deterministically. The M0 and M1 checkpoint formats remain supported. [M2 replay commands](../cli.md#m2-headless-passing).

Recomputing policies from seed alone is smaller on disk but makes forensic replay sensitive to policy changes and adds policy evaluation to playback. Recording all raw attempts captures transport diagnostics, but would couple resimulation to arrival and supersession. Applied-intent recordings isolate deterministic execution. They require a trusted replay path, an initialization/checkpoint codec and explicit policy random-state handling when stochastic AI lands. Cross-architecture bitwise equivalence is outside the initial replay gate.

A generic data/plugin loader would expand the attack surface before a movement fixture needs it. A small explicit gameplay manifest is sufficient for M0-08. Content parsing and replay codec work stay with their downstream owners. Renderer and Blender imports can evolve under art provenance and compatibility checks separately.
