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

## Status after integration

- The M2-04 `Quarterback` landed (`3c69f90`, merged as `2c7e9f6`) and this suite merged as `81aba89`.
- The full Release suite then passed **492/492** on `integration/m2-passing`, including all 53
  passing-scenario tests and the merged M2-04 quarterback suites, with no stand-in present.
- Every table below is filled from that executed run. The stand-in smoke figures that previously
  occupied the benchmark section were superseded and removed; see the limitations note on tuning.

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
| Shotgun | Touch | 40 | 15 | 43 | 11.876 | 0.717 | 7.700 | 2.236 | Caught |
| Shotgun | Bullet | 40 | 15 | 36 | 29.886 | 0.595 | 16.693 | 1.320 | Incomplete |
| Shotgun | Lob | 40 | 15 | 94 | 10.740 | 1.553 | 12.320 | 2.185 | Incomplete |
| UnderCenter | Touch | 19 | 15 | 34 | 8.140 | 0.567 | 4.226 | 1.889 | Caught |
| UnderCenter | Bullet | 19 | 15 | 31 | 29.343 | 0.502 | 13.965 | 1.295 | Incomplete |
| UnderCenter | Lob | 19 | 15 | 44 | 7.219 | 0.733 | 4.025 | 2.432 | Caught |

### Seeded outcome distribution

20 seeds per cell, slant to receiver 3.

| Style | Hands | Caught | Dropped | Incomplete | Out | Catch rate |
|---|---|---:|---:|---:|---:|---:|
| Touch | low 0.05 | 1 | 19 | 0 | 0 | 5.0 % |
| Touch | reference 0.82 | 7 | 13 | 0 | 0 | 35.0 % |
| Touch | high 0.99 | 10 | 10 | 0 | 0 | 50.0 % |
| Bullet | low 0.05 | 0 | 0 | 20 | 0 | 0.0 % |
| Bullet | reference 0.82 | 0 | 0 | 20 | 0 | 0.0 % |
| Bullet | high 0.99 | 0 | 0 | 20 | 0 | 0.0 % |
| Lob | low 0.05 | 0 | 4 | 16 | 0 | 0.0 % |
| Lob | reference 0.82 | 3 | 3 | 14 | 0 | 15.0 % |
| Lob | high 0.99 | 4 | 4 | 12 | 0 | 20.0 % |

The suite asserts structural integrity (every rep terminates in a defined outcome, owners match
phases, skill failures carry `SkillError`) and a deliberately loose monotonic sanity check for hands
and quarterback accuracy. The recorded rates, not a timing or rate threshold, are the calibration
evidence.

**Calibration finding recorded, not tuned:** bullet passes at 13-17 m land roughly 1.3 m from the
receiver and every seeded bullet rep resolves `Incomplete`, independent of hands quality. Touch and
lob respond to hands as expected. This is evidence that the provisional M2-04 bullet dispersion
constants are miscalibrated, and it is reported rather than silently retuned; the M2-04 handoff
declares its style and dispersion constants provisional tuning.

### Moving and unreachable throws

| Scenario | Outcome | Release offset m | Displacement m | Release m/s | Flight s |
|---|---|---:|---:|---:|---:|
| Stationary touch | Caught | 0.256 | 0 | 12.010 | 0.733 |
| Moving touch | Dropped | 0.256 | 1.623 | 11.384 | 0.750 |
| Unreachable target | OutOfBounds | 0.256 | 0 | 28.462 | 2.773 |

Release offset is the planar distance between the released ball and the quarterback's post-move
position at the release tick. The unreachable target (-54, 24, 3.9) stays inside the release speed
cap, flies 2.773 s and leaves the practice bounds without ever being caught.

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

### Integrated baseline

Recorded from a Release run with no debugger after the real M2-04 quarterback landed, on the
integration tip. Runtime 10.0.3, win-x64, stopwatch 10 MHz. The prior stand-in smoke figures were
superseded by this run and removed: the real quarterback plans throws with a bounded golden-section
search, so full-repetition times rose from the smoke run's ~1.15 ms to ~7.4 ms per rep, which is
still far inside a 16.67 ms tick budget spread over a ~100-145 tick rep.

| Scenario | Ops | Wall ms | p50 us | p95 us | p99 us | Allocated bytes | Bytes/op |
|---|---:|---:|---:|---:|---:|---:|---:|
| 22 players, route and possession tick | 2,000 | 28.80 | 12.90 | 15.70 | 19.50 | 6,139,712 | 3,069.86 |
| 22-player snapshot construction with ball | 2,000 | 11.04 | 5.30 | 6.50 | 8.30 | 5,344,000 | 2,672.00 |
| 22-player full rep, snap-pass-resolve | 100 | 746.02 | 7,391.60 | 8,236.90 | 8,401.30 | 68,707,808 | 687,078.08 |
| 5-player full rep, snap-pass-resolve | 100 | 696.99 | 6,956.90 | 6,986.20 | 7,614.40 | 25,001,128 | 250,011.28 |

Across two consecutive runs the full-rep p50 stayed within a few percent (7,391-7,469 us); the
22-player route/possession tick remained ~13 us p50. Allocation totals were stable run to run. No
test fails on elapsed time or allocator noise; the 5-player rep is dominated by the fixed
pass-planning cost rather than roster size.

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

- Acceptance execution evidence now exists against the complete kernel (492/492 Release suite on
  the integrated tip). The quarterback's style, dispersion and preparation constants remain
  provisional tuning: the recorded bullet distribution (0 % catch at every hands level) is the
  standing calibration finding, deliberately not retuned by this suite.
- One authored test suite cannot validate presentation timing, animation selection, camera, audio or
  Godot attachment. Those remain client/M2-07 evidence.
- Seeded distributions are sampled at 15-40 repetitions per cell and are not statistical
  guarantees. The assertions check determinism and broad skill ordering, not tuning targets.
- Exact replay remains scoped to the same build, environment and applied commands, consistent with
  the frozen contract. Mid-repetition checkpoint restore is deliberately out of scope.
- Impossible-target scenarios use in-bounds spots that exceed practical throw range; out-of-bounds
  targets are treated as invalid external input by the authority.
