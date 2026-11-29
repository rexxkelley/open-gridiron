# M7 shared player model

The updated model follows OpenGridiron's stylized realism direction. It is built on the existing PracticeHumanoid rig and used by the locomotion, passing, contact and exhibition clients.

- The helmet has a molded shell with real ventilation openings, a stripe fitted to the shell, a layered ear port, a bent-bar facemask, recessed hardware, and a separate chin cup and straps.
- A continuous head mesh defines the jaw, cheeks, eye sockets and nose. The gloves have individually shaped fingers and wrist tabs. The cleats have shaped uppers, soleplates, studs and inset lacing.
- The fitted jersey uses a reinforced neckline, integrated shoulder and sleeve shapes, cuff bindings, and no baked numerals. Numbers are printed per player at runtime. The padded pants use a single welded mesh with a common crotch seam and blended hip weights.
- An original, generated 128 x 128 tangent-space textile normal tile is embedded in each player GLB. Jersey, pants and textile trim share it with different strengths. The eight material slots retain their stable names for the team tint. There are no external asset references.

The editable Blender sources preserve separate equipment objects and reusable material nodes. The builders triangulate the joined export and store tangents so Godot receives the same normal-map basis. Colliders, rest bone transforms, sockets and gameplay event timing are governed by the existing rig and simulation contracts.

## Human athlete pass (rig contract revision)

- The body is a real human mesh: the CC0 MakeHuman base generated with MPFB 2.0.18 by `content/assets/source/m1/build_human.py`. It is a muscular adult male athlete with a 1.872 m crown, eyes and full hands. The script poses the arms to the existing rest directions, bakes that pose, and maps MakeHuman's `game_engine` weights onto the 19 `PracticeHumanoid` joints. The result is saved as `human.blend`. `build.py` needs only that file, not MPFB.
- **Rig contract change.** Bone names, parents, deform flags and sockets are unchanged. The rest joint positions now come from the human's anatomy (shoulder, elbow, wrist, hip, knee, ankle, spine and neck heights). The old rig's arms and thighs were too short for a 1.91 m athlete. Every M1, M2 and M3 clip is regenerated from the same scripts.
- **Uniform.** The modern fitted look is built as offset shells of the body:
  - a jersey with low-profile shoulder pads, short tight sleeves and trimmed cuffs;
  - pants with a dark belt over the tucked jersey, molded thigh and knee pads and a side stripe;
  - socks, gloved hands, refit cleats and the helmet seated on the human cranium.
- **Adjustable builds.** The GLB carries three morph targets on the shared mesh:
  - `Heavy` (lineman mass, belly, thick limbs and neck);
  - `Lean` (slighter skill player);
  - `Pads` (bulkier shoulder pads).
  The client sets `Heavy` or `Lean` from each player's roster size and applies the player-look settings. **Shoulder Pad Size** and **Body Build Variety** are on the settings screen (`GameplayFeelConfig.PlayerShoulderPads`, `PlayerBuildVariety`). Jersey numerals are printed into the fabric. The jersey shell carries a `Print UV` layer (TEXCOORD_1: rest-pose model X and Z in meters, back panels offset by +10 in U). `StadiumPresentation.PrintJersey` swaps the Jersey surface for a fabric shader that draws each player's block numerals in that space, front and back, in a contrast ink with a team-shade edge. The print skins, folds, shades and follows the build shapes, and it changes with `SetJerseyNumber`. Floating labels remain only for capsules and older assets.
- M3 near-ground wrist targets get a smooth floor clearance (`floor_clear`) for the longer real fingers, and the prone ground pose sits 1.8 cm higher. The facemask and hands stay above the turf.
- The shared mesh is 45,394 triangles. Trim bands (cuffs, sleeve stripe, waistband, knee hems) are cut along their own planes so their edges are clean lines. The collar is an even 2.8 cm band around the neck opening, cut along a smooth constant-distance line (`cut_level` in `build.py`). The earlier plane under the neckline also caught the shoulder tops, which showed as a ragged grey yoke. The weave uses seamless cylindrical charts, and the jersey tucks inside the waistband with clearance. The M1, M2 and M3 Blender checks pass, and the exhibition, contact, passing, play and practice client checks pass.

## Anatomy and motion pass (previous)

- The arms are lofted through anatomical landmarks: a tapered wrist, the forearm belly below the elbow, the elbow, a biceps peak below the sleeve, and the deltoid under the sleeve. The neck is thicker, and the gloves are scaled up 16% about the wrist to athlete hand size.
- Run and Sprint hold the elbow near 90 degrees through the front of the arm pump. The forward drive is shorter than the back drive, so the hand rises to the chest and shoulder instead of the facemask. Every clip keeps its duration, phase and foot contacts.
- The shared mesh is now 39,114 triangles. The M1, M2 and M3 Blender checks pass, and the exhibition, contact, passing, play and practice client checks pass.
- In the client, `StadiumPresentation.PolishPlayer` adds clearcoat helmets, metallic facemasks, fabric sheen and subsurface skin. `StyleJerseyNumber` lights the printed numerals.

## Verified results (previous pass)

- One 40,234-triangle skinned mesh with eight material surfaces, up from 34,226 triangles. Godot measured a rest height of 1.914 m. All 19 bone names, parents, bind matrices and deform flags matched the previous player exactly.
- The three GLBs contain 11 locomotion, eight passing and 17 contact clips. The Blender and Godot checks confirmed their original durations, stationary root, and imported textile maps. The gameplay tests covered foot planting, grip alignment, passing, contact, 11-on-11 practice and exhibition.
- The 22-rig scripted sweep averaged 4.74 ms per frame with the previous model and 5.87 ms with the updated one. This is local whole-frame time from two OpenGL Compatibility runs per version with VSync off.
- The roster uses this shared model with the existing team colors and athlete scale. The original digits and equipment designs are shared across the roster.

## Reproduce

Run from the repository root with Blender 5.3.0.

```powershell
blender -b --factory-startup --python-exit-code 1 --python content/assets/source/m1/build.py
blender -b --factory-startup --python-exit-code 1 --python content/assets/source/m2/build_actions.py
blender -b --factory-startup --python-exit-code 1 --python content/assets/source/m3/build_contact.py
$review = Join-Path ([IO.Path]::GetTempPath()) 'open-gridiron-model-review'
blender -b --factory-startup content/assets/source/m1/player.blend --python-exit-code 1 --python content/assets/source/m1/render_evidence.py -- $review --model-review
```

Use the [M1](M1-character.md), [M2](M2-assets.md), and [M3](M3-assets.md) Blender and Godot asset checks for the clip sets and material import. The source checks also verify welded pants topology, embedded texture data, tangent attributes and a 48,000-triangle ceiling for the shared model.
