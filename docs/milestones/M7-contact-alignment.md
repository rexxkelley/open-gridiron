# M7 ball and paired contact alignment

- The held football follows the final animated glove pose. During a catch the hands gather around an estimate from the last free-ball sample, then the ball settles into a tuck. The throwing pose fits to the launch point. The release frame starts from the committed launch position and continues along the snapshot trajectory. The capsule view uses the snapshot ball pose.
- Blocks and rushes fit both hands to the opposite player's chest on a committed engagement. A confirmed wrap or dive fits the tackler's hands to the carrier's waist or lower leg area. The tackle pose can shift the pelvis locally within 14 cm for a wrap and 32 cm for a dive. Two-bone arm solves preserve limb lengths. Misses receive the attempt animation and the pose fitting fades when contact ends.
- The revised dive brings the shoulders and hands inside the original reach at impact. It preserves the one-second duration, the 0.483-second impact marker and the stationary ground root. The existing rig and all other event markers retain their conventions.
- Possession, tackle outcomes, player transforms and flight remain simulation-authoritative.

## Line engagements

The rig and capsule turn and lean toward a committed blocking opponent. The actor with leverage adds more forward lean as the authority drives the pair. On a committed shed, the rusher plays the shed clip and an identifiable beaten blocker stumbles forward. Capsules show the same release with a short body impulse.

The Block Matchup Marker setting controls a single turf ring at the controlled player's opponent and a WINNING, EVEN or LOSING label from the controlled player's perspective. With multiple blockers, the marker follows the first pair in committed order. The cue closes with the engagement. In 11v11 practice a feel configuration can set `ShowBlockMatchupMarker` to `false`.

The line-battle check prints `OPENGRIDIRON_LINE_ENGAGEMENT_OK` when both the imported rig and plain capsule show a change of leverage, a shed and release, and preserve the player root and heading. The line-battle drill uses Tab to switch control to either lineman.

## Measurements

The Godot fixture samples the imported contact clips after the initial crossfade and at the authored impact markers. It compares distances from each palm to its contact target before and after applying the visual fit. Each drill tests a block, wrap and dive at 0 and approximately plus or minus 24 degrees, using the drill's player sizes.

| Local fixture | Authored mean gap | Fitted mean gap |
|---|---:|---:|
| Open-field athletes | 30.9 cm | 3.1 cm |
| Line-battle athletes | 36.8 cm | 4.6 cm |
| Contested-passing athletes | 33.3 cm | 3.4 cm |

The launch pose was within 2.2 cm of the release point in all three drills. The ball was within 5 mm of the scripted catch point. The flight sample matched interpolation from the committed launch position. The rig and capsule continued to produce identical simulation checkpoints in the movement check.

The contact targets describe pads and limbs using joint locations and body dimensions. Extreme angles, long reach tackles and simultaneous collisions can still show gaps or pad overlap. The simulation supplies the last free-ball sample and the resulting possession state for catches. The rendered gather estimates the impact point within that interval.

The same scripted 22-rig play averaged 4.74 ms per frame before this pass and 4.78 ms after in two local OpenGL Compatibility runs per build with VSync off. I inspected close-camera gameplay frames of the held ball, throw, catch, line engagement and tackle.

## Reproduce

Build and import the Godot client, then run the fixtures from the repository root.

```powershell
$ogGodot = 'C:/Program Files/Godot 4/Godot_v4.7.2-stable_mono_win64_console.exe'
dotnet build src/OpenGridiron.Client
& $ogGodot --headless --path src/OpenGridiron.Client --import
& $ogGodot --headless --path src/OpenGridiron.Client -- --contact --contact-check
& $ogGodot --headless --path src/OpenGridiron.Client -- --contact --contact-check --drill line-battle
& $ogGodot --headless --path src/OpenGridiron.Client -- --contact --contact-check --drill contested
& $ogGodot --headless --path src/OpenGridiron.Client -- --passing --passing-check --require-m2-assets
```

Look for `OPENGRIDIRON_BALL_GRIP_OK` and `OPENGRIDIRON_PAIRED_HANDS_OK`. Use the [M3 source and GLB checks](M3-assets.md) to reproduce the dive export and verify all 17 contact clips.
