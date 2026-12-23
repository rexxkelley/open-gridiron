# Coverage, ball recovery, pass protection and post-play: progress

Working record for `feat/m7-coverage-recovery`. Delete it when the ticket is handed over.

## Milestones

- [x] A. Audit: no real jam at scrimmage existed (V2 press used a generic block); quarterback timing already follows real
  receiver positions; loose-ball pursuit, `CheckRelease` and dead-ball choreography exist and are extended, not replaced.
- [x] B. Press simulation: `PressCoverage`, `PressContracts`, contact rules, `PressCoverageTests`.
- [x] C. Press and receiver clips (`coverage.py`), `ContactView.Coverage.cs`.
- [x] D. Coverage footwork: pedals, weaves, hip turns, trail and in-phase running, finding the ball.
- [ ] E. Loose balls: simulation and `LooseBallTests` done; clips and client to do.
- [ ] F. Backs in protection: scan, square up, cut, chip, check-release.
- [ ] G. After the whistle: what each man does, and why.
- [ ] H. Reachability, full games, balance, performance, docs, inventory.

## Decisions

- Press only exists in plays with `SkilledMovement`; older plays keep their hashes.
- A jam moves two bodies. It never edits a route, a throw or a catch.
- Who walks up is rolled from `PlayOptions.AlignmentSeed`, drawn once per snap, so an audible or a moved defender does
  not move the other corners.
- Outcomes come from the simulation; clips are chosen from the committed `PressSnapshot`.

## Measured before this ticket (6,000 plays per coverage)

| | Completed | Intercepted | Broken up | Sacked | 20+ yards | Yards per attempt | 3 m of separation reached |
|---|---|---|---|---|---|---|---|
| Man | 52.5% | 7.5% | 10.5% | 28.7% | 11.2% | 7.92 | 1.02 s |
| Zone | 65.8% | 4.3% | 5.5% | 20.6% | 26.4% | 15.96 | |
