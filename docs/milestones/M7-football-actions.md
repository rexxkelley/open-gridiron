# M7 football actions

This presentation follow-up builds on the committed carrier moves from #30, the pass profiles from #26, and the contact events from #36. The M2 and M3 sources use the shared 19-joint PracticeHumanoid rig. The Godot client selects clips from committed snapshots and events. The authoritative player transform, ball release and flight, tackle outcome and spot continue to come from the simulation.

## Clip timing

| Clip | Duration | Key pose and use |
|---|---:|---|
| `CarrierJukeLeft`, `CarrierJukeRight` | 0.40 s | Outside foot plants at 0.133 s, hips and shoulders cut at 0.233 s. Uses the committed side of travel. |
| `CarrierSpinLeft`, `CarrierSpinRight` | 0.50 s | Tuck and pivot at 0.10 s, back faces forward at 0.25 s, then stride out. Uses the committed side and keeps the ball on the right. |
| `CarrierStiffArm` | 0.60 s | Left arm extends at 0.183 s while the right arm secures the ball. |
| `CarrierTruck` | 0.45 s | Drops the pads at 0.133 s and drives through at 0.233 s. |
| `CarrierDive` | 0.567 s | One-arm reach at 0.267 s and prone landing at 0.35 s. Finishes into `Grounded` on a give-up. |
| `CarrierSlide`, `CarrierSlideDown` | 0.50 s, 1.00 s loop | Feet-first drop with a heel plant at 0.267 s. The loop holds the settled pose after the spot commits. |
| `ThrowBullet` | 0.80 s | Compact, shorter gather and stride, lower cocked ball, release at 0.30 s. |
| `Throw` | 1.00 s | Touch delivery: two-hand set, gather, ball cocked behind the ear, stride plant, release at 0.367 s, follow-through across the body. |
| `ThrowLob` | 1.10 s | Taller gather leaning back with the eyes up, release at 0.433 s, lofting extension before the arm comes down. |
| `ThrowRunLeft`, `ThrowRunRight` | 0.70 s | Right-handed releases at 0.333 s from distinct left and right stride plants. |
| `TackleDrive` | 0.80 s | Lower shoulder and rear-leg drive for a frontal attempt with committed closing speed of at least 4 m/s. Uses the wrap's 0.25 s impact marker and existing contact fitting. |
| `TackleMiss` | 0.567 s | Reaches at 0.167 s and takes a recovery step at 0.417 s after a committed miss. |

Both passing views align the authored release marker to the authoritative pass timeline. Starting at 2.5 m/s of committed planar speed, the client selects the moving delivery by travel relative to the target or, if there is no target, relative to the passer's heading. A straight retreat keeps its pass-profile clip. The selected windup continues through release. A confirmed takedown still takes priority over a carrier move and uses the existing physics follow-through.

The frame review revised upper arm and forearm rotation around their bend plane, gave the hands palm directions for reach and bracing, and kept the ball-side wrist in front of the chest during the juke, spin, stiff-arm and truck. The spin pivots around the ball of the inside cleat. On the slide, heel contact leads with 16 to 20 degrees of toe lift near the settle. The prone dive, fall and get-up share a landing pose with the hands ahead of the shoulders. The fallback capsule keeps using the ball snapshot.

## Verification

- The Blender and standalone Godot probes cover 12 passing clips and 31 contact clips. The source probes check forearm extension, lead-cleat contact, spin pivot drift and reach beyond the helmet. Both dives, the active slide, the forward fall and the get-up stay at or above the turf within numerical tolerance throughout the reference-build mesh sweep.
- The Godot contact fixture aligns the ball to the committed release origin across five deliveries. The largest sampled gap was 3.5 cm across the tested athlete sizes. The fixture checks that the palm stays ahead of the shoulder and that the ball follows the forearm during a spin. The M1 pacing fixture compares simulation checkpoints with the rig and capsule.
- The frame strips show the front three-quarter and right side views at sampled frames and gameplay markers. Live controller feel and render frame time are pending review.

## Reproduce

Run from the repository root with Blender 5.3.0 and Godot 4.7.2 .NET. The builders regenerate the editable sources and their canonical GLBs.

```powershell
blender -b --factory-startup --python-exit-code 1 --python content/assets/source/m2/build_actions.py
blender -b --factory-startup --python-exit-code 1 --python content/assets/source/m3/build_contact.py
blender -b --factory-startup --python-exit-code 1 --python content/assets/source/m2/check_m2.py
blender -b --factory-startup --python-exit-code 1 --python content/assets/source/m3/check_m3.py
$review = Join-Path $env:TEMP 'opengridiron-football-frames'
blender -b --factory-startup --python-exit-code 1 --python content/assets/source/review_football_actions.py -- $review

$godot = 'C:/Program Files/Godot 4/Godot_v4.7.2-stable_mono_win64_console.exe'
dotnet build src/OpenGridiron.Client
& $godot --headless --path src/OpenGridiron.Client --import
& $godot --headless --path src/OpenGridiron.Client -- --contact --contact-check
& $godot --headless --path src/OpenGridiron.Client -- --passing --passing-check --require-m2-assets
```

The contact check exercises both sides of the juke and spin, the power moves, the two give-up transitions, and the wrap and miss variations. It samples all five throws at their release markers and checks the transition to the authoritative ball trajectory.
