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

## Limitations

- After a hard 90° cut at sprint speed, the sim keeps the facing about 80° ahead of the velocity for nearly a second as the athlete slows through 5.3 m/s. That is inside the strafe range, so the athlete shuffles briefly. Closing that gap is a simulation tuning question.
- Walk and Jog have different support patterns, so the blend between 1.5 and 3.4 m/s mixes a double-support walk with a jog flight phase. Foot planting covers the small residual slide.
- The hands have no finger joints. The open glove pose is fixed in the mesh, so only the forearm roll changes how it reads.
- The Brake clip's raised arms come from the existing authored plant.
