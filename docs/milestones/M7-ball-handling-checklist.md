# M7 ball handling: working checklist

Quarterback, exchanges, kick returns, kicking and two-man plays. Branch `feat/m7-ball-handling` from `e2e18eb`.
Delete this file once [M7 ball handling](M7-ball-handling.md) covers it.

## Audit

- Rig: 19 joints, no hand or finger bones. The forearm carries the hand, so grip is forearm pose plus ball pose.
- The snap always arrives perfectly (0.30 s under center, 0.65 s shotgun). No high, low or wide snaps.
- Drops: three depths from route length, straight back, facing downfield. Drawn as an ordinary backpedal.
- `Dropback` and `ReceiveSnap` are imported and never played in 11v11. 330 of 353 throws were `Throw` or `ThrowBullet`.
- Release comes 0.16 to 0.48 s after `PassPreparing`, whatever the throw.
- A handoff completes at up to 1.45 m between the men; the ball is eased across on screen.
- No pitch, pump fake or throwaway. Play action, bootleg and run-pass option exist.
- Live kicks are a separate simulation: no carrier moves, no muffs, kicks are caught anywhere under 2.5 m, a blocked punt
  is dead at once. The kicking leg is calculated by `ExhibitionKickLeg`.
- Contested catches time each man alone. A floored defender goes straight to the solver.

## Milestones

- [x] A audit, baseline, ball continuity
- [x] B quarterback
- [x] C handoffs, pitches and fakes (`BallExchange`, `exchange.py`, `ContactView.Exchange`; re-seed the kneel tests and `MotionChecks.Seeds` in G)
- [x] D kick returns (`returning.py`, `ContactView.Kicks`)
- [x] E kickers and punters (`kicking.py`, `ContactView.Kicking`, `KickContactModifier`)
- [ ] F paired catches and pancakes (simulation half done: `ContactRuntime.BlockFinish` decides a lost block half a second
  before the man goes down; the paired clips and the contested catches are still to come)
- [ ] G integration, full games, performance, docs
