# M5 practice session measurements

Headless evidence for the M5 practice sandbox slice. All figures are from executed runs on the integration
branch (`integration/m3-contact`, M5 line); none are estimated.

## Commands

```powershell
dotnet run --project src/OpenGridiron.Cli -c Release -- practice --plays 100 --seed 7
dotnet run --project src/OpenGridiron.Cli -c Release -- play --shell man    --seed 42 --output play-man.json
dotnet run --project src/OpenGridiron.Cli -c Release -- play-verify play-man.json
dotnet test tests/OpenGridiron.Tests/OpenGridiron.Tests.csproj -c Release
```

## Session evidence (executed)

`practice --plays 100 --seed 7`:

```
PRACTICE_SESSION_OK plays=100 pass_plays=60 run_plays=40 throws=60 interceptions=20 downs=40 fumbles=6 ticks=24793
```

No rep failed to terminate; the run covers five offensive concepts (three pass, two designed quarterback runs)
against three defensive calls rotated deterministically, with unique seeds per play.

A ten-play session at seed 42 (all five concepts exercised twice):

```
PRACTICE_SESSION_OK plays=10 pass_plays=6 run_plays=4 throws=6 interceptions=3 downs=4 fumbles=0 ticks=2144
```

Play-command replay evidence:

```
PLAY_REP decision=Throw target=3 outcome=PracticeRepEnded ticks=480 sha256=a31380bb55e89107315bb05b9b95001e5783a9d8736be8cadee953d6ee3799f8
PLAY_VERIFY_OK decision=Throw target=3 outcome=PracticeRepEnded ticks=480 sha256=a31380bb55e89107315bb05b9b95001e5783a9d8736be8cadee953d6ee3799f8
```

Three-shell gate rehearsals: Man, Cover2 and Cover3 each recorded and verified (`PLAY_VERIFY_OK`) inside
`scripts/test-play.ps1`, which completes with `OPENGRIDIRON_PLAY_OK` including the headless Godot play check.

## Gate status

| M5 gate item | State | Evidence |
|---|---|---|
| 22 players, 100 consecutive AI plays per seed cohort without hangs or invalid state | Pass | `PRACTICE_SESSION_OK plays=100`; suite test `PracticeSessionRunsOneHundredPlaysWithoutFailure` |
| Human can play offense and defense in repeatable drills | Partial | M2 passing drill (QB human), M3 contact drills (carrier/defender human), M4 play mode (human QB movement and throws). Defender control in the 11v11 play is deferred: the drill binds only controller 1, so no ownership exists to hand to the human. |
| 10-minute manual session without crash | Outstanding | requires human playtest |
| Performance baseline | Pass | M3 live contact p95 ≤ 99.7 µs; M4 plays 480-500 ticks at the same pipeline cost; gate pacing ~10.9 µs/tick for the 10k-tick movement drill |

## Limitations

- Play selection and the result HUD are client presentation; the authority is `PlayDrill`/`PracticeCli`.
- Designed quarterback runs only; no handoff, lateral, sack or boundary officiating (M6).
- Coverage is scripted policy; no route prediction or disguise.
- Human gameplay acceptance remains outstanding; the client session is verified headlessly.
