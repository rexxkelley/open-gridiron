# M1 completion report

**Disposition: engineering gates passed locally. Human gameplay acceptance is pending.** Open the Godot practice scene to control the rigged receiver on a marked professional-dimension field. Five selectable athlete profiles share the standalone locomotion backend. The Windows client matches the authored CLI scenario at simulated 30, 60 and 120 render FPS. The report records a candidate for founder review.

## 1. Work packages and integration history

The development work used `integration/m1-locomotion` in a dedicated worktree based on the reviewed `integration/m0-09` tip at `4b6d209`. Local `main` at `89acdfb` passed 168 tests but lacked the M0-09 content and replay integration. The complete M0-09 baseline passed 185 tests, both smoke launches, the authored 22-player replay, and CLI/Godot equality at ticks 0 through 3. The original Blender source and M0 GLBs also passed their Blender and disposable Godot checks. [M0-09 report](M0-09-foundation.md).

| Brief package | Roadmap | Assignment and integrated evidence |
|---|---|---|
| M1-01 Movement specification | Contract prerequisite | Lead, GPT-6.2 High. Frozen ownership, replay and rig handoff in `ee00824`. [Contract](M1-movement-contract.md). |
| M1-02 Authoritative movement | M1-02 | Lead, GPT-6.2 High. Fixed-tick simulation and checkpoints in `47383d0`, CLI playback in `ed41fb0`, and compatibility tests in `7b0bcd5`. |
| M1-03 Field geometry | M1-01 | DeepSeek V4.1 Flash High via OpenCode Go. `t3/field-layout-geometry` at `ac46fcd`, merged in `9624645`. |
| M1-04 Character and rig | M1-04A | GPT-6.2 Medium. `t3/m1-player-locomotion` model and rig at `c8686b9`. |
| M1-05 Animation | M1-04A | Same GPT-6.2 Medium artist, sequentially. Eleven clips at `f04ab30`, art branch merged in `aae1918`. [Character and animation inventory](M1-character.md). |
| M1-06 Input, camera and presentation | M1-03, M1-03B, M1-04B | GPT-6.2 Medium. `t3/m1-interactive-presentation` at `8e08504`, merged in `c97e713`. Lead completed camera and debug tuning in `fa72e1f`. |
| M1-07 Tests and benchmarks | M1-05 | DeepSeek V4.1 Flash High via OpenCode Go. `t3/m1-movement-scenario-benchmarks` at `5ba539b`, merged in `8a10448`. [Measurements](M1-measurements.md). |
| M1-08 Integration and review | M1-06 | Lead GPT-6.2 High with read-only GPT-6.2 Medium review. Lead fixes to cut eligibility, precision and lateral gait at `cadc1e9`. Local engineering checks passed. Hands-on evaluation remains open. |

All four implementation delegates used their own Git worktrees. The independent review ran read-only against the integrated candidate and used disposable probe projects. Blender work used one authoring session at a time. Blender MCP 2.0 protocol 16 reported Blender 5.3.0, read the live default scene and had telemetry off. Reproducible builds, validation and rendering used background Blender with the checked-in source scripts. Godot MCP reported the installed runtime version. Actual import and playback validation used the pinned console executable. Gemini was unused.

### Files created and modified

Use `git diff --name-status integration/m0-09...HEAD` for individual paths and change kinds. The integration worktree includes these groups.

| Area | Files |
|---|---|
| Contracts and kernel | Modified `FieldCoordinates.cs`, `GameplayCommands.cs`, `Players.cs`, `SimulationConfiguration.cs`, `MatchRunner.cs`, `KernelCheckpoint.cs` and `ContentDrill.cs`. Added `PlayerLocomotion.cs` and `LocomotionProfiles.cs`. |
| CLI and scenario | Modified `ContentInput.cs`, `DrillSession.cs`, `ScenarioDocument.cs`, `RecordingCodec.cs`, `RecordingComparison.cs`, `RecordingDocument.cs` and `ReplayVerifier.cs`. Added `content/scenarios/m1-practice.json`. |
| Godot | Modified the client project, README and `Practice`, `PracticeDrill`, `PracticeDriver`, `PracticeField` and `PracticeChecks` scripts. Added `PracticeInput`, `PracticeMotion` and `PracticeView` scripts and their UIDs, plus a staging ignore rule. |
| Assets | Added `content/assets/source/m1/` with `player.blend`, build and animation scripts, Blender verification and evidence rendering, and a disposable Godot probe. Added `content/assets/export/m1/player.glb`. Updated `LICENSES/PROVENANCE.md`. |
| Test and verification | Added `LocomotionRecordingTests.cs`, `M1FieldGeometryTests.cs`, eight files under `tests/OpenGridiron.Tests/Locomotion/`, and `scripts/test-locomotion.ps1`. |
| Documentation | Updated `README.md`, `docs/START_HERE.md`, master plan, architecture, toolchain, CLI, assets, shared contracts and simulation specification. Added the M1 movement contract, character handoff, measurements and this report. |

## 2. Movement, field and compatibility

A move requests field-relative direction, analog intensity, sprint and optional facing lock for one tick. Neutral ticks brake. The authority derives the target velocity from input magnitude, capability and the alignment of movement with facing. The current velocity projects onto along-travel and cross-travel axes. An elliptical budget limits acceleration, braking and steering together. High speeds reduce carving authority. A hard cut plants: extra grip cancels the old momentum while the athlete drives into the new direction. Cuts past about 93° brake toward a 0.75 m/s pivot band before reversing. Semi-implicit Euler advances position using the new velocity and the fixed interval.

The tuning profile exposes run and sprint limits, acceleration and braking in m/s², turn rate in rad/s, height in meters, mass in kilograms and a dimensionless traction multiplier. Acceleration and braking describe the athlete's performance per unit mass. The full forward, lateral and reverse run factors are 1.0, 0.63 and 0.48. Carving heading rate and lateral grip fall to 50% and 55% at sprint speed; a full plant grips at braking × (1 + 1.3 × agility). The five athlete profiles, full tuning parameters and numerical guards are in the contract. The drill allows sustained sprint. [Algorithms, attributes and tuning table](M1-movement-contract.md).

The reference layout has 100 yd between goals, 10 yd end zones and 53⅓ yd width. Inbounds hash placement uses the inbound edge 70 ft 9 in from the nearest sideline. Five-yard lines, numbered ten-yard landmarks and the hash rows are derived from the same geometry. The 60 Hz practice configuration adds 5 m of runoff by default. Clamping removes outward velocity and retains the tangential component. The field is centered at the origin. Simulation +X is longitudinal and absolute +Y is field-left for a player facing +X. The Godot world mapping is `(x, z, -y)` with model yaw `heading + π/2`. [Professional field reference, Rule 1](https://operations.nfl.com/rules-officiating/2026-nfl-rulebook).

`m1-locomotion-v1` uses `OGK2` checkpoints with practice runoff in the metadata fingerprint and height and traction in the player records. `m0-04-drill-v1` and its `OGK1` fixtures retain their original hashes and semantics. M0 scenarios and recordings omit the M1 optional fields. The simulation continues to own all state changes and commits once per fixed tick. Contract constructors retain their old call shapes. The checked-in legacy replay still verifies. Exact replay is scoped to compatible build, configuration, inputs and runtime. [CLI format](../cli.md).

## 3. Character, animation and practice controls

The original fictional character has a shell helmet, facemask, pads, jersey, padded pants, gloves and cleats. The editable source contains separate equipment pieces, a ground-aligned 19-joint rig and reusable equipment sockets. The runtime export is one skinned mesh, eight material surfaces and 34,226 triangles. Godot measured rest bounds of about 1.041 m wide × 1.914 m tall × 0.378 m deep from a zero-height ground origin. Runtime tint and uniform height scaling use the shared rig. Number 27 is baked as original geometry for the first slice. Source and GLB are CC BY 4.0, with no downloaded art or motion. [Source and animation metadata](M1-character.md), [provenance](../../LICENSES/PROVENANCE.md).

The eleven clips are Idle, Walk, Jog, Run, Sprint, StrafeLeft, StrafeRight, Backpedal, Brake, CutLeft and CutRight. Cycles loop, transitions play once, and the ground root remains fixed. Godot chooses gait and transitions from committed heading, speed and changes in velocity, then crossfades and scales playback. Animation remains in the render subtree. The presentation interpolates positions and shortest-path yaw between committed poses. The follow camera smooths position with velocity lookahead. Camera distance and pitch and the controller deadzone are inspector settings. The overhead view and optional V overlay display authority state and separate desired and actual velocity vectors. B switches between the rig and capsule.

| Action | Keyboard | Controller |
|---|---|---|
| Move | WASD or arrows | Left stick with radial deadzone |
| Sprint | Shift | LB |
| Lock facing for lateral and reverse travel | Ctrl | Hold L3 |
| Pause/resume, step, reset | P, Period, R | Start, RB, Back |
| Follow/overhead, change profile | C, 1–5 | X, Y |

See the [client launch, staging and check commands](../../src/OpenGridiron.Client/README.md).

## 4. Verification and performance

Windows 11 x64 build 26200, AMD Ryzen 7 5800H, .NET SDK 10.0.103/runtime 10.0.3, Godot 4.7.2 .NET `ed1daf0bf`, Blender 5.3.0 `02f0899d78e3`. Linux core and build verification used a clean Ubuntu 26.04 WSL2 clone with the same .NET SDK. Godot runtime checks ran on Windows.

| Verification | Observed result |
|---|---|
| `dotnet restore OpenGridiron.sln --locked-mode` and Release build | Windows and Ubuntu WSL2 restored and built. Zero warnings and errors on both. |
| `dotnet test OpenGridiron.sln -c Release --no-build` | 305 passed, zero failed or skipped on Windows and Ubuntu WSL2. Windows Debug also built with zero warnings and errors and passed all 305 tests. The suite includes 60 M1 movement and benchmark tests, field tests, CLI tamper rejection and M0 regression fixtures. |
| `./scripts/test-locomotion.ps1 -ResultsDirectory TestResults` | Windows passed both smoke launches and M0 content parity. The rig was required and available. Synthetic and authored 1,680-tick traces matched the direct runner in Godot at simulated 30/60/120 FPS. The authored CLI record and verify shared final hash `95cb65626e82ebadff6d477aab5fdb2671bc06a761e74d0346f27b2f57323826` with all three Godot schedules. |
| `./scripts/verify-architecture.ps1` and `./scripts/check-licenses.ps1` | 35 architecture and 9 license checks passed. No package or dependency additions. |
| `dotnet format OpenGridiron.sln --verify-no-changes --no-restore` and `git diff --check` | Passed on the integrated Windows worktree. |
| Blender build, source checker and studio render | Rebuilt the source and 1,191,040-byte export. `M1_PLAYER_BLENDER_PASS` for skin weights, loop closure, ground contacts within 1 mm and minimum sampled lateral ankle separation. Inspected nine front, rear, side and posed renders. |
| Disposable Godot import and clip probe | `M1_PLAYER_GODOT_PASS`: all 11 clips showed 0 m sampled root drift. Jog, Sprint and Brake matched ankle transforms at 0.3 s across 30/60/120 Hz playback. |
| Graphical Godot practice probe | Forward+ D3D12 on AMD Radeon at 1280×720. Injected keyboard input reached the live practice scene and displayed Idle, Sprint, Brake, StrafeLeft and CutLeft and the overhead field. The follow camera kept the controlled player in frame. |
| Independent GPT-6.2 Medium review | No Critical or High issues found. A separate harness passed 87,500 live/replay ticks across 1/30/60/120/240 Hz and seven profiles, with finite bounds, speed caps and exact checkpoint restoration. The legacy recording verified independently. |

Benchmark command and methodology are in [M1 measurements](M1-measurements.md). Final Windows Release rerun on the integrated code candidate used default tiered JIT. Wall time includes managed snapshot publication and any command submissions for the scenario.

| Scenario | Samples | p50 / p95 / p99 (µs) | Allocated bytes/op |
|---|---:|---:|---:|
| One moving | 5,000 | 4.10 / 5.20 / 6.20 | 1,184.05 |
| 22 moving | 2,000 | 43.40 / 45.70 / 50.10 | 11,304.36 |
| Stop/start | 5,000 | 3.90 / 4.50 / 5.00 | 1,178.74 |
| Direction changes | 5,000 | 3.90 / 4.50 / 4.90 | 1,184.00 |
| 22-player snapshot construction | 5,000 | 0.60 / 1.20 / 1.60 | 2,440.00 |

The 20,000-tick 22-player run took 378.45 ms, about 52,847 ticks/s and 11,257.27 B/tick. This is CPU-side throughput on one host. The synthetic receiver reached 99% of its run/sprint caps in 1.100/1.533 s, covered 40 yards in 4.617 s, and stopped from 9.5 m/s in 5.938 m. Its facing reached within 0.05 rad of a 90° or 180° target in 0.350 or 0.617 s. Velocity changes more gradually than heading. These are provisional measurements of the fictional profile. [Speed curve and methodology](M1-measurements.md).

### Visual evidence and review findings

Local captures are in the integration worktree's `TestResults/M1-visual/` directory. The studio render command is in the [character handoff](M1-character.md).

- The studio series shows the rest proportions from front and rear, side-view jog and sprint, and loaded brake, cut and strafe poses. The rig's segmented shoulder-pad interfaces can show small gaps or overlap at tight bends.
- Forward+ captures `sprint.png` and `brake.png` showed the receiver sprint at 9.50 m/s and brake at −7.50 m/s² on neutral. The lineman reached 6.40 m/s. In `lineman-cut.png`, ten ticks into the 90° left-cut input, the lineman's facing was 19° and travel direction 1°, with `CutLeft` playing. `overhead.png` shows the yard lines, hashes, teams and runoff.
- The independent reviewer reproduced a Medium finding where the fixed cutoff excluded all five athlete profiles from interior cut animation. The lead used capability-relative acceleration thresholds and verified the lineman cut in the renderer. The reviewer also found a Low precision defect for extreme SDK field dimensions. The lead added an M1 1,024 m half-extent limit and a CLI regression. The independent review preceded the fixes. The integration gates and graphical probe ran afterward.

## 5. Acceptance matrix and human review

| Criterion | Disposition |
|---|---|
| Launch Godot practice and see an original rigged player | Passed on Windows with a real renderer and the canonical imported GLB. |
| Move via keyboard or controller, with analog intensity | Automated keyboard input and analog/deadzone/admission checks passed. Physical controller and hands-on keyboard feel remain pending. |
| Walking, running, sprinting and multiple distinct profiles | Automated tests passed. Rendered Sprint speeds verified for receiver and lineman. |
| Bounded acceleration, braking and momentum through sharp turns | Passed scenario, replay and boundary tests. Verified live input release and lineman cut visually. |
| Animation transitions, authority-driven pose and camera following | Headless tests and graphical probe passed. Human evaluation of foot sliding, readability, feel and jitter remains pending. |
| Professional field coordinates, hash marks and practice constraints | Geometry tests and rendered follow/overhead views passed. |
| Identical headless movement, working replay, movement tests and 22-player benchmark | Passed locally, including the existing M0 fixtures. |
| Editable Blender source, verified GLB, license and known limitations | Delivered. Original asset provenance is recorded. |
| Independent review, no unresolved Critical/High finding | Passed in reviewed scope. The Medium and Low findings were fixed and checked. |
| Required human gameplay evaluation | Pending. Godot enumerated zero pads and all four XInput slots returned 1167 (device disconnected). Automated probes drove scripted input. |

The visual scope is one detailed rig on the controlled player plus 21 debug capsules. Fast lateral travel and crossfades can still show residual foot slide. The render angle and clip samples cannot establish comfortable camera feel or responsiveness across a full session. Runtime foot planting, per-athlete meshes, number swapping and contact are deferred. Desktop export packaging, Linux Godot runtime and GitHub-hosted CI have not been exercised for M1.

For the founder's final run, start the practice scene from this worktree. Spend a few minutes on keyboard and an Xbox-compatible pad. Try slow stick travel, sprint and release, a 45° or 90° cut, a reversal, held-facing strafe/backpedal, and compare the receiver to the lineman. Toggle the overhead camera and debug overlay. Record motion weight, camera comfort, missed inputs, visible foot slip and any jitter. [Launch and controls](../../src/OpenGridiron.Client/README.md).

## 6. Proposed tag and M2 handoff

**Proposed development tag: `v0.0.2-locomotion`**, following M0's proposed `v0.0.1-foundation` naming. Apply it to the accepted integration tip after hands-on sign-off. This work remains on the M1 integration branch. Founder decisions on M0 gate acceptance, outstanding ADR proposals and public release licensing remain recorded in the M0 report.

After M1 acceptance, M2 should start with a versioned snap/pass intent and ball state contract, then one QB and receiver drill. Reuse the authoritative runner, immutable projections, field convention, rig sockets, input pacing and replay framework. Extend checkpoint and replay formats with a versioned ball/possession state when those semantics are approved. Build the pass, flight and catch/incomplete slice with seeded headless scenarios and a Godot presentation check. [Roadmap](../MASTER_PLAN.md).
