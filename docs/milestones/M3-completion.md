# M3 completion report — physical confrontation and contact physics

**Milestone:** M3 | **Branch:** `integration/m3-contact` | **Fix-cycle tip:** `3bb9c87`
**Baseline:** M2 integration `245e6ab` (492-test suite, passing gate) | **Date:** 2026-11-26

## 1. Executive summary

M3 adds an authoritative physical-confrontation layer to the passing slice: simplified swept-disc collision
detection, a bounded inelastic contact solver, multi-tick blocking engagements with shedding, tackle attempts
with wraps, drags, breaks and gang tackles, contested catches with deflections and interceptions, contact-induced
fumbles and deterministic loose-ball recovery. All of it resolves inside the existing fixed-tick kernel before
ball advancement, publishes immutable snapshots, and replays bit-identically. Four practice drills (open-field
tackle, line battle, contested passing, carrier contact) run headless through the CLI and interactively through
the Godot client with contact-aware animations and a simulation-fed debug overlay.

The module physics was delivered by seven DeepSeek V4.1 Flash Max delegates; the integration runtime, kernel
wiring, CLI, gate and all cross-cutting contracts were authored by the master agent. An independent review found
merge-blocking integration defects (unpublished contact poses, down-state overwrite in simultaneous tackles, an
engagement/fumble intent crash, shed re-engage churn, ghost engagements, rejected commanded passes, mutable
snapshot lists, a truncated-tape verification loophole). All were fixed, covered by six new runtime integration
tests, and re-reviewed. Human gameplay acceptance remains outstanding.

## 2. Work package status

| Package | Status | Evidence |
|---|---|---|
| M3-01 contracts and ordering | Complete | `dc498ac`, `85470e7`; contract doc; 5 contract tests |
| M3-02 collision and solver | Complete | `005f3ea`; 26 tests; allocation-free 22-body pile |
| M3-03 tackling | Complete | `dc2600f`; 43 tests; angle/speed calibration |
| M3-04 blocking and shedding | Complete | `bbab794`; 34 tests; leverage/technique tables |
| M3-05 contested catches | Complete | `466f6a6`; 25 tests; arbitration proofs |
| M3-06 fumbles and recovery | Complete | `30b65ba`; 33 tests; security/intensity table |
| M3-07 contact assets | Complete | `23aae79`; 16 clips; Blender + Godot import checks |
| M3-08 Godot drills | Complete | `ead167d`; `OPENGRIDIRON_CONTACT_CHECK_OK` |
| M3-09 independent tests | Complete | `d13baea`; 55 tests; measurements refreshed post-fix |
| M3-10 integration/tuning | Complete | `e862b5a`, `d81d991`, `3bb9c87`; gate `OPENGRIDIRON_CONTACT_OK` |

## 3. Model assignments (actual)

- Master/integration: the running OpenCode agent (DeepSeek V4.1 Flash harness model), no GPT/Gemini use.
- Delegates: every implementation, test, art and review subagent ran `opencode-go/deepseek-v4.1-flash` at
  `variant=max` (the requested DeepSeek V4.1 Flash Max). The T3 `delegate_task` namespace dropped from the
  harness after the first session move; delegates were launched through the native subagent tool with that
  explicit model on per-package git worktrees. Later sessions regained `delegate_task`; the final review used
  it. No model substitution occurred at any point.

## 4-5. Files, branches and commits

Module commits are listed above; integration commits on `integration/m3-contact`:
`a71e08a` (scenarios merge), `74bc365` (blocking merge), M3-05/M3-06/M3-02/M3-03 merges, `6e5be8a` (client
merge), `5cebe22` (parked review fixes), `3bb9c87` (full fix cycle). Key files: `Contracts/ContactContracts.cs`,
`Contracts/{GameplayCommands,MatchSnapshot,SimulationEvents}.cs` extensions, `Simulation/Contact/*`
(11 files), `Kernel/MatchRunner.cs` contact branch, `Cli/ContactCli.cs`, `scripts/test-contact.ps1`,
`tests/OpenGridiron.Tests/{ContactSolver,ContactTackling,ContactBlocking,ContactCatch,ContactFumbles,
ContactScenarios,ContactIntegration}/`, client contact scripts/scenes, `content/assets/{source,export}/m3/`,
`docs/milestones/M3-*.md`.

## 6. Contact solver

Swept planar discs; `Detect` emits at most one manifold per pair, ordered by fraction then first/second slot,
rewinding the proposed end-of-tick poses by the frozen 1/60 s. The solver applies mass-weighted, traction-limited
inelastic normal impulses (impulse budget mass × traction × 240 m/s² × dt), restitution above a 0.5 m/s closing
threshold, bounded positional correction (80 % of overlap, capped at 0.12 m per body per tick), and negative
balance deltas proportional to received impulse per unit mass and contact stability. Iterations relax dense
groups deterministically. Kinetic energy never increases; the solver is allocation-free and deterministic.

## 7. Collision geometry

Per-player planar discs with radius from `ContactAttributes.CollisionRadiusMeters` (0.34-0.44 m by position
profile); height used only for ball attachment and reach envelopes. Bodies are grounded (Z=0) and clamped to the
practice runoff, which ends at the end lines (goal line + end zone + runoff).

## 8. Tackling model

Eligibility requires an expressed Tackle intent, proximity within reach + radii, approach bearing within 150° of
the carrier's facing, tackler facing within 105°, and tackler balance ≥ 0.35. Styles derive from aggressiveness
(conservative wrap ≤ -0.5, aggressive ≥ 0.5). Attempt outcomes: missed, glancing, stumble, broken, wrapped,
dragging, completed, assisted; one seeded draw per executed attempt, one per sustained wrap tick. Displacement is
momentum-directed and bounded (carrier 0.25 m, tackler 0.18 m per tick), with a documented dragging speed bleed.
Down requires balance ≤ 0.35 and speed ≤ 2.5 m/s, or a completing wrap/assist.

## 9. Blocking and engagement

Explicit Block intents against a named opponent create engagements from a manifold; sustain resolves drive,
anchor, lateral redirect, leverage transitions, shedding (bull/speed/rip by aggressiveness) and disengagement.
Displacements are bounded at 0.025 m per body at 60 Hz, balance deltas ±0.05/tick, zero seeded draws. Smaller
technicians hold leverage with position; stronger defenders with poor alignment do not auto-win. A 30-tick
re-engagement cooldown plus separation expiry prevents shed churn and ghost engagements.

## 10. Balance and stability

Committed balance in [0,1] with deterministic recovery (0.02/tick when no contact damage), stumble recovery
above 0.6, monotonic Downed status within a tick, and contact-impaired catch evaluation below 0.35. Explicit
finite validation on finalized poses.

## 11. Catch contests and interceptions

All participants are evaluated by the M2 swept catch check; candidates are ordered by intersection fraction,
catch distance, then player ID. One draw per evaluated candidate; a failed offensive candidate drops, a failed
defender may deflect with a bounded, continuous velocity change that suppresses later candidates. The football is
never owned twice; no team priority; no boost. The scripted contested defense plays bounded outside leverage with
an undercut on every fourth seed, so catches, interceptions and breakups all occur.

## 12. Fumbles and recovery

Contact intensity (closing speed, mass ratio, carrier balance) crosses a threshold before a seeded draw is
consumed; chance depends on security, direction (blindside/ball-side/front), balance, downed state and technique.
Releases are bounded (18 m/s) and physically directed; loose balls reuse the M2 football physics and settle
inside bounds. Recovery orders candidates by first-reach fraction then player ID and commits at most one winner.
A fumble at the down moment is committed but the whistle ends the repetition (M6 officiating handoff).

## 13-14. Event ordering and possession guarantees

Movement facts in player order, then contact facts in causal order (engagement, attempt, broken, down), then
ball facts, then the single rep end; contiguous ordinals enforced by `StepResult`. The football has exactly one
owner or none; every publishing path validates owner-in-roster and phase-consistency; the contact projection is
immutably copied and validated against the roster, sorted and bounded. Contact replay reconstructs tick zero from
versioned options and compares hashes and ordered events each tick; the CLI verifier rejects incomplete tapes.

## 15. Animation and asset inventory

16 original clips on the unchanged M1 19-joint rig: TackleWrap, TackleDive, Stumble, BrokenTackle, FallForward,
Grounded, GetUp, OLStance, DLStance, BlockEngage, BlockDrive, BullRush, BlockShed, CatchElevated, PassBreakup,
CarryProtect. Canonical GLB 1,377,840 bytes, verified structure and Godot import; provenance row merged into
LICENSES/PROVENANCE.md.

## 16-17. Drill controls and debug visualization

CLI: `contact --drill open-field|line-battle|contested|carrier-contact` with seed/defenders/blockers/angle/
carrier-speed and recording; `contact-verify` proves deterministic replay. Client: `--contact` with the same
options; WASD movement, Tab to switch driven controller, E tackle, Q block, F shed, X protect, G recover, Space
pass, Z cycle block target, R reset, C camera, V debug (Off/Contact/Log/All: collision rings, balance bars,
leverage arrows, diagnostics, interaction log), B capsule toggle, P pause, Period step. All data comes from
committed snapshots and ordered events.

## 18. Tests and gates executed

- `dotnet test tests/OpenGridiron.Tests/OpenGridiron.Tests.csproj -c Release` → **719/719 passed** (includes 5
  contract, 26 solver, 43 tackling, 34 blocking, 25 contested-catch, 33 fumble, 55 scenario, 6 integration tests
  and all M0-M2 regressions).
- `scripts/test-contact.ps1` → `OPENGRIDIRON_CONTACT_OK` end to end: M0-M2 gates, four CLI rehearsals with
  `CONTACT_VERIFY_OK`, and Godot headless `OPENGRIDIRON_CONTACT_CHECK_OK contact_rigs=2 drills=4 asset=True`.
- `dotnet format` clean on all Apache projects; full-solution builds have zero errors.

## 19. Calibration results (executed, 20 seeds per cell)

Tackle by bearing/speed: frontal 90-100 % at every speed; ±30° 85-100 %; ±60° 70-90 % at low/medium speed and
0 % completed (100 % broken) at full sprint — the high-speed front-quarter break finding. Broken tackles: a
low-technique defender never downs a reference-or-better balance carrier at full speed (100 % broken 20/20);
reference/high technique completes every rep; low-balance carriers always go down. Engagements: high shed
technique sheds 100 % of engagements with a cooldown between re-engages; low shed never sheds and holds for the
cap. Contests: all outcomes occur; catches rise with wired hands (0 → 1 → 1 of 11/11/9 contests) with 1-2
interceptions per cell. Fumbles: low security 5-15 % by defender count, high security 0 %.

## 20. Benchmarks (Release, live-tick windows, this host)

Worst live row: 22-player contact tick p50 90.2 µs / p95 99.7 µs / p99 112.7 µs, ~10.8 KB/tick. Engagements p95
43.5 µs; tackle pressure p95 8.8 µs; contested flight p95 16.9 µs; dense 22-body pile solver p95 69.4 µs with
zero allocation; extended reps p50 1.20 ms/rep; 600-tick line-battle replay verified. All far inside the 5 ms
p95 target; host CPU model not recorded (limitation).

## 21. Independent reviews

Initial review (two reviewers): **do not accept** — critical unpublished poses, down overwrite, engaged-fumble
crash; high squad of lifecycle/validation defects. All were addressed in `3bb9c87` with regression tests, then a
fresh independent re-review verified the fixes by execution and probe. The re-review confirmed C1, C2/C3, H2, H3
and H4 fixed; it found one new merge-blocking regression introduced by the fix cycle — down-moment fumble reps
emitted `CarrierDowned` but no `PracticeRepEnded`, so a default carrier-contact scenario exited 1 and its replay
was rejected — plus a carrier-speed discontinuity above 0.72x, post-whistle balance drift, and three regression
tests weaker than their names. All were fixed: the whistle now always publishes exactly one rep end after the
ball facts, the contact projection fully freezes after the whistle, the carrier autopilot scales the sprint
intent to the requested speed, engagement expiry joins the re-engagement cooldown and resets statuses, the CLI
maps drill-bounds failures to usage errors and verifies exactly one rep-end event on the final tick, and the
fumble/ball-hand/cooldown tests now exercise their named paths (asserting forced fumbles, committed catches and a
25+ tick cooldown gap). The suite grew to 842 tests with all M4 module suites included; the M3-era suite plus
the six runtime integration tests is fully green. No new critical or high findings remained open after the
second pass; accepted limitations are listed below.

## 22. Visual evidence

Eighteen rendered contact poses inspected by the art delegate (temporary, not committed); client screenshots not
captured (headless evidence only). Human visual acceptance outstanding.

## 23. Known limitations and technical debt

- Contact finalization publishes bounded per-tick corrections (≤0.12 m) — no visible teleporting by contract.
- The line battle can run to the 1500-tick practice cap when blocks hold (documented as a successful protection
  rep).
- Fumbles at the down moment cannot be returned in the repetition (whistle policy; M6 officiating handoff).
- Scripted contested coverage is a bounded approximation, not coverage AI (M4).
- Per-tick contact pipeline allocation ~10.8 KB/live tick (immutable snapshots dominate); documented for M4+.
- Damaged-tackler assist/drag displacement uses carrier momentum by the module contract (documented).
- No foot IK; cosmetic pair alignment only; capsule fallback intact.
- Off-angle high-speed tackle attempts may break 100 % (recorded calibration finding, not tuned away).

## 24. Outstanding human validation

Controller feel, camera choices, animation timing/foot slide, and the readability of the debug overlay require
human play. All automated gates pass; acceptance is conditional on that review.

## 25. Acceptance criteria matrix (milestone gate)

| Criterion | State | Evidence |
|---|---|---|
| Players collide without passing through each other | Pass (automated) | solver suite; integration separation test |
| Contact numerically stable | Pass | dense pile, repeated contact, energy invariants |
| Mass/velocity/traction/balance/technique influence outcomes | Pass | calibration tables differentiate |
| User can attempt tackles against moving carriers | Pass | CLI + client drills |
| Poorly positioned tackles miss/fail | Pass | angle/bearing table |
| Ball carriers can break tackles | Pass | broken-tackle table 100 % vs weak technique |
| Multiple defenders in a tackle | Pass | assist tests + simultaneous-tackler integration test |
| Successful tackles produce authoritative downed state | Pass | monotonic down + rep end tests |
| Blocking allows meaningful movement | Pass | engagement tables + client drill |
| Blockers maintain/lose leverage; defenders shed | Pass | leverage/shed tables |
| Pass protection resists or succumbs | Pass (bounded) | line battle sheds/tackles; cap when held |
| Player profiles produce recognizable differences | Pass | balance/technique/shed tables |
| Receivers and defenders compete; defenders intercept; deflections | Pass | contest suite + contest table |
| Contact produces fumbles; loose balls follow physics; recovery | Pass | fumble suite + tables + recovery benchmark |
| Possession exclusive and consistent | Pass | validation + arbitration proofs |
| Simultaneous events resolve predictably | Pass | tie-break + down monotonicity tests |
| Contact animations visualize authoritative outcomes only | Pass | client event-driven selection; no visual physics |
| Godot drills launch and function | Pass (headless) | `--contact-check`; interactive command documented |
| Debug visualization explains interactions | Pass | overlay + interaction log |
| Headless scenarios == gameplay logic | Pass | same kernel; CLI replays verify |
| Scenarios reproducible | Pass | identical hashes/events across runs and replays |
| Previous regressions pass | Pass | 719/719 including M0-M2 |
| New contact/tackle/block/catch/possession tests pass | Pass | all module suites |
| Representative benchmarks execute | Pass | live-window table |
| Asset provenance/licensing documented | Pass | PROVENANCE row + M3-assets |
| No unresolved critical/high defects | Pass after fix cycle + re-review | review transcript |

## 26. Recommended M4 handoff

Build the football-intelligence layer on these foundations: versioned formation/assignment data and validator
(M4-01), QB reads and pressure response (M4-02), route/coverage execution for Cover 1/2/3 (M4-03), pass rush and
protection assignments (M4-04), and declarative play fixtures with AI-vs-AI scenarios (M4-05). The contact drills
and their diagnostics are the test bed; scripted drills should be replaced by assignment-driven policies behind
the same intent interface.
