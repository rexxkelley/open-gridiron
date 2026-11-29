# M1 practice player and locomotion assets

M1-04 and M1-05 deliver the first practice character and in-place clip library under the [M1 movement contract](M1-movement-contract.md). The original uniform has a shell helmet with an open face, a facemask and chinstrap, shoulder pads, jersey and geometric numerals, padded pants, receiver gloves and studded cleats. Individual pieces are editable in the [Blender source](../../content/assets/source/m1/player.blend). The [runtime GLB](../../content/assets/export/m1/player.glb) combines them into one skinned mesh with eight material surfaces. The [M7 player model pass](M7-player-model.md) documents the current geometry and material budgets. Attribution and terms are in [provenance](../../LICENSES/PROVENANCE.md#repository-assets).

## Rig and staging

- `PlayerRig` uses the 19-joint `PracticeHumanoid` rig. `Root` sits under the pelvis at ground level. Its chain is `Pelvis` → `Chest` → `Head`. Paired arms branch from `Chest` as `UpperArm` → `Forearm`. Paired legs branch from `Pelvis` as `Thigh` → `Shin` → `Foot`. Each paired joint has a `.L` or `.R` suffix.
- The non-deforming joints are `HelmetSocket` on `Head`, `ShoulderSocket.L/R` on the upper arms and `HandSocket.L/R` on the forearms. Arms, knees and waist have blended weights. Cleats, equipment and decorations use rigid weights where appropriate. Source pieces can be edited separately. Runtime part swapping would need a separate export.
- The neutral source pose is an A-pose and the saved action is `Idle`. Blender uses meters, −Y forward, +Z up and +X model-left. The human athlete body (see the [M7 player model](M7-player-model.md)) sets the rest joint positions. The helmet top sits at about 1.90 m and the client keeps 1.914 m as its height reference. In Godot the model faces +Z and model-left is +X. For the field yaw mapping use [ADR-019](../adr/019-field-coordinates-and-time.md).
- Stage the GLB at `res://assets/m1/player.glb`. Godot tints the `Jersey` and `Helmet` material surfaces with the scene's team colors and scales the model uniformly to the selected athlete's height. The shared mesh carries a blank jersey. The client prints each player's roster number into the jersey fabric at runtime through the jersey's `Print UV` layer and a print shader, colored to contrast with the team tint. The export carries a stationary `Root` in every action. The `Pelvis` carries crouch and weight transfer.

## Clips

Actions are sampled at 60 FPS. Durations exclude the duplicated end sample. In cycles, the named left-foot phase begins at zero and the right foot is half a cycle ahead. Percentages refer to each foot's own phase. Foot height is fitted to the lowest point on the modeled cleat, including its studs. Heel and toe roll move the contact point during stance, so the speeds describe the ankle path and do not guarantee exact contact-point locking in transitions or blended playback.

| Clip | Duration (s) | Contract nominal (m/s) | Loop | Foot contact |
|---|---:|---:|:---:|---|
| Idle | 2.000 | 0 | Yes | Both feet down throughout |
| Walk | 0.933 | 1.6 | Yes | Stance 0–58%, heel strike and toe-off, with double support |
| Jog | 0.733 | 3.4 | Yes | Stance 0–36%, midfoot contact, short flight between contacts |
| Run | 0.700 | 5.8 | Yes | Stance 0–28%, midfoot contact and heel recovery |
| Sprint | 0.633 | 8.5 | Yes | Stance 0–22%, forefoot contact, high heel recovery and longer flight |
| StrafeLeft / StrafeRight | 0.800 | 3.0 | Yes | Stance 0–55%. The lateral ankle path covers 1.65 m/s at native playback and preserves at least 12 cm between ankles at authored samples |
| Backpedal | 0.800 | 2.7 | Yes | Stance 0–55%, reversed travel with forward torso lean |
| Brake | 0.700 | 4.0 | No | Left lead, reach to 27%, plant through 48%, recover to ready stance |
| CutLeft / CutRight | 0.600 | 4.5 | No | Named side leads, lateral plant 27–48%, weight returns to ready stance |

The table lists the contract's classification speeds. The forward gaits are authored at 1.5, 3.4, 4.8 and 6.8 m/s; the client blends them by ground speed on one shared foot phase (see the [M7 locomotion pass](M7-locomotion-polish.md)). Strafe plays at its authored contact speed of 1.65 m/s and the client caps shuffle cadence at 2.4x. The [M7 animation pass](M7-animation-polish.md) adds bounded foot planting during moving gait stance.

## Continuous locomotion in Godot

Practice, passing, contact and exhibition use the same gait playback. Walk, Jog, Run and Sprint blend continuously by ground speed at one normalized stride phase; strafe and backpedal crossfade at that phase. Speed and direction hysteresis keep clips stable near gait boundaries, and a cut at speed carves through the turn rather than breaking into a shuffle. A short visual lean responds to lateral acceleration and braking from consecutive committed snapshots. A running reversal plants into the authored Brake clip; the Cut clips return to a ready stance and are not used in live locomotion. Event-driven actions such as throws and tackles still take priority. The lean rotates the rig around its ground origin. The actor's position and heading follow the interpolated simulation pose.

Build and import the client before running the headless contact check:

```powershell
$ogGodot = 'C:/Program Files/Godot 4/Godot_v4.7.2-stable_mono_win64_console.exe'
dotnet build src/OpenGridiron.Client
& $ogGodot --headless --path src/OpenGridiron.Client --import
& $ogGodot --headless --path src/OpenGridiron.Client -- --contact --contact-check
```

Look for `OPENGRIDIRON_CONTINUOUS_LOCOMOTION_OK fps=30,60,120`. The fixture turns a moving M3 rig from Run into both sideways gaits, compares the foot phase on both sides of the blend, and verifies banking, settling, stopping and tackle priority.

## Verification

- Reran the M0-A Blender checker against the existing calibration source and GLBs. It verified the meter cube, forward and left axes, ground origin and 19-joint proxy.
- Blender 5.3.0 build `02f0899d78e3` and glTF exporter 5.3.43 rebuilt the source and export. The source checker passed normalized weights, matching full bone matrices at cycle boundaries, root stationarity, and cleat heights within 1 mm of the floor in sampled stance frames. All eleven actions passed. It also checked the raw GLB for one embedded buffer, one mesh and skin, eight skinned material primitives and all action names.
- Inspected Blender Cycles renders of the rest model from the front, rear and three-quarter angles, and poses for jog contact and recovery, sprint flight, brake plant and left cut. These are spot checks for deformation and silhouette. Minor overlaps can remain at tight joints and gear interfaces.
- Godot 4.7.2 Mono `ed1daf0bf` imported the GLB in a disposable project at scale 1. The probe verified materials, axes, grounded rest bounds, all 19 joint names and all eleven durations. Root drift measured 0 m at all 120 Hz sample times. Advancing Jog, Sprint and Brake at 30, 60 and 120 Hz produced the same ankle transform at 0.3 s. This check exercises asset playback in isolation.
- Blender MCP reported 5.3.0, addon 2.0, protocol 16, with telemetry off. A read-only scene query confirmed the default live scene. Builds and renders used background Blender. No external assets, dependencies or generators were used.

## Reproduce

Run from the repository root. The Blender build replaces the edited source and GLB with the generated assets. Omit the build when verifying checked-in artifacts as-is.

```powershell
$ogSource = 'content/assets/source/m1'
blender -b --factory-startup --python-exit-code 1 --python "$ogSource/build.py"
blender -b --factory-startup "$ogSource/player.blend" --python-exit-code 1 --python "$ogSource/check_blender.py"
blender -b --factory-startup "$ogSource/player.blend" --python-exit-code 1 --python "$ogSource/render_evidence.py" -- "$env:TEMP/og-m1-evidence"

$ogGodot = 'C:/Program Files/Godot 4/Godot_v4.7.2-stable_mono_win64_console.exe'
$ogStage = Join-Path $env:TEMP ('opengridiron-m1-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $ogStage | Out-Null
Copy-Item "$ogSource/godot-check/*",content/assets/export/m1/player.glb -Destination $ogStage
& $ogGodot --headless --path $ogStage --import
if ($LASTEXITCODE -ne 0) { throw 'Godot import failed' }
& $ogGodot --headless --path $ogStage --script res://check.gd
if ($LASTEXITCODE -ne 0) { throw 'Godot asset checks failed' }
```
