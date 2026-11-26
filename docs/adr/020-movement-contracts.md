# ADR-020 · Typed movement and immutable commits

**Status:** Proposed for founder review under M0-03.

## Decision

Version 1 uses positive scoped identities, one field-relative move with an optional sprint flag, a tick-addressed command envelope and a two-stage validation path. A player has one controlling binding at execution. The newest admitted input per controller, player and tick replaces earlier intent in that slot. A missed tick uses zero intent. Events use a tick and contiguous ordinal, and the movement event means the intent was applied.

The host publishes immutable read projections owned independently of mutable simulation state. A commit has a snapshot, ordered events and normalized applied commands for replay. Get-only values and immutable copies of collections provide durable ownership and allow consumers to retain an old result. No consumer receives a mutable entity or an internal state buffer.

## Alternatives and consequences

The offline M2 passing drill extends the existing envelope with an optional typed ball action. A scheduled move and ball intent still share one player, sequence and executing tick. Legacy movement snapshots omit the passing projection. [M2 contract](../milestones/M2-passing-contract.md).

An opcode and untyped payload would be compact but shift validation and shape errors to consumers. A large command hierarchy would freeze speculative actions. A typed movement payload is sufficient now and can be versioned into a discriminated command family when another action has a concrete ticket. A hold-last-input rule would help a lossy transport but make missing input drive movement indefinitely unless a timeout were designed. One-tick intent makes input omissions and replay trace interpretation explicit. Inputs must be refreshed by the driver when a direction is held.

Borrowed mutable buffers would reduce allocations and require lifetime rules across interpolation, replay and recording. Immutable collections avoid lifetime coupling and add per-commit allocation and validation costs. Profile those costs at the movement drill and keep the ownership semantics if the representation changes.
