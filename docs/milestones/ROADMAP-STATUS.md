# Roadmap status and handoff (M0–M5)

**Branch line:** `integration/m3-contact` carries the M2→M3→M4→M5 integration stack.
**Last verified:** M4 complete at `837e944`; M5 headless evidence at `ce19ca6`.
**Suite:** 887/887 Release tests before the M5 client session landed; M3 gate `OPENGRIDIRON_CONTACT_OK`, M4
gate `OPENGRIDIRON_PLAY_OK` (including the headless Godot play check).

| Milestone | State | Gate evidence | Outstanding |
|---|---|---|---|
| M0 foundation | Complete | M0-09 gate, 100k-tick kernel, replay hashes | — |
| M1 locomotion | Complete | `OPENGRIDIRON_LOCOMOTION_OK`; 30/60/120 FPS parity; rig review | founder controller feel |
| M2 passing | Complete | 492-test baseline, `OPENGRIDIRON_PASSING_OK` | human feel; bullet dispersion calibration finding |
| M3 contact | Complete | 719-test era + review fix cycles; `OPENGRIDIRON_CONTACT_OK`; two independent review passes resolved | human visual acceptance (wrap/drag visuals) |
| M4 intelligence | Complete | `OPENGRIDIRON_PLAY_OK`; read-variation proofs; assignment-blind policies | human review of film overlay/play feel |
| M5 practice sandbox | In progress (headless done) | `PRACTICE_SESSION_OK plays=100`; play/verify; M5 measurements | M5 client session (running); human playtest |

## M5 remaining scope (this session)

- Client play selection, snap/whistle/result HUD, session rotation and reset (delegate in flight).
- Human playtest for the 10-minute session gate.

## M6 and beyond (not started; recommended tickets)

M6 (exhibition game/public alpha) requires: downs/distance/clock/scoring rules; penalty adjudication; special
teams (kickoff, punt, field goal, PAT, conversions); teams, rosters, menus and save/replay export; officiating
facts (down-by-contact, incomplete vs fumble, boundaries) replacing the M3 practice policies; statistical
calibration against selected reference distributions. Recommended decomposition: M6-01 rules/kernel state
machine and officiating handoff from M3; M6-02 special teams; M6-03 teams/rosters/playbooks content; M6-04
menus/UX and HUD; M6-05 game-loop scenarios and calibration harness; M6-06 integration gate and alpha report.

M7 (presentation/film room), M8 (networked play), M9 (franchise), M10 (SDK/modding), M11 (ecosystem), M12
(release) remain as planned; the M4 policy/film-layer groundwork and the M3 event/debug vocabulary are the
intended foundations for M7's film room and M8's snapshot replication.

## Standing calibration findings carried forward

- M2 bullet passes resolve incomplete at 0 % catch across hands levels (M2-04 provisional dispersion).
- M3 front-quarter contact at full carrier sprint is broken 100 % (credible but untested in real play).
- M3 down-moment fumbles cannot be returned under the practice whistle policy (M6 officiating replaces it).
- M4 reads are stable within a shell across seeds; shell sensitivity is demonstrated, not broad seed variance.
- Per-tick contact allocation ~10.8 KB/live tick (snapshot publication dominated); M4+ optimization deferred.

## Verification commands

```powershell
dotnet test tests/OpenGridiron.Tests/OpenGridiron.Tests.csproj -c Release
./scripts/test-contact.ps1   # M3 (chains M0–M2)
./scripts/test-play.ps1      # M4 + practice session (chains M3)
dotnet run --project src/OpenGridiron.Cli -c Release -- practice --plays 100 --seed 7
```
