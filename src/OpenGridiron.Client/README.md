# Practice client

Build from the repository root with the pinned .NET SDK and Godot .NET editor. A normal launch opens the main menu. Pass `-- --play` for 11v11 practice or `-- --movement` for the M1 movement drill.

```powershell
dotnet build OpenGridiron.sln -c Debug
$godot = 'C:/Program Files/Godot 4/Godot_v4.7.2-stable_mono_win64_console.exe'
& $godot --headless --path src/OpenGridiron.Client --import
& $godot --path src/OpenGridiron.Client
& $godot --headless --path src/OpenGridiron.Client -- --m1-check
& $godot --headless --path src/OpenGridiron.Client -- --practice-check
& $godot --headless --path src/OpenGridiron.Client -- --play --play-check
& $godot --headless --path src/OpenGridiron.Client -- --play --practice-check
& $godot --headless --path src/OpenGridiron.Client -- --exhibition-check
& $godot --headless --path src/OpenGridiron.Client -- --after-play-check
& $godot --headless --path src/OpenGridiron.Client -- --limb-check
& $godot --headless --path src/OpenGridiron.Client -- --tackle-check
& $godot --path src/OpenGridiron.Client -- --tackle-lab
& $godot --headless --path src/OpenGridiron.Client --fixed-fps 60 --disable-vsync -- --tackle-lab --motion-perf
& $godot --headless --path src/OpenGridiron.Client -- --presnap-check
& $godot --headless --path src/OpenGridiron.Client -- --special-teams-check
& $godot --headless --path src/OpenGridiron.Client -- --smoke-exit
& $godot --headless --path src/OpenGridiron.Client res://scenes/BootstrapSmoke.tscn -- --smoke-exit
```

| Action | Keyboard | Controller |
|---|---|---|
| Move player 1 relative to the camera | WASD or arrows | First connected pad's left stick |
| Request sprint | Shift | LB |
| Strafe or backpedal while holding facing | Ctrl | L3 (hold stick click) |
| Pause or resume | P | Start |
| Advance one tick while paused | Period | RB |
| Reset and resume from tick zero | R | Back |
| Switch follow and overhead cameras | C | X |
| Switch the controlled player model | B | |
| Toggle the movement overlay and vectors | V | |
| Switch athlete profile and restart the drill | 1–5, or 0 for the authored pack | Y cycles profiles |

Desktop practice uses the M1 locomotion backend and five meters of runoff. The base
synthetic practice starts with the wide receiver. Keys 1–5 select wide receiver,
running back, quarterback, linebacker or offensive lineman. A content pack starts
with its authored profile and key 0 restores it. Reset preserves the selected profile.
The left stick defaults to a 20% radial deadzone and rescales the remaining travel.
The practice scene exposes `ControllerDeadzone`, `CameraDistanceMeters`,
`CameraPitchDegrees`, and the two team uniform colors in the Godot inspector.
The follow camera smooths position and adds up to 1.5 m of velocity-based lookahead.
Both views keep consistent field-relative axes. The HUD reports the committed tick,
speed and gait or transition. V shows the run and sprint caps, signed rate of speed
change, facing, accepted desire, velocity direction, active clip and simulation
profile. Arrows show facing (gold), accepted desire (magenta) and velocity (cyan).

The driver commits at most four ticks per render frame and drops excess accumulated
wall time after a stall. Position and shortest-path yaw interpolate between the last
two commits with one tick of render delay. Pause and reset show the committed pose.
Field paint has no gameplay effects. The drill has no player collisions, ball or other
player policies.

The default launch remains the M1 movement drill. `--passing` starts the M2 passing
drill and `--passing-check` runs its headless check; `--contact` starts the M3 contact
drills and `--contact-check` runs their headless check; `--play` starts the M5 play-selection
practice session, `--play-check` runs the M4 film check and `--play --practice-check` runs the
M5 session check. All leave the M1 startup, content pack, bare `--practice-check` and
`--m1-check` regression paths available.

## M3 physical confrontation drills

The contact drills consume the frozen `ContactDrill.Create(ContactOptions?)` authority and
render only committed `MatchSnapshot.Players`, `MatchSnapshot.Contact`, `MatchSnapshot.Passing`
and the ordered `SimulationEvent` stream. The client submits typed `MoveIntent`,
`ContactIntent` and (in the contested drill) `BallIntent` through the validated
`CommandEnvelope`; it never computes a tackle, block, catch, fumble or possession change.

The build stages `content/assets/export/m3/player-contact.glb` to
`res://assets/m3/player-contact.glb`, like the M1 and M2 copies. Run Godot's import step after
building so the contact rig and its clips register.

```powershell
dotnet build OpenGridiron.sln -c Debug
$godot = 'C:/Program Files/Godot 4/Godot_v4.7.2-stable_mono_win64_console.exe'
& $godot --headless --path src/OpenGridiron.Client --import
& $godot --path src/OpenGridiron.Client -- --contact
& $godot --path src/OpenGridiron.Client -- --contact --drill line-battle --blockers 2 --defenders 2
& $godot --path src/OpenGridiron.Client -- --contact --drill contested --seed 7 --defenders 2
& $godot --path src/OpenGridiron.Client -- --contact --drill carrier-contact --defenders 3 --blockers 2 --angle 20
& $godot --headless --path src/OpenGridiron.Client -- --contact-check
```

`--drill open-field|line-battle|contested|carrier-contact` selects the scenario (default
`open-field`). `--seed` maps to `ContactOptions.Seed`. `--defenders` (1–21) and `--blockers`
(0–3) map to the roster counts; a line battle requires at least one blocker and defaults to
one when the flag is omitted. `--angle` is the approach angle in degrees (−90 through 90) and
`--carrier-speed` is the starting carrier speed factor (0 through 1). `--debug off|contact|log|all`
sets the initial debug page.

| Action | Keyboard | Controller |
|---|---|---|
| Move the driven controller relative to the camera | WASD or arrows | Left stick |
| Request sprint | Shift | LB |
| Strafe or backpedal while holding facing | Ctrl | L3 (hold stick click) |
| Tackle the carrier | E | Y |
| Block the nearest engaged or near opponent, or the explicit target | Q | A (when not passing) |
| Shed while engaged | F | D-pad right |
| Protect the ball as the carrier | X | D-pad left |
| Recover a loose or grounded ball | G | D-pad down |
| Pass in the contested drill | Space | A (contested QB with the ball) |
| Switch which bound controller is driven | Tab | D-pad up |
| Cycle the explicit block target | Z | — |
| Reset and rebuild tick zero with a fresh runner | R | Back |
| Cycle follow, overhead and ball cameras | C | X |
| Cycle off, contact, log and all debug pages | V | R3 |
| Toggle rig and capsule fallbacks | B | B |
| Pause or resume | P | Start |
| Advance one tick while paused | Period | RB |

Gamepad `A` is the primary action: it passes when the driven contested quarterback has a
possessed ball and blocks otherwise.

| Drill | Roster and bindings | What it exercises |
|---|---|---|
| A open-field tackle | Carrier P1 (controller 1), first defender P2 (controller 2), further defenders scripted | A configurable carrier approach and closing defenders; tackle, wrap, miss, break and down. |
| B line battle | QB P1 (controller 1), blockers P2… (controller 2 on the first), rushers after the blockers (controller 3 on the first) | The protected pocket, `Block`/`Shed`, leverage, and `BlockEngage`/`BlockDrive`/`BullRush`/`BlockShed`. |
| C contested passing | QB P1 (controller 1), receiver P2 on a seeded scripted route, defenders scripted | A manual `Pass`, a scripted pass after a 45-tick warmup, catch contests, deflections and interceptions. The thrower cannot catch his own release. |
| D carrier contact | Carrier P1 (controller 1) only, optional scripted blockers, converging scripted defenders | Carrying into contact, `ProtectBall`, fumbles, loose-ball recovery and the down whistle. |

### Contact-aware animation

Clips are selected only after the authority commits the matching fact. Tackles, wraps, breaks and
falls are one physical interaction that starts on `TackleAttempted`; see
[M7 tackling](../../docs/milestones/M7-tackling.md) for the techniques, tuning and the
`--tackle-lab` scene. Line play, catches, cuts and ball-carrier moves are chosen as described in
[M7 player motion](../../docs/milestones/M7-player-motion.md); the quarterback, handoffs, kicks, contested catches and
lost blocks in [M7 ball handling](../../docs/milestones/M7-ball-handling.md); press coverage, routes, loose balls, backs in
protection and what follows the whistle in [M7 coverage and recovery](../../docs/milestones/M7-coverage-recovery.md). Every clip and its trigger is in the
[animation inventory](../../docs/milestones/M7-animation-inventory.md). None of it feeds back into the
simulation. The older clip in the last column plays when an asset lacks the newer ones.

| Committed fact | Clip |
|---|---|
| `TackleAttempted` | One of nine strikes chosen from geometry, momentum and build, `TackleWrap` or `TackleDive` when the asset lacks it |
| `TackleMissed` | One of five misses, `TackleMiss` as the fallback |
| Carrier balance below 0.5 (no other event clip active) | `Stumble` |
| `TackleBroken` | An escape matched to the tackle he beat, `BrokenTackle` as the fallback |
| `CarrierDowned` | The live tackle becomes a paired finish and a physical fall, then the get-up that fits how he lies |
| `ContactStatus.Downed` without a tackle | `FallForward`, then the `Grounded` loop; `GetUp` on a downed-to-standing transition |
| Line-battle set, slow movement, no engagement | A stance for the position and alignment, `OLStance` or `DLStance` as the fallback |
| `ContactEngaged` | A punch for each man; `BlockEngage` and `BullRush` as the fallback |
| Sustained engagement | A posture from assignment, technique, leverage and number of blockers, with hand fighting over it; `BlockDrive` and `BullRushDrive` as the fallback |
| `BlockShed` | One of seven rush moves, and the blocker's reaction; `BlockShed` as the fallback |
| `CatchCompleted` or `Interception` | A catch chosen from where the ball meets him, started before it arrives; `CatchElevated` as the fallback |
| `PassDefended` | One of six breakups, `PassBreakup` as the fallback |
| The client's own `ProtectBall` intent is active on the carrier | `CarryProtect` loop |

The M3 GLB carries the contact and movement clips but no gaits; the client copies the staged
M1 `Idle`, `Walk`, `Jog`, `Run`, `Sprint`, `StrafeLeft`, `StrafeRight`, `Backpedal`, `Brake`
and cut clips onto the shared `PracticeHumanoid` skeleton. If the M3 or M1 rig is absent or
invalid, the actor falls back to its capsule and `B` still switches every actor.

### Contact debug pages

`V` cycles Off → Contact → Log → All (or use `--debug`). The Contact page draws each player's
committed collision-radius ring, a billboard status label and balance bar, active engagement
lines with a leverage arrow toward the advantaged player, the explicit block-target ring, and
a hint with the diagnostics' last tackle outcome, reason and closing speed. The HUD page lists
the non-open committed statuses, the carrier, the radii table (QB 0.36, RB 0.35, WR 0.34, LB
0.40, OL 0.44, DL 0.43 m, matching `ContactProfiles`), engagements, contest winner, fumble
reason and recoverer. The Log page shows the latest eight ordered contact events, one per line
with its tick. The overlay reads `MatchSnapshot.Contact`, `MatchSnapshot.Passing` and the
ordered events; it never recomputes an outcome.

### Contact check

`--contact-check` runs all four drill kinds headless against the real `ContactDrill`, drives
the bound carrier through movement and `ProtectBall`, verifies a terminal
`PracticeRepEnded` or the bounded tick count, checks controller bindings and malformed contact
command rejection, compares two identical transcripts tick by tick, and presents the selected
drill's transcript through the production view. It verifies the clip library, event-to-clip
selection, collision-radius table, capsule toggle, cameras and debug pages. It prints
`OPENGRIDIRON_CONTACT_CHECK_OK contact_rigs=<n> drills=4 asset=True` on success and exits
nonzero on failure. The M3 GLB must be imported first; `<n>` is the number of M3 rigs in the
selected drill.

### Contact caveats

- Planted feet are held to the turf, but a foot can still slide in the hardest turns and under a
  man who is being held. The capsule remains the gameplay fallback.
- Paired contact is cosmetic. The clips contain no opponent and no root motion; the partner is
  placed by the committed snapshot and the event clip starts at its authored contact marker.
- `TackleDive` returns to locomotion after its settle; it does not force a grounded tackler
  state because the authority has no such committed status.
- A downed carrier ends the practice repetition. `GetUp` is wired to a committed
  downed-to-standing transition, which the M3 practice policy does not produce; `Grounded`
  loops while the committed status is `Downed`.
- The contested receiver uses the authority's resolved contact attributes (the rival defender
  profile) even though its locomotion body is a wide receiver; rings and radii show the
  authority's values, not a cosmetic estimate.
- The contact factory's tick-zero snapshot omits the optional football projection. The football
  appears on the first committed tick; the client does not invent a tick-zero ball pose.
- The authority validates every initial pose against the practice bounds. Very large
  `--defenders` counts can exceed the line-battle or contested seed layout's lateral spread; the
  client reports the authority error and exits instead of starting a malformed roster.

## M4 committed play and film overlay

The M4 film overlay presents a complete 11v11 assignment-driven repetition from the frozen
`PlayDrill.Create(PlayOptions)` authority. It is available in the M5 practice session and in the
`--play-check` gate. The authority plans all 22 participants, executes the contact and ball pipeline,
and publishes `IntelligenceSnapshot` beside the committed players, football and contact projections.
The film overlay reads only those snapshots and the ordered events; it never decides a route, throw,
contest, tackle or outcome.

```powershell
dotnet build src/OpenGridiron.Client/OpenGridiron.Client.csproj -c Debug
$godot = 'C:/Program Files/Godot 4/Godot_v4.7.2-stable_mono_win64_console.exe'
& $godot --headless --path src/OpenGridiron.Client --import
& $godot --path src/OpenGridiron.Client -- --play
& $godot --path src/OpenGridiron.Client -- --play --offense shotgun-verticals --defense cover2 --shell cover2 --seed 7
& $godot --headless --path src/OpenGridiron.Client -- --play --play-check
```

The first session selection mirrors the CLI play defaults: `shotgun-slants` vs `cover1`, Man, seed 42.
The defense play menus in practice and exhibition include the 13 Coverage v2 calls, marked `(v2)`.
For a single practice rep, launch with `--play --offense shotgun-trips-stick --defense v2-fire-zone`.
An install uses its base scrimmage assignments when the offense lines up in an unauthored distribution.
`--offense`/`--defense` without a pool restrict that side to the named fixture for single-play launches;
`--shell` without `--defense` restricts the default defense pool to that shell's canonical fixture.
`--plays-root` overrides the fixture directory. Without it the client looks for `content/base/plays`
under the process working directory (the documented launch uses the repository root), then derives the
repository root from the Godot project, and finally falls back to the build-staged `res://assets/plays`
copy. The client build copies `content/base/plays/*.json` to the ignored
`src/OpenGridiron.Client/assets/plays/` directory. `--debug off|film|contact|log|all` selects the
initial page. Interactive practice starts with the overlays off, and the headless checks select the film view.

| Action | Keyboard | Controller |
|---|---|---|
| Snap the selected play | Enter | A |
| Cycle the pre-snap offense | [ / ] | D-pad left/right |
| Cycle the pre-snap defense | { / } | LB/RB |
| Next selected play (or restart the bounded session) | R | Back |
| Switch focus between QB, ball carrier and defender | Tab | D-pad up |
| Cycle the human throw target | Q / E | D-pad down |
| Move the controlled player | WASD or arrows | Left stick |
| Sprint / hold facing | Shift / Ctrl | LB / L3 |
| Throw while the QB holds the ball | Space | A |
| Cycle follow, overhead and ball cameras | C | X |
| Cycle Off, Film, Contact, Log and All pages | V | Y |
| Toggle rig and capsule fallbacks | B | B |
| Pause or resume | P | Start |
| Advance one tick while paused | . | R3 |

`--play` starts the M5 practice session below. `--play-check` runs the scripted three-shell film gate.
Interactive play starts with a behind-the-offense follow camera. Cycle to overhead with `C` and open
the film overlay with `V` to see all 22 assignments.

### Film overlay page

The Film page draws one label over every player with the committed assignment kind and route
(`PassRoute Slant`, `CheckRelease Flat`, `ManCover P3`, `ZoneCover`, `PassProtect`, `Rush`, and so on).
The quarterback carries the frozen decision trace and target (`QB Throw -> P3`); the same read and
ball phase appear in the HUD. Active engagement leverage from `ContactSnapshot.Engagements` is drawn as
colour-coded arrows, and the page lists the ordered play log: pass release, contest, catch or
interception, down, fumble/recovery and `PracticeRepEnded` with tick and player. Contact and Log pages
reuse the M3 contact rings, engagement arrows and event log; All composes them with the film labels and
play log. The actor, football, contact-clip and three-dimensional debug rendering reuse `ContactView`.

`--play --play-check` runs Man, Cover2 and Cover3 through the real authority for at most 600 ticks each.
Each repetition must end with `PracticeRepEnded` or reach the bound, every published snapshot must carry
22 sorted assignment rows, and the batch must contain at least one `PassReleased`. It also replays Man
tick by tick, presents a transcript through the production film view, and prints exactly
`OPENGRIDIRON_PLAY_CHECK_OK shells=3 plays=3 assignments=22 passes=<n>`, exiting nonzero on failure.
The play overlay adds no authority and no visual outcome computation.

### Pre-snap defensive play art

While the human controls the defense, holding `Z`/LT (or leaving the pre-snap art setting on) shows the
called coverage instead of the opponent's routes. The diagram is built only from committed
`IntelligenceSnapshot` rows plus the aligned authoritative defense, so it changes on a strength flip or
a new pre-snap call and disappears on the snap:

- translucent turf bands name and bound every `ZoneCover` responsibility (`DEEP 1/2 L`, `DEEP 1/3 C`,
  `DEEP 1/4 RC`, `FLAT R`, `HOOK MID`, `ROBBER`, and so on), with the committed depth in metres. The
  landmark and depth come from the aligned authoritative defense; the band edges are presentation
  partitioning around those landmarks, never rule inputs;
- a line and `MAN WR P5`-style label connect each `ManCover` defender to its committed target;
- arrows show each `Rush` path to the quarterback and each `Contain` edge;
- a banner publishes the executed family/structure (`COVER 2 · 2 DEEP · 5 UNDER`,
  `QUARTERS`, `COVER 1 · BLITZ`), rush count and a coverage key (#1 vertical/#2 flat for Cover 2,
  #2 vertical/crossers for Cover 3, #2 in-out for quarters, trail-man/depth help for man).

The art is hidden while the human is on offense, so the AI defense's assignments are not revealed.
`--play --play-check` includes the defensive-art checks: Cover 2, Cover 3, quarters, Cover 1 and two
blitz calls are built from real snapshots for both attack directions and both strength calls, compared
row-for-row with the committed assignments, then the production `PlayView` verifies side ownership and
immediate cleanup at the snap.

Manual verification (practice):

```powershell
dotnet build src/OpenGridiron.Client/OpenGridiron.Client.csproj -c Debug
$godot = 'C:/Program Files/Godot 4/Godot_v4.7.2-stable_mono_win64_console.exe'
& $godot --headless --path src/OpenGridiron.Client --import
& $godot --path src/OpenGridiron.Client -- --play --defense cover2 --shell cover2 --seed 7
```

Press `Tab`/D-pad Up until the HUD shows `Defense P…`; the defensive art replaces the offensive routes.
Hold `Z`/LT to pull the camera back and read the zone names/extents, man lines and rush arrows. Press
`Enter`/A to snap; all play art must disappear on the first live frame. Repeat with `cover3`,
`dime-quarters`, `cover1` and `cover1-blitz` using `{`/`}` to cycle the defense. In exhibition, when the
human-controlled team is on defense, `Y`/left-stick click flips the strength call before the snap and the
zone art must mirror with the defenders while the banner keeps the same coverage family.

### Pre-snap offensive assignments and protection read

While the human controls the offense, the same pre-snap art toggle (`Z`/LT, or the menu's pre-snap art
setting) adds the committed offensive assignments and a protection/run-box banner. Every row comes from the
committed `PlayOptions` and the committed poses; receiver identity comes from the existing exhibition roster
identity and the active device determines the `1–5` or `A/B/X/Y/RB` binding:

- the selected receiver route carries a filled-diamond `TGT` marker; other routes use an open-ring `SEC`
  marker and check-release uses a release-fork `CHK` marker, with small branch forks at route breaks;
- pass protectors draw a bracket glyph and publish `PRO <n>`; run blockers draw a wedge glyph and publish
  `BLK <n>` with the run-side/back-side split;
- a dashed `MOTION Pn` trace connects the authored alignment to a shifted committed pose; the route then
  starts from the shifted pose;
- the Mike/count banner reads `MIKE P17 · LB · PRO 5` and `BOX 7 · L 3 R 3 M 1` for a balanced
  4-3, and `RUN LEFT · BLK 9 (RUN 6 / BACK 3)` with `BOX 7 · RUN 4 · BACK 3` for the dime front. Box sides, Mike
  and the applied strength all follow the committed strength alignment; a pre-snap shift that changes
  strength re-resolves them. No defensive assignment, coverage or pressure row is read.

Manual scenario (repeatable, practice):

```powershell
dotnet build src/OpenGridiron.Client/OpenGridiron.Client.csproj -c Debug
$godot = 'C:/Program Files/Godot 4/Godot_v4.7.2-stable_mono_win64_console.exe'
& $godot --headless --path src/OpenGridiron.Client --import
& $godot --path src/OpenGridiron.Client -- --play --offense shotgun-verticals --defense base-43-cover2 --seed 7
```

Hold `Z`/LT before the snap. Expect `MIKE P17 · LB · PRO 5`, `BOX 7 · L 3 R 3 M 1`, five `PRO` brackets,
receiver badges such as `1 · #11 … · WR` over the eligible receivers, and `TGT STREAK` on the selected
receiver. Press `]` to cycle to the next offense selection; the route tags, branch ticks and badges must
follow the new committed play. Practice has no team roster, so the badge identity falls back to `P3 · WR`;
exhibition supplies the jersey and name. Press `Enter`/A; both overlays and the pre-snap receiver assignment
lines must disappear on the first live frame, leaving only the compact throw binding. For the run read use
`--offense shotgun-outside-zone --defense dime-cross-pressure`: expect `RUN LEFT · BLK 9 (RUN 6 / BACK 3)`,
`BOX 7 · RUN 4 · BACK 3` and nine `BLK` wedges. For the overloaded front use `--defense goal-line-bear`: expect
`BOX 9 · L 3 R 3 M 3`. In exhibition, the pre-snap audible bar rebuilds the same committed options, so
the art changes with the audible exactly as it does with a practice selection change. The headless
Capture the review scenarios with Godot's renderer at 1600?900 from the repository root.

```powershell
& $godot --path src/OpenGridiron.Client --resolution 1600x900 -- --presentation-review-capture "$env:TEMP/open-gridiron-presentation"
```

The capture also runs the offense-control review. It saves play-action and boot pre-snap and live poses,
the Bubble RPO read and all three human choices, the run-to-pass audible and rejected requests,
the committed hot route and protection read, and jet motion before and after an audible and strength flip.

At a human offense's pre-snap bar, press F or gamepad Y to focus adjustments. Use the arrows or D-pad to
move and Enter or A to apply. F or Y returns focus to the field. Hot-route and motion buttons identify the
receiver by jersey number. The motion button commits one validated lateral relocation. On an RPO, Space
or gamepad A requests the give after the snap. Receiver bindings request the pass while the QB holds the ball.

The caller frames use deterministic situation snapshots. Field frames use a seeded exhibition and
committed play calls, strength changes, audibles and snaps. The Empty Choice frames show all five
bindings for both devices. The gamepad frames inject input through the Exhibition controller.

`--exhibition-check` covers the attack-direction flip, the audible, a committed motion shift, balanced and
overloaded fronts and assignment-independent protection reads.

## M5 play-selection practice session

`--play` (or Practice from the main menu) opens an 11v11 practice session. Each play joins one offense fixture and one defense fixture
from the same versioned playbook, constructs a fresh `PlayDrill` runner, and starts at tick zero with
the pre-snap selection overlay. The overlay lists the practice selection and can be changed before the
snap; the authority still plans all 22 participants after the snap.

```powershell
dotnet build src/OpenGridiron.Client/OpenGridiron.Client.csproj -c Debug
$godot = 'C:/Program Files/Godot 4/Godot_v4.7.2-stable_mono_win64_console.exe'
& $godot --headless --path src/OpenGridiron.Client --import
& $godot --path src/OpenGridiron.Client -- --play
& $godot --path src/OpenGridiron.Client -- --play --auto-qb
& $godot --path src/OpenGridiron.Client -- --play --plays 3
& $godot --path src/OpenGridiron.Client -- --play --offense-pool shotgun-slants,shotgun-qb-draw --defense-pool cover1,cover2
& $godot --headless --path src/OpenGridiron.Client -- --play --practice-check
```

Default interactive practice starts with the familiar drills and then rotates through the built-in
scrimmage catalog. Exhibition includes **RPO**, **Misdirection**, **Blitz**, and **Sim Pressure** under
Concept. For an RPO, use the usual handoff input to give the ball, the receiver input to throw, or
quarterback movement to keep it. [Call list and design notes](../../docs/milestones/M6-playbook-expansion.md)

The exhibition setup screen has a **Difficulty** button that cycles Rookie, Pro, All-Pro and Legend. The
level applies only to the team the computer controls. It changes how well that coach reads coverages, plays
to roster matchups and adjusts to the game, and it shifts that team's decision and technique ratings. Speed,
strength, size and other physical ratings never change. Pro is the default, and a configuration without a
difficulty plays exactly like Pro. [Difficulty design and measurements](../../docs/milestones/M6-ai-difficulty-and-concepts.md)

Play `n` uses `offense[n % count]`, `defense[n % count]`, seed `base + n` and the coverage shell
declared by the defensive play, with a fixture-ID fallback (`cover1` → Man, `cover2` → Cover2, `cover3` → Cover3).
`--seed`, `--plays-root`, `--offense-pool`, `--defense-pool` and `--plays` match the CLI's intent.
`--offense` or `--defense` without a pool restricts that side to one selection for compatibility with
single-play launches; `--shell` without `--defense` restricts the defense pool to that shell's fixture.
`--plays N` (1–200) bounds the session. The default is unlimited. After the Nth whistle the session
shows a summary and waits for `R`, which starts a new session at play zero. `R` at any other time
constructs the next selected play at tick zero; the previous result stays on screen until the next
snap. Selection cycling before a snap overrides that play only; the following reset restores the
rotating default.

| Action | Keyboard | Controller |
|---|---|---|
| Change the offense selection | [ / ] | D-pad left/right |
| Change the defense selection | { / } | LB/RB |
| Snap the selected play | Enter | A |
| Move the quarterback, runner or defender relative to the camera | WASD or arrows | Left stick |
| Request sprint (burst while rested) | Shift | RT |
| Protect the ball while running; hold under a punt to signal a fair catch | X or Space | RB |
| Carrier juke left / right (controller moves: runner only) | J / L | Right stick flick left / right |
| Carrier spin | K | B |
| Carrier stiff-arm | I | Y |
| Carrier truck | U | Right stick flick up |
| Carrier hurdle (needs a run at it) | H | A |
| Carrier dive or reach | Y | X |
| Quarterback give-up slide | N | Right stick flick down |
| Strafe or backpedal while holding facing | Ctrl | L3 |
| Throw on offense or use the contextual defensive action | Space | A |
| Pump fake while the quarterback can still throw (exhibition) | G | D-pad up |
| Wrap or play the receiver on live defense | G | LB |
| Power tackle on live defense | H | RB |
| Cycle the human throw target | Q / E | D-pad down |
| Select a defender | Tab | D-pad up |
| Change sides in practice | O | |
| Next selected play / restart a completed session | R | Back |
| Cycle follow, overhead and ball cameras | C | X |
| Cycle Off, Film, Contact, Log and All pages | V | Y |
| Toggle rig and capsule fallbacks | B | B |
| Pause or resume | P | Start |
| Advance one tick while paused | . | R3 |

The pre-snap panel remains visible until the snap. The result panel derives only committed facts: the
quarterback decision trace and target from `IntelligenceSnapshot` and the passing diagnostics, the tick
count from the steps actually advanced, and outcome chips from ordered `SimulationEvent` kinds. Chips
include `[RELEASE]`, `[CATCH]`, `[INCOMPLETE]`, `[INTERCEPTION]`, `[SACK]`, `[RUN ENDED]`, `[PROTECTED]`,
`[BROKEN TACKLE]`, `[FUMBLE]`, `[RECOVERED]`, `[OUT OF BOUNDS]` and `[WHISTLE]`. A bare whistle with
no other outcome is reported as `REP ENDED`. The client never computes a catch, tackle, score or
possession change.

On manual pass plays, neutral input sets the quarterback's feet for the formation and concept.
Directional input steers immediately. Choose a receiver with Q/E and use the gold field marker to
find the selected target. Control follows an offensive receiver when the simulation commits possession.
On designed handoffs, neutral input runs the exchange by default. Sprint through the mesh to keep
the ball, or queue the handoff with Space or A. Protecting the ball trades sprint speed for security.
A human-controlled carrier accelerates faster when sprinting in the direction they are facing.

Ball-carrier moves are requests: the authority starts one only while the HUD-published `CarrierMove`
projection lists it as available, and resolves every outcome. Sprinting above jog speed drains stamina
(`STA` in the status line); below 20% the carrier is `TIRED`, loses the burst and runs at jog speed until
he recovers. A juke (cut) or spin keeps most of the carrier's speed and opens a short window in which one
tackle attempt from the front or side can miss; a stiff-arm or truck can break a side or frontal attempt.
Each costs stamina and has a cooldown. A move that meets a tackler from the wrong angle, too late or simply
loses the seeded contest is shown as `STUFFED`: the carrier loses balance and the tackle still resolves. A
dive lunges about two meters and the carrier is down where he lands, unless the ball crosses the goal line
first. The quarterback slide gives the quarterback up at once: he is down at the spot where the slide
begins and the whistle stops further contact. Controller moves (B/X/Y and right-stick flicks) apply only when the
carrier cannot throw a forward pass; in the pocket they stay receiver buttons and the pass-lead stick.
Keyboard J/K/L/I share keys with the pass-lead nudge, which is read only at a throw release. Each
move has several variants, picked from speed, distance and angle; the capsule fallback shows the lean and
the authoritative path. A hurdle needs a run of 4 m/s and can clear a low or fallen tackler; an upright one
usually catches the carrier in the air.
Tab or D-pad up selects a defender before the snap and during live defense in practice or exhibition.
The switch favors the runner's path or the projected catch point. A defender who gains possession
takes control for the return. In practice, press O to change sides. Use `--auto-qb` for film mode.
During a live kickoff or punt, the kick camera follows the committed ball and Tab or D-pad up cycles
control across the receiving coverage actors; move and contact inputs are submitted for the controlled
live actor. The client submits typed commands through `MatchRunner.Submit` and animates the committed results.

#### Exhibition pre-snap defense controls

When the human controls the defense, the exhibition pre-snap bar offers the timeout, the strength and
defender adjustments, and the #23 step controls besides waiting for the snap:

| Action | Control | Authority |
|---|---|---|
| Flip the strength call | `Strength: Flip` / `Strength: Auto` button, or `Y` / L3 | Validated `SetDefensiveStrength` for the human defense in `PreSnap`; the authority re-aligns the prepared play. |
| Select the next defender | `Defender: Next` button, or `Tab` / D-pad up | Client-side control selection over the authoritative defensive roster; no simulation state is written. |
| Nudge the selected defender | Arrow keys or a right-stick flick (`↑` press, `↓` drop, `←`/`→` lateral), or the `Step ↑/↓/←/→` buttons | The pending target is presentation-only until committed; the authority validates the destination. |
| Commit the nudge | `Enter` / A while a target is pending, or the `Commit` button | One validated `RepositionDefender` command with the selected play-local `PlayerId` and play-frame alignment. |

The strength button names the call the next press submits and refreshes from the committed
`ExhibitionSnapshot.DefensiveStrength`. The controller resolves the human defense with
`OtherTeam(snapshot.Possession)` and reads the play-local defensive team identity from the
authoritative roster, so the control works for either home or away defense. The chosen defender
carries into the snap.

The #23 step control reads the selected defender's committed play-frame alignment from
`ExhibitionSnapshot.ActivePlaySnapshot`. Each arrow press or right-stick flick moves a pending target
by one metre without writing state; `Enter`/A (or `Commit`) submits the existing validated
`RepositionDefender` command with `DefenderPlayerId` and `DefenderAlignmentMeters`. `Enter`/A still
snaps normally when no step is pending, so offensive and defensive pre-snap inputs are unchanged.
The pre-snap hint shows the committed alignment, the pending destination or the refusal reason.

- A refused step (neutral zone, offensive clearance, field bounds, 0.5–12 m displacement, wrong phase
  or a second shift) leaves the committed alignment and state hash untouched, clears the pending
  target and reports the reason in the hint and banner. The authority remains final; the client's
  validation mirror only explains the refusal.
- The pending target resets when the selected defender changes, when the prepared play is rebuilt
  (audible, motion, strength call, hot route, protection slide or new call) and at the snap.
- The one-shot rule is authoritative: after an accepted step the hint reports `STEP USED THIS SNAP`
  until the snap. A later audible, motion, strength call or new call returns the defender to the
  called alignment and the client reads that committed alignment; it never reopens the step or
  displays the abandoned override as if it survived.

Repeatable manual scenario:

```powershell
dotnet build src/OpenGridiron.Client/OpenGridiron.Client.csproj -c Debug
$godot = 'C:/Program Files/Godot 4/Godot_v4.7.2-stable_mono_win64_console.exe'
& $godot --headless --path src/OpenGridiron.Client --import
& $godot --path src/OpenGridiron.Client -- --exhibition --seed 42
```

1. At the coin toss choose `Kick` (or wait for a defensive series). On the first defensive
   `PreSnap`, confirm the pre-snap bar reads
   `STEP DEFENDER · P… · … m deep, … m lateral · Arrows/R-Stick nudge · Enter/A commit`, alongside
   `Defender: Next` and the strength button.
2. Press `Tab` or D-pad up. The hint's player id follows the newly selected defender and any pending
   target is cleared.
3. Press `→` (or flick the right stick right). The hint changes to `STEP PENDING` with the one-metre
   destination. Press `Enter`/A. The banner reads `DEFENDER STEPPED`, the committed defender is one
   metre wider, and the hint reads `STEP USED THIS SNAP`. Press `Enter`/A again with no pending
   target to confirm the normal snap still works.
4. On a fresh pre-snap, press `↑` repeatedly until the pending depth reaches the neutral zone and
   press `Enter`. The banner reads `REPOSITION REFUSED · A defender cannot align in or beyond the
   neutral zone.`; the defender's committed alignment is unchanged. A target within 0.9 m of an
   offensive player reports the same kind of refusal.
5. Step a defender, then press `Y`/L3 to flip the strength call. The committed defenders re-align to
   the new called strength and the hint remains `STEP USED THIS SNAP`; the abandoned step is not
   shown. Wait for the snap and the next pre-snap bar returns to `STEP DEFENDER`.
6. Repeat step 3 with the right stick and A to confirm the gamepad path reaches the same command.

`--exhibition-check` runs the production input handlers headless and prints
`OPENGRIDIRON_REPOSITION_KEYBOARD_OK`, `OPENGRIDIRON_REPOSITION_OFFSIDE_OK`,
`OPENGRIDIRON_REPOSITION_GAMEPAD_OK` and
`OPENGRIDIRON_EXHIBITION_REPOSITION_OK keyboard=committed gamepad=committed offside=refused reset=defender,play,snap`.
It verifies a selected defender, a committed keyboard nudge, a refused offside step with an unchanged
hash and alignment, the one-shot second-shift refusal, the strength-rebuild reset back to the called
alignment, the snap reset and the gamepad stick/A path.

#### Exhibition offense flip, packages and timeout

The human offense can mirror its selected scrimmage call once per call, and the play caller groups
plays by personnel package without removing any legal call from Formation or Concept:

| Action | Control | Authority |
|---|---|---|
| Flip the selected offense play | `FLIP (R/R3)` pre-snap button, `R`, or right-stick click | Validated `FlipOffensePlay`; accepted only with human offense, a selected play, before the snap, and once per call. The authority re-prepares the mirrored play. |
| Browse personnel packages | `Q`/`E` or LB/RB to the **Packages** tab; `Z`/`C` or LT/RT to choose a package | Offense packages use the conventional backs-tight-ends code (`11`, `12`, `21`, ...); defense packages use the DL-LB-DB label. Cards are filtered by the same phase/down legality predicate as suggestions. |
| Call a timeout | `Timeout (T)` caller button / `TO (T)` pre-snap button / `T` | `CallTimeout` through `ExhibitionTimeouts.IsAvailable`: a timeout must remain, the phase must be `BetweenPlays`, `PlaySelection` or `PreSnap`, and the down cannot be a kickoff or try. |
| Open settings | Pause menu via `Esc` / Start | Existing coach/settings entry point; no new authoritative setting is required by this work. |

`ExhibitionSnapshot.OffenseFlip` publishes the exact mirrored `CommittedPlay` the authority is
executing. The caller inspector, pre-snap play art, and `PlayView` options read that definition, so
displayed formations, routes and executed assignment rows cannot disagree. The committed definition
is also part of the state hash; a second, late, non-human, or malformed flip is rejected without
changing the selected play or the committed alignment. Favorites live in a session-scoped
`PlayCallerPreferences` store, so they survive a rebuilt caller, side switches, pause/settings visits
and a rematch; they are not written to disk.

Manual on-field substitutions are **not implemented**. The authority has a validated automatic
depth-chart substitution path (`DepthChartResolver`, fatigue/injury rotation) but no user command that
chooses a specific player swap, validates eligibility and uniqueness, or commits a new lineup. Adding
one would require a new roster/substitution contract, which this ticket does not invent. The caller
continues to display the authoritative automatic substitution reasons.

#### Defensive reps

Start with `--play --offense shotgun-slants --defense cover1 --seed 42`. Press O in practice to
defend against the scripted QB. Tab before the snap to choose a defender and press Enter to snap.

- As an edge defender, steer into the blocker and press Space or A for a bull rush. Use a short
  lateral input for a rip or a stronger lateral input for a speed shed. The leverage readout follows
  the committed block. Try the same counter immediately after engagement and after working to the
  open shoulder.
- As a corner or linebacker, move without sprint to maintain facing in coverage. Press Tab or D-pad
  up after release to transfer toward the catch point. Press Space or A as the ball arrives to attempt
  an interception. Press G or LB to stay in coverage and buffer a wrap once the receiver has the ball.
  Physical ball contests can produce deflections. A separate manual swat input requires a new typed
  ball action.
- Run `shotgun-inside-zone`, `shotgun-outside-zone` or `weak-i-counter` against `cover3`. Watch the
  tackle fill the interior gap, the linebacker scrape behind the front and the backside end hold contain.
  Near the carrier, use G or LB to wrap, H or RB for power, or Space or A while closing at sprint
  speed for a longer, riskier dive in full-field play.
- A fast, balanced runner has a better chance of breaking an open-field wrap from the side or behind.
  On a break the defender recoils and the runner can keep going. A wrap finish pairs the defender's
  shoulder and knee drive with the runner's brace and side landing. Visual momentum, grip, gravity
  and turf drag time the finish. The authoritative positions and rules still determine possession and the spot.

Run the seeded authority scenarios with
`dotnet test tests/OpenGridiron.Tests -c Release --filter FullyQualifiedName~BatchFiveDefenseScenarios --logger "console;verbosity=detailed"`.
Exact 11v11 play recordings use backend `m4-play-v7`. Record fresh tapes for this backend.
`--exhibition-check` exercises a live broken tackle with retained possession and a paired finish at the whistle.
Special teams are ordinary cards in the one play caller; there is no separate Go For It, Go For Two
or Kick/Punt step. On a try the offense grid leads with a `PAT` card (marked `COACH: GO FOR TWO`
when the chart advises two); any scrimmage card called on a try is a two-point attempt. On fourth
down the grid leads with `Punt` and, in range, `Field Goal` (the coach's pick is focused), followed
by the scrimmage plays. A kicked try still opens the two-card PAT defense menu (`field-goal-block` /
`field-goal-safe`). A human defense on fourth down sees Return Middle / Left / Right / Fair Catch
cards in its own grid; calling one also commits the safe kick-defense look, and calling a scrimmage
defense is a normal call. Against an AI kickoff or AI punt the receiving human gets a Kick Return /
Punt Return sheet of the same cards. The top-right return strip only remains for a human-vs-human
kick. The committed call reaches the authority and
the live kick executes it. Fakes and trick plays are still not executed by the authority because
there is no fake-kick mechanic, so the menus intentionally omit them; see
[Return calls (#37)](#return-calls-37).
The [Batch 5 offense scenarios](../../docs/milestones/batch-5-live-offense.md) include pocket,
exchange, catch and carrier checks.

### Kick aiming and timing (#38)

The human kick flow is three cues in one panel: an aim ruler, a power sweep and a timing sweep.
The header names the active profile (`KICKOFF · DEEP`, `PUNT · PLACEMENT`, `FIELD GOAL ·
PLACEMENT`, `EXTRA POINT · PLACEMENT`, `ONSIDE KICK · SQUIB`). The ruler maps the current aim
to the goalpost opening (or the landing lane for punts and kickoffs) and publishes the crossing
or landing consequence. The power row shows a noise-free expected carry from the committed
launch profile and compares it with the required distance. The timing row's green center is the
true strike; edge and off-center windows are wider-risk bands. Only the resulting `KickIntent`
is submitted, and the authoritative resolver still decides make, miss, block, return and spot.

| Action | Keyboard | Controller |
|---|---|---|
| Open the human kick meter | Select the kick in the special-teams/play caller | Same |
| Aim left or right | `A` / `D` or Left / Right arrows | Left stick |
| Lock power, then strike | `Space` or `Enter` (twice) | `A` (twice) |
| Cancel a field goal or punt | `Esc` | `B` |

Distance, weather and the goalpost geometry come from the committed snapshot and ruleset. The
expected carry is a read-only forecast: it uses the same launch profile, drag and gravity as the
resolver but omits seeded strike noise, rush, return and officiating. The current base publishes
`ExhibitionConfig.WeatherProfile` (default `clear`) but no wind vector and no wind force in
`KickingPhysics`. The meter therefore reports `WIND: CALM`
instead of inventing a direction. A future wind contract can replace that cue; until then there
is no directional wind to verify.

Repeatable manual scenario:

```powershell
dotnet build src/OpenGridiron.Client/OpenGridiron.Client.csproj -c Debug
$godot = 'C:/Program Files/Godot 4/Godot_v4.7.2-stable_mono_win64_console.exe'
& $godot --headless --path src/OpenGridiron.Client --import
& $godot --path src/OpenGridiron.Client -- --exhibition
```

1. Win or defer the coin toss until your team kicks off. The play caller offers `Kickoff` and,
   when trailing, `Onside Kick`.
2. Choose `Kickoff`. The meter must show `KICKOFF · DEEP`, the tee/landing-zone line and a
   calm-wind cue. Push the stick right and confirm the `AIM … RIGHT` label and the landing
   lane move right; push left and confirm both mirror. Confirm with `Space`/`A` to lock power,
   then confirm again on the green timing center. The committed ball must land where the
   authority says; the result banner reports the actual outcome.
3. For a placement kick, drive to a fourth down and choose `Field Goal`, or throw a touchdown
   and choose `Extra Point`. With the 4th-down card open, `Goal` shows the attempt distance.
   The meter must show `FIELD GOAL · PLACEMENT`, `… YD ATTEMPT`, the upright opening, the
   expected carry versus the required distance, and an off-target label when the aim or strike
   misses the center. A 32-yard attempt at high power should read as reaching; a 55-yard
   attempt at 70% power should read short. The authority's seeded make/miss remains final.
4. Press `Esc`/`B` on a field goal or punt and confirm the call returns to the play caller. The
   meter must never be visible while the coin-toss card or its banner is on screen.

`--exhibition-check` runs the same production meter headless. It verifies all five profiles,
keyboard versus gamepad timing equality, short versus long attempts, centered and off-center aim,
the calm-wind/no-wind-model cue, a seeded 45-yard make and miss through
`SpecialTeamsResolver`, the read-only 3D aim guide, expired-banner clearing, and that the meter
refuses to open over the coin toss. It prints
`OPENGRIDIRON_KICK_AIM_OK profiles=5 wind=calm timing=keyboard+pad distance=short-long aim=off-center seeded=make+miss coinToss=clear`.

### Return calls (#37)

The receiving human calls the return from a compact strip that sits beside the kicking team's
caller while a kick is still possible:

| Phase | Offered calls | Where |
|---|---|---|
| Kickoff PlaySelection or PreSnap, AI kicker | Middle, Left, Right | Kick Return sheet in the play caller |
| Fourth-down PlaySelection, human defense | Middle, Left, Right, Fair Catch | Return cards ahead of the defensive plays |
| AI punt look in PreSnap | Middle, Left, Right, Fair Catch | Punt Return sheet in the play caller |
| Human-vs-human kick | as above | Top-right return strip |

The strip sends `ExhibitionCommandKind.ReturnCall`; it never moves a player. The authority checks
the receiving team, human control, the kick phase, the fair-catch restriction and the one-call
limit before committing. The committed value is displayed (`CALLED: LEFT`) and the live kick
publishes the same value on `KickLive.ReturnCall`. Middle/Left/Right bias the returner's lane,
later cuts and the receiving blockers' leverage; coverage can still force a different cut, so the
call is not a scripted result. Fair Catch ends an in-flight punt at the catch with the existing
receiving spot. A punt that grounds is not a fair catch. An onside kick has no return, so a
kickoff call is not executed if the kicking team declares an onside. The call stays out of the
ordinary scrimmage caller and is expired by a scrimmage snap.

Manual check:

1. Start a human-vs-human short game and choose to receive the kickoff. The return strip appears
   with Middle / Left / Right and no Fair Catch. Press Left and confirm `CALLED: LEFT`; the other
   controls disable.
2. Kick off. Once the kick is live, the returner's initial lane and the blocking leverage follow
   the called side; the result banner still reports the authoritative outcome.
3. On a fourth down, open the punt look. The strip adds Fair Catch. Call it, punt, and confirm the
   whistle is a fair catch at the catch spot rather than a return.
4. Confirm the strip is absent from the normal first/second/third-down scrimmage caller and after
   the kick.

`--exhibition-check` covers the same production strip and authority: it presses Left on a kickoff,
asserts the displayed call equals `KickLive.ReturnCall`, verifies Fair Catch only appears for the
punt look, and verifies the strip is hidden in the scrimmage caller. It prints
`OPENGRIDIRON_RETURN_CALLS_OK kickoff=Left displayed=executed puntFairCatch=True scrimmageHidden=True`.

**Known gap.** Fakes, fake punts/field goals, trick returns and surprise onside kicks are not
implemented. The authority starts a live kick from `KickIntent` and a scrimmage play from `Snap`;
it has no fake-kick mechanic, typed command or ruling. The menus omit those calls rather than
inventing an unavailable option.

#### Situational suggestions manual scenario (Issue #9)

Launch a short game with a fixed seed and the human controlling the away team:

```powershell
$godot = 'C:/Program Files/Godot 4/Godot_v4.7.2-stable_mono_win64_console.exe'
& $godot --path src/OpenGridiron.Client -- --exhibition --seed 42 --home-control ai --away-control human
```

1. Choose to receive, open the offensive Suggestions tab, and confirm the first card names the
   current situation (for example `3RD & 1 · QB SNEAK`). The inspector repeats the `★` rationale.
   Move focus with the D-pad/arrows and press A to call the focused suggestion immediately.
2. Run on first down and throw a short pass on second down to force a fourth down. The fourth-down
   grid leads with Punt and Field Goal cards (the coach's pick is focused, with a
   distance/field-position explanation in the inspector), followed by the scrimmage plays. Call a
   scrimmage play to go for it.
3. Reach the two-minute warning of the second quarter with a lead. The Suggestions grid leads with
   a run whose inspector reads `Q2 ... · RUN OUT THE HALF`.
4. Take a lead into the fourth quarter with under five minutes left. The offense Suggestions grid
   leads with a run labelled `Q4 ... · +N · BURN CLOCK`; on defense the grid leads with
   `cover4-prevent` labelled `Q4 ... · +N · PREVENT DEEP`.
5. After a fourth-quarter touchdown, the try menu marks the chart pick (for example
   `COACH PICK · Q4 2:00 · -2 · GO FOR TWO`); press A to select the focused conversion.
6. Re-run `--exhibition-check` for the deterministic version: it asserts these situations and
   rationale strings, filters every suggestion with `IsSuggestionLegal`, verifies the authority
   accepts a suggested scrimmage play and rejects a direct punt intent in PlaySelection, and
   verifies gamepad A activates the focused suggestion.

`--play --practice-check` runs three consecutive plays through the real authority with the default
pools. It selects a pass concept on play zero, cycles the pre-snap offense to a run concept for play
one, and returns to the rotating default for play two. It verifies each rep ends or reaches the
700-tick bound, the offense and defense selection indices follow the rotating defaults and seeds, every
snapshot publishes 22 assignments and contact rows, and the result HUD text carries the committed
decision, target, tick count and chips. It also submits a QB movement and pass command, asserts the
unbound defender is rejected, presents the final result through the production view, and checks
`R` advances to the next pre-snap play. The marker is
`OPENGRIDIRON_PRACTICE_SESSION_OK plays=3 ended=<n> selection=<offense pool count>`; `selection` is the
number of offense plays offered by the pre-snap selection (5 with the default pool).

## Home-field pressure cue (Issue #24)

The exhibition HUD shows an original, text-only **ROAD CROWD · SILENT COUNT** cue on the top right
during a pressured visiting pre-snap. It is computed from the committed `ExhibitionSnapshot` by the
same `HomeFieldPressureEvaluator` the authority uses; it never reads audio and never changes a play.
The cue is hidden for a home possession, a neutral-site game, a kickoff, a try, a calm first-half
possession and every non-pre-snap phase.

The authoritative effect is a single fixed **silent-count play-clock cost** charged when the visiting
offense enters `PreSnap`. The cost is bounded by heat:

| Context | Heat | Play-clock cost |
|---|---|---|
| Visiting offense, Q3 or later, blowout, early down | 1 | 0.1 s |
| Plus a one-score game (8 points or fewer) or a third/fourth down | 2 | 0.2 s |
| Plus a third/fourth down of 7+ yards, capped at maximum heat | 3 | 0.4 s |

No random stream is used. The cost is applied once per scrimmage pre-snap, is part of the committed
snapshot and state hash, and is not re-charged by an audible or a defensive strength flip. It applies
to the visiting offense only; a home offense and a neutral-site game pay nothing. Audio is
presentation only: the simulation outcome and the cue are identical with audio disabled.

Players can respond by breaking the huddle earlier, spending the visible play clock deliberately,
using no-huddle or a timeout to reset communication, and avoiding third-and-long. There is no
difficulty slider and no hidden penalty beyond the displayed fixed cost. `--exhibition-check` prints
`OPENGRIDIRON_HOME_FIELD_PRESSURE_CHECK_OK road=True home=False neutral=False calm=False cadence=0.4s
audio=off` after checking the road cue, the home/neutral absence and the calm-road absence through the
real HUD in a headless, audio-disabled process.

## M2 passing drill

Build and import before launching. The passing drill uses the frozen
`PassingDrill.Create(PassingOptions?)`, `RouteFor` and `RouteWaypoints` authority API and
renders only committed `MatchSnapshot.Passing` facts.

```powershell
dotnet build OpenGridiron.sln -c Debug
$godot = 'C:/Program Files/Godot 4/Godot_v4.7.2-stable_mono_win64_console.exe'
& $godot --headless --path src/OpenGridiron.Client --import
& $godot --path src/OpenGridiron.Client -- --passing
& $godot --headless --path src/OpenGridiron.Client -- --passing-check
& $godot --path src/OpenGridiron.Client -- --passing --seed 42 --route curl --snap under-center --players 5
```

| Action | Keyboard | Controller |
|---|---|---|
| Snap when ready, throw to the selected receiver when holding | Space | A |
| Select receivers 3–7 (slots 1–5) | 1–5 or Q/E | D-pad left/right |
| Cycle pass style Touch, Bullet, Lob | F | Y |
| Adjust placement offset (4 m bound) | I/J/K/L | Right stick |
| Clear placement | N | |
| Cycle the primary route and rebuild tick zero | T | D-pad up |
| Toggle shotgun/under-center and rebuild tick zero | G | D-pad down |
| Reset the passing drill | R | Back |
| Cycle follow, overhead and ball cameras | C | X |
| Cycle off, route, ball, reach and all debug overlays | V | R3 |
| Toggle rig and capsule fallbacks | B | B |
| Pause or resume | P | Start |
| Advance one tick while paused | Period | RB |
| Move the QB relative to the camera | WASD or arrows | Left stick |
| Request sprint | Shift | LB |
| Strafe or backpedal while holding facing | Ctrl | L3 |

The drill binds controller 1 to player 1, the QB, exactly as the authority contract
specifies. Receivers are player 3 through at most player 7. No receiver is bound to
human input and no defender is active. Placement is a field-relative offset submitted
as `BallIntent.PlacementMeters`; style is submitted as `BallIntent.Style`. The HUD shows
the committed phase, owner, style, placement, selected route, camera/debug mode,
rejection or queued-action message, and the latest pass diagnostics, including the
optional scheduled transition tick. Debug groups draw every receiver's reach envelope,
all route polylines mirrored by the receiver's lateral alignment, the committed ball
trail, and the authority's predicted landing and flight line. The client never computes
a catch, tackle, score or possession change.

`--passing-check` drives the real authority through a default snap and pass, verifies
malformed command rejection and immutable snapshots, compares two identical transcripts
tick by tick, validates route/waypoint and lateral-mirror APIs, and checks the ADR-019
ball quaternion, GLB local +Z correction, camera/debug/receiver/style/placement controls,
actor poses, animation track binding and fallbacks. It requires an integrated
`PassingDrill` and the rest of the M2 authority; the client itself adds no second
authority or placeholder outcomes. Add `--require-rig` to require an imported player rig,
or `--require-m2-assets` to require both the M2 actions rig and football GLB.

Animation selection is event driven. `SnapStarted` and `PassPreparing` use the
authority's `PassingSnapshot.ScheduledTransitionTick` to scale `ReceiveSnap` and `Throw`
so their secure/release poses land on the committed transition. `CatchOpportunity`
seeks `CatchRun`, `CatchHigh` or `CatchLow` to the authored catch-contact frame. The
client never starts or resolves a catch from wall clock or its own prediction.

## M2 asset staging and fallbacks

The build stages `content/assets/export/m2/football.glb` to
`res://assets/m2/football.glb` and `content/assets/export/m2/player-actions.glb` to
`res://assets/m2/player-actions.glb` when those canonical exports exist. Run Godot's
import step after building. The M2 actions rig is preferred when it provides the same
`PracticeHumanoid` skeleton names and the `ReceiveSnap`, `Throw` and `CatchRun` clips;
the optional `PreSnap`, `Dropback`, `Carry`, `CatchHigh` and `CatchLow` clips are used
when available. The shipped action library has eight action clips but no locomotion
clips, so the client copies the staged M1 `Idle`, `Walk`, `Jog`, `Run`, `Sprint`,
`StrafeLeft`, `StrafeRight`, `Backpedal`, `Brake` and cut clips into the M2 player's
default animation library when their track paths resolve on the shared rig. If the M2
rig is absent or invalid, the client falls back to the staged M1 `player.glb` and its
locomotion clips, then to capsules. The football GLB is rendered from authoritative
position and quaternion; if it is absent, an original procedural ball is shown. The
canonical ball asset has its origin at the geometric center and its long axis on local
+Z; the client applies the ADR-019 proper basis change and a local +Z to simulation +X
correction. Staged assets, import metadata and caches stay local and ignored.


The field dimensions follow ADR-019. Five-yard lines and professional inbounds hashes at intervening one-yard intervals use the [field markings reference](https://operations.nfl.com/the-rules/nfl-rulebook). The scene uses procedural meshes and local materials.

## Exhibition after the whistle

Scrimmage players finish their stride, rise from tackles, and start moving toward their next setup.
On a touchdown, a moving receiver continues the stride into the end zone and nearby teammates can
join the scorer. A tackled scorer rises before celebrating. Players far from a long score peel off
toward the next setup. Dead passes continue visually from the ruled point and bounce on the turf.
Press Enter, Space, or gamepad A to skip the sequence. The exhibition's authoritative rules still
award points, set the spot, and choose the next phase.

The standalone `--after-play-check` runs the same check as the exhibition suite. It samples
incomplete-pass, tackle, and touchdown motion at 60 Hz and drives a seeded exhibition through a
scoring catch, a pass that leaves the field in the air, get-ups, huddle handoff, and input skips.

Both also run the limb check, which `--limb-check` runs on its own and reports as
`OPENGRIDIRON_LIMB_ANATOMY_OK`. It samples every clip on the production rig at 30 Hz, including the
borrowed locomotion and passing clips and the turnover celebration built at load. No elbow or knee may
bend backward or leave its hinge plane by more than the M1 locomotion baseline. No elbow may point more
than 120 degrees from its zero-roll direction, and no knee more than 50 degrees. It also drives the
two-bone solve with poles along all six axes, including poles that point the joint the wrong way.
The solve must reach the target, bend in the limb's own hinge plane and keep an animated forearm twist.

### Between plays: ball relay, early play call and spacing

After the whistle the ball is not floated to the spot. The official nearest the dead ball (usually the umpire)
moves in for it: a carrier tosses it to him once he is up and close, and a loose ball is picked up once it stops
bouncing. As soon as the play-call screen opens nobody waits for that walk-in: the official appears a step from the
spot with the ball and sets it down (0.45 s). This relay (`BallSpotRelay`) runs on its own clock and never paces the
players, and nothing waits for it.

With a human playing, the play caller opens as soon as the play is over. It does not wait for the after-play to
settle or for the huddle to form. A play called before the huddle forms hurries the unit in, breaks together and
jogs to the line, easing off over the last stretch. A player too far out to make the huddle goes straight to his
spot, and each player takes his stance as soon as he is on his mark.

The break to the line is fast-forwarded when a human called the play: it plays back 1.8 to 3 times faster (aiming
at about 2 s on screen), and the authority ticks up to 8 times real time meanwhile, so the play clock (and a running
game clock) drains as if the unit had taken the usual time to get set. The fast-forward stops with 10 s on the play
clock, and is off in hurry-up. Against an AI offense the clock can only run on through what is left of the AI's
2 s ready window (the AI snaps 2 s into PreSnap), so it drains about 2 s and the AI snaps as its unit sets. An
AI-only game keeps the unhurried break and frozen clock.

`CrowdSpacing` keeps bodies apart during the walk-off, gather and break:
- Walkers veer around each other ahead of time and around players standing still.
- A new overlap is stepped out of over a few frames. Bodies already tangled at the whistle are never shoved apart.
- Every offset eases out so each mark is still reached exactly.

None of this writes gameplay state.

The standalone `--presnap-check` runs the same check as the exhibition suite. It checks the relay (toss, loose ball,
and appearing at the spot when the caller opens), crowd spacing on crossing paths, and the hurried break's speed
ramp. It then frames a seeded human-defense-vs-AI exhibition and checks:
- The caller opens before the huddle forms.
- The official appears with the ball once the call is up and sets it within 0.6 s.
- The play clock keeps running through the break, and the AI never snaps before its unit is set.
- Bodies keep apart.
- Neither roots (measured on the break's own timeline) nor the ball jump, apart from the appear frame.

A human-offense exhibition then checks that the break plays back at least 1.8 times faster, finishes within 3.5 s,
drains the play clock at least three times faster than real time, and leaves at least 10 s for the human to snap.
It prints `OPENGRIDIRON_PRESNAP_FASTFORWARD_OK`.

The controlled player's ring carries a stamina arc (`StaminaRing`): full and green when fresh, shrinking from both
ends toward the back and turning gold at 60% and red at 28%. Only the selected player shows it; the old bottom-left
player card is gone. The compact pre-snap card at the bottom right shows the call, the controls hint, audible and
adjustment chips that wrap, and Flip / Timeout / Snap.

## Special-teams presentation

Before a kick the waiting unit stands on the authority's own alignment
(`ExhibitionMatch.PreviewLiveKickAlignment`), so going live does not pop players into new spots; the
seeded stance jitter eases out over 0.4 s, and a changed call at the same spot walks the unit over.
The kicker's strike is a presentation-only IK layer (`ExhibitionKickLeg`): the plant foot sets beside
the ball, the kicking foot meets the committed ball at the launch tick, and the torso stays upright.
The place-kick ball stands point-down under the holder's finger with the laces out, and the punter
drops the ball onto his foot. `--special-teams-check` runs these checks on their own (the exhibition
suite runs them too); `--review-final-capture <dir> --group 6` saves close-ups of the kicker, holder
and returner from an AI-vs-AI game. A live returner carries the kick ball in the same skeletal
high-and-tight tuck as a scrimmage carrier; `--review-final-capture <dir> --group 7` frames returns and
scrimmage carries from the carrying side.

## M1 rig staging and check

The client build stages `content/assets/export/m1/player.glb` into
`res://assets/m1/player.glb` when the canonical export exists. Run Godot's import
step after building to register the staged scene. Staged files, import metadata
and caches are generated locally. The controlled player uses the rig when the
import provides a skeleton and the Idle, Walk, Jog, Sprint and Brake clips. The capsule
is available with B and is selected automatically when the rig is unavailable.
Visual clips crossfade and scale playback from committed motion. The authored
ground-root stays in place and the snapshot drives the outer player transform.

`--m1-check` compares 1,680 direct runner commits to the same sprint, release,
strafe, backpedal, cut and boundary inputs at simulated 30, 60 and 120 render
frames per second. It checks snapshots, ordered events, applied commands,
checkpoint hashes and interpolated transforms. Add `--require-rig` to this check
after staging and importing the canonical GLB to require the rig and exercise the
model toggle at those frame rates. `--practice-check` still selects the M0 backend
and its original fixture metadata and checkpoint bytes.

## M0-09 content parity

From the repository root, run `./scripts/test-foundation.ps1` in PowerShell. It records
and verifies the authored 22-player base pack in the CLI and compares all four canonical
checkpoints against the actual Godot practice driver. The pack directory must be readable
by the engine. Pass an absolute path to start the same authored roster interactively:

```powershell
$pack = (Resolve-Path content/base).Path
& $godot --path src/OpenGridiron.Client -- --content $pack
& $godot --headless --path src/OpenGridiron.Client -- --practice-check --content $pack
```

The optional pack uses the current drill rules, two teams and up to 22 players. The
automated parity check expects the base pack’s reference field and 22-player roster.
Reset keeps the validated pack and reconstructs its tick-zero state.

## Synthetic parity fixture

`--practice-check` runs the same `PracticeDriver` and `PracticeController` as the client. It compares six half-step frames and one three-step catch-up frame to three direct `MatchRunner.AdvanceOneTick` calls. The check compares all 22 players' complete snapshots, ordered events and applied commands at each commit, then compares final canonical checkpoint hashes. The split-frame path also attempts a nonfinite move and a move targeting player 2 at tick 2. Both attempts are rejected and the controller can still use sequence 2 at tick 3. The check presents the split-frame snapshots through the production pose adapter and requires a final `OPENGRIDIRON_PRACTICE_CHECK_OK` marker.

Use `MatchRunner.CreateDrill(metadata, 22)` to reproduce the roster from the kernel. Use match ID 17, Contracts and configuration schema 1, `SimulationConfiguration.Default` (60 Hz, 100 yd between goals, 10 yd end zones, 160/3 yd width), and seeds `(Outcomes: 11, Intelligence: 13, WorldGeneration: 42)`. Use a content SHA-256 of 64 zeroes, rules `m0-04-movement-v1`, backend `m0-04-drill-v1`, build `m0-06-practice-fixture-v1`, environment `m0-06-parity-fixture`, and PRNG `splitmix64-v1`. Build, environment and content identifiers are stable fixture labels.

| Tick | Accepted commands for player/controller 1 | Ordered events |
|---|---|---|
| 1 | Sequence 1, `MoveIntent(1, 0, false)` | `MovementIntentApplied`, ordinal 0, player 1 |
| 2 | None | None |
| 3 | Sequence 2, `MoveIntent(0, 1, false)` | `MovementIntentApplied`, ordinal 0, player 1 |

Submit each command for its intended tick immediately before advancing. The following values were produced on Windows x64 with .NET 10 and Godot 4.7.2 .NET. Whole checkpoint hashes require identical full metadata. If the CLI uses its own metadata identity, compare player values and ordered events directly, or hash the OGK1 bytes from offset 36 through the end and compare event lists separately. That slice starts at the committed tick and includes random state and the complete ordered roster records. Compare with the same kernel build, runtime and architecture.

| Tick | Whole checkpoint SHA-256 | OGK1 payload SHA-256 |
|---|---|---|
| 0 | `7bbe1ea447d0d6bd15b0e1b15677ef31762166534442947eb917a326850212bd` | `22688c04ad5297064cd6489737291eb83ac6ddda0ecc5ffa0f5ddc79b461caa9` |
| 1 | `92c540625df8a9f4bd10abbfd46faaa4e46224dd34d12c89e124050c625b5773` | `18f04a8eb2758d918f570c815533379582aae6fc46b511d13b7ae33f37ff9314` |
| 2 | `46ea16fdcf1cd33812a5734c4046f8a304368b722827c720850589108406059c` | `b65aff886f2d036ae1f983e6803b35d15d47f2bb2e294f9ee590c1e970c4a29f` |
| 3 | `10315604866f75d45d8b892ab56bd847c124ef3affef636f937bd7858a90c14f` | `8c05183bdfe92f51e3897ff614f08a7bcf1111f3e7ae914da153b1234f1e2c1e` |

## M0-A import staging

The artist may import calibration exports only in a disposable, self-contained Godot project outside the OpenGridiron worktree. Create a blank project with its own `project.godot`, copy the exported GLB and its relative dependencies into that project's `res://calibration/`, and let the pinned Godot editor import the copy. Instance the imported scene at identity scale and rotation. Measure the one-meter object, ground origin, local +Z front, and local +X left at one Godot unit per meter. Record the versions, source export path, import settings, measurements and screenshots in M0-A evidence. Keep all temporary imports, scene files and caches in that disposable project. Leave the OpenGridiron client and its working tree untouched during the import. The client owner can review the evidence with the artist for M0-09.

The special-teams check also drives a live field goal through the exhibition controller. It checks
that the good cue appears while the ball is above the bar, points publish on the next authority
tick, and the drawn ball keeps moving through turf contact and a rebound before the next setup.

### Officials

The exhibition crew uses the shared M1 player skeleton and locomotion clips. Black trousers,
striped jerseys, caps and penalty flags distinguish the officials from players. The lead
referee wears a white cap. The client keeps the cue and placement driven by committed match
snapshots and uses capsules if the staged player rig is unavailable. The uniform reuses the
[m1.practice-player asset and attribution](../../LICENSES/PROVENANCE.md#repository-assets).

Run `--officials-check` in headless Godot to check skinned steps, hand signals, capsule fallback,
camera clearance and matching authority hashes with and without the crew.
