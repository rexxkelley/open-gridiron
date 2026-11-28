# Batch 5 live offense

[Pocket and blitz pickup #25](https://github.com/rexxkelley/open-gridiron/issues/25), [catch control #28](https://github.com/rexxkelley/open-gridiron/issues/28), [mesh and run lanes #29](https://github.com/rexxkelley/open-gridiron/issues/29) and [carrier moves #30](https://github.com/rexxkelley/open-gridiron/issues/30) build on the fixed-tick play authority in [ADR-018](../adr/018-authoritative-match-host.md), the intent contract in [ADR-020](../adr/020-movement-contracts.md) and the replay policy in [ADR-021](../adr/021-versioned-content-and-replay.md). Playback from Git base `d24ffedf` supplied the before measurements below. The external gameplay recordings were used as reference for the issue briefs.

## Repeatable scenarios

```powershell
dotnet test tests/OpenGridiron.Tests -c Release --filter 'FullyQualifiedName~BatchFiveOffenseScenarios|FullyQualifiedName~GameplayFeelTests|FullyQualifiedName~BatchFiveDefenseScenarios' --logger 'console;verbosity=detailed'
```

- **Pocket.** The QB takes a short set in shotgun, with longer under-center drops for deeper concepts. In a quiet front, a neutral, facing-preserving QB command moved the quick under-center set 1.83 m, the deep under-center set 2.65 m and the quick shotgun set 0.49 m in 95 ticks. The next lateral input steered each QB. Pass protectors mirror inside leverage. The back checks for a free rusher, can chip a near-side edge, and can retain an immediate pickup beyond the initial release read. `EmptyChoiceReadsOpenSlantButFiveManPressureGetsHome` covers the defense's sack against empty protection.
- **Exchanges.** The shotgun QB opens toward the offset back. The under-center QB retreats to meet the approaching runner. One authority transaction releases the ball from P1, commits the handoff, and acquires it for P2 within 1.45 m. The inside-zone combo progresses to second-level blocks. Outside zone uses play-side reach leverage. The power guard pulls behind the line and the fullback leads into the gap. The lane metric is the first tick at or after first contact with a 0.85 m defender-free radius around the authored landmark. An early number means that landmark was clear at the start of contact.
- **Catches.** In the seeded in-stride fixture, P3 retained 4.60 m/s from 5.00 m/s and continued downfield. A legal sideline acquisition and the out-of-bounds whistle committed on the same tick at `(10.059, 24.384)` m. A receiver already outside produced an incompletion. The end-zone catch scored once at `X = 45.720 m`. A contested drop kept the ball unowned. Standing, low and contested receptions check momentum more than running and over-shoulder catches. The sideline rule uses the authoritative player-center sweep as a stand-in for footing.
- **Carrier.** Five aligned ticks from rest reached 0.531 m/s at 99.695% stamina for sprint, versus 0.450 m/s at 99.821% stamina for a jog. Holding protect with sprint yielded the jog result in the same test. Steering and existing tackle momentum continue to drive cutbacks and forward progress. The Bear front still downed P2 behind the line at tick 224 and the ruling spotted the ball at `X = −0.04 m`.

| Seed 42 run against Base 4-3 Cover 2 | Exchange at `d24ffedf` | Exchange tick | First clear lane tick |
| --- | ---: | ---: | ---: |
| Shotgun Inside Zone | 26 | 29 | 82 |
| Shotgun Outside Zone | 26 | 29 | 1 |
| Strong I Power | 47 | 48 | 4 |

| Seed 42 pocket test | Unassigned at tick 1 | First rusher within 2.85 m of QB | First back engagement |
| --- | ---: | ---: | ---: |
| Four-man rush | 0 | 128 | — |
| Six-man overload, back checks | 0 | 112 | 53 |
| Same overload, guard and back release | 2 | 108 | — |

For a playable check, use `--play --offense shotgun-inside-zone --defense cover3 --seed 42`. Snap, leave the QB input neutral through the mesh, then steer and sprint with P2. Repeat with `shotgun-outside-zone` and `strong-i-power` to see the reach block and pull. To keep the ball on a designed handoff, hold sprint through the exchange window. For passes, use `singleback-curl-flat` and `singleback-post-corner` to compare the sets, then throw to a receiver with room to turn upfield.

The two live exchange fixtures finish within 500 ticks. The seed-1005 outside-zone practice breakaway has its own check for one terminal whistle at the end line on tick 606. The mirrored outside-zone defense fixture now records one completed tackle in either direction. A seeded contact fixture covers assisted tackles. The victory-kneel fixture starts late Q4 at 42 seconds so it exercises waiting before a legal third-down kneel after the opening play stops the clock.

## Verification

- The Release solution build reported zero warnings and errors. The Release suite passed all 1,725 tests. Godot 4.7.2 headless passed `--play --play-check`, `--play --practice-check` and `--exhibition-check`, including the AI final and rematch.
- The full-game performance test ran on Windows with .NET SDK 10.0.103 on a Ryzen 7 5800H. The 900-second-quarter exhibition used seed 9001 and sampled 50,962 live ticks. Live tick p50, p95 and p99 were 0.253, 0.397 and 0.950 ms. Overall throughput was 5,102 ticks per second.
- The seed 42 Strong I Power CLI tape verified all 137 ticks and the final hash. The `d24ffedf` tape diverged at initialization when verified against the new backend.

## Replay and contract follow-up

Exact play recordings now use `m4-play-v5`. Re-record existing 11v11 verification tapes with the new build. The current typed movement, ball and contact payloads still drive the simulation under contract version 1. The standalone movement, passing and contact backends retain their own compatibility identifiers.

Distinct spin, stiff-arm, truck, dive/reach and a QB give-up slide from #30 require contract-owner approval. Proposed next ticket adds `CarrierIntent(CarrierActionKind Kind, Vector2 Direction)` as an optional default in `CommandEnvelope`. Proposed enum values are `None`, `Spin`, `StiffArm`, `Truck`, `DiveReach`, and `GiveUpSlide`. Keep steering on `MoveIntent` and ball security on `ContactIntent.ProtectBall`. Publish an authority-authored `CarrierActionState` containing the available actions, active action, and started and cooldown ticks. Add `SimulationEventKind.QuarterbackGaveUp` and `DeadBallReason.GivenUp` so a slide spots the runner at initiation and closes the rep through standard rules. The ADR should pin direction validation, same-tick ordering against scoring and contact, stamina cost, and versioned replay. Legal slide and goal-line dive remain acceptance cases for that ticket.
