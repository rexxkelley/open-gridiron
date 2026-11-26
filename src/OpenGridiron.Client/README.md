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

The default launch remains the M1 movement drill. `--passing` starts the M2 passing
drill and `--passing-check` runs its headless check; both leave the M1 startup, content
pack, `--practice-check` and `--m1-check` regression paths available.

## M2 passing drill

Build and import before launching. The passing drill uses the frozen
`PassingDrill.Create(PassingOptions?)`, `RouteFor` and `RouteWaypoints` authority API and
renders only committed `MatchSnapshot.Passing` facts.

```powershell
dotnet build OpenGridiron.sln -c Debug
$godot = 'C:/Program Files/Godot 4/Godot_v4.7.2-stable_mono_win64_console.exe'
& $godot --headless --path src/OpenGridiron.Client --import
& $godot --path src/OpenGridiron.Client -- --passing
& $godot --headless --path src/OpenGridiron.Client -- --passing-check
& $godot --path src/OpenGridiron.Client -- --passing --seed 42 --route curl --snap under-center --players 5
```

| Action | Keyboard | Controller |
|---|---|---|
| Snap when ready, throw to the selected receiver when holding | Space | A |
| Select receivers 3–7 (slots 1–5) | 1–5 or Q/E | D-pad left/right |
| Cycle pass style Touch, Bullet, Lob | F | Y |
| Adjust placement offset (4 m bound) | I/J/K/L | Right stick |
| Clear placement | N | |
| Cycle the primary route and rebuild tick zero | T | D-pad up |
| Toggle shotgun/under-center and rebuild tick zero | G | D-pad down |
| Reset the passing drill | R | Back |
| Cycle follow, overhead and ball cameras | C | X |
| Cycle off, route, ball, reach and all debug overlays | V | R3 |
| Toggle rig and capsule fallbacks | B | B |
| Pause or resume | P | Start |
| Advance one tick while paused | Period | RB |
| Move the QB relative to the camera | WASD or arrows | Left stick |
| Request sprint | Shift | LB |
| Strafe or backpedal while holding facing | Ctrl | L3 |

The drill binds controller 1 to player 1, the QB, exactly as the authority contract
specifies. Receivers are player 3 through at most player 7. No receiver is bound to
human input and no defender is active. Placement is a field-relative offset submitted
as `BallIntent.PlacementMeters`; style is submitted as `BallIntent.Style`. The HUD shows
the committed phase, owner, style, placement, selected route, camera/debug mode,
rejection or queued-action message, and the latest pass diagnostics, including the
optional scheduled transition tick. Debug groups draw every receiver's reach envelope,
all route polylines mirrored by the receiver's lateral alignment, the committed ball
trail, and the authority's predicted landing and flight line. The client never computes
a catch, tackle, score or possession change.

`--passing-check` drives the real authority through a default snap and pass, verifies
malformed command rejection and immutable snapshots, compares two identical transcripts
tick by tick, validates route/waypoint and lateral-mirror APIs, and checks the ADR-019
ball quaternion, GLB local +Z correction, camera/debug/receiver/style/placement controls,
actor poses, animation track binding and fallbacks. It requires an integrated
`PassingDrill` and the rest of the M2 authority; the client itself adds no second
authority or placeholder outcomes. Add `--require-rig` to require an imported player rig,
or `--require-m2-assets` to require both the M2 actions rig and football GLB.

Animation selection is event driven. `SnapStarted` and `PassPreparing` use the
authority's `PassingSnapshot.ScheduledTransitionTick` to scale `ReceiveSnap` and `Throw`
so their secure/release poses land on the committed transition. `CatchOpportunity`
seeks `CatchRun`, `CatchHigh` or `CatchLow` to the authored catch-contact frame. The
client never starts or resolves a catch from wall clock or its own prediction.

## M2 asset staging and fallbacks

The build stages `content/assets/export/m2/football.glb` to
`res://assets/m2/football.glb` and `content/assets/export/m2/player-actions.glb` to
`res://assets/m2/player-actions.glb` when those canonical exports exist. Run Godot's
import step after building. The M2 actions rig is preferred when it provides the same
`PracticeHumanoid` skeleton names and the `ReceiveSnap`, `Throw` and `CatchRun` clips;
the optional `PreSnap`, `Dropback`, `Carry`, `CatchHigh` and `CatchLow` clips are used
when available. The shipped action library has eight action clips but no locomotion
clips, so the client copies the staged M1 `Idle`, `Walk`, `Jog`, `Run`, `Sprint`,
`StrafeLeft`, `StrafeRight`, `Backpedal`, `Brake` and cut clips into the M2 player's
default animation library when their track paths resolve on the shared rig. If the M2
rig is absent or invalid, the client falls back to the staged M1 `player.glb` and its
locomotion clips, then to capsules. The football GLB is rendered from authoritative
position and quaternion; if it is absent, an original procedural ball is shown. The
canonical ball asset has its origin at the geometric center and its long axis on local
+Z; the client applies the ADR-019 proper basis change and a local +Z to simulation +X
correction. Staged assets, import metadata and caches stay local and ignored.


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
| 0 | `7bbe1ea447d0d6bd15b0e1b15677ef31762166534442947eb917a326850212bd` | `22688c04ad5297064cd6489737291eb83ac6ddda0ecc5ffa0f5ddc79b461caa9` |
| 1 | `92c540625df8a9f4bd10abbfd46faaa4e46224dd34d12c89e124050c625b5773` | `18f04a8eb2758d918f570c815533379582aae6fc46b511d13b7ae33f37ff9314` |
| 2 | `46ea16fdcf1cd33812a5734c4046f8a304368b722827c720850589108406059c` | `b65aff886f2d036ae1f983e6803b35d15d47f2bb2e294f9ee590c1e970c4a29f` |
| 3 | `10315604866f75d45d8b892ab56bd847c124ef3affef636f937bd7858a90c14f` | `8c05183bdfe92f51e3897ff614f08a7bcf1111f3e7ae914da153b1234f1e2c1e` |

## M0-A import staging

The artist may import calibration exports only in a disposable, self-contained Godot project outside the OpenGridiron worktree. Create a blank project with its own `project.godot`, copy the exported GLB and its relative dependencies into that project's `res://calibration/`, and let the pinned Godot editor import the copy. Instance the imported scene at identity scale and rotation. Measure the one-meter object, ground origin, local +Z front, and local +X left at one Godot unit per meter. Record the versions, source export path, import settings, measurements and screenshots in M0-A evidence. Keep all temporary imports, scene files and caches in that disposable project. Leave the OpenGridiron client and its working tree untouched during the import. The client owner can review the evidence with the artist for M0-09.
