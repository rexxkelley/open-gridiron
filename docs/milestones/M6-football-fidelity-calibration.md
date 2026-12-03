# M6 football fidelity calibration

This pass brings the AI-vs-AI exhibition engine closer to NFL rates for sacks, the run game, explosive plays and catching. The changes are to protection, quarterback pressure reads, open-field tackling, catch resolution and man coverage. Every change is intent-side AI or an authority rule. Nothing reads wall-clock time or presentation state, and every run is still deterministic for a seed.

## Results

Pro vs Pro, 64 games, seeds 6000–6063, 5-minute quarters, situational coach, Release build on macOS arm64. Base is commit 940acac.

| Measure | Base | This branch | NFL reference |
|---|---:|---:|---:|
| Points per team | 53.4 | 45.7 | 21–24 |
| Sack rate | 15.6% | 7.0% | 6–8% |
| Yards per rush | 7.24 | 4.59 | 4.3–4.9 |
| Completion rate | 65.9% | 67.2% | 65–69% |
| Yards per completion | 17.5 | 14.9 | about 11 |
| Runs of 40+ yards | 6.6% | 2.2% | about 1% |
| Turnovers per team | 1.26 | 1.20 | about 1.3 |
| Median time to throw | 2.18 s | 2.17 s | about 2.7 s |

Both runs completed every game with zero deadlocks and zero errors. Pace is unchanged at about 109 plays per game, close to an NFL game's total, so points per team compare directly with the NFL's 21–24.

Pass completion by depth at arrival, from the same batch:

| Depth | Share of attempts | Completion | NFL reference |
|---|---:|---:|---:|
| Behind the line | 17% | 76% | about 80% |
| 0–9 yards | 32% | 72% | about 70% |
| 10–19 yards | 35% | 69% | about 55% |
| 20+ yards | 16% | 48% | 35–40% |

## What changed

### Pass protection is assigned as a unit

Before, each lineman took the nearest free rusher in turn. That often left the widest rusher, such as a 3-4 outside linebacker, unblocked while two linemen chased the same man. Protection now uses a minimum-cost matching (Hungarian algorithm, fixed iteration order, stack-allocated).

1. **Down rushers are counted first.** A rusher within 2.2 m of the line, or closing on the quarterback faster than 1.5 m/s, is a definite rusher. The free protectors are matched to the definite rushers first.
2. **Possible rushers come second.** Linebackers at depth are matched only to the protectors that the first count leaves free. Before this split, the cost of covering a linebacker could pull a guard off the defensive tackle he fit best.
3. **Big on big.** A tight end costs 1 more than a lineman for a down rusher, so near ties between them cannot flip the plan from tick to tick.
4. **Spare protectors help on the winning rusher.** Any spare pass protector can help, including a tight end. A rusher nobody is engaged with yet is preferred, since he is the one winning.
5. **The back counts.** During the check window the check-release back joins the count, so the line slides away from his side. After the window, a back who has not released still picks up a delayed rusher for 48 more ticks. He takes a rusher who has beaten his lineman, and steps into the rusher's path to the quarterback rather than chasing where the rusher is.

### The quarterback reads a free rusher

A rusher who is unengaged, closing at 2 m/s or more and has no offensive player in his lane is a hot read. The quarterback recognizes him at 0.5 + 2.75 × awareness meters, which is 2.6 m for a 0.75-awareness passer. The whole progression then goes live at once and the quarterback throws to the best window. A slow read still ends in a sack. The check-down search also skips a back who is engaged in a block.

The recognition distance is the main sack-rate lever. Over 32 games, a factor of 2.5 gave 8.2% and 3.0 gave 5.1%.

### Open-field tackling

In the base build, most long runs came from tacklers closing from behind, at about −0.98 frontality, whose attempts resolved as broken tackles. Two changes:

- An open-field grab from behind (frontality below −0.25) with at least 0.08 dominance now holds as a drag instead of breaking. The drag then decides whether the carrier pulls free.
- The open-field break thresholds are 0.18 dominance, or 0.26 against a moving carrier, down from 0.28 and 0.38.

The per-tick chance of pulling free from an open-field drag is also lower: 0.11 per point of break pressure above 1.24, capped at 0.18. It was 0.28, capped at 0.45.

Runs broke 11% of tackle attempts in the 64-game batch, inside the NFL's 10–15%.

### Catching

The full-field uncontested catch chance is now 1 − (1 − c)^1.6, where c is the receiver's catch chance from hands and placement. It no longer has a floor of 0.80, so a receiver with zero hands still cannot catch. The chance is then reduced by a tight-window factor based on the nearest defender at the catch:

- **Short throws:** a defender within 2.5 m reduces the chance by up to 45%.
- **Throws of 32 m or more:** the window widens to 4.0 m and the reduction rises to 80%.

### Man coverage

A defender in man coverage reads the receiver's break 0.12 × (1.4 − reaction speed) seconds late, instead of matching the cut on the same tick. The median separation at the catch on short throws against man fell from 2.6 m to 2.2 m.

### Play-by-play export

`exhibition-batch --plays-csv` writes one row for every scrimmage snap: situation, both calls and their classifications, outcome, pass timing, depth and separation, and tackle counts ([CLI reference](../cli.md#play-by-play-export)). Every measurement in this document came from that file.

## Difficulty ladder after calibration

Each pairing played 64 games in each home and away order (128 games), seeds 6000–6063:

| Pairing | Before | After | Sack rate after |
|---|---|---|---:|
| Pro vs Rookie | 85–43 (66%) | 83–45 (65%), 46.0 to 40.2 points | 9.6% |
| All-Pro vs Pro | 86–42 (67%) | 69–59 (54%), 44.8 to 41.7 points | 7.1% |
| Legend vs All-Pro | 78–50 (61%) | 78–50 (61%), 45.3 to 41.7 points | 6.3% |
| Legend vs Rookie | 121–7 (95%) | 113–15 (88%), 52.1 to 32.7 points | 14.8% |

Mismatch sack rates fell from about 22% to about 15%. The ladder still orders correctly at every step, but All-Pro over Pro is now narrow: 54% over 128 games is about one standard error from even. Before, sacks produced by technique carried much of the separation. Now that protection holds, the technique shift matters less.

## Coverage evidence after calibration

There were 14,958 qualifying snaps from 192 games: 96 Pro vs Pro, and 48 Legend vs Rookie in each order. Filters and method are as in [M6 coverage evidence](M6-ai-difficulty-and-concepts.md#coverage-evidence).

| Concept | Man | Two-high | Single-high | Zero | Blitz | Sim |
|---|---:|---:|---:|---:|---:|---:|
| Man beater | −0.064 | +0.058 | −0.032 | −0.111 | −0.039 | +0.135 |
| Middle of field | −0.069 | −0.074 | +0.054 | +0.061 | +0.022 | +0.104 |
| Single-high beater | −0.086 | +0.052 | −0.066 | +0.089 | −0.041 | +0.142 |
| Quick game | −0.042 | +0.051 | −0.005 | −0.204 | −0.049 | +0.077 |
| Deep | +0.005 | −0.056 | +0.005 | +0.220 | +0.044 | +0.067 |
| Screen | −0.038 | +0.038 | −0.107 | n/a | +0.086 | +0.036 |
| Play-action | +0.004 | −0.093 | +0.079 | +0.025 | +0.044 | −0.001 |
| RPO | +0.205 | −0.112 | +0.077 | +0.117 | +0.080 | −0.173 |
| Inside run | +0.057 | −0.003 | +0.005 | −0.006 | +0.018 | −0.075 |
| Gap run | −0.036 | +0.047 | +0.027 | −0.265 | +0.032 | −0.249 |
| Perimeter run | +0.072 | −0.006 | −0.024 | +0.145 | +0.029 | −0.068 |

The rules left out of the coach's fit table are still not reproduced: man beaters against man, middle of field against two-high and the quick game against pressure. The fit table is therefore unchanged. Single-high beaters against single-high moved from +0.063 to −0.066. That is within about 1.5 standard errors of zero, so the rule was not changed on one sample.

## Findings for the next calibration

- **Receivers are too open.** The median separation at the catch on 10–19-yard throws is 4.0 m, against about 2.7 m in NFL tracking data. Man coverage loses deep receivers by a median of 5.1 m. This is the main reason intermediate and deep throws complete too often and points per team are about double the NFL's.
- **Edge rushers run around tackles without contact.** An engagement needs touching bodies, and a pass-setting tackle at minimum throttle cannot keep pace with an end who turns the corner. The matching and help changes reduce how often this costs a sack, but the movement itself is unchanged.
- **Flood and post-corner against Cover 2 mostly check down.** Across seeds 40–51 against `base-43-cover2`, `pistol-flood` threw to the flat on every seed. The base build did the same on 10 of 12. `singleback-post-corner` checked down on 8 of 12 seeds, against 9 of 12 before. The sail and corner routes rarely come open.
- **The quick game still does worse against pressure**, and man beaters do no better against man.

## Tests

- `dotnet test OpenGridiron.sln`: all 2,227 tests pass. The owner approved updating two scenario tests whose expectations encoded base-build behavior:
  - `ExpandedPlaybookScenarioTests.QuickFloodDeepAndScreenConceptsProduceDifferentThrowWindows` asserted that `pistol-flood` throws deeper than `singleback-curl-flat` on seed 42. In the base build that held on 2 of 12 seeds (42 and 46). On this build, seed 42 is a rep where the left end beats the tackle, and the quarterback throws the flat hot for a completion. The base build threw the out late into pressure for an incompletion. The test now asserts that the flood releases later than the quick game, which holds on every seed measured.
  - `ExpandedPlaybookScenarioTests.EmptyChoiceReadsOpenSlantAndBeatsFiveManPressureWithTheHotSlant` replaces `EmptyChoiceReadsOpenSlantButFiveManPressureGetsHome`. The old expectation, a sack with no throw against five-man `dime-cross-pressure`, came from the greedy assignment leaving one of five rushers free. The five protectors now account for all five rushers. The test asserts that the quarterback throws the slant to player 5 sooner than against two-high, and is not sacked.
- `SimulationIntelligenceTests.CollapsingPocketProducesQuarterbackSackedEventWithContiguousOrdinals` passes at the chosen recognition distance. Its fixture, verticals against a four-man cover1 rush, produced 5 sacks in 25 reps on the base build and 1 here, so it passes on a single rep. Six-man `nickel-double-mug-cover0` gets home on 5 of 25 reps and would be a sturdier fixture.
- `BatchFiveOffenseScenarios.ContestedDropKeepsTheBallUnowned` passes. A receiver with zero hands still cannot catch.

## Compatibility

- Exhibition and drill hashes for a fixed seed differ from the base build, so recorded exhibition replays from earlier builds do not verify on this one.
- No contract changed. `CallClassification` is a new public read-only facade over the existing call classification.
- The CLI adds the opt-in `--plays-csv` option. Existing output lines are unchanged.

## PlayLab full-field calibration

The professional scrimmage calibration raises the awareness contribution to free-rusher recognition from 2.75 m to 3.15 m. On uncontested throws, the miss-probability exponent is 2.15 through 12 m of ball travel and tapers to 1.6 at 32 m. The original tight-window penalty, defender contest scaling, 2.28 throw dispersion scale, 0.73 post-catch sprint cap and 0.85 extended-run sprint cap are named engine parameters. A receiver with zero execution chance still has zero chance after calibration.

The comparison isolates the tuning against `7607aef` before the rest of the gameplay changes. Each group used the same seeds for both builds, situational play calling, 120-second quarters and Release on Windows x64. The two builds can call different plays as drives diverge.

| Seed group | Build | Completion rate | Sacks per dropback | Yards per rush | Mean YAC |
|---|---|---:|---:|---:|---:|
| 6000–6011 | Baseline | 55.0% | 10.2% | 4.26 | 4.60 |
| 6000–6011 | Calibration | 53.8% | 9.6% | 3.98 | 4.55 |
| 6200–6215 | Baseline | 49.0% | 12.1% | 4.16 | 4.38 |
| 6200–6215 | Calibration | 54.6% | 8.7% | 4.19 | 4.81 |

All 56 games finished. Sacks fell in both cohorts. Completion rate improved in the holdout and fell in the smaller tuning cohort. This sample does not establish a league-wide completion target. Yards after catch are measured from the catch spot to the committed result, as in the existing play export.

```powershell
dotnet run --project src/OpenGridiron.Cli -c Release -- exhibition-batch --games 16 --seed-start 6200 --quarter-seconds 120 --parallel 8 --coach situational --plays-csv "$env:TEMP/playlab-holdout.csv"
```

Full-field play digests include the selected calibration identity. Centered practice reps that use drill timing and contest rules retain their existing calibration.
