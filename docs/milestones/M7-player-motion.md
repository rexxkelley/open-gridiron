# M7 player motion

Line play, catching, running and ball-carrier moves are drawn from what each man is really doing: his speed, his turn,
where the ball will meet him, who is on him and what the simulation says happened. The [tackling pass](M7-tackling.md)
is unchanged and takes over from any of them at contact.

The pass added 116 motions, listed one by one with triggers and use counts in the
[animation inventory](M7-animation-inventory.md).

## How a frame is built

The simulation commits a tick. `ContactView` picks clips from it, then these skeleton modifiers run in order on each rig.

| Modifier | What it does |
|---|---|
| `GaitBlendModifier` | Blends walk, jog, run and sprint by real speed, with the feet in phase. |
| `ActionLayerModifier` | Plays a second clip over the running legs, on the parts of the body that clip needs. |
| `StrideModifier` | Leans the body into acceleration and turns, sets stride length and carriage by position. |
| `BodyPolishModifier` | Head and shoulder tracking. |
| `FootPlantModifier` | Holds a planted foot still on the turf, and steps when it is left too far behind. |
| `FootworkModifier` | Steps for men who are not running: pass sets, engaged linemen, breakdowns. |
| `PlayerHands` | Steers hands to the ball, to a blocker's or rusher's pads, or to a stiff-arm target. |
| `TackleRagdollModifier` | A solved fall, when there is one. |

None of it is read by the simulation.

## Line play

`ContactView.Line.cs` keeps one fight per pair for as long as the two men are actually together, because a committed
block often lasts a few ticks and starts again half a second later.

- **First steps** follow the assignment: fire out, reach, down, pull, kick slide or quick set.
- **Posture** follows leverage and technique. A pass blocker who is bull rushed anchors; one who is losing ground is
  walked back. Two blockers on one man use the double-team postures with separate hand targets.
- **Hands** trade punches, swipes, chops and replacements every 0.3 to 1 s, on a seeded roll per pair.
- **Sheds** use the technique that won the block. A different technique just before it makes the move a counter.
- **Pancakes** are decided by the simulation. The fall is the articulated body the tackles use, not an authored pair.

## Catching

`ContactView.Catch.cs` predicts where and when the ball gets to each man who may play it. His eyes go first, and his
hands start for it about 0.2 s before it arrives.
`CatchSelection` picks the clip from the ball's height, side and direction in his own frame, his speed, the sideline and
the nearest opponent. The ball is eased from its true path into his hands. A hit during the catch interrupts it.

Both men in a contested catch are timed to the ball separately. There are no authored two-man catch clips.

## Running

`ContactView.Movement.cs` reads committed acceleration and turn. A cut starts as a plant past 24°, becomes a sharp cut
past 55° and a return cut past 100°, growing while the man keeps turning. Smaller bends are lean and foot placement
only. Coverage defenders backpedal, open their hips and run.

## Ball-carrier moves

`CarrierMoveSelection` picks the variant from speed, time to the defender, his bearing and stance, relative strength,
balance, which arm has the ball, the goal line and the sideline. The simulation decides whether the move works. A move
that is interrupted goes on from the pose it had reached.

| Move | Keyboard | Controller |
|---|---|---|
| Hurdle (new, needs 4 m/s) | H | A |

The other controls are unchanged; see the [client README](../../src/OpenGridiron.Client/README.md).

## Simulation changes

`PlayOptions.SkilledMovement` is new and off by default. Exhibition and practice turn it on. With it:

- coverage defenders backpedal before they turn and run;
- computer ball carriers use their moves (`CarrierMovePolicy`), without drawing from the play's random stream;
- a carrier may hurdle, and one move may follow another that did not fail;
- a won stiff arm or truck shoves the tackler, and a hard enough truck puts him down.

Two additions apply to every full-field play, whatever the option says:

- a block can put a defender on the ground (`ContactStatus.Floored`), about once in 25 plays;
- the target of a pass gets one lay-out attempt at a ball just past his running reach (`LayoutCatch`).

`EngagementSnapshot.Rush` and `RushSide` publish the rusher's technique for drawing. They are not serialized or hashed.

## Clips

`line.py`, `receiving.py`, `movement.py` and `moves.py` in `content/assets/source/m3/` add the library to
`player-contact`, which now has 330 clips. They are original key poses. No motion capture or outside material was used.

```powershell
blender -b --factory-startup --python-exit-code 1 --python content/assets/source/m3/build_contact.py
blender -b --factory-startup --python-exit-code 1 --python content/assets/source/m3/check_m3.py
```

`check_m3.py` also checks that a planted boot stays put at the clip's ground speed, that spins turn exactly once, and
that dives and hurdles stay above the turf.

## Looking at it

The [tackle lab](M7-tackling.md#tackle-lab) also plays whole 11-on-11 plays:

```powershell
$client = 'src/OpenGridiron.Client'
# Pictures around an event: Snap, ContactEngaged, BlockShed, CatchCompleted, Cut80, HipTurn, Move:Truck, Move:Juke:Failed ...
& $godot --path $client --fixed-fps 60 -- --tackle-lab --motion-capture out --event CatchCompleted --count 5 --seed 500 --cams orbit,broadcast
# The first real use of a clip
& $godot --path $client --fixed-fps 60 -- --tackle-lab --motion-capture out --clip CatchOverShoulder,RushSwim --count 60
# Press moves for the runner once a man is 0.15 to 0.4 s away
& $godot --path $client --fixed-fps 60 -- --tackle-lab --motion-capture out --press Juke:1,Spin:-1 --within 0.15~0.4 --count 60
# Count every clip the game starts, and time 22 players
& $godot --headless --path $client -- --tackle-lab --motion-capture out --coverage --count 50
& $godot --headless --path $client --fixed-fps 60 --disable-vsync -- --tackle-lab --motion-perf
```

`--tackle-check` now also covers catch choice and mirroring, cuts and stops to both sides, and six real plays that must
reach every family, keep every body finite, have hands on the ball at the catch and start the same clips twice.

## Before and after

![Run block, route break, defender turning, catch and pass breakup, before and after](M7-player-motion-before-after.jpg)

## Measurements

The same 30 plays drawn by `main` and by this version, median / p90 unless marked:

| | Before | After |
|---|---:|---:|
| Planted foot sliding, running | 0.19 / 2.23 m/s | 0.04 / 1.80 m/s |
| Planted foot sliding, engaged | 0.70 / 2.23 m/s | 0 / 0.05 m/s |
| Engaged hand to the other man | 0 / 17.9 cm | 0 / 0 cm |
| Engaged torsos overlapping | 20.3 / 31.2 cm | 0 / 19.4 cm |
| Ball jump at the catch, p50 / p98 | 4.1 / 70.1 cm | 1.8 / 42.2 cm |
| One-frame change of a joint's speed, p50 / p99 | 1.10 / 21.6 m/s | 2.47 / 15.7 m/s |

The median joint change went up because there is more movement; the large jumps went down.

Time to present 22 players over 2,005 identical frames, three alternating runs, headless Debug build:

| ms, p50 / p95 / p99 | Before | After |
|---|---:|---:|
| Commit and present a tick | 0.24 / 0.33 / 1.18 | 0.32 / 0.87 / 1.34 |
| Whole frame | 1.35 / 1.78 / 2.92 | 2.30 / 3.02 / 3.66 |
| Slowest frame | 6 to 8 | 8 to 10 |
| Managed allocation per frame | 239 bytes | 317 bytes |

No garbage collection ran in either. Drawing is not included. `--motion-perf` fails above 8.3 ms at p95.

## Done in part

| Asked for | What there is |
|---|---|
| Paired pancake and collapse clips | The simulation puts a defender down and the solver draws the fall. A blocker is never put on the ground, so there is no mutual collapse or bull rush that ends with him on his back. |
| Paired contested-catch clips | Each man is timed to the ball on his own. |
| Computer hurdles | It hurdles men on the ground, and only rarely one who is stumbling. |
| Computer dives | At the goal line only. It does not dive for a first down. |
| Fatigue | It limits speed and moves in the simulation. It does not change how a man looks. |
| Adjustable ball flight in the lab | Only by choosing a play and seed. |

Not done: carrier moves on live kick returns, which run in a separate simulation, and separate levels of detail for far
players, which the measured cost did not call for.

## Known limits

- Computer carriers make about one move every nine plays.
- A failed move is usually covered by the tackle within a few ticks, so its own clip is rarely seen for long.
- Engaged men can still overlap by up to about 0.2 m.
- A free runner's foot can still slide in the hardest turns.
- `HurdleDivingDefender` can pass through a tackler who is hurdled from chest to chest.
- `BlockGlance` and `CatchDiveSide` have only been looked at on the left side.
