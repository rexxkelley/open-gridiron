# Gameplay content specification

**Status:** Implemented for M0-08. **Scope:** versioned, data-only gameplay manifest and the smallest fictional
field/player pack needed to initialize the M0 simulation. **Owner:** M0-08 content work package. Loader code is
`src/OpenGridiron.Simulation/Content/`; checked-in content is `content/base/`; schemas are `content/schemas/`.

The loader performs no script evaluation, plugin loading, network access or registry resolution. It reads a bounded
directory, validates it completely and publishes one immutable projection. See ADR-021 for the versioning decision.

## 1. Pack layout

```text
content/base/
  manifest.json       # pack identity, units, teams, resource paths and digests
  field-v1.json       # field resource schema version 1
  players-v1.json     # player resource schema version 1
content/schemas/      # JSON Schema documents mirroring the loader rules (documentation only)
tests/OpenGridiron.Tests/Content/   # acceptance and negative tests
```

A pack directory is supplied to `ContentPackLoader.Load(string packDirectoryPath)`. The manifest is always
`manifest.json` at the pack root. Resources must be normalized relative paths that stay inside that root.

## 2. Independent versioning

| Identity | Owner | Current value |
|---|---|---|
| Gameplay contract | `OpenGridiron.Contracts` | `ContractVersion.Current` = 1 |
| Simulation configuration | `OpenGridiron.Contracts` | `SimulationConfiguration.CurrentSchemaVersion` = 1 |
| Content manifest schema | this document | 1 |
| Field/player resource schema | this document | 1 |
| Gameplay digest format | this document | `opengridiron-gameplay-v1` |
| Rules revision | pack manifest, must match the consuming kernel | `m0-04-movement-v1` |
| Replay file format | M0-05 | independent |

Only manifest and resource schema version 1 are accepted. Any other version is rejected with
`content.unsupported-schema`; there is no silent downgrade or field guessing.

## 3. Manifest v1

```json
{
  "schemaVersion": 1,
  "packId": "og.base.m0",
  "revision": 1,
  "rulesId": "m0-04-movement-v1",
  "tickRateHz": 60,
  "units": {
    "length": "meter",
    "mass": "kilogram",
    "angle": "radian",
    "time": "second"
  },
  "teams": [
    { "teamId": "og.base.iron", "displayName": "Iron" },
    { "teamId": "og.base.timber", "displayName": "Timber" }
  ],
  "resources": [
    { "kind": "field", "path": "field-v1.json", "sha256": "<64 lowercase hex>" },
    { "kind": "players", "path": "players-v1.json", "sha256": "<64 lowercase hex>" }
  ]
}
```

Validation rules:

- Unknown members, missing required members, duplicate member names, comments and trailing commas are rejected.
- `packId` and team/player IDs are stable authored IDs: 3-64 characters, lowercase ASCII letters, digits, `.`, `_`
  and `-`; they start with a lowercase letter or digit, contain at least one `.` for content IDs, and never contain
  `..`. `rulesId` follows the same character rules but does not require a dot so it can mirror kernel revision IDs.
- `revision` is 1-1000000. Changing content requires a new revision or digest; the loader does not cache.
- `tickRateHz` is 30-120, a stricter content bound inside the contract's 1-240 limit.
- `units` must declare exactly the SI unit names above. Incompatible units are rejected rather than converted.
- `teams` declares 1-8 teams with unique stable IDs and 1-64 character display names.
- `resources` declares 1-4 entries. Exactly one `field` and one `players` resource are required; duplicate kinds are
  rejected. Each `sha256` is 64 lowercase hexadecimal characters and must match the exact resource bytes.
- Resource paths are 1-128 characters, use `/` separators, are relative, end in lowercase `.json`, contain no empty,
  `.` or `..` segments, no drive/scheme colon, and only ASCII letters, digits, `.`, `_` and `-` per segment. The resolved
  path must remain under the pack directory and no path component may be a file-system link.
- `manifest.json` is limited to 64 KiB; each resource to 512 KiB.

## 4. Field resource v1

```json
{
  "schemaVersion": 1,
  "goalLineDistanceMeters": 91.44,
  "endZoneDepthMeters": 9.144,
  "widthMeters": 48.768
}
```

Distances are meters. The field is symmetric around the origin; X is longitudinal, Y lateral, Z vertical. The values
above match `FieldDimensions.Reference` (100 yards between goal lines, 10-yard end zones, 53 1/3-yard width), but the
configuration, not a renderer mesh, remains authoritative.

| Field | Accepted range |
|---|---|
| `goalLineDistanceMeters` | 60-130 |
| `endZoneDepthMeters` | 5-25 |
| `widthMeters` | 30-70 |

Every value must be finite. Nonfinite values produce `content.nonfinite`; finite values outside the range produce
`content.out-of-bounds`.

## 5. Players resource v1

```json
{
  "schemaVersion": 1,
  "players": [
    {
      "playerId": "og.base.iron.qb",
      "displayName": "Kellan Voss",
      "teamId": "og.base.iron",
      "position": "QB",
      "alignment": { "xMeters": -12.5, "yMeters": 0.0, "headingRadians": 0.0 },
      "physical": {
        "massKilograms": 99.5,
        "maxSpeedMetersPerSecond": 6.6,
        "maxSprintSpeedMetersPerSecond": 8.0,
        "accelerationMetersPerSecondSquared": 4.3,
        "brakingMetersPerSecondSquared": 5.1,
        "turnRateRadiansPerSecond": 5.2
      }
    }
  ]
}
```

- 1-64 players; the checked-in base pack contains exactly 22 (11 per team). Player IDs are unique stable IDs.
- `teamId` must resolve to a manifest team. Unknown references are rejected with `content.unresolved-reference`.
- `position` is one of `QB`, `RB`, `FB`, `WR`, `TE`, `OL`, `DL`, `LB`, `DB`, `K`, `P`.
- `alignment` is the authored match-start spot in meters and radians. X/Y must stay within the end line/sideline plus
  10 m of slack; `headingRadians` must be in `[-pi, pi)`. Yaw 0 faces +X. No velocity is authored.
- Physical values are SI and bounded before conversion to the contract's `float` fields:

| Field | Accepted range |
|---|---|
| `massKilograms` | 50-160 |
| `maxSpeedMetersPerSecond` | 3-11 |
| `maxSprintSpeedMetersPerSecond` | 3-12.5, at least `maxSpeedMetersPerSecond` |
| `accelerationMetersPerSecondSquared` | 1-15 |
| `brakingMetersPerSecondSquared` | 1-20 |
| `turnRateRadiansPerSecond` | 0.5-15 |

Controller bindings are deliberately absent. They are match-local authority state, not gameplay content.

## 6. Resolution and immutable projection

On success the loader returns `ContentLoadResult.Pack`, a `ResolvedContentPack` containing:

| Resolved value | Source |
|---|---|
| `Configuration` (`SimulationConfiguration`) | manifest `tickRateHz` plus resolved `FieldDimensions` |
| `RulesId`, `PackId`, `Revision`, `SchemaVersion` | manifest identity |
| `ContentSha256` | gameplay digest (section 7) |
| `Teams` | manifest order, numeric `TeamId` 1..N |
| `Players` | stable player ID ordinal order, numeric `PlayerId`/`EntityId` 1..N |
| `ResolvedPlayer.Pose` | immutable `PlayerSnapshot` at Z=0 with zero velocity and normalized heading |
| `ResolvedPlayer.PhysicalProperties` | immutable `PlayerPhysicalProperties` |
| `StablePlayerId`, `StableTeamId`, `DisplayName`, `Position` | authored content for diagnostics and UI |

Numeric IDs are derived only from deterministic ordering, never from file order or wall-clock state. The resolved
collections are read-only wrappers. No partially validated pack, configuration or player list is ever returned: a
result is either valid with no diagnostics, or invalid with `Pack == null` and all diagnostics.

## 7. Gameplay digest

`ContentSha256` is SHA-256 over this UTF-8/LF canonical text, with no BOM and no trailing blank line:

```text
opengridiron-gameplay-v1
schema=1
pack=<packId>
revision=<revision>
rules=<rulesId>
tick=<tickRateHz>
units=length:meter;mass:kilogram;angle:radian;time:second
resource=<kind>;<path>;<sha256>          # sorted by kind, then path
team=<numericTeamId>;<stableTeamId>;<displayName>   # manifest order
player=<playerId>;<entityId>;<teamId>;<stablePlayerId>;<position>  # stable ID order
```

Integers use invariant decimal formatting. The result is 64 lowercase hexadecimal characters. Resource declaration
order does not change the digest; byte changes, identity changes, team data or resolved player ordering do. The format
identifier is independent of the manifest schema version.

## 8. Diagnostics

`ContentLoadResult.Diagnostics` holds `ContentDiagnostic(code, location, message)` records. They are deduplicated and
sorted ordinally by code, then location, then message, so equal inputs produce equal diagnostics. `location` is a
document-relative pointer such as `manifest.units.length` or `players-v1.json.players[3].teamId`.

| Code | Meaning |
|---|---|
| `content.pack-path-invalid` | Pack path is empty or not a valid path. |
| `content.pack-not-found` | Pack directory does not exist. |
| `content.manifest-missing` | `manifest.json` is absent. |
| `content.manifest-too-large` | Manifest exceeds 64 KiB. |
| `content.manifest-unreadable` | Manifest could not be read completely. |
| `content.resource-too-large` | Resource exceeds 512 KiB. |
| `content.resource-unreadable` | Resource could not be read completely. |
| `content.resource-missing` | Declared file or required resource kind is absent. |
| `content.resource-hash-mismatch` | Bytes do not match the declared SHA-256. |
| `content.duplicate-resource` | More than one resource of the same kind. |
| `content.malformed-json` | Invalid JSON, unknown/missing/duplicate member, wrong type. |
| `content.unsupported-schema` | Manifest, field or player schema version is not 1. |
| `content.invalid-value` | Invalid kind, digest format, display name, position or document shape. |
| `content.invalid-stable-id` | Authored ID violates the stable ID grammar. |
| `content.duplicate-id` | Team or player stable ID repeats. |
| `content.unresolved-reference` | Player team ID is not declared. |
| `content.unit-mismatch` | Declared unit is not the required SI unit. |
| `content.unsafe-path` | Traversal, absolute path, invalid segment, link or escaping path. |
| `content.nonfinite` | Numeric value is NaN or infinity. |
| `content.out-of-bounds` | Finite value or collection size is outside the schema range. |

## 9. M0-09 integration point

M0-09 (and the composition root that hosts the authoritative match) should resolve content once and pass the values
to the existing kernel. The loader does not depend on the kernel or CLI; the integration code lives at the composition
site:

```csharp
ContentLoadResult loaded = ContentPackLoader.Load(packDirectory);
if (!loaded.IsValid)
{
    // Publish loaded.Diagnostics through the host's structured log; do not start a match.
    return;
}

ResolvedContentPack pack = loaded.Pack!;
var metadata = new ReplayMetadata(
    ContractVersion.Current,
    matchId,
    pack.Configuration,
    pack.ContentSha256,
    pack.RulesId,
    MatchRunner.BackendId,
    buildId,
    environmentId,
    MatchRunner.RandomAlgorithmId,
    seeds);

PlayerInitialization[] players = pack.Players
    .Select(player => new PlayerInitialization(
        player.Pose,
        player.PhysicalProperties,
        controller: BindController(player))) // authority-owned match-local binding
    .ToArray();

using var runner = new MatchRunner(metadata, players);
```

M0-09's CLI and Godot practice composition both use `ContentDrill.Create` for this policy, with one controller ID
per resolved player ID. The [validation script](../scripts/test-foundation.ps1) loads the pack independently
in both hosts and compares the canonical checkpoints of their committed ticks.
`verify --content` also reconstructs the tick-zero checkpoint from the installed pack, so a changed digest,
roster or binding fails before replay.

The gameplay digest is recorded in replay metadata and checked against the installed pack when supplied. A
changed digest with an unchanged schema is still a different gameplay input. The host should also hand
`pack.Configuration` (including the resolved `FieldDimensions`) to the presentation adapter so the client derives
geometry from the same authoritative values rather than parsing content itself.

## 10. Authoring workflow

After editing `content/base/field-v1.json` or `content/base/players-v1.json`, recompute the exported digest that the
manifest pins:

```powershell
(Get-FileHash content/base/field-v1.json -Algorithm SHA256).Hash.ToLowerInvariant()
(Get-FileHash content/base/players-v1.json -Algorithm SHA256).Hash.ToLowerInvariant()
```

Update the corresponding `sha256` entries, run `dotnet test tests/OpenGridiron.Tests/OpenGridiron.Tests.csproj`, and
keep this document and `content/schemas/` aligned with any loader rule change. JSON Schema files mirror the rules for
editors; the C# loader is the authoritative validator.

## 11. Acceptance evidence and limits

Content tests in `tests/OpenGridiron.Tests/Content/` prove:

- the base pack loads twice with identical resolved inputs and digest, and also after relocation;
- 22 players resolve deterministically to contiguous IDs and the field equals `FieldDimensions.Reference`;
- the projection is immutable and independently initializes the existing `MatchRunner` with 22
  `PlayerInitialization` records, without CLI or client code, and advances one controlled tick;
- duplicate team/player IDs, unresolved references, unsupported schema versions, unit mismatches, duplicate/missing
  resources, hash mismatches, malformed/oversized JSON, traversal and unsafe paths, nonfinite and out-of-range values
  all fail with stable diagnostics and no published pack;
- digest changes for changed gameplay data and stays stable for resource reordering.

Out of scope for M0-08: playbooks, assets, injuries, rosters beyond 64, multiple packs and overrides, registries,
scripting or native plugins, match rules mechanics, controller assignment and client/CLI wiring. Only the small
field/player/rules slice needed by the M0 vertical slice is implemented.
