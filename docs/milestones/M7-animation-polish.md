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
