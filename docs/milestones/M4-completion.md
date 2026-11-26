# M4 completion report — football intelligence and strategy

**Milestone:** M4 | **Branch:** `integration/m3-contact` (M2→M3→M4 integration line) | **Tip:** `88726a0`
**Baseline:** M3 completion at `dbd5b7e` (719-test suite, `OPENGRIDIRON_CONTACT_OK`) | **Date:** 2026-11-26

## 1. Executive summary

M4 adds the first football-intelligence layer: versioned playbook definitions with a strict loader, an
assignment-driven offense (dropback, routes, protection, route-timed quarterback reads, throws, check-downs,
scrambles) and defense (man, Cover 2, Cover 3, rush lanes, pursuit), composed with the M3 contact/ball pipeline
into a complete 11v11 play. The authority publishes an intelligence projection (one assignment and decision
trace per participant) that the Godot client renders as a film overlay. The same seed produces different
quarterback reads against different coverage shells, with no defensive-assignment channel: the offenses read
committed geometry only. One hundred consecutive practice plays run headless without a hang or invalid state.
The full Release suite is 887/887 and the M4 gate `OPENGRIDIRON_PLAY_OK` passes end to end, including the
headless Godot play check. Human gameplay review remains outstanding.

## 2. Work package status

| Package | Status | Evidence |
|---|---|---|
| M4-01 playbook schema | Complete | `77e8409`; loader + 57 tests; digests documented |
| M4-02 offense policy | Complete | `0d17af8`; 18 tests; utility/thresholds documented |
| M4-03 defense policy | Complete | `92609dd`; 48 tests; shells, leverage, rush/pursuit |
| M4-04 integration | Complete | `885b416`, `88726a0`; PlayRuntime/PlayDrill, kernel, CLI, read tests |
| M4-05 independent scenarios | Complete | `184247a`; 35 tests; read-variation and replay proofs |
| M4-06 film overlay | Complete | `005543f`; `OPENGRIDIRON_PLAY_CHECK_OK shells=3 plays=3 assignments=22 passes=3` |
| M4-07 gate and report | Complete | `scripts/test-play.ps1` → `OPENGRIDIRON_PLAY_OK`; this report |

## 3. Model assignments (actual)

All delegates (playbook, offense, defense, independent scenarios, film overlay, and the M3 re-review) ran
`opencode-go/deepseek-v4.1-flash` at `variant=max` — the requested DeepSeek V4.1 Flash Max. The master agent
(DeepSeek V4.1 Flash harness model) owned contracts, integration, tuning and verification. No GPT, Gemini or
other model executed any work.

## 4. Architecture

- **Contracts:** `IntelligenceContracts.cs` (PositionRole, AssignmentKind, CoverageShell, PlayKind, PlaySlot,
  PlayAssignment, PlayDefinition, PlayerAssignmentSnapshot, DecisionTrace, IntelligenceSnapshot, PlayOptions)
  and the `MatchSnapshot.Intelligence` projection. Side-aware target validation: man-coverage targets reference
  the opposing offense's local slots; defense slots map to roster slots 11–21 at runtime.
- **Policies:** `OffensePolicy` (frozen `Plan`/`PlanQuarterback` API) and `DefensePolicy` (`Plan` returning
  `DefenseIntent`) are assignment-blind pure functions over committed snapshots.
- **Runtime:** `PlayRuntime` maps definition-local slots onto the shared roster, plans every participant each
  tick from the prior snapshot, freezes the quarterback's committed read at release and defers to human
  commands for commanded slots; `PlayDrill.Create(PlayOptions)` constructs the 22-player play and the kernel's
  play branch publishes players, ball, contact and intelligence projections atomically.
- **Content:** schema-v1 JSON fixtures (`shotgun-slants`, `shotgun-verticals`, `shotgun-levels`,
  `shotgun-qb-draw`, `shotgun-qb-sweep`; `cover1`, `cover2`, `cover3`) with strict validation and canonical
  digests (Pass is the schema default; only non-default kinds enter the digest).
- **CLI:** `play`/`play-verify` record and verify a complete rep; `practice` runs N consecutive plays rotating
  pools. **Client:** `--play` mode with the film overlay (assignment labels, QB read, leverage arrows, play log)
  and `--play-check`.

## 5. Quarterback read and verification

Utility: `separation + receiver depth/4 − pressure`, separation floor 1.2 m; the primary read is the route
runners; the check-release back is the documented checkdown; readiness begins at tick 45 + 4 ticks per meter of
the deepest primary route (≤140) or immediately under 2 m pressure. Committed reads across shells at seed 42:

| Offense | Man | Cover2 | Cover3 | Distinct |
|---|---|---|---|---|
| shotgun-slants | Throw/2 | Throw/3 | Throw/2 | 2 |
| shotgun-verticals | Throw/2 | Throw/2 | Throw/5 | 2 |

(Targets are slot numbers; the CLI prints player IDs = slot + 1.) Across 20-seed batches the distributions are
stable per shell, and an assignment-blindness test re-serializes the defense with altered `depthMeters` and
identical geometry and observes an identical read.

## 6. Executed verification

- Full Release suite: **887/887** (M0–M3 regressions, M3 contact suites, playbook/offense/defense module suites,
  play integration, independent scenarios, run concepts, practice CLI).
- `scripts/test-play.ps1` → **`OPENGRIDIRON_PLAY_OK`**: M0–M3 gates, three shell rehearsals with
  `PLAY_VERIFY_OK`, a 100-play practice session, and Godot `OPENGRIDIRON_PLAY_CHECK_OK`.
- `practice --plays 100 --seed 7` → `PRACTICE_SESSION_OK plays=100 pass_plays=60 run_plays=40 throws=60
  interceptions=20 downs=40 fumbles=6 ticks=24793` — every rep terminal.
- Full-play scenario evidence (M4-05): 30/30 terminal reps, 293,238 assignment rows (22 every tick), 30/30 pass
  releases, max per-tick displacement 0.158 m, no bounds violations.
- Human quarterback throws are permitted in play mode (validated and replayed) via the contact runtime's
  ball-action gate.

## 7. Known limitations and technical debt

- The play mode is authority-driven AI versus AI by default; human takeover supports movement and throws for the
  quarterback but not defensive command switching or route adjustments.
- Coverage is scripted policy, not matchup AI: no route prediction, disguise, blitz packages, or protection
  slides; defenders play fixed leverage shells (M5/M6 scope).
- The contested defense in M3's drill and the M4 coverage both use bounded reaction lag rather than full
  perception modelling.
- No run-play handoff (designed quarterback runs only); handoffs and laterals remain M5/M6 work.
- The play ends by catch/interception/down/settle; sacks, safeties and boundary officiating belong to M6.
- Reads are stable per shell in small samples; broader seed-to-seed variation was not demonstrated.
- No client screenshot or human gameplay validation for the film overlay.

## 8. Acceptance matrix (M4 gate)

| Criterion | State | Evidence |
|---|---|---|
| One complete legal 11v11 play | Pass | `play`/`practice`; 30 scenario reps |
| Every position executes an assignment | Pass | 22 assignment rows each tick; kinds cover routes, protection, rush, coverage |
| No omniscient defensive interception / hardcoded outcome | Pass | assignment-blind policies; adversarial blindness tests; contested arbitration from M3 |
| Meaningful QB read variation with coverage | Pass | shell matrix tables; 20-seed distributions |
| Replay reproducible | Pass | `PLAY_VERIFY_OK`; per-tick hash comparison; truncated tapes rejected |
| All previous regressions pass | Pass | 887/887 includes M0–M3 |
| Human gameplay acceptance | Outstanding | requires human review of the film overlay and play feel |

## 9. M5 handoff

M5 (playable 11v11 practice sandbox) builds on this slice: play selection and a practice session UI in the
client, snap/whistle/result HUD, restart from the ball spot, human control switching between quarterback, ball
carrier and defender, the practice playbook (3 pass + 2 run concepts, 3 defensive calls — already in content),
and human playtest evidence. The headless session (`practice --plays 100`) already satisfies the M5 automated
100-play gate.
