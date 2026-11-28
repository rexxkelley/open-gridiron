# Play-caller information

This note covers [formation details and play usage #8](https://github.com/rexxkelley/open-gridiron/issues/8) and [offensive personnel and previous matchup #10](https://github.com/rexxkelley/open-gridiron/issues/10). The caller only reads committed projections. It never writes match state, and it never reads the opponent's live call.

## What the caller shows

- **Formation pills** show the playbook count for each group, for example `Shotgun (9)`. The filter key stays the group name, so existing navigation and checks are unchanged.
- **Inspector usage** for the focused play shows calls this game, official yards per play (gained on offense, allowed on defense) and nullified downs. It also shows formation-group usage (calls and share of this side's calls) and up to three key players with current stamina and condition band. On offense the key players are ball carriers, then the QB, then route runners by depth, then other skill players. On defense they are rushing second-level defenders, then man defenders. These come from `PlayCallerPublicInfo.KeyPlayers` on the same lineup preview the condition line uses.
- **Defensive pre-call line.** Before the defense calls, it sees `PlayCallerPublicInfo.ForDefense`. This gives the personnel grouping on the field (for example `11 PERSONNEL · 1 RB · 1 TE · 3 WR`), the kickoff or try phase, or "offense in huddle". The projection has no string members, so it can't carry a play ID, name or formation label. Two calls with the same personnel produce identical output.
- **Last play strip** shows both executed calls with diagrams, the down and distance, and the official result. Kicks show the kicking and return units. The calls come from `ExhibitionStatsRecorder.GetLastExecutedCall()`.

## Counting semantics

The recorder captures the calls from `ExhibitionCommit.Before` on the ruling tick. That snapshot holds the authority's selection after any accepted audible. The record exists only after the ruling, so the next huddle's selections never appear in it.

| Field | Counts |
| --- | --- |
| `Calls` | Every snapped scrimmage down that ran the call, including downs nullified by an accepted penalty |
| `NoPlays` | The subset of `Calls` ruled no play |
| `OfficialPlays` | `Calls − NoPlays`. Excludes kicks, tries and nullified downs, as `TeamGameStats.Plays` does |
| `TotalYards` | The offense's box-score yardage delta for that down (net passing + rushing). Penalty yards are never added |

A dead-ball foul before the snap (no history and a no-play ruling) is ignored. Neither call ran, so it isn't the "last play" either. Kickoffs, punts, field goals and tries update the last-play strip but not call usage.

Totals reconcile by construction. For each team, offensive `OfficialPlays` and `TotalYards` summed over calls equal `TeamGameStats.Plays` and `TotalYards`. The opponent's defensive usage sums to the same values. `PlayCallLogTests.FullAiGameCallUsageReconcilesWithTheBoxScoreAndPreviousCallMatchesTheRuling` checks this over a full seeded AI game and against the `Plays` row of the text match report.

## Verification

```bash
dotnet test tests/OpenGridiron.Tests -c Release --filter 'FullyQualifiedName~PlayCallLogTests|FullyQualifiedName~ExhibitionStatsRecorderTests'
```

Run `Godot --path src/OpenGridiron.Client -- --exhibition-capture <dir>` to render `04b_play_caller_last_play.png` (the caller after an audibled scrimmage down) and `04c_defense_caller_personnel.png` (the defensive caller with only personnel shown).

The headless `--exhibition-check` run includes the `PlayCallerChecks` additions: pill counts, offense inspector usage, and defensive personnel without leakage.

Manual, controller only: start an exhibition with both teams human. On offense, press RB to open Formation and confirm the pill counts. Focus a play and read the usage, formation and key-player lines. Call `Shotgun Slants`. On the defensive caller, confirm the orange line shows `11 PERSONNEL` and no play or formation name. After the snap and ruling, the next caller's last-play strip shows both executed calls with diagrams. Repeat with an audible in pre-snap and confirm the strip names the audibled play.
