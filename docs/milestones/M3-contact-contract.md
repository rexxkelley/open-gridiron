# M3 contact contract and ownership

Use the M2 integration at `245e6ab` (`integration/m2-passing`). The 492-test Release suite and the passing gate
were verified again on this host before M3 started. The founder's M2 human gameplay acceptance (controller feel,
catch visuals, camera) remains outstanding and is tracked separately from this milestone's automated readiness;
the M2 bullet-dispersion calibration finding in [M2 measurements](M2-measurements.md) stands unchanged.

The offline brief's ten work packages map onto the existing roadmap as follows. Roadmap IDs stay canonical.

| Brief | Roadmap | Owned paths and gate |
|---|---|---|
| M3-01 contracts and ordering | M3-01 (part) | Lead owns `Contracts/ContactContracts.cs`, the `CommandEnvelope`, `MatchSnapshot` and `SimulationEventKind` extensions, `Simulation/Contact/ContactTypes.cs` and this document. No parallel edits to shared contracts. |
| M3-02 collision and solver | M3-02 (part) | `Simulation/Contact/ContactGeometry.cs`, `ContactSolver.cs` and focused tests under `tests/OpenGridiron.Tests/ContactSolver`. No tunneling, stable ordering, bounded corrections. |
| M3-03 tackling | M3-02 | `Simulation/Contact/Tackling.cs` and `tests/OpenGridiron.Tests/ContactTackling`. Approach, miss, wrap, break, gang and down. |
| M3-04 blocking and shedding | M3-03 | `Simulation/Contact/Blocking.cs` and `tests/OpenGridiron.Tests/ContactBlocking`. Engage, sustain, drive, anchor, shed, disengage; bull/speed rush. |
| M3-05 contested catches | M3-01 | `Simulation/Contact/ContestedCatching.cs` and `tests/OpenGridiron.Tests/ContactCatch`. Multi-player eligibility, arbitration, deflection, interception. |
| M3-06 fumbles and recovery | M3-04 | `Simulation/Contact/Fumbles.cs` and `tests/OpenGridiron.Tests/ContactFumbles`. Contact-induced loss, loose-ball reuse of `FootballPhysics`, deterministic recovery. |
| M3-07 contact assets | M3-05 | `content/assets/source/m3/`, `content/assets/export/m3/` and `docs/milestones/M3-assets.md`. Original rig extension, documented provenance. |
| M3-08 Godot contact drills | M3-05 | Client changes and client docs only: drills A-D, contact-aware animation selection, debug overlay. |
| M3-09 independent tests | M3 gate | `tests/OpenGridiron.Tests/ContactScenarios/` and `docs/milestones/M3-measurements.md`. Independent of production code under `Simulation/Contact`. |
| M3-10 integration and tuning | M3 gate | Lead owns `Simulation/Contact/ContactRuntime.cs`, `ContactDrill.cs`, `Kernel/MatchRunner.cs` wiring, CLI contact commands, `scripts/test-contact.ps1`, tuning and this milestone's completion report. |

All implementation helpers are internal in `OpenGridiron.Simulation.Contact`; tests already have friend access.
Own listed files only. Keep intermediate checkout test doubles local and uncommitted. Godot, ragdolls, visual
physics and animation callbacks never write authoritative state.

## Shared state vocabulary

`ContactTypes.cs` (owned by the lead, frozen for this milestone) defines the cross-module records:
`ContactBody`, `ContactManifold`, `ContactAdjustment`, `ContactTuning`, `TackleResult`, `BlockResult`,
`FumbleDecision`, `RecoveryCandidate` and the per-position `ContactProfiles`. Public committed projections live
in `Contracts/ContactContracts.cs`: `ContactIntent`, `ContactAttributes`, `PlayerContactSnapshot`,
`EngagementSnapshot`, `ContactDiagnostics`, `ContactSnapshot`, `ContactOptions` and the contact enums.
`CommandEnvelope` gains an optional typed `Contact` beside movement and the ball action; legacy movement and
passing JSON omits it. `MatchSnapshot` gains an optional `Contact` projection validated against the roster.

## Authoritative tick order (contact drill)

The kernel retains its M0-M2 collect/validate/integrate/commit shape. Inside one committed tick of a
contact-enabled drill, after command collection and execution validation:

1. **Scenario intents.** Scripted participants (defenders, uncontrolled blockers) derive movement intents from
   the prior immutable snapshot before locomotion, exactly like M2 route movement. Controlled players use their
   admitted intents. Contact intents ride the same per-player envelope.
2. **Locomotion proposal.** `PlayerLocomotion.Advance` produces proposed poses in ascending entity ID, as in M1/M2.
3. **Collision detection.** Build `ContactBody` values from roster physical properties, contact attributes and
   proposed poses. `ContactGeometry.Detect` fills manifolds ordered by ascending swept first-touch fraction, then
   ascending first slot, then second slot. Pre-existing overlap uses fraction 0.
4. **Contact resolution.** Manifolds resolve in canonical order. Existing engagements and wraps sustain first;
   new blocking engagements and tackle attempts resolve next in the same order, reading live status,
   balance and committed displacement as each manifold resolves. The passive solver then separates every
   remaining overlapping pair. Intentional outcomes therefore see pre-solve proximity, and the solver
   resolves the residual overlap of the same tick; both write bounded adjustments to the committed poses.
   Downed status is monotonic within a tick: once any tackle completes, the carrier cannot be revived or
   reclassified by a later simultaneous contact, and the down fact is published before ball-outcome facts.
6. **Movement finalization.** Apply solver and intentional adjustments to produce the committed poses, clamp to
   practice bounds, validate finiteness and cap speeds. The finalized poses are what the kernel publishes;
   the ball stage then evaluates catches and recovery against those same-tick finalized bodies.
7. **Ball advancement.** A possessed ball attaches to the finalized carrier pose. Snapping, flight and loose
   balls reuse the M2 `FootballPhysics.Step` sweep against the same practice bounds.
8. **Catch opportunities.** An in-flight ball evaluates all eligible participants through
   `ContestedCatching`, ordered by ascending intersection fraction, then ascending catch distance, then player ID.
   Only one possession transition may commit per tick; the football is never owned twice.
9. **Contact-induced possession changes.** Resolved tackle/contact facts feed `Fumbles.EvaluateContact`;
   a committed fumble releases the ball into the loose state with plausible velocity. Loose-ball recovery
   evaluates candidates in ascending sweep fraction, then player ID. Interceptions use the normal possession
   transition with an `Interception` event.
10. **Practice termination.** Downed carrier, recovered loose ball, out of bounds, ball grounded/dead or the tick
    cap end the repetition with `PracticeRepEnded`; later ticks make no further outcome mutations. A carrier who
    fumbles at the down moment leaves a live loose ball under the M3 practice policy; full down-by-contact
    officiating belongs to M6 and is documented there.
11. **Events and snapshot.** Emit movement intents in player order, then contact facts in causal order, then ball
    facts, then rep end, with contiguous ordinals. Publish players, the ball projection and the contact
    projection in one atomic snapshot. `ComputeStateHash` covers the canonical contact state.

Seeded draws are consumed only at: each executed tackle attempt and each sustained wrap tick, each contact
whose intensity crosses the fumble evaluation threshold (the single highest-intensity carrier contact per tick
is evaluated), each evaluated catch-contest candidate in arbitration order, each evaluated recovery candidate in
order, and each scripted quarterback throw plan (the M2 `Quarterback.Plan` dispersion search consumes the same
outcomes stream). All from the versioned outcomes stream. Balance recovery, engagements, passive impulses and
blocking are deterministic without draws.

**Practice autopilot.** A controlled participant with no admitted command in a tick runs the scenario autopilot
for that tick (pursuit, tackle, block, shed, recover or the carrier's configured run). An explicit idle command
(zero axes, no contact action) is respected. This is practice-scenario behavior only; competitive simulation
profiles require explicit intentions. After the whistle, contact intents are rejected and the contact projection
freezes at the terminal snapshot; movement commands remain harmless.

## Tie-break and arbitration policy

- Manifold processing order: ascending fraction, then first slot, then second slot. Never collection iteration
  or registration order.
- Multiple simultaneous tacklers: each attempt resolves in manifold order against the live committed state. The
  first `Completed` down the carrier; later valid wraps in the same tick resolve `Assisted`. A downed carrier
  stays down; the down event fires once, before any ball facts of the same tick.
- Engagement lifecycle: a shed or disengaged pair enters a 30-tick re-engagement cooldown and does not re-engage
  in the same tick; engagements and wraps whose committed pair separates beyond contact reach expire with an
  `EngagementEnded` or `TackleBroken` fact even when no manifold exists.
- Simultaneous catch eligibility: candidates are ordered by ascending intersection fraction, then ascending
  catch distance, then ascending player ID. Execution is attempted in that order; a failed offensive candidate
  drops, a failed defensive candidate may deflect (removing later candidates) or drop. The first success
  acquires exclusive possession; no team priority exists. A physically eligible defender is never barred because
  the pass targeted an offensive receiver, and no artificial speed boost exists.
- Simultaneous loose-ball recovery: ascending sweep fraction to the ball, then ascending player ID. One
  recovery event; duplicates rejected.
- A quarterback hit during `Preparing` before the release tick: high-intensity contact strips the ball loose
  (`FumbleReason.HitWhilePreparing`) and cancels the scheduled release. Contact after the release tick commits
  as balance damage only; the in-flight ball is unaffected.
- A receiver contacted during a catch: the contest combines the M2 catch check with the contact's balance effect;
  heavy contact forces `ContestOutcome.ContactIncompletion` before skill execution.
- Players losing possession near the ground follow the fumble model; the downed state and the loose ball are
  both committed in one tick with the fumble event before the recovery window.

## Implementation signatures

`ContactGeometry.Detect(ReadOnlySpan<ContactBody> bodies, Span<ContactManifold> candidates, Vector2 halfExtents) : int`
fills at most one manifold per unordered pair, returning the candidate count in canonical order. Detection uses
swept planar discs of the configured collision radius. `SweptFraction(in ContactBody, in ContactBody, float dt)`
is the shared conservative-advancement primitive used by tests.

`ContactSolver` is constructed with validated `ContactTuning`.
`Solve(ReadOnlySpan<ContactBody> bodies, ReadOnlySpan<ContactManifold> manifolds, Span<ContactAdjustment> adjustments, float dt)`
accumulates deterministic inelastic impulses, positional correction up to the bounded budget and balance deltas.
Corrections never exceed `MaximumPositionCorrectionMeters` per body per tick.

`Tackling.Check(in ContactBody tackler, in ContactBody carrier, ContactIntent intent, bool manifoldThisTick, float dt) : TackleEligibility`
where `TackleEligibility(bool Eligible, TackleReason Reason, float ClosingSpeedMetersPerSecond, float ApproachAngleRadians)`.
`Tackling.Attempt(in ContactBody tackler, in ContactBody carrier, ContactIntent intent, in ContactManifold manifold, in WrapState wrap, float dt, ref SplitMix64 random) : TackleResult`
resolves one attempt into miss, glancing, stumble, broken, wrap or completed, with bounded carrier/tackler
displacement and balance deltas. `Tackling.Sustain(in ContactBody tackler, in ContactBody carrier, in WrapState wrap, float dt, ref SplitMix64 random) : TackleResult`
advances an established wrap toward completion, dragging or being broken. `WrapState(int TacklerSlot, int CarrierSlot, SimulationTick StartedTick, float GripTension)`
lives in contact runtime state. Tackle style derives from intent aggressiveness: at most -0.5 conservative wrap,
at least 0.5 aggressive; standard otherwise. Commitment movement is bounded by the tackler's own locomotion
budget. Defenders never magnetically snap to the carrier.

`Blocking.Engage(in ContactBody blocker, in ContactBody defender, ContactIntent intent, in ContactManifold manifold, float dt, ref SplitMix64 random) : BlockResult`
and
`Blocking.Sustain(in ContactBody blocker, in ContactBody defender, in EngagementState engagement, ContactIntent blockerIntent, ContactIntent defenderIntent, float dt, ref SplitMix64 random) : BlockResult`
create, maintain, drive, anchor, redirect and shed engagements with bounded displacement. `Shed` intents feed
riposte leverage; rush technique derives from aggressiveness (-1 bull rush anchor test, +1 speed rush, default
rip/swim approximation). `EngagementState(int BlockerSlot, int DefenderSlot, SimulationTick StartedTick, EngagementLeverage Leverage)`
lives in contact runtime state. Both players remain independently simulated bodies.

`ContestedCatching.Collect(Vector3 from, Vector3 to, Vector3 ballVelocity, ReadOnlySpan<ContactBody> participants, ReadOnlySpan<CatchAttributes> skills, ReadOnlySpan<bool> defenderFlags) : int`
reuses the M2 `Catching.Check` sweep per participant, flagging defenders. The shipped `Resolve` takes the
participants, per-participant catch skills, the ball and a parallel contact-impaired span in addition to the
candidates, because catch execution needs team, skill and same-tick contact context; the approved policy is
unchanged — one draw per evaluated candidate, impairment checked before the execution roll, exclusive winner.
`ContestResolution(ContestOutcome Outcome, PlayerId Winner, PlayerId? Deflector, Vector3 DeflectionVelocityMetersPerSecond, CatchReason Reason)`
returns a bounded deflection velocity derived from the actual ball sweep; the ball never teleports.

`Fumbles.EvaluateContact(in ContactBody carrier, in ContactBody contact, float contactIntensity, bool carrierDowned, ref SplitMix64 random) : FumbleDecision`
and
`Fumbles.EvaluateThrowHit(in ContactBody quarterback, float contactIntensity, ref SplitMix64 random) : FumbleDecision`
gate possession loss on security, intensity, direction and balance with seeded variation.
`Fumbles.Recovery(ReadOnlySpan<RecoveryCandidate> candidates, ReadOnlySpan<ContactAttributes> skills, float dt, ref SplitMix64 random) : RecoveryResolution`
where `RecoveryResolution(bool Recovered, int WinnerSlot, PlayerId Recoverer)`.

The integration owner (M3-10) owns `ContactDrill.Create(ContactOptions?) : MatchRunner`, the contact runtime that
stages the tick order above, scenario rosters for the four drill kinds, CLI contact commands and the gate
script. A reset replaces the runner, as in M2.

### Practice scenario construction

- Open-field approach bearings are constructed at a meeting point: the carrier runs at the configured speed to
  the meeting point while the defender starts on the bearing ray from that point already moving toward it, so
  the contact bearing equals the calibrated angle at any carrier speed. Extra defenders fan a few degrees and
  converge on the same point.
- Carrier contact spreads defenders laterally with spacing compressed for large rosters so every spawn stays
  inside the practice runoff; defenders intercept the carrier's committed path with a closing-time lead, and the
  imminent-reach intent keeps tackle attempts flowing at high closing speeds.
- The contested drill scripts a route-aware quarterback throw after a 45-tick warmup; coverage mixes outside
  leverage on the far shoulder with an aggressive undercut on every fourth seed; a 6-second settle window ends
  deflected-ball repetitions.
- The line battle ends by a tackle (a rusher reaching the quarterback) or the 1500-tick practice cap; a held
  pocket is a successful protection repetition rather than an error.

## Numerical checks

All contact outputs are finite; balance stays in [0, 1]; positional correction is bounded per tick; the solver
never increases total planar kinetic energy; effective contact mass derives from mass, traction and normalized
strength. Tackle outcomes depend on relative velocity, approach angle, reach, balance and technique rather than
a single rating roll. At 22 players the solver is a straightforward pairwise sweep: no spatial partitioning
before measurement justifies it. The 60 Hz tick rate is unchanged; p95 tick target remains under 5 ms on the
declared reference host, recorded from actual Release runs.

## Assets and presentation

M3-07 extends the M1 rig convention (Blender 1 unit = 1 m, local -Y forward, +Z up; GLB local +Z forward) under
`content/assets/source/m3/` with reproducible scripts and exports under `content/assets/export/m3/`. Canonical
export: `player-contact.glb` using M1 joint names and ground root. Priority clips: `TackleWrap`, `TackleDive`,
`Stumble`, `BrokenTackle`, `FallForward`, `Grounded`, `GetUp`, `OLStance`, `DLStance`, `BlockEngage`,
`BlockDrive`, `BullRush`, `BlockShed`, `CatchElevated`, `PassBreakup`, `CarryProtect`. Optional extras may be
authored only after the priority set passes inspection. Paired clips are cosmetic; alignment uses committed
contact orientation, facing and fraction, never authoritative writes. The client stages exports at
`res://assets/m3/`. Capsule fallback stays functional.

M3-08 publishes four drills: A open-field tackle (either participant controllable, configurable approach),
B line battle (blockers versus rushers with a protected pocket target), C contested passing (QB, receivers,
scripted defenders), D carrier contact (carrier, multiple defenders, optional blockers, fumbles and recovery).
The debug overlay consumes committed contact snapshots, events and CLI diagnostics: collision radii, manifolds,
balance, engagement leverage, tackle eligibility/outcome, contest candidates, fumble triggers and an
interaction log from the ordered event stream. The Godot scene never re-computes gameplay outcomes.

## Acceptance

M3 is complete when the milestone gate in `MASTER_PLAN.md` §M3 holds: tackle, block, contested catch and
interception drills produce repeatable seeded outcomes with sensible controlled-parameter effects; no tunneling,
no possession duplication, no animation suction; every new subsystem suite, the M2/M1/M0 regression suites and
`scripts/test-contact.ps1` pass on the integrated branch; measurements record real tackle/block/contest/fumble
calibration batches and 22-player contact benchmarks; and the founder accepts human gameplay. Unverified items
are reported as unverified.
