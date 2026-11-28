# ADR-020 · Typed movement and immutable commits

**Status:** Proposed for founder review under M0-03.

## Decision

Version 1 uses positive scoped identities, one field-relative move with an optional sprint flag, a tick-addressed command envelope and a two-stage validation path. A player has one controlling binding at execution. The newest admitted input per controller, player and tick replaces earlier intent in that slot. A missed tick uses zero intent. Events use a tick and contiguous ordinal, and the movement event means the intent was applied.

The host publishes immutable read projections owned independently of mutable simulation state. A commit has a snapshot, ordered events and normalized applied commands for replay. Get-only values and immutable copies of collections provide durable ownership and allow consumers to retain an old result. No consumer receives a mutable entity or an internal state buffer.

### Additive pre-snap motion command (#18)

`ExhibitionCommandKind.ManualMotion` is the first additive game-level command since the exhibition command set was frozen. It carries only `MotionSlot` and `MotionAlignmentMeters`; the command kind implies motion at the snap. `IsWellFormed` rejects the new fields on every other command and requires both on `ManualMotion`. Admission additionally requires the human-controlled offense, the PreSnap phase, a prepared play, an eligible receiver/tight end/back and the shared play-contract motion rules, and it admits at most one motion per snap. An accepted request re-prepares the play from the committed destination, which is the same deterministic rebuild path used by a defensive strength flip. An audible drops the motion and restarts alignment from the new call, but it does not reopen the one-motion allowance for that snap. No player command or ball/contact payload semantics change.

### Additive defender reposition command (#23)

`ExhibitionCommandKind.RepositionDefender` carries only `DefenderPlayerId` and `DefenderAlignmentMeters`. `IsWellFormed` rejects those fields on every other command and requires both on `RepositionDefender`. The identity is the play-local defensive player (the defensive roster starts after the eleven offensive slots), and the alignment is a play-frame point. Admission requires the human-controlled defense, the PreSnap phase, a prepared scrimmage play, a listed defensive lineman, linebacker or defensive back, and at most one adjustment per snap. Validation rejects a player on the offense, an undefined identity, nonfinite or out-of-field geometry, a target inside the neutral zone, a no-op or over-12 m move, and a target within 0.9 m of any offensive alignment before any state change.

The override is `PlayOptions.DefenderAlignmentOverride`, a single optional record applied after the resolved defensive strength alignment and before the runner is built. Applying after strength alignment makes the requested play-frame point exact even when the front is mirrored, while assignments, man targets, zone landmarks and depths stay authored. The committed roster therefore drives coverage leverage and the existing snap checker; no rendering or client position contributes to the decision. The override participates in the content digest only when present, so legacy play options and replay identities are unchanged.

A reposition is a one-shot adjustment to the rebuild that commits it. `PreparePlay` consumes the override, so any later rebuild - an offensive audible or accepted motion, a defensive strength call, or a new offensive or defensive call - starts that defender from the called alignment. The one-per-snap allowance is not reopened. Twin command streams produce identical state hashes because the rebuild uses only validated command payloads, the frozen play pair, the existing strength resolution and the deterministic seeded play identity.

## Alternatives and consequences

The offline M2 passing drill extends the existing envelope with an optional typed ball action. A scheduled move and ball intent still share one player, sequence and executing tick. Legacy movement snapshots omit the passing projection. [M2 contract](../milestones/M2-passing-contract.md).

An opcode and untyped payload would be compact but shift validation and shape errors to consumers. A large command hierarchy would freeze speculative actions. A typed movement payload is sufficient now and can be versioned into a discriminated command family when another action has a concrete ticket. A hold-last-input rule would help a lossy transport but make missing input drive movement indefinitely unless a timeout were designed. One-tick intent makes input omissions and replay trace interpretation explicit. Inputs must be refreshed by the driver when a direction is held.

Borrowed mutable buffers would reduce allocations and require lifetime rules across interpolation, replay and recording. Immutable collections avoid lifetime coupling and add per-commit allocation and validation costs. Profile those costs at the movement drill and keep the ownership semantics if the representation changes.
