# M3 contact animation assets

M3-07 contact animation package, built on the frozen [M3 contact contract](M3-contact-contract.md) at `85470e7`. The package owns `content/assets/source/m3`, `content/assets/export/m3` and this document only. It does not change contracts, simulation, client code, the M1/M2 sources or the M1/M2 exports. The assets are presentation data: no clip decides a tackle, block, catch, fumble, score or possession outcome.

## Asset summary

- Source: [player-contact.blend](../../content/assets/source/m3/player-contact.blend), 1,174,796 bytes in this checkout, rebuilt by [build_contact.py](../../content/assets/source/m3/build_contact.py) from [animation.py](../../content/assets/source/m3/animation.py).
- Canonical runtime asset: [player-contact.glb](../../content/assets/export/m3/player-contact.glb), rebuilt by the [M7 animation pass](M7-animation-polish.md).
- Rig reuse: the build appends every object from [content/assets/source/m1/player.blend](../../content/assets/source/m1/player.blend) exactly as the M2 action build did. The M1 action datablocks are removed in the new source and replaced by the M3 actions. The M1 19-joint `PracticeHumanoid` hierarchy, mesh parts, materials, sockets, ground origin and axis conventions are unchanged.
- The `.blend` keeps the editable M1 mesh parts, the 19-joint rig and all seventeen action datablocks. The GLB joins the parts into one skinned mesh with eight material primitives, one 19-joint skin one embedded buffer and the shared textile normal map from the [M7 model pass](M7-player-model.md).
- All clips are in place: `Root` translation and rotation are zero on every sample. `Pelvis` and the deform joints carry crouch, weight transfer, body line, fall and get-up. Feet are solved against the actual cleat vertices; wrists are solved with a two-bone arm solve.
- Sampling: 60 FPS, one baked key per frame on every source curve. Constant GLB channels are reduced to two keys by the exporter; the animated channels retain every sample. Durations exclude the duplicated end sample.
- The M7 pass adds BullRushDrive for sustained defensive engagement.
- No image textures, external meshes, fonts, motion capture, audio, team marks, downloads or external generative services are used.

## Provenance

| Asset ID | Paths | Source / author | Date | License | Generation method |
|---|---|---|---|---|---|
| `m3.player-contact-source` | `content/assets/source/m3/player-contact.blend`, `animation.py`, `build_contact.py`, `check_m3.py`, `render_evidence.py` | OpenGridiron contributors, AI-assisted Blender Python authored for this project | 2026-11-26 | Original art and animation data: CC-BY-4.0. Authoring scripts: original project code under the repository's code licensing. | Reproducible headless Blender build on the unchanged M1 rig; procedural pose keys, analytic leg and arm IK, linear 60 FPS bake. |
| `m3.player-contact` | `content/assets/export/m3/player-contact.glb` | OpenGridiron contributors, AI-assisted Blender Python authored for this project | 2026-11-26 | CC-BY-4.0 | Exported from the source with the M2 exporter settings: glTF 2.0 binary, Y-up conversion, one embedded buffer, eight material primitives, one 19-joint skin, sixteen sampled actions. |
| `m3.contact-actions` | the sixteen named actions in the source and GLB | OpenGridiron contributors, AI-assisted Blender Python authored for this project | 2026-11-26 | CC-BY-4.0 | In-place original contact and stance clips; phase markers stored as Blender action pose markers and documented below. |

Attribution: "OpenGridiron contributors". No third-party assets or inputs are present. The canonical provenance row belongs in [LICENSES/PROVENANCE.md](../../LICENSES/PROVENANCE.md#repository-assets); that file is outside this ticket's owned paths, so the row is recorded here for the lead to merge:

```text
| `m3.player-contact` | `content/assets/source/m3/player-contact.blend`, `content/assets/export/m3/player-contact.glb` | OpenGridiron contributors, AI-assisted Blender Python authored for this project, 2026-11-26 | CC-BY-4.0 | Original sixteen in-place contact actions appended to the unchanged M1 `PracticeHumanoid` rig. No imported models, fonts, textures, motion capture, audio or team marks. Credit OpenGridiron contributors. Blender 5.3.0 build 02f0899d78e3, glTF I/O 5.3.43. 60 FPS, stationary ground root, 1.914 m reference rest height. See [M3 asset notes](../docs/milestones/M3-assets.md). |
```

Tool versions actually used: Blender 5.3.0 build `02f0899d78e3`; Khronos glTF Blender I/O `5.3.43`; Godot `4.7.2.stable.mono.official.ed1daf0bf`. Blender MCP reported native Blender 5.3.0, add-on 2.0, protocol 16, telemetry off and all external libraries/generators off; it was used for read-only inspection only. All authoring, saving, export and rendering ran in isolated `blender -b --factory-startup` processes.

## Skeleton and export compatibility

- Skeleton: the M1 `PracticeHumanoid` rig, 19 joints. `Root` → `Pelvis` → `Chest` → `Head`; `UpperArm` → `Forearm` pairs from `Chest`; `Thigh` → `Shin` → `Foot` pairs from `Pelvis`; `.L`/`.R` suffixes. Non-deforming `HelmetSocket`, `ShoulderSocket.L/R` and `HandSocket.L/R` keep identity local transforms in every sample.
- Ground root: `Root` sits at the ground origin. Its pose translation is zero and its orientation is identity on every sample in every clip. In the source check, root drift was `0.000000 m` for all sixteen clips. The pelvis offset is a pose, not root motion; do not feed it back into simulation.
- Axes and scale: the M1 convention is unchanged. Blender uses 1 unit = 1 m, local −Y forward, +Z up and +X model-left. The glTF Y-up conversion maps this to GLB/Godot local +Z forward, +Y up and +X left. The exported rest mesh is grounded at `Y = 0` and is 1.914361 m tall in Godot, matching M1.
- Materials: eight surfaces with the M1 names `Skin`, `JerseyTrim`, `Graphite`, `Jersey`, `Markings`, `Helmet`, `Facemask`, `Pants`; `Jersey` and `Helmet` are preserved for team tinting.
- Exporter settings are the M2 settings: `export_format="GLB"`, `use_selection=True`, `export_yup=True`, `export_animations=True`, `export_animation_mode="ACTIONS"`, `export_frame_range=False`, `export_force_sampling=True`, `export_anim_slide_to_zero=True`, `export_def_bones=False`, `export_extras=True`. The GLB has one embedded buffer and no external URIs. The shared textile normal map is part of the GLB.

## Clip inventory

The [M7 football actions follow-up](M7-football-actions.md) adds carrier moves, a slide-down loop and two tackle variations. The [M7 stances and reactions pass](M7-stances-and-reactions.md) adds position stances, special-teams stances and actions, and score reactions. The [M7 tackling pass](M7-tackling.md) adds strikes, misses, escapes, stumbles, paired finishes and get-ups with left and right versions. The [M7 player motion pass](M7-player-motion.md) adds line play, catches, cuts and carrier moves. The [M7 ball handling pass](M7-ball-handling.md) adds quarterback, exchange, return, kicking and two-man clips. The [M7 coverage pass](M7-coverage-recovery.md) adds press coverage, routes, loose balls, back protection and what follows the whistle. All are listed in the [animation inventory](M7-animation-inventory.md). The current library contains 1,171 clips, including the three paired wrap finish and landing clips from #36.

The action name is the clip name in both the `.blend` and the GLB. Frame numbers are 1-based baked frames at 60 FPS; time from the start of the action is `(frame − 1) / 60`. The same markers are stored as action pose markers in the `.blend`. glTF does not export markers, so use this table for runtime event alignment.

| Clip | Duration | Frames | Loop | Contact phase markers (frame @ time) | Intended presentation use |
|---|---:|---:|:---:|---|---|
| `TackleWrap` | 0.800 s | 48 | No | Engage 7 @ 0.100 s; Impact 16 @ 0.250 s; Settle 40 @ 0.650 s | Defender wrap and squeeze from a committed wrap attempt. Arms close around the carrier's chest/back; feet drive. |
| `TackleDive` | 1.000 s | 60 | No | Engage 10 @ 0.150 s; Impact 30 @ 0.483 s; Settle 54 @ 0.883 s | Open-field dive/leg tackle. Crouch, launch, extended dive, prone settle. Chain to `Grounded` after the settle. |
| `Stumble` | 0.700 s | 42 | No | Impact 6 @ 0.083 s; Stagger 18 @ 0.283 s; Recover 36 @ 0.583 s | Glancing contact or lost balance. Torso rocks back, arms flail, recovery to ready. |
| `BrokenTackle` | 0.800 s | 48 | No | Engage 8 @ 0.117 s; Break 26 @ 0.417 s; Drive 42 @ 0.683 s | Carrier breaks an arm tackle and drives out. Starts and ends in a carry posture. |
| `FallForward` | 0.750 s | 45 | No | Loss 6 @ 0.083 s; Fall 24 @ 0.383 s; Impact 34 @ 0.550 s; Settle 45 @ 0.733 s | Forward loss of balance to a prone brace. Its settle matches the start of `Grounded` closely. |
| `Grounded` | 1.200 s | 72 | Yes | Settle 1 @ 0.000 s; BreathIn 24 @ 0.383 s; BreathOut 48 @ 0.783 s | Prone downed idle with a subtle breath and head turn. Loop while the committed state is downed. |
| `GetUp` | 1.300 s | 78 | No | Push 12 @ 0.183 s; Knee 36 @ 0.583 s; Rise 60 @ 0.983 s; Stand 78 @ 1.283 s | Push from prone through a knee to the ready stance. Ends at the M1 ready pose. |
| `OLStance` | 1.000 s | 60 | Yes | Set 1 @ 0.000 s; SwayLeft 16 @ 0.250 s; SwayRight 46 @ 0.750 s | Two-point pass-set stance; hands ready at chest, knees bent, subtle weight sway. |
| `DLStance` | 1.000 s | 60 | Yes | Set 1 @ 0.000 s; SwayLeft 16 @ 0.250 s; SwayRight 46 @ 0.750 s | Two-point rush stance; lower hips than the OL stance, hands on thighs, subtle sway. |
| `BlockEngage` | 0.600 s | 36 | No | Engage 8 @ 0.117 s; Impact 16 @ 0.250 s; Lock 30 @ 0.483 s | First punch and lock. Starts at `OLStance`, hands punch to the defender's chest, then lock. |
| `BlockDrive` | 0.800 s | 48 | Yes | Load 8 @ 0.117 s; Drive 20 @ 0.317 s; Plant 40 @ 0.650 s | Sustained drive with locked hands and alternating short steps. Replay while leverage holds. |
| `BullRush` | 0.800 s | 48 | No | Burst 8 @ 0.117 s; Contact 20 @ 0.317 s; Drive 40 @ 0.650 s | Low burst into a high-handed power rush. Starts at `DLStance`; use when the rush technique is a bull rush. |
| `BullRushDrive` | 0.800 s | 48 | Yes | LeftStep 13 @ 0.200 s, RightStep 37 @ 0.600 s | Sustained power rush with alternating steps and hands at contact height. |
| `BlockShed` | 0.700 s | 42 | No | Engage 6 @ 0.083 s; Swipe 18 @ 0.283 s; Shed 30 @ 0.483 s; Settle 42 @ 0.683 s | Rip/swim swipe, turn and step to shed; ends in a ready stance. |
| `CatchElevated` | 0.900 s | 54 | No | Plant 8 @ 0.117 s; Jump 20 @ 0.317 s; Catch 30 @ 0.483 s; Land 46 @ 0.750 s | Two-hand elevated catch. Hands reach 2.08 m at the catch marker; airborne feet, then land. |
| `PassBreakup` | 0.800 s | 48 | No | Shuffle 8 @ 0.117 s; Plant 18 @ 0.283 s; Swat 28 @ 0.450 s; Land 40 @ 0.650 s | Backpedal, plant, jump and swat with the right hand. Right wrist is 1.821 m at the swat marker. |
| `CarryProtect` | 0.800 s | 48 | Yes | Set 1 @ 0.000 s; StepLeft 12 @ 0.183 s; Contact 24 @ 0.383 s; StepRight 36 @ 0.583 s | Crouched two-hand ball security with a small shuffle. Loop while carrying into contact. |

### Playback and blending

All clips are authored at nominal playback speed **1.0**. Playback may be scaled within roughly ±15% for feel, but do not stretch or compress the contact phase markers to fit a wall-clock timer; align the marker to the committed event and let the clip finish. The blend times below are suggestions for a 0.1–0.2 s crossfade. Start the blend after the previous clip's contact phase, not during it.

| Clip | Nominal speed | Blend in | Blend out | Notes |
|---|---:|---:|---:|---|
| `TackleWrap` | 1.0 | 0.10 s | 0.20 s | Hold the squeeze until the committed wrap resolves; blend to `Grounded`, `GetUp` or `BrokenTackle`. |
| `TackleDive` | 1.0 | 0.10 s | 0.25 s | Do not blend out before the impact marker; chain to `Grounded`. |
| `Stumble` | 1.0 | 0.08 s | 0.20 s | Blend back to `CarryProtect`/idle after the recover marker. |
| `BrokenTackle` | 1.0 | 0.10 s | 0.15 s | Return to `CarryProtect` after the drive marker. |
| `FallForward` | 1.0 | 0.10 s | 0.20 s | The settle is close to `Grounded`; prefer a short crossfade. |
| `Grounded` | 1.0 | 0.15 s | 0.20 s | Loop; use `GetUp` for the exit. |
| `GetUp` | 1.0 | 0.15 s | 0.15 s | Exit at the stand marker; blend to idle/locomotion. |
| `OLStance` | 1.0 | 0.15 s | 0.12 s | Loop; blend to `BlockEngage` on the committed engagement. |
| `DLStance` | 1.0 | 0.15 s | 0.12 s | Loop; blend to `BullRush`/`BlockShed` on the committed rush or shed. |
| `BlockEngage` | 1.0 | 0.10 s | 0.12 s | Lock at 0.483 s; transition to `BlockDrive` while engaged. |
| `BlockDrive` | 1.0 | 0.10 s | 0.15 s | Loop the drive while leverage holds. Crossfade to `BlockShed` when it breaks. |
| `BullRush` | 1.0 | 0.10 s | 0.15 s | Contact at 0.317 s. Crossfade to `BullRushDrive` as engagement continues. |
| `BlockShed` | 1.0 | 0.08 s | 0.15 s | Exit to ready or rush after the settle. |
| `CatchElevated` | 1.0 | 0.10 s | 0.15 s | Align the catch marker with the committed catch opportunity; switch the ball to the authoritative state at that event. |
| `PassBreakup` | 1.0 | 0.08 s | 0.15 s | Align the swat marker with the contest; blend to landing/ready. |
| `CarryProtect` | 1.0 | 0.15 s | 0.12 s | Loop while carrying; blend to `TackleWrap`, `Stumble` or `BrokenTackle` on contact. |

## Contact anchors and pair staging

The clips contain no opponent transform. A paired visual is cosmetic: the client places the partner from the committed contact orientation, facing and fraction, then plays the matching clip. The measurements below are armature-space positions in the clip at the named marker. They are useful as starting offsets, not authoritative positions.

| Clip / marker | Measured anchor | Pair guidance |
|---|---|---|
| `TackleWrap` / Impact (frame 16) | Wrist midpoint `(0.000, −0.470, 1.290) m` | In the evidence pair the carrier root is 0.580 m forward (−Y) with the same facing, putting its back plane at the wrists. The client should derive the offset from the committed contact geometry, not hard-code 0.580 m. |
| `BlockEngage` / Impact (frame 16) | OL wrist midpoint `(0.000, −0.460, 1.270) m` | Start the OL at the origin facing the blocker's opponent. |
| `BullRush` / Contact (frame 20) | DL wrist midpoint `(0.000, −0.420, 1.300) m` | Start the DL opposite the OL; a 0.84 m separation and a 180° facing turn put the hands in the same chest band in the evidence pair. |
| `CatchElevated` / Catch (frame 30) | Wrist midpoint `(0.000, −0.200, 2.080) m` | Godot sampled a peak right-hand height of 2.113 m near this pose. Place the ball at the committed catch point, not at the animated hands. |
| `PassBreakup` / Swat (frame 28) | Right wrist `(−0.120, −0.420, 1.821) m` | The defender's hand is lower than the receiver's catch point in the evidence pair, so a late defender can contest without occupying the same hand point. |
| `Grounded` / Settle | Pelvis head `z = 0.139 m`; hands `z = 0.155 m` | Keep the capsule at the committed downed position. The prone body extends forward of the ground root; do not convert the pelvis offset into root motion. |
| `TackleDive` / Settle | Pelvis head `z = 0.143 m` | The prone settle is suitable for a short blend to `Grounded`. |
| `GetUp` / Push | Wrists `z = 0.120 m` | Hands are under the shoulders for the push; use the floor contact as a visual reference. |
| `FallForward` / Settle | Pelvis head `z = 0.140 m` | The settle matches `Grounded` closely enough for a short crossfade. |

Line-battle evidence at a common scene frame 16 (before the DL's Contact marker): OL wrists `(0.000, −0.460, 1.270) m`; DL wrists become `(0.000, −0.479, 1.212) m` after the 180° turn and 0.84 m separation. The 1.9 cm planar and 5.8 cm height difference is visible as a slight hand-height mismatch. For exact contact, align the DL's Contact marker (frame 20) to the OL's Impact marker in the runtime rather than using a common frame.

## Paired wrap and drive finish

The #36 follow-up adds a 51-frame defender finish and two mirrored carrier landings. The defender plants a lead foot, lowers the shoulder, drives, then drops a knee. The carrier plants, turns the hip, braces with the free hand and keeps the other arm tucked. All three original actions are generated by `animation.py` and baked by `build_contact.py` on the existing rig.

At runtime the committed pair and incoming velocities initialize a visual contact constraint. The pair shares a bounded momentum offset as the ground slows it. The wrap closes against the combined contact radii and the arms follow the runner's pelvis through the drive. After the plant, gravity advances the lowering phase until the hips reach the landing pose. The three clips share phase markers so the finished poses can hold through the dead-ball view while the two authoritative roots stay at their committed spots.

## Runtime integration notes

- Select clips from committed contact events and phases, never from wall clock. Hold contact poses until the committed wrap/engagement/contest resolves. Blend after the named phase markers.
- The client stages the canonical GLB at `res://assets/m3/player-contact.glb` as required by the M3 contract. Staging and import are M3-08's responsibility; this ticket only verified the import in an isolated project.
- Pair alignment is cosmetic and must not write back to the simulation. Use the committed contact orientation, facing and fraction, plus the measured anchors above. The clips do not contain paired root motion.
- Ball attachment: use `HandSocket.R` with a small local palm offset (the M2 starting point was 0.06–0.07 m along the socket's local +Y). `CarryProtect` holds the ball at the ribs; `CatchElevated` brings both hands to the catch; `PassBreakup` swats with the right hand. Switch to the authoritative ball state at the committed catch/release/fumble event.
- Scale the character by athlete height / 1.912 m and scale hand/foot offsets with it. No foot IK is shipped; keep authored stance phases or add IK in the client later.
- `FallForward` → `Grounded` and `Grounded` → `GetUp` are the intended downed chain. `TackleWrap`/`TackleDive` can blend to `Grounded` after their settle markers. `BrokenTackle`/`Stumble` return to `CarryProtect`.
- The capsules remain the gameplay fallback. The asset package does not replace the capsule collider and does not require the GLB to be present for simulation.

## Verification

Commands were run from the repository root. Authoring, checking and rendering used the isolated Blender executable at:

```text
C:\Users\rexxs\AppData\Local\Programs\Blender 5.3\blender.exe
```

`blender --version` reported Blender 5.3.0, build `02f0899d78e3`, 2026-11-10. The glTF I/O add-on reported `5.3.43`.

```powershell
blender -b --factory-startup --python-exit-code 1 --python content/assets/source/m3/build_contact.py
blender -b --factory-startup --python-exit-code 1 --python content/assets/source/m3/check_m3.py
blender -b --factory-startup --python-exit-code 1 --python content/assets/source/m3/render_evidence.py -- "$env:TEMP\og-m3-evidence"
```

The original M3 build reported sixteen actions at 60 FPS, one action per required name, and wrote `player-contact.glb` with 17,356 faces and 17,546 vertices. Maximum wrist-target error was 0.0000 m for fourteen clips, 0.0028 m for `CatchElevated` and 0.0106 m for `FallForward` (both within the 1 cm acceptance used here). The source check passed all sixteen clips with `Root` drift `0.000000 m`, identity socket transforms, a stationary root, 97 source curves with `frames + 1` keys each, loop endpoint seams below `1e-5`, and lowest cleat soles at or above −0.0000 m. The lowest evaluated mesh points in the deep poses were −0.0016 m (`Grounded`), −0.0022 m (`FallForward`), −0.0067 m (`TackleDive`) and 0.0000 m (`GetUp` push); all are inside the 1 cm assertion and are recorded as minor pad/sock compression.

The original M3 GLB check passed: 19-joint skin, one mesh with eight material primitives, 16 animations, 57 channels per animation (13–14 sampled channels with `frames + 1` keys and 43–44 constant channels with two keys), exact durations, constant `Root` translation/rotation, constant sockets, one embedded buffer, no external URIs and no images. It printed `M3_GLB_PASS` and `M3_CHECKS_PASS`. The GLB is **1,377,840 bytes**.

Godot import check:

```powershell
$godot = 'C:/Program Files/Godot 4/Godot_v4.7.2-stable_mono_win64_console.exe'
$stage = Join-Path $env:TEMP ('opengridiron-m3-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage | Out-Null
Copy-Item content/assets/source/m3/godot-check/*,content/assets/export/m3/player-contact.glb -Destination $stage
& $godot --headless --path $stage --import
if ($LASTEXITCODE -ne 0) { throw 'Godot import failed' }
& $godot --headless --path $stage --script res://check.gd
if ($LASTEXITCODE -ne 0) { throw 'M3 asset checks failed' }
```

Godot `4.7.2.stable.mono.official.ed1daf0bf` imported the GLB with exit code 0. The probe reported rest bounds `P (−0.520376, 0.0, −0.162463)`, `S (1.040752, 1.914361, 0.378463)`, all 19 joint names and parents, eight material surfaces, all sixteen clips at the expected durations, constant root translation and rotation, stable hand sockets, matching loop endpoints for the four looping clips, and the pose assertions for the crouched OL/DL stances, the grounded pelvis, the elevated catch and the pass breakup. It printed `M3_CONTACT_GODOT_PASS` and `M3_GODOT_PASS`.

### Visual evidence

The render script wrote eighteen temporary PNGs to `%TEMP%\og-m3-evidence`. They are review evidence and are not committed, following the asset pipeline rule for generated images.

| PNG | What was inspected |
|---|---|
| `m3-tackle-wrap-pair.png` | Two characters: defender wrapping from behind at the measured wrist anchor; carrier in `CarryProtect`. The hands sit on the carrier's back plane; the pair reads as a wrap. |
| `m3-line-battle.png` | OL `BlockEngage` versus DL `BullRush` at a common frame; hands meet at chest height, helmets close, both feet planted. Slight hand-height mismatch from the pre-Contact DL frame. |
| `m3-catch-elevated.png` | Airborne receiver with both hands above the helmet at the catch; feet tucked; readable high-point silhouette. |
| `m3-catch-contest.png` | Receiver and defender contesting the high point; defender's hand is lower, as a late arrival. |
| `m3-grounded.png` | Prone downed body, helmet side down, arms out, legs extended; the torso is on the floor. |
| `m3-fall-forward.png` | Prone brace at the impact phase, before the settle. |
| `m3-tackle-dive.png` | Extended diving tackle at impact; body horizontal, hands forward, feet trailing. |
| `m3-tackle-dive-pair.png` | Optional cosmetic two-actor dive staging; approximate, not an anchor-aligned gameplay pair. |
| `m3-get-up.png` | Push-up/knee phase of the get-up with hands near the floor. |
| `m3-stumble.png` | Off-balance stagger with one foot lifted and arms out. |
| `m3-broken-tackle.png` | Twisted carry posture with one leg lifted, reading as a broken arm tackle. |
| `m3-ol-stance.png` | Two-point pass-set stance with hands ready at chest height. |
| `m3-dl-stance.png` | Lower two-point rush stance with hands on thighs. |
| `m3-block-drive.png` | Locked hands with a short drive step. |
| `m3-bull-rush.png` | Low burst to high hands at contact. |
| `m3-block-shed.png` | Rip/swim swipe with one arm high and the body turning. |
| `m3-pass-breakup.png` | Airborne right-hand swat above helmet height. |
| `m3-carry-protect.png` | Crouched two-hand ball-security pose. |

I inspected these PNGs at full size. The required evidence is present: the tackle contact pair, the OL/DL engagement, the elevated contested catch and the grounded pose. Minor observed issues are listed under known limitations. This is technical visual inspection; founder acceptance of feel and timing remains outstanding.

## Known limitations

- No foot IK and no ragdoll. The feet are solved to authored targets; crossfades can slide feet, especially between one-shot contact clips and locomotion. The capsule remains the gameplay fallback.
- Paired contact is cosmetic and approximate. Clips contain no opponent; the client must align partners from committed contact orientation/facing/fraction. The evidence pair uses fixed staging offsets and is not a gameplay assertion. Extreme pairings can put hands through pads or helmets; the intended use is a short, close contact pose.
- No ball or equipment is animated. Ball attachment, held orientation and catch/deflection handoff are runtime presentation responsibilities.
- `DLStance` and `BullRush` are two-point power poses, not a hand-on-ground three-point stance. A three-point variant would need a new authoring pass and a lower hand target than the current arm reach allows comfortably.
- The original prone poses had minor turf penetration at the pads and socks. The current prone set and its reference-build mesh sweep are documented in the [M7 football actions follow-up](M7-football-actions.md).
- Arm targets occasionally approach the two-bone reach limit: the measured maximum target error is 1.06 cm in `FallForward` and 0.28 cm in `CatchElevated`; the other fourteen clips are 0.0000 m. The arms are clamped to the reach, not stretched.
- The library is right-handed, following the M1 convention; the right hand is the ball/carry/swat anchor. A left-handed mirror is not included.
- The `.blend` and GLB are regenerated artifacts. GLB bytes can differ between Blender runs while the parsed structure, clip names, durations and playback assertions remain the gate. The committed files are the reviewed artifacts.
- Blender MCP was available for inspection but was not used to mutate the shared scene. Authoring and rendering were isolated background runs. No live viewport capture was used for the evidence; the renders were produced with Cycles and inspected as PNGs.

## Reproduce from the repository root

Building replaces the checked-in `.blend` source and GLB. M1 and M2 files are read-only inputs and are never written by these scripts.

```powershell
$ogSource = 'content/assets/source/m3'
blender -b --factory-startup --python-exit-code 1 --python "$ogSource/build_contact.py"
blender -b --factory-startup --python-exit-code 1 --python "$ogSource/check_m3.py"
blender -b --factory-startup --python-exit-code 1 --python "$ogSource/render_evidence.py" -- "$env:TEMP\og-m3-evidence"

$ogGodot = 'C:/Program Files/Godot 4/Godot_v4.7.2-stable_mono_win64_console.exe'
$ogStage = Join-Path $env:TEMP ('opengridiron-m3-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $ogStage | Out-Null
Copy-Item "$ogSource/godot-check/*",content/assets/export/m3/player-contact.glb -Destination $ogStage
& $ogGodot --headless --path $ogStage --import
if ($LASTEXITCODE -ne 0) { throw 'Godot import failed' }
& $ogGodot --headless --path $ogStage --script res://check.gd
if ($LASTEXITCODE -ne 0) { throw 'M3 asset checks failed' }
```

## Handoff

M3-08 should stage `player-contact.glb` at `res://assets/m3/`, map committed contact phases to the clips above, and keep all pairing and ball attachment cosmetic. The next asset iteration should add foot IK or authored transition clips if blend-induced foot slide is visible in the drills, and a three-point DL stance if the founder wants one. The founder's human visual acceptance of timing, foot slide and pad intersections remains outstanding; this document records technical inspection only.
