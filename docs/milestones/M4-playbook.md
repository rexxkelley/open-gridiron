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

Assignment members other than `slot` and `kind` are optional and use the `PlayAssignment` defaults:
`route` defaults to `Slant`, `targetSlot` to `-1`, `zoneCenter` to `(0, 0)` and `depthMeters` to `0`.
`route` is required in practice for `PassRoute` because the default is a real route, but the loader also
validates an explicitly supplied route for any kind. `ManCover` requires a non-negative `targetSlot`;
`targetSlot` must reference a slot defined in the same document. Zone centers use the same finite geometry
bounds as alignments; depths are in [-5, 40] meters.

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
- formats `float` with round-trip invariant formatting and normalizes signed zero;
- writes booleans as `true`/`false` and joins fields with `;`, one record per line.

Whitespace, member order and slot/assignment array order therefore do not affect the digest; any semantic
field change does.

## Fixture inventory

All fixtures are original content, CC BY 4.0. Digests below were produced by the executed Release test
`PlaybookDigestTests.FixtureDigest_MatchesDocumentedValue`.

| File | ID | Side | Digest (SHA-256) |
|---|---|---|---|
| `content/base/plays/shotgun-slants.offense.json` | `shotgun-slants` | offense | `04bf3901a21a396f8348393cec1228af89078dc73ec7a74ac3149d2525ec0b02` |
| `content/base/plays/shotgun-verticals.offense.json` | `shotgun-verticals` | offense | `ad340376a59d1d2812ba8c6f68f51aeaac4bcc7a0dd3ab840869ae056abcfb72` |
| `content/base/plays/cover1.defense.json` | `cover1` | defense | `cdc2db6e07ccf1c046fb6eb0e1081346cdb49cbd237fcc665cb5f8ff52aa59c7` |
| `content/base/plays/cover2.defense.json` | `cover2` | defense | `a2afd475b2a6c6e4e56762d1e68028f76235ed08eda4d067b5dbbd55298c129c` |
| `content/base/plays/cover3.defense.json` | `cover3` | defense | `8fac200926ae7644e4a304af00c36df862ab2a59eaf34ed7ea922310e0bf920e` |

- Offense: QB, RB, three receivers, one tight end and five linemen (C/LG/LT/RG/RT). The ticket composition
  named ten players; a third receiver was added to reach a legal 11-slot definition. The QB carries a
  `PassRoute` placeholder (the dropback concept); `PlanQuarterback` consumes `PlayOptions`, not its own
  assignment. The RB uses `CheckRelease` with a `Flat` release route.
- `shotgun-slants`: Slant, Dig, Streak, Curl on the eligible receivers, five `PassProtect` linemen.
- `shotgun-verticals`: Streak, Post, Corner, Out on the eligible receivers, five `PassProtect` linemen.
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

## Limitations

- Target slots are definition-local (see the contract note above); cross-file ID uniqueness and offense/defense
  pairing are the caller's responsibility.
- The schema has no side marker; the `.offense.json`/`.defense.json` suffix and `LoadOffense` are conventions.
- The loader validates structure and geometry, not football legality (numbers of linemen, eligible receivers,
  route combinations). Those stay in scenario tests and the play runtime.
- No script hooks, includes or external references exist by design.
