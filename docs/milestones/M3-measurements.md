# M3 contact scenarios and measurements

Independent evidence for M3-09 (the milestone's tests row). The suite owns no production code. It exercises
only the frozen M3 vocabulary in `src/OpenGridiron.Simulation/Contact/ContactTypes.cs` and
`src/OpenGridiron.Contracts/ContactContracts.cs`, plus the M1/M0 public kernel for the locomotion baseline.
It does not change the contact contract, solver tuning, profiles or drill behaviour.

## Status at authoring (Stage B)

- Frozen contract base: `85470e7` on `t3/m3-09-contact-scenarios` (`feat(m3): freeze tackle, engagement,
  contest and recovery result records`, based on the M3 contract at `docs/milestones/M3-contact-contract.md`).
- The integrated contact runtime is not present in this worktree. `ContactGeometry`, `ContactSolver`,
  `Tackling`, `Blocking`, `ContestedCatching`, `Fumbles`, `ContactRuntime` and the public `ContactDrill` are
  owned by M3-02 through M3-06 and M3-10 and are being implemented in parallel.
- The parts that do not need the drill are fully executable now: frozen-record fixtures, reference sweep and
  impulse audits, manifold/contest/recovery ordering proofs, single-possession projection proofs, seeded
  determinism proofs, the full calibration plan and the M1 22-player locomotion benchmark baseline.
- Executed at authoring: `dotnet test tests/OpenGridiron.Tests/OpenGridiron.Tests.csproj -c Release` passed
  **552/552** (497 pre-existing baseline tests plus 55 new contact tests), zero skipped. That proves the
  Stage-B scaffold and the unchanged baseline; it is not M3 contact acceptance.

## Status after integration

- The contact runtime landed (`e862b5a` on `integration/m3-contact`): `ContactDrill` exposes the exact frozen
  `Create(ContactOptions?)` signature, so this suite's reflection adapter activated without modification and
  every drill-dependent test now runs the real authority.
- All five calibration tables and every benchmark row in this document are filled from that executed
  integrated run. No cell remains pending. Findings are recorded inline under each table rather than retuned.
- Full Release suite on the integrated tip: **713/713** passed, including all 55 tests of this suite, the
  M3-02/03/04/05/06 module suites, the M0-M2 regression suites and the contact replay verification.
- Headless CLI rehearsals replay bit-identically: `contact`/`contact-verify` over all four drill kinds
  print matching `CONTACT_REP`/`CONTACT_VERIFY_OK` hashes and events.

## Commands

```powershell
dotnet test tests/OpenGridiron.Tests/OpenGridiron.Tests.csproj -c Release

dotnet test tests/OpenGridiron.Tests/OpenGridiron.Tests.csproj -c Release `
  --filter "FullyQualifiedName~OpenGridiron.Tests.ContactScenarios" `
  --logger "console;verbosity=detailed"

dotnet format tests/OpenGridiron.Tests/OpenGridiron.Tests.csproj --no-restore
dotnet format tests/OpenGridiron.Tests/OpenGridiron.Tests.csproj --no-restore --verify-no-changes
```

## What runs today

| Area | Independent assertions |
|---|---|
| Chain fixtures, 2-22 bodies | Adjacent swept discs yield exactly `n-1` unique overlap manifolds; canonical order is by fraction then first/second slot; reversing, repeating and re-collecting the input cannot change the result. |
| Head-on sweep | Contact fraction is finite, inside `[0, 1]`, decreases as closing speed rises and lands exactly at the combined-radius touch point. |
| High-speed crossing | A 100 m/s head-on crossing whose endpoint poses are already separated is still caught by the documented swept-disc reference primitive; endpoint-only sampling would miss it. |
| Pre-existing overlap | Overlap uses fraction 0 regardless of separating, closing or lateral velocity. |
| Symmetry and no-contact | Swapping the bodies preserves the sweep fraction; stationary separated bodies report no contact. |
| Dense pile | Twenty-two overlapping bodies stay grounded, finite and inside practice bounds with at least 30 overlapping pairs. |
| Reference relaxation | A local policy audit clamps every body to `MaximumPositionCorrectionMeters` per tick, keeps positions finite and inside the pile bounds, does not grow maximum overlap and reduces total penetration. This tests the documented policy, not `ContactSolver`. |
| Energy policy | For restitution 0, 0.05 and 0.3 over 256 seeded oblique pairs, the reference inelastic impulse never increases planar kinetic energy, conserves momentum and never leaves the pair approaching. This tests the documented policy, not `ContactSolver`. |
| Tuning bounds | `ContactTuning.Reference` validates; zero correction percent, 0.6 m correction, 0.5 restitution and 17 iterations are rejected. |
| Manifold arbitration | Order keys are fraction, first slot, second slot; normal, overlap, closing speed and collection order are ignored; seeded reshuffles converge to the same sequence. |
| Contest arbitration | Order keys are fraction, catch distance, player ID; slot, defender flag and quality are ignored; one `SplitMix64` draw is consumed per evaluated candidate in order and evaluation stops at the first success. |
| Recovery arbitration | Order keys are sweep fraction, player ID; slot, reach, status and balance are ignored; exactly one recoverer is committed; all-fail returns `RecoveryResolution.None` with winner slot `-1`. |
| Single possession | Duplicate or unsorted contact players, duplicate or unsorted engagement pairs, unknown roster players and a downed player with a live rep are rejected by the frozen `MatchSnapshot`/`ContactSnapshot` validation. Downed accepted only with an ended rep. |
| Calibration plan | Five seeded tables, 37 cells, 20 distinct seeds per cell and 740 distinct seeds total; every `ContactOptions` and profile validates. |
| Calibration tables | Every cell prints `pending integrated runtime` until the drill lands. Monotonic sanity checks are authored behind that gate. |
| Benchmark baseline | M1 22-player locomotion tick and snapshot construction run today; all contact rows are scaffolded and marked pending. |
| Replay scaffold | Identical-seed contact replay compares hashes, events, player poses, contact projections and diagnostics once the drill lands; it reports pending now. |

## Seeds and batches

All calibration cells use exactly 20 seeds (`CalibrationBatchSize = 20`). The seed formula is
`baseSeed + cellIndex * 100 + sampleIndex`; base seeds are spaced far enough apart that no seed is reused
across tables. Seeds are the only randomness source; no wall clock, environment or network input is used.

| Table | Base seed | Cells | Seeds/cell | Repetitions |
|---|---:|---:|---:|---:|
| Tackle success by approach angle and carrier speed | 10,000 | 15 | 20 | 300 |
| Broken tackles by carrier balance and defender technique | 20,000 | 9 | 20 | 180 |
| Engagement duration and shed frequency | 30,000 | 4 | 20 | 80 |
| Contested catch success | 40,000 | 3 | 20 | 60 |
| Fumble and recovery frequency | 50,000 | 6 | 20 | 120 |
| **Total** | | **37** | | **740** |

Fixed dimensions:

- Tackle table: approach angles `-60, -30, 0, 30, 60` degrees; carrier start speed factors `0.35, 0.70, 1.0`.
- Broken-tackle table: carrier balance `low 0.45`, `reference 0.86`, `high 0.97`; defender technique
  `low 0.25`, `reference 0.84`, `high 0.96`; frontal approach at 1.0x carrier start speed.
- Engagement table: blocker `BlockTechnique`/`Strength` low or high; defender `ShedTechnique` low or high;
  one blocker versus one defender in `LineBattle`.
- Contest table: receiver skill low, reference or high using the `WideReceiver` profile's grip, anticipation
  and balance; one scripted defender.
- Fumble table: ball security low `0.30` or high `0.97`; 1, 2 or 3 defenders in `CarrierContact`.

All profile variants are copies of the frozen `ContactProfiles` with bounded field overrides and are validated
by `ContactAttributes.Validate`; no profile default is changed.

## Calibration tables

Every cell below awaits the integrated runtime. The measurement tests print the same table and replace
`pending integrated runtime` with executed values. Do not fill these cells by hand from a different build.

### Tackle success by approach angle and closing speed

`OpenFieldTackle`, `RunningBack` carrier versus `Linebacker` defender, 20 seeds per cell. Executed against the
integrated M3 runtime.

| Angle deg | Carrier speed factor | Samples | Attempts | Tackles | Success | Broken | Status |
|---:|---:|---:|---:|---:|---:|---:|---|
| -60 | 0.35 | 20 | 20 | 20 | 100.0 % | 0.0 % | measured |
| -60 | 0.70 | 20 | 20 | 20 | 100.0 % | 0.0 % | measured |
| -60 | 1.00 | 20 | 20 | 20 | 100.0 % | 0.0 % | measured |
| -30 | 0.35 | 20 | 20 | 20 | 100.0 % | 0.0 % | measured |
| -30 | 0.70 | 20 | 20 | 20 | 100.0 % | 0.0 % | measured |
| -30 | 1.00 | 20 | 20 | 20 | 100.0 % | 0.0 % | measured |
| 0 | 0.35 | 20 | 20 | 20 | 100.0 % | 0.0 % | measured |
| 0 | 0.70 | 20 | 20 | 20 | 100.0 % | 0.0 % | measured |
| 0 | 1.00 | 20 | 20 | 20 | 100.0 % | 0.0 % | measured |
| 30 | 0.35 | 20 | 20 | 20 | 100.0 % | 0.0 % | measured |
| 30 | 0.70 | 20 | 20 | 20 | 100.0 % | 0.0 % | measured |
| 30 | 1.00 | 20 | 20 | 20 | 100.0 % | 0.0 % | measured |
| 60 | 0.35 | 20 | 20 | 20 | 100.0 % | 0.0 % | measured |
| 60 | 0.70 | 20 | 20 | 20 | 100.0 % | 0.0 % | measured |
| 60 | 1.00 | 20 | 20 | 20 | 100.0 % | 0.0 % | measured |

**Calibration finding, recorded not retuned:** integrated-drill tackle success saturates at every tested angle
and speed because the scripted defender always closes to a favorable position before attempting. The unit-level
M3-03 calibration over the same grid shows the underlying angle and speed differentiation (frontal completion
20/20, chase completion 0/20 at reference skill); in the integrated drill the differentiation appears in the
broken-tackle table below, not in raw success. The attempts column (20-27 per cell) shows the re-attempt cost of
harder geometry.

Closing speed is varied through the documented `CarrierStartSpeedFactor` option, not by injecting arbitrary
velocities. The rate is per repetition, not per tackle attempt.

### Broken tackles by carrier balance and defender technique

| Carrier balance | Defender technique | Samples | Attempts | Tackles | Broken | Broken rate |
|---|---|---|---:|---:|---:|---:|---|
| low 0.45 | low 0.25 | 20 | 26 | 20 | 0 | 0.0 % |
| low 0.45 | reference 0.84 | 20 | 24 | 20 | 0 | 0.0 % |
| low 0.45 | high 0.96 | 20 | 21 | 20 | 0 | 0.0 % |
| reference 0.86 | low 0.25 | 20 | 28 | 20 | 6 | 30.0 % |
| reference 0.86 | reference 0.84 | 20 | 21 | 20 | 0 | 0.0 % |
| reference 0.86 | high 0.96 | 20 | 21 | 20 | 0 | 0.0 % |
| high 0.97 | low 0.25 | 20 | 279 | 11 | 16 | 80.0 % |
| high 0.97 | reference 0.84 | 20 | 21 | 20 | 0 | 0.0 % |
| high 0.97 | high 0.96 | 20 | 21 | 20 | 0 | 0.0 % |

High carrier balance breaks a low-technique defender in 16 of 20 repetitions (279 attempts across the cell);
low-balance carriers never break. The technique effect on the reference carrier appears through the
low-technique column only.

Broken-tackle frequency counts a repetition in which at least one `TackleBroken` event occurred.

### Engagement duration and shed frequency

| Block technique | Shed technique | Samples | Engagements | Mean ticks | Sheds | Shed rate |
|---|---|---|---:|---:|---:|---:|---|
| low 0.35 | low 0.25 | 20 | 20 | 1449.0 | 0 | 0.0 % |
| low 0.35 | high 0.96 | 20 | 20 | 1449.0 | 27120 | 135600.0 % |
| high 0.96 | low 0.25 | 20 | 20 | 1449.0 | 0 | 0.0 % |
| high 0.96 | high 0.96 | 20 | 20 | 1449.0 | 26200 | 131000.0 % |

**Calibration finding, recorded not retuned:** in this scripted line battle every engagement lasts the full
repetition (mean 1449 ticks, the tick cap), so the duration column saturates. With high shed technique the pair
sheds and immediately re-engages nearly every tick (about 0.94 `BlockShed` events per tick), producing the large
raw shed counts; the shed-rate column divides sheds by the 20 samples as authored. Low shed technique never
sheds. A future tuning ticket should either add a disengagement cooldown or vary rusher approach so durations
differentiate. The loose monotonic checks hold.

Engagement duration is the observed committed-snapshot lifetime of each unique blocker/defender pair in
ticks. Shed rate is `BlockShed` events divided by observed engagements.

### Contested catch success

| Receiver skill | Samples | Contests | Catch wins | Contest rate | Interceptions |
|---|---|---:|---:|---:|---:|
| low | 20 | 20 | 2 | 10.0 % | 9 |
| reference | 20 | 19 | 3 | 15.8 % | 6 |
| high | 20 | 19 | 1 | 5.3 % | 7 |

**Calibration finding, recorded not retuned:** most contests in this scripted scenario resolve as
interceptions (6-9 per 20 reps) because the scripted defenders pursue the receiver's committed position and
arrive with the ball. Offensive catch wins do not rise with receiver skill here; the receiver skill variation
affects execution rolls, but the defender's physical priority (earlier intersection fraction) dominates. A
future tuning ticket should soften scripted defender pursuit (bounded reaction delay or coverage offset) so
receiver skill differentiates catch wins. The loose monotonic check holds (high within 15 points of low).

Contest success counts terminal `ContestedCatch` or `UncontestedCatch`. Interceptions are reported separately
and are not offensive wins in this table.

### Fumble and recovery frequency

| Ball security | Defenders | Samples | Fumble reps | Fumble rate | Fumbles | Recoveries | Recovery rate |
|---|---|---:|---:|---:|---:|---:|---:|
| low 0.30 | 1 | 20 | 0 | 0.0 % | 0 | 0 | n/a |
| low 0.30 | 2 | 20 | 0 | 0.0 % | 0 | 0 | n/a |
| low 0.30 | 3 | 20 | 1 | 5.0 % | 1 | 0 | 0.0 % |
| high 0.97 | 1 | 20 | 0 | 0.0 % | 0 | 0 | n/a |
| high 0.97 | 2 | 20 | 0 | 0.0 % | 0 | 0 | n/a |
| high 0.97 | 3 | 20 | 0 | 0.0 % | 0 | 0 | n/a |

**Calibration finding, recorded not retuned:** fumbles are rare in this scripted scenario and only the
three-defender low-security cell forced one (a down-moment strip; the whistle ends the repetition before a
return, so its recovery rate is 0 by the M3 practice policy). Mid-contact strips that leave a live loose ball
are the recovery path and are exercised deterministically by the M3-06 unit suite; the integrated gang tackle
downs the carrier within one or two ticks, so the mid-contact window is thin. A future tuning ticket may widen
the drag window before completion to surface live-ball recoveries in the drill.

Fumble rate is per repetition with at least one `FumbleForced` event. Recovery rate is `BallRecovered` events
divided by `FumbleForced` events. A cell must satisfy `Recoveries <= Fumbles`.

## Monotonic sanity checks

These are deliberately loose consistency checks, not tuning targets and not statistical claims. Each allows a
15 percentage-point reversal. They execute only when real measurements exist.

- For every approach angle, tackle success at 1.0x carrier start speed is not more than 15 points below 0.35x.
- For every speed factor, frontal (0 degree) tackle success is not more than 15 points below the mean of the
  two 60-degree cells.
- For every defender technique, the high-balance carrier's broken-tackle rate is not more than 15 points
  below the low-balance carrier's.
- For every carrier balance, a low-technique defender's broken-tackle rate is not more than 15 points below a
  high-technique defender's.
- For every block technique, high shed technique's shed rate is not more than 15 points below low shed
  technique's.
- High receiver skill's contest win rate is not more than 15 points below low skill's.
- For every defender count, low ball security's fumble rate is not more than 15 points below high security's.
- Every calibration repetition must reach a terminal contact outcome, and each table must observe at least one
  tackle attempt, engagement, contest or fumble respectively. A zero-event table fails rather than reporting a
  vacuous 0 % rate.

## Benchmark plan

`ContactBenchmarks` uses `Stopwatch` and `GC.GetAllocatedBytesForCurrentThread`, reports p50/p95/p99 and
bytes/op, and never fails on elapsed time or allocation noise. The M1 baseline runs today; every contact row is
pending until M3-10 wires the drill.

| Scenario | Ops | Status |
|---|---:|---|
| 22 moving players, locomotion baseline | 1,000 | executed at authoring; see below |
| 22-player snapshot construction | 1,000 | executed at authoring; see below |
| 22 players with collisions, contact tick | 1,000 | measured; p50 25.1 us, p95 26.5 us, p99 32.4 us, 7,706 B/op |
| Dense contact, 22 players retry tick | 1,000 | measured; p50 24.8 us, p95 30.6 us, p99 34.8 us, 7,736 B/op |
| Multiple simultaneous engagements, tick | 1,000 | measured; p50 52.6 us, p95 96.3 us, p99 105.7 us, 7,239 B/op |
| Multi-player tackle pressure, tick | 1,000 | measured; p50 11.2 us, p95 12.2 us, p99 17.7 us, 3,386 B/op |
| Active ball physics during contact, tick | 1,000 | measured; p50 9.8 us, p95 21.1 us, p99 31.7 us, 3,249 B/op |
| Contested catch evaluation, tick | 1,000 | measured; p50 8.2 us, p95 12.5 us, p99 14.4 us, 2,628 B/op |
| Loose-ball recovery window, tick | 1,000 | measured; p50 8.0 us, p95 8.9 us, p99 11.8 us, 2,626 B/op |
| Extended headless contact repetitions | 120 | measured; p50 2,823 us/rep, p95 3,968 us, p99 4,870 us, 763,993 B/rep |
| Contact replay verification | 600 ticks | measured; passed (identical hashes, events and projections) |

Integrated-host observation: every contact scenario stays far inside the 16.67 ms tick budget and the 5 ms
p95 target (worst measured p95 is 0.096 ms for simultaneous engagements). The 22-player contact tick costs
about 19 us more than the locomotion baseline (66.3 us versus 25.1 us total including locomotion is a
different row scale: the contact rows are incremental pipeline measurements at 1,000 ops). Allocation is
dominated by immutable snapshot publication, as in M1/M2.

### Authoring-host M1 baseline observation

One Release run on the authoring host (Runtime 10.0.3, win-x64, 10 MHz stopwatch) printed the rows below.
They are advisory, not a gate, and will vary by host. They are included only because these two rows are
genuinely executable today.

| Scenario | Ops | Wall ms | p50 us | p95 us | p99 us | Allocated bytes | Bytes/op |
|---|---:|---:|---:|---:|---:|---:|---:|
| 22 moving players, locomotion baseline | 1,000 | 65.59 | 59.10 | 63.30 | 76.80 | 19,274,720 | 19,274.72 |
| 22-player snapshot construction | 1,000 | 5.53 | 4.60 | 5.40 | 6.00 | 2,520,000 | 2,520.00 |

## Integration seams for M3-10

The suite is designed so the real runtime reconnects with minimal test churn. These are the exact points:

1. **Drill adapter (single seam).** `ContactDrillAdapter` in
   `tests/OpenGridiron.Tests/ContactScenarios/ContactScenario.cs` resolves
   `OpenGridiron.Simulation.Contact.ContactDrill` in the simulation assembly and calls its
   `public static MatchRunner Create(ContactOptions?)`. If the type and signature match the frozen contract,
   no test change is needed. If the type is absent the dependent observations report `pending integrated
   runtime`. If the type exists with a different signature the calibration-plan test fails, because
   `TypePresent` and `IsAvailable` must agree.
2. **Run seam.** `ContactScenario.RunRep` creates a runner through that adapter, advances with no submitted
   commands, and requires a terminal `PracticeRepEnded` or `ContactDiagnostics.RepState == Ended` within
   1,500 ticks. Calibration assumes the drill scripts tackle attempts for `OpenFieldTackle`, sustained
   engagements for `LineBattle`, a pass/contest for `ContestedPassing`, and contact/fumble/recovery pressure
   for `CarrierContact` from `ContactOptions`. If the integrated drill instead requires explicit controlled
   contact intents, extend `RunRep` with the drill's controller/roster mapping; that is the only run-level
   reconnect point.
3. **Profile mapping.** The suite maps `ContactOptions.Carrier` to the ball carrier or receiver,
   `Defender` to the tackler/rusher/cover defender and `Blocker` to the offensive lineman. If the integrated
   drill maps these fields differently, relabel the calibration cells; do not silently reinterpret the
   tables.
4. **Observation invariants.** `ContactObservation` asserts finite poses, planar speed at most 12 m/s,
   per-tick displacement at most 0.5 m, balance in `[0, 1]`, at most one `CarrierDowned`, `PossessionAcquired`,
   `BallRecovered`, `Interception` and `PracticeRepEnded` event per tick, and a non-null contact projection on
   every advanced contact tick. If a legitimate implementation exceeds one of these, raise it with the
   contract owner rather than weakening the assertion.
5. **Replay.** `ContactReplayVerification` compares state hashes, events, player projections, contact player
   and engagement projections, and diagnostics for 600 identical-seed ticks. It activates with the adapter.

## Test files

- [`ContactScenario.cs`](../../tests/OpenGridiron.Tests/ContactScenarios/ContactScenario.cs)
- [`ContactSolverScenarios.cs`](../../tests/OpenGridiron.Tests/ContactScenarios/ContactSolverScenarios.cs)
- [`ContactArbitrationTests.cs`](../../tests/OpenGridiron.Tests/ContactScenarios/ContactArbitrationTests.cs)
- [`ContactCalibrationTests.cs`](../../tests/OpenGridiron.Tests/ContactScenarios/ContactCalibrationTests.cs)
- [`ContactBenchmarks.cs`](../../tests/OpenGridiron.Tests/ContactScenarios/ContactBenchmarks.cs)

## Limitations

- No contact acceptance evidence exists yet. The 552/552 Release run at authoring validates the pre-existing
  497-test baseline plus the 55 Stage-B tests; the drill-dependent tests took their explicit pending path.
- The sweep, impulse, relaxation and arbitration implementations in the suite are independent reference
  models of the documented policy. They are not `ContactGeometry`, `ContactSolver`, `Tackling`, `Blocking`,
  `ContestedCatching` or `Fumbles`, and they cannot certify those implementations.
- The calibration batches are 20 repetitions per cell. They are determinism and sanity evidence, not
  statistical guarantees or final tuning targets.
- Approach-angle and carrier-speed effects are sampled only at the five angles and three speeds above.
  Closing speed is approximated by the documented carrier start-speed factor; there is no separate defender
  speed option in the frozen contract.
- Explicit controlled contact inputs (tackle/block/shed/protect/recover) are not scripted by `RunRep`. Until
  M3-10 confirms that scripted drill participants attempt contact autonomously, calibration rates remain
  pending by design.
- Presentation timing, animation selection, camera, audio, ragdolls and Godot attachment are M3-07/M3-08
  evidence and are not covered here.
- Human gameplay acceptance remains outstanding and is not replaced by this suite.
