# M2 football and gameplay-action assets

M2-06 art package, implemented from the frozen [M2 passing contract](M2-passing-contract.md) at `f7badb5` on top of the [M1 character handoff](M1-character.md). The package owns only `content/assets/source/m2`, `content/assets/export/m2`, this document and one `m2.passing-assets` provenance row. M1 source and exports are unchanged. The assets are presentation data; they do not decide possession, contact, catches, scores or ball trajectories.

## Football

- Source: [football.blend](../../content/assets/source/m2/football.blend), rebuilt by [build_football.py](../../content/assets/source/m2/build_football.py).
- Canonical runtime asset: [football.glb](../../content/assets/export/m2/football.glb), 526,196 bytes in this checkout.
- Geometry: original leather body, four raised longitudinal panel seams, a raised dark lace bed with nine cream laces and two side rails, and four cream stripe bands in two pairs toward the ends. The top seam sits under the laces. There are no image textures, imported meshes, fonts or external materials.
- Scale and orientation: 0.280 m long with a 0.169 m leather diameter. The origin is the geometric centre. In Blender the long axis is Y and the laces face +Z; the glTF Y-up conversion maps the mesh to the contract's GLB/Godot local +Z long axis and +Y laces. The exported node has no added transform.
- Materials: `FootballLeather`, `FootballPanelSeam`, `FootballStripe`, `FootballLaceBed` and `FootballLace`. The GLB contains one mesh with five material primitives, one embedded buffer, no skin, no animation and no images. Raised seams and laces extend the measured short-axis bounds by about 2 mm on each side.
- The part meshes remain separate in the `.blend`; the runtime GLB joins them into one mesh. The studio evidence raises a presentation copy by 8.45 cm so it rests on the floor; the canonical source is not moved.

## Gameplay action library

- Source: [player-actions.blend](../../content/assets/source/m2/player-actions.blend), rebuilt by [build_actions.py](../../content/assets/source/m2/build_actions.py) from [animation.py](../../content/assets/source/m2/animation.py).
- Canonical runtime asset: [player-actions.glb](../../content/assets/export/m2/player-actions.glb), rebuilt with the [M7 shared player model](M7-player-model.md).
- Rig reuse: the builder appends all objects from `content/assets/source/m1/player.blend`, removes the M1 action datablocks, and authors the M2 actions on the same 19-joint `PracticeHumanoid` hierarchy. `Root` stays at the ground origin. The five sockets keep identity local transforms. The M1 source/exports are read-only inputs and are not edited.
- The `.blend` keeps the editable M1 mesh parts and every action. The GLB joins the parts into one skinned mesh with eight material primitives and one 19-joint skin, then embeds the twelve sampled actions. The M1 mesh and textile map are embedded in the action library.
- All clips are sampled at 30 FPS. `Root` translation and rotation are zero in every sample. The pelvis carries crouch and weight shift, and feet are solved against the actual cleat vertices. The right-hand socket stays in the forearm's local frame; only the shoulder, upper arm and forearm are animated.
- The character is right-handed. Left/right follows M1: model-left is +X in Blender, and `HandSocket.R` is the throwing and ball-carry anchor.

| Action | Duration | Frames | Loop | Intended presentation use | Artist notes |
|---|---:|:---:|:---:|---|---|
| `PreSnap` | 2.000 s | 1–61 | Yes | Pre-snap scan and ready hold | Both hands at the chest, subtle weight shift, head scans left then right; endpoints match. |
| `ReceiveSnap` | 0.800 s | 1–25 | No | Shotgun snap reception | Hands reach forward at 0–0.3 s, pull the ball to the chest at 0.4–0.6 s, settle at 0.8 s. |
| `Dropback` | 1.200 s | 1–37 | No | In-place three-step QB drop | Right, left, right kick-slide steps; ends in a set stance with the feet back and the root fixed. |
| `Carry` | 0.800 s | 1–25 | Yes | Ball-carrier stride | Left contact at frame 1, right contact at frame 13; right hand at the ribs, left arm pumps; endpoints match. |
| `Throw` | 1.000 s | 1–31 | No | Right-handed release | Gather by frame 5, ball cocked behind the ear by 9, release at frame 12 (0.367 s), follow-through across the body by 20, settle at 31 (2026-12-01 revision). |
| `CatchRun` | 1.200 s | 1–37 | No | Catch and transition to run | Full reach at frame 7, catch at 12 (0.37 s), tuck by 21, running contacts at 26 and 31. |
| `CatchHigh` | 0.900 s | 1–28 | No | Above-helmet catch | Both hands reach to 1.88 m at frame 7, gather at 11, pull to the chest by 22, ready at 28. |
| `CatchLow` | 0.900 s | 1–28 | No | Low scoop | Deep crouch at frame 6, hands at 0.62 m at 11, gather at 16, chest by 22, ready at 28. |

Loop seams for `PreSnap` and `Carry` match all 19 bone matrices within 1e-5. One-shot clips do not claim matching endpoints: `Throw` ends in follow-through, `Dropback` in a set stance and `CatchRun` in a stride.

The [M7 animation pass](M7-animation-polish.md) updates pose interpolation and elbow tracking across these actions. The table retains the original timing markers.

The [M7 football actions follow-up](M7-football-actions.md) adds `ThrowBullet`, `ThrowLob`, `ThrowRunLeft` and `ThrowRunRight` and revises the original delivery. The action library now contains twelve clips. The [2026-12-01 quality pass](M7-animation-polish.md#2026-12-01-quality-pass) re-authors all five throws so the release wrist meets the simulation's release origin; every release row below is that one target.

### Right-hand placement reference

Approximate `HandSocket.R` positions in Blender armature space at M1 reference height (1.912 m). Scale positions with the runtime athlete height. These are wrist targets, not ball centres.

| Phase | Frame | `HandSocket.R` (x, y, z) m |
|---|---:|---|
| Chest hold (`PreSnap`, `Dropback`) | 1 | (−0.058, −0.162, 1.242) |
| Snap secured (`ReceiveSnap`) | 18 | (−0.055, −0.171, 1.245) |
| Carry contact (`Carry`) | 1 | (−0.210, −0.090, 1.140) |
| Touch ball cocked (`Throw`) | 9 | (−0.310, 0.190, 1.600) |
| Touch release (`Throw`) | 12 | (−0.165, −0.170, 1.483) |
| Bullet release (`ThrowBullet`) | 10 | (−0.165, −0.170, 1.483) |
| Lob release (`ThrowLob`) | 14 | (−0.165, −0.170, 1.483) |
| Left rollout release (`ThrowRunLeft`) | 11 | (−0.165, −0.170, 1.483) |
| Right rollout release (`ThrowRunRight`) | 11 | (−0.165, −0.170, 1.483) |
| Catch extension (`CatchRun`) | 12 | (−0.053, −0.400, 1.488) |
| Catch tuck (`CatchRun`) | 21 | (−0.211, −0.083, 1.160) |
| High reach (`CatchHigh`) | 7 | (−0.089, −0.189, 1.882) |
| Low scoop (`CatchLow`) | 11 | (−0.041, −0.293, 0.622) |

Presentation should attach the football at `HandSocket.R` with a small local offset toward the palm and tune it against the two-hand hold poses; 0.06–0.07 m along the socket's local +Y is a practical starting point. Keep the ball's long axis +Z at identity and choose a held orientation in presentation. On release, switch the same frame to the authoritative ball snapshot position/quaternion; on a catch, switch from the authoritative ball to the socket at the committed catch event. Never write the attachment back into the simulation.

Select and time clips from committed phase events, not wall clock: align `Throw` frame 19 with the release event, align `ReceiveSnap`'s secure hold with the snap reception, and align the catch window in `CatchRun`/`CatchHigh`/`CatchLow` with the committed catch opportunity. Crossfade after the authored key poses rather than stretching gait contact phases. The clips are in place and supply no root motion.

## Verification

Toolchain: Blender 5.3.0 build `02f0899d78e3`, Khronos glTF Blender I/O `5.3.43`, Godot `4.7.2.stable.mono.official.ed1daf0bf`. Blender MCP `get_addon_status` reported native 5.3.0, addon 2.0 and protocol 16 with telemetry off and all external libraries/generators off; a read-only `get_scene_info` returned the default live scene. Authoring, saving, export and rendering used isolated `blender -b --factory-startup` runs. MCP was not used to mutate the scene.

The committed checker [check_m2.py](../../content/assets/source/m2/check_m2.py) opened both sources and parsed both GLBs. It reported:

- Football source: five materials, separate editable lace/stripe/panel parts, symmetric leather bounds, origin at 0, long axis 0.280 m and leather diameter 0.169 m.
- Football GLB: one mesh with five primitives, no images/animations/skin, one embedded buffer, +Z long axis, laces on +Y, leather centre at 0 and outer short-axis bounds within 0.176 m.
- Actions source: exactly eight actions, 19 M1 joints and parents, 30 FPS, zero root drift, zero socket local motion, loop seam <1e-5, all sampled cleat soles at or above −0.0000 m.
- Actions GLB: one 19-joint skin, eight material primitives, eight animations of 2.0/0.8/1.2/0.8/1.0/1.2/0.9/0.9 s, 57 sampled channels each, constant `Root`, `HandSocket.L/R` and `HelmetSocket` transforms, and one embedded buffer with no images or external URIs.

Measured right-hand travel from the source check: `ReceiveSnap` 0.177 m, `Throw` 0.496 m (peak height 1.624 m), `CatchRun` 0.404 m, `CatchHigh` 0.365 m (peak 1.882 m) and `CatchLow` 0.682 m (low point 0.622 m). `Carry` and `Dropback` keep the right hand at the ball/chest while the legs work.

Godot imported both GLBs in a disposable project with default scene import. The probe reported football bounds `P (-0.0874, -0.0874, -0.14)`, `S (0.1748, 0.175956, 0.28)` with all five materials, and a grounded M1 rest mesh with 19 bones, eight material surfaces and eight clips. It sampled each clip at 120 Hz: root drift was 0 m, the right hand socket stayed locally constant, loop endpoints matched, and the exercise checks above passed. It printed `M2_FOOTBALL_GODOT_PASS`, `M2_ACTIONS_GODOT_PASS` and `M2_GODOT_PASS`.

Visual spot checks were rendered with Cycles from the saved sources to `%TEMP%\og-m2-evidence`: `football-three-quarter.png`, `football-laces.png`, `football-end.png`, `receive-snap.png`, `throw-windup.png`, `throw-release.png`, `throw-release-side.png`, `catch-run.png`, `catch-high.png`, `catch-low.png`, `carry-contact.png` and `dropback-set.png`. The renders confirmed the laces, stripe bands, panel seams and pointed silhouette; grounded feet; a left-foot-forward throwing-release silhouette; a tucked carry; a crouched low catch; and an above-helmet high catch. The PNGs are temporary review evidence and are not committed, following the pipeline rule for generated images.

## Reproduce from the repository root

Building replaces the checked-in `.blend` sources and GLBs. M1 files are read but never written.

```powershell
blender -b --factory-startup --python-exit-code 1 --python content/assets/source/m2/build_football.py
blender -b --factory-startup --python-exit-code 1 --python content/assets/source/m2/build_actions.py
blender -b --factory-startup --python-exit-code 1 --python content/assets/source/m2/check_m2.py
blender -b --factory-startup --python-exit-code 1 --python content/assets/source/m2/render_evidence.py -- "$env:TEMP\og-m2-evidence"

$godot = 'C:/Program Files/Godot 4/Godot_v4.7.2-stable_mono_win64_console.exe'
$stage = Join-Path $env:TEMP ('opengridiron-m2-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage | Out-Null
Copy-Item content/assets/source/m2/godot-check/*,content/assets/export/m2/*.glb -Destination $stage
& $godot --headless --path $stage --import
if ($LASTEXITCODE -ne 0) { throw 'Godot import failed' }
& $godot --headless --path $stage --script res://check.gd
if ($LASTEXITCODE -ne 0) { throw 'M2 asset checks failed' }
```

Regenerated GLB bytes can differ while the parsed structure, measurements and playback assertions remain the gate. The committed `.blend` and GLB files are the reviewed artifacts.

## Known limitations and handoff

- Animation is original, hand-authored and IK-baked for this practice rig, not motion capture. Founder visual acceptance is still required for timing, foot slide and pad intersections.
- No ball is included in the action GLB. Attachment, held orientation, release and catch handoff are presentation responsibilities driven by committed events.
- There is no runtime foot IK. Authored contact frames and cleat grounding are stable, but aggressive crossfades can slide feet.
- Extreme high/low reaches can bring the gloves close to the helmet or knee pads; the rendered poses are readable at reference height, but the client should check scaled athletes.
- The library is right-handed. A left-handed variant needs a future mirror/authoring pass.
- `Dropback` is intentionally in place, and `CatchRun` combines reception with the first running stride. Fine-grained breaking/tackle work belongs to M3.
- The ball uses geometric panels and material factors rather than painted textures. Raised seams/laces explain the slightly larger outer short-axis bound.
- M2-07 should stage these files under `res://assets/m2/`, use the committed phase events for selection and keep the authoritative ball snapshot as the only source of ball position, orientation and possession. The [asset pipeline](../ASSET_PIPELINE.md) and [provenance](../../LICENSES/PROVENANCE.md#repository-assets) remain the governing conventions.
