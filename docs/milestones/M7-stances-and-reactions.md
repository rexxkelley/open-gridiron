# M7 position stances, special teams and score reactions

This presentation pass adds the animations that were missing between snaps. Before it, every lined-up skill player and defender used the quarterback's shotgun `PreSnap` clip. Kick units stood idle until the kick, and nobody reacted to a score. The pass adds 15 clips to the M3 contact library, which now holds 46. The client chooses them from committed state only: role labels, alignment, the live kick clock and the play ruling. No clip changes a player transform, the ball or an outcome.

## Clips

All clips are in place at 60 FPS on the shared 19-joint rig. They are authored in [m3/animation.py](../../content/assets/source/m3/animation.py) with the same leg and arm solves as the rest of the library. Stance loops are sampled from a breath wave (two per loop) and a slower weight shift (one per loop). Their seams are exact and the cleats never slide. The client turns the head toward the ball on top, as before.

| Clip | Duration | Loop | Markers (frame) | Pose and use |
|---|---:|:---:|---|---|
| `WRStance` | 2.0 s | Yes | Set 1 | Two-point release stance: inside foot up, weight over the front cleat, back heel up, sprinter arms. Receivers. |
| `RBStance` | 2.4 s | Yes | Set 1 | Square two-point base, hips loaded, hands resting just above the knees. Backs and returners. |
| `TEStance` | 2.0 s | Yes | Set 1 | Three-point: right hand on the turf, flat back, left forearm on the thigh. Tight ends and fullbacks. |
| `LBStance` | 1.8 s | Yes | Set 1 | Wide, square, heels light, hands loaded at the numbers. Linebackers. |
| `DBStance` | 1.6 s | Yes | Set 1 | Narrow stagger, deep knee bend, chest over the toes, hands loose. Cornerbacks. |
| `SafetyStance` | 3.0 s | Yes | Set 1 | Taller read stance with a slow sweep of the eyes across the backfield. Safeties. |
| `KickerReady` | 2.5 s | Yes | Set 1 | Tall and loose at the mark, plant foot forward, eyes on the spot. |
| `PunterReady` | 2.0 s | Yes | Set 1 | Square to the snapper with both hands out as a target. |
| `HolderKneel` | 2.0 s | Yes | Set 1 | Down on the right knee, the spot to the holder's left: left hand over the spot, right hand up as the snapper's target. |
| `HolderPlace` | 1.4 s | No | Catch 21, Down 31, Strike 79 | Catches the snap and spots it, fingertip on the ball through the strike. One frame per 60 Hz tick of the live place-kick clock: in the hands at tick 20, down at 30, launch at 78. |
| `SnapperStance` | 2.0 s | Yes | Set 1 | Long snapper over the ball: wide base, flat back, looking back between the legs. |
| `LongSnap` | 0.7 s | No | Release 11, Up 31 | Hands whip back through the legs, then the snapper rises into protection. |
| `CelebrateScore` | 2.3 s | No | Leap 26, Land 60, Flex 95 | The scorer gathers and leaps with the ball punched overhead in the right hand, lands, flexes and roars. |
| `CelebrateTeam` | 1.8 s | No | Hop 29, Pump 70 | Teammates hop with both arms up, then two fist pumps. |
| `Dejected` | 3.0 s | Yes | Set 1 | Hands on hips, head hung, three heavy breaths and a weight shift onto one leg. |

The holder's pose follows the live field-goal alignment in `LiveKickPlay.PlaceKick`. The holder is 0.70 m to the right of the spot and 0.15 m behind it, and the right-footed kicker comes from the left. A two-bone shoulder and elbow solve aligns the left glove's fingertip to the top of the ball in the kneel and hold. The authored catch takes over as the hands rise for the snap. The ball and the kicker's strike target share the committed horizontal spot.

> The specialists were redrawn in [M7 ball handling](M7-ball-handling.md#returns-kicks-and-punts). `HolderPlace` is now
> `HolderReceive` and `LongSnap` is `LongSnapFieldGoal`, with new lengths and marks. This page describes the first version.

## Client wiring

- **Position stances.** `ContactAnimationPlan.PreSnapStance(role)` maps the actor's roster role label to its stance. Lined-up non-linemen use it in place of `PreSnap`. The quarterback and unknown roles keep `PreSnap`. Linemen stay on the line flags (`OLStance`, `DLStance`).
- **Special stances.** `ContactActor.SetSpecialStance` holds a specialist's stance while the player stands still. It outranks the line and position stances and is cleared by `Reset`.
  - In the scripted kick unit, the kicker or punter is index 0, the holder is 1 and the snapper is 5. The snapper's stance lasts until the scripted snap at 0.08 s.
  - `LongSnap` plays at the snap. `HolderPlace` starts 0.333 s before the ball reaches the holder's hands, at 0.46 s.
- **Live kicks.** `ExhibitionController.PresentLiveKickSpecialists` reads the committed alignment at the first live frame. The snapper is the kicking player nearest the ball. On a place kick, the holder is the deepest kicking player after the kicker. Both clips are seeked by the live kick's elapsed ticks. The kicker's or punter's stance ends at launch; the holder stays down until the kick presentation finishes.
- **Score reactions.** On the whistle of a touchdown or safety, `ExhibitionController.PresentScoreReactions` queues each actor's reaction from the committed ruling:
  - The ball's owner at the whistle plays `CelebrateScore`. On a safety, nobody plays it.
  - The scorer's teammates play `CelebrateTeam`, and the other side plays `Dejected`, held for 3.2 s.
  - `ContactAnimationPlan.ReactionVariation` gives each player a stable start delay of 0.1 to 0.35 s and a tempo within ±7%, from the player id, so a team never moves in unison.
  - Players on the ground or in a tackle finish keep their pose.
- Body polish suppresses its head look and breathing overlay during the celebrations, `Dejected`, the snapper clips and the hold.

## Fixes found on the way

- **Kick preview stances.** A kick preview renders once and then holds, but the stance chosen in that render only started on the next update. Every player in a kick formation stood idle until the kick. The preview now starts the chosen stance in the same render, so the line, wings, holder, snapper and kicker are set before the snap.
- **Kick preview alignment.** The scripted place-kick unit was the mirror of the live one: holder on the left of the spot, kicker approaching from the right, plant to the right of the ball. The holder visibly switched sides when the live kick took over. The scripted unit now uses the live alignment: holder 0.70 m to the right of the spot and 0.15 m behind it, kicker from the left, plant 0.40 m to the left of the spot. The wings (9 and 10) now take a line stance on place kicks. Punts and kickoffs are unchanged.

## Verification

Run on macOS with Blender 5.3.0 (build 02f0899d78e3, glTF I/O 5.3.43) and Godot 4.7.2 .NET (Metal). Results:

- **M3 source and GLB check:** `M3_CHECKS_PASS` for 46 clips. Root drift is 0.000000 m and the lowest sole is 0.0000 m on every new clip. Every loop seam is below 1e-5. The GLB is 4,492,040 bytes (3,902,068 before), with 13 or 14 sampled channels per new clip.
- **Standalone Godot asset probe:** `M3_CONTACT_GODOT_PASS: 19 joints, 46 clips`. It adds pose assertions: the tight end's hand is on the turf, the back's hands are on the thighs, the holder stays on one knee, the snapper's hands are on the ball, the scorer leaps above 1.1 m pelvis height with the ball over 1.9 m, and teammates hop with both arms up.
- **Contact check:** passes, printing `OPENGRIDIRON_PRESENTATION_ACTIONS_OK stances=8 special=3 reactions=3`. It checks on the real rig that:
  - Eight role labels select their stances, including the quarterback keeping `PreSnap`.
  - A special stance outranks the position stance, the hold plays and returns to the kneel, the long snap plays, and a reset clears the stance.
  - Each reaction plays after its delay and is not interrupted by the dead-ball state, and a downed player does not celebrate.
  - The actor root never moves.
- **Exhibition check:** passes, with 24 `_OK` lines. A new assertion covers the field-goal preview: kicker, kneeling holder, snapper and both lines are in their stances; the snap and hold play when the kick starts; and the punt preview shows the punter's target hands.
- **Other Godot checks:** passing, play, practice and `--m1-check` all pass.
- **Graphics review:** adds shots 11 to 17 for the formation at the line, a receiver and a linebacker in stance, touchdown reactions (22 players reacting), and the field-goal unit, holder and snapper.
- **Blender evidence:** `render_evidence.py` renders all 15 clips at their key frames. I inspected the renders and the in-game captures at full size; the generated images are not committed.

Feel and timing at full speed, and render cost, still need hands-on review in a live game.

## Reproduce

```sh
blender -b --factory-startup --python-exit-code 1 --python content/assets/source/m3/build_contact.py
blender -b --factory-startup --python-exit-code 1 --python content/assets/source/m3/check_m3.py
blender -b --factory-startup --python-exit-code 1 --python content/assets/source/m3/render_evidence.py -- /tmp/og-m3-evidence
dotnet build src/OpenGridiron.Client
godot --headless --editor --path src/OpenGridiron.Client --quit
godot --headless --path src/OpenGridiron.Client -- --contact --contact-check
godot --headless --path src/OpenGridiron.Client -- --exhibition-check
godot --path src/OpenGridiron.Client -- --graphics-review /tmp/og-review
```

## Known limitations

- Stances are not mirrored: every receiver has the left foot up, and every tight end has the right hand down. A mirrored set would need each player's alignment side relative to the ball.
- On a live place kick, the holder and snapper are identified from the committed alignment because the live snapshot carries no special-teams roles. A unit that lines up differently could pick the wrong player; the clips are cosmetic either way.
- There are no reactions to field goals, extra points, turnovers or sacks yet. The kick presentation's actors do not celebrate.
- The scorer's ball follows the right hand only where the ball visual is attached to the carrier's hand.
- Reactions play in place. If a reacting player is still drifting when the whistle blows, the player's feet can slide until the snapshot settles.
