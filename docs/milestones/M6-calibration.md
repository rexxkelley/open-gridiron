# M6-09 headless exhibition calibration and performance

Executed evidence for M6-09 (headless exhibition CLI, full-game lifecycle, seeded calibration and performance
harness). Every number below comes from a Release build executed on this machine; none is estimated.

- Hardware: AMD Ryzen 7 5800H (16 logical cores), 64 GB RAM, Windows 11 Home.
- Toolchain: .NET SDK 10.0.103, `net10.0`, Release, `TreatWarningsAsErrors=true`.
- Branch base: `feat/m6-exhibition-football` at `95d2b87`, which includes M6-05 situational coaching and M6-07
  exhibition presentation. M6-09 owns only the CLI harness, its tests and this document.
- Authority: `src/OpenGridiron.Cli/ExhibitionCli.cs` calls `ExhibitionFactory.Create`, advances one committed
  tick at a time, and reads the `ExhibitionStatsRecorder` box score. The harness never writes simulation state.

## Commands

```powershell
dotnet build OpenGridiron.sln -c Release
dotnet test OpenGridiron.sln -c Release
./scripts/verify-architecture.ps1
./scripts/check-licenses.ps1

dotnet src/OpenGridiron.Cli/bin/Release/net10.0/OpenGridiron.Cli.dll exhibition --home ironworks-forge --away cascadia-timber --seed 42 --summary --json exhibition.json
dotnet src/OpenGridiron.Cli/bin/Release/net10.0/OpenGridiron.Cli.dll exhibition-replay --seed 42
dotnet src/OpenGridiron.Cli/bin/Release/net10.0/OpenGridiron.Cli.dll exhibition-batch --games 100 --seed-start 1000 --quarter-seconds 900 --parallel 16 --coach baseline --json batch-100-baseline-900.json
dotnet src/OpenGridiron.Cli/bin/Release/net10.0/OpenGridiron.Cli.dll exhibition-batch --games 50 --seed-start 2000 --quarter-seconds 900 --parallel 16 --coach situational --json batch-50-situational-900.json
dotnet src/OpenGridiron.Cli/bin/Release/net10.0/OpenGridiron.Cli.dll exhibition-batch --games 1000 --seed-start 3000 --quarter-seconds 120 --parallel 16 --coach baseline --json batch-1000-baseline-120.json
```

`--quarter-seconds` is the configured exhibition quarter length; it does not change the ruleset identity.
The 900-second runs are regulation-length games. The 1,000-game run uses two-minute quarters so a complete
1,000-game lifecycle batch is practical on this hardware; its distributions are reported separately and are
never mixed with the regulation cohort.

## Single game and exact replay

A regulation game at the default 900-second quarter length, seed 42, Forge home versus Timber away:

```
EXHIBITION_OK home=ironworks-forge away=cascadia-timber coach=baseline score=446-456 plays=712 ticks=297048 hash=d92b28612f1e25189bd55b67f3fe0cfd9780381768c8c29daeba888de847e54e
OpenGridiron Exhibition Box Score
Match 1 - Final
Cascadia Timber 456 at Ironworks Forge 446
...
EXHIBITION_JSON path=C:\Users\rexxs\AppData\Local\Temp\opencode\exhibition-seed42.json bytes=146813
```

The box score reported 4,238.4 total yards for Forge and 4,241.8 for Timber, 192 and 215 plays, 18 and 21
penalties, and one turnover each. The full summary and JSON export are the executor's artifacts; the JSON is
the `GameReportExporter.ExportJson` schema version 1 document containing final status, score, team stats,
players, scoring plays and drives.

The same configuration run twice independently:

```
EXHIBITION_REPLAY_OK home=ironworks-forge away=cascadia-timber seed=42 coach=baseline score=446-456 plays=712 ticks=297048 hash=d92b28612f1e25189bd55b67f3fe0cfd9780381768c8c29daeba888de847e54e
```

The replay command compares every committed tick state hash and event projection, then the final score and the
full box-score JSON. It reached Final in both runs with the same hash. `--coach situational` is also accepted by
single-game and replay commands; it selects `SituationalCoach` for both independent runs.

## Batch lifecycle and throughput

### 100 regulation games, baseline coach

Command (run on the branch described above):

```powershell
dotnet src/OpenGridiron.Cli/bin/Release/net10.0/OpenGridiron.Cli.dll exhibition-batch --games 100 --seed-start 1000 --quarter-seconds 900 --parallel 16 --coach baseline --json batch-100-baseline-900.json
```

Observed output:

```
EXHIBITION_BATCH games=100 completed=100 deadlocks=0 errors=0 coach=baseline completion=100.0% ppg=438.76 yards_rush=8.00 completion_pct=82.5% sack_rate=1.1% turnovers=2.37 penalties=20.54 plays=413.8 pass=218.5 rush=192.8
EXHIBITION_BATCH_SPECTRUM fg_under_40=0/0 (0.0%) fg_40_49=0/0 (0.0%) fg_50_plus=0/0 (0.0%) drive_plays=2.8 drive_seconds=19.2 td=130.71 fg=0.00 pat=0.00 two_pt=46.61 safety=0.02
EXHIBITION_BATCH_PERF wall_seconds=1076.026 games_sec=0.09 ticks_sec=27698 avg_game_ticks=298040 avg_game_seconds=4967.3 p50_us=400.0 p95_us=2400.0 p99_us=9800.0 live_ticks=13671596 digest=0cd5adca04ed7a39faddb8f526c962e076890e0284eb2fb7367b49212cb8132f
EXHIBITION_TEAM id=ironworks-forge games=50 wins=25 win_rate=0.500 ppg=441.16 papg=441.96 diff=-0.80
EXHIBITION_TEAM id=cascadia-timber games=50 wins=25 win_rate=0.500 ppg=433.68 papg=437.04 diff=-3.36
EXHIBITION_TEAM id=sunbelt-zephyrs games=50 wins=23 win_rate=0.460 ppg=434.68 papg=438.08 diff=-3.40
EXHIBITION_TEAM id=harbor-sentinels games=50 wins=27 win_rate=0.540 ppg=445.52 papg=437.96 diff=7.56
EXHIBITION_BATCH_OK games=100 completed=100 deadlocks=0 errors=0 coach=baseline wall_seconds=1076.026 digest=0cd5adca04ed7a39faddb8f526c962e076890e0284eb2fb7367b49212cb8132f
EXHIBITION_BATCH_JSON path=C:\Users\rexxs\AppData\Local\Temp\opencode\batch-100-baseline-900.json bytes=33814
```

The run completed all 100 games with zero lifecycle deadlocks, zero invalid games and no aggregate errors.
The game-index-ordered digest is stable evidence for the cohort; the JSON contains every per-game index, seed,
matchup, score, tick count and final state hash. The wall time is 17 min 56 s on this laptop CPU; the
per-live-tick percentiles are from 16 concurrent games and are therefore more pessimistic than the
single-game measurements in the performance section.

### 1,000 complete games, two-minute quarters

```powershell
dotnet src/OpenGridiron.Cli/bin/Release/net10.0/OpenGridiron.Cli.dll exhibition-batch --games 1000 --seed-start 3000 --quarter-seconds 120 --parallel 16 --coach baseline --json batch-1000-baseline-120.json
```

Observed output:

```
EXHIBITION_BATCH games=1000 completed=1000 deadlocks=0 errors=0 coach=baseline completion=100.0% ppg=60.00 yards_rush=8.00 completion_pct=82.2% sack_rate=1.1% turnovers=0.34 penalties=2.95 plays=57.4 pass=30.1 rush=27.0
EXHIBITION_BATCH_SPECTRUM fg_under_40=0/0 (0.0%) fg_40_49=0/0 (0.0%) fg_50_plus=0/0 (0.0%) drive_plays=2.7 drive_seconds=17.6 td=17.92 fg=0.00 pat=0.00 two_pt=6.24 safety=0.01
EXHIBITION_BATCH_PERF wall_seconds=1310.915 games_sec=0.76 ticks_sec=31287 avg_game_ticks=41014 avg_game_seconds=683.6 p50_us=400.0 p95_us=2500.0 p99_us=9500.0 live_ticks=18882714 digest=28a165fc5c696a6f798d2f3741edbc928a277f94c3dd6d989cbfaef2040aaf59
EXHIBITION_TEAM id=ironworks-forge games=500 wins=239 win_rate=0.478 ppg=59.44 papg=60.42 diff=-0.98
EXHIBITION_TEAM id=cascadia-timber games=500 wins=246 win_rate=0.492 ppg=60.71 papg=60.43 diff=0.28
EXHIBITION_TEAM id=sunbelt-zephyrs games=500 wins=249 win_rate=0.498 ppg=59.25 papg=59.00 diff=0.26
EXHIBITION_TEAM id=harbor-sentinels games=500 wins=266 win_rate=0.532 ppg=60.61 papg=60.17 diff=0.44
EXHIBITION_BATCH_OK games=1000 completed=1000 deadlocks=0 errors=0 coach=baseline wall_seconds=1310.915 digest=28a165fc5c696a6f798d2f3741edbc928a277f94c3dd6d989cbfaef2040aaf59
EXHIBITION_BATCH_JSON path=C:\Users\rexxs\AppData\Local\Temp\opencode\batch-1000-baseline-120.json bytes=312095
```

All 1,000 games reached Final with zero deadlocks and zero errors in 21 min 51 s. The JSON export contains all
1,000 index-ordered game records. These two-minute games are lifecycle and throughput evidence; they are not
used as the NFL calibration cohort because the configured quarter length is eight minutes rather than sixty.

## Distribution comparison against the 2024-2025 NFL reference

Reference bands used here are the 2024-2025 NFL regular-season ranges supplied for this ticket: points per team
per game 21-24, completion 65-69%, yards per rush 4.3-4.9, sack rate 6-8%, turnovers 1.2-1.4 per team per game,
penalties 5-6 per team per game, and field-goal percentages of about 95% under 40 yards, 78% from 40-49 and
68% from 50+.

| Metric | 100 regulation baseline games | 1,000 two-minute baseline games | NFL reference | State |
|---|---:|---:|---:|---|
| Points per team per game | 438.76 | 60.00 | 21-24 | Far above; scoring model/play calling not credible |
| Completion percentage | 82.5% | 82.2% | 65-69% | Above |
| Yards per rush | 8.00 | 8.00 | 4.3-4.9 | Above |
| Sack rate (sacks / pass attempts + sacks) | 1.1% | 1.1% | 6-8% | Far below |
| Turnovers per team per game | 2.37 | 0.34 | 1.2-1.4 | Above in regulation, below in short games |
| Penalties per team per game | 20.54 | 2.95 | 5-6 | Above in regulation, below in short games |
| Field goals under 40 yards | 0/0 | 0/0 | ~95% | Not exercised |
| Field goals 40-49 yards | 0/0 | 0/0 | ~78% | Not exercised |
| Field goals 50+ yards | 0/0 | 0/0 | ~68% | Not exercised |
| Touchdowns per game (both teams) | 130.71 | 17.92 | n/a | Implausible at regulation length |
| Two-point conversions per game | 46.61 | 6.24 | n/a | Default try is always two-point under the baseline coach |
| Kicked PATs per game | 0.00 | 0.00 | n/a | Not selected by the baseline coach |
| Drives per game (both teams) | 148.8 | 21.3 | n/a | Derived from plays / drive plays |
| Drive duration | 19.2 s | 17.6 s | n/a | Very short; explosive scoring dominates |
| Average game ticks | 298,040 | 41,014 | n/a | 4,967 / 684 simulated seconds including administration |

These are not calibration failures of the harness: every number is derived from committed match state and the
box score. They are the current behavior of the baseline authority and are intentionally recorded before any
tuning. The holdout seeds in `ExhibitionCalibrationTests` repeat the same invariant checks and non-degenerate
production checks; they are not used to fit thresholds.

Per-game penalty and turnover counts also need play-volume normalization. The regulation baseline sees 413.8
plays per game (both teams) versus roughly 120-130 in an NFL game, because a baseline drive lasts only 2.8 plays
and 19.2 seconds. Per 100 team plays, the baseline is about 9.9 penalties and 1.15 turnovers; the NFL reference
is about 8-9 penalties and 2 turnovers per 100 plays. The penalty count is therefore not as far from reference
per snap as the raw per-game number suggests; the real problem is the 3x play volume and explosive scoring. The
300-second test cohort (`ExhibitionCalibrationTests`, 16 regression and 8 holdout seeds) observed 6.41-6.50
penalties per team per game at 69-70 plays per team because the game is shorter, which is another reminder not
to compare raw per-game counts across different configured lengths.

## Baseline coach versus M6-05 situational coach

The baseline cohort passes no coach, so `ExhibitionFactory.Create` uses uniform pseudo-random legal play
selection and the default two-point try, and it never asks for a punt or field goal. The situational cohort
passes `SituationalCoach` built from the checked-in team tendencies, kicker/punter attributes and playbook
classification; no `OpponentAdaptationTracker` is attached. Both cohorts are regulation-length (900-second
quarters), seed starts differ, and each game is an independent `ExhibitionSessionBundle`.

Fifty situational regulation games (seed start 2000, 16-way parallel):

```
EXHIBITION_BATCH games=50 completed=50 deadlocks=0 errors=0 coach=situational completion=100.0% ppg=507.26 yards_rush=11.00 completion_pct=83.3% sack_rate=0.4% turnovers=2.52 penalties=0.19 plays=379.8 pass=232.0 rush=146.8
EXHIBITION_BATCH_SPECTRUM fg_under_40=28/30 (93.3%) fg_40_49=32/35 (91.4%) fg_50_plus=3/4 (75.0%) drive_plays=2.5 drive_seconds=17.4 td=144.68 fg=1.26 pat=139.26 two_pt=1.68 safety=0.02
EXHIBITION_BATCH_PERF wall_seconds=479.174 games_sec=0.10 ticks_sec=28935 avg_game_ticks=277299 avg_game_seconds=4621.6 p50_us=400.0 p95_us=2400.0 p99_us=9600.0 live_ticks=6130722 digest=fdbfd4588b39ebcab775ce26cf6d6e5b4715a072fab8b1bd0b6feb71f8065795
EXHIBITION_TEAM id=ironworks-forge games=25 wins=6 win_rate=0.240 ppg=485.24 papg=492.40 diff=-7.16
EXHIBITION_TEAM id=cascadia-timber games=25 wins=18 win_rate=0.720 ppg=512.96 papg=510.96 diff=2.00
EXHIBITION_TEAM id=sunbelt-zephyrs games=25 wins=14 win_rate=0.560 ppg=532.76 papg=525.76 diff=7.00
EXHIBITION_TEAM id=harbor-sentinels games=25 wins=12 win_rate=0.480 ppg=498.08 papg=499.92 diff=-1.84
EXHIBITION_BATCH_OK games=50 completed=50 deadlocks=0 errors=0 coach=situational wall_seconds=479.174 digest=fdbfd4588b39ebcab775ce26cf6d6e5b4715a072fab8b1bd0b6feb71f8065795
EXHIBITION_BATCH_JSON path=C:\Users\rexxs\AppData\Local\Temp\opencode\batch-50-situational-900.json bytes=18289
```

| Metric | Baseline (100 games) | Situational (50 games) | NFL reference |
|---|---:|---:|---:|
| Points per team per game | 438.76 | 507.26 | 21-24 |
| Completion percentage | 82.5% | 83.3% | 65-69% |
| Yards per rush | 8.00 | 11.00 | 4.3-4.9 |
| Sack rate | 1.1% | 0.4% | 6-8% |
| Turnovers per team per game | 2.37 | 2.52 | 1.2-1.4 |
| Penalties per team per game | 20.54 | 0.19 | 5-6 |
| Plays per game (both teams) | 413.8 | 379.8 | n/a |
| Touchdowns per game | 130.71 | 144.68 | n/a |
| Field goals made per game | 0.00 | 1.26 | n/a |
| Kicked PATs made per game | 0.00 | 139.26 | n/a |
| Two-point conversions per game | 46.61 | 1.68 | n/a |

The situational coach changes the shape of the game more than the scale: it chooses extra points instead of
two-point tries, attempts and makes field goals, and eliminates almost all penalties by selecting legal
formation-safe calls. It does not fix the underlying scoring, pass-rush or coverage calibration; scoring is
even higher because its choices are more aggressive with the current physical model. The 69 field-goal
attempts in 50 games are a useful first sample, but the 93.3% / 91.4% / 75.0% by bucket are not evidence that
the kicking model is calibrated; the scoring context still produces far too many short fields and the sample is
small.

The baseline penalty count includes formation-administration flags in the random play caller; a probe of the
checked-in victory formation produced repeated illegal-formation administration before a snap. The situational
run proves the penalty plumbing itself is not generating 20 flags per team per game, but 0.19 is equally
miscalibrated in the other direction. Both outcomes are useful M6-10 inputs: the validator must not reject a
legal checked-in play, and the coach must avoid actually illegal formations while still producing NFL-like
penalty rates from live contact and coverage.

## Full-game test evidence

The M6-09 tests are in `tests/OpenGridiron.Tests/Exhibition/`:

| Test | Lifecycle coverage |
|---|---|
| `RegulationGameReconcilesScoreClockDownsPhasesAndBoxScore` | Four quarters, halftime, second-half kickoff, two-minute boundary flag, clock stoppages, possession changes, first downs, accepted/declined penalties, score-versus-event reconciliation, quarter-score reconciliation, box-score yard identity, drive accounting |
| `KickoffReturnTouchdownAndExtraPointAreScoredAndLogged` | Kickoff return touchdown, kicked extra point, event and scoring totals |
| `ScrimmageTouchdownAndTwoPointConversionAreScored` | Scrimmage touchdown, two-point conversion, eight-point sequence |
| `FieldGoalAndPuntSpecialTeamsOutcomesAreResolved` | Field goal make and punt downed outcomes |
| `SafetyAwardsTwoPointsToTheDefenseAndFreeKicks` | Safety, defensive score and free kick |
| `DownAndDistanceProgressesAndTurnoverOnDownsFlipsPossession` | Downs 1-2-3-4, turnover on downs, possession flip |
| `PenaltyAcceptEnforcesAndDeclinePreservesThePreviousSpot` | Accept advances the spot; decline preserves the previous spot; both emit the right event |
| `InvalidCommandsAreRejectedWithoutMutatingState` | Wrong phase, unauthorized team, wrong tick, non-increasing sequence, no state mutation |
| `RematchResetsScoreClockEventsAndStatistics` | Match ID increment, score/clock/play reset, event clear and statistics reset |
| `OvertimeBothTeamsPossessAndADecisiveScoreWins` | Overtime entry, both possessions, winner |
| `TiedRegulationEndsTiedWhenOvertimeIsDisabled` | Tie result with no overtime entry |
| `OvertimeExpirationCanEndTiedAfterBothTeamsPossess` | Overtime coin toss, both possessions, 60-second overtime expiration and tie |
| `TwoMinuteWarningIsAdministeredAtTheWhistle` | Two warnings in the baseline host with a 180-second configured quarter |
| `ExactReplayMatchesEveryTickEventAndFinalBoxScore` | Tick hash, event projection, final score and exported JSON equality |
| `ExhibitionCalibrationTests` regression cohort | Fixed 16 seeds, zero invalid downs/clocks/score mismatches/yard mismatches, non-degenerate passing and rushing, both teams scoring, kickoffs active, bounded penalties, team differentiation |
| `ExhibitionCalibrationTests` holdout cohort | Fixed 8 seeds, same invariants, not used to tune thresholds |
| `ExhibitionPerformanceTests` | Full regulation tick percentiles and throughput, consecutive-game managed-memory growth, rematch memory growth |

Executed on the final commit:

```text
dotnet build OpenGridiron.sln -c Release
    0 Warning(s)
    0 Error(s)

dotnet test OpenGridiron.sln -c Release
Passed! - Failed: 0, Passed: 1418, Skipped: 0, Total: 1418, Duration: 4 m 26 s
```

The two calibration cohorts print their derived distributions; the assertions use only fixed thresholds written
from the reference bands and the regression cohort, with the holdout cohort left as an independent check:

```text
regression: games=16 completed=16 ticks=1617525 ppg=151.81 points_home=2456 points_away=2402 completion=85.2% yards_rush=7.00 sack=0.9% turnovers=0.72 penalties=6.41 plays=69.8 kickoffs=746 punts=0
regression: team=ironworks-forge games=8 wins=4 diff=-8.00
regression: team=cascadia-timber games=8 wins=5 diff=14.00
regression: team=sunbelt-zephyrs games=8 wins=2 diff=-26.00
regression: team=harbor-sentinels games=8 wins=5 diff=20.00
holdout: games=8 completed=8 ticks=796072 ppg=145.00 points_home=1136 points_away=1184 completion=85.4% yards_rush=6.39 sack=1.1% turnovers=0.69 penalties=6.50 plays=69.2 kickoffs=355 punts=0
holdout: team=ironworks-forge games=4 wins=2 diff=-18.00
holdout: team=cascadia-timber games=4 wins=1 diff=-40.00
holdout: team=sunbelt-zephyrs games=4 wins=3 diff=66.00
holdout: team=harbor-sentinels games=4 wins=2 diff=-8.00
```

Both cohorts are 300-second configured games (the suite keeps them bounded; the CLI regulation cohort above is
900 seconds). Zero games failed to terminate, zero invalid downs, zero negative clocks, zero score/event
mismatches and zero total-yards identity mismatches were observed. Both passing and rushing production are
non-zero, both teams score across the cohort, kickoffs are active, penalties stay inside the bound, and the win
counts and point differentials differ across the four teams. Punts remain zero under the baseline coach, which
is itself a calibration finding rather than a test failure.

## Performance and memory evidence

Single-threaded full regulation game measured by `ExhibitionPerformanceTests` on the final commit:

```text
full_game: ticks=298322 plays=718 wall_seconds=51.793 ticks_sec=5760 games_sec=0.0193 live_ticks=135562 p50_ms=0.298 p95_ms=0.557 p99_ms=1.373
```

The percentiles include only ticks that began in `LivePlay`; administrative and play-selection ticks are
excluded. The full game is 298,322 committed ticks (4,972 simulated seconds) at 5,760 ticks/s on one core.

Managed memory across three consecutive full games and two rematches:

```text
consecutive game=0 managed_bytes=11780608 delta=2273768
consecutive game=1 managed_bytes=11787536 delta=2280696
consecutive game=2 managed_bytes=11774824 delta=2267984
consecutive growth_bytes=2280696 baseline_bytes=9506840
rematch=0 managed_bytes=11765472 delta=2728 match=2
rematch=1 managed_bytes=11765808 delta=3064 match=3
```

After forced full collection, managed memory grows about 2.28 MB from the first game to the steady state and
then stays flat across the next two games (the small delta is process-wide bookkeeping, not a per-game leak).
Rematches add only about 3 KB over the post-game baseline after the match ID advances from 1 to 2 and 3. The
tests assert a generous bounded window (negative 64 MB to positive 96 MB) so they verify the absence of
unbounded growth without being sensitive to runtime noise.

Parallel-batch performance is lower per core because 16 games contend for the 8 physical cores and shared
memory bandwidth: 27,698 ticks/s at regulation length and 31,287 ticks/s for the 1,000 two-minute games,
with p50/p95/p99 live-tick durations of 400/2,400/9,800 microseconds and 400/2,500/9,500 microseconds
respectively. The single-game measurement is the representative tick cost; the batch measurements include
concurrency and are reported as the harness's actual wall-clock evidence.

## Findings and M6-10 tuning targets

The baseline path is `ExhibitionFactory.Create(config)` without an `ISituationalAiCoach`. Its play selection is
uniform pseudo-random from the loaded scrimmage playbook, it never selects a punt or field goal, and the default
try remains a two-point scrimmage attempt. This context is essential for reading the distributions below; it is
not the intended M6-05 product behavior. The `--coach situational` runs use `SituationalCoach` with the checked-in
team tendencies, kicker/punter attributes and playbook classification, but without an
`OpponentAdaptationTracker` (the harness does not own opponent-adaptation state).

Findings to carry into M6-10:

1. Scoring is far above the NFL reference: 438.76 (baseline) and 507.26 (situational) points per team per game
   against 21-24. The single-game summary shows many one-play 65-yard touchdown drives and 4,200+ total yards per
   team. Explosive plays, tackling, coverage and full-field alignment need calibration before play calling alone
   can close this gap.
2. Completion percentage is 82.5% / 83.3% against 65-69%, and yards per rush is 8.00 / 11.00 against 4.3-4.9.
   Coverage leverage, pass rush, run fits and pursuit angles need to become credible.
3. Sack rate is 1.1% / 0.4% against 6-8%. Pass-rush/blocking interactions, pressure timing and quarterback
   decision pressure need work; the situational coach does not change the physical matchup.
4. Baseline penalties are 20.54 per team per game, far above 5-6, and several are formation-administration
   artifacts. The situational coach produces 0.19 penalties per team per game, far below the reference, so
   neither cohort is calibrated. Foul detection thresholds, legal-formation fixtures and live-block/holding
   evidence need review.
5. The baseline never punts, attempts a field goal or attempts a kicked PAT. The situational coach attempts 69
   field goals in 50 games and converts nearly every touchdown to a kicked PAT, so the special-teams path is
   exercised and testable; the percentages are not yet calibrated because the scoring context is unrealistic.
6. `ExhibitionGameProgression` sets `TwoMinuteWarningTriggered` before `ExhibitionMatch.CheckWarning` observes the
   boundary, so `ExhibitionFactory` games do not emit the `TwoMinuteWarning` event. The clock flag and quarter
   boundaries are correct; the baseline host (`BaselineGameProgression`) emits two warnings and is covered by
   `TwoMinuteWarningIsAdministeredAtTheWhistle`. This needs an M6-10 (or M6-03 follow-up) fix if the event stream
   is to be authoritative for presentation and broadcast.
7. Kicks resolved from `PreSnap` do not start the game clock because only a scrimmage `Snap` sets
   `GameClock.Running`. A scripted kick-only overtime coach can therefore keep an overtime period alive without
   consuming clock. Scoring overtime outcomes terminate correctly, but timeout/tie handling must be tested against
   a kick-heavy situational coach in M6-10.
8. The physics and statistics are deterministic: identical configuration produced identical tick hashes, event
   projections and box-score JSON in the explicit replay test and the `exhibition-replay` command.
9. The box-score yard identity and score-versus-event reconciliation held for every sampled game and every
   calibration seed; the harness found no invalid downs, negative clocks or lifecycle deadlocks.

## Acceptance mapping

| M6-09 requirement | Evidence |
|---|---|
| Headless single game, summary, JSON | `exhibition` output and JSON file above |
| Deterministic exact replay | `exhibition-replay` output and `ExactReplayMatchesEveryTickEventAndFinalBoxScore` |
| Parallel seeded batch across four teams | 100 regulation and 1,000 short complete games; deterministic index-ordered aggregation and digest |
| Full-game lifecycle and invariants | 14 lifecycle tests plus 16 regression and 8 holdout calibration seeds |
| Calibration against NFL references | Comparison table and gap list above |
| Performance and bounded memory | Test and batch percentile/throughput/memory evidence above |

All 100 regulation baseline games, 50 situational regulation games and 1,000 two-minute baseline games completed
with `deadlocks=0 errors=0`; the full solution build is warning-free and the full test suite passes 1,418 tests.
The measured gaps and known simulation-side limitations are listed in the findings section above.
