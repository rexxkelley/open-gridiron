# M6 coverage and difficulty ladder

This ticket follows the [football fidelity calibration](M6-football-fidelity-calibration.md). That calibration found receivers far too open, and found that difficulty levels barely separated once protection held. Coverage defenders now run with the receivers they are assigned or matched to. The difficulty ratings are retuned so that each level beats the one below it about 77% of the time.

## Results

Pro vs Pro, 64 games, seeds 6000–6063, 5-minute quarters, situational coach, Release build on macOS arm64:

| Measure | Fidelity calibration | This ticket | NFL reference |
|---|---:|---:|---:|
| Points per team | 45.7 | 37.3 | 21–24 |
| Completion rate | 67.2% | 64.4% | 65–69% |
| Sack rate | 7.0% | 6.7% | 6–8% |
| Yards per completion | 14.9 | 14.2 | about 11 |
| Yards per rush | 4.59 | 4.78 | 4.3–4.9 |
| Turnovers per team | 1.20 | 1.26 | about 1.3 |

Completion by depth at arrival:

| Depth | Fidelity calibration | This ticket | NFL reference |
|---|---:|---:|---:|
| Behind the line | 76% | 73% | about 80% |
| 0–9 yards | 72% | 72% | about 70% |
| 10–19 yards | 69% | 65% | about 55% |
| 20+ yards | 48% | 44% | 35–40% |

Median distance from the catcher to the nearest defender at the catch:

| Coverage, depth | Fidelity calibration | This ticket |
|---|---:|---:|
| Man, 10–19 yards | 3.7 m | 3.3 m |
| Man, 20+ yards | 5.0 m | 3.1 m |
| Zone, 0–9 yards | 3.4 m | 4.0 m |
| Zone, 10–19 yards | 4.1 m | 3.5 m |

## Coverage changes

- **Defenders run with their receiver.** A man defender, and an underneath zone defender who has matched a route, now matches the receiver's velocity and closes the remaining gap at 2.2 per second. He sprints only when that pace is beyond his run speed. Before, a distance-scaled seek slowed to 35% throttle near its aim point and sprinted only once more than 3.6 m off it. Defenders who could physically stay with a receiver settled 2.5–3.6 m behind him.
- **The break lag carries into velocity.** During a man defender's break lag, he carries only part of the receiver's new lateral speed. The cutting receiver still gains a step, and better reaction speed shortens the lag.
- **A yard off the frame.** The man leverage point and the zone match point stay at least 0.9 m from the receiver. A defender who runs through his man draws interference. The seeded pass-defense cohort checks that all interference flags on tipped passes precede the tip. With plant-and-cut locomotion, two Cover 3 reps flag earlier restriction before a later tip.
- **Underneath zones sink under intermediate routes.** When an underneath defender chooses a threat, depth beyond his landmark counts at 0.6. A dig or curl that settles past a 6 m hook landmark still belongs to his window, so he walls it instead of leaving it to the deep defenders.

Zone defenders now sink, so short zone throws are more open (3.4 m to 4.0 m). Quarterbacks take that trade, and the share of attempts under 10 yards rose.

## Difficulty ladder

Rating shifts by level. The coaching weights are unchanged ([level table](M6-ai-difficulty-and-concepts.md#what-a-level-changes)).

| Level | Decision ratings | Technique ratings |
|---|---:|---:|
| Rookie | −45% | −10% (was −7%) |
| Pro | 0 | 0 |
| All-Pro | +45% (was +30%) | +30% (was +12%) |
| Legend | +70% (was +55%) | +50% (was +22%) |

Body ratings are still never changed. Each pairing played 128 games in each home and away order (256 games), seeds 6000–6127:

| Pairing | Wins | Points per game | Sack rate |
|---|---:|---:|---:|
| Pro vs Rookie | 197–59 (77%) | 44.9 to 34.7 | 11.9% |
| All-Pro vs Pro | 196–60 (77%) | 46.8 to 36.5 | 7.8% |
| Legend vs All-Pro | 198–58 (77%) | 47.2 to 33.8 | 11.3% |
| Legend vs Rookie | 246–10 (96%) | 57.7 to 22.6 | 21.2% |

Every one of the 1,024 games completed with zero deadlocks and zero errors. At 256 games, one standard error is about 2.6%, so each step sits within the 75–85% target.

How the shifts were found, with 64 games per pairing:

| Candidate | Rookie | All-Pro | Legend | Pro vs Rookie | All-Pro vs Pro | Legend vs All-Pro |
|---|---|---|---|---:|---:|---:|
| A | −50%, −15% | +45%, +30% | +70%, +55% | 92%, 16.5% sacks | 84% | 80%, 12.7% sacks |
| B (chosen) | −45%, −10% | +45%, +30% | +70%, +50% | 77%, 11.2% sacks | not rerun | 83%, 11.0% sacks |

Each cell gives decision and technique shifts. The win-rate cells give the stronger side's share and, where it was high, the batch sack rate.

## Limitations

- **Mismatched sack rates are slightly high.** Adjacent pairings run 11.3–11.9% sacks, against a guardrail of about 11%. One shift covers both block and shed technique, so a better line is also a better pass rush. Three levels apart, Legend vs Rookie reaches 21%.
- **Scoring is still about 1.6 times the NFL's.** Drives end in touchdowns 37% of the time, against about 22%. Explosive plays drive most of it: 6.5% of runs gain 20+ yards, against about 2.5%, and 26% of completions gain 20+ yards. Run fits and pursuit are the next lever.
- **Interceptions on 10–19-yard throws are 4.1%** of those attempts, against about 3%. Tighter coverage puts more defenders under intermediate throws.
- **The ladder is an AI-vs-AI proxy.** A human always plays at Pro ratings. A benchmark of a Pro-rated side against each level is the measure that matters to players.

## Tests

All 2,227 tests pass, and the Godot `--exhibition-check` passes. Eight tests and one client check pinned exact seeded outcomes that the coverage change moved. The owner approved updating them. Every assertion is kept, and each fixture still exercises the same behavior:

| Check | Was | Update |
|---|---|---|
| `ExpandedPlaybookScenarioTests.QuickFloodDeepAndScreenConceptsProduceDifferentThrowWindows` | `singleback-curl-flat` as the quick concept against two-high | `shotgun-slants`. Slants are the quick game's answer to two-high and release at tick 104–118 on 10 of 12 seeds. Curl-flat now waits for the curl, because the hook defender walls it and the cloud corner squats on the flat |
| `BatchFiveOffenseScenarios.PracticeBreakawayEndsAtTheEndLineWithOneOwner` | Ends at tick 606 | Ends at tick 566 |
| `BatchFiveOffenseScenarios.BearFrontPenetrationCanDownTheBackBehindTheLine` | Seed 42 | Seed 43, where the back is again downed for a loss |
| `LivePassingAndEligibilityTests.ForwardPassEligibility_Transitions…` (both directions) | `singleback-curl-flat` | `shotgun-verticals`. The flat defender is now matched on the flat route under the scripted rollout, and he tackled the quarterback past the line on every seed tried. Verticals leave no flat route there |
| `BatchFiveDefenseScenarios.MirroredRunsHandOffAndResolveThePursuit(shotgun-outside-zone)` | Exactly 1 tackle attempt | Exactly 2, the same in both directions |
| `ExhibitionClockScenarios.LiveBallTurnoverStopsClockUntilNewPossessionSnaps` (interception rows) | Seed 21 | Seed 25, an interception without a return touchdown in quarters 2 and 4 |
| Godot `KickCameraChecks` AI match | Seed 42 | Seed 43, which punts at tick 1,720. Seed 42 no longer punts within the 20,000-tick budget |

## Compatibility

- Exhibition and drill hashes for a fixed seed change again. Non-Pro levels change player ratings more.
- No contract changed. `AiDifficulty` values and configuration are unchanged, and Pro still leaves ratings as authored, so default and Pro hashes still match.
