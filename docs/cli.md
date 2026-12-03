# Headless CLI, scenario and replay format (M0-05)

The M0-05 CLI composes the M0-04 authoritative drill in a headless process. It runs a
bounded JSON scenario, records every committed tick, re-executes recorded winners through
`AdvanceReplayTick`, and compares ordered applied commands, ordered events, the complete
final player projection and the canonical state hash at every tick. It does not add a
second simulation path: live and replay both use `OpenGridiron.Simulation.Kernel.MatchRunner`.

The bootstrap smoke entry (`--smoke`, `smoke`) is unchanged. The recording format is not an
M0-08 content pack; it is a separately versioned CLI artifact. The scenario declares a
built-in drill content descriptor so replay metadata has a stable content digest without a
content loader.

## Commands

```powershell
dotnet run --project src/OpenGridiron.Cli -c Release -- --smoke
dotnet run --project src/OpenGridiron.Cli -c Release -- simulate --players 22 --ticks 120 --seed 42 --json
dotnet run --project src/OpenGridiron.Cli -c Release -- record --scenario <scenario.json> --output <recording.json>
dotnet run --project src/OpenGridiron.Cli -c Release -- replay <recording.json>
dotnet run --project src/OpenGridiron.Cli -c Release -- verify <recording.json> --expected-hash <sha256>
dotnet run --project src/OpenGridiron.Cli -c Release -- inspect <recording.json> --json
dotnet run --project src/OpenGridiron.Cli -c Release -- benchmark --players 22 --ticks 10000 --seed 42
```

`simulate` without `--scenario` runs an idle `CreateDrill` roster. `--players`, `--ticks`,
`--match-id`, `--seed`, `--outcomes-seed`, `--intelligence-seed`,
`--world-generation-seed` and `--tick-rate` configure that case. `--output` writes the JSON
result, and `--json` prints it. `record` requires a scenario and writes only the recording;
`--json` prints the same summary shape.

`replay` and `verify` are the same strict operation; `verify --expected-hash` additionally
checks an externally supplied final hash. Both stop at the first divergence. `inspect`
reads a recording and reports whether it is compatible with the current process without
requiring compatibility. All replay commands accept `--build-id` and `--environment-id`
for controlled fixture reproduction. Those options state the identity the caller claims;
they do not prove the actual process environment.

### Exit codes

| Code | Meaning |
|---:|---|
| 0 | Success |
| 1 | Verification failure (expected hash, event, projection or state hash) |
| 2 | Usage error or semantically invalid scenario argument |
| 3 | Unreadable, malformed, oversized or corrupt input |
| 4 | Unsupported format/contract/build/environment identity |
| 5 | Unexpected internal failure |

Diagnostics go to stderr. Successful `--json` commands write one JSON object to stdout.
A failed `verify --json` writes the failure object to stdout and the first-divergence
message to stderr.

## Scenario format v1

```json
{
  "format": "opengridiron.scenario",
  "formatVersion": 1,
  "name": "seed-42-drill-22",
  "playerCount": 22,
  "ticks": 3,
  "matchId": 17,
  "seeds": { "outcomes": 11, "intelligence": 13, "worldGeneration": 42 },
  "configuration": {
    "schemaVersion": 1,
    "tickRateHz": 60,
    "field": {
      "goalLineDistanceMeters": 91.44,
      "endZoneDepthMeters": 9.144,
      "widthMeters": 48.768
    }
  },
  "contentSha256": "c862819441e507ae20bf213f4f48386e3de64fcf6bcb278499e0b862bff7444b",
  "contentPackId": "opengridiron-drill-pack-v1",
  "inputs": [
    { "tick": 1, "player": 1, "controller": 1, "sequence": 1,
      "longitudinal": 1.0, "lateral": 0.0, "sprint": false },
    { "tick": 3, "player": 1, "controller": 1, "sequence": 2,
      "longitudinal": 0.0, "lateral": 1.0, "sprint": false }
  ]
}
```

Bounds: at most 22 players, 10,000 ticks, 100,000 scheduled inputs and 1 MiB of scenario
JSON. Tick rate is 1–240 Hz. Each input controller must equal its player in the current
drill binding policy. Inputs are sorted by tick and player; one input per player per tick
is allowed, and controller sequences must increase in that order. Finite axes are accepted
and are normalized by admission, so an out-of-range axis is recorded after clamping. Tick 2
has no input and is a normal idle commit.

The `contentSha256` value above is SHA-256 of the UTF-8 built-in descriptor
`opengridiron-drill-pack-v1@m0-05`. This is a supported drill-content identity, independent
of the authored pack format. Synthetic scenarios and recordings must use this digest and
`opengridiron-drill-pack-v1`.

For an authored pack, use the [M0-09 scenario](../content/scenarios/m0-09-base.json) as a
template. Supply `--content <pack-directory>` to `simulate` or `record` with `--scenario`.
The loaded pack must match the scenario’s pack ID, gameplay digest, configuration and
roster size. The simulation uses the pack’s poses, physical limits and rules identity.
Each match-local player ID is bound to the controller with the same number.

```powershell
$recording = Join-Path ([IO.Path]::GetTempPath()) ('og-base-' + [guid]::NewGuid() + '.json')
dotnet run --project src/OpenGridiron.Cli -c Release -- record --scenario content/scenarios/m0-09-base.json --content content/base --output $recording
dotnet run --project src/OpenGridiron.Cli -c Release -- verify $recording --content content/base
```

Verify with `--content` to require the installed pack and its reconstructed tick-zero
state and bindings to match the recording. Omitting the flag verifies the self-contained
checkpoint. Hash comparison verifies deterministic execution. It does not authenticate
the recorder or certify an installed pack unless that pack is supplied.

## Recording format v1

A recording is bounded to 64 MiB and 10,000 tick records. It is JSON with strict member
validation. Unknown, duplicate or missing required members, non-finite numbers and
out-of-range values are rejected.

| Field | Meaning |
|---|---|
| `format`, `formatVersion` | `opengridiron.replay`, `1` |
| `scenario` | Scenario name for provenance |
| `metadata` | Contract version, match ID, resolved configuration, content digest, rules/backend/build/environment/PRNG IDs and all three seeds |
| `initialization` | `kind: "drill"` for the synthetic fixture or `kind: "content"` for a validated pack, player count, content pack ID and base64 `OGK1` tick-zero checkpoint |
| `initialHash` | SHA-256 of the decoded checkpoint bytes |
| `initialSnapshot` | Full tick-zero player projection |
| `ticks` | One record per committed tick: tick number, applied commands in player order, ordered events, canonical state hash |
| `finalHash` | Hash after the last tick (the initial hash when there are no ticks) |
| `finalSnapshot` | Full final player projection |

Each applied command stores the schema version, match/controller/sequence/intended tick,
player and normalized intent. Controller and sequence pairs are unique across the recording.
Sequences may execute out of order if live admission scheduled them that way. Each event stores tick, ordinal, kind and player. The only
event kind in format v1 is `MovementIntentApplied`. Recording v1 has no compression,
authentication or encryption and must not be treated as a trusted input from an untrusted
peer.

Live recording captures the tick-zero checkpoint and initial projection, then captures a
canonical hash before the next advance for every tick. A verifier restores the checkpoint,
checks the initial projection, feeds each recorded command list to `AdvanceReplayTick`, and
compares commands, events, the final projection at the last tick and hashes. The first
difference is reported with its tick and category. A checkpoint/hash inconsistency or a
malformed recorded command is corruption (exit 3); a valid replay that produces different
state is divergence (exit 1).

Exact hash comparison requires identical full `ReplayMetadata`. That includes the build and
environment IDs, so a recording made with different native identities can be structurally
valid and still return exit 4. Use `inspect` and projection/event comparison, not hash
equality, when the identities differ.

## Seed-42 drill fixture and cross-driver parity

The checked-in fixture is
[tests/OpenGridiron.Tests/Cli/Fixtures/seed42-drill-22.scenario.json](../tests/OpenGridiron.Tests/Cli/Fixtures/seed42-drill-22.scenario.json)
with its recorded form
[seed42-drill-22.recording.json](../tests/OpenGridiron.Tests/Cli/Fixtures/seed42-drill-22.recording.json).

It uses `CreateDrill` with 22 players, the reference field, 60 Hz, match 17 and seeds
`(11, 13, 42)`. Player/controller 1 receives sequence 1 on tick 1 with
`MoveIntent(1, 0, false)`, has an idle tick 2, then receives sequence 2 on tick 3 with
`MoveIntent(0, 1, false)`. Every other player is idle. The fixture deliberately uses fixed
identities so its hashes can be pinned:

```text
buildId        m0-05-fixture-build-v1
environmentId  m0-05-fixture-environment-v1
```

```powershell
dotnet run --project src/OpenGridiron.Cli -c Release -- record `
  --scenario tests/OpenGridiron.Tests/Cli/Fixtures/seed42-drill-22.scenario.json `
  --output tests/OpenGridiron.Tests/Cli/Fixtures/seed42-drill-22.recording.json `
  --build-id m0-05-fixture-build-v1 --environment-id m0-05-fixture-environment-v1

dotnet run --project src/OpenGridiron.Cli -c Release -- verify `
  tests/OpenGridiron.Tests/Cli/Fixtures/seed42-drill-22.recording.json `
  --expected-hash edabefac633e57e3347e9c3d6c9ae97f52ab5138dccaf58d274890a4031cf1b6 `
  --build-id m0-05-fixture-build-v1 --environment-id m0-05-fixture-environment-v1 --json
```

Pinned results:

| Tick | Applied sequence | Events | Canonical SHA-256 |
|---:|---:|---:|---|
| 0 | — | — | `d1d59c5a82d6699328da01433536605437ebe2ed19c07f575d47e58ac1dda065` |
| 1 | 1 | 1 | `df2cced16b0945b7385d487fbf576b25b5dcc73e73d78c21416ed90e82001f2d` |
| 2 | idle | 0 | `f95100e3627b609b1b45ec4810aca22017382c58df1d88a4e493b659a3c5ea5d` |
| 3 | 2 | 1 | `edabefac633e57e3347e9c3d6c9ae97f52ab5138dccaf58d274890a4031cf1b6` |

Player 1 starts at `(-6.267217, -18.13203, 0)` with heading 0. At tick 3 it is at
`(-6.2505503, -18.115364, 0)` with velocity `(0, 1, 0)` and heading `pi/2`. The two events
are ordinal 0 `MovementIntentApplied` for player 1 at ticks 1 and 3. The tick-2 record has no
commands and no events. The comparable commit sequence for another driver is therefore:
tick 0 checkpoint, tick 1 sequence 1, tick 2 idle, tick 3 sequence 2.

For M0-09 and later driver parity:

1. Run the same scenario and full `ReplayMetadata` on both drivers. Compare tick-zero hash,
   every per-tick hash and the final hash.
2. If native build/environment IDs differ, do not expect hash equality. Compare
   `initialSnapshot`, `finalSnapshot` (every player's entity/player/team IDs, position,
   velocity and heading) and the ordered event lists from `simulate --json` or
   `verify --json`.
3. Record the actual identity pair used for a hash comparison. The fixture's fixed IDs are
   a controlled reproduction label, not evidence that a process ran in that environment.

## Measured benchmark

Release, Windows 11 Home x64 build 26200, AMD Ryzen 7 5800H (8 cores/16 logical),
.NET SDK 10.0.103/runtime 10.0.3, tiered compilation disabled. The 22-player rolling-input
benchmark runs 2,000 warmup ticks and then measures 10,000 consecutive round trips, each
submitting one command for the next tick from a rotating controller before committing it.

```powershell
$env:DOTNET_TieredCompilation = '0'
dotnet run --project src/OpenGridiron.Cli -c Release -- benchmark --players 22 --ticks 10000 --warmup 2000 --seed 42
Remove-Item Env:DOTNET_TieredCompilation
```

| Players | Ticks | Wall ms | Ticks/s | p50 µs | p95 µs | p99 µs | Allocated bytes | Bytes/tick |
|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| 22 | 10,000 | 45.66 | 218,992 | 4.10 | 5.00 | 7.30 | 34,000,960 | 3,400.10 |

The benchmark final hash in that run was
`99380b849c508bfa20c81d5484efd061e800cc3eb0e16361c81007ee97fba296` at tick 12,000. It uses
the normal process build/environment identity and seeds `(42, 42, 42)`, so it is a
measurement artifact, not a portable fixture. Wall-clock numbers are informational and not
a CI threshold.

## Verification actually run

```powershell
dotnet build OpenGridiron.sln -c Release
dotnet test tests/OpenGridiron.Tests/OpenGridiron.Tests.csproj -c Release --no-build
dotnet test tests/OpenGridiron.Tests/OpenGridiron.Tests.csproj -c Debug --no-build `
  --filter "FullyQualifiedName~OpenGridiron.Tests.Cli"
```

The Debug and Release full suites passed 126 tests, including 21 CLI cases covering
recording/verification, live-run equivalence, checked-in fixture hashes, altered expected
hash, incompatible build/environment/format headers, malformed recording, corrupt
checkpoint, state and event divergence, invalid arguments and repeatable benchmark output.

## M1 locomotion scenario and replay

The [authored locomotion scenario](../content/scenarios/m1-practice.json) drives the same fixed-step backend as normal Godot practice. Its inputs exercise initial acceleration, facing lock, analog axes, braking and one tick with two controlled players.

```powershell
$tape = Join-Path ([IO.Path]::GetTempPath()) 'opengridiron-m1-practice.json'
dotnet run --project src/OpenGridiron.Cli -c Release -- record --scenario content/scenarios/m1-practice.json --content content/base --output $tape
dotnet run --project src/OpenGridiron.Cli -c Release -- verify $tape --content content/base
```

Scenario v1 accepts optional `backendId` (`m0-04-drill-v1` by default or `m1-locomotion-v1`), optional `configuration.practiceRunoffMeters` (default 0, maximum 20 m) and optional per-command `keepFacing` (default false). Set `m1-locomotion-v1` to use facing lock and practice runoff. Installed packs supply geometry, tick rate and the roster. Runoff belongs to the scenario or recording configuration. Recording format v1 accepts the same optional fields and chooses the matching checkpoint decoder by backend ID. Existing M0 flag-driven commands and pinned recordings keep their original semantics.

## M2 headless passing

`passing` runs a snap and scripted throw through the same host as Godot. Use `--snap Shotgun|UnderCenter`, `--route`, `--style Touch|Bullet|Lob`, `--seed`, `--throw-tick`, `--target`, `--moving`, or `--unreachable` to change the run. `--output` records initial settings, canonical inputs, events and state hashes. `passing-verify` replays that file with the same build and runtime.

```powershell
$tape = Join-Path ([IO.Path]::GetTempPath()) 'opengridiron-pass.json'
dotnet run --project src/OpenGridiron.Cli -c Release -- passing --style Touch --output $tape
dotnet run --project src/OpenGridiron.Cli -c Release -- passing-verify $tape
```

The M2 replay reconstructs tick zero from the drill settings. `record` and `verify` still handle the M0 and M1 recording format. [M2 contract](milestones/M2-passing-contract.md).

## M6 exhibition AI difficulty

`exhibition`, `exhibition-batch` and `exhibition-replay` accept `--difficulty rookie|pro|all-pro|legend` for both computer-controlled teams. `--home-difficulty` and `--away-difficulty` override one side. The default is `pro`, the reference level, and a run without these options produces the same hashes as `--difficulty pro`. Result lines include `difficulty=<home>/<away>`. `exhibition-batch` also prints `EXHIBITION_BATCH_SIDES` with home and away wins and points per game, so a side-by-side ladder reads directly from the output.

```powershell
dotnet run --project src/OpenGridiron.Cli -c Release -- exhibition --home ironworks-forge --away cascadia-timber --seed 42 --difficulty all-pro
dotnet run --project src/OpenGridiron.Cli -c Release -- exhibition-batch --games 64 --seed-start 6000 --quarter-seconds 300 --parallel 10 --coach situational --home-difficulty legend --away-difficulty rookie
```

[Difficulty levels, coaching knowledge and measured ladder](milestones/M6-ai-difficulty-and-concepts.md).

### Play-by-play export

`exhibition-batch --plays-csv <path>` also writes one row for every scrimmage snap in the batch. Kicks, tries and kickoffs are left out. The file is written atomically, and the batch prints `EXHIBITION_BATCH_PLAYS path=<path> rows=<n> bytes=<n>`. Rows follow game order, then snap order, so a fixed seed range always produces the same file.

| Columns | Meaning |
|---|---|
| `game`, `seed`, `offense`, `defense`, `offense_level`, `defense_level` | Batch game index, its seed, the team on offense and defense, and each side's difficulty |
| `offense_call`, `defense_call` | Call IDs |
| `offense_family`, `offense_concepts`, `coverage_family`, `coverage_look` | The coach's classification of each call. Concepts and look traits are separated by `\|` |
| `quarter`, `remaining_seconds`, `down`, `yards_to_gain`, `line_of_scrimmage` | Situation before the snap. The line is in yards from the offense's own goal line |
| `yards`, `success`, `first_down`, `outcome`, `touchdown`, `turnover` | Result. Success uses the film rule: 40% of the distance on first down, 60% on second, all of it on third and fourth. A touchdown always succeeds and a turnover never does |
| `sack`, `completion`, `pass_released`, `release_ticks`, `sack_ticks` | Passing events. Ticks count from the snap at 60 Hz |
| `penalties`, `tackle_attempts`, `tackles_broken`, `tackles_missed` | Penalty and tackle counts |
| `yards_after_catch`, `pass_depth`, `pass_result`, `catch_separation` | The catcher's forward progress after the catch (yards), the ball's depth past the line at arrival (yards), the first arrival event, and the distance from the catcher to the nearest defender at the catch (meters) |

```powershell
dotnet run --project src/OpenGridiron.Cli -c Release -- exhibition-batch --games 32 --seed-start 6000 --quarter-seconds 300 --parallel 10 --coach situational --plays-csv $env:TEMP/plays.csv
```

[Football fidelity calibration measured with this export](milestones/M6-football-fidelity-calibration.md).

## P2 matchup report (`calibrate`)

`calibrate` runs a deterministic 11v11 batch sweep across `--offense-pool` and `--defense-pool` (or all 13 built-in Coverage v2 installs via `--coverage-v2`) through `PlayDrill` and derives all metrics from committed snapshots, events, and `DiagnosticRead` observations.

```powershell
dotnet run --project src/OpenGridiron.Cli -c Release -- calibrate --seeds 40 --base-seed 1000 --paired-seeds --offense-pool shotgun-slants,shotgun-verticals,shotgun-trips-stick --coverage-v2 --json
dotnet run --project src/OpenGridiron.Cli -c Release -- calibrate --seeds 20 --paired-seeds --offense-pool shotgun-trips-stick --defense-pool v2-cover-1,v2-cover-3-match,v2-quarters --hash left --los-yards 75 --down 3 --yards-to-gain 7 --replays-dir $env:TEMP/matchup-replays --json
```

### Bounded options

- `--seeds N` (`1..500`, default `40`), `--base-seed N` (default `1000`), `--paired-seeds` (reuse `[baseSeed, baseSeed + seeds - 1]` across every matchup cell; default advances per cell; total repetitions `<= 20,000`).
- `--offense-pool a,b,...` (`1..16` play IDs), `--defense-pool x,y,...` (`1..16` legacy `.defense.json` or `v2-*` Coverage v2 install IDs), or `--coverage-v2` (all 13 built-in `v2-*` installs; mutually exclusive with `--defense-pool`).
- `--ability-profile default|elite-offense|elite-defense|mismatch-wr-cb|weak-ol`, `--strength-call auto|flip`, `--protection-slide none|left|right|center`, `--diagnostics` (hash-neutral decision reasons).
- Opt-in field conditioning (default preserves center/legacy behavior): `--hash center|left|right`, `--los-yards <1..99>` (enables full-field scrimmage), `--attack-sign 1|-1`, `--full-field`.
- Situation thresholds: `--down <1..4>` (default `1`), `--yards-to-gain <1..99>` (default `10`).
- Output: `--json`, `--output <file>`, `--replays-dir <dir>` (exports up to 3 representative `opengridiron.play-replay` v1 tapes per cell—`median`, `best-offense`, `best-defense`—verifiable via `play-verify`; bounded to `<= 384` replays).

### Metrics and reproducibility

- **Coverage v2 transparency**: each matchup reports `defenseSource` (`coverage-v2` or `playbook`), `coverageV2Active`, bound `coverageDistribution` (for example `3x1+1`), `coverageInstallDigest`, and `CallClassification` labels (`offenseFamily`/`offenseConcepts`, `coverageFamily`/`coverageLook`). Unauthored distributions report `coverageV2Active=false` when falling back to base scrimmage assignments.
- **Outcomes (`outcomes`)**: `successRate` uses the film rule (`40%` of `--yards-to-gain` on 1st down, `60%` on 2nd, `100%` on 3rd/4th; offensive TDs always succeed, turnovers never do); `explosiveRate` counts non-turnover plays `>= 10` yd (run/scramble) or `>= 20` yd (completion); `negativeRate` counts turnovers, sacks, or `netYards < 0`.
- **Target share & separation (`targetShare`)**: `byRead` aggregates throws by `DiagnosticRead` progression number (`read-1`..`read-5`), `checkdown`, or `unknown` (when no `DiagnosticRead` was emitted) with target share, completion rate, YPA, and release/arrival separation; `bySlot` adds `availableSeparationAtRelease` across all eligible offensive receivers at throw release.
- **Timing & paired deltas**: `timeToThrow`, `timeToPressure`, `pocketDuration`, and `completionByPressure` use 60 Hz tick timings and the `2.25 m` pressure threshold. With `--paired-seeds` and multiple defenses, `pairedBaseline` reports descriptive per-seed differences against `defensePool[0]` (`netYardsDelta` distribution and rate deltas) without claiming statistical equivalence or causation.
- **Representative replays (`representatives`)**: each matchup includes up to 3 distinct representative seeds with `finalHash`, a single-rep `calibrateCommand`, a `playCommand` (when using `play`-compatible defaults), and `replayFile` (when `--replays-dir` is supplied).

## P2-Hash ball spots (`play --hash`)

`play --hash left|middle|right` (also `center`) spots the ball on the inbound edge of the professional hash marks
(`±2.8194 m`, 70'9" from each sideline, D-022) and runs a midfield full-field scrimmage. Omitting `--hash` or
passing `middle` keeps the legacy centered drill, digest and hashes. Godot practice accepts the same `--hash`
option. Exhibition games spot each snap authoritatively: a dead ball outside the hashes moves to the nearer hash,
incompletions and replayed downs keep the previous spot, and kickoffs, tries and touchbacks start in the middle.

## Limitations and integration needs

- The scenario can use the seeded drill or an installed authored roster. Formation changes and other football actions are future work.
- Synthetic scenarios use the built-in drill digest. Authored scenarios use the installed pack's gameplay digest.
- Format v1 stores no per-tick snapshots. Projection comparison is exact at tick zero and
  the final tick; intermediate ticks compare commands, events and hashes. A future visual
  replay or film room can add a versioned snapshot cadence.
- Exact replay assumes the same build, runtime, architecture and environment. Cross-platform
  bitwise equality is not promised; use normalized projections and tolerances if M0-09
  observes native differences.
- The CLI performs no authentication, compression, encryption or untrusted-input sandboxing.
  Bound checks protect the process but are not a substitute for a secure transport or pack
  loader.
- `--build-id` and `--environment-id` are controlled-reproduction labels. Do not claim an
  environment was validated merely because a caller supplied matching strings.
