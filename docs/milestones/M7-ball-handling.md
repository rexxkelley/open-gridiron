# M7 ball handling, special teams and two-man plays

The quarterback, handoffs and pitches, kick returns, kickers and punters, contested catches and lost blocks are drawn
from what the simulation commits. Where the game had no such thing, such as a bad snap, a pitch or a muff, the
simulation gained it first.

The pass added 192 motions, or 333 clips with their mirror images, and redrew six specialist clips. They are listed one
by one in the [animation inventory](M7-animation-inventory.md).

`PlayOptions.SkilledMovement` and `KickLiveStart.SkilledMovement` turn the new football on. Practice and exhibition set
them. A play or a recording without them plays as it did before, with the same hashes.

## What the simulation gained

| | |
|---|---|
| Snaps | The ball takes time to arrive: 0.13 s under center, 0.33 s in the gun. About one gun snap in 25 is high, low, wide or bobbled, and nothing can be thrown or handed off before the snap has arrived (`SnapExchange`). |
| Exchanges | The quarterback and the back run to one meeting point. The ball changes hands as they pass, never across open grass. With a defender in the mesh it can end up on the ground (`BallExchange`). |
| Calls | `Toss`, `Draw`, `ReadOption` and `SpeedOption` are new play concepts. On an option the quarterback reads the unblocked end. |
| Pocket | With nobody open he throws the ball away when the rules allow it, or pumps to move a defender (`PocketPlay`). A rusher who misses him needs 0.4 s before he can try again. |
| Returns | The returner judges the kick, runs under it or back for it, signals, lets it go, catches it at his hands or muffs it. A loose kick bounces and rolls, and either side can take it. He has the ball-carrier moves of any other runner (`LiveKickPlay.Skilled`). |
| Kicks | The kicker has a run-up, the snap and hold can go wrong, rushers jump, and a blocked punt stays live. |
| Lost blocks | A block that is lost badly is decided half a second before the man goes down: how, to which side and when (`ContactRuntime.BlockFinish`). Blockers can lose too. |

Clips never decide any of it. `ContactView` reads the committed tick and picks a clip.

## Quarterback

`QuarterbackMotion` picks one of 21 deliveries from range, touch, pressure, where he is moving and whether somebody is in
the way of his arm. The clip starts so that its Release mark falls on the committed release tick. In the pocket he drops
with crossover steps that stay planted, sets, hitches, climbs, braces or slips a rusher. Left-handed quarterbacks use the
mirror images.

At the line he looks the defense over and calls the count. An audible, a protection slide and a hot route each have
their own signal.

## Handoffs, pitches and fakes

Both men play one exchange on one clock (`ExchangeMotion`, `ContactView.Exchange`). A give, a pull and a fake are the
same clip until the ball does or does not leave the quarterback's hands, so the defense and the player cannot tell early.
If the back is held up, the quarterback waits with the ball out. The ball follows the hands: the quarterback's, then the
back's.

Two play-action calls were added so that every fake is used: **Gun Jet Pass** and **Gun PA Stretch**.

## Returns, kicks and punts

`KickMotion` picks the catch from the ball's height, side and speed, and the swing from the kick asked for and the time
there is. Kicking clips start so that Contact falls on the strike tick; `KickContactModifier` moves the foot the last few
centimetres to the ball. Left-footed kickers mirror, and the holder changes sides with them.

## Contested catches and lost blocks

`CatchContest` pairs a receiver with the defender who will arrive with him and gives both one clip pair: side by side,
over the top, from behind, from in front, back shoulder, at the sideline, and two kinds of jump. The simulation still
rules on the ball, and there is an ending for each ruling.

`ContactView.BlockFinish` does the same for blocks: driven back, lifted, turned, lunging past, hit in the open field,
double-teamed, both down, blocker walked back, and blocker thrown aside. When the loser leaves his feet, the articulated
body takes over from the clip's own pose and speed, so nobody pops.

## Controls

| New | Keyboard | Controller |
|---|---|---|
| Pump fake, before the throw | G | D-pad up |
| Fair catch, while the punt is in the air | hold X | hold RB |
| Ball-carrier moves on a kick return | as on any run | as on any run |

## Between plays

Men hurrying into a huddle could run through each other: in 8 of 16 seeded games two of them came within half a metre.
Now they take the nearest huddle spot, time their run around a standing huddle, and look ahead along the known paths. The
same 16 games are clean. In 32 other games it still happens in 6, at 0.15 to 0.39 m.

## Making the clips

`quarterback.py`, `exchange.py`, `returning.py`, `kicking.py` and `paired.py` in `content/assets/source/m3/` hold the key
poses. All are original; no motion capture or outside material was used.

```powershell
# Everything: 663 clips, about 6 minutes on 16 threads
blender -b --factory-startup --python-exit-code 1 --python content/assets/source/m3/build_contact.py
blender -b --factory-startup --python-exit-code 1 --python content/assets/source/m3/check_m3.py
# A few clips into a preview file, to look at in the lab
blender -b --factory-startup --python content/assets/source/m3/build_contact.py -- --only QBThrowDeep,RBTakeJet --out preview.glb
```

The build also writes `player-contact.markers.json`: the release, catch, contact and exchange times the client plans with.

## Looking at it

```powershell
$lab = '--path', 'src/OpenGridiron.Client', '--fixed-fps', '60', '--', '--tackle-lab', '--motion-capture', 'out'
& $godot @lab --clip QBThrowDeep,QBGiveJet --count 100                    # first real use of a clip
& $godot @lab --event Snap --who 1 --snap High --call shotgun-verticals   # a chosen snap: High, Low, WideLeft, WideRight, Bobble
& $godot @lab --event 'Finish:DoubleTeam' --kind run                      # a lost block, by kind
& $godot @lab --kick punt --moment muff --muff yes                        # live kicks: kickoff, onside, punt, fg, xp
& $godot @lab --kick fg --moment strike --foot left --yards 66
& $godot @lab --coverage --kick punt --count 40                           # count the clips a kind of kick uses
```

`--moment` is `snap`, `strike`, `flight`, `signal`, `catch`, `muff`, `ground`, `tackle` or a move such as `Juke`.
`--focus` is `kicker`, `holder`, `snapper`, `returner` or `blocker`. `--power`, `--aim`, `--loft`, `--rush` and
`--return left|middle|right|faircatch` set the rest. `--lefty` gives a left-handed quarterback.


## Before and after

![Throw, handoff, lost block and contested ball, before and after](M7-ball-handling-before-after.jpg)

## Measurements

Ten plays, about 1,950 frames, 22 players, headless Debug build. Medians of six runs each, taken in turn:

| Per frame | Before (`e2e18eb`) | After |
|---|---:|---:|
| Whole frame, median | 2.94 ms | 3.05 ms |
| Whole frame, p95 | 4.46 ms | 5.37 ms |
| Whole frame, p99 | 5.97 ms | 7.45 ms |
| Slowest frame | about 10 ms | about 15 ms |
| Commit and present, median | 0.42 ms | 0.46 ms |
| Commit and present, p95 | 1.64 ms | 2.26 ms |
| Managed allocation | 396 bytes | 628 bytes |

No garbage collection ran in either. Drawing is not included. `--motion-perf` fails above 8.3 ms at p95.

The library grew to 663 clips: 18.6 MB as `player-contact.glb`, 27.9 MB as `player-contact.blend`.

## Tests

| Command | Covers |
|---|---|
| `dotnet test OpenGridiron.sln -c Release` | Snaps, exchanges, options, pump and throwaway, returns, muffs, kicks, lost blocks, replays without the new flag |
| `check_m3.py` | Planted boots, mirror pairs, loop seams, turf and marks of every clip |
| `--tackle-check` | Every family is reached in real plays, bodies stay finite, hands are on the ball, the same play starts the same clips |
| `--passing-check`, `--contact-check`, `--special-teams-check` | Release and strike on the committed tick, the ball in the hands |
| `--after-play-check`, `--exhibition-check` | Huddles and whole games |

Plays unfold differently now, so some seeded tests were given games that still show what they test: the turnover clock,
return calls and victory kneel tests, and the after-play, kick camera and motion checks. The fumble test also has three
men behind the one who strips the ball. Their assertions are the same, with two exceptions in the client checks:

- `--exhibition-check` lets the reactions to a broken tackle wait up to 0.4 s when the hit lands on the tick it is broken,
  because the hit is drawn landing first.
- `--after-play-check` allows the ball to jump on the frame an umpire who was still on his way appears at the spot with it.

## Done in part

| Asked for | What there is |
|---|---|
| Pocket signals | Drawn in exhibition when a person calls an audible, a protection or a hot route. The computer looks the defense over and counts. |
| Rollout punt, missed strike, touchback kneel | No situation in the simulation leads to them, so there are no clips. |
| Two-man blocks on kicks | Kick blockers engage and shed. Only scrimmage blocks end in a pancake or collapse. |
| Two-man catches | One receiver and one defender. A third man is timed on his own. |
| Hands | The rig has no fingers. Grip is the forearm's pose and the ball's place against it. |

The older calculated kicking leg (`ExhibitionKickLeg`) and handoff reach stay for plays without the new flag.

## Known limits

- These are wired up but did not come up in about 1,430 plays: the lob, the dropped handoff, the underhand and
  emergency pitches, a pitch caught high or low, and the head-on pancake in the open field, because blockers in the
  open only floor a man from the side. The standing throwaway needs a person to call it.
- The [inventory](M7-animation-inventory.md) marks each clip that has not been seen in a real play.
- `BullCollapse` can be cut short when the play ends.
- Men can still brush past each other on the way to a huddle, as described [above](#between-plays).
- The tuning has been judged by the computer's own games and from pictures. Nobody has played it with a controller yet.
