# M6 AI difficulty and concept-aware play calling

Exhibition has an adjustable difficulty for each computer-controlled team: Rookie, Pro, All-Pro and Legend. The situational coach now reads concepts, roster matchups and in-game film. The AI quarterback reads the safeties after the snap. All of it stays intent-only: the coach picks a call ID and the quarterback picks a target. The authority still decides every outcome.

## Choosing a difficulty

- **Client:** the exhibition setup screen has a **Difficulty** button that cycles Rookie, Pro, All-Pro and Legend. The level applies to whichever team the computer controls.
- **CLI:** `exhibition`, `exhibition-batch` and `exhibition-replay` accept `--difficulty`, `--home-difficulty` and `--away-difficulty` ([CLI reference](../cli.md#m6-exhibition-ai-difficulty)).
- **Contract:** `ExhibitionConfig.HomeDifficulty` and `AwayDifficulty` take an `AiDifficulty` value (`Rookie = -1`, `Pro = 0`, `AllPro = 1`, `Legend = 2`). Pro is the default and is omitted from JSON when written, so a config without a difficulty has the same state hash as an explicit Pro config. `Validate` rejects undefined values. A human-controlled side always plays at Pro, whatever its configured level.

## What a level changes

| Level | Decision ratings | Technique ratings | Risk | Concept | Matchup | Scouting trust | Film results |
|---|---:|---:|---:|---:|---:|---:|---:|
| Rookie | −45% | −7% | +0.18 | 0.1 | 0.2 | 0.35 | 0.2 |
| Pro | 0 | 0 | 0 | 0.6 | 0.6 | 1.0 | 0.6 |
| All-Pro | +30% | +12% | −0.04 | 0.9 | 0.85 | 1.15 | 0.9 |
| Legend | +55% | +22% | −0.08 | 1.2 | 1.0 | 1.3 | 1.2 |

- **Decision ratings** are awareness, reaction speed, vision and technique discipline. **Technique ratings** are:
  - Quarterback: accuracy, moving accuracy, mechanics, footwork and anticipation.
  - Receivers: hands and tracking.
  - Everyone: tackle, block and shed technique, contact anticipation and ball security.
- Both shifts are proportional. A positive shift moves each rating that fraction of the way toward 1, and a negative shift scales it toward 0. Every player keeps their rank on the roster, and every value stays in range.
- **Body ratings never change:** mass, speed, acceleration, braking, turn rate, strength, balance, contact stability, reach, grip, momentum and arm strength. The master plan defines difficulty as opponent skill and decisions, never hidden physics boosts.
- The remaining columns are exponents on bounded coaching multipliers, described below. At 0 a layer is off, and at 1 it applies as authored.

## Coaching knowledge

Each layer multiplies the situational coach's existing call weights by a bounded factor, raised to the level's weight. Calls are still sampled, so no level is fully predictable. Inputs are public: the situation, both rosters' scouting grades, each opponent's coaching identity and the committed film of the current game. No layer sees an unrevealed call.

### Concepts

`CallConcepts` classifies each authored call from its routes, carries and concept:

- **Offense:** quick game, deep, man beater, zone beater, middle of field, single-high beater, screen, play-action, RPO, inside, gap or perimeter run, misdirection and quarterback run. Each call also gets a film family.
- **Defense:** shell (zero, single-high, two-high or prevent), man, blitz (five or more rushers), simulated pressure (four rushers with a dropping lineman or a rushing defensive back) and heavy box.

The offense expects a coverage mix from the situation, the opponent's blitz identity and its film. The defense expects an offensive mix from the pass expectation, the opponent's identity and its film. A fit table scores each call against that expectation.

The fit table keeps only rules that football theory and the engine agree on, measured below:

- Deep shots, single-high beaters and play-action against a single-high shell, and away from two deep safeties.
- The quick game against two-high.
- Screens, RPOs and deep shots against pressure.
- Runs against man and zero coverage, whose defenders turn their backs to the ball.
- Tight man coverage against the pass.

Man beaters against man and middle-of-field concepts against two-high are classified but carry no prior, because the current engine does not reward them. The film layer still finds them if they work in a given game.

Prevent is penalized everywhere except protecting a lead in the last 60 seconds of a half. On third and 12 or longer it conceded conversions at 42%, against about 25% for other calls.

### Roster matchups

`TeamStrengthProfile` grades each roster's starters against fixed league reference values. The offense units are passing, deep threat, run game, protection, quarterback mobility and edge speed. The defense units are pass rush, run defense, coverage, deep coverage and pursuit. The coach uses offense-minus-defense edges in two ways:

- They move the run/pass mix by up to 8 points.
- They weight calls toward the roster's better units. For example, deep shots go up against a slow secondary and quick throws go up behind a line that cannot protect.

Defensive matchup effects are kept small, so a coordinator's pressure and coverage identity still shows.

### In-game film

`GameFilmLedger` builds film from committed plays only:

- Each offense's calls and success by family. Success means at least 40% of the distance on first down, 60% on second, and the line to gain on third or fourth.
- Each defense's coverage traits, and how often offenses beat each coverage family.

Weights decay by 0.9 per play. Coaches use the film three ways:

- Go back to offensive families that are working, and lean the run/pass mix toward the better-working side.
- Expect what the opponent has been showing.
- On defense, move off coverage families that are being beaten.

### Quarterback read

After the snap, the AI quarterback reads the shell from committed positions: zero, middle closed or middle open. That read nudges target ranking toward the routes that beat the shell, scaled by the quarterback's awareness. Against zero coverage, the whole progression is live at once, because the ball has to come out now. Receiver hands and tracking also nudge the ranking toward the play's surer catchers. The throw-window threshold still uses the raw separation score, so neither nudge can force a throw into coverage.

## Measurements

All runs are on macOS arm64 with .NET 10 and a Release build, using `exhibition-batch --games 64 --seed-start 6000 --quarter-seconds 300 --parallel 10 --coach situational`. Each pairing runs once in each home/away order, so every row covers 128 games across the four-team rotation. Points per game is the average for each side.

| Pairing | Wins | Points per game |
|---|---:|---:|
| Pro vs Rookie | 83–45 (65%) | 46.0 to 40.2 |
| All-Pro vs Pro | 69–59 (54%) | 44.8 to 41.7 |
| Legend vs All-Pro | 78–50 (61%) | 45.3 to 41.7 |
| Legend vs Rookie | 113–15 (88%) | 52.1 to 32.7 |
| Pro vs Pro (home/away) | 33–31 | 46.8 to 44.7 |

These are the numbers after the [football fidelity calibration](M6-football-fidelity-calibration.md). The Pro vs Pro batch line read: 45.73 points per team, 67.2% completions, a 7.0% sack rate, 1.20 turnovers and 109 plays. Every batch completed with zero deadlocks and zero errors.

Before calibration, the same ladder read 85–43, 86–42, 78–50 and 121–7. Pro vs Pro then scored 53.4 points per team with a 15.6% sack rate. All-Pro over Pro narrowed because technique-driven sacks had carried much of that gap.

### How the ladder was found

1. **The first design inverted the ladder.** It sharpened call weights by an exponent per level. Rookie beat Legend 72–56 and by 2.9 points per game.
2. **Isolating the levers found the cause.**
   - Decision ratings and risk alone moved results by about 0.1 points per game.
   - Coaching alone made Legend 4.0 points per game worse.
   - Sharpening amplified the base coach's habits, not its knowledge. Legend called prevent on 19% of snaps against Rookie's 14%. Prevent was the engine's weakest call, allowing 59% success.
   - The sharpening exponent was removed.
3. **A knowledge-only Legend was better, but only slightly.** With the fit table restricted to measured rules, prevent discipline and defensive self-scouting, Legend beat Rookie by 1.1 and Pro by 1.9 points per game. That is within noise for 128 games. This was measured before two final refinements: the 60-second prevent window and the goal-line box exception.
4. **Technique ratings separate the levels.** In this engine the play call and decision ratings move results far less than execution does, so the technique shift was added. Rookie at −8% with Legend at +30% produced 25% sack rates in mismatches. The levels above are the softened setting.

### Coverage evidence

The fit-table evidence below comes from 30,757 scrimmage snaps in 288 AI games, logged by an uncommitted harness. The games were 96 each of Pro vs Pro and Legend vs Rookie in both orders, under the first design. After excluding prevent, goal-line calls, kneels, spikes and distances outside 1–15 yards, 21,069 snaps remained. The coach's choices change which snaps appear, but outcomes come from the same engine. Each cell is a difference-in-differences of success rate. It shows how much a concept's success changes when the look is present, minus the same change for every other call.

| Concept | Man | Two-high | Single-high | Zero | Blitz | Sim |
|---|---:|---:|---:|---:|---:|---:|
| Man beater | −0.075 | +0.059 | −0.020 | −0.182 | −0.070 | +0.102 |
| Middle of field | −0.071 | −0.016 | +0.025 | −0.054 | +0.017 | +0.073 |
| Single-high beater | −0.136 | −0.054 | +0.063 | −0.053 | +0.040 | +0.024 |
| Quick game | −0.046 | +0.093 | −0.052 | −0.170 | −0.088 | +0.071 |
| Deep | −0.058 | −0.084 | +0.085 | −0.036 | +0.061 | +0.037 |
| Screen | −0.199 | −0.113 | +0.146 | −0.198 | +0.146 | −0.003 |
| Play-action | +0.021 | −0.097 | +0.074 | +0.090 | +0.050 | −0.006 |
| RPO | +0.141 | −0.112 | +0.044 | +0.306 | +0.097 | −0.158 |
| Inside run | +0.060 | −0.038 | +0.005 | +0.166 | +0.032 | −0.072 |
| Gap run | +0.182 | +0.025 | −0.014 | −0.044 | +0.057 | −0.262 |
| Perimeter run | +0.091 | −0.079 | +0.020 | +0.279 | +0.081 | −0.067 |

The calibration re-measured this table on 14,958 snaps from the calibrated engine ([table](M6-football-fidelity-calibration.md#coverage-evidence-after-calibration)). The excluded rules are still not reproduced, so the fit table is unchanged.

## Engine findings for gameplay owners

These are engine behaviors that differ from football expectations. The coach does not compensate for them, and each is a candidate calibration ticket:

- Crossers, slants and bunch releases do no better against man than against zone. The quick game does worse against five-man pressure, and simulated pressure does not slow it down. Both are still true after calibration.
- Prevent concedes about 42% of conversions on third and 12 or longer.
- Scoring is high at every level. After calibration, Pro vs Pro averages 46 points per team at NFL play counts, mainly because receivers are too open at intermediate depth. The sack rate is now 7.0%, and about 15% in Legend vs Rookie, down from 15.6% and about 22%. See the [calibration findings](M6-football-fidelity-calibration.md#findings-for-the-next-calibration).
- Single calls differ widely in success: `shotgun-drive` reached 64% and `singleback-post-corner` 27% in Pro play. Defensive calls range from 11% to 54% allowed, outside prevent. These were measured before calibration.

## Compatibility

- **Contract:** the change is additive. A config without difficulty fields hashes the same as an explicit Pro config.
- **Pro behavior changed:** Pro now runs the concept, matchup and film layers, and the AI quarterback's safety read and receiver trust. Exhibition hashes for a fixed seed differ from earlier builds. The calibration, replay and exhibition suites pass on this build.
- **CLI output:** `EXHIBITION_OK` and `EXHIBITION_REPLAY_OK` add a `difficulty=home/away` token, and batches print `EXHIBITION_BATCH_SIDES`. No test or tool parses the old lines.

## Tests

`tests/OpenGridiron.Tests/Strategy/AiDifficultyAndConceptTests.cs` covers:

- **Profiles and config:** level profiles, rating application (physical ratings unchanged), AI-only scope, config serialization and validation.
- **Classification:** offensive and defensive call classification, and that every call has a concept.
- **Fit tables:** the offense and defense fit rules.
- **Coach responses:** film response to the shell, going back to what works, answering deep shots, moving off a beaten coverage, prevent discipline, deep shots against a slow secondary, call entropy by level, and determinism.
- **Quarterback:** the post-snap safety read.
- **Exhibition hashes:** default and Pro hashes match, and other levels change the game deterministically.

The Godot `--exhibition-check` asserts the setup screen's default, cycle and wrap.

## Limitations

- **Coaching knowledge is a small lever in this engine.** The technique shift carries most of the separation between levels, and coaching adds about 1–2 points per game.
- **Film is per game.** Coaches carry nothing between games.
- **The fit table is tuned to the current engine.** If calibration fixes the findings above, rerun the coverage evidence and add back the football rules the engine then reproduces.
- **4th-down, two-point and clock decisions are unchanged by difficulty.** About three quarters of drives score in this engine, so those decisions have little leverage today.
- **The ladder was measured with 20-minute games.** Regulation-length ladders were not run.
