# M0-04 · Authoritative simulation kernel

M0-04 implements a BCL-only simulation runner over Contracts v1. The runner starts at tick zero from a caller-supplied roster or a seeded synthetic drill with up to 22 individually controlled players. It advances on explicit requests, validates and schedules typed commands, and publishes immutable snapshots, ordered events and the normalized commands that produced them. See the [simulation specification](../simulation-spec.md) for the lifecycle and command rules.

## Files

| Area | Files |
|---|---|
| New kernel code in `src/OpenGridiron.Simulation/Kernel/` | `MatchRunner.cs`, `PlayerInitialization.cs`, `DrillMovement.cs`, `SplitMix64.cs`, `KernelCheckpoint.cs` |
| New tests in `tests/OpenGridiron.Tests/Kernel/` | `MatchRunnerScenario.cs`, `MatchRunnerLifecycleTests.cs`, `MatchRunnerCommandAdmissionTests.cs`, `MatchRunnerMovementTests.cs`, `MatchRunnerDeterminismTests.cs`, `MatchRunnerReplayTests.cs`, `KernelFixtureTests.cs`, `KernelBenchmarks.cs` |
| Documentation | This new handoff and updates to `simulation-spec.md`, `architecture.md`, `MASTER_PLAN.md` and `milestones/M0-handoff.md` |

## Public API

All concrete types are under `OpenGridiron.Simulation.Kernel`. The shared `IMatchHost` and `IMatchRunner` interfaces remain at Contracts v1.

| Entry point | Use |
|---|---|
| `new MatchRunner(metadata, players)` | Initialize explicit `PlayerInitialization` values containing an immutable pose, physical inputs and optional `ControllerId`. |
| `MatchRunner.CreateDrill(metadata, playerCount = 1)` | Initialize the seeded reference drill. Pass `SimulationConfiguration.Default` in metadata for 60 Hz. |
| `Configuration`, `Snapshot`, `Metadata` | Read immutable configuration, latest commit and replay identity. |
| `Submit(controller, command)` | Admit typed input against the adapter-provided controller, fixed binding, sequence watermark and tick window. |
| `AdvanceOneTick()`, `AdvanceTicks(count)` | Drive live ticks. The batch limit is `MaximumBatchTicks` (256). A batch returns every committed result in order. |
| `AdvanceReplayTick(appliedCommands)` | Re-execute canonical winners on a fresh replay instance or restored checkpoint. |
| `CaptureCheckpoint()`, `ComputeStateHash()` | Obtain detached canonical state bytes or their lowercase SHA-256 digest at the latest committed tick. |
| `MatchRunner.RestoreCheckpoint(metadata, bytes)` | Initialize replay at the encoded commit. |
| `GetDiagnostics()` | Read per-instance `KernelDiagnostics` counters between operations. |
| `Dispose()` | End the instance and discard queued commands. Create a new instance for a reset. |

The composition root provides content SHA-256, build and environment identities when constructing `ReplayMetadata`. Use the kernel's `RulesId`, `BackendId` and `RandomAlgorithmId` constants. The fixture uses fixed labels to pin known bytes. A real recording must use identities that describe its actual inputs and environment. The identity check assumes a trusted composition root.

## Canonical checkpoint format

`OGK1` begins with a 72-byte header. Fields are the four ASCII magic bytes, a 32-byte metadata SHA-256 digest, signed 64-bit tick, unsigned 64-bit outcomes/intelligence/world PRNG states in that order, then signed 32-bit player count. One 72-byte record follows per player in strictly ascending player ID order. Fields are four signed 32-bit IDs in entity/player/team/controller order (controller zero means unassigned), position XYZ and velocity XYZ as six float32 values, heading as float64, then six float32 physical values in constructor order. Integers and IEEE 754 bits are little-endian. Float32 position and velocity retain their stored bit patterns. Heading zero is canonical positive zero.

The metadata digest covers contract version, match ID, configuration schema and rate as signed int32, then goal-line distance, end-zone depth and field width as float64. It then covers content digest, rules ID, backend ID, build ID, environment ID and PRNG ID in that order. Each string is its signed int32 UTF-16 code-unit count followed by unsigned 16-bit little-endian code units, preserving ordinal identity. The final metadata fields are the unsigned 64-bit outcomes, intelligence and world seeds. The state hash covers the entire checkpoint including its metadata digest. Restore checks format, exact length, metadata compatibility, IDs, numerical invariants and M0-04 PRNG state bounds. The active states must be consistent with an explicit roster or the seeded drill. The caller verifies an expected checkpoint hash when one is available and bounds the maximum input byte length for its recording format.

Live queue contents, admission watermarks and diagnostics are outside the checkpoint comparison. Same-build replay requires the same compatible configuration, resolved inputs, applied commands, kernel/PRNG version, runtime, architecture and environment. The movement system uses floating-point math and cross-platform bitwise equality remains unverified. The checkpoint has no self-contained replay file header or authentication and restores replay state only.

## Reproducible fixture

`KernelFixtureTests.Seed42Fixture_CommitsExpectedTicksAndRestoresDeterministicSuffix` uses match ID 17, the reference field and seeds `(11, 13, 42)`. The one player has controller, player and entity ID 1. It admits sequence 1 for tick 3, rejects a submission with a mismatched controller, admits sequences 2 and 3 for tick 1 and rejects a repeat of sequence 3. Tick 1 applies the clamped longitudinal axis `−1` from sequence 3. Tick 2 is idle. Tick 3 applies the lateral axis `+1` from sequence 1. The two movement events each have ordinal zero in their respective ticks. A tick-1 checkpoint restores the same suffix. The expected hashes are pinned independently of the runtime encoder.

| Commit | Canonical SHA-256 |
|---|---|
| Tick 0 | `e5fd7e9d476add79b794749fc95ee66d64fd43fadb947decbbaddba94f4d8a92` |
| Tick 3 | `55baa705607ce8969149d8574caf4e46ca6bbc9f5975e23352e8a2a2ffc14a30` |

```powershell
dotnet test tests/OpenGridiron.Tests/OpenGridiron.Tests.csproj -c Release --filter FullyQualifiedName~KernelFixtureTests
```

## Verification and measurements

The M0-02/03 baseline at `ab4dc9d` built with zero warnings and errors, passed all 42 existing xUnit cases, and produced both the CLI and Godot headless smoke markers. M0-04 passed 105 xUnit cases in Debug and Release, with zero build warnings or errors and both Debug smoke markers. The Release fixture filter passed 11 cases. The kernel dependency check confirms that Simulation references Contracts alone. The test suite checks invalid input without state or sequence changes, snapshot immutability, held and competing operation guards, a full 176-slot queue and wraparound, tick overflow, checkpoint corruption, and reproducible restore and replay. The endurance benchmark commits 100,000 measured consecutive ticks after 10,000 warmup ticks and drains the seven remaining scheduled commands.

```powershell
.\scripts\test.ps1
dotnet build OpenGridiron.sln -c Release
dotnet test tests/OpenGridiron.Tests/OpenGridiron.Tests.csproj -c Release --no-build
$env:DOTNET_TieredCompilation = '0'
dotnet test tests/OpenGridiron.Tests/OpenGridiron.Tests.csproj -c Release --no-build --filter FullyQualifiedName~KernelBenchmarks.RecordBaseline --logger 'console;verbosity=detailed'
Remove-Item Env:DOTNET_TieredCompilation
```

Measured on Windows 11 Home x64 build 26200, AMD Ryzen 7 5800H (8 cores, 16 logical processors), 63.4 GiB reported RAM, .NET SDK 10.0.103 and runtime 10.0.3. The isolated Release run warmed up each scenario for 10,000 operations and then measured on one thread with tiered compilation disabled. The table reports elapsed wall time, nearest-rank latency percentiles and current-thread managed allocations. Snapshot construction measures only the immutable copy and validation of 22 existing player poses. The tick scenarios include normal `StepResult` and snapshot generation. The rolling lead-eight scenario submits one command per tick while rotating across 22 independently controlled players.

| Scenario | Operations | Wall ms | p50 µs | p95 µs | p99 µs | Allocated bytes | Bytes/op |
|---|---:|---:|---:|---:|---:|---:|---:|
| Empty tick | 20,000 | 6.58 | 0.20 | 0.20 | 0.50 | 2,880,000 | 144.00 |
| One-player idle tick | 20,000 | 11.94 | 0.50 | 0.60 | 1.50 | 7,840,000 | 392.00 |
| 22-player idle tick | 20,000 | 58.28 | 2.70 | 3.40 | 3.70 | 50,880,000 | 2,544.00 |
| 22 submissions plus tick | 20,000 | 195.43 | 9.30 | 10.30 | 11.60 | 226,086,480 | 11,304.32 |
| 22-player snapshot construction | 20,000 | 46.72 | 2.20 | 2.90 | 3.10 | 50,080,000 | 2,504.00 |
| 22-player extended headless run | 100,000 | 384.62 | 3.60 | 4.40 | 7.00 | 340,009,840 | 3,400.10 |

Snapshot construction accounts for almost all the measured idle 22-player allocations. Under continuous input, updated player projections, command and event batches and their immutable publication add allocations. The runner retains only current state and fixed-size scheduling and staging storage. Consumers control how much history they retain. These measurements establish a placeholder-kernel baseline. The 5 ms p95 target still needs measurement with calibrated movement and live football systems on agreed reference hardware.

DeepSeek V4.1 Flash High authored the kernel acceptance tests. GPT-6.2 Medium independently reviewed the kernel and identified one medium finding and two low findings. Admission now copies the caller-owned envelope before lookup and validation. Restore rejects impossible M0-04 PRNG states. A controlled guard test forces reentry and competing mutation, in addition to the concurrent batch test. The final build, fixture, endurance and benchmark runs include these updates.

## Integration handoff

- **M0-05.** Construct a live runner from the compatible `ReplayMetadata` and the validated drill descriptor or roster. Record initial inputs or tick-zero checkpoint, then each `StepResult` in order. Capture bytes or hashes at the recording cadence before the next advance. Validate the recording format and size and compare metadata with the verifier's current identity before reconstructing a fresh runner or calling `RestoreCheckpoint`. Drive each recorded tick, including idle ticks, through `AdvanceReplayTick`. Compare ordered events and any recorded canonical hashes. Feed `StepResult.AppliedCommands` in their existing order. Controller sequence order can differ from execution tick order.
- **M0-06.** Keep `IMatchRunner` in the Godot composition/pacing code and use `IMatchHost` for input and snapshots. Give each input source the controller bound at initialization. Submit against `Snapshot.Tick + 1` using a positive sequence that increases across that controller's submissions. Refresh intent for every held-input tick and process each result in bounded catch-up. Use `FieldCoordinates` and `Configuration.Field` to map the committed pose and field. Dispose and replace the runner to reset. Pause by suspending driver submissions and advances.

The drill moves at a planar 1 m/s scale with instant velocity changes and heading from input. It has no boundary adjudication, collision, acceleration curve or sprint speed change. Physical properties remain checkpointed inputs for the movement milestone. M0-05 can use the published fixture first, and M0-06 can use the same runner independently once M0-04 is integrated. M0-09 remains the independent combined gate.
