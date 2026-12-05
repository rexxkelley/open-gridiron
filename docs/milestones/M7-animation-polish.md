# M7 player animation polish

The pass covers the 11 locomotion clips, eight passing and possession clips, and 17 contact and stance clips on the shared 19-joint PracticeHumanoid rig. The Blender sources and canonical GLBs use the same axes, scale, bone names, sockets, and gameplay phase timings as before.

- **Locomotion** uses 60 Hz gait samples, shorter Run and Sprint strides with matching playback cadence, and smoother transitions between stance and swing. Godot's two-bone leg solve holds an ankle in world space during stance. It eases in and out, limits correction to 15 cm, and releases the feet for authored contact actions.
- **Passing and contact** use time-aware interpolation for wrist, foot and body targets. Constant targets remain constant between keys. The elbow solve carries its bend direction across frames and caps bend-plane rotation near straight or folded arm poses.
- **Line play** crossfades from the initial bull rush into the new BullRushDrive loop. Both sustain clips match their first and last poses.

## Measurements

The Blender audit samples each source clip at 60 Hz. Elbow step is the maximum change in shoulder-to-elbow direction between adjacent samples. Wrist acceleration measures the RMS second difference of wrist position, scaled to metres per second squared.

| Measure | Before | After |
|---|---:|---:|
| Throw peak elbow step | 44.7 degrees | 20.0 degrees |
| High catch peak elbow step | 38.5 degrees | 10.7 degrees |
| Elevated catch peak elbow step | 124.3 degrees | 23.0 degrees |
| Stumble peak elbow step | 46.4 degrees | 37.3 degrees |
| Run wrist acceleration | 103.3 m/s^2 | 60.8 m/s^2 |
| Sprint wrist acceleration | 93.5 m/s^2 | 51.9 m/s^2 |
| Godot run fixture, planted ankle drift | 81 mm | under 1 mm |

The elevated catch retains an abrupt reach and landing. Its wrist acceleration increased from 63.4 to 71.8 m/s^2 alongside the lower elbow step. Stumble also retains an abrupt recovery. These checks cover single-rig motion and a controlled stance segment. Full-speed crossfades can still slide when a correction exceeds the leg's reach. The [ball and paired contact follow-up](M7-contact-alignment.md) documents the close-up checks and pose fitting.

A local 22-rig practice play averaged 4.63 ms per frame before and 4.75 ms after, using two runs per version with VSync off, the OpenGL Compatibility renderer, and the same scripted input. This is whole-frame time on the local machine. I inspected rendered gameplay turn frames and sampled throw, catch, stumble, dive, block, and rush poses.

## Reproduce

Run the Blender audit against each checked-in source. Omit the threshold to measure an earlier revision.

```powershell
$audit = 'content/assets/source/check_motion_quality.py'
blender -b --factory-startup content/assets/source/m1/player.blend --python-exit-code 1 --python $audit -- --max-elbow-step 10
blender -b --factory-startup content/assets/source/m2/player-actions.blend --python-exit-code 1 --python $audit -- --max-elbow-step 24
blender -b --factory-startup content/assets/source/m3/player-contact.blend --python-exit-code 1 --python $audit -- --max-elbow-step 40
```

Use the [M1](M1-character.md), [M2](M2-assets.md), and [M3](M3-assets.md) build and import checks for duration, clip binding, root drift, and loop seams. The built Godot client reports `OPENGRIDIRON_FOOT_PLANT_OK` and `OPENGRIDIRON_CONTINUOUS_LOCOMOTION_OK` when launched with `--headless --path src/OpenGridiron.Client -- --contact --contact-check`.

## 2026-12-01 quality pass

A close-up review of every player action against the exhibition runtime, with the throw and the ball carry as the priorities. All changes are presentation only: the review capture's final snapshot, box score, cues and `sha256` are identical before and after.

### Defects found

Frame references are from the `--animation-review` harness and the GF-01 review capture (seed 42).

| Action | Defect |
|---|---|
| QB drop, set and shuffle | The exhibition never plays `Dropback`; the QB carried the ball one-handed at the hip with the off arm swinging with the gait. |
| Throw windup | The clips went straight-arm overhead mid-windup (a volleyball set) and authored the release 25–30 cm from the simulation's launch point, so the release fit folded the arm and dragged the ball across the facemask. |
| Throw timing | The 0.6 s windup was squeezed into the 0.16–0.48 s preparation window (up to a 3× clamp) and then seeked at release; a one-shot crossfade also shrank with playback speed (0.1 s at 1.8× lasted 0.055 s). |
| Catch | The catch clip started on `CatchCompleted`, seeked to its hands-on-ball marker: hands snapped to the ball and the elevated catch teleported the receiver mid-leap. |
| Ball carry | The palm sat in front of the belly with the ball in an open hand; after carrier moves it rode low in front of the pelvis; `Brake` and the cut clips dropped the carry to the authored tuck; in the wrapped `CarryProtect` crouch the ball sank about 17 cm into the torso. |
| Dive tackle | A dive that landed without a confirmed finish popped from prone to standing. |

### Changes

- **Throws** (`content/assets/source/m2/animation.py`): one overhand builder for touch, bullet and lob: two-hand set, gather onto the back foot, ball cocked behind the ear with the front arm on the target, stride plant, then a high-elbow release on the simulation's origin (0.20 m ahead, 0.16 m right, 82% of height) with the chest tilting away and a follow-through across the body. Release markers move to frames 12, 10 and 14; the rollouts release on the same target. `PassAnimationPlan.Windup` plays the windup at most 1.8× and starts later in the gather when the window is shorter, so the marker lands on the release tick. `ContactRig.PlayOneShot` scales crossfades by playback speed.
- **Pocket hold**: a QB-role owner carries the ball in two hands at the right pec while walking or jogging, easing to and from the tuck over 0.25 s and fading under the windup and the handoff exchange.
- **Carry**: the carry palm goal is chest-relative in front of the right pec with a low, tight elbow pole; the held ball is derived from the forearm (nose under the hand, back tip in the crook of the elbow, set in toward the ribs). It eases in from authored tucks, catches and handoffs. Plants and cuts keep the carry. Wrapped, protecting and stumbling carriers keep the tuck and close the free hand over the nose (`BallGrip.Cover`).
- **Catches**: `ContactView` estimates when a committed pass in flight reaches its target's chest and starts the reach so the clip's marker lands on arrival; the catch event keeps the clip when it agrees. Possession is still decided by the simulation.
- **Dive tackle**: an unfinished dive rises through `GetUp`, and a recoil no longer stands a landed diver up.

### Measurements

| Measure | Before | After |
|---|---:|---:|
| Ball-to-release-origin gap at the release marker, worst of five throws (contact check) | 3.5 cm (M7 football actions) | 0.6 cm |
| Authored release wrist to the runtime release target | 25–30 cm | 0.0 cm |
| Windup marker gap at the release tick, 0.16–0.48 s windows | up to 0.12 s (3× clamp then seek) | 0.000 s |
| Throw peak elbow step (`check_motion_quality.py`, 60 Hz) | 13.4° | 12.2° |
| Wrapped carrier, ball depth inside the rib-height torso section | 0.167 m | 0.008 m |
| Tucked ball spread against the chest across Walk, Jog, Run, Sprint, cuts and Brake | not tracked | 5 mm |

### Reproduce

```powershell
$godot = 'C:/Program Files/Godot 4/Godot_v4.7.2-stable_mono_win64_console.exe'
blender -b --factory-startup --python-exit-code 1 --python content/assets/source/m2/build_actions.py
blender -b --factory-startup --python-exit-code 1 --python content/assets/source/m2/check_m2.py
dotnet build src/OpenGridiron.Client
& $godot --headless --path src/OpenGridiron.Client --import
& $godot --headless --path src/OpenGridiron.Client -- --contact --contact-check   # ANIMATION_BLENDS_OK, BALL_CARRY_OK
& $godot --path src/OpenGridiron.Client --write-movie out/anim.avi --fixed-fps 30 --resolution 1280x720 -- --animation-review
```

The harness prints every beat and ball event with its movie frame. `--review-angle alt` records the second camera and `--beats 12-21` records a slice.

### Limitations

- The simulation's release origin is at chin height, so the ball still leaves from beside the helmet; a higher, more extended release would need a simulation change.
- The carrier never switches arms: the authored carrier moves, stiff-arm and tackle finishes are right-handed, so a left tuck needs mirrored clips first.
- The kick leg (`ExhibitionKickLeg`) drops quickly after the follow-through.
- The longer hand-down stance get-off crossfade is barely visible; the athlete is upright within about 0.1 s.

## In-game pose review

The Godot clip review renders the dressed player at both ends and the quarter points of all 69 imported clips. The scripted action review plays 47 beats with their locomotion and contact layers. Exhibition review group 9 follows the opening kickoff returner from the descending ball through half a second after the whistle using the committed game and production rig.

The kickoff close-ups showed a narrow stance through the running cycle and a full-body jump after fielding. Walk, Jog, Run and Sprint now keep the cleats farther apart. Sprint also brings the trailing heel up less sharply. The planted-knee solve follows the cleat's forward direction as the athlete turns over it. The lateral shuffle takes shorter steps at a matching cadence to avoid the split-legged pose. Idle, braking, cuts, the shuffle and the backpedal use more compact arm poses.

On an upright kick reception, the current gait or standing pose continues through a two-hand gather from the incoming ball. Low pickups still use the authored scoop. Throws, contact, the football's flight and the ruling keep their existing event timing.

The 60 Hz carrier cut fixture measured 19 mm of maximum contact skid across its six windows, down from 55 mm on the same build of Godot against the main-branch assets. The opening exhibition kickoff fields at tick 237 and ends at tick 372 in both captures. Group 7 now recognizes when a quarterback's legs are jogging while his hands are still presenting the exchange. Its carry alignment assertion applies once the exchange pose has cleared.

```powershell
& $godot --fixed-fps 60 --resolution 960x600 --path src/OpenGridiron.Client -- --review-final-capture "$PWD/TestResults/kickoff-pose" --group 9 front
& $godot --fixed-fps 60 --resolution 960x600 --path src/OpenGridiron.Client -- --review-final-capture "$PWD/TestResults/kickoff-side" --group 9
& $godot --resolution 800x500 --path src/OpenGridiron.Client -- --animation-review --clip-stills "$PWD/TestResults/clip-poses"
& $godot --resolution 800x500 --path src/OpenGridiron.Client -- --animation-review --review-angle alt --clip-stills "$PWD/TestResults/clip-poses-side"
```

## 2026-12-05 limb anatomy pass

Elbows and knees are hinges. The scored touchdown celebration folded both forearms backward over the elbow. A sweep of every clip and every runtime two-bone solve found the same class of defect elsewhere. All changes are presentation only.

### Defects found

| Where | Defect |
|---|---|
| Uncorrected M2 and M3 clips (stances, blocks, catches, celebrations, wraps) | The upper arm and forearm (thigh and shin) each turned by their own shortest arc. The mesh's elbow crease could end up facing away from the bend. `CelebrateScore` and `CelebrateTeam` folded both elbows backward. `Carry`, `CatchRun`, `CatchElevated`, `BlockShed`, `BrokenTackle` and `Stumble` folded one. `WrapDrivenDown` folded both knees backward. |
| Prone and diving clips (`FallForward`, `Grounded`, `GetUp`, `TackleDive`, `CarrierDive`) | Knee poles pointed the knees up off the turf. The thighs turned about 180 degrees at the hip, and the feet turned back against the shins. |
| Throws, carrier moves and tackle variations | Palm targets rolled the forearm up to 179 degrees against the elbow. That collapsed the elbow skin. |
| Celebrations | The hand keys passed within 2 cm of the shoulder, so the elbow jumped about 40 cm in one frame. Peak elbow steps were 51 and 94 degrees per 60 Hz sample, past the documented 40-degree limit. |
| `TwoBonePose` (hand fits, the carry tuck, planted knees, kick legs) | Shortest-arc turns twisted the joint whenever a pole moved the bend plane. An inward elbow pole bent the arm 75 degrees backward. |
| `CelebrateTurnover`, built at load | The clip was solved while the rig was outside the scene tree. The skeleton returned rest-pose global transforms, so the raised arm was solved from a rest arm. Its nine sparse keys also interpolated each bone separately through a large swing. Its "knees forward" bias actually swung the thighs back. Once solved correctly, that would have turned the hips 180 degrees. |

### Changes

- **Hinge-consistent limbs** (`content/assets/source/action_limbs.py`, M2 and M3 `animation.py`). Every arm and leg solve turns both bones so the rest hinge lands on the solved bend plane. Elbow and knee directions are measured as a roll from a zero-roll swing out of the scapular plane or the rest leg. They stay within 115 degrees at the shoulder and 45 at the hip. The roll eases across frames without passing through the back of the joint's range. A heuristic elbow pole fades to zero roll where it lines up with the arm. Forearm twist stays within 85 degrees of the hinge.
- **Turf clearance.** A knee that would sink below 7.5 cm rolls aside within the hip range. It starts rolling 12 cm above that height, so the eased roll arrives before the hard limit takes over.
- **Re-authored keys.** Prone and diving knees point at the turf, and the ground pose extends its legs. The rear knee in `WrapDriveFinish` turns in before the drop, using a new per-leg `knee_pole` pair. `CelebrateTeam` gathers its fists in front of the belly and pumps to the ribs. `CelebrateScore` loads back, swings forward low and leaps into a V.
- **Runtime solve** (`TwoBonePose.cs`). The solve aligns both bones to the upper bone's rest hinge and keeps the animated forearm twist. It sets child rotations from the parent rotation it just computed, not a re-read global pose.
- **Turnover celebration** (`ContactActor.cs`). The rig joins the tree before its borrowed clips attach. The clip is baked at 30 Hz with outward, downward and backward elbow poles and forward knee poles in place of the old limb biases. Each solve starts from the current bone poses, not the rest transforms.
- **Godot check** (`LimbAnatomyChecks.cs`, `--limb-check`, also in the after-play suite). It samples every clip on the production rig and applies the Blender audit's hinge angle, hinge-plane and roll limits. It then drives the solve with poles along all six axes and a twisted throwing forearm. It fails against the previous solver (an elbow bent 75 degrees backward) and on backward-pointing turnover knees (161 degrees of roll).

### Measurements

| Measure | Before | After |
|---|---:|---:|
| M2 clips over the limb limits (`check_limb_anatomy.py`) | 9 of 12 | 0 |
| M3 clips over the limb limits | 24 of 46 | 0 |
| Worst elbow hinge angle, M2 and M3 (negative bends backward) | -180.0 degrees | +11.5 degrees |
| Worst knee hinge angle, M3 | -179.4 degrees | +15.8 degrees |
| Worst forearm twist against the elbow | 178.9 degrees | 85.0 degrees |
| Worst hip roll from zero | 179.9 degrees | 45.0 degrees |
| `CelebrateScore` / `CelebrateTeam` peak elbow step (`check_motion_quality.py`) | 50.7 / 93.9 degrees | 21.7 / 23.8 degrees |
| Largest single-frame M3 joint turn | 179.3 degrees (`CelebrateTeam`) | 34.7 degrees |
| Godot rig, 69 clips at 30 Hz: worst elbow / knee hinge angle | not checked | +6.8 / +14.0 degrees |
| Godot rig, 69 clips at 30 Hz: worst elbow / knee roll from zero | not checked | 115.0 / 45.0 degrees |
| `TwoBonePose.Solve` with a pole, including the skeleton pose refresh (mean of three runs, macOS arm64) | 2.26 us | 2.86 us |

The solve adds about 0.6 us. Each player runs at most four pole-driven solves a frame (both hands and both planted feet), so 22 players add at most about 0.05 ms a frame. M3 turf clearance is unchanged, and the lowest vertex in every swept clip stays at or above the turf. M1 locomotion has no backward bends and is unchanged. Its forward-kinematic arms leave the measured hinge plane by up to 45 degrees, and its shortest-arc knees by up to 24 degrees. Both read correctly on screen, and the audit allows them.

### Reproduce

```powershell
$limbs = 'content/assets/source/check_limb_anatomy.py'
blender -b --factory-startup --python-exit-code 1 --python content/assets/source/m2/build_actions.py
blender -b --factory-startup --python-exit-code 1 --python content/assets/source/m3/build_contact.py
blender -b --factory-startup --python-exit-code 1 --python content/assets/source/m2/check_m2.py
blender -b --factory-startup --python-exit-code 1 --python content/assets/source/m3/check_m3.py
blender -b --factory-startup content/assets/source/m1/player.blend --python-exit-code 1 --python $limbs -- --enforce
blender -b --factory-startup content/assets/source/m2/player-actions.blend --python-exit-code 1 --python $limbs -- --enforce
blender -b --factory-startup content/assets/source/m3/player-contact.blend --python-exit-code 1 --python $limbs -- --enforce
& $godot --headless --path src/OpenGridiron.Client --import
& $godot --headless --path src/OpenGridiron.Client -- --limb-check   # OPENGRIDIRON_LIMB_ANATOMY_OK
```

Omit `--enforce` to measure an earlier revision, and pass `--clip <name>` to audit one action. The motion audit commands under [Reproduce](#reproduce) still pass at their documented thresholds.

### Limitations

- The zero-roll reference is a swing from the scapular plane or the rest leg. It is not a full shoulder or hip joint model. The 115-degree and 45-degree roll limits guard against broken poses; they do not tune style.
- The hips in `WrapDriveFinish` stay low against the carrier, so the rear knee reaches the turf turned 45 degrees inward. A square kneel needs higher hips and a new paired-contact alignment.
- The M1 locomotion clips keep their hand-tuned forward-kinematic arms and shortest-arc legs.
- The ragdoll in `TackleRagdollModifier` keeps its own joint limits. Officials' signal arms are straight, so they have no bend to invert.
- `--contact-check` stops at its foot-plant assertion. A planted cleat travels 5.23 cm against a 5.08 cm limit, half the uncorrected 10.16 cm. The committed solver and assets measure the same, so this predates the pass; with that one limit relaxed, the rest of the contact suite passes.
