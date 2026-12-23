# M4-01 playbook schema v1

Status: implemented on `t3/m4-01-playbook`. This document covers the data-only playbook document, the
loader/validator (`src/OpenGridiron.Simulation/Intelligence/PlaybookLoader.cs`), the base fixtures and the
deterministic digest. It does not define the offense/defense policies or the play runtime (M4-02 through
M4-04).

## Schema v1

A play definition is one JSON object. Unknown members, duplicate member names, comments, trailing commas,
unknown enum names and non-finite numbers are rejected. Slot alignment is in meters relative to the line of
scrimmage at `x = 0`; the offense attacks `+X` (ADR 019).

```json
{
  "id": "shotgun-slants",
  "schemaVersion": 1,
  "name": "Shotgun Slants",
  "shotgun": true,
  "slots": [
    { "slot": 0, "role": "Quarterback", "alignmentMeters": { "x": -5.5, "y": 0 }, "eligible": false },
    { "slot": 1, "role": "RunningBack", "alignmentMeters": { "x": -6, "y": -3 }, "eligible": true }
  ],
  "assignments": [
    { "slot": 0, "kind": "PassRoute", "route": "Curl", "depthMeters": 0 },
    { "slot": 1, "kind": "CheckRelease", "route": "Flat", "depthMeters": 2 }
  ]
}
```

| Member | Required | Rule |
|---|---|---|
| `id` | yes | 1-64 character lowercase slug (`a-z`, `0-9`, hyphen; no leading/trailing hyphen) |
| `schemaVersion` | yes | integer, must equal `PlayDefinition.CurrentSchemaVersion` (1) |
| `name` | yes | 1-80 characters, no leading/trailing whitespace or control characters |
| `shotgun` | yes | boolean |
| `slots` | yes | 1-11 entries; unique slot indices 0-21; defined `PositionRole`; finite `x` in [-60, 60] and `y` in [-40, 40]; boolean `eligible` |
| `assignments` | yes | 1-11 entries; exactly one per slot; defined `AssignmentKind` |
| `concept` | no | defined `PlayConcept`; defaults to `Standard`. `PlayAction`/`Bootleg` require `kind` `Pass`; `RunPassOption`, `Toss`, `Draw`, `ReadOption` and `SpeedOption` require `kind` `Run` |
| `readTargetSlot` | no | integer in [-1, 21]; defaults to `-1`. When set it must name a slot in the same document. A `RunPassOption` requires an eligible slot with a `PassRoute` assignment |
| `motion` | no | zero or one `PlayMotion` entries: `slot` (a defined slot), `alignmentMeters` (the destination, same finite bounds as slot alignments) and optional `timing` (`Shift` default, `AtSnap`). The slot must be an eligible receiver, tight end or back; the move must be 0.5-12 m, must finish on the offense's side of the line and, for `AtSnap`, must not move forward |

Assignment members other than `slot` and `kind` are optional and use the `PlayAssignment` defaults:
`route` defaults to `Slant`, `targetSlot` to `-1`, `zoneCenter` to `(0, 0)` and `depthMeters` to `0`.
For a run, one eligible back, receiver or tight end can take the handoff with a non-quarterback
`Carry` assignment. Run-pass options require this recipient. A nonzero `zoneCenter` on a `Rush`
assignment supplies an initial entry landmark 0 to 5 m behind the line, with lateral displacement capped
at 15 m. See the [M6-03 authoring examples](M6-playbook-expansion.md).
`route` is required in practice for `PassRoute` because the default is a real route, but the loader also
validates an explicitly supplied route for any kind. `ManCover` requires a non-negative `targetSlot`;
`targetSlot` must reference a slot defined in the same document. Zone centers use the same finite geometry
bounds as alignments; depths are in [-5, 40] meters.

### Additive concept extension (#13)

`concept` and `readTargetSlot` are additive schema-v1 members. They default to `Standard` and `-1`; the digest
omits both defaults and JSON serialization omits unnamed reads, so every pre-#13 document, digest, replay and
state hash is unchanged. Original content uses the extension for one play-action pass, one bootleg and one
run-pass option:

- `singleback-play-action` gives the back a `Carry` assignment that the runtime treats as a fake because the
  definition kind is `Pass`; the quarterback sells the mesh before the normal dropback read.
- `pistol-boot-flood` boots away from the back's alignment and reads the boot-side flood; the keep branch runs
  the quarterback only when no window opens.
- `shotgun-bubble-rpo` names slot 5 as `readTargetSlot` and commits a handoff, a seeded conflict tie-break throw
  or a quarterback pull from committed geometry. The equal-answer tie-break uses the match seed and the read
  slot only.

### Additive pre-snap motion extension (#18)

`motion` is a third additive schema-v1 member. A document without it keeps its digest and replay identity.
One authored motion per play moves one eligible receiver, tight end or back from its `slots` alignment to the
authored destination before the play starts:

- `Shift` (default) is motion-and-set: the player comes set and the play executes from the destination.
- `AtSnap` is legal motion at the snap: the destination must be lateral or backward of the source alignment,
  because a receiver moving forward at the snap is a false start.

The runtime commits the authored motion in `PreSnapMotion.CommitAuthoredMotion` before it builds the roster,
so the initial snapshot, coverage leverage, route start and snap legality all use the motion alignment. The
`PlayDefinition.Validate` contract checks the slot exists, is eligible and movable, the move is 0.5-12 m, the
destination is not beyond the line, and an `AtSnap` move has no forward component. A play that authors motion
rejects the additive manual motion command for the same snap; one motion per snap is the limit.

Motion commits the player at the destination before the snap. The [M6-03 expansion](M6-playbook-expansion.md)
uses that alignment for a jet sweep with a live receiver handoff. A motion pass and continuous pre-snap
movement still require additional gameplay work.

`Load` accepts a generic definition, enforces at most one `Quarterback` and then calls
`PlayDefinition.Validate` as a defence in depth. `LoadOffense`/`LoadOffenseFile` additionally require exactly
one `Quarterback`. `LoadFile` reads only the supplied path, shares read access and rejects files larger than
256 KiB.

## Slot numbering and the frozen contract

The M4 contract describes roster slots 0-10 for the offense and 11-21 for the defense. A `PlayDefinition`
only contains its own side, and `PlayDefinition.Validate` requires every assignment target to reference a
slot in the same definition. A defense document therefore cannot carry an offensive `targetSlot` under the
frozen contract. The fixtures use definition-local slot indices 0-10 for both sides, which keeps man-coverage
targets meaningful (`cover1` linebacker target 1 means the offense's running back).

**M4-04 integration must map defense local slots 0-10 to roster slots 11-21 and treat `ManCover.TargetSlot`
as the opposing offense's local slot.** This is a contract limitation, not a loader option; a future contract
revision should give assignments an explicit side/target namespace.

## Deterministic digest

`PlaybookLoader.ComputeDigest(PlayDefinition)` validates the definition and hashes a canonical text form
(`og-playbook-v1`) with SHA-256. The canonical form:

- sorts slots and assignments by slot index;
- writes every slot field and every assignment field, including unused defaults;
- writes `concept` only when it is not `Standard` and `readTarget` only when it is not `-1`;
- formats `float` with round-trip invariant formatting and normalizes signed zero;
- writes booleans as `true`/`false` and joins fields with `;`, one record per line.

Whitespace, member order and slot/assignment array order therefore do not affect the digest; any semantic
field change does.

## Fixture inventory

All fixtures are original content, CC BY 4.0. Digests below were produced by the executed Release test
`PlaybookDigestTests.FixtureDigest_MatchesDocumentedValue`.

| File | ID | Side | Digest (SHA-256) |
|---|---|---|---|
| `content/base/plays/shotgun-slants.offense.json` | `shotgun-slants` | offense | `9734e325c23135a48d531a59e497cf19165f09cb77770aae0bd27eb07e8b8309` |
| `content/base/plays/shotgun-verticals.offense.json` | `shotgun-verticals` | offense | `ccb37fcd9bf296c5facef43d7e89e6ebf689ef52169596b908cf3b544d56e256` |
| `content/base/plays/singleback-play-action.offense.json` | `singleback-play-action` | offense | `a9e790e110fa9d839e6cb6f5d5fba89357bfec48be6daf24f2b46257a6b8b2ef` |
| `content/base/plays/pistol-boot-flood.offense.json` | `pistol-boot-flood` | offense | `d58e2d857e56c2586aec8ead258d718f323afde3bca507b2133023bb7795544c` |
| `content/base/plays/shotgun-bubble-rpo.offense.json` | `shotgun-bubble-rpo` | offense | `f4bc96583083589364c5d1c41629273fb258194c12e5247109fa438241315fcd` |
| `content/base/plays/shotgun-jet-motion.offense.json` | `shotgun-jet-motion` | offense | `d0b6c8e51fb0fbedac49a2d177d772f2caca47bfd9435bb3f0f9dba1f279f020` |
| `content/base/plays/cover1.defense.json` | `cover1` | defense | `ed70554528bb00c1519e6d04c94f4118cb4c557b2697e1f8fdbf38f2d4cb9778` |
| `content/base/plays/cover2.defense.json` | `cover2` | defense | `474a27b067f7bc1e5bf6ccce5923ad63990ea6428f77a191e25709ca987cb8d3` |
| `content/base/plays/cover3.defense.json` | `cover3` | defense | `10594e69a2c36982537eae8d382da644cbbbecc3a4be81a573c5b66cde79243d` |

- Offense: QB, RB, three receivers, one tight end and five linemen (C/LG/LT/RG/RT). The ticket composition
  named ten players; a third receiver was added to reach a legal 11-slot definition. The QB carries a
  `PassRoute` placeholder (the dropback concept); `PlanQuarterback` consumes `PlayOptions`, not its own
  assignment. The RB uses `CheckRelease` with a `Flat` release route.
- `shotgun-slants`: Slant, Dig, Streak, Curl on the eligible receivers, five `PassProtect` linemen.
- `shotgun-verticals`: Streak, Post, Corner, Out on the eligible receivers, five `PassProtect` linemen.
- `shotgun-jet-motion`: the #18 authored-motion fixture. Slot 5 starts as a reduced split receiver at
  `(-0.6, 9.5)` and shifts to `(-6.2, 3.4)` for a jet drag; the other ten alignments are the standard shotgun
  five-man protection set.
- `cover1`: four `Rush`, two linebackers in `ManCover` (RB and TE), three corners in `ManCover` (three
  receivers), two safeties in deep-half `ZoneCover`.
- `cover2`: four `Rush`, two linebackers underneath, three corners in the flats, two safeties in deep halves.
- `cover3`: four `Rush`, two linebackers underneath, three corners in thirds, two safeties deep middle.

Test-only negative fixtures, clearly marked in their `id`/`name` and excluded from the inventory above:

- `content/base/plays/invalid/duplicate-slot.offense.json` - duplicate slot index.
- `content/base/plays/invalid/unknown-enum.offense.json` - unknown `PositionRole` name.

## Diagnostics

All document failures are `InvalidDataException` whose message starts with `Playbook: `. Representative
prefixes: `Playbook: JSON is malformed`, `Playbook: schema version`, `Playbook: '...' has unknown member`,
`Playbook: '...' should be`, `Playbook: ... must be a finite number`, `Playbook: ... duplicates slot`,
`Playbook: ... target slot ... is not defined`, `Playbook: ... requires exactly one Quarterback`.
A missing file is a `FileNotFoundException` with `Playbook: file was not found.`; an oversized file is an
`InvalidDataException` with `Playbook: file exceeds the 262144-byte limit.` No diagnostic includes file
contents beyond a property name or enum token.

## Tests

`dotnet test tests/OpenGridiron.Tests/OpenGridiron.Tests.csproj -c Release` covers every fixture, contract
`Validate` compatibility, deterministic and equivalent-reserialization digests, digest changes per assignment
field, invalid documents, file bounds and the invalid fixtures.

Executed on this branch: 776 passed, 0 failed (719 pre-existing tests plus 57 playbook tests).
`dotnet format` was run for both the simulation and test projects and `--verify-no-changes` returned 0.

## S11 concept evidence (#13)

`tests/OpenGridiron.Tests/IntelligencePlay/PlayActionRpoTests.cs` drives the public play drill and asserts:

- all three concept documents load, validate, snap legally on the full field and publish authored pre-snap
  alignment plus assignment art;
- the `shotgun-bubble-rpo` gives for seed 42 against `cover1`, throws for seed 43 against `cover1`, and pulls the
  ball for seed 42 against the test-only trap call where both conflict answers are closed;
- the keep leaves the quarterback as the ball owner and crosses the line of scrimmage, the give transfers
  possession to the back, and the throw leaves the quarterback and targets the authored read slot;
- every throw initiates while the authority still reports `CanThrowForwardPass` behind the line of scrimmage;
- play-action sells at least ten fake-handoff diagnostic ticks before the throw, and the bootleg rolls at least
  1.5 m outside the pocket before releasing;
- AI quarterbacks on under-center play action and bootlegs take a short reset step after the mesh to face
  within 60 degrees of downfield before reading. Full-field cases check heading at windup and release
  for both attack directions;
- twin runs of the same seed produce identical decisions, events and per-tick hashes;
- the existing play defaults stay `Standard` with no read target, and `ExhibitionFactory` still loads the full
  catalog including every pre-#13 ID.

`PlaybookLoaderTests` and `PlaybookDigestTests` cover the additive members: default omission, RPO read-target
validation, concept/kind mismatches, unknown concepts, digest sensitivity, fixed digests and serialization that
keeps legacy replay hashes unchanged.

Executed on `t3/play-action-rpo` after the final content edit: Debug build 0 warnings/0 errors; the filtered
Release run `FullyQualifiedName~PlayAction|~Rpo|~Playbook` passed 259/259; the full Release solution passed
1883/1883; `verify-architecture.ps1` reported 35 checks and 0 failures; `dotnet format --verify-no-changes`
exited 0.

## S12 pre-snap motion evidence (#18)

`tests/OpenGridiron.Tests/IntelligencePlay/PreSnapMotionTests.cs` covers:

- the authored `shotgun-jet-motion` document loads as exactly one legal `Shift`, and the play drill starts the
  motioned slot at the destination in both field directions while still snapping a legal formation;
- an authored `AtSnap` motion is accepted only when the destination is lateral or backward; a forward
  destination fails contract validation;
- the loaders reject two motions, an ineligible mover, an offside destination, an overlong move, an undefined
  slot and an unknown timing;
- a human exhibition offense may manually motion one eligible receiver before the snap; the committed
  `ActivePlaySnapshot`, selected call and personnel stay as requested, and the next snap is live from that
  alignment;
- wrong-phase, wrong-team, ineligible, forward, overlong, second, post-snap, authored-play and AI-controlled
  requests are rejected without changing the state hash or the selected call;
- an audible restarts alignment from the new call without reopening the one-motion-per-snap allowance, while a
  defensive strength flip re-prepares the same motion destination; twin runs of either command stream produce
  identical per-tick exhibition state hashes;
- `PlayOptions` JSON round-trips authored motion, legacy documents gain no `motion` member, and the digest
  changes with the motion destination and timing.

Executed on this branch: see the handoff report for the exact build, filtered, full-suite and architecture
outputs.

## S13 defender reposition evidence (#23)

`tests/OpenGridiron.Tests/IntelligencePlay/PreSnapRepositionTests.cs` covers:

- a prepared play drill starts one selected defender at the exact post-strength target in both field directions,
  including a mirrored front, while the snap checker still sees a legal formation;
- a legal human-defense exhibition request commits only that defender, leaves every other pose, personnel list and
  assignment row unchanged, and snaps without an offside flag;
- wrong-phase, wrong-team, AI-controlled, offensive-player, offside/neutral-zone, out-of-bounds, overlong,
  no-op, malformed, second-shift and post-snap requests are rejected without changing the state hash, lineup or
  pose set;
- the one-per-snap allowance resets for the next snap;
- an audible or defensive strength flip consumes the one-shot adjustment and restores the called alignment while
  keeping the allowance spent; twin runs of either command stream produce identical per-tick state hashes;
- `PlayOptions` JSON round-trips the override, legacy documents gain no member, and the content digest changes
  only when the override is present.

The rule is explicit: a reposition is a one-shot adjustment to the rebuild that commits it. Any later rebuild
starts the defense from its called alignment. A client control surface is deferred to the presentation owner to
avoid conflicting with the in-flight controller/play-caller work; the authority and headless evidence are complete.

## Limitations

- Target slots are definition-local (see the contract note above); cross-file ID uniqueness and offense/defense
  pairing are the caller's responsibility.
- The schema has no side marker; the `.offense.json`/`.defense.json` suffix and `LoadOffense` are conventions.
- The loader validates structure and geometry, not football legality (numbers of linemen, eligible receivers,
  route combinations). Those stay in scenario tests and the play runtime.
- No script hooks, includes or external references exist by design.
- Motion relocates one eligible receiver before the snap. The jet sweep uses the committed alignment for its
  live handoff. Continuous pre-snap movement and motion passes are outside the current runtime.
- A manual motion request is one additive exhibition command (`ExhibitionCommandKind.ManualMotion`); there is no
  client control surface for it in this ticket. The client affordance is deferred to the presentation owner.
- `PlayRoutePreview` anchors a route at the committed snapshot pose, so it already follows the motion
  destination, but its lateral break mirror still comes from the authored slot side. A cross-formation manual
  motion therefore needs a small preview follow-up; same-side authored motion is unaffected.
- The #13 concepts execute the handoff/fake/throw branches, not a full route-adjustment or hot-route system.
