# ADR-022 · Live kickoff, punt and place-kick phases

**Status:** Proposed for founder review under issue #56; onside kick extension under issue #44; receiving return calls under issue #37.

## Decision

Kickoff and punt keep the existing pre-snap presentation, then become authoritative live phases at the kickoff kick or the punt snap. A new `LiveKickPlay` owns the 22 actors, the ballistic ball, special-teams AI and the whistle for both phases. It advances on the fixed 60 Hz exhibition tick with an explicit seeded random stream and publishes one immutable `KickLiveSnapshot` per tick.

`KickLiveSnapshot` carries a `MatchSnapshot` of the 22 independently moving players, a `KickBallSnapshot` (position, velocity, in flight, carrier), the live phase, elapsed ticks and the current controlled player. `ExhibitionSnapshot.KickLive` publishes it. User input routes through `ExhibitionMatch.SubmitPlayer` to the controlled actor with the existing `CommandEnvelope`; every other actor is AI-controlled.

On a standard kickoff, the 2025 formation puts the coverage unit at the receiving 40 and the ten setup players between the receiving 35 and 30. Those units hold until the first legal touch or ground contact in the landing zone. Coverage releases through assigned lanes and closes on leverage. Blockers pick distinct opponents on release and meet them from the front or side. Contact can change both players' forward speed, and either defender leverage or separation can end a block. The returner weighs projected arrival angles and active blocks before cutting. Engagements and tackle diagnostics use the existing `MatchSnapshot.Contact` projection, so kick-specific animation never has to infer who hit whom. [2025 Official Playing Rules, Rule 6](https://media.nfl.com/content/dam/communications/Official%20Playing%20Rules/2025%20Official%20Playing%20Rules.pdf)

The presentation consumes these snapshots. Before the kick or snap it may show the existing formation, ball and camera. Once `KickLive` is non-null, `PlayView` renders the committed players and the kick presentation must not position actors from a scripted return path. The kick camera still consumes ball and landing cues.

At the whistle `LiveKickPlay` produces the existing `KickOutcomeSnapshot`. `ExhibitionMatch` rules it through the existing `RuleKick` path, so spots, touchbacks, scoring, penalties and clock behavior keep one owner.

## Alternatives and consequences

Keeping the pre-resolved `KickoffSequence` playback is rejected because no player decision affects the return and the visible line merge is a direct consequence. Fixing only the actor offsets would leave the outcome scripted. Reusing the scrimmage `PlayRuntime` wholesale is rejected for this slice because kick flight, catch windows and punt protection are different enough to need a dedicated runtime; the movement, snapshot and intent contracts stay shared.

On returns, coverage preserves its lanes before closing on a projected intercept. Defenders who are passed can rejoin pursuit, and tackle reach includes distance a closing defender can gain in one simulation tick. The punter takes a short downfield follow-through before joining coverage.

The live phase adds per-tick AI and snapshot allocation. The runtime must stay deterministic, sorted and allocation-bounded on the hot path. [The committed kick tape](../../tests/OpenGridiron.Tests/Kicking/Fixtures/live-kick-v1.json) replays three return directions and a punt fair catch from recorded inputs and checks the final snapshot and ruling. The tick-by-tick test also compares two runs at full float precision. This fixture is separate from the existing scrimmage replay format.

The kickoff unit uses one deep returner. An untouched kick into the end zone is treated as a touchback; the alpha has no explicit kneel or end-zone return on a kick. Laterals remain outside this slice.

### Onside kicks (issue #44)

A declared onside kick is a live play from the strike. The kicking unit puts the kicker and ten hands players behind the ball: six hands on the aim side and four escorts on the other side, all lined up just behind the tee. The receiving hands unit aligns at 10.5 and 13 yards with a deep returner at 27 yards. The exhibition admits an onside declaration only for the kicking team and only while it is trailing; a surprise onside while tied or leading is deferred policy rather than a rulebook restriction.

The ball must travel ten yards before the kicking team may touch it. The receiving team may field it anywhere, and any receiving touch makes a later kicking recovery legal. A 0.3–0.55 s receiving read delay, escort blocks and a seeded low bounce decide the contest. The bounce loses most of its forward speed, skips laterally and, after the restraining line, may kick back toward the kicking team. A fast line drive is harder to field cleanly; a receiving hands player who reaches it first can muff it, leaving the ball live for either team. The first clean recovery ends the kick and fixes possession once: the receiving team takes over on a receiving recovery, while the kicking team retains possession on a legal kicking recovery. The onside recovery is not returned in this slice.

The first illegal early touch by the kicking team is not a recovery: the receiving team is awarded the ball at the touch spot. The alternate five-yard penalty and re-kick option is deferred; the spot award is the deterministic choice. An untouched ball that crosses the receiving goal plane is a touchback, an untouched ball out of bounds is an out-of-bounds kick, and an untouched ball that comes to rest short is receiving possession at that spot. The game clock does not run during the onside flight; the next series starts normally. `LiveKickPlay.Onside.cs` owns the alignment, bounce, muff and adjudication, and all draws come from the kick's committed seeded stream.

### Return calls (issue #37)

The human receiving team commits one return direction before a kick through
`ExhibitionCommandKind.ReturnCall`. A kickoff accepts Middle, Left and Right in PlaySelection or
PreSnap; a fourth-down PlaySelection or PreSnap punt window adds Fair Catch. The
authority rejects the wrong team, an AI receiver, a non-kick phase, a kickoff fair catch and a
second call for the same kick before mutating state. The accepted value is stored until the kick
starts and passed as `KickLiveStart.ReturnCall`; the committed call is published on
`ExhibitionSnapshot.ReturnCall` and `KickLiveSnapshot.ReturnCall`. A scrimmage snap expires an
unexecuted call, and an audible or pre-snap adjustment preserves the call across its rebuild.
Because a kickoff moves straight to PreSnap, an AI kicking team waits up to five seconds (still
bounded by the play clock) for a human receiver's call before kicking; a committed call restores the
normal two-second ready interval. The wait reads only committed match state and tick counts.

In human-vs-human, a punt or field goal chosen in PlaySelection is still carried to the authority as a
placeholder scrimmage call, so the client never shows the receiving team the scrimmage defense caller
for it. A punt submits a neutral defense call (live punts ignore it) and leaves the return strip; a
field goal shows Block/Safe cards that submit a scrimmage call whose rusher count maps to the same
place-kick look under `SpecialTeamsResolver.PlaceKickDefense` (five or more rushers = block unit). No
contract change is involved.

`LiveKickPlay` turns the call into a deterministic lane preference at the first fielding, a later
cut weight and receiving-blocker leverage. It does not replace the AI path with a script: open
coverage can still force a cut or a different finish. The kickoff and punt units keep their own
lane geometry. An onside kick has no return, so a pre-kick return call is not passed to it. A punt
fair catch uses the existing in-flight catch path and `RuleKick` spot, so the whistle ends at the
catch with the receiving team in possession; a punt that first grounds is not a fair catch. Fakes and trick plays are out of this slice because the authority has no
fake-kick mechanic, typed command or ruling; the presentation omits them rather than inventing an
unavailable call.

### Field goals and extra points (issues #42 and #43)

Field goals and kicked tries use the same `LiveKickPlay` and `KickLiveSnapshot`. The live phase starts at the snap: the ball reaches the holder seven yards behind the line at tick 20, is down at tick 30 and is struck at tick 78, a 1.3 s operation. The kicking unit is a snapper, six interior linemen, two wings, a holder and the depth-chart kicker. The defense aligns and executes a place-kick look chosen from its selected call: a pressure call with five or more rushers, or no call, runs the bundled `field-goal-block` play; a coverage call runs `field-goal-safe`, which rushes five, keeps edge and flat contain and a deep returner. A defensive call made during a kicked try is kept for the kick instead of being discarded with the scrimmage alignment. `Rush` slots attack a point two meters in front of the hold, other slots hold their landmark, and a deep middle defender (eight meters or more) becomes the returner on a field goal. The kicking unit has one protection scheme; a human on the kicking side steers a protector, never the holder or kicker. The protection sets a firm base, so ordinary kicks are rarely blocked.

The launch, ball physics and goalpost geometry come from the aggregate resolver (`KickingPhysics.LaunchPlaceKick`, `StepBall`, `DeflectOffPost` and `GoalpostGeometry`), so make rates and doinks are unchanged. A defender blocks the kick when the ball passes within arm's length while lower than the defender's reach: 2.30 m standing, plus up to 0.80 m during a 34-tick jump that peaks halfway. The human rusher triggers the jump with the existing tackle input; while engaged, the same input is a shed attempt. A jump commits the rusher and slows them, so a block needs timing near the kicker's plant.

A made field goal or extra point becomes dead on the same tick that the swept ball legally crosses the goalpost plane. The terminal ball pose is the crossing point and the game clock stops there. The result retains landing and hang-time telemetry from a bounded forecast of the unimpeded flight, independent of the whistle. The client displays the good cue at the crossing, updates the points on the following ruling tick, and continues the ball's descent and first bounce during the result shot.

A blocked field goal stays live and either team may recover it; the defense can advance it, and a scoop returned into the end zone is a touchdown. The outcome stays `Blocked` with its return yards and spot. A short miss that the defense fields in the field of play is a `Returned` kick spotted at the end of the return. Every other unsuccessful field goal is dead and goes to the defense at the spot of the kick or its own 20, whichever is farther from its goal, including misses that end in or beyond the end zone. A blocked, missed or fielded try is dead at once; defensive try returns are not modeled. The game clock runs from the snap on a field goal and never runs on a try. `KickLiveSnapshot.Kind`, an additive contract member, tells the presentation which kick it is showing.

No renderer, animation or IK state may write the ball, catch, tackle or spot. The capsule fallback remains functional.
