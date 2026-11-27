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
