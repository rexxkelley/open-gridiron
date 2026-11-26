# M1 movement scenarios and measurements

Independent evidence for M1-07, the canonical roadmap's M1-05. The suite exercises the
`m1-locomotion-v1` backend through the public contracts only. It owns no production code and does
not alter the frozen movement contract.

## Baseline and scope

- Measured build: `integration/m1-locomotion` at `fa72e1f` plus this independent test commit.
- Rules remain `m0-04-movement-v1`; the M1 backend is `m1-locomotion-v1`. The legacy
  `m0-04-drill-v1` backend remains available and its pinned checkpoint fixtures still pass.
- Tick rate is 60 Hz. The straight-line calibration uses 20 m of practice runoff and stays away
  from the boundary. The long direction-cycle benchmarks may reach the boundary. The authored
  practice scenario uses the 5 m default.
- Profiles are the fictional `LocomotionProfiles` reference athletes. Measurements below use the
  wide receiver unless a test explicitly compares profiles.
- Wall-clock numbers are advisory. The tests assert only deterministic simulation facts; no test
  fails on elapsed time, allocator noise or host speed.

## Environment

| Item | Value |
|---|---|
| OS | Windows 11 Home 10.0.26200 |
| CPU | AMD Ryzen 7 5800H with Radeon Graphics |
| .NET SDK | 10.0.103 |
| .NET runtime | 10.0.3 |
| Architecture | win-x64 |
| Configuration | Release |
| Stopwatch frequency | 10,000,000 Hz |

## Commands

```powershell
dotnet test tests/OpenGridiron.Tests/OpenGridiron.Tests.csproj -c Release `
  --filter "FullyQualifiedName~OpenGridiron.Tests.Locomotion"

dotnet test tests/OpenGridiron.Tests/OpenGridiron.Tests.csproj -c Release `
  --filter "FullyQualifiedName~LocomotionMeasurementsTests|FullyQualifiedName~LocomotionBenchmarks" `
  --logger "console;verbosity=detailed"
```

Result: 60 independent locomotion tests passed in Release. The full Release suite passed 303 tests
with 0 failures; see the handoff for the exact commands.

## Synthetic speed curve

Held forward sprint from rest, wide receiver profile (run cap 6.8 m/s, sprint cap 9.5 m/s,
acceleration 6.2 m/s2), measured every 15 ticks by `LocomotionMeasurementsTests`.

| Tick | Seconds | Speed m/s |
|---:|---:|---:|
| 15 | 0.25 | 1.550 |
| 30 | 0.50 | 3.100 |
| 45 | 0.75 | 4.650 |
| 60 | 1.00 | 6.200 |
| 75 | 1.25 | 7.750 |
| 90 | 1.50 | 9.300 |
| 105 | 1.75 | 9.500 |
| 300 | 5.00 | 9.500 |

The curve is monotonic and linear while accelerating, then flat at the sprint cap. It takes 1.100 s
to reach 99% of the 6.8 m/s run cap and 1.533 s to reach 99% of the 9.5 m/s sprint cap.

## Movement measurements

| Metric | Actual |
|---|---:|
| 40-yard sprint from rest | 4.617 s (277 ticks) |
| Stop distance from 9.500 m/s | 5.938 m |
| 90-degree change to 0.05 rad heading tolerance | 0.350 s (21 ticks) |
| 180-degree change to 0.05 rad heading tolerance | 0.617 s (37 ticks) |
| Acceleration to 99% run cap | 1.100 s |
| Acceleration to 99% sprint cap | 1.533 s |

The 180-degree measurement rotates through the shortest path and converges on `-pi`, the valid
negative representation of an opposite heading. The change timings include speed-dependent
steering, so they are not simply `angle / turnRate`.

## Benchmark

Run on the environment above with Release build, no debugger and tiered JIT at its default. Each
row except the extended run warms up with 500 operations and then measures the stated sample count.
One operation is one committed tick with each moving player's input submitted, or one object
construction for the snapshot row. Allocations are per-thread allocated bytes.

| Scenario | Ops | Wall ms | p50 us | p95 us | p99 us | Allocated bytes | Bytes/op |
|---|---:|---:|---:|---:|---:|---:|---:|
| 1 moving, direction cycle | 5,000 | 24.59 | 4.10 | 5.30 | 6.30 | 5,920,240 | 1,184.05 |
| 22 moving, direction cycle | 2,000 | 92.96 | 43.70 | 49.00 | 62.90 | 22,608,720 | 11,304.36 |
| Stop/start, 30-tick phases | 5,000 | 27.75 | 3.90 | 4.60 | 5.00 | 5,893,680 | 1,178.74 |
| Direction changes, 45-tick phases | 5,000 | 20.14 | 3.90 | 4.50 | 5.00 | 5,920,000 | 1,184.00 |
| 22-player snapshot construction | 5,000 | 4.89 | 0.70 | 1.30 | 1.70 | 12,200,000 | 2,440.00 |

Extended simulation, 22 players moving and direction-cycling for 20,000 ticks:

| Metric | Actual |
|---|---:|
| Wall time | 373.66 ms |
| Throughput | 53,525 ticks/s |
| Allocated bytes | 225,166,240 |
| Allocated bytes per tick | 11,258.31 |

At 60 Hz a real-time tick budget is 16.67 ms. The measured p99 for one moving player is 6.30 us and
for 22 moving players 62.90 us; the extended run is far above real-time headroom on this host. These
numbers are not portable performance guarantees and varied between recorded runs on the same host.

## Scenario coverage

| Area | Independent assertions |
|---|---|
| Neutral and release | Absent input retains pose, zero velocity and heading; explicit zero intent matches absent input; release brakes within budget, stops without reversing and holds position. |
| Acceleration and speed | Per-tick speed gain is bounded by acceleration; forward travel is monotonic; run and sprint caps are reached and never exceeded. |
| Analog input | 0.25, 0.5 and 0.75 intensity scale steady speed; diagonal magnitude does not add speed; full diagonal intent is normalized. |
| Sprint | Held forward sprint reaches `MaxSprintSpeed`; sprint cancel returns to the run cap; sprint is ignored for lateral travel. |
| Cuts | 45, 90 and 180 degree changes respect the per-tick turn budget; the 45 degree cut settles on the diagonal; the 180 degree cut brakes through low speed before reversing. |
| Strafe and backpedal | `KeepFacing` retains heading and produces lateral or reverse travel without forward drift. |
| Invalid data | Nonfinite intents are rejected; invalid runoff, height, traction and legacy defaults are covered; the M0 backend rejects `KeepFacing`. |
| Boundary | End-line and sideline clamps remove outward velocity, preserve tangential travel, accept the exact boundary and reject out-of-bounds, non-ground or overspeed starts. |
| Profiles | All five profiles are valid and differentiated; the receiver outruns the lineman under the same input. |
| Physical attribution | Higher acceleration reaches speed sooner, higher braking shortens stopping distance, higher turn rate cuts sooner, traction scales the velocity budget, and mass/height do not silently rescale supplied acceleration. |
| Replay and soak | Three different profiles replay bit-identically for 600 ticks; a tick-300 checkpoint restores and replays the suffix exactly; 22 players run 3,600 scripted ticks plus 600 neutral ticks finite, inside bounds and at zero speed. |

## Test files

- [`LocomotionScenario.cs`](../../tests/OpenGridiron.Tests/Locomotion/LocomotionScenario.cs) owns shared metadata, runners, commands and assertions.
- [`LocomotionAccelerationTests.cs`](../../tests/OpenGridiron.Tests/Locomotion/LocomotionAccelerationTests.cs)
- [`LocomotionBrakingAndTurnTests.cs`](../../tests/OpenGridiron.Tests/Locomotion/LocomotionBrakingAndTurnTests.cs)
- [`LocomotionValidationTests.cs`](../../tests/OpenGridiron.Tests/Locomotion/LocomotionValidationTests.cs)
- [`LocomotionProfileAndBoundaryTests.cs`](../../tests/OpenGridiron.Tests/Locomotion/LocomotionProfileAndBoundaryTests.cs)
- [`LocomotionReplaySoakTests.cs`](../../tests/OpenGridiron.Tests/Locomotion/LocomotionReplaySoakTests.cs)
- [`LocomotionMeasurementsTests.cs`](../../tests/OpenGridiron.Tests/Locomotion/LocomotionMeasurementsTests.cs)
- [`LocomotionBenchmarks.cs`](../../tests/OpenGridiron.Tests/Locomotion/LocomotionBenchmarks.cs)

## Limitations

- One Windows host was measured. Linux and hosted CI wall-clock behavior is not established here.
- Wall-clock and allocation figures vary with host load, JIT state and runtime version. Treat them
  as a recorded baseline, not a hard gate.
- The benchmark uses the maximum legal 20 m runoff and cycles direction; boundary clamps occur in
  longer runs, so throughput includes clamped movement.
- Profiles are fictional reference values, not calibrated athlete data. Endurance, stamina, ball
  carrying, contact and animation blending are outside this suite.
- Exact replay remains scoped to the same build, environment and applied commands, consistent with
  the frozen movement contract.
