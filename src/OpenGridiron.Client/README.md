# Practice client

Build from the repository root with the pinned .NET SDK and Godot .NET editor. Launch the project normally for the movement drill.

```powershell
dotnet build OpenGridiron.sln -c Debug
$godot = 'C:/Program Files/Godot 4/Godot_v4.7.2-stable_mono_win64_console.exe'
& $godot --headless --path src/OpenGridiron.Client --import
& $godot --path src/OpenGridiron.Client
& $godot --headless --path src/OpenGridiron.Client -- --m1-check
& $godot --headless --path src/OpenGridiron.Client -- --practice-check
& $godot --headless --path src/OpenGridiron.Client -- --smoke-exit
& $godot --headless --path src/OpenGridiron.Client res://scenes/BootstrapSmoke.tscn -- --smoke-exit
```

| Action | Keyboard | Controller |
|---|---|---|
| Move player 1 relative to the camera | WASD or arrows | First connected pad's left stick |
| Request sprint | Shift | LB |
| Strafe or backpedal while holding facing | Ctrl | L3 (hold stick click) |
| Pause or resume | P | Start |
| Advance one tick while paused | Period | RB |
| Reset and resume from tick zero | R | Back |
| Switch follow and overhead cameras | C | X |
| Switch the controlled player model | B | |
| Toggle the movement overlay and vectors | V | |
| Switch athlete profile and restart the drill | 1–5, or 0 for the authored pack | Y cycles profiles |

Desktop practice uses the M1 locomotion backend and five meters of runoff. The base
synthetic practice starts with the wide receiver. Keys 1–5 select wide receiver,
running back, quarterback, linebacker or offensive lineman. A content pack starts
with its authored profile and key 0 restores it. Reset preserves the selected profile.
The left stick defaults to a 20% radial deadzone and rescales the remaining travel.
The practice scene exposes `ControllerDeadzone`, `CameraDistanceMeters`,
`CameraPitchDegrees`, and the two team uniform colors in the Godot inspector.
The follow camera smooths position and adds up to 1.5 m of velocity-based lookahead.
Both views keep consistent field-relative axes. The HUD reports the committed tick,
speed and gait or transition. V shows the run and sprint caps, signed rate of speed
change, facing, accepted desire, velocity direction, active clip and simulation
profile. Arrows show facing (gold), accepted desire (magenta) and velocity (cyan).

The driver commits at most four ticks per render frame and drops excess accumulated
wall time after a stall. Position and shortest-path yaw interpolate between the last
two commits with one tick of render delay. Pause and reset show the committed pose.
Field paint has no gameplay effects. The drill has no player collisions, ball or other
player policies.

The field dimensions follow ADR-019. Five-yard lines and professional inbounds hashes at intervening one-yard intervals use the [field markings reference](https://operations.nfl.com/the-rules/nfl-rulebook). The scene uses procedural meshes and local materials.

## M1 rig staging and check

The client build stages `content/assets/export/m1/player.glb` into
`res://assets/m1/player.glb` when the canonical export exists. Run Godot's import
step after building to register the staged scene. Staged files, import metadata
and caches are generated locally. The controlled player uses the rig when the
import provides a skeleton and the Idle, Walk, Jog, Sprint and Brake clips. The capsule
is available with B and is selected automatically when the rig is unavailable.
Visual clips crossfade and scale playback from committed motion. The authored
ground-root stays in place and the snapshot drives the outer player transform.

`--m1-check` compares 1,680 direct runner commits to the same sprint, release,
strafe, backpedal, cut and boundary inputs at simulated 30, 60 and 120 render
frames per second. It checks snapshots, ordered events, applied commands,
checkpoint hashes and interpolated transforms. Add `--require-rig` to this check
after staging and importing the canonical GLB to require the rig and exercise the
model toggle at those frame rates. `--practice-check` still selects the M0 backend
and its original fixture metadata and checkpoint bytes.

## M0-09 content parity

From the repository root, run `./scripts/test-foundation.ps1` in PowerShell. It records
and verifies the authored 22-player base pack in the CLI and compares all four canonical
checkpoints against the actual Godot practice driver. The pack directory must be readable
by the engine. Pass an absolute path to start the same authored roster interactively:

```powershell
$pack = (Resolve-Path content/base).Path
& $godot --path src/OpenGridiron.Client -- --content $pack
& $godot --headless --path src/OpenGridiron.Client -- --practice-check --content $pack
```

The optional pack uses the current drill rules, two teams and up to 22 players. The
automated parity check expects the base pack’s reference field and 22-player roster.
Reset keeps the validated pack and reconstructs its tick-zero state.

## Synthetic parity fixture

`--practice-check` runs the same `PracticeDriver` and `PracticeController` as the client. It compares six half-step frames and one three-step catch-up frame to three direct `MatchRunner.AdvanceOneTick` calls. The check compares all 22 players' complete snapshots, ordered events and applied commands at each commit, then compares final canonical checkpoint hashes. The split-frame path also attempts a nonfinite move and a move targeting player 2 at tick 2. Both attempts are rejected and the controller can still use sequence 2 at tick 3. The check presents the split-frame snapshots through the production pose adapter and requires a final `OPENGRIDIRON_PRACTICE_CHECK_OK` marker.

Use `MatchRunner.CreateDrill(metadata, 22)` to reproduce the roster from the kernel. Use match ID 17, Contracts and configuration schema 1, `SimulationConfiguration.Default` (60 Hz, 100 yd between goals, 10 yd end zones, 160/3 yd width), and seeds `(Outcomes: 11, Intelligence: 13, WorldGeneration: 42)`. Use a content SHA-256 of 64 zeroes, rules `m0-04-movement-v1`, backend `m0-04-drill-v1`, build `m0-06-practice-fixture-v1`, environment `m0-06-parity-fixture`, and PRNG `splitmix64-v1`. Build, environment and content identifiers are stable fixture labels.

| Tick | Accepted commands for player/controller 1 | Ordered events |
|---|---|---|
| 1 | Sequence 1, `MoveIntent(1, 0, false)` | `MovementIntentApplied`, ordinal 0, player 1 |
| 2 | None | None |
| 3 | Sequence 2, `MoveIntent(0, 1, false)` | `MovementIntentApplied`, ordinal 0, player 1 |

Submit each command for its intended tick immediately before advancing. The following values were produced on Windows x64 with .NET 10 and Godot 4.7.2 .NET. Whole checkpoint hashes require identical full metadata. If the CLI uses its own metadata identity, compare player values and ordered events directly, or hash the OGK1 bytes from offset 36 through the end and compare event lists separately. That slice starts at the committed tick and includes random state and the complete ordered roster records. Compare with the same kernel build, runtime and architecture.

| Tick | Whole checkpoint SHA-256 | OGK1 payload SHA-256 |
|---|---|---|
| 0 | `631d13f0b09324406dfd654f1f4038c8bd98eab9b1c172ffefd27d558e9ddb4f` | `e51b39179d1a1e01be86747e7f1018c8cb63c6a34ebb2bad15613b5ddc8cb02d` |
| 1 | `0ce657e1366a0edcdf1298b76e396fd5635948aa164ba365e1866cf4d5525266` | `bfc1669b51e07cbfa7bf5b961805bc35d7d0de5a5c868078b17c3c352217bc30` |
| 2 | `5841603986a038f9e2ac052502e031dae5e8d0b2b75ad962d9c324b35601fa5c` | `6b2c77ce12e40e97ef14bad870846d05b6e5b199512612c9b2c99200b51dc19d` |
| 3 | `319f677b47e9a53813d60ea59b6fb4783d3fbc6746d2bcb099abf91719fcdd78` | `a8dd064785efff66163e14c1c70985230cdea85f8f9f0de06df3ad712cf0531b` |

## M0-A import staging

The artist may import calibration exports only in a disposable, self-contained Godot project outside the OpenGridiron worktree. Create a blank project with its own `project.godot`, copy the exported GLB and its relative dependencies into that project's `res://calibration/`, and let the pinned Godot editor import the copy. Instance the imported scene at identity scale and rotation. Measure the one-meter object, ground origin, local +Z front, and local +X left at one Godot unit per meter. Record the versions, source export path, import settings, measurements and screenshots in M0-A evidence. Keep all temporary imports, scene files and caches in that disposable project. Leave the OpenGridiron client and its working tree untouched during the import. The client owner can review the evidence with the artist for M0-09.
