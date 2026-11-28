# ADR-022 · Live kickoff and punt phases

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

The kickoff unit uses one deep returner. An untouched kick into the end zone is treated as a touchback; the alpha has no explicit kneel or end-zone return on a kick. Playable field goals, extra points, onside kicks and laterals remain outside this slice.

No renderer, animation or IK state may write the ball, catch, tackle or spot. The capsule fallback remains functional.
