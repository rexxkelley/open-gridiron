# M0-A asset pipeline evidence

Verified on Windows on 2026-11-25 against the [ADR-019 target](../adr/019-field-coordinates-and-time.md). The checkout still marks ADR-019 proposed. Assets are scoped to M0-A and establish no shared skeleton API.

## Assets and tools

- [Editable Blender source](../../content/assets/source/m0-a/m0-a.blend) contains `calibration` and `player` collections. The calibration collection starts hidden in the viewport so the proxy is easy to edit. Unhide it to see the reference geometry. [The authoring script](../../content/assets/source/m0-a/build.py) rebuilds the source and both GLBs from original primitives and materials. Rebuilding overwrites the generated `.blend` and GLBs.
- [`calibration.glb`](../../content/assets/export/m0-a/calibration.glb) contains an ivory one-metre cube, an amber origin disc, a cyan forward arrow and a coral left arrow. `GroundOrigin`, `ForwardTip` and `LeftTip` are precise transform markers. [`player.glb`](../../content/assets/export/m0-a/player.glb) contains the 1.90 m helmet-and-pads proxy, with the origin below the pelvis between the soles. Both exports use self-contained material factors and have no image dependencies. See [provenance](../../LICENSES/PROVENANCE.md#repository-assets).
- Blender 5.3.0 build `02f0899d78e3`, Khronos glTF Blender I/O `5.3.43`, Godot `4.7.2.stable.mono.official.ed1daf0bf`. Blender MCP `get_addon_status` returned native Blender 5.3.0, addon 2.0, matching protocol 16, and scene inspection, code execution and screenshot capabilities. Libraries and generators were off. A read-only `get_scene_info` with a calibration-name filter returned the live scene header and zero matching objects. Authoring and saving used isolated background Blender with factory settings.

Blender uses metric scale 1.0 and exports each selected collection as GLB with Y-up. The player uses sampled Actions at 30 FPS, the scene frame range, slide-to-zero, and includes non-deforming socket bones. Godot scene import used defaults, including root scale `1.0`, apply root scale enabled, named skins, animation import at 30 FPS, trimming disabled, immutable-track removal enabled, and materials embedded in the imported scene. There were no custom import scripts or subresource overrides.

## Measurements and playback

| Check | Blender source | Raw GLB | Godot import |
|---|---|---|---|
| Cube size | `(1, 1, 1)` m | `(1, 1, 1)` m | `(1, 1, 1)` m |
| Cube minimum | `(-1.15, 0.15, 0)` | `(-1.15, 0, -1.15)` | `(-1.15, 0, -1.15)` |
| Ground origin | `(0, 0, 0)` | `(0, 0, 0)` | `(0, 0, 0)` |
| Forward tip | `(0, -1, 0)` | `(0, 0, 1)` | `(0, 0, 1)` |
| Left tip | `(1, 0, 0)` | `(1, 0, 0)` | `(1, 0, 0)` |
| Player | Grounded soles, 1.90 m tall, 19 bones | 19 skin joints, `Idle` 2.000 s | Skinned meshes, Y bounds `0.0` to `1.899999976`, 19 bones |

The GLB and Godot preserve `(x, y, z) → (x, z, −y)`. Godot imported named calibration materials and player materials. `AnimationPlayer` advanced `Idle` from 0 to 1 to 2 s. The measured `Chest` rotation excursion was `2.9626654°` against an authored `3°`, with matching endpoints and a stationary root. A temporary Godot capture script also rendered the imported scenes at 0 and 1 s using Forward+ on Vulkan. Both inspected frames showed the two colored arrows and origin disc, the helmet and pads, chest and shoulder motion, and stationary soles. The captures used display offsets for the two scenes and were for visual inspection. The measurements above were taken at identity.

`CalibrationHumanoid` has `Root`, `Pelvis`, `Chest`, `Head`, `UpperArm.L/R`, `Forearm.L/R`, `Thigh.L/R`, `Shin.L/R` and `Foot.L/R`. Equipment attachment points are `HelmetSocket` on `Head`, `ShoulderSocket.L/R` on the upper arms and `HandSocket.L/R` on the forearms. Mesh segments are rigidly weighted. `Idle` has matching endpoints for looping and leaves feet and root stationary. Enable looping at import or in playback when integrating the asset.

## Reproduce from the repository root

```powershell
blender --background --factory-startup --python-exit-code 1 --python content/assets/source/m0-a/build.py
blender --background --factory-startup content/assets/source/m0-a/m0-a.blend --python-exit-code 1 --python content/assets/source/m0-a/check_blender.py

$godot = 'C:/Program Files/Godot 4/Godot_v4.7.2-stable_mono_win64_console.exe'
$stage = Join-Path ([System.IO.Path]::GetTempPath()) ('opengridiron-m0-a-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage | Out-Null
Copy-Item content/assets/source/m0-a/godot-check/*,content/assets/export/m0-a/*.glb -Destination $stage
& $godot --version
& $godot --headless --path $stage --import
if ($LASTEXITCODE -ne 0) { throw 'Godot scene import failed' }
& $godot --headless --path $stage --script res://check.gd
if ($LASTEXITCODE -ne 0) { throw 'M0-A Godot assertions failed' }
```

The Blender checker reports source and raw GLB results. Godot exits zero and prints `M0_A_GODOT_PASS` on success. A rebuild produced differing GLB bytes in mesh data despite identical parsed JSON. Validate regenerated exports with the measurements and playback checks above.

## Client handoff

M0-06 owns client staging. If validating the proxy there, copy the GLBs to an agreed path under the client `res://`, import at scale 1, and retain the capsule as the fallback. The local model front is `+Z`. At simulation heading `h`, the presentation adapter applies the ADR-019 position mapping and model yaw `normalize(h + π/2)`. Preserve snapshot authority over position, heading and collision. Import caches and temporary staging copies belong outside version control.

M0-09 can rerun the disposable import as part of independent review and coordinate client-specific checks with M0-06. The current evidence covers the calibration pipeline and idle. Locomotion, retargeting and joint-deformation quality remain for M1-04.

## M0-09 regeneration check

The independent M0-09 rerun regenerated both exports in a disposable copy. Both byte streams differed from the checked-in exports, and the player JSON changed one primitive’s index accessor reference. Blender source checks, the measured axes and dimensions, and Godot idle playback passed again. Reproduction is evaluated by those assertions.
