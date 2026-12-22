# M7 tackling

Tackles are now one physical interaction from the last stride of the approach to the get-up, instead of a clip followed
by a ragdoll. The simulation still decides everything that counts: attempts, wraps, breaks, downs, spots and fumbles.
This is presentation only and reads committed snapshots and events.

## How a tackle plays

| Stage | What drives it |
|---|---|
| Approach | From about 0.34 s out both men sink their hips; the tackler's hands come up and a runner who can see it covers the ball. |
| Strike | `TackleSelection` picks one of nine techniques. The strike clip is timed so its contact marker lands when the bodies meet, and the tackler lunges at most 0.95 m from his committed spot to get there. |
| Contact | Closing momentum is shared. The struck part of the runner moves first and the joints pass it on. Sound, turf and camera shake start on this frame. |
| Engagement | Both men drive their legs. Each hand reaches a moving point on the runner, holds with some give and slips when overloaded. A committed wrap lasts as long as the simulation holds it. |
| Fall | A finish is chosen from the pair's momentum at that instant. Muscles follow the paired finish clip while they can and let go region by region; the bodies keep the speed they had. |
| Ground | Friction, joint limits and contact settle the pile. Each man gets up from how he really lies: prone, supine, either side, seated or kneeling. |

| Code | Role |
|---|---|
| `TackleSelection.cs` | Deterministic choice of technique, height, shoulder, finish, miss, escape and assist role. A seeded hash of match, tick and players varies repeats. |
| `TackleFollowThrough.cs` | The solver: up to four bodies of 18 landmarks at 240 Hz. |
| `TackleRagdollModifier.cs` | Draws a solved body on the rig inside its joint ranges, and fades it out. |
| `ContactView.Tackles.cs` | Opens, extends and closes the interaction from committed facts. |
| `ContactAnimationPlan.Tackles.cs` | Clip names, contact markers and fallbacks. |
| `TackleTuning.cs` | Every tunable, under `tackling` in a `--feel-config` file. Out-of-range values are refused on load. |

A further defender joins in a part nobody else has: high wrap, low wrap, side drive, rear push, leg collect, strip or
late pile. One man high and one low has its own three-player finish.

The capsule fallback still works. A clip missing from an older asset falls back to `TackleWrap`, `TackleDive`,
`FallForward` or `GetUp`.

## Clips

`content/assets/source/m3/tackles.py` adds the library to `player-contact`; `poses.py` holds the shared pose helpers. The
asset has 128 clips. A base name leads with the right shoulder, or belongs to a tackler on the runner's right, and
`Left` is its mirror. The clips are original key poses. No motion capture or outside material was used.

While authoring, `build_contact.py -- --only ClipA,ClipB --out preview.glb` bakes a few clips, and
`--tackle-lab --clips preview.glb --tackle-capture DIR` renders them as pose strips.

## Tackle lab

`-- --tackle-lab` opens an evaluation scene that feeds scripted facts to the same `ContactView` a game uses. The panel
sets speeds, angle, cut, distance, wrap length, height, mass, strength, balance, technique, contact height, ball arm,
result, up to three more defenders and the seed.

| Key | Action |
|---|---|
| Space, `.` | Pause, step one frame |
| 1, 2, 3 | 100 %, 50 %, 25 % speed |
| R | Replay |
| C, arrows | Next camera (side, front, rear, orbit, broadcast), orbit |

Check boxes draw contact spots, hand targets and grips, planted feet, collision shapes, center of mass and velocity, and
a text readout of phase, clips, blend weights, physical influence, grip state and outcome.

```powershell
$client = 'src/OpenGridiron.Client'
& $godot --path $client -- --tackle-lab --scenario gang-three --overlay all
& $godot --path $client --fixed-fps 60 -- --tackle-lab --tackle-capture out --scenario all --cams side,front,rear
& $godot --path $client --fixed-fps 60 -- --tackle-lab --tackle-capture out --real-plays 14 --seed 1000 --no-images
& $godot --headless --path $client -- --tackle-check
```

`--tackle-check` covers selection, direction, mirroring, assist roles, get-up choice, tuning limits, sound layers, clip
coverage and fallback, the solver's joint axes against the rig, contact timing, grips, ball arm, speed through the
hand-over to the fall, finite and bounded bodies, multi-defender tackles, replays and out-of-reach hands.

## Before and after

![Four tackles before and after, from 17 ms to 1100 ms after the attempt](M7-tackling-before-after.jpg)

## Measurements

Real AI plays measured by the lab from the drawn skeletons. The two samples use different plays: 48 before, 56 after.

| | Before (median / p90) | After (median / p90) |
|---|---:|---:|
| Runner's hips drop after the attempt | 83 / 133 ms | 450 / 633 ms |
| Runner drops before the torsos meet | 16 of 48 | 7 of 56 |
| Nearest hand to the runner, 80–450 ms | 10.1 / 25.6 cm | 5.7 / 19.4 cm |
| Largest one-frame change of a joint's speed | 44 / 72 m/s | 23 / 43 m/s |
| Speed of a foot near the turf | 2.2 / 6.5 m/s | 2.0 / 3.4 m/s |
| Deepest joint under the turf | 0.16 / 0.27 m | 0.05 / 0.22 m |

The after plays that still drop before the torsos meet are mostly tackles at the legs, which this measure does not count
as contact.

Frame time over ten 22-player plays, two alternating runs per version, 1280×720, vsync off, Debug build:

| | Before | After |
|---|---:|---:|
| Mean frame while running | 3.87, 3.26 ms | 3.60, 3.34 ms |
| Mean frame during the tackle | 5.26, 4.62 ms | 5.12, 4.77 ms |
| Tackle presentation, mean per frame | 1.94, 1.78 ms | 1.70, 1.63 ms |
| Managed allocation during the tackle, median | 80 bytes | 80 bytes |

## Known limits

- A smaller tackler who ends up across a bigger runner can hold his legs in the air for about 0.4 s.
- Two men getting up close together can overlap by up to about 0.3 m for a tenth of a second.
- A shin can still dip under the turf for a few frames in the fall or the get-up.
- A foot under a runner who is being held can slide. The feet are planted, but the committed root keeps moving.
- Strength comes from position groups, because the snapshot carries no ratings.
- A strip attempt is only drawn. A fumble still comes from the simulation.
- A bystander close to the pile is not pushed by it.
