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

![Press release, loose ball, back in protection and after a sack, before and after](M7-coverage-recovery-before-after.jpg)

