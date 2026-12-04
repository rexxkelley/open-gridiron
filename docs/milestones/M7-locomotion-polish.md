# M7 locomotion polish

This pass reworks walking, running and direction changes on the shared 19-joint PracticeHumanoid rig. It keeps the rig, axes, bone names, sockets, clip names, the left-foot-first phase convention and the in-place root. Strafe, Backpedal, Idle, Brake and the Cut clips keep their authored motion.

## Authored gaits

`content/assets/source/m1/locomotion.py` now builds Walk, Jog, Run and Sprint from one gait model with per-gait parameters taken from human gait measurements and scaled to the athlete rig (the `FORWARD` table):

- Walking vaults over the stance leg, so the pelvis peaks at mid-stance. Running compresses into stance, so the pelvis bottoms out at mid-stance and rises through flight. The old cycles had the running bounce inverted.
- The hips sit higher and the stance knee is straighter, so the gaits no longer read as a crouch. The foot lands just ahead of the hip, with most of the contact behind it.
- Contact changes with speed: a heel strike for Walk, midfoot for Jog and Run, and the ball of the foot for Sprint. Planted cleats roll over their heel and toe studs, so the contact point stays fixed on the ground through strike and push-off.
- The swing foot follows a C1 spline through toe-off, heel recovery under the hips, knee drive and a short reach before touchdown. Its end velocities match the planted foot.
- The pelvis tips forward with the trunk and counter-rotates against the chest. It also drops on the swing side. The arm swing is measured from the chest: a short forward drive and a longer back drive, with the elbow closed in front and opening behind. The forearm crosses toward the sternum and rolls so the palm faces the body.
- The cycles are slightly shorter: Walk 0.933 s, Jog 0.733 s, Run 0.700 s and Sprint 0.633 s. Walk is authored at 1.5 m/s.

## Runtime

- `GaitBlendModifier` runs first in each rig's modifier stack. Every forward loop starts with the left foot at touchdown, so it samples all four at the AnimationPlayer's normalized phase. It then blends them by ground speed. Cadence is interpolated between the authored gaits, and the weights mix the authored strides to the length that covers the ground speed at that cadence. Before this pass, at 2.5 m/s the walk played at about 1.6 strides/s and then dropped into a 0.9 strides/s jog. Cadence now rises smoothly, and stride length and cadence both change with speed.
- Through a turn the sim swings the facing ahead of the velocity. The modifier turns the hips and legs toward the actual travel by up to 69°. The chest keeps up to 26° of counter-twist, so the shoulders stay close to the facing. Planted cleats therefore move along the travel instead of skating sideways. `FootPlantModifier` uses the blended stance fraction.
- Gait selection no longer drops a turning runner into a side shuffle. While the facing is still swinging, or closing on the travel, the strafe threshold rises, and the turn is remembered for 0.35 s so a weave stays a run. Above about 5.6 m/s a strafe is never chosen, because the sim caps a facing-held shuffle near 63% of top speed. A steady crab with a held facing still selects the strafe.
- A running reversal plants into the authored Brake clip. The clip is stretched over the sim's stopping time and held until the athlete drives off the way it faces. The trigger is the facing spinning away from a straight braking travel. Slowing through a cut or out of a sprint does not trigger it.
- The head leads into turns and toward the travel when no look target is set.

All of this is presentation only. The modifiers write skeleton poses. They never write the actor root or simulation state.

## Measurements

Blender measurements sample the source actions at 60 Hz. Contact slip is the speed error of the lowest cleat stud during stance against the in-place ground speed, and p90 is the 90th percentile. Wrist acceleration comes from `check_motion_quality.py`.

| Measure | Before | After |
|---|---:|---:|
| Mean hip height, Walk / Jog / Run / Sprint (standing 1.021 m) | 0.949 / 0.917 / 0.889 / 0.873 m | 0.987 / 0.952 / 0.946 / 0.943 m |
| Contact slip p90, Walk / Jog / Run | 0.39 / 0.75 / 1.48 m/s | 0.01 / 0.03 / 0.05 m/s |
| Contact slip median, Sprint | 0.47 m/s | 0.02 m/s |
| Wrist RMS acceleration, Walk / Jog / Run / Sprint | 19.8 / 46.3 / 32.2 / 42.1 m/s² | 8.5 / 23.7 / 23.8 / 35.4 m/s² |
| Peak elbow step, Sprint | 9.5° | 7.5° |
| Strafe or backpedal switches in the locomotion review script | 9 | 1 |
| Largest cadence step per 0.05 m/s, 1–9 m/s | about 0.6 strides/s at 2.5 m/s | 0.038 strides/s |
| Planted cleat direction error, 5 m/s travel 31° off the facing | 0.55 rad | 0.001 rad |

The sprint p90 slip (1.28 m/s) comes from the single toe-off sample among nine stance samples. The blend costs about 6 µs per rig per frame in a Debug build of the headless contact check. That is roughly 0.13 ms for 22 rigs. Whole-frame timing in a rendered exhibition was not measured.

## Review and reproduce

`--locomotion-review` drives a wide receiver through the authoritative practice locomotion with a fixed stick script: stand, walk, jog, run, sprint, a 90° cut, a weave, a plant-and-reverse, a stop and a walking turn. It presents the athlete with the exhibition `ContactActor` and a close chase camera, prints each gait change and quits at the end. Record it with Godot's movie maker:

```powershell
$ogGodot = 'C:/Program Files/Godot 4/Godot_v4.7.2-stable_mono_win64_console.exe'
dotnet build src/OpenGridiron.Client
& $ogGodot --path src/OpenGridiron.Client --write-movie locomotion.avi --fixed-fps 60 --resolution 1280x720 -- --locomotion-review
& $ogGodot --headless --path src/OpenGridiron.Client -- --contact --contact-check
```

The contact check prints `OPENGRIDIRON_GAIT_BLEND_OK`. It covers continuous cadence, a weave without shuffles, cleats sliding along the travel and a reversal that plants and drives off. Rebuild and check the source with the [M1 commands](M1-character.md#reproduce) and the [motion audit](M7-animation-polish.md#reproduce) (`--max-elbow-step 10` passes).

## Ball-carrier cuts and the carried ball

Three presentation faults made a carrier skate through direction changes:

- Any hard plant (yaw above 4 rad/s while the facing pulled away from the travel) started the in-place `Brake` clip, which fades out the stepping gait and switches off foot planting, so both feet slid with the root. Its hand-back waited for a re-acceleration above 0.5 m/s², so a carrier who left a cut at a steady speed glided in the finished plant pose. The plant now starts only for a reversal whose remaining stopping distance fits under the set feet (0.45 m). It hands back to the gait as soon as it is set and the athlete stops shedding speed. A 90° cut keeps stepping through the phase-locked gait.
- The cosmetic body lean rotated the whole model about its ground origin. That pushed the front foot 6–8 cm through the turf, so it landed about a tenth of a stride before the plant window and skated into it. The gait now keeps the legs upright and gives the lean to the torso above the waist.
- `FootPlantModifier` pinned only the ankle, only inside the authored stance window, and released its lock in turns and across gait changes. It now pins whichever stud (heel or toe) is on the turf from touchdown until the sole lifts 4 cm, re-anchors where the cleat is drawn so nothing pops, gives way only past a 0.25 m reach, and eases its correction out instead of dropping it. Brake and the standing Idle hold whichever sole is down, so a plant that settles into a stand does not slide its feet back under the hips.

Live kick returns drew the committed ball at the authority's carry point: the returner's root at 0.95 m, inside the hips and poking out behind him. The special-teams view now draws a carried ball through the same skeletal grip as a scrimmage carrier, the high-and-tight forearm tuck.

`--locomotion-review --carry-check` runs a carrier script (sprint, a 90° cut each way, a 135° cut-back, a weave, a 180° reversal and a start from a standstill) with the ball in his hands. It advances the animation and the skeleton modifiers on its own fixed 60 Hz clock, one step per rendered frame, so its result does not depend on headless frame timing or `--fixed-fps`. After every final skeleton pose it measures the ball against the carrying forearm and the torso, and the lowest heel or toe of each foot. Add `--capture <dir>` in windowed mode for frames through every cut and a contact sheet. `--review-final-capture <dir> --group 7` frames live kick returns and scrimmage carries from an AI-vs-AI game from the carrying side and checks that the running carry keeps the ball in front of the chest.

| Measure (fixed 60 Hz check clock) | Before | After |
|---|---:|---:|
| Worst planted-stud skid in one contact: 90° cut / ease-off cut / 135° cut / weave | 2.06 / 1.22 / 0.58 / 3.43 m | 0.003 / 0.004 / 0.072 / 0.006 m |
| Planted-stud speed p90 over the same cuts | 4.7–9.7 m/s | 0.00–0.02 m/s |
| Longest running gap between alternate-foot touchdowns | 0.65 s | 0.43 s |
| Kick-return ball ahead of the carrier root / height share | 0.00 m / 0.51 | 0.13–0.23 m / 0.56–0.61 |

Entering `Brake`, the foot plant allows up to 0.45 m of correction while the hips turn away from the old travel. It retains that correction until the foot lifts. The left cleat has to leave the ground before Brake can step it forward. On a straight start from `Idle`, the walk cycle enters at mid-stance and advances in proportion to ground speed. Turns at low speed can still step around.

The check gates the reversal and start alongside the other cuts at 0.10 m of skid per contact and 0.5 m/s p90 planted speed. The start also gates peak slip at 0.30 m/s while accelerating below 1 m/s. It gates alternate-foot touchdowns at 0.5 s while running, the ball at 0.10 m from the forearm and 0.20 m from the palm, and the ball centre at least 2 cm in front of the chest plane. It gives the same result headless and under `--fixed-fps` 30, 60 and 120.

```powershell
& $ogGodot --headless --path src/OpenGridiron.Client -- --locomotion-review --carry-check
& $ogGodot --resolution 1280x720 --path src/OpenGridiron.Client -- --locomotion-review --carry-check --capture TestResults/carry-review/cuts
& $ogGodot --fixed-fps 60 --resolution 1280x720 --path src/OpenGridiron.Client -- --review-final-capture TestResults/carry-review/game --group 7
```

## Limitations

- After a hard 90° cut at sprint speed, the sim keeps the facing about 80° ahead of the velocity for nearly a second as the athlete slows through 5.3 m/s. That is inside the strafe range, so the athlete shuffles briefly. Closing that gap is a simulation tuning question.
- Walk and Jog have different support patterns, so the blend between 1.5 and 3.4 m/s mixes a double-support walk with a jog flight phase. Foot planting covers the small residual slide.
- The hands have no finger joints. The open glove pose is fixed in the mesh, so only the forearm roll changes how it reads.
- The Brake clip's raised arms come from the existing authored plant.
