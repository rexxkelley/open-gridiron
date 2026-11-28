# ADR-022 · Live kickoff, punt and place-kick phases

**Status:** Proposed for founder review under issue #56.

## Decision

Kickoff and punt keep the existing pre-snap presentation, then become authoritative live phases at the kickoff kick or the punt snap. A new `LiveKickPlay` owns the 22 actors, the ballistic ball, special-teams AI and the whistle for both phases. It advances on the fixed 60 Hz exhibition tick with an explicit seeded random stream and publishes one immutable `KickLiveSnapshot` per tick.

`KickLiveSnapshot` carries a `MatchSnapshot` of the 22 independently moving players, a `KickBallSnapshot` (position, velocity, in flight, carrier), the live phase, elapsed ticks and the current controlled player. `ExhibitionSnapshot.KickLive` publishes it. User input routes through `ExhibitionMatch.SubmitPlayer` to the controlled actor with the existing `CommandEnvelope`; every other actor is AI-controlled.

On a standard kickoff, the 2025 formation puts the coverage unit at the receiving 40 and the ten setup players between the receiving 35 and 30. Those units hold until the first legal touch or ground contact in the landing zone. Coverage releases through assigned lanes and closes on leverage. Blockers pick distinct opponents on release and meet them from the front or side. Contact can change both players' forward speed, and either defender leverage or separation can end a block. The returner weighs projected arrival angles and active blocks before cutting. Engagements and tackle diagnostics use the existing `MatchSnapshot.Contact` projection, so kick-specific animation never has to infer who hit whom. [2025 Official Playing Rules, Rule 6](https://media.nfl.com/content/dam/communications/Official%20Playing%20Rules/2025%20Official%20Playing%20Rules.pdf)

The presentation consumes these snapshots. Before the kick or snap it may show the existing formation, ball and camera. Once `KickLive` is non-null, `PlayView` renders the committed players and the kick presentation must not position actors from a scripted return path. The kick camera still consumes ball and landing cues.

At the whistle `LiveKickPlay` produces the existing `KickOutcomeSnapshot`. `ExhibitionMatch` rules it through the existing `RuleKick` path, so spots, touchbacks, scoring, penalties and clock behavior keep one owner.

## Alternatives and consequences

Keeping the pre-resolved `KickoffSequence` playback is rejected because no player decision affects the return and the visible line merge is a direct consequence. Fixing only the actor offsets would leave the outcome scripted. Reusing the scrimmage `PlayRuntime` wholesale is rejected for this slice because kick flight, catch windows and punt protection are different enough to need a dedicated runtime; the movement, snapshot and intent contracts stay shared.

The live phase adds per-tick AI and snapshot allocation. The runtime must stay deterministic, sorted and allocation-bounded on the hot path. [The committed kick tape](../../tests/OpenGridiron.Tests/Kicking/Fixtures/live-kick-v1.json) replays three return directions and a punt fair catch from recorded inputs and checks the final snapshot and ruling. The tick-by-tick test also compares two runs at full float precision. This fixture is separate from the existing scrimmage replay format.

The kickoff unit uses one deep returner. An untouched kick into the end zone is treated as a touchback; the alpha has no explicit kneel or end-zone return on a kick. Onside kicks and laterals remain outside this slice.

### Field goals and extra points (issues #42 and #43)

Field goals and kicked tries use the same `LiveKickPlay` and `KickLiveSnapshot`. The live phase starts at the snap: the ball reaches the holder seven yards behind the line at tick 20, is down at tick 30 and is struck at tick 78, a 1.3 s operation. The kicking unit is a snapper, six interior linemen, two wings, a holder and the depth-chart kicker. The defense aligns and executes a place-kick look chosen from its selected call: a pressure call with five or more rushers, or no call, runs the bundled `field-goal-block` play; a coverage call runs `field-goal-safe`, which rushes five, keeps edge and flat contain and a deep returner. A defensive call made during a kicked try is kept for the kick instead of being discarded with the scrimmage alignment. `Rush` slots attack a point two meters in front of the hold, other slots hold their landmark, and a deep middle defender (eight meters or more) becomes the returner on a field goal. The kicking unit has one protection scheme; a human on the kicking side steers a protector, never the holder or kicker. The protection sets a firm base, so ordinary kicks are rarely blocked.

The launch, ball physics and goalpost geometry come from the aggregate resolver (`KickingPhysics.LaunchPlaceKick`, `StepBall`, `DeflectOffPost` and `GoalpostGeometry`), so make rates and doinks are unchanged. A defender blocks the kick when the ball passes within arm's length while lower than the defender's reach: 2.30 m standing, plus up to 0.80 m during a 34-tick jump that peaks halfway. The human rusher triggers the jump with the existing tackle input; while engaged, the same input is a shed attempt. A jump commits the rusher and slows them, so a block needs timing near the kicker's plant.

A blocked field goal stays live and either team may recover it; the defense can advance it, and a scoop returned into the end zone is a touchdown. The outcome stays `Blocked` with its return yards and spot. A short miss that the defense fields in the field of play is a `Returned` kick spotted at the end of the return. Every other unsuccessful field goal is dead and goes to the defense at the spot of the kick or its own 20, whichever is farther from its goal, including misses that end in or beyond the end zone. A blocked, missed or fielded try is dead at once; defensive try returns are not modeled. The game clock runs from the snap on a field goal and never runs on a try. `KickLiveSnapshot.Kind`, an additive contract member, tells the presentation which kick it is showing.

No renderer, animation or IK state may write the ball, catch, tackle or spot. The capsule fallback remains functional.
