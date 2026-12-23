# M7 coverage, loose balls, back protection and after the whistle

Corners press and receivers have to beat them. A ball on the ground is fought over. Backs kept in to protect look for
their man, block, chip or cut him, and get out. After the whistle, what the players do follows from what happened.

The pass added 289 motions, or 508 clips with their mirror images. They are listed one by one in the
[animation inventory](M7-animation-inventory.md#coverage-loose-balls-back-protection-and-after-the-whistle).

`PlayOptions.SkilledMovement` turns the new football on. Practice and exhibition set it. A play or a recording without it
plays as before, with the same hashes. Clips never decide anything: `ContactView` reads the committed tick and picks one.

## At the line

`PressCoverage` decides, for each man defender, whether he walks up. That depends on the call, the receiver's split, who
helps over the top and how the two men compare, and is rolled once per snap from `PlayOptions.AlignmentSeed`. The defense
has four ways of playing it (press, soft press, bail, catch) and three leverages. The receiver picks footwork and hands
for the leverage he sees.

- The defender reacts when he sees the receiver move, not when the play is snapped, and can fall for a fake.
- A jam lands seven ticks after it starts. If it lands, the two men push each other around according to strength, grip,
  balance, technique and weight, and somebody wins, or nobody does.
- A jam moves two bodies. It never edits a route, a throw or a catch: a man held up runs his route late, and the
  quarterback, who throws to where receivers really are, waits for him or goes elsewhere.
- Hands on a receiver past five yards are illegal contact, and hanging on to one who has won is defensive holding. College
  and high-school rules allow contact until the pass (`Ruleset.DefensiveContactLimitYards`).

`RouteMoves` lets a receiver run his called route with a double move, a comeback or a whip in it. The coverage and the
quarterback see the route that is really run.

## Loose balls

Each man has to notice that the ball is out before he goes for it. Up to two from each side chase it; the others block,
or get in the way of a return. How a man goes for it depends on how the ball is moving, how fast he is, who is near and
whether falling on it is enough: `Fall`, `Kneel`, `Slide`, `Dive`, `Reach` or `Scoop`.

A try can fail: the ball hops, he overruns it, he is hit, or it squirts out of his hands and is live again. Several men on
it at once make a pile, which is decided after a moment by who got there first, strength and grip. Nobody gets it for
being nearest, and possession changes only when the simulation says so. The rules on advancing a fumble are the ones that
were there.

## Backs in protection

`BackProtection` gives a back kept in on a pass the man the line's count leaves for him. He has to find that man first,
and sometimes finds him late. Then he

- meets him square and holds up, gives ground, steers him past or gets run over, as in any other block;
- cuts him, where the rules allow it: only from in front, in the box, and never a man somebody else is blocking. The
  rusher can go down, stumble, step round it or jump it;
- chips him on the way out, if a lineman already has him;
- or releases into his route when nobody comes.

On a draw he shows pass protection until the quarterback turns to him.

## After the whistle

`AfterPlayChoreography` already walked everybody back to the huddle. It is now told the story of the play, from committed
facts only: down, distance, score and clock, who was sacked, who dropped it, who broke it up, who fumbled, who was beaten.

- At most a few men show anything. The rest get up, walk, and now and then pull at a glove or put their hands on their
  knees when they are tired.
- Each player has one of six temperaments for the whole game, taken from his place on the roster. It changes only what is
  drawn. He does not do the same thing twice running.
- A teammate may help him up, or come over for a hand slap, a helmet tap or a word. The one who walks over goes to where
  the man really came to rest. If there is no time, they skip it.
- When the offense hurries, there are nods and nothing that takes two people.
- Most plays are ready for the huddle within 2.9 s, as before; one with a reaction or a help-up takes up to 3.3 s. Skipping
  the after-play works as it did.

## Making the clips

`coverage.py`, `looseball.py`, `protection.py` and `postplay.py` in `content/assets/source/m3/` hold the key poses. All
are original; no motion capture or outside material was used. The commands are those in
[M7 ball handling](M7-ball-handling.md#making-the-clips). The whole library is 1,171 clips and takes about 12 minutes to build.

## Looking at it

```powershell
$lab = '--path', 'src/OpenGridiron.Client', '--fixed-fps', '60', '--', '--tackle-lab', '--motion-capture', 'out'
& $godot @lab --event Snap --kind pass --technique Press --release FootFire --hands Swim --leverage Inside
& $godot @lab --event Recover:Dive --seed 276            # a loose ball: Recover[:technique[:phase or miss]]
& $godot @lab --event Pile:3 --seed 2337                 # that many men on it
& $godot @lab --event BackBlock:Cut:Fell --seed 244      # a back's chip or cut, by how it ended
& $godot @lab --event BackRead:Released --kind pass      # a back who has nobody to block
& $godot @lab --clip DBSpeedTurnRight,WRBreakPostRight   # first real use of a clip
```

`--wait 4` holds the snap that many seconds, so that the signals and stances of a real wait at the line show.

`--overlay duels` draws who is working on whom: press pairs and the side the release wants, a back and the man he has
seen, everybody going for a loose ball with where they aim and how far they reach. The label names technique, phase,
outcome, route, depth and separation. It can be switched on in the interactive lab as well, along with the slow motion,
frame stepping, replay and cameras that were there. Coverage technique, leverage and release can be chosen as above, and `--skill 0.9:0.5`
rates the corners and the receivers. Builds, the cushion and the way a fumble bounces come from the call and the seed.

What happens after the whistle needs a whole game around it:

```powershell
& $godot --path src/OpenGridiron.Client --fixed-fps 60 --disable-vsync -- --review-final-capture out --group 10 --seed 101
```

It plays an AI game and follows the first use of each reaction. `--clips A,B`, `--snaps N` and `--seconds S` narrow it, and
`--temper Expressive` gives everybody one temperament.

## Before and after

![A press, a loose ball and a back kept in to protect, before and after](M7-coverage-recovery-before-after.jpg)



The first picture of each pair is from `104150c`, the last commit before this pass, and shows the same play with the same seed.

## Balance

Same calls and seeds before (`104150c`) and after, 2,500 plays each, run by the computer:

| | Man, before | Man, after | Zone, before | Zone, after |
|---|---:|---:|---:|---:|
| Completed | 51.6% | 53.8% | 65.8% | 65.5% |
| Intercepted | 7.2% | 6.9% | 4.3% | 4.5% |
| Broken up | 10.8% | 8.9% | 5.2% | 6.1% |
| Sacked | 28.5% | 30.1% | 20.8% | 20.8% |
| 20 yards and more | 10.9% | 10.4% | 26.8% | 25.5% |
| Yards per attempt | 7.79 | 7.65 | 16.21 | 15.59 |
| Snap to throw | 2.13 s | 2.18 s | 2.18 s | 2.19 s |
| Receiver open at the catch | 1.80 m | 2.07 m | 4.17 m | 3.96 m |
| Penalties, share of plays | 6.6% | 7.7% | 24.0% | 24.4% |

Most of the zone penalties are ineligible receivers downfield, which was so before. A man-coverage play has 1.06 presses on
average. They end with the receiver clean (25%), even (18%), the receiver with leverage (18%), redirected (13%), the jam
missed (9%), the receiver pinned (7%), or no contact at all (8%); 3% are broken off when the ball is thrown.

Who is facing whom matters, but does not settle it. 1,500 man plays each; *held* is redirected or pinned, and the last
columns are the distance between the two when the receiver is that far upfield:

| | Clean | Held | 3 m upfield | At 5 m | At 10 m | Completed | Sacked | Yards per attempt |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| Nobody presses | | | | 1.78 m | 1.50 m | 52.3% | 29.7% | 7.56 |
| As called | 43% | 21% | 1.28 s | 1.57 m | 1.53 m | 54.1% | 30.6% | 7.73 |
| Everybody presses, even | 49% | 23% | 1.45 s | 1.24 m | 1.68 m | 59.9% | 33.0% | 7.09 |
| Strong corners, weak releases | 18% | 65% | 1.67 s | 1.06 m | 1.64 m | 61.0% | 35.5% | 6.60 |
| Weak corners, strong releases | 59% | 5% | 1.38 s | 1.34 m | 1.71 m | 58.8% | 32.3% | 7.39 |
| Quick receivers, strong corners | 31% | 46% | 1.48 s | 0.86 m | 1.75 m | 65.8% | 34.3% | 10.22 |
| Big receivers, small corners | 59% | 10% | 1.45 s | 1.36 m | 1.74 m | 61.1% | 33.6% | 6.79 |

Pressing on every down slows the throw (2.32 s against 2.17 s), costs yards per attempt and brings more sacks, but gives up
more short completions. A quick receiver who gets past a press has nobody near him.

36 whole games between computer teams all reach the end:

| | Before | After |
|---|---:|---:|
| Plays | 4,266 | 4,202 |
| Points | 1,887 | 1,791 |
| Catches | 1,443 | 1,428 |
| Interceptions | 196 | 181 |
| Passes broken up | 161 | 155 |
| Sacks | 317 | 341 |
| Fumbles | 38 | 40 |

In 18,000 man plays the ball comes out in 2.0% of them, 1.9% before. The offense gets back 61%, 55% before. A recovery is
carried on for more than two metres 13% of the time instead of 39%, and scores 12 times instead of 61, because the man who
gets there has to pick the ball up first, with others on their way.

## Performance

Twelve plays, about 2,500 frames, 22 players, headless Debug build. Medians of five runs each, taken in turn:

| Per frame | Before (`104150c`) | After |
|---|---:|---:|
| Whole frame, median | 2.43 ms | 2.46 ms |
| Whole frame, p95 | 3.80 ms | 4.39 ms |
| Whole frame, p99 | 5.21 ms | 6.08 ms |
| Slowest frame | about 10 ms | about 12 ms |
| Commit and present, median | 0.34 ms | 0.35 ms |
| Commit and present, p95 | 1.50 ms | 2.18 ms |
| Managed allocation | 632 bytes | 1,077 bytes |

No garbage collection ran in either. Drawing is not included. `--motion-perf` fails above 8.3 ms at p95. The extra time is
in the frames where clips start: more men now have something to do.

The simulation takes as long as it did: 38 µs a tick at the median and 190 µs at p95, against 38 and 196, over 400 plays.

`player-contact.glb` grew from 18.6 to 29.9 MB and `player-contact.blend` from 27.9 to 47.9 MB.

## Tests

| Command | Covers |
|---|---|
| `dotnet test OpenGridiron.sln -c Release` | 2,658 tests. New: `PressCoverageTests`, `RouteMoveTests`, `LooseBallTests`, `BackProtectionTests` |
| `check_m3.py` | Planted boots, mirror pairs, loop seams, turf and marks of all 1,171 clips |
| `--play-check` | Real plays: clips start on the committed tick, bodies stay finite |
| `--after-play-check` | 2,400 made-up plays: pairs meet, face each other and part in time; a hurried offense keeps it short |
| `--exhibition-check` and the other client checks | Whole games, huddles, ball in the hands |

Plays unfold differently, so a few seeded tests were given plays that still show what they test: the turnover clock test,
the motion, after-play and AI-game checks. The stadium check waits for the ribbon until 10 s after the final whistle, because
a score on the last play holds it first. `check_m3.py` used to want twelve moving joints in every clip; for gestures made
standing still, or with the ball in the other arm, it now names the joints that must move, and allows no others.

## Done in part

| Asked for | What there is |
|---|---|
| Taking a draw | The four new clips lead up to it. The take is `RBTakeDraw` from the pass before. |
| Reactions to a field goal | Not made. The score reactions that were there are used. |
| Piles | Two or three men are drawn as one pile. The simulation lets no more than two a side go for the ball. |
| Personality | Six temperaments, given out by roster place. There is nothing to edit them with. |
| Two men after the whistle | One pair at a time, when there is room and time. A high five is wired up but has not come up in a real game yet. |

## Known limits

- The [inventory](M7-animation-inventory.md#coverage-loose-balls-back-protection-and-after-the-whistle) marks as *sheet only*
  the few clips after the whistle that were cued by the check but not seen in a game.
- `RBProtectRecover` and `RBBlockRecover` are often cut short, because the play is usually over soon after a back is beaten.
- After the whistle, men walking to the huddle can hide a gesture, or brush past the man making it.
- The sack rate, high before, rose by a point and a half in man coverage.
- The tuning has been judged by the computer's own games and from pictures. Nobody has played it with a controller yet.
