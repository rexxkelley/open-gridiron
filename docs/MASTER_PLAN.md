# OpenGridiron — Master Development Plan

**Version:** 0.2 | **Date:** 2026-11-25 | **Status:** Proposed implementation baseline, product decisions ratified

## 1. Vision and release strategy

Build an open-source, modern, playable American football game and an independently usable football simulation SDK. Gameplay is authoritative; graphics communicate outcomes rather than determine them. A player can ultimately participate as an athlete, team controller, coach, general manager, commissioner or spectator in a shared football universe. The project is offline-capable by default, uses original fictional branding and aims to support commercial and noncommercial SDK reuse.

First proof: a player can control a quarterback, call a play, read coverage, pass a physically simulated ball, and see a catch or interception, with 22 active players and replayable outcomes. First public gameplay alpha: a complete exhibition match with two fictional teams, basic playbooks, special teams, rules, controller support, credible contact, clear UI and stable performance. A later 1.0 targets polished exhibition, basic offline franchise, stable networked 1v1 and data modding; full 11v11 human control, advanced careers and other ecosystem features may ship after 1.0 if not ready. No arbitrary calendar deadline is imposed. Release on demonstrated quality, not code volume.

### Ratified decisions (ADR index)

| ID | Decision | First implementation |
|---|---|---|
| ADR-001 | Configurable simulation-first platform | Simulation profile only; validated parameter overrides |
| ADR-002 | Godot + C# | Godot 4 .NET desktop client, pure .NET core |
| ADR-003 | Modular stylized realism | Debug capsules then one rig, materials and asset manifest |
| ADR-004 | Modular physics backends | Kinematic locomotion, ball and contact resolver; cosmetic IK/ragdoll |
| ADR-005 | Hybrid football intelligence | Assignments, bounded perception, utility scoring; ML later |
| ADR-006 | Intent-based input | Traditional controls through shared typed commands |
| ADR-007 | Multidimensional player model | Physical, technical, cognitive and behavioral fields used by first drills |
| ADR-008 | Declarative strategy | Versioned JSON, finite composable primitives, semantic validator |
| ADR-009 | Integrated game modes, gameplay first | Practice, exhibition; persistent universe later |
| ADR-010 | Unified network architecture, 22 human positions | Local authority, then network 1v1, then full position control |
| ADR-011 | Tiered extensibility | Data packs, then config, scripting, trusted plugins and backends |
| ADR-012 | Multi-resolution simulation | L0 and L1 identical core; L2 only after measured need |
| ADR-013 | Configurable rules, professional reference | Versioned professional-style rules; competition module separate |
| ADR-014 | Event-driven broadcast | HUD and offline SFX consume semantic events; commentary and film later |
| ADR-015 | Layered licenses, founder-led governance | Apache-2.0 core/SDK; GPLv3 client; CC BY 4.0 original assets/docs |
| ADR-016 | Portable ecosystem, desktop first | Windows/Linux, then macOS/Deck; standalone Linux server |
| ADR-017 | Contract-first parallel vertical slices | Small worktrees, integrated demos, independent review, CI gates |

### Guardrails

- Do not build a generic game engine, universal scripting language, distributed microservice architecture, full ECS framework or generalized plugin loader before a vertical slice requires it.
- A module boundary can initially be a namespace/folder. Extract projects and public interfaces after a second consumer or independently testable responsibility justifies them. Do not mistake a planned extension for an implemented feature.
- No AI inference, third-party account, network access, or proprietary player data required to play the base game.
- No official NFL, NCAA or team branding, athlete likenesses or copied commercial game assets. Dataset rights are evaluated independently of code licenses.
- Every milestone ends in an executable demo, repeatable scenario or measurable release gate. Failed gate stops expansion.

## 2. Technical baseline

| Area | Default / proposed decision |
|---|---|
| Language | C#; nullable enabled, analyzers, deterministic build configuration |
| Runtime | Supported .NET LTS compatible with pinned Godot 4 .NET editor/export templates; prefer .NET 10 if smoke tests pass, otherwise documented supported target |
| Client | Godot 4 .NET, forward renderer initially; profile compatibility renderer as needed |
| Simulation | Pure .NET, System.Numerics vectors, fixed 60 Hz initial tick, single authoritative writer |
| Physics | Custom reference movement/ball/contact modules; Godot physics/Jolt only for cosmetic interactions until proven otherwise |
| Content | System.Text.Json, versioned schemas, stable IDs; glTF/GLB assets, Blender authoring with optional MCP-assisted tooling |
| Tests | xUnit, scenario fixtures, property/invariant tests, BenchmarkDotNet when needed |
| Persistence | Versioned snapshots + replay files; SQLite for franchise later; atomic writes |
| Networking | Explicit versioned binary or compact messages; transport selected after loopback/LAN spike (UDP-based library or equivalent) |
| CI | GitHub Actions, Windows/Linux test matrix, pinned toolchain, locked dependencies, artifact builds |
| Observability | Structured events, tick profiler, command traces, crash reproduction bundles; no telemetry by default |
| Distribution | GitHub and itch.io first; Steam, NuGet and OCI server images later |

M0 pins actual tested versions in global.json, Directory.Packages.props and a tooling manifest. No guessed latest version is mandated. Godot C# desktop exports are documented; browser client is a separate future implementation rather than a promised Godot web export.

## 3. Repository blueprint and licensing boundaries

```text
OpenGridiron/
  README.md
  AGENTS.md
  CONTRIBUTING.md
  SECURITY.md
  LICENSES/                  # canonical license texts, asset provenance
  NOTICE                     # required third-party notices
  global.json
  Directory.Build.props
  Directory.Packages.props
  OpenGridiron.sln
  .github/workflows/
  docs/
    architecture.md
    simulation-spec.md
    rules-reference.md
    content-spec.md
    ASSET_PIPELINE.md
    INITIAL_AGENT_PROMPTS.md
    START_HERE.md
    adr/
    milestones/
  src/
    OpenGridiron.Contracts/  # stable IDs, commands, snapshots, events (Apache)
    OpenGridiron.Simulation/ # authoritative world, rules, physics, AI (Apache)
      Kernel/ Physics/ Ball/ Contact/ Rules/ Intelligence/ Strategy/ Players/
    OpenGridiron.Content/    # loader, validation, manifests (Apache; extract when needed)
    OpenGridiron.Cli/        # headless drills, replay, batch simulation (Apache)
    OpenGridiron.Server/     # authority host and network transport (Apache; later)
    OpenGridiron.League/     # schedules, rosters, persistence, fast simulation (Apache; later)
    OpenGridiron.Client/     # Godot project, UI, cameras, animation, audio (GPLv3)
    OpenGridiron.Tools/      # film room and editors; decide license per tool before creation
  content/
    base/                    # fictional rosters, playbooks, rules, profiles
    assets/                  # original CC BY 4.0 art/audio, documented exceptions
      source/                # editable Blender files and reproducible source scripts
      export/                # validated GLB assets (runtime imports via client adapter)
    schemas/
  tests/
    Unit/ Scenarios/ Integration/ Replay/ Architecture/ Performance/
    fixtures/
  scripts/
```

Do not scaffold every future project with empty files. Start Contracts, Simulation, CLI, Client and Tests; content can be a folder and a loader within Simulation until justified. The simulation and Apache modules never reference the GPL client or its code. Dependencies from client to Apache modules are permitted subject to applicable notices and GPL obligations for the combined distribution. The Apache SDK is independently distributable. Use SPDX headers/metadata; review GPLv3-only versus GPLv3-or-later, tool licenses and plugin boundaries before external release. Do not imply plugin isolation automatically solves licensing. Track provenance for every asset, package and dataset, including AI-assisted outputs. Founder-led maintainers approve ADRs; DCO signoff, human accountability, public RFCs for breaking interfaces, security disclosure path and release checklist.

## 4. Architecture and simulation lifecycle

The M0-02/03 baseline for founder review is detailed in [architecture](architecture.md), [simulation specification](simulation-spec.md), [shared contracts](shared-contracts.md) and [supplemental ADRs 018–021](adr/README.md). This section preserves the product baseline and initial sketches. Use those specifications for the v1 API, coordinate sign conventions and tick-level requirements.

```mermaid
flowchart TD
  H[Human input] --> CMD[Validated tick-stamped commands]
  A[AI policies] --> CMD
  N[Network clients] --> CMD
  CMD --> S[Authoritative simulation]
  P[Validated roster, profile, rules, playbook] --> S
  S --> R[Snapshots and semantic events]
  R --> G[Godot presentation]
  R --> C[CLI and statistical harness]
  R --> F[Replay and All-22 film room]
  R --> T[Network replication]
  R --> L[League and career state]
```

Contracts are data only, no Godot types. Simulation owns state mutation and composes reference subsystems in process. A local match host runs the same Step operation as a dedicated server. AI produces intent, never teleports entities or writes directly to match state. Presentation can interpolate snapshots, animate footwork, choose cameras and play effects but cannot award catches, touchdowns, possession or penalties. League state consumes finalized game summaries; it does not mutate an active play. Config is immutable during a match unless rules explicitly allow a validated transition. Capture content hashes, seed, rules version, backend and build identity at match start.

### Coordinate and time conventions

- Internal SI units: meters, seconds, kilograms, radians; display yards, mph, feet/inches and pounds through presentation conversions. Longitudinal X, lateral Y, vertical Z in the core; origin at field center, ground Z=0. Godot adapter maps axes explicitly (e.g. core X,Y,Z -> Godot X,Z,-Y), with tests for handedness, bounds and direction.
- Reference field: 100 yards between goal lines, 10-yard end zones and 53 1/3-yard width. Field geometry, hashes and boundaries come from rules data, not rendering mesh sizes. Internal spot precision remains distinct from display rounding.
- Tick number is integer; initial fixed dt=1/60 second. Match/play clocks are integer ticks or explicitly rounded integer time units. Clock controls are rule events, not wall time. Seeded PRNG algorithm and version are explicit, with separate streams for outcomes, AI and world generation. Stable entity ordering and tie-breaks are required.
- Same build, runtime, architecture, inputs and content must replay identically. Cross-platform bitwise equality is a research goal, not a requirement for server-authoritative networking. Compare normalized snapshots/tolerances across platforms; no promise of floating-point determinism across CPUs.

### Proposed tick order (freeze during M0)

1. Dequeue commands for tick; validate ownership, sequence, limits and current phase.
2. Read immutable previous-tick perception view; schedule AI decisions in stable order (not necessarily every tick).
3. Resolve assignments, player intentions and legal action starts; consume resources/cooldowns.
4. Integrate player locomotion, propose ball motion and collision candidates.
5. Resolve player-player, player-ball and ground/boundary interactions with ordered time-of-impact or bounded substeps; apply possession/contact transitions consistently.
6. Run rules and officiating against resolved facts (including dead-ball, spot, score and penalties); suppress events after play end.
7. Commit state; produce ordered immutable events, stat facts and snapshot; hash canonical replay state at configured checkpoints.
8. Deliver snapshots/events to external consumers after commit; no callbacks into mutation loop.

Exact order of catch/contact/goal-line/boundary arbitration is tested through scenario fixtures. No wall-clock I/O, async tasks or nondeterministic iteration inside authoritative Step. Parallelize independent matches before parallelizing individual player ticks.

### Minimal contracts (illustrative C#, not frozen API)

```csharp
public readonly record struct PlayerId(int Value);
public readonly record struct Tick(long Value);
public interface IMatchSimulation
{
    MatchSnapshot Current { get; }
    StepResult Step(ReadOnlySpan<GameplayCommand> commands);
}
public interface IPlayerPolicy
{
    void Decide(in PlayerObservation observation, ICommandSink output);
}
public interface IMatchHost
{
    CommandReceipt Submit(in CommandEnvelope command);
    MatchSnapshot Snapshot { get; }
}
```

Use discriminated command variants (Move, Sprint, Snap, Pass, Handoff, CatchIntent, TackleIntent, BlockIntent, SwitchControl, CallPlay, Audible, Timeout, etc.) and schema versions. A command envelope includes match ID, controller ID, sequence, intended tick, target player/team and bounded payload. SwitchControl is an authority request, not unrestricted entity ownership. Reject malformed, stale, unauthorized and nonfinite inputs; clamp valid analog axes. Host owns input windows, pause and buffering. Do not expose mutable state through snapshots or public APIs. Prefer immutable values or safely scoped buffers over copying entire worlds every tick; profile first.

Physics replacement contracts are initially internal: locomotion resolves bounded desired motion; contact returns impulses/engagement/outcome facts; ball solver returns trajectories and contacts; rules decide the legal consequences. Version each backend and its state codec before third-party support. A backend must satisfy capability and replay tests before use in competitive play. AI observation contains self, permitted opponent observations, assignment, clock and contextual information; debug omniscient state is a separate channel.

### Data ownership

| State | Owner | Consumers |
|---|---|---|
| Player physical/possession state | Match simulation | renderer, replay, network |
| Down, distance, clock, official score | Rules module | HUD, stats, strategy |
| Player assignment and intent | Strategy/AI + command resolver | movement, film room |
| Season/career, contracts, injuries carried over | League module | roster generation, UI |
| Presentation interpolation, FX, camera | Godot client | local display only |
| Static content and profile | Validated content catalog | simulation, UI, server manifest |

## 5. Gameplay systems specification

### Player modeling

Separate immutable PlayerDefinition (ID, position eligibility, body measurements, baseline skills, traits) from MatchPlayerState (pose, velocity, stance, fatigue, possession, balance, injury effects, assignment, perception memory) and CareerPlayerState (age, progression, potential, experience, morale, persistent injuries). Internal physical fields have units and realistic bounds; skill/trait fields have explicit semantics and normalization. Derived display ratings and scheme-specific overall scores do not drive the simulation directly. Add attributes only when a mechanic uses them.

Initial active fields: mass, max speed, acceleration/deceleration, turn rate, reach, reaction delay, endurance, throw speed/dispersion, catch skill, contact strength, leverage/technique, coverage recognition and risk tendency. Later: footwork, release styles, spatial awareness, stamina recovery, blocking/tackling techniques, scheme familiarity, confidence and scouting uncertainty. Test that controlled attribute changes predictably affect outcomes; avoid a hidden overall-rating roll.

### Locomotion and contact

Move by desired heading/speed, with acceleration, braking, lateral movement, turning constraints and stamina. Player collider initially a swept capsule/planar footprint with height and reach metadata. No unbounded impulses, player tunneling or frame-rate-dependent movement. Contact candidates use relative velocity, approach angle, body mass, stance, leverage, balance, grip and technique. Engagements model sustained blocking/pushing and shed attempts, rather than immobilizing players in animation locks. Tackles support miss, stumble, wrap, broken tackle, down and multi-player assistance; add gang tackle only after pairwise stability. The simulation decides downed state and possession. Animation maps outcomes to clips and IK; cosmetic ragdoll cannot alter gameplay. Ball interactions use swept collision, catch windows and continuous crossing tests for field boundaries. Throw aim/velocity/arc and release timing determine flight; catch eligibility depends on reachable space, orientation and contest, with seeded skill dispersion, not an invisible predetermined result. Handoffs, laterals, fumbles, interceptions and kicks are explicit ownership transitions. Use one authoritative possession source; never duplicate a ball.

### Football intelligence

1. Strategy selects personnel, play, tempo and clock approach using scoreboard and history.
2. Tactical logic handles audible, motion, protection and coverage changes.
3. Assignment executor defines landmarks, routes, gaps, leverage, zone/man responsibilities and pursuit.
4. Perception limits observation by facing, range, occlusion approximation, reaction latency and uncertainty; teammates can share explicit signals only.
5. Utility scoring chooses legal actions from assignments and observations with commitment/hysteresis to avoid oscillation.
6. Physical execution applies actual capabilities, context and fatigue.

Start QB read progression, receiver route following, man coverage, then Cover 2/Cover 3 zone, pass rush and protection, pursuit, gap fits and run blocking. Add option routes, pattern matching, blitz pickups, play-action, RPO, disguised coverages, stunts, audibles and coaching adaptation only when primitives work. Log scored alternatives and reasons in diagnostic mode. No runtime LLM requirement. Future learned policies use the same bounded observation/command interface; train offline, version weights, audit legality and latency, and gate competitive use.

### Declarative strategy

Versioned JSON fields: ID, personnel, formation slots and eligibility, alignment offsets in yards or explicitly declared SI units, assignments by slot, route primitives and ordered landmarks, protection/run blocking rules, QB progressions and reads, defensive coverage zones/keys, conditions from a bounded predicate vocabulary, allowed adjustments. M0 schema fixtures include valid and invalid data. Validate duplicate slots, invalid position references, legal formation at snap, route bounds, conditional depth, unresolved IDs and unsupported primitives. No arbitrary code eval. Compile definitions into immutable execution plans once loaded. Built-in plays, coach AI, mods and later visual editor share format. Example initial play: shotgun slants versus Cover 1, with five linemen in protection and all eligible slots defined; no hardcoded receiver coordinates in AI.

### Rules and game state

Explicit match/play phases: Setup -> PreSnap -> LiveBall -> DeadBall -> Administration -> next PreSnap; quarter/halftime/overtime/final are match-level transitions. Model line of scrimmage, eligible receivers, downs and line to gain, spot, scoring, clocks, possession changes, boundaries, forward/lateral pass, grounding, touchback/safety, kickoff/punt/field goal/PAT/2-point conversion, substitutions, timeouts and penalties. Add basic offside/false start and holding before more complex interference and replay review. Use factual events (ball crossed plane, player touched ground, contact timestamp) plus versioned rules adjudication. Reference rule year pinned after official source review, not presumed identical to current NFL rules. Document unsupported cases in each alpha release. Rule data changes dimensions/limits/scoring where possible; new mechanics may still need code. Competition rules (scheduling, divisions, contracts) stay outside on-field officiating.

### Controls and profiles

Traditional gamepad controls first: analog movement, snap/pass targets, sprint, catch/tackle intent, switch player, play selection; keyboard fallback and rebinding. Advanced passing placement and manual techniques later. Simulation, Competitive, Casual, Arcade and Custom are versioned profiles that adjust input assistance, reaction/dispersion, physics modifiers and rules only within supported bounds. Reference Simulation shipped first. Assist settings are separate from difficulty; difficulty changes opponent skill/decisions, not secret physics boosts. Network match locks profile hash and assist policy.

### Presentation and accessibility

Start debug field, team colors, capsules, ball, basic camera and HUD. Parallel spike: standardized humanoid rig, equipment attachment sockets, locomotion blend, route cut, catch pose and contact visualization. Validate root motion cannot become authoritative; compensate for stride mismatch using animation rate/IK. Stylized realistic proportions, readable uniforms, interchangeable asset packs. Camera modes behind offense, sideline, overhead All-22; readable field markings, down/distance, clock, possession, target markers. Audio via committed events; deduplicate predicted/confirmed events. Offline contextual commentary templates and licensed recordings later; optional generative commentary must not block simulation, use voice rights and explicit opt-in if external. Accessibility includes remappable inputs, color-independent cues, UI scale, subtitles, camera shake toggle, reduced motion, controller navigation.

The technical artist owns Blender source and exported assets, not simulation contracts or runtime client code. Follow `docs/ASSET_PIPELINE.md` for the M0 conventions and M1 rig spike. MCP is an authoring convenience only; the game and reproducible asset export must not require an AI connection.

## 6. Networking, replay and simulation resolutions

Local host uses same command admission and ownership model as server. Dedicated Linux .NET process runs authoritative simulation; clients submit intents only. Start loopback two clients early, then LAN/Internet 1v1, 2v2 and position-locked 11v11. Server assigns ownership per player/team/phase; conflict policy handles switching, coach play calling, substitutions and disconnect AI takeover. 60 Hz simulation and 20–30 Hz snapshots are initial targets, not measured requirements. Reliable control/roster/phase messages, sequenced input and state streams, bounded buffers and packet size; transport spike measures loss, RTT, jitter and platform compatibility. Interpolate remote entities; predict local movement when practical and reconcile server state. Do not predict definitive catches, tackles or scoring until validated. Lag compensation must respect possession and competitive fairness; avoid general rewind of entire match initially. Reconnect sends full snapshot plus event cursor; spectator receives delayed/limited data as policy requires. Host validates content/backend/profile versions; no remote native code install. Rate limit messages, reject unauthorized commands, fuzz decoder, cap message sizes and resource use. Private lobbies/community servers before public matchmaking. Authentication and encryption requirements reviewed before Internet public release.

Replay file contains format/build/backend version, content hashes, initial snapshot, seeds/PRNG state, tick-indexed accepted human/AI intents or reproducible policy version, periodic checkpoints, state hashes and committed events. For forensic replays prefer accepted intents, with policy recomputation as optional diagnostic. Exact playback only for compatible versions; visual playback uses snapshots when full resimulation is not supported. Store checkpoint intervals and compression based on benchmark, not arbitrary permanence. Film room reads replay snapshots, routes, coverage/decision telemetry and official events. Include diagnostic export with user consent, no private user data by default.

L0 interactive and L1 headless use identical simulation, differing only in presentation and wall-clock pacing. L2 reduced-spatial/play-level accelerated engine later if throughput demands it; shared attributes, strategic concepts, rules and stat definitions; compare by seeded cohorts and scenario-conditioned outcome distributions. Never label L2 as identical play-by-play. Historical aggregation is optional future L3 after L2. No fidelity switching mid-live-play initially.

## 7. Persistent football universe and mod ecosystem (later)

League domain: stable player/team/coach/league IDs, season/week schedule, standings, tiebreakers, playoffs, draft, roster limits, contracts/cap, trades, free agency, scouting uncertainty, coaching schemes, aging/development and injuries. Start a small fictional league then professional-style 32-team reference; scheduling and tiebreak rules must be tested. SQLite migrations and atomic save transactions; save metadata includes schema/content hashes and simulation version. Role-specific controllers (athlete, coach, GM, commissioner, spectator) operate against same league state, not separate contradictory saves. Player career and coaching career require meaningful progression, position-specific controls and transitions; collegiate recruiting and other leagues deferred. Franchise loop: choose team, play/watch/simulate match, advance week, review stats and roster, progress season. Fast sim calibrated before long historical runs. Avoid building salary cap/CBA complexity before the first playable game.

Tier 1: content manifest, fictional rosters, teams, logos, equipment and assets. Tier 2: profiles, rules, formations, playbooks and league definitions. Tier 3: sandboxed scripting with bounded time/memory, capabilities denied by default, deterministic hooks and no filesystem/network unless explicitly designed; choose runtime after threat-model spike. Tier 4: trusted native C# assemblies, explicit opt-in, run with host privileges; no claim of .NET in-process sandbox. Tier 5: compatible replacement backends, including experimental AI/physics. Mod manifest: ID, version, engine range, dependencies, hashes, license, capabilities, entry points, ordering/conflict declarations. Reject path traversal, oversized archives, invalid references and dependency cycles; data-only loading does not execute arbitrary code. Multiplayer matches pin gameplay manifest; client-only cosmetic packs constrained by fairness. Do not implement a hosted registry until local packaging and compatibility workflows are proven.

## 8. Milestone roadmap and acceptance gates

Each milestone has a lead, test owner and reviewer. Dependencies refer to completed gates, not just merged scaffolding. Parallel spikes are time-boxed, throwaway unless explicitly adopted. Targets below are proposed engineering gates, not measured performance or promised delivery dates.

| ID | Deliverable | Depends on | Exit gate |
|---|---|---|---|
| M0 | Buildable repository and running skeleton | — | Windows/Linux core CI, Godot scene and CLI run, contracts approved, one replayable tick scenario |
| M1 | Movement drill and field | M0 | Controller moves player on field; bounded acceleration/cuts; headless parity; rig spike reviewed |
| M2 | QB/receiver passing drill | M1 | Snap, release, physical flight, catch/incomplete and replay; clear HUD/debug data |
| M3 | Contested catch and contact drill | M2 | Defender interception/contest, tackle and block/shed scenarios; no tunneling or possession duplication |
| M4 | AI-driven offensive/defensive play | M3 | One complete play with validated formation, reads, coverage, protection and pursuit |
| M5 | Playable 11v11 practice sandbox | M4 | Human QB/runner/defender, 21 AI players, repeatable plays, multiple schemes, end-of-play reset |
| M6 | Complete exhibition game / public gameplay alpha | M5 | Two fictional teams, rules, downs, clock, scoring, special teams, menus and full-game completion |
| M7 | Presentation polish, broadcast and film room | M5; M6 for game-level features | Rig/animation, contact visualization, event audio, replay UI, offline commentary and accessibility |
| M8 | Online 1v1 and dedicated servers | M6; early network spike M0–M2 | Authoritative network match, loss tests, reconnect, validation, Linux server package |
| M9 | Persistent franchise / competition engine | M6 | Multi-season save, schedule, standings, roster, progression, draft, calibrated fast simulation if needed |
| M10 | Modding SDK and creation tools | M6; data packs earlier | Versioned pack API, playbook/roster editor, safe packaging, SDK examples; advanced scripting later |
| M11 | Expanded career and multiplayer ecosystem | M8/M9/M10 as applicable | Position control, 11v11 network test, coaching/player career vertical slices, optional new rulesets |
| M12 | Stabilization and public 1.0 | M6–M10 release subset; M11 only for promised 1.0 features | Supported release scope, bug/perf/accessibility/security review, installable builds, docs and compliance |

### M0 — Foundation (first execution batch)

| Ticket | Work package | Dependencies | Acceptance evidence |
|---|---|---|---|
| M0-01 | Bootstrap .NET solution, Godot C# project, pinned tools, build scripts, core test matrix | None | Clean checkout builds CLI/core; Godot .NET project opens and smoke scene launches on a tested desktop; document toolchain |
| M0-02 | Architecture ADRs and coordinate/time conventions | M0-01 skeleton | Approved ADRs, field-axis tests, dependency graph; no Godot imports in core |
| M0-03 | Minimal command/snapshot/event types and match ownership contracts | M0-02 | Compile-time contracts and tests for command rejection, immutable snapshots and ordered event stream |
| M0-04 | [Fixed tick kernel, seeded PRNG, drill player state and replay checkpoint](milestones/M0-04-kernel.md) | M0-03 | Same-build canonical replay and restore, rejected-command nonmutation, 22 players, 100,000 consecutive ticks and measured baseline |
| M0-05 | CLI run/drill/replay smoke commands | M0-03/04 | Scriptable output and nonzero failure exit; deterministic example fixture checked into tests |
| M0-06 | Godot debug client adapter, field and placeholder player | M0-03; integrate M0-04 | Render authoritative state and input intent; no gameplay state written by client |
| M0-07 | CI, dependency/license policy, coding guidelines, PR template, fixture framework | M0-01 | Clean build/test jobs, architecture gate, documented PR and license policy |
| M0-08 | Validate base content manifest and schema fixtures | M0-03 | Valid minimal pack loads; duplicate IDs, invalid references and nonfinite values rejected |
| M0-A | Asset pipeline convention and Blender MCP capability check | M0-02 coordinate ADR; may overlap M0-04–08 | Document local tool versions, scale/axis convention, original test mesh, export/import evidence or explicit blocker; no production art |
| M0-09 | Integration gate and release checklist | M0-04/05/06/07/08; review M0-A evidence | One command sequence exercises core, CLI, Godot adapter and replay; record actual smoke results |

Parallelism: M0-02 and M0-07 can proceed once bootstrap is stable. After M0-03, simulation, client, CLI and content work can proceed on distinct paths with a stub or fixture; their merges depend on the real kernel. Do not have agents edit the shared Contracts project concurrently. No empty future services or fake implementations. M0-A can run separately after the coordinate ADR is approved; keep Blender source/export paths isolated from the client worktree. A missing MCP integration is not a core bootstrap blocker; validate manual or scripted Blender export if possible and record the limitation.

The [M0 implementation handoff](milestones/M0-handoff.md) gives the exact owned paths, contract dependencies and acceptance evidence for each downstream work package.

### M1 — Locomotion and playable field

The implementation breakdown, ownership and mapping to these roadmap IDs are in the [M1 movement contract](milestones/M1-movement-contract.md).

- M1-01 Field geometry from reference configuration, boundaries, conversion and spawn fixture.
- M1-02 Player model v0 and movement integrator: accelerate, brake, turn, sprint, stamina; zero-vector and maximum-speed invariants.
- M1-03 Typed move/sprint input, controller ownership, keyboard/gamepad mapping, camera follow and HUD speed.
- M1-04 Rig/animation spike: one original or verified-license rig, idle/walk/jog/sprint clips, locomotion blend, foot placement and simulated turn; use Blender MCP if available, preserve editable source and verify exported GLB; compare 30/60/120 FPS visual behavior without changing authoritative movement. Split asset authoring and Godot import/blending into separately owned tasks.
- M1-05 Headless movement scenarios, perf harness and client parity checks.
- Gate: run a player through a 10-yard acceleration, stop, turn and boundary drill. Repeat at different rendering FPS; same accepted inputs yield same core result. Measure p50/p95/p99 tick time. Capture a short gameplay clip for human review; rig spike may be rejected without blocking capsules.

### M2 — Passing vertical slice

The [M2 contract and ownership map](milestones/M2-passing-contract.md) reconciles the offline implementation brief with the existing roadmap IDs below. The loopback spike remains a separate roadmap item.

- M2-01 Single authoritative ball, possession transitions, snap and release command; ball cannot be owned by two entities.
- M2-02 Ballistic solver with gravity, bounded initial velocity, ground/boundary contacts, swept interception candidates; test analytic flight in vacuum before adding drag.
- M2-03 Receiver route primitive and catch window; QB aiming, release delay and dispersion using seeded skill parameters.
- M2-04 Godot ball mesh, pass target UI, route debug line, basic catch audio and camera.
- M2-05 Replay fixture captures snap/throw/catch/incompletion and ball trajectories.
- M2-06 Network loopback spike: independent headless host, serialize commands and snapshots between two local clients; measure payload sizes and correctness, not production matchmaking.
- Gate: human QB hits a moving receiver, misses with bad placement, and replays the play; invalid snap/pass rejected; no ball teleporting or duplicate possession.

### M3 — Physical confrontation

- M3-01 Defender movement, reach and contested catch/interception with stable event ordering.
- M3-02 Tackling: approach, miss, wrap, balance, break, down and ball spot; contact no-tunnel tests.
- M3-03 Blocking engagement: alignment, leverage, drive, disengage, shed; attacker can win with good angle/technique.
- M3-04 Ball carrier pursuit and basic handoff/fumble flows; fumble recoveries deterministic under equal-tick tie-breaks.
- M3-05 Contact visualization spike: blend, IK/pose and cosmetic ragdoll; verify visual contact roughly matches authoritative positions.
- Gate: 1v1 tackle, 1v1 block, contested catch and interception drills have repeatable seeded outcomes and sensible controlled parameter effects. Human review rejects suction/teleporting or long input lockouts.

### M4 — Football intelligence and strategy

- M4-01 Versioned JSON formation/assignment primitives and semantic validator.
- M4-02 QB observations, read progression, pressure response, reaction delay; policy traces.
- M4-03 Receiver routes and man/zone coverage; Cover 1, Cover 2 and Cover 3 baseline.
- M4-04 Pass rush/protection assignments and pocket logic; run gaps, pursuit and block assignments.
- M4-05 Declarative play fixtures, AI-vs-AI scenarios, film overlay for assignment/route/target decision.
- Gate: one full legal 11v11 play runs with every position executing an assignment, with no omniscient defensive interception or hardcoded outcome. All players have a visible/debuggable responsibility. Test identical formations with changed coverage to show meaningful QB read variation.

### M5 — First playable 11v11 sandbox (target: v0.1)

- M5-01 Practice controller: play selection, snap, reset, restart from ball spot, user switches between QB/ball carrier/defender as appropriate.
- M5-02 Two original teams with complete on-field rosters, at least 5 offensive plays (minimum two run concepts and three pass concepts) and 3 defensive calls, validated against supported primitives.
- M5-03 Pre-snap alignment, legal start, live play, whistle, spot/result HUD and dead-ball reset.
- M5-04 Basic passing, running, catching, blocking, tackling, turnovers; document unsupported special situations.
- M5-05 Gamepad and keyboard, behind-offense/overhead cameras, pause/restart, debug overlays, replay/export.
- M5-06 Automated repeated-play scenarios, baseline statistical dataset and perf review; collect human playtest feedback before adding franchise features.
- Gate: 22 players, 100 consecutive AI plays per scenario seed cohort without hangs/invalid state, human can play offense and defense in repeatable drills, 10-minute manual session without crash, performance baseline captured. Reference rules for practice are partial; do not market as a full match.

### M6 — Exhibition game (target: public alpha)

- Rules: downs, possession, distance, scoring, regulation game clock, quarters, halftime, overtime, timeouts, penalties, spot administration, substitutions, end-of-game. Add kickoffs, punts, field goals, PATs and conversions; version reference rule year and explicitly enumerate deviations.
- Gameplay: AI play calling by situation, roster depth/fatigue, possession transitions, play selection and end-to-end special teams. Initial weather effects and injuries optional if they can be implemented without destabilizing the loop.
- UX: main menu, team select, settings, pause, scoreboard, postgame summary, basic accessibility, save/replay export.
- Gate: 100 seeded complete AI games terminate correctly, points reconcile with events, no invalid down or negative clock, no duplicate possessions; manually play full games with keyboard and gamepad on supported OS targets; published alpha limitations. Tune statistical outcomes against selected reference distributions, not single average alone.

### M7 — Presentation and film room

- One stylized player asset family with equipment sockets, blend trees, animation state and IK; contact and catching visualizations; field and stadium art with provenance.
- Event-driven footsteps, contact sounds, whistle, crowd intensity, scoreboard animations; offline commentary templates/recordings, configurable broadcast packages.
- Replay timeline, speed controls, camera modes, All-22 view, route/coverage overlays, decision traces, box score and highlight selection.
- Gate: no gameplay result changes when rendering/audio disabled; events emitted once on replay or network correction; player feedback supports readable movement and controls. Accessibility and GPU profiling pass declared target hardware.

### M8 — Networked play

- Host/transport, protocol version, lobby, control slots, snapshot/input codec, server loop, bandwidth diagnostics, interpolation/prediction/reconciliation, loss recovery, reconnect, AI takeover.
- Content manifest checks, command validation, malicious input fuzzing, encryption/auth design as appropriate, container packaging, admin tools and documented self-hosting.
- Gate: two clients complete full 1v1 games under simulated 100 ms RTT and 1% random packet loss (proposed test condition); no divergent official score or possession, no unauthorized command mutation, reconnect restores current state. Human latency evaluation determines playability. Expand 2v2/11v11 only after baseline stability.

### M9 — Franchise and persistence

- Fictional league generator, schedules, teams, standings/tiebreakers/playoffs, season transitions, roster transactions, draft/free agency, contracts and cap, scouting, injuries and progression. Prioritize coherent basic management loop over exhaustive CBA.
- Save migrations, recovery/backup and deterministic season simulation where supported. Profile L1; implement calibrated L2 only if throughput gate fails; retain ability to play/watch any future scheduled game at L0.
- Gate: at least 10 simulated seasons complete without orphaned players, invalid rosters, impossible schedules or save corruption. Verify financial/roster invariants and season stat reconciliation. Validate accelerated and full sim distributions for equivalent rosters/situations.

### M10 — Community tools and SDK

- Local pack installer, content overrides/dependencies, versioned manifests, roster editor, formation/playbook editor, asset pack validation, SDK examples and NuGet packaging.
- Security review for archive handling and untrusted content. Sandboxed scripting and native backend/plugin loader are separate later work packages gated by documented demand and threat model.
- Gate: contributor creates fictional team and a legal play without source changes; valid pack works offline and on permitted server; malformed packs fail safely with useful diagnostics; documented API example runs outside Godot.

### M11 — Expanded ecosystem

- Full position control and meaningful lineman mechanics, co-op and 11v11 human/mixed matches, spectators, coaching roles, server league administration and online franchise persistence.
- Athlete career, training, positional competition, contracts, coaching career transition; optional collegiate/historical rulesets after reference professional rules mature.
- Gate per feature: 22 actual or synthetic independent clients exercise simultaneous commands, ownership, substitutions and recovery; human tests validate positional fun. Career can persist, transition season/role and resume without duplicated state. No promise of feature-complete college or console support in first release.

### M12 — Release readiness

- Stabilize chosen 1.0 scope, performance budgets, accessibility, installer/export verification, security audit, license notices/source distribution, contributor and user documentation, crash recovery, supported OS matrix and release process.
- Gate: no known release-blocking defects; run clean install, complete match, save/load, online smoke and mod install on documented platforms; publish known limitations and actual benchmarks. Advanced features may remain experimental or post-1.0; do not claim unsupported compatibility.

## 9. Testing, statistical calibration and performance

### Test hierarchy

| Layer | Examples | When |
|---|---|---|
| Unit | Field units, acceleration, PRNG, schema, clock, rules | Every PR |
| Invariant/property | Finite coordinates, one ball owner, bounded speed, valid phase transitions, stable IDs | Every PR |
| Scenario | Goal-line catch, interception, sack, block shed, simultaneous contact, boundary | Every PR (small fixture set) |
| Replay | Same-build hash at checkpoints, rejected input, snapshot restore | Every PR |
| Integration | Godot adapter smoke, CLI, content loader, game completion | Every PR where feasible |
| Statistical | Matched cohorts, distributions and rare outcomes | Nightly/release |
| Performance | Headless ticks/sec, p95/p99 tick, allocations, render frame, bandwidth | Baseline + nightly/release |
| Network/security | Latency/loss, disconnect, codec fuzz, malicious commands/packs | PR/nightly after relevant features |
| Human gameplay | Controller feel, camera, readability, positional fun | Each playable gate |

Initial performance targets: 60 Hz simulation (16.67 ms wall time per real-time tick); reserve headroom with p95 core tick under 5 ms and p99 under 10 ms for 22-player live play on an explicitly recorded reference CPU; 1080p 60 FPS target on recorded midrange desktop GPU; no unbounded allocation or memory growth during repeated matches. These are provisional until profiling. Record hardware, OS, build mode, seed, fixture, warmup, sample size and percentiles. Do not use CI noisy wall-clock thresholds as hard gates until stable baselines exist. Optimize measured hotspots, not intuition. Profile match throughput before choosing an accelerated engine. Use independent parallel match workers with deterministic seed derivation and bounded memory.

### Calibration process

1. Select a versioned real-world reference season/cohort and verify dataset license/terms; track provenance and stat definitions. Candidate sources: nflverse aggregate play-by-play and NFL Big Data Bowl tracking only where use is authorized. No bundled restricted dataset.
2. Define comparable game situations, rosters/skill cohorts, clock settings and rules. Track pass attempts/completion, yards per attempt, rush yards per carry, sacks per dropback, interceptions, fumbles, scoring, explosive play rates, penalties, play count, time to throw, separation and contact outcomes where observable.
3. Establish baseline with 100 games for smoke and 1,000+ games for nightly calibration where feasible; increase sample size for rare outcomes, reporting uncertainty. Evaluate distributions, quantiles and conditional rates rather than only means.
4. Proposed initial calibration gates after full games exist: completion rate within 5 percentage points of comparable reference, mean yards/play within 15%, sack rate within 3 percentage points, mean points/game within 20%, subject to confidence intervals and justified cohort differences. These are bootstrap tolerances, not claims about actual NFL metrics. Ratify exact gates after baseline and data review. Track anomalies even outside gates.
5. Use fixed development seeds plus held-out seeds/cohorts, regression thresholds and scenario invariants. Tune actual behavior parameters, never force outcomes to hit aggregate targets. Compare L2 against L1 when introduced, including variance and situational behavior.
6. Agent tuning changes require parameter rationale, before/after report and regression evaluation. Prevent optimization against one seed set or aggregate statistic.

Proposed CLI (incremental, not already implemented):

```bash
dotnet run --project src/OpenGridiron.Cli -- drill movement --seed 42
dotnet run --project src/OpenGridiron.Cli -- drill passing --seed 42 --record play.ogr
dotnet run --project src/OpenGridiron.Cli -- replay verify play.ogr
dotnet run --project src/OpenGridiron.Cli -- simulate --games 1000 --seed 42 --output results.json
dotnet run --project src/OpenGridiron.Cli -- validate --baseline reference.json --results results.json
```

## 10. Parallel agent organization and work protocol

Founder is technical director and approves architecture, gameplay feel, release scope and license changes. Architecture agent drafts ADRs and issue contracts; simulation engineer owns Kernel/Physics/Ball/Contact; football AI engineer owns Strategy/Intelligence; gameplay engineer owns Rules and command semantics; presentation engineer owns GPL client and asset import/animation runtime; technical artist owns Blender source, exports and asset QA under the approved pipeline; infrastructure engineer owns CI/CLI/server/persistence; QA engineer independently owns scenario/benchmark design; reviewer examines diffs across disciplines. Roles can share models or execute sequentially; do not run six agents simply because tokens are available.

- A ticket specifies ID, scope, dependencies, allowed file paths, interface version, acceptance tests, out-of-scope items and expected evidence. One owner per file/module; contracts changed only by owner via approved ADR or explicit coordination.
- Branch/worktree per ticket off latest integrated main, small PRs. Never allow autonomous agents to rewrite shared contracts, merge main, modify unrelated code, add dependencies, or alter test thresholds without review. Use repository-local tooling; avoid duplicate build artifacts in commits.
- Architect produces a thin contract and fixture before parallel coding. Implementer adds tests, executes feasible commands and reports actual outputs, limitations and perf evidence. Independent reviewer checks correctness, determinism, licensing, security, overengineering and regression; integration owner merges after gates. Human runs gameplay acceptance.
- Keep main buildable/playable. Integration is a continuous activity, not a final week of merging. Pause downstream work when the contract changes; update dependent fixtures. No blanket approval of AI-generated diffs.
- Suggested model allocation: strongest reasoning model for ADRs, physics/AI/rules review and integration debugging; efficient coding model for bounded implementations and repetitive fixtures; independent model for review; human decides contentious gameplay tradeoffs. Use spare tokens for adversarial tests and experiments, not speculative features.
- Definition of done: scoped diff, build and tests (or explicit inability), no new warnings, dependency boundary and licenses respected, reproducibility where applicable, baseline/perf evidence for hot paths, docs updated, acceptance evidence, reviewer approval. Never fabricate test execution.

## 11. Risk register and open decisions

| Risk | Mitigation / trigger |
|---|---|
| Overengineering before gameplay | Limit M0 to needed contracts; M1–M5 executable gates; reject generic frameworks |
| Animation/contact quality | Early rig/contact spikes, compare gameplay feel with capsule baseline, licensed assets budget |
| AI unrealistic or omniscient | Bounded observations, assignment traces, controlled scenarios, football-domain review |
| Rules complexity | Pin rule year, adjudication fixtures, publish unsupported cases |
| Replay nondeterminism | Single writer, stable ordering, explicit PRNG, same-build hashes; no cross-platform lockstep assumption |
| 22-player latency and bandwidth | Early transport spike, authoritative 1v1 first, staged load tests |
| AI-generated code bloat | Worktree scopes, small reviewed diffs, contracts owner, performance and complexity checks |
| Asset and data licensing | Provenance log, original content, audit before distribution, no unverified repository reuse |
| Mod security | Data first, safe parsing, script sandbox research, trusted plugins only |
| Multi-fidelity inconsistency | L0/L1 identical; L2 only if justified, matched calibration |
| Franchise scope | Defer until exhibition; basic persistent loop before complex league economics |
| Platform support | Windows/Linux first; actual export tests; macOS/Deck later; console/web no initial commitment |

Founder approval / M0 decisions still required: exact compatible Godot/.NET versions and renderer; reference hardware and OS matrix; exact rulebook year; GPLv3-only vs or-later, per-tool/content data licenses and trademark clearance; input bindings; exact package choices and transport after spike; available art/animation assets and rights; 1.0 release subset and time/budget constraints. No codebase or assets were inspected for this plan; project assumed greenfield. No performance targets have been measured and no builds or tests are claimed. All module names, quantitative gates and implementation details not explicitly selected in the 17 questions are proposals to ratify or adjust through ADRs.

## 12. Start here

For exact extraction layout and the first copy/paste prompt, see `docs/START_HERE.md`. The current kit is v0.2.

1. Create the repository and copy this plan to docs/MASTER_PLAN.md plus the supplied AGENTS.md at root.
2. Run the M0-01 bootstrap prompt first. Do not dispatch downstream agents before a buildable baseline.
3. Approve M0-02/03 contracts and fixture, then distribute M0-04/05/06/07/08 using worktree boundaries.
4. Run M0-A in parallel after coordinate conventions are approved; review its evidence at M0-09. Run M0-09 review and merge; next milestone is controller-driven locomotion, not franchise or a plugin loader.
5. At every gate, actually play the latest build. A project is not progressing if tests pass but the game feels worse.

### Official references for verification

- Godot stable C#/.NET documentation: https://docs.godotengine.org/en/stable/tutorials/scripting/c_sharp/index.html
- Godot feature/platform list: https://docs.godotengine.org/en/stable/about/list_of_features.html (C# web export limitation; recheck when implementing web)
- Godot C# setup: https://docs.godotengine.org/en/stable/tutorials/scripting/c_sharp/c_sharp_basics.html
- Apache/GPL compatibility: https://www.apache.org/licenses/GPL-compatibility and https://www.gnu.org/licenses/license-compatibility.html
- Candidate data source (license review required): https://github.com/nflverse and https://github.com/nfl-football-ops/Big-Data-Bowl

The plan is a design baseline, not legal advice or an assertion that any external dataset, asset or plugin is licensed for reuse.
