# M4-05 independent play scenarios and measurements

Status: executed on `t3/m4-05-scenarios2` (base commit `885b416`). This document records independent
evidence for the M4 11v11 play slice produced only through the public play drill and headless CLI surface.
It does not restate the policy design; see `M4-intelligence-contract.md` and `M4-playbook.md`.

## Purpose

M4-05 verifies four claims independently of the production policy tests:

1. Both committed offenses run a complete 11v11 repetition against all three committed coverage
   definitions, through the M3 contact/ball pipeline, with every participant publishing an assignment.
2. The quarterback's committed read `(decision, target slot)` varies with the coverage shell under an
   identical seed, across shell matrices and seeded batches.
3. The read has no defensive-assignment channel: re-serializing a defensive fixture with different
   assignment depths, while slots, alignments and coverage targets stay identical, does not change the
   read.
4. The CLI play/play-verify replay contract accepts a recorded terminal tape and rejects a tape whose
   final tick was removed.

All observations come from committed `MatchSnapshot` projections, ordered `SimulationEvent` lists and
`MatchRunner.ComputeStateHash()` values. The harness does not read policy internals and does not mutate
authority state.

## Harness and matrix

`tests/OpenGridiron.Tests/IntelligenceScenarios/PlayScenario.cs` discovers the repository root the same
way `IntelligencePlay/PlayIntegrationTests.cs` does, loads the committed fixtures from
`content/base/plays`, advances one tick at a time until `ContactRepState.Ended` or the CLI tape bound of
900 ticks, and retains each tick's snapshot, events and hash. It summarizes ticks, committed decision,
target slot, outcome event, down/contest/fumble counts, assignment-row counts and per-slot accumulated
planar movement.

The full-play matrix is:

- offenses: `shotgun-slants`, `shotgun-verticals`;
- defenses and matching shells: `cover1`/Man, `cover2`/Cover2, `cover3`/Cover3;
- seeds: 1, 2, 3, 4, 5;
- 2 × 3 × 5 = 30 repetitions.

## Executed results

### Terminal and assignment coverage

| Offense | Defense/shell | Reps | Tick range | Outcomes |
|---|---|---|---|---|
| shotgun-slants | cover1/Man | 5 | 480 | 3 `CatchFailed`, 2 `PracticeRepEnded` |
| shotgun-slants | cover2/Cover2 | 5 | 267-480 | 3 `CatchFailed`, 1 `BallRecovered`, 1 `PracticeRepEnded` |
| shotgun-slants | cover3/Cover3 | 5 | 245-480 | 2 `BallRecovered`, 3 `PracticeRepEnded` |
| shotgun-verticals | cover1/Man | 5 | 246-485 | 2 `BallRecovered`, 3 `PracticeRepEnded` |
| shotgun-verticals | cover2/Cover2 | 5 | 485 | 2 `CatchFailed`, 3 `PracticeRepEnded` |
| shotgun-verticals | cover3/Cover3 | 5 | 485 | 2 `CatchFailed`, 3 `PracticeRepEnded` |

Across all 30 repetitions:

- 30/30 reached the terminal contact state; 30/30 published exactly one `PracticeRepEnded` and it was on
  the final tick.
- 13,329 ticks were committed; 13,329 per-tick hashes plus 30 initial hashes were validated as non-empty
  lowercase SHA-256. 13,329 × 22 = 293,238 assignment rows were observed, exactly 22 on every tick.
- 30/30 released at least one pass (`PassReleased` count 1 each) and the ball left the quarterback's
  possession. No repetition terminated while the quarterback still held the ball.
- No player left the configured practice bounds, and the largest measured per-tick planar displacement
  was 0.1583 m against the M3 budget of 0.5 m/tick + 1e-4 m.
- Event totals: 0 `CarrierDowned` (downs), 30 `CatchOpportunity` (one contest opportunity per
  repetition), 0 `FumbleForced`. The narrow scripted outcomes are a limitation, not a claim that those
  paths are unreachable.

Representative per-slot accumulated movement (slot 0 = QB, slots 0-10 offense, 11-21 defense) for
`shotgun-slants` against `cover1` at seed 42, reported by the harness:

| Slot | m | Slot | m | Slot | m | Slot | m |
|---|---|---|---|---|---|---|---|
| 0 | 8.50 | 6 | 13.88 | 12 | 13.92 | 18 | 15.39 |
| 1 | 7.61 | 7 | 10.03 | 13 | 13.47 | 19 | 18.99 |
| 2 | 7.40 | 8 | 11.26 | 14 | 15.50 | 20 | 28.66 |
| 3 | 14.60 | 9 | 13.03 | 15 | 19.24 | 21 | 22.20 |
| 4 | 15.11 | 10 | 12.94 | 16 | 12.86 | | |
| 5 | 19.72 | 11 | 14.55 | 17 | 7.58 | | |

### Read variation

The committed read is the final published `DecisionTrace` plus the target slot (target player ID minus
one; `-1` when no pass target exists). At seed 42 the same offense produces at least two distinct reads
across the shells:

| Offense | Man | Cover2 | Cover3 | Distinct reads |
|---|---|---|---|---|
| shotgun-slants | `Throw/2` | `Throw/3` | `Throw/2` | 2 |
| shotgun-verticals | `Throw/2` | `Throw/2` | `Throw/5` | 2 |

The 20-seed batch (seeds 1-20 per offense and shell; 120 repetitions total) distribution was:

| Offense | Shell | Committed reads (count of 20) | Distinct |
|---|---|---|---|
| shotgun-slants | Man | `Throw/2` × 20 | 1 |
| shotgun-slants | Cover2 | `Throw/3` × 20 | 1 |
| shotgun-slants | Cover3 | `Throw/2` × 20 | 1 |
| shotgun-verticals | Man | `Throw/2` × 20 | 1 |
| shotgun-verticals | Cover2 | `Throw/2` × 20 | 1 |
| shotgun-verticals | Cover3 | `Throw/5` × 20 | 1 |

Each offense has two distinct reads across the shell set, satisfying the M4 shell-sensitivity claim.
The distributions are perfectly stable within a shell over these seeds, so this evidence demonstrates
shell dependence but not seed-to-seed read spread.

For example, the CLI prints target player ID 6 for the verticals/Cover3 seed-42 read, which is target
slot 5 in the table above.

### Assignment-blindness by construction

Each committed defensive fixture was re-serialized to a temporary file with every assignment's
`depthMeters` set to 5, while slots, alignments, kinds, routes, coverage targets and zone centers stayed
identical. The value 5 is semantics-neutral for these fixtures: it is below the defense policy's 10 m
deep-half threshold and is unused by man coverage and rush assignments, so only the serialized assignment
metadata changes. The loader accepted both documents and their digests differ:

| Defense | Original digest | Re-serialized digest |
|---|---|---|
| cover1 | `cdc2db6e07ccf1c046fb6eb0e1081346cdb49cbd237fcc665cb5f8ff52aa59c7` | `5815c6637e0513fe40cddced764aee61983101a5e09f9baff5a8bd172c2e789c` |
| cover2 | `a2afd475b2a6c6e4e56762d1e68028f76235ed08eda4d067b5dbbd55298c129c` | `d52f604bcce71756a15a51d88bf0582ce11fbcf5ebd09b12deb69f03eb546398` |
| cover3 | `8fac200926ae7644e4a304af00c36df862ab2a59eaf34ed7ea922310e0bf920e` | `11a5c6cff325ef4e404f3a7a5a2a3310febdf39ba958c9c7cdce2a37155ebc19` |

For all 2 offenses × 3 shells × 5 seeds = 30 paired repetitions, the committed decision and target slot
were identical between the original and re-serialized defensive playbooks. This is the adversarial
counterpart to the code-level contract: a defensive-assignment channel through the re-serialized fields
would have changed at least one read.

### Replay

The tests run the `play` and `play-verify` commands in-process through the public `CliApplication.Run`
entry point with temporary tapes under `Path.GetTempPath()`:

1. `play --offense shotgun-verticals --defense cover3 --shell cover3 --seed 42 --plays-root
   content/base/plays --output <temp> --json` exits 0 and writes a tape.
2. The direct CLI run recorded 485 ticks, `decision=Throw`, target player ID 6, outcome
   `PracticeRepEnded`, final hash
   `33ba6c827b3642fd2276980116516dac637b769eeadcd96c800785b7169f45f9`.
3. `play-verify <temp>` exits 0 and prints
   `PLAY_VERIFY_OK decision=Throw target=6 outcome=PracticeRepEnded ticks=485
   sha256=33ba6c827b3642fd2276980116516dac637b769eeadcd96c800785b7169f45f9`.
4. Removing the last element of the tape's `ticks` array via a JSON rewrite and re-running
   `play-verify` exits 1 (`CliExitCodes.VerificationFailed`) with
   `Play replay is not a complete repetition: expected exactly one terminal rep end on the final tick.`

The test assembly has no `InternalsVisibleTo` grant from `OpenGridiron.Cli` on this branch, so the replay
tests drive the public CLI application entry point rather than calling the internal `PlayCli` methods
directly. The command parsing, tape writing, replay execution and exit codes are the same production
path; only the OS process boundary is not exercised.

## Commands and results

Executed in the `scenarios2` worktree:

```powershell
dotnet test tests/OpenGridiron.Tests/OpenGridiron.Tests.csproj -c Release
dotnet format tests/OpenGridiron.Tests/OpenGridiron.Tests.csproj --no-restore
dotnet format tests/OpenGridiron.Tests/OpenGridiron.Tests.csproj --no-restore --verify-no-changes
dotnet run --project src/OpenGridiron.Cli -c Release -- play --offense shotgun-verticals \
  --defense cover3 --shell cover3 --seed 42 --plays-root content/base/plays --output <temp> --json
dotnet run --project src/OpenGridiron.Cli -c Release -- play-verify <temp>
```

Observed:

- full Release suite: 882 passed, 0 failed, 0 skipped in 16 s (847 pre-existing tests plus 35 new
  M4-05 cases);
- `dotnet format ... --verify-no-changes`: exit 0;
- CLI record and verify: exit 0 with the hash and 485 ticks above;
- truncated tape verify: exit 1 from the replay test.

New test cases: 30 full-play theory cases, 3 read-variation cases (fixed shell matrix, 20-seed batch,
assignment blindness) and 2 replay cases.

## Limitations

- The drill uses the scripted quarterback (`ScriptedQuarterback = true`); these are policy reads, not
  human decisions.
- Only two offenses and three pure coverage definitions are measured, with one shell per definition.
  Read distributions are stable within each shell over the 20 seeds, so the evidence proves shell
  dependence rather than broad seed-to-seed variation.
- The 30-repetition matrix produced no downs and no fumbles, and every repetition released a pass.
  Sack, pressure-ending, fumble and downed-carrier termination paths are therefore not measured here.
- Defenders have no route prediction, anticipation or disguise; the assignment-blindness test changes
  only `depthMeters` to a semantics-neutral value. It proves no decision channel through that
  re-serialization, not the absence of every conceivable shared-state channel; code inspection remains
  the primary argument for bounded perception.
- Replay is in-process through `CliApplication.Run`, not a subprocess invocation of `Program.Main`.
- No client film-overlay evidence, visual review or human gameplay review is included; those remain
  M4-06/M4-07 and outstanding human review.
- Durations are single-machine observations, not a performance benchmark.
