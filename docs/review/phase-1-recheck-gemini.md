# Phase 1 Gate 1 Re-Check — Independent Review (Football Domain, Port Fidelity, Architecture & Coach UX)

- **Branch / Commit range reviewed:** `playlab/phase-1` (`5957e66..2f17cec`; Phase 2 commits `966d534`, `85de8fc`, and `7bf4a2e` treated as out of scope)
- **Workspace:** `C:\Users\rexxs\Documents\open-gridiron-playlab`
- **Verification executed:**
  - Audited full `git diff 5957e66..2f17cec` across all 7 reference-fix commits (`64e4b0c`, `78b702d`, `9be199b`, `a15f093`, `b6d15e5`, `9d54c01`, `af9ea7a`), Rust gate hardening (`dd4cfc2`), semantic golden v2 instrumentation (`4d9d582`), and manifest archive (`2f17cec`).
  - Verified all **141/141** uncompressed trace SHA-256 hashes in `playlab/goldens/out/generation-4cb14c50eff140ac8fbfefa9aec85576` and `corpusSha256` against `playlab/goldens/manifest.v2.json` (`141 ok, 0 bad`).
  - Parsed and analyzed all 141 v2 traces (`28,095` committed ticks, `1,440` RNG draws), all `marginsBySite` entries in `manifest.v2.json`, and all 85 plays under `content/base/plays/`.
  - Executed `dotnet test OpenGridiron.sln -c Release` on all reference-fix and golden test suites (`Golden*`, `FifthReadTests`, `ScrambleThrowTests`, `DownTickStripTests`, `EndZoneImpetusTests`, `SimultaneousCatchTests`, `ScreenTargetTests`, `CatchSweepIntervalTests`): **25 passed, 0 failed**.
  - Inspected committed `playlab/` Rust files at `2f17cec` (`git show 2f17cec:...`).

---

## Executive Verdict & Answers to Re-Check Questions

Phase 1 triage closed **P-1** cleanly, closed the C# half of **P-2**, cut trace size by ~44%, fixed `sourceCommit` provenance, and dramatically upgraded the corpus into an 8×8 cross-coverage matrix with 13 targeted outcomes. **However, one new Port-Fidelity Blocker (`NP-1`) and several Major football/port-fidelity bugs were introduced or left open by the triage fixes:**

1. **Are earlier blockers resolved?**
   - **P-1 (`detcheck` canonical bytes): Resolved.** Native↔wasm now compares raw canonical bytes with first-differing byte offset + op/row/label reporting (`dd4cfc2`).
   - **P-2 (RNG draw-site + actor attribution): Partially resolved (C# done, Rust not done).** Every C# play-path draw now emits semantic `DrawSite`, `actor`, and forwarded `file:line`. However, `playlab-core/src/rng.rs` at `2f17cec` was **not** updated to D-039 (still lacks `actor` and keeps test variants `Detcheck`/`VectorCheck` in `DrawSite` — see `A-3` / `NA-1`).
2. **Are the reference fixes the correct football rules, and did any change behavior beyond scope?**
   - **Fix 1 (5th read, `64e4b0c`):** Correct rule (a 5-route concept must be able to reach read #5).
   - **Fix 2 (behind-LOS scramble / forward pass legality, `78b702d`):** The **eligibility rule** in `ForwardPassEligibility.cs` is correct (escaping behind the LOS is not crossing the LOS; crossing and retreating stays illegal). **However, the CPU AI change in `OffenseCoordination.cs` over-corrected and broke QB scramble runs** (`NF-1`), causing 16/16 scrambling QBs in corpus v2 to abort back into a throw/windup behind the LOS and explaining why 0 scramble runs appeared across 15,200 seeds.
   - **Fix 3 (strip-first on downing contact, `9be199b`):** Strip-first on a same-tick tackle impact is an acceptable discrete-tick approximation for `Possessed` runners (no same-tick recovery race), **but** it still misses `BallPhase.Preparing` strip-sacks (`ThrowHitStrip`: 0 draws), misses open-field/YAC/sack reach tackles (`ResolveFullFieldReachTackles` never sets `carrierContactExists`), and applies `FallForwardMeters` before strip evaluation (`NF-4`).
   - **Fix 4 (end-zone touchback/safety by impetus, `a15f093`):** Core impetus rule is correct (touchback to opponent behind opponent's goal line; safety behind own goal line; INT-in-end-zone downed in end zone stays a touchback). **However, it exposed a 4th-down bug in `PlayOfficiating.cs:181`**: because `possessionChanged` is now `false` when the defense fumbles an INT return out of the offense's end zone, a 4th-down play is overwritten from `Touchback` to `TurnoverOnDowns` for the defense at the offense's 20 (`NF-2`). Also, `ExhibitionGameProgression.cs:81` still reverses `kickoffDirection` on an offensive safety.
   - **Fix 5 (simultaneous catch, `b6d15e5`):** Awarding simultaneous catch to the **offense** is the correct rule (NFL 8-1-3 Item 5 / NCAA 7-3-6d), and sharing `ContestChance` fixes the unscaled-odds bug. **However**, reusing the identical `roll` for the same-fraction opponent while drawing a fresh roll on failure creates a **proximity probability inversion** (36.7% INT when receiver is closer vs. 23.0% when defender is closer) and forces 100% `SimultaneousCatch` classification whenever `ContestChance(R) <= ContestChance(D)` (`NF-3`).
   - **Fix 6 (catch sweep interval, `af9ea7a`):** Verified non-reproducing — both `ContactRuntime.PopulateCatchSweepParticipants` and `PassingRuntime` already trim participant sweeps by `step.SweepSeconds / _dt`.
   - **Fix 7 (RB screen, `9d54c01`):** Fixes `shotgun-rb-screen` targeting cleanly on the base catalog (12/12 matrix completions), with OL screen release appropriately deferred (D-053). Minor domain caveat: inferring "designed screen" purely from `DesignedCatchX <= 0` will promote non-screen backfield checkdown routes to Read #1 in custom plays (`NF-5`).
3. **Draw-site / actor attribution:** Complete across all C# play-path draws (`1,440/1,440` v2 draws carry semantic `DrawSite` and positive player IDs; generic per-file sites remain only in non-play modules outside play traces). Rust `playlab-core/src/rng.rs` still needs D-039 alignment (`NA-1`).
4. **Margin instrumentation & exemptions:**
   - **D-055 (`PlantStartCosine`, `PlantFullCosine`) is sound** (verified by grep: all gameplay consumers of `plant` are continuous through the C¹ smoothstep endpoints).
   - **D-054 (`ContactFractionTieOverlap`) is sound in principle, but currently undermined by a Blocker bug (`NP-1`)**: `ContactStartsOverlapping` passes `threshold = 0`, so `GoldenMargins` divides `|d² - r²|` by `1e-6`, effectively rejecting **only exact `0.0`** and accepting **1-ULP near-boundary contacts** (`5.96e-8` reported as `relative = 0.0596`; 135/141 v2 cases have `|d² - r²| < 1e-4 * r²`).
   - **`MarginSite.TackleReach` is dead code (0/141 cases)** because `ContactRuntime.cs:1319` always passes `manifoldThisTick: true`, while `ContactRuntime.cs:1458` (`separation > armReach`), `Fumbles.cs:159` (RNG-consuming intensity gate), `Tackling.cs` angle/facing/roll gates, `Catching.cs` vertical bounds, `ContactGeometry.cs` quadratic gates, and `OffenseCoordination.cs` window gates remain uninstrumented (`NP-2`).
5. **Corpus v2 & missing scramble run:** The 8×8 matrix + 13 targeted outcomes is a major leap for coaches, **but the missing `QuarterbackScrambleRun` is NOT acceptable as a permanent baseline gap** because it is a direct regression of Fix 2 (`NF-1`), leaving LOS-crossing scramble logic completely unexercised. Additionally, `corpus.v2.json` dropped `strengthCall: "Flip"` to 0 cases (`NC-1`).

---

## Status Table of Earlier Findings (`docs/review/phase-1-gemini.md`)

| ID | Original Severity | Original Finding | Status | Reason / Evidence |
|---|---|---|---|---|
| **P-1** | **Blocker** | `detcheck` compares only FNV-1a-64 hash instead of canonical bytes (D-006/D-029) | **Resolved** | `dd4cfc2` exports `detcheck_bytes`/`detcheck_ptr`, compares raw canonical bytes in `detcheck.mjs` with first-differing offset + op/row/label reporting (`Workload::ops`), and adds scalar/vector/lerp edge rows. (Minor note on direct `NaN`/`Inf` inputs in `NP-3`.) |
| **P-2** | **Blocker** | 52.4% of RNG draws collapse to `Quarterback.cs:668` + missing D-008 actor ID | **Partially resolved** | C# side is resolved (`4d9d582`): all 1,440 v2 draws carry semantic `DrawSite`, player `actor`, and forwarded `file:line` (`Quarterback.cs:640/641/643`). Rust `playlab-core/src/rng.rs` at `2f17cec` was not updated to D-039 (`A-3`/`NA-1`), and `BoundedNormal` still emits 3 draws per site with identical metadata (distinguished only by order). |
| **F-1** | **Major** | `shotgun-rb-screen` never throws to RB (0/3) and lacks OL screen release | **Partially resolved** | Targeting fixed (`9d54c01`): RB catches 12/12 released matrix passes (3 TDs) + targeted fixture. OL screen-release blocking remains absent (deferred/documented in D-053), and `DesignedCatchX <= 0` heuristic has a custom-play false-positive risk (`NF-5`). |
| **F-2** | **Major** | `shotgun-bubble-rpo` violates RPO / Ineligible-Downfield legality | **Not resolved** *(deferred → Phase 4, D-045)* | Dropped from `corpus.v2.json` (replaced by `pistol-rpo-glance`, which also pairs run-blocking OL with a 7.5 m downfield slant); ruleset-specific ineligible-downfield detection is formally deferred to Phase 4 (D-045). |
| **F-3** | **Major** | Zero turnovers, safeties, touchbacks, carrier OOB, or QB scrambles in corpus | **Partially resolved** | `corpus.v2.json` now covers INT (4), forced fumble + recovery TD (1), safety (1), touchback (1), carrier OOB (1), PBU (1), broken tackle (6 cases / 8 events), TD (16), 5th-read completion (1), RB screen (13), PA completion (2). Still **0** `QuarterbackScrambleRun` (`NF-1`), **0** `ThrowHitStrip` draws (`NF-4`), and **0** `CarrierMoveCounter` draws. |
| **F-4** | **Major** | Lateral hash spots inert (`resolved.ballSpotYMeters = 0`) | **Not resolved** *(accepted divergence, D-035)* | All 141 v2 cases run at center (`0`); off-center hash support is intentionally deferred to Rust schema 2.1 + Tier-3 validation (D-035). |
| **P-3** | **Major** | `golden-format.md` contradicts D-001 on `state.latent`, lacks D-004 predicate list, loose Tier-1/quat/signed-zero specs | **Partially resolved** | `state.latent` gameplay normativity + defense diagnostic exemptions (D-041) and the predicate/exempt margin tables (D-038/D-054/D-055) are now documented; `numerics-vectors` enforces bit-exact Vec2/Vec3. Remaining: `golden-format.md:139-148` still lists loose `2e-6`/`3e-7` Tier-1 tolerances, quaternion `q` vs `-q` sign rule and signed-zero comparison policy remain unspecified, and margin instrumentation has `NP-1`/`NP-2`. |
| **P-4** | **Major** | Scripted-defense alignment caveat & unexercised sim paths | **Partially resolved** | `golden-format.md:76` now specifies `initial.players[11..21]` + `resolved.ratings` for scripted defense init; INT/fumble/OOB/safety/touchback paths are now exercised. Remaining: `ThrowHitStrip` (0 draws), `CarrierMoveCounter` (0 draws), `QuarterbackScrambleRun` (0), and `golden-format.md:90` does not note that the post-capture carrier sprint gate (`MatchRunner.cs:577-585`) applies only to offense (`Owner <= 11`). |
| **P-5** | **Major** | `manifest.v1.json` records Phase 0 `sourceCommit` before exporter existed | **Resolved** | `manifest.v2.json` records clean commit `4d9d582be5e3c709a1c18cf685c3309950450bdf` (`treeClean: true`), `generate.ps1` enforces scoped cleanliness (D-054), CLI rejects dirty runs without `--allow-dirty`, and generation-directory publish is atomic. 141/141 hashes verified. |
| **A-1** | **Major** | `PlayState.committedSnapshot` bloats traces by ~45% | **Resolved** | Excluded in `GoldenJson.cs:59`; `empty-choice-cover1-plus` (221 ticks) drops from 10.35 MB to 5.76 MB (~44% reduction; 739.7 MB uncompressed / 80.7 MB gzip for 141 cases). (`latent.contact.projection`, ~2.15 KB/tick, remains.) |
| **A-2** | **Major** | `clippy.toml` leaves C#-divergent float methods unbanned | **Partially resolved** | `dd4cfc2` bans `f32`/`f64` `min`, `max`, `clamp`, `round`, and `powi` (D-047). Still unbanned at `2f17cec`: `ceil`, `floor`, `round_ties_even`, and remaining `std` transcendentals (`asin`, `atan`, `sin_cos`, `hypot`, `log2`, `log10`, `exp2`, `cbrt`, `exp_m1`, `ln_1p`). |
| **A-3** | **Major** | `DrawSite` mixes test variants into core; `DrawRecorder` omits actor (D-008) | **Not resolved** | At `2f17cec`, `playlab/crates/playlab-core/src/rng.rs` is unchanged: `DrawSite` still contains `Unassigned`/`Detcheck`/`VectorCheck` (none of C#'s semantic sites) and `DrawRecorder` is still `FnMut(DrawSite, u64)` without `actor` (`NA-1`). |
| **C-1** | **Major** | 17 isolated 1×1 pairings with zero cross-coverage matrix | **Resolved** | `corpus.v2.json` provides a full 8 concepts × 8 coverages × 2 seeds/directions matrix (128 cases) plus 13 targeted cases. |
| **C-2** | **Major** | Missing staple coverages & offensive situations from `content/base/plays/` | **Partially resolved** | Added `dime-two-man`, `nickel-split-field`, `two-minute-out`, backed-up own-5 (`-45 m`), red-zone opp-10 (`-36.576 m`), and goal-line opp-1 (`44.8 m`). Still absent: pattern-match/robber, sim pressures, bootleg PA, pre-snap motion/jet, and designed QB runs (`NC-1`). |
| **C-3** | **Major** | Unrealistic 0% completion rates across six flagship pass concepts (34.3%) | **Partially resolved** *(calibration deferred, D-046)* | Matrix completion rate rose to 51.5% (34/66), with `shotgun-rb-screen` 12/12, `shotgun-slants` 7/14, `pistol-rpo-glance` 7/14, `empty-choice` 5/11; `singleback-play-action` (1/8, 8 sacks) and `shotgun-verticals` (2/7, 9 sacks) remain depressed pending Phase 4 calibration (D-046). |
| **F-5** | **Minor** | `empty-choice` drops 5th read by seed parity and goes 0/3 | **Partially resolved** | `64e4b0c` lifts the 4-read cap and `target-fifth-read-completion` completes read #5. `BuildProgressionOrder` still flips `deepFirst = (seed & 1) == 1`, and `target-fifth-read-completion` unlocks read #5 via Fix 2's scramble shortcut at tick 136 rather than sequential dwell. |
| **F-6** | **Minor** | `GoldenTrace.Classify` hardcodes 1st-and-10, omits `FumbleForced` / defensive safety, emits `-0.0` yards | **Not resolved** | `GoldenTrace.cs:129-143` is unchanged (1st-and-10 deferred per D-048); `ContactRuntime.cs:711` still emits `Safety` only for `TeamId == 1`; `manifest.v2.json` still emits `"yardsFromLos": -0, "yardsFromLosb": "80000000"` on 17 cases (`attackSign == -1` incompletions). |
| **P-6** | **Minor** | `playlab-cli` ignores `finalState`, skips `numerics.json`/`libm.json`; `ball.json` omits `Align` | **Partially resolved** | `dd4cfc2` adds `finalState` + non-empty `draws` + length validation to `rng-vectors`, bit-exact `numerics-vectors` (87/87), and informational `libm-vectors` ULP reporting. `ball.json` still omits `FootballPhysics.Align` (including its vertical-direction roll fallback). |
| **A-4** | **Minor** | `detcheck.ps1` PowerShell/target-dir coupling; `README.md` relative path | **Partially resolved** | `README.md:55` fixed to `goldens/vectors/...` (D-024 safe). `detcheck.ps1` remains PowerShell-only with hardcoded `target/tmp/detcheck-native.json` (`NA-2`). |
| **C-4** | **Minor** | Only 1 unpaired flipped-strength case and no down-and-distance metadata | **Not resolved** *(deferred → 2.1, D-048)* | `corpus.v2.json` has **0** `strengthCall: "Flip"` cases (regressed from 1 in v1); down-and-distance and strength pairing are deferred to module 2.1 (D-048). |

---

## New Findings

### 1. Football Errors (with the Correct Rule)

#### NF-1 · **Major** · Fix 2 (`78b702d`) eliminates CPU QB scramble runs — explaining the 0/15,200 search miss and exceeding fix scope
- **Where:** `src/OpenGridiron.Simulation/Intelligence/OffenseCoordination.cs:179-196, 243, 256-260, 329-348, 371-389`; `src/OpenGridiron.Simulation/Intelligence/PlayRuntime.cs:352-362, 567-571, 611-623`; traces `shotgun-verticals-cover3-plus`, `target-fifth-read-completion`, and all 16 `DecisionTrace.Scramble` cases in `manifest.v2.json`.
- **Observed:**
  - `ForwardPassEligibility.cs` correctly separates pocket escape from LOS crossing.
  - However, Fix 2 also modified `OffenseCoordination.PlanQuarterbackPlay` so that when `scrambling == true` and `qbPos.X <= 0.05f`, line 243 sets `unlockedReads = urgentPressure || scrambling ? readCap : ...` and re-evaluates **every** primary route on **every** tick of the 5–6.6 m sprint to the LOS using the maximally relaxed `minWindowScore` (`0.68` under pressure, `0.93` late) with zero throw-on-the-run tightening.
  - Across all 141 v2 traces, **16 cases** enter `DecisionTrace.Scramble` (35 ticks total), and **16 of 16 abort back into a throw/windup behind the LOS** (`maxQbAdv` never exceeds `-0.951 m`): 13/16 abort on the *very next tick* (e.g., `target-fifth-read-completion` enters `Scramble` at tick 135, unlocks read #5 via `scrambling` at tick 136, and immediately throws), and `shotgun-verticals-cover3-plus` scrambles for 14 ticks (advancing only 8 cm from `-6.64` to `-6.56 m`) before starting `PassPreparing` at tick 179. Ten of the 16 end in `QuarterbackSacked` during the 15-tick windup, six throw, and **zero** run past the LOS.
  - Additionally, `PlanQuarterbackPlay` is not passed `state.QuarterbackCrossedLineOfScrimmage`: if a QB crosses the LOS and is pushed back to `x <= 0.05 m`, `PlanQuarterbackPlay` still emits `DecisionTrace.Throw`, a `DiagnosticRead`, and `BallActionKind.Pass`, which `PlayRuntime.Advance:567` then silently strips back to `Scramble`.
- **Correct football rule & behavior:** Under NFL Rule 8-1-2 and NCAA Rule 7-3-2, a passer remains eligible to throw a forward pass until he crosses the LOS (and once crossed, retreating behind the LOS keeps any forward pass illegal). In football decision-making, however, once a QB tucks the ball to escape/scramble, he only pulls up to throw on the run for a high-confidence, clearly open window (higher threshold than a set-feet pocket throw) and does not instantly abandon a scramble on tick `T+1` just because an untouched progression read became unlocked. Pass `state.QuarterbackCrossedLineOfScrimmage` into `PlanQuarterbackPlay` as well so the planner never proposes an illegal post-retreat pass.

#### NF-2 · **Major** · Fix 4 (`a15f093`) causes 4th-down defensive-impetus touchbacks to be misruled as `TurnoverOnDowns` (and `ExhibitionGameProgression` reverses offensive safeties)
- **Where:** `src/OpenGridiron.Simulation/Rules/PlayOfficiating.cs:149-160, 179-186`; `src/OpenGridiron.Simulation/Exhibition/ExhibitionGameProgression.cs:78-83`.
- **Observed:**
  - Fix 4 properly awards a touchback to `Other(possessor)` when the defense intercepts and fumbles out of bounds through the offense's end zone (`outcome = PlayOutcomeKind.Touchback`, `possessor = offense`, `possessionChanged = false`, `spot = own 20`).
  - Immediately afterward, `PlayOfficiating.cs:179` computes `firstDown` (false whenever the line to gain is beyond own 20), and `PlayOfficiating.cs:181` checks:
    `if (!down.IsTryAttempt && !firstDown && !possessionChanged && scoring == ScoringKind.None && down.Down == 4)`
    Because Fix 4 changed `possessionChanged` to `false` and line 181 does **not** exclude `outcome == PlayOutcomeKind.Touchback`, on **4th down** `PlayOfficiating` overwrites `outcome` to `TurnoverOnDowns`, flips `possessor` back to `Away` (the defense), and sets `possessionChanged = true`—handing the ball back to the defense at the offense's 20-yard line!
  - Adjacent safety-impetus bug in `ExhibitionGameProgression.cs:81`: on an offensive safety (defense intercepts and fumbles out behind its own goal line, pinned by Fix 4's `EndZoneImpetusTests`), line 81 hardcodes `int kickoffDirection = -previous.AttackSign;` instead of keeping the scoring team's attack direction (`ruling.PossessionChanged ? -previous.AttackSign : previous.AttackSign`).
- **Correct football rule:** Under NFL Rule 5-1-1 / 11-6-1 and NCAA Rule 5-1-1e / 8-5-1, a touchback awarded to Team A after a change of possession during the down **always** starts a new 1st-and-10 series for Team A at its own 20-yard line, including on 4th down (never Turnover on Downs). On a safety (NFL Rule 11-5-2 / NCAA Rule 8-5-2), the team scored against free-kicks to the scoring team, which receives and attacks in its own offensive direction.

#### NF-3 · **Major** · Fix 5 (`b6d15e5`) shared-roll simultaneous catch creates a proximity probability inversion and forces 100% `SimultaneousCatch` when `ContestChance(R) <= ContestChance(D)`
- **Where:** `src/OpenGridiron.Simulation/Contact/ContestedCatching.cs:218-246`; `tests/OpenGridiron.Tests/ContactCatch/SimultaneousCatchTests.cs:949-999`.
- **Observed:**
  - Awarding simultaneous possession to the **offense** (`offensiveWinner`) is the correct football rule, and using `ContestChance` for the opposing candidate fixes the raw-odds discrepancy.
  - However, comparing the **same** uniform `roll` against `other`'s chance while drawing a **second independent uniform** when candidate `i` fails causes two distortions (verified with `SimultaneousCatchTests`'s own equal-hands values `p_R = 0.49`, `p_D = 0.72`):
    1. **Proximity inversion:** When the **defender** is closer to the ball (sorts first), interception probability is `p_D - p_R = 23.0%` and receiver catch probability is up to `0.49 + 0.28 × 0.49 = 62.7%` (minus deflection). When the **receiver** is closer (sorts first), receiver catch probability *drops* to `49.0%` and interception probability *jumps* to `0.51 × 0.72 = 36.7%`. Being closer to the ball makes either player *less* likely to win the catch.
    2. **100% simultaneous-catch classification:** Because `roll < p_R` implies `roll < p_D` whenever `p_R <= p_D` (the standard full-field equal-hands case), **every** receiver-first catch at the same fraction is classified as `SimultaneousCatch` rather than a clean `ContestedCatch`.
- **Correct football rule / modeling:** Under NFL Rule 8-1-3 Item 5 and NCAA Rule 7-3-6d, true simultaneous control goes to the offense, and simultaneous arrival odds must be symmetric/non-inverted with respect to minor distance ties (e.g., partition one uniform draw into mutually exclusive joint probabilities: `p_R * p_D` simultaneous → offense, `p_R * (1 - p_D)` clean offensive catch, `p_D * (1 - p_R)` interception, `(1 - p_R) * (1 - p_D)` drop/deflection).

#### NF-4 · **Major** · Fix 3 (`9be199b`) strip-first skips QB throwing-motion strip-sacks (`ThrowHitStrip` = 0 draws) and open-field reach tackles, and applies `FallForwardMeters` before stripping
- **Where:** `src/OpenGridiron.Simulation/Contact/ContactRuntime.cs:496-524, 569-597, 632-639, 679-691, 1402-1476, 1596-1635`.
- **Observed:**
  - Strip-first for `BallPhase.Possessed` disc-manifold downs is clean and safe (no same-tick recovery race because `AdvanceBall` returns `BallPhase.Loose` directly).
  - However, three gaps remain:
    1. **`BallPhase.Preparing` strip-sacks are still unreachable (0 `ThrowHitStrip` draws in 141 traces):** `ContactRuntime.cs:633` restricts `stripBeforeDown` to `state.Ball.Phase == BallPhase.Possessed`, and `AdvanceBall` lines `1596` (`Downed`) and `1600` (`Wrapped`) abort `Preparing` *before* line `1615` (`Fumbles.EvaluateThrowHit`). Both `target-sack` and `target-safety` end in `Preparing` without evaluating `ThrowHitStrip`.
    2. **Reach tackles never populate `carrierContactExists`:** `carrierContactExists` is set only in the disc-manifold loop (`lines 496-524`); `ResolveFullFieldReachTackles` (`line 571`) never updates `carrierContact` or `carrierIntensity`, so any open-field, YAC, or sack arm-reach down skips the strip check.
    3. **`FallForwardMeters` runs before strip evaluation (`lines 583-597`):** A runner who is stripped at line 684 retains the downed-tackler fall-forward teleport (while `AdvanceBall` saw the pre-fall body from line 580), and a fall-forward across the goal line (`line 623`) rules `Touchdown` before `stripBeforeDown` executes.
- **Correct football rule:** Under NFL Rule 8-1-1 Item 2 and NCAA Rule 2-19-2a, contact knocking the ball loose while the QB is winding up (before the arm moves forward) is a live fumble (strip-sack); a stripped carrier does not receive a downed-by-contact fall-forward spot.

#### NF-5 · **Minor** · Fix 7 (`9d54c01`) `DesignedCatchX <= 0` heuristic promotes non-screen backfield checkdowns to Read #1 in custom plays
- **Where:** `src/OpenGridiron.Simulation/Intelligence/OffenseCoordination.cs:1079-1083, 1174-1185, 1212-1213`.
- **Observed:** `BuildProgressionOrder` gives any eligible `PassRoute` with `DesignedCatchX <= 0` priority `ScreenReadKey + depth` (`-1000 + depth`). While safe across the 85 base plays (other plays use `CheckRelease` for backfield outlets), in PlayLab custom plays any RB/FB aligned at `-5 m` assigned a `PassRoute` `Flat` of depth `2–4 m` as a late checkdown will satisfy `DesignedCatchX <= 0` and be forced to Read #1 ahead of all primary downfield routes. Conversely, a WR tunnel/bubble screen starting near the LOS with depth `1 m` will not match.
- **Correct football concept:** Screen read priority belongs to an explicit concept/progression attribute (`PlayConcept.Screen` or authored read order), paired with behind-LOS release gating.

---

### 2. Port-Fidelity

#### NP-1 · **Blocker** · `ContactStartsOverlapping` uses `threshold = 0`, dividing by `1e-6` and passing 1-ULP near-boundary overlaps (135/141 v2 cases `< 1e-4` of `r²`)
- **Where:** `src/OpenGridiron.Simulation/Contact/ContactGeometry.cs:156-157`, `src/OpenGridiron.Cli/GoldenTrace.cs:197-198`, `playlab/goldens/manifest.v2.json`.
- **Evidence:**
  - `ContactGeometry.cs:157` calls `PredicateMargins.Observe(MarginSite.ContactStartsOverlapping, actor, constant, 0)` where `constant = startDelta.LengthSquared() - radius * radius`.
  - `GoldenMargins.Observe` computes `|value - threshold| / max(|threshold|, 1e-6) = |constant| / 1e-6 = |constant| * 1e6`.
  - Therefore `relative < 1e-4` triggers only when `|d² - r²| < 1e-10`. Around `r² ≈ 0.81 m²`, 1 ULP of `f32` is `5.96e-8` (~600× larger than `1e-10`), so **only exact `0.0` can ever be rejected**.
  - Direct measurements from `manifest.v2.json`:
    - `shotgun-outside-zone-nickel-double-mug-cover0-plus` (tick 112, actor 9): `value = +5.960464477539063e-8` (**1 ULP** above zero, `Δd ≈ 3.3e-8 m` — 3,000× smaller than Tier-2 position tolerance `1e-4 m`), reported as `relative = 0.0596` and **accepted**.
    - All four `dime-two-man-plus` cells moved to opp-35 (`losXMeters = 13.716`) to avoid exact `0.0` overlap still have `value = -2.384185791015625e-7` (**4 ULPs**) at tick 1, reported as `relative = 0.238` and **accepted**.
    - Across all 141 cases, **135/141** have `|d² - r²| < 8.1e-5` (`< 1e-4` relative to `r² ≈ 0.81`), and **17/141** have `|d² - r²| < 1e-6` (`Δd < 5.5e-7 m`).
- **Impact:** Under D-050 (`atan2` differs by 1 ULP between `libm` and .NET UCRT on 48/200 inputs), a 1-ULP flip across `constant <= 0` creates or eliminates a `ContactManifold` (`0` vs `-1` or positive `t`), breaking D-001 zero-resync lockstep and violating the premise of D-054 (which exempted `ContactFractionTieOverlap` specifically because `ContactStartsOverlapping` was supposed to enforce the `1e-4` guard).
- **Fix:** Observe `(startDelta.LengthSquared(), radius * radius)` (or `(startDelta.Length(), radius)`) so the denominator is `r²` (or `r`), not `1e-6`. Because post-separation tangent pairs naturally land near `d ≈ r` on the next tick (hitting 135/141 cases), either verify whether post-separation tangent pairs are already separating (`linear >= 0`, which makes `constant <= 0` vs `> 0` a *real* manifold creation/destruction cliff!) and resolve via corpus selection / solver separation epsilon or invoke D-050's C#-transcendental injection fallback for Phase 2 lockstep.

#### NP-2 · **Major** · `MarginSite.TackleReach` is dead code (0/141 cases) and critical hot thresholds in contact, tackle, catch, fumble, and offense remain uninstrumented
- **Where:** `src/OpenGridiron.Simulation/Contact/Tackling.cs:145-149, 158, 165, 240, 319`, `src/OpenGridiron.Simulation/Contact/ContactRuntime.cs:1319, 1458, 2124, 2148`, `ContactGeometry.cs:171, 177, 183`, `Catching.cs:106, 127, 131`, `ContestedCatching.cs:219, 226, 231, 256`, `Fumbles.cs:159, 194, 445`, `OffenseCoordination.cs:312`.
- **Observed:**
  - `TackleReach` appears in **0 of 141** `manifest.v2.json` entries. Its only caller (`ContactRuntime.cs:1319`) unconditionally passes `manifoldThisTick: true`, so `if (!manifoldThisTick)` in `Tackling.cs:145` is never reached in scrimmage; meanwhile, the real open-field arm-reach check `if (separation > armReach)` in `ContactRuntime.cs:1458` is uninstrumented.
  - High-risk uninstrumented predicates that can flip branches or **desynchronize the RNG stream** under 1-ULP `libm` drift:
    - **RNG-consumption gates:** `Fumbles.cs:159` (`contactIntensity <= ContactEvaluationThreshold`), `Tackling.cs:158, 165` (`approachAngle` via `acos`, `facing` via `cos/sin`), `ContactRuntime.cs:1458` (`separation > armReach`), `Catching.cs:127, 131` (vertical catch height envelope), `ContactRuntime.cs:2124, 2148` (`ShouldDeferClosingCatch`).
    - **Roll-vs-chance comparisons:** `Tackling.cs:240, 319`, `ContestedCatching.cs:219, 231, 256` (plus the `<= 0.0001f` simultaneous-catch fraction window at line 226, which equals Tier-2 tolerance), `Fumbles.cs:194, 445`.
    - **Swept collision & QB/boundary gates:** `ContactGeometry.cs:171, 177, 183` (`linear >= 0`, `discriminant < 0`, `fraction > 1.0`), `OffenseCoordination.cs:312` (`score >= minWindowScore`, `rank > bestRank`), `FootballPhysics.cs:59-62` (`1e-4` ground/boundary tolerances).
  - Note on exemptions: **D-055 (`PlantStartCosine`, `PlantFullCosine`) is verified sound** via grep proof. **D-054 (`ContactFractionTieOverlap`) is sound in principle** once `NP-1` is fixed.

#### NP-3 · **Minor** · `detcheck` edge rows omit direct `NaN`/`±Infinity` inputs to `min_cs`/`max_cs`/`clamp_cs`
- **Where:** `playlab/crates/playlab-core/src/detcheck.rs:914-947` (at `2f17cec`).
- **Observed:** `EDGE64`/`EDGE32` exercise `±0`, subnormals, normal boundaries, and extreme finite values (and indirect `NaN`/`Inf` outputs from `acos`/`log`/`sqrt`/huge vectors), but do not pass explicit `NaN` or `±Infinity` into `min_cs`/`max_cs`/`clamp_cs` to directly lock native↔wasm C#-semantics propagation.

---

### 3. Architecture

#### NA-1 · **Major** · Rust `playlab-core/src/rng.rs` was not updated to implement D-039 (`DrawSite` parity, actor parameter, test-variant removal)
- **Where:** `playlab/crates/playlab-core/src/rng.rs:6-46` (at `2f17cec`).
- **Observed:** Although D-039 accepted semantic `DrawSite` names matching C#, moving test variants out of the production enum, and adding `actor` (D-008), `playlab-core/src/rng.rs` at `2f17cec` still defines `DrawSite { Unassigned = 0, Detcheck = 1, VectorCheck = 2 }` and `DrawRecorder<'a> = Option<&'a mut dyn FnMut(DrawSite, u64)>` with no actor ID. Landing this signature change before Phase 2 ports passing/contact/offense avoids touching every RNG call site later.

#### NA-2 · **Minor** · `GoldenCorpus.SelectCase` aborts on 900-tick timeouts instead of advancing seed; `detcheck.ps1` remains PowerShell/target-dir coupled
- **Where:** `src/OpenGridiron.Cli/GoldenCorpus.cs:328`, `src/OpenGridiron.Cli/GoldenSearch.cs:500-507`, `playlab/tools/detcheck.ps1:9-17`.
- **Observed:** `GoldenSearch.Run` catches `GoldenTickLimitException` and advances to the next seed, whereas `GoldenCorpus.SelectCase` lets it abort the entire export. Also, `detcheck.ps1` still requires PowerShell and hardcodes `target/tmp/detcheck-native.json` (breaks on custom `CARGO_TARGET_DIR`).

---

### 4. Coach UX

#### NC-1 · **Major** · Corpus v2 drops `strengthCall: "Flip"` to 0 cases and still lacks QB scramble runs, bootleg PA, motion/jet, designed QB runs, and match/sim-pressure defenses
- **Where:** `playlab/goldens/corpus.v2.json`.
- **Observed:** The 8×8 cross-coverage matrix + 13 targeted outcomes is a substantial upgrade for coaching workflows, covering 2-Man, Split-Field, Quarters, Cover 0/1/2/3, Cover 3 Blitz, red-zone, backed-up own-5, goal-line, INT, PBU, fumble recovery TD, safety, touchback, OOB, 5th-read completion, and RB screen. However:
  1. **0 QB scramble runs (`NF-1`):** Coaches cannot inspect escape lanes or QB rush threat vs. man/2-Man/Quarters coverage, and the gap is caused by Fix 2 rather than natural rarity.
  2. **0 `strengthCall: "Flip"` cases:** Regressed from 1 case in v1 to 0 in v2, leaving defensive strength-flip alignment completely untested in the golden suite.
  3. **High sack rates on deeper concepts** (`shotgun-verticals` 9/16 sacks, `singleback-play-action` 8/16 sacks, 1/8 completions; 30/141 sacks overall) — acceptable for parity under D-046, but should remain flagged for Phase 4 calibration.
  4. **Missing playbook concepts already in `content/base/plays/`:** bootleg PA (`pistol-boot-flood`), pre-snap motion/jet (`shotgun-jet-sweep`), designed QB runs (`shotgun-qb-draw`), and pattern-match/sim-pressure defenses (`base-34-seam-match`, `nickel-slot-fire-three`).

---

## Summary Table of New Findings

| ID | Category | Severity | Short description |
|---|---|---|---|
| **NP-1** | Port fidelity | **Blocker** | `ContactStartsOverlapping` compares `d² - r²` against `0` (denominator `1e-6`), passing 1-ULP overlaps (135/141 v2 cases `< 1e-4` of `r²`) and undermining D-054 |
| **NF-1** | Football | **Major** | Fix 2 (`78b702d`) breaks CPU QB scramble runs (16/16 scramble cases abort behind LOS; 0/15,200 search hits) and planner ignores `QuarterbackCrossedLineOfScrimmage` |
| **NF-2** | Football | **Major** | Fix 4 (`a15f093`) + `PlayOfficiating.cs:181` turns 4th-down defensive-impetus touchbacks into `TurnoverOnDowns`; `ExhibitionGameProgression.cs:81` reverses offensive safeties |
| **NF-3** | Football | **Major** | Fix 5 (`b6d15e5`) shared-roll simultaneous catch inverts proximity odds (36.7% INT when WR closer vs 23% when DB closer) and forces 100% `SimultaneousCatch` when `p_R <= p_D` |
| **NF-4** | Football | **Major** | Fix 3 (`9be199b`) misses `BallPhase.Preparing` strip-sacks (`ThrowHitStrip` = 0 draws), misses open-field reach-tackle strips, and teleports `FallForwardMeters` before stripping |
| **NP-2** | Port fidelity | **Major** | `MarginSite.TackleReach` is dead code (0/141 cases); critical RNG-gating and collision thresholds in tackle/contact/catch/fumble/offense remain uninstrumented |
| **NA-1** | Architecture | **Major** | Rust `playlab-core/src/rng.rs` at `2f17cec` not yet updated to D-039 (`DrawSite` parity, `actor` param, removing test variants) |
| **NC-1** | Coach UX | **Major** | Corpus v2 has 0 `strengthCall: "Flip"` cases, 0 QB scramble runs, and omits bootleg/motion/QB-run/match/sim-pressure plays from `content/base/plays/` |
| **NF-5** | Football | **Minor** | Fix 7 (`9d54c01`) `DesignedCatchX <= 0` heuristic promotes non-screen backfield checkdowns to Read #1 in custom plays |
| **NP-3** | Port fidelity | **Minor** | `detcheck` edge rows omit direct `NaN`/`±Infinity` inputs into `min_cs`/`max_cs`/`clamp_cs` |
| **NA-2** | Architecture | **Minor** | `GoldenCorpus.SelectCase` aborts on 900-tick timeouts instead of advancing seed; `detcheck.ps1` still couples to PowerShell and `target/tmp` |
