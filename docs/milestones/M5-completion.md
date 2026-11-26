# M5 completion report — playable 11v11 practice sandbox

See the [M5 gameplay quality pass](M5-gameplay-quality.md) for the follow-up implementation and current validation. This report records the original integration baseline.

**Milestone:** M5 | **Branch:** `integration/m3-contact` (M2→M3→M4→M5 line)
**Baseline:** M4 completion `837e944` (887-test suite, `OPENGRIDIRON_PLAY_OK`)
**Date:** 2026-11-26

## 1. Executive summary

M5 turns the M4 11v11 play into a repeatable practice session: pre-snap play selection over a five-concept
offense (three pass, two designed quarterback runs) and three defensive calls, snap, live authority play,
whistle, a committed result HUD, and next-play rotation with a bounded session. The same session runs headless
(`practice` CLI) and interactively (`--play` in Godot) over the identical `PlayDrill` authority. One hundred
consecutive scripted plays execute without a hang or invalid state. Human quarterback movement and throws are
honoured by the authority (a defect where the policy overwrote commanded slots was found by the presentation
delegate and fixed with a regression test). Defender control in the 11v11 play is deferred because the drill
binds only the quarterback controller; real defender ownership needs an authority binding change. Human
playtest of the ten-minute session gate remains outstanding.

## 2. Work package status

| Package | Status | Evidence |
|---|---|---|
| M5-01 practice controller | Partial (see limitations) | play selection, session rotation, result HUD, human QB movement/throw; defender control deferred |
| M5-02 teams and playbook | Complete for the practice slice | 5 offense concepts (3 pass, 2 run) + 3 defense calls, versioned fixtures, loader digests |
| M5-03 pre-snap/live/whistle/reset | Complete | tick-zero pre-snap held until snap; whistle from committed events; R resets with the next selected play |
| M5-04 core football actions | Partial | pass, catch/contest, run, block, tackle, turnover and fumble paths exercised; handoffs, sacks and special teams deferred to M6 |
| M5-05 controls/HUD/replay | Complete (headless) | keyboard/gamepad bindings, film overlay, result chips, play/play-verify |
| M5-06 scenarios and performance | Complete (automated) | `PRACTICE_SESSION_OK plays=100`; practice CLI tests; perf baseline from M3/M4 |

## 3. Executed evidence

```
PRACTICE_SESSION_OK plays=100 pass_plays=60 run_plays=40 throws=60 interceptions=20 downs=40 fumbles=6 ticks=24793
OPENGRIDIRON_PLAY_CHECK_OK shells=3 plays=3 assignments=22 passes=3
OPENGRIDIRON_PRACTICE_SESSION_OK plays=3 ended=3 selection=5
OPENGRIDIRON_PLAY_REP shell=Man ticks=480 ended=True passes=1 ... (Cover2, Cover3)
PLAY_VERIFY_OK ... (three shells, identical hashes and events)
dotnet test ... -c Release  ->  888/888 passed
scripts/test-play.ps1       ->  OPENGRIDIRON_PLAY_OK
```

Full-play scenario evidence (M4-05 suite): 30/30 terminal reps, 22 assignment rows every tick, 30/30 pass
releases, max per-tick displacement 0.158 m, no bounds violations.

## 4. Controls (client session)

`[` `]` cycle offense; `{` `}` cycle defense; Enter/A snap; WASD/left stick move the quarterback; Space/A throws;
Q/E cycles the human throw target; Tab cycles focus (QB / carrier / defender, camera only for defenders);
R next play (or restart after the bounded session); C camera, V film/contact/log overlays, B capsule, P pause,
Period single-step.

## 5. Known limitations

- Defender and non-quarterback ball-carrier control is focus/camera only; the drill binds controller 1 to the
  quarterback. A real fix requires an authority controller binding (proposed M5 follow-up ticket).
- Pre-snap is the authority's tick-zero state held until the snap; no pre-snap motion or audibles.
- No handoff/lateral (designed quarterback runs only), no sacks by rule (downs occur by contact), no boundary or
  special-teams officiating; M6 scope.
- Coverage remains scripted policy; no matchups, disguise or blitz packages.
- Human playtest of the 10-minute session gate and visual acceptance of the film overlay are outstanding.

## 6. Acceptance matrix (M5 gate)

| Criterion | State |
|---|---|
| 22 players, 100 consecutive AI plays per seed cohort without hangs/invalid state | Pass |
| Human can play offense and defense in repeatable drills | Partial: offense (QB) in passing/play modes and both sides in the M3 contact drills; defender control in the 11v11 play deferred |
| 10-minute manual session without crash | Outstanding (requires human playtest) |
| Performance baseline captured | Pass (M3/M4 measurements) |

## 7. Handoff to M6

M6 (exhibition game/public alpha) needs downs/distance/clock/scoring rules and officiating (down-by-contact,
incomplete versus fumble, boundaries), special teams, teams/rosters content, menus and playback UX, and
statistical calibration. The M5 session and play fixtures are the intended harness; see
[ROADMAP-STATUS.md](ROADMAP-STATUS.md) for the proposed M6 ticket breakdown.
