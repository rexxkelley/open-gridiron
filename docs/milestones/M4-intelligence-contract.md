# M4 play intelligence contract and ownership

Use the fixed M3 integration at `dbd5b7e` (`integration/m3-contact`, 719/719 Release tests, gate
`OPENGRIDIRON_CONTACT_OK`). M4 delivers the milestone gate in `MASTER_PLAN.md` §M4: one complete legal 11v11
play with every position executing a visible assignment, no omniscient defensive interception or hardcoded
outcome, and meaningful quarterback read variation between coverage shells.

| Package | Owner | Paths and gate |
|---|---|---|
| M4-01 playbook schema | DeepSeek delegate | `Simulation/Intelligence/PlaybookLoader.cs`, `content/base/plays/*.json` fixtures, `tests/IntelligencePlaybook/`. Versioned JSON load, semantic validation, deterministic digest. |
| M4-02 offense policy | DeepSeek delegate | `Simulation/Intelligence/OffensePolicy.cs`, `tests/IntelligenceOffense/`. Dropback, route running, protection, QB read + throw decision, check-release. |
| M4-03 defense policy | DeepSeek delegate | `Simulation/Intelligence/DefensePolicy.cs`, `tests/IntelligenceDefense/`. Man/Cover2/Cover3 execution, rush lanes, pursuit. |
| M4-04 assignments integration | Master | Contracts (`IntelligenceContracts.cs`), `Simulation/Intelligence/PlayRuntime.cs`, `PlayDrill.cs`, kernel wiring, CLI `play`/play-verify. |
| M4-05 independent scenarios | DeepSeek delegate | `tests/IntelligenceScenarios/`, `docs/milestones/M4-measurements.md`. Full-play scenarios, read-variation proof, assignment coverage, replay, film trace fixtures. |
| M4-06 film overlay | DeepSeek delegate (presentation) | Client film overlay consuming `IntelligenceSnapshot`; no authority. |
| M4-07 gate and report | Master | `scripts/test-play.ps1`, completion report, tuning. |

Delegates use the frozen contracts below; master owns shared contracts, kernel ordering and state ownership.
Tests have friend access to internal simulation helpers.

## Play model

A play joins one offensive and one defensive `PlayDefinition` (Contracts/IntelligenceContracts.cs): aligned
slots (`AlignmentMeters` relative to the line of scrimmage at x=0, offense attacks +X, 1 m = 1 SI unit), one
`PlayAssignment` per slot (`PassRoute` with an M2 `RouteKind`; `PassProtect`, `RunBlock`, `Rush`, `ManCover`
with target slot, `ZoneCover` with a zone center, `Carry`, `CheckRelease`, `Pursue`, `Contain`). The M4 baseline
is 11v11: slots 0-10 offense (team 1), 11-21 defense (team 2), QB at slot 0, ball possessed by the QB at tick
zero (practice start at the snap moment). Roster slot = player ID - 1 throughout.

## Tick ordering (inside the existing kernel step)

1. Command collection/validation and policy scheduling. The `PlayRuntime` plans every participant's intent from
   the prior committed snapshot before locomotion: offensive assignments, then defensive assignments in ascending
   player ID. The quarterback's ball decision (throw/check-down/scramble) is computed inside the same evaluation.
2. Locomotion proposals in entity order (M1).
3. Contact pipeline (M3 `ContactRuntime.Advance`): collision detection, engagements, tackles, passive separation,
   movement finalization.
4. Ball advancement (M2 football physics, possessions, contested catches, fumbles and recovery) driven by the
   policy's ball action.
5. Termination and events: down/out/catch/sack/escape; one rep end.
6. Immutable snapshot includes players, ball passing projection, contact projection and the intelligence
   projection (`IntelligenceSnapshot`: one assignment + decision trace row per participant).

## Bounded perception

Policies read only the committed snapshot: positions, velocities, headings, ball ownership and phase. They may
NOT read the opposing `PlayDefinition`, assignments, seeds, or internal state. The quarterback's read is a
utility computation over visible geometry: receiver separation from the nearest defender (planar distance),
route depth, pressure distance (nearest rusher to the QB), and receiver eligibility. Ties resolve by slot order.
Defenders react to receiver positions with a documented reaction lag; they never mirror the offense's route
assignment. No artificial speed boosts; all movement goes through locomotion intents.

## Frozen policy API

```csharp
namespace OpenGridiron.Simulation.Intelligence;

internal readonly record struct PlayIntent(MoveIntent Move, ContactIntent Contact, BallIntent Ball = default);

internal static class OffensePolicy
{
    // One non-quarterback offensive participant.
    public static PlayIntent Plan(PlayAssignment assignment, PlaySlot slot, MatchSnapshot previous,
        int playerSlot, int tick);
    // The quarterback: dropback/read movement plus the throw decision when ready.
    public static PlayIntent PlanQuarterback(PlayOptions options, MatchSnapshot previous, int tick,
        out DecisionTrace decision);
}

internal static class DefensePolicy
{
    public static PlayIntent Plan(PlayAssignment assignment, PlaySlot slot, MatchSnapshot previous,
        int playerSlot, CoverageShell shell, int tick);
}
```

`OffensePolicy` implements: shot-gun dropback over the first 25 ticks (bounded backward movement), route running
via `ReceiverRoutes` waypoints from the player's alignment, pass-protection mirroring the nearest rusher toward
the quarterback (Block intent on contact), check-release for the back, and the QB read: the progression times out
with the routes — readiness begins at tick 45 plus four ticks per meter of the deepest primary route (bounded at
140), or immediately when pressure distance < 2 m. At readiness the policy evaluates the eligible route runners
(the check-release back is the documented checkdown fallback, not a primary read); choose the highest utility
with bounded spread `separation + depth/4 - pressure`; throw with the M2 `BallIntent.Pass` at the chosen
receiver; if no target is above the floor, check down; under immediate pressure scramble. The decision trace is
returned for diagnostics and freezes at the committed release (the QB plans only while he possesses the ball).

`DefensePolicy` implements: man coverage trailing the assigned target with outside leverage; Cover 2 deep halves
and Cover 3 deep thirds with underneath zone drops anchored at the zone center and reacting to the nearest
receiver within 8 m; rush lanes attacking the quarterback's committed position; linebackers pursue the ball
carrier when the ball is loose or the carrier crosses the line. All via the existing intents.

## Playbook content and validation (M4-01)

Schema v1 JSON: id, name, shotgun flag, eleven slots (role, alignment, eligible) and eleven assignments. The
loader validates schema version, duplicate slots/targets, unknown roles/kinds/routes, non-finite geometry,
alignment bounds, mandatory QB slot for offense, unique ids, and computes a deterministic SHA-256 digest over the
normalized document. Fixtures: `shotgun-slants` offense, `shotgun-verticals`, `cover1`, `cover2`, `cover3` and at
least two intentionally invalid documents. Loader rejects malformed input with actionable diagnostics; no
arbitrary code evaluation.

## Read variation (gate evidence)

The same offense must produce different quarterback decisions against Man, Cover2 and Cover3 with the same seed.
The scenario suite records the decision trace, target slot and throw tick for each shell over seeded batches and
asserts that the target distribution differs between shells (documented tolerance), while all 22 participants
carry a defined assignment row in every rep. No defensive assignment knowledge may be referenced by the offense
policy (verified by inspection and by an adversarial test that renames defensive assignments without changing
geometry: the decision must not change).

## Determinism and replay

The play drill reconstructs tick zero from `PlayOptions` (definitions, shell, seed), uses the outcomes stream
only at documented points (throw planning, contest and recovery candidates, tackle attempts, fumbles), and
replays by comparing canonical state hashes and ordered events each tick, like M2/M3. `play` and `play-verify`
CLI commands provide the headless gate; the client film overlay consumes the published snapshots only.

## Acceptance

M4 is complete when: one legal 11v11 play runs end to end headless and in the client with every position
executing its assignment; the QB read varies with coverage shell under identical seeds; no omniscient defense
(assignment-blind policies, verified); replay is bit-identical; the full suite, scenario suite and play gate
pass; all M0-M3 regressions stay green; and human gameplay review is recorded as outstanding.
