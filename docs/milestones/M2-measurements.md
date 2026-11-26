# M2 passing scenarios and measurements

Independent evidence for M2-08 (the brief's tests row). The suite exercises the public
`PassingDrill` contract only: `Create`, `RouteFor`, `RouteWaypoints`, typed
`CommandEnvelope.Ball` intents, `MatchSnapshot.Passing`, `AdvanceOneTick`,
`AdvanceReplayTick` and `ComputeStateHash`. It owns no production code and does not change the
frozen passing contract.

## Status at authoring time

- Frozen contract base: `f7badb5` (`integration/m2-passing`). This change is based on the lead's
  integration tip `c90dc90`, which adds the drill, passing runtime, snap/possession helpers, authored
  routes, swept catching, deterministic football physics, typed replay and state hashing.
- That tip still references the M2-04 `Quarterback` helper. Its source had not been delivered to this
  worktree when the suite was authored.
- **The committed suite has therefore not been executed against the complete real passing kernel.**
  It was compiled and smoke-run against the integrated runtime, routes, catching and physics with a
  local, uncommitted `Quarterback` stand-in only. The stand-in is not part of this change and is not
  gameplay evidence.
- Smoke result with that stand-in: 53 passing-scenario tests passed and the full Release suite
  passed 446/446. The committed measurement tables below remain `pending`; do not treat the
  stand-in run as M2 acceptance. Rerun with the real M2-04 helper and fill the tables.
- When the dependent helper lands, run the commands below and replace every `pending` cell with the
  actual values printed by the measurement and benchmark tests. Do not report this suite as passing
  until it has actually built and run against the complete kernel.

## Commands

```powershell
dotnet test tests/OpenGridiron.Tests/OpenGridiron.Tests.csproj -c Release `
  --filter "FullyQualifiedName~OpenGridiron.Tests.PassingScenarios"

dotnet test tests/OpenGridiron.Tests/OpenGridiron.Tests.csproj -c Release `
  --filter "FullyQualifiedName~PassingMeasurementsTests|FullyQualifiedName~PassingBenchmarks" `
  --logger "console;verbosity=detailed"
```

## Scenario coverage

| Area | Independent assertions |
|---|---|
| Ready | Passing state exists at tick zero, phase `Ready`, no owner, ball at the center snap spot, zero velocity, stable across idle ticks. |
| Snap | Shotgun and under-center both publish `SnapStarted` / `SnapCompleted` / `PossessionAcquired`, finish within the bounded snap window, and give exactly the quarterback singular possession. |
| Hold | While the quarterback sprints laterally, the held ball follows the post-move hand every tick and the owner stays player 1. |
| Prepare and release | `PassPreparing` precedes `PassReleased`; release starts the `InFlight` phase at the committed release tick; release position is sampled from the quarterback's post-move pose, not his pre-snap pose. |
| Catch | Reference seeds produce caught repetitions with a receiver owner, `CatchCompleted`, finite diagnostics and a terminal `PracticeRepEnded`. |
| Drop | Low-hands seeds produce `Dropped` repetitions with `CatchFailed`, `CatchReason.SkillError` and no owner. |
| Incomplete and out of bounds | Missed trajectories terminate as `Incomplete` or `OutOfBounds`, ground/out events precede rep end and the ball is unowned. |
| Manual target | A pass with no receiver and an in-bounds absolute spot is legal and keeps `Diagnostics.Target` null. |
| Impossible target | In-bounds but unreachable spots stay inside the quarterback velocity cap, remain finite and are never caught. |
| Moving quarterback | A moving throw releases from the actual post-move hand and still terminates. |
| Routes | All nine authored polylines are finite, bounded, distinct and at least two waypoints; default receivers 3/4/5 map to primary/streak/curl; all five eligible IDs (3-7) resolve; every primary route moves its receiver, and the default routes follow their first usable segment. |
| Movement constraints | Receiver positions stay finite and inside the practice bounds; speed stays under the field-scale cap; the default slant/streak/curl paths are distinct. |
| Roster | Player counts 3, 5, 7 and 22 build authoritative rosters; 2 and 23 are rejected; the 22-player drill snaps, passes and resolves with players 3-7 eligible. |
| Invalid actions | Pass or snap in the wrong phase is rejected without advancing state or changing the ball; malformed ball intents are rejected at admission; ineligible receivers are rejected. |
| Replay | A recorded snap/hold/pass/catch rep replays every tick with identical players, passing snapshot, events, applied commands and state hashes; a pass before snap is rejected; the terminal outcome is preserved. |
| Hashing | Same seed and script produce identical hash sequences; changing only the ball phase/flight changes the hash. |

## Deterministic measurements

Fill from `PassingMeasurementsTests` after integration. `pending` is deliberate: this document must
not claim numbers that were not executed.

### Snap, preparation and flight

| Snap | Style | Snap ticks | Prep ticks | Flight ticks | Release m/s | Flight s | Throw m | Closest m | Outcome |
|---|---|---:|---:|---:|---:|---:|---:|---:|---|
| Shotgun | Touch | pending | pending | pending | pending | pending | pending | pending | pending |
| Shotgun | Bullet | pending | pending | pending | pending | pending | pending | pending | pending |
| Shotgun | Lob | pending | pending | pending | pending | pending | pending | pending | pending |
| UnderCenter | Touch | pending | pending | pending | pending | pending | pending | pending | pending |
| UnderCenter | Bullet | pending | pending | pending | pending | pending | pending | pending | pending |
| UnderCenter | Lob | pending | pending | pending | pending | pending | pending | pending | pending |

### Seeded outcome distribution

20 seeds per cell, slant to receiver 3.

| Style | Hands | Caught | Dropped | Incomplete | Out | Catch rate |
|---|---|---:|---:|---:|---:|---:|
| Touch | low 0.05 | pending | pending | pending | pending | pending |
| Touch | reference 0.82 | pending | pending | pending | pending | pending |
| Touch | high 0.99 | pending | pending | pending | pending | pending |
| Bullet | low 0.05 | pending | pending | pending | pending | pending |
| Bullet | reference 0.82 | pending | pending | pending | pending | pending |
| Bullet | high 0.99 | pending | pending | pending | pending | pending |
| Lob | low 0.05 | pending | pending | pending | pending | pending |
| Lob | reference 0.82 | pending | pending | pending | pending | pending |
| Lob | high 0.99 | pending | pending | pending | pending | pending |

The suite asserts structural integrity (every rep terminates in a defined outcome, owners match
phases, skill failures carry `SkillError`) and a deliberately loose monotonic sanity check for hands
and quarterback accuracy. The recorded rates, not a timing or rate threshold, are the calibration
evidence.

### Moving and unreachable throws

| Scenario | Outcome | Release offset m | Displacement m | Release m/s | Flight s |
|---|---|---:|---:|---:|---:|
| Stationary touch | pending | pending | 0 | pending | pending |
| Moving touch | pending | pending | pending | pending | pending |
| Unreachable target | pending | pending | 0 | pending | pending |

## Advisory benchmark

`PassingBenchmarks` prints wall-clock percentiles and per-thread allocated bytes for:

| Scenario | Ops |
|---|---:|
| 22 players, route and possession tick | 2,000 |
| 22-player snapshot construction with ball | 2,000 |
| 22-player full repetition, snap-pass-resolve | 100 |
| 5-player full repetition, snap-pass-resolve | 100 |

No test fails on elapsed time, allocator noise or host speed. Record the output from a Release run
with no debugger and fill a table here. A 60 Hz tick budget is 16.67 ms; the existing M1 suite showed
22-player movement ticks in the tens of microseconds on the authoring host, so passing should retain
substantial real-time headroom, but that must be measured rather than assumed.

### Harness smoke run, not acceptance evidence

The benchmark harness was exercised on `c90dc90` with the integrated runtime, routes, catching and
real football physics, but with the local uncommitted quarterback stand-in. Runtime 10.0.3, win-x64,
Release, stopwatch 10 MHz:

| Scenario | Ops | Wall ms | p50 us | p95 us | p99 us | Allocated bytes | Bytes/op |
|---|---:|---:|---:|---:|---:|---:|---:|
| 22 players, route and possession tick | 2,000 | 28.43 | 13.10 | 14.20 | 15.00 | 6,139,712 | 3,069.86 |
| 22-player snapshot construction with ball | 2,000 | 10.73 | 5.20 | 5.90 | 6.30 | 5,344,000 | 2,672.00 |
| 22-player full rep, snap-pass-resolve | 100 | 113.07 | 1,147.50 | 1,631.70 | 1,992.70 | 45,160,688 | 451,606.88 |
| 5-player full rep, snap-pass-resolve | 100 | 37.98 | 363.20 | 386.30 | 1,033.60 | 15,911,152 | 159,111.52 |

These figures are **not** acceptance evidence: the quarterback stand-in and therefore release
timing, flight planning and repetition length differ from the real M2-04 helper. They only show that
the benchmark, 22-player scenario and allocation accounting execute end to end. Wall time also
varied materially between runs on the same host. Rerun after the real helper lands and replace this
table with the frozen baseline.

## API assumptions checked by the suite

- `PassingDrill` is public in `OpenGridiron.Simulation.Passing` with the frozen
  `Create(PassingOptions?)`, `RouteFor(PassingOptions, PlayerId)` and
  `RouteWaypoints(RouteKind)` signatures.
- The quarterback is player/controller 1, the center is player 2 and eligible receivers are players
  3 through 7. Only the quarterback has an external controller binding.
- `PassingOptions` uses named construction in the tests, so later additions with defaults
  (`SnapDepthMeters`, `SnapTimingMultiplier`, `StartWithPossession`) do not break the suite.
- Ball actions are admitted/executed only in their legal phase. Illegal commands may be rejected at
  admission or execution; the tests accept either as long as the committed state does not change.
- `ComputeStateHash` includes passing state; `CaptureCheckpoint`/`RestoreCheckpoint` mid-repetition
  is not required by the frozen contract and is not exercised.

## Test files

- [`PassingScenario.cs`](../../tests/OpenGridiron.Tests/PassingScenarios/PassingScenario.cs)
- [`PassingLifecycleTests.cs`](../../tests/OpenGridiron.Tests/PassingScenarios/PassingLifecycleTests.cs)
- [`PassingRouteTests.cs`](../../tests/OpenGridiron.Tests/PassingScenarios/PassingRouteTests.cs)
- [`PassingOutcomeTests.cs`](../../tests/OpenGridiron.Tests/PassingScenarios/PassingOutcomeTests.cs)
- [`PassingReplayTests.cs`](../../tests/OpenGridiron.Tests/PassingScenarios/PassingReplayTests.cs)
- [`PassingMeasurementsTests.cs`](../../tests/OpenGridiron.Tests/PassingScenarios/PassingMeasurementsTests.cs)
- [`PassingBenchmarks.cs`](../../tests/OpenGridiron.Tests/PassingScenarios/PassingBenchmarks.cs)

## Limitations

- No acceptance execution evidence yet. The M2-04 quarterback helper was not present in the
  integration branch; the suite ran only with a local stand-in for harness validation.
- One authored test suite cannot validate presentation timing, animation selection, camera, audio or
  Godot attachment. Those remain client/M2-07 evidence.
- Seeded distributions are sampled at 15-40 repetitions per cell and are not statistical
  guarantees. The assertions check determinism and broad skill ordering, not tuning targets.
- Exact replay remains scoped to the same build, environment and applied commands, consistent with
  the frozen contract. Mid-repetition checkpoint restore is deliberately out of scope.
- Impossible-target scenarios use in-bounds spots that exceed practical throw range; out-of-bounds
  targets are treated as invalid external input by the authority.
