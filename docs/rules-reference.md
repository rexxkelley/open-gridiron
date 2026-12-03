# M6 exhibition rules reference

`pro-2025-v1` uses the 2025 edition as its reference. The built-in ruleset
uses schema 1. Custom JSON rulesets use their own IDs, use the same field
geometry and can override supported settings. Short games set
`ExhibitionConfig.QuarterLengthSeconds` to 120–900 without changing the ruleset
identity. [2025 NFL Official Playing Rules](https://media.nfl.com/content/dam/communications/Official%20Playing%20Rules/2025%20Official%20Playing%20Rules.pdf)

## Implemented rules

| Area | Exhibition behavior | Reference |
|---|---|---|
| Field | 100 yards between goal lines, 10-yard end zones and 53⅓-yard width. Goalposts are 5.6388 m wide with a 3.048 m crossbar at the end lines. Simulation poses and ball spots use meters. | Rules 1 and 3 |
| Regulation | Four 15-minute quarters by default. Teams switch ends between the first and second quarters and between the third and fourth. Halftime resets each side to three timeouts and schedules the second-half kickoff. | Rule 4 |
| Clock | 60 ticks per second. The ordinary play clock resets to 40 seconds and administrative stoppages use 25 seconds. Incompletions, scores and possession changes stop the game clock. A runner going out of bounds stops it until ready, or until the snap in the last two minutes of the second quarter and last five minutes of the fourth quarter or overtime. If the two-minute warning falls during a play, it is administered at the whistle. | Rule 4 |
| Coin toss | The visitor calls the toss. The caller can choose receive, kick or defer if they win in regulation. The home side defaults to receive when it wins. Overtime uses a separate toss with no deferral. | Rules 4 and 16 |
| Series | Four downs to advance ten yards or to the opposing goal if closer. A turnover on downs starts a new series in the opposite direction. Interceptions and opposing loose-ball recoveries can be returned. A grounded backward pass remains live. | Rules 7 and 8 |
| Whistle and spot | Down by contact uses the furthest advance during the terminal contact sequence. Sideline and end-line spots use the first boundary crossed between committed poses. Incompletions return to the previous spot. A simultaneous forward-pass catch goes to the offense when both players succeed in the same contact window. | Rules 3, 7 and 8 |
| Scoring | Touchdown 6, field goal 3, safety 2, kicked try 1, scrimmage try 2, and defensive try return 2. The ordinary kicked try is from the 15 and the two-point try is from the 2. | Rule 11 |
| Touchbacks and kickoffs | Scrimmage touchbacks go to the 20. The dynamic kickoff uses the kicking team's 35 and a receiving landing zone from the goal line to the 20. A kickoff touchback goes to the 35 if the kick reaches the end zone on the fly and to the 20 if the kick first bounces in the landing zone. Accepted short and untouched out-of-bounds kickoff penalties place the ball at the receiving 40. | Rules 6 and 11 |
| Field goals and kicked tries | The holder kneels seven yards behind the line and the kick is struck about 1.3 s after the snap. Rushers who get a hand on the ball block it. A blocked field goal stays live: the defense may advance it, and otherwise the ball goes to the defense where it died. An unsuccessful field goal that the defense does not touch beyond the line goes to the defense at the spot of the kick, or at its own 20 when the kick was made from inside the 20, even when the ball ends in or beyond the end zone. Once the defense fields a short miss in the field of play, the ball is live and is spotted where the return ends. A kicked try ends when it is good, missed or blocked. Defensive try returns of a kick are outside this slice. | Rule 11 |
| Overtime | One 10-minute regular-season period by default, two timeouts per side, each side generally gets a possession opportunity if time permits, and a tie is possible at expiration. The baseline can end the game on a score after both initial possessions or after sudden death begins. | Rule 16 |
| Victory kneel | The authored `qb-kneel` formation keeps the line and upbacks in protection with a deep recovery back. The quarterback takes no forward step: the ball is dead half a second after the snap and spotted where his knee touches, never ahead of the previous spot. The clock keeps running for a normal kneel; on fourth down the play is a turnover on downs with the clock stopped until the new possession snaps. | Rules 7 and 8 |
| Pre-snap motion | One eligible receiver, tight end or back moves to a new alignment before the snap, either authored (`motion`) or manually commanded by the human offense (`ManualMotion`). The move is 0.5-12 m, never finishes beyond the line and, for motion at the snap, has no forward component; the play starts from the committed destination. One motion per snap: the authority rejects a second request, a request after the snap, an ineligible or non-human mover, and an illegal direction or distance without changing the call. An audible starts the new call from its own alignment but does not reopen the allowance; a defensive strength flip re-prepares the same destination deterministically. Formation legality (seven on the line, eligible ends) is still adjudicated at the snap by the existing checker. | Rules 7 and 8 |
| Defensive reposition | The human defense may move one listed defensive lineman, linebacker or defensive back once before the snap (`RepositionDefender`). The target is a play-frame point 0.5-12 m from the strength-aligned spot, inside the field, outside the neutral zone and clear of every offensive alignment; the selected identity must be a defensive player. An accepted adjustment commits the exact target before the snap so coverage leverage and the snap checker use it. One adjustment per snap: the authority rejects a second request, a request after the snap, an offensive player, the wrong team or an AI defense, and illegal geometry without changing state or personnel. A reposition is a one-shot adjustment consumed by its rebuild: an audible, motion, strength call or new defensive or offensive call restores that defender to the called alignment and does not reopen the allowance. | Rules 5, 7 and 8 |
| Return calls | The human receiving team may commit one return direction before a kick (`ReturnCall`). A kickoff offers Middle, Left and Right during PlaySelection or PreSnap; a fourth-down PlaySelection or PreSnap punt window adds Fair Catch. The authority rejects the wrong team, an AI receiver, a non-kick phase, a kickoff fair catch, and a second call for the same kick without changing state. The committed variant is passed into the live kick and biases the returner's initial lane, later cuts and the receiving blockers' leverage; it never scripts the outcome, and coverage leverage or a closed lane can still force a different cut. A punt fair catch ends the play at the in-flight catch with the receiving spot; a punt that first grounds is not a fair catch. Kickoff and punt keep their distinct live units and lanes. A scrimmage snap expires an unexecuted return call, and an onside kick has no return, so a pre-kick call is not executed by it. An AI kicking team holds a kickoff for up to five seconds (bounded by the play clock) while a human receiving team has not yet called a return; a committed call returns it to the normal two-second ready interval. | Rules 6, 8 and 9 |

### Observable fouls

| Foul | Evidence and administration |
|---|---|
| Delay of game | The running play clock expires before the snap. Five yards, dead ball. |
| False start | The checker compares the set and pre-snap positions of offensive linemen. A displacement over 0.35 m produces a five-yard dead-ball flag. The baseline host keeps players stationary before the snap. |
| Offside | A defender encroaches on the configured neutral-zone plane at the snap. Five yards from the previous spot. |
| Illegal formation | Committed alignment needs eleven offensive players, at least seven on the line, at most four in the backfield, and eligible end players. Covered players on the line cannot be targeted by the full-field passing policy. Five yards from the previous spot. |
| Offensive holding | An engagement persists beyond 90 ticks, with defensive leverage and committed evidence that the blocker restrains an escaping defender outside the blocker's frame. Ten yards from the applicable previous or foul spot. |
| Defensive pass interference | A defender initiates an engagement with the eligible target downfield while a reachable forward pass is in flight, over 0.65 m from the receiver and outside the simultaneous play-on-ball window. Enforce from the foul spot with an automatic first down, with a goal-line exception for end-zone interference. |
| Illegal forward pass | At release, the passer is more than 0.3 m beyond the line and the pass travels forward. Five yards from the foul spot and loss of down. |
| Ineligible receiver downfield | Evaluated on authoritative release-time poses for legal forward passes using ruleset-configured limits and exemptions. `pro-2025-v1` follows 2025 NFL Rule 8 §3 Art. 1 (1 yd on any legal forward pass, with continuous initial legal engagement and stopped/retreated-after-separation exemptions). College scrimmage (`3 yd`, crossing-LOS required, legal sideline throwaway exempt per 2025 NCAA Rule 7-3-10) and high-school scrimmage (`2 yd`, crossing-LOS required per NFHS Rules 2-28-2 and 7-5-12) rulesets configure their own thresholds. Five yards from the previous spot, replay down. |
| Kickoff short or out of bounds | A special-teams resolver reports the kick outcome. The receiver can accept the placement or keep the play result. |

The administrator supports acceptance, decline, offsetting live-ball fouls,
half the distance to the goal, automatic first downs, replay and loss of down,
clock restarts and untimed downs after qualifying defensive fouls at period
expiration. A flag records an observed fact and its tick. Enforced and
declined flags appear in the exhibition log, and only the final ruling affects
official score and possession.

## Deferred and simplified rules

| Area | Current limit |
|---|---|
| Field positioning and boundary evidence | Carrier centers and swept crossings approximate the ball plane and inbounds footing. Hash-mark lateral respotting, sideline toe-drag catches, pylon reach and momentum exceptions are deferred. Forward progress uses the committed contact sequence. |
| Play interaction | Pregame and pre-snap administration is limited to selection, audibles, defensive strength, one manual motion and one defensive reposition per snap. The motioned or repositioned travel path is not animated and does not bias routes, trigger hot routes or hand off to the moved player. The snap starts the existing 11v11 runtime with the QB holding the ball. A 25-second cap supplies a deterministic dead ball if no physical ending occurs. |
| Special teams | M6-04 owns live kicks, setup-zone alignment, returns and blocked-kick continuation. Declared onside kicks are live with hands-team alignment, a seeded low bounce and the ten-yard restraining line: the first clean recovery fixes possession once, an early kicking touch awards the receiving team the spot, and an onside recovery is not returned. The exhibition admits an onside declaration only while the kicking team is trailing; surprise onside declarations are deferred policy. Without a resolver, kickoffs are awarded as fly touchbacks and the default try is a scrimmage attempt. Safety kicks currently use the ordinary kickoff path. The 40-yard enforcement models the accepted standard placement. Receiving return calls are implemented for kickoffs and punts. Kickoff delay, re-kicks, alternate administration choices, drop kicks and fair-catch free kicks are deferred. |
| Fakes and trick plays | The authority has no fake-kick or trick-play mechanic: a `KickIntent` starts the live kick, and a scrimmage play snaps the ball. Fakes, fake punts/field goals, trick returns and surprise onside kicks therefore have no typed command, no execution path and no ruling. The menus omit them instead of inventing an unavailable call. | Rules 9 and 12, deferred |
| Player conduct | Detection for defensive holding, intentional grounding, roughing the passer, illegal blindside blocks and other personal fouls is deferred. Penalty vocabulary can represent defensive holding and intentional grounding if a later detector supplies evidence. |
| Pass and fumble exceptions | Jersey-number reporting, late fumble advancement restrictions, covered-eligible-TE downfield on legacy 8-on-line base plays, NCAA in-bounds near-sideline throwaway nuances and historical prior-peak downfield tracking, complex impetus, offensive pass interference and specialized catch/recovery exceptions are deferred. |
| Period and penalty exceptions | Ten-second runoffs, excess timeouts, one-point try safeties, multiple enforcement options, post-possession double fouls and detailed timing around returns or clock corrections are deferred. |
| Instant replay | Challenges, replay assist and correction of committed calls are deferred. Deterministic re-simulation is available from the same configuration and inputs. |
| Team and weather integration | Team IDs and weather labels are frozen in the match configuration. Fictional roster selection, fatigue carryover, substitutions and active weather effects are downstream work. |

## Wave 2 and Wave 3 integration

- `ExhibitionMatch` owns admission, fixed ticks, state advancement, score and
  event ordering. `Submit` checks the adapter-authenticated team, next game tick,
  sequence and phase. `SubmitPlayer` uses the active play's match ID and tick
  with controller 1 on offense and 2 on defense. Play-local team IDs 1 and 2
  refer to the starting offense and defense. Bind them to exhibition teams
  through the starting situation when recording a completed play.
- M6-03 can implement `IGameProgression` for game clock ticks and series
  progression. `BaselineGameProgression` provides the initial implementation.
- M6-04 can implement `ISpecialTeamsResolver` with a bounded kick outcome,
  the kicking side and direction, and a dedicated seed supplied by the host.
  The host applies official kick placement and scoring after enforcement.
- M6-05 can implement `ISituationalAiCoach` to select from the allowed play
  IDs and choose kicks or try options. M6-08 can implement `IExhibitionStatsRecorder` to consume committed
  events, effective rulings, play history and kick outcomes. Observer calls
  occur after publication under the driver's serialization boundary.
- Full-field play options supply `LineOfScrimmageXMeters` and `AttackSign`.
  Use `FullField: true` at midfield when attacking +X. Existing practice
  defaults retain their content digest, practice policy and replay hash.
- `ExhibitionCommandKind.ManualMotion` is the additive #18 pre-snap command.
  It carries `MotionSlot` and `MotionAlignmentMeters` only; `IsWellFormed`
  rejects those fields on every other command. `Submit` admits it only for the
  human-controlled offense during PreSnap with a prepared runner, and the
  authority re-prepares the play from the committed destination. Client input
  for this command is deferred to the presentation owner.
- `ExhibitionCommandKind.RepositionDefender` is the additive #23 pre-snap
  command. It carries `DefenderPlayerId` and `DefenderAlignmentMeters` only;
  `IsWellFormed` rejects those fields on every other command. `Submit` admits it
  only for the human-controlled defense during PreSnap with a prepared runner.
  The request must resolve to a listed defensive player, commit 0.5-12 m from
  the strength-aligned spot, stay inside the field and outside the neutral zone,
  and keep clear of every offensive alignment. The authority rebuilds once from
  the exact target; a later audible, motion or strength call starts the defense
  from its called alignment, and the one-per-snap allowance stays spent.
  Client movement input for this command is deferred to the presentation owner.
- `ExhibitionCommandKind.ReturnCall` is the additive #37 receiving-team command.
  It carries `ReturnCall` only; `IsWellFormed` rejects that field on every other
  command. `Submit` admits it only for the human-controlled side that is not
  kicking: a kickoff during PlaySelection or PreSnap, or a fourth-down
  PlaySelection/PreSnap punt window. Fair Catch is punt-only, a
  second call for the same kick is rejected, and a scrimmage snap expires the
  call. The accepted variant reaches `KickLiveStart.ReturnCall` and is published
  as `KickLiveSnapshot.ReturnCall`; `LiveKickPlay` uses it as a deterministic
  lane and blocking preference, not a scripted path. The fair-catch ruling and
  spot stay in the existing `RuleKick` path. Fakes and trick plays remain
  deferred because the authority has no fake-kick mechanic.
- The executable acceptance fixture is
  `dotnet test OpenGridiron.sln -c Release --filter FullyQualifiedName~Exhibition`.
  It includes a complete two-minute-quarter regulation game replay, overtime
  entry and completion, 11v11 boundary scenarios in both directions, and the
  #37 kickoff/punt return-call and punt fair-catch admission and execution checks.
