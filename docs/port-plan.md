# PlayLab port plan (C# → Rust)

> Historical migration plan. [D-082](decisions.md) closes the Rust port and selects the existing .NET simulation for PlayLab and the game.

Input: [engine-audit.md](engine-audit.md). Every item marked **DECISION** needs owner sign-off at Gate 0.

## Port scope

| Port (v1) | C# source | ≈LOC | Not ported (v1) |
|---|---|---:|---|
| RNG, tick, ordering | `Kernel/SplitMix64`, `MatchRunner` (subset) | 0.8k | Exhibition, clocks, OT |
| Locomotion | `Kernel/PlayerLocomotion`, `LocomotionProfiles` | 0.3k | Strategy / play caller |
| Ball + QB throw | `Passing/FootballPhysics`, `Quarterback`, `Possession`, `PassingRuntime` | 2.0k | Stats, reports |
| Catch / eligibility | `Passing/Catching`, `ForwardPassEligibility`, `Contact/ContestedCatching` | 1.5k | Teams, rosters, fatigue |
| Contact | `Contact/*` minus drill | 6.0k | Kicking (deferred; v1 plays are scrimmage downs only) |
| Play runtime + offense AI | `Intelligence/PlayRuntime`, `Offense*`, `ScrimmageFrame`, `RoleAbilityProfiles`, `PlayActionFake`, `PreSnapMotion` (`Defense*` and `DefensiveStrength` are **rebuilt** as Coverage v2, not ported; D-011) | 5.5k | Penalty enforcement / downs |
| Play-level rules | `Rules/PenaltyDetector` (live fouls only), `AlignmentValidator`, `PlayOfficiating` (forward progress, boundary spot, TD/safety/touchback), `Strategy/PlayFlip`, play-end rules (D-013) | 0.9k | |
| Content | `PlaybookLoader` → serde schema | 0.7k | ContentPackLoader (manifest packs) |

Total ported ≈ 17k C# LOC. Coverage v2 is new code on top of that.

## Golden comparison rule (DECISION)

Bitwise C#↔Rust parity is **not achievable**:
- .NET uses platform libm, and the state hashes are built from .NET JSON output.
- RNG draws are conditional, so the first sub-ULP difference that flips a draw diverges the rest of the play.

Three-tier rule. Revised at Gate 0 triage; see `decisions.md` D-001 to D-011.
1. **Unit vectors: tight.**
   - Per-function input→output tables exported from C#. They cover SplitMix64, the locomotion step, `FootballPhysics.Step`/`PredictPosition`, `Quarterback.Plan`, `Catching.Check`, the contact solver and tackle probability.
   - Floats use per-field absolute + relative bounds and wrapped angle error.
   - Integer, RNG and branch outputs must be bit-exact.
   - Each set declares the branches it must exercise, and the harness fails if a declared branch is not covered (D-003).
2. **Scenario traces: lockstep, zero re-syncs.**
   - Each golden case records, per tick, a detached state projection: poses, ball, all sub-state, RNG states, and an ordered draw log `(site, actor, value)`.
   - Rust must match every tick through the terminal tick: positions within field bounds, and events, decisions, possession and the draw log exact.
   - Re-sync exists only as a **diagnostic** to find later bugs, never for acceptance (D-001).
   - Cases whose C# branch predicates fall within 1e-4 of a threshold are replaced, not tolerated (D-004).
   - **Defense is decoupled:** the C# per-tick defender intents are replayed into Rust as scripted input (D-011).
3. **Outcome distributions: equivalence.** Paired seeds, predeclared TOST margins, stratification by matchup, hash and side, and N sized from pilot variance (≥ 2,000 for INT/sack). Insufficient precision counts as inconclusive (D-005). This tier is also the only C# comparison for the new Coverage v2 defense, as sanity bands, not parity.

**Rust native ↔ Rust wasm32 must be bitwise-identical.** This uses a pure-Rust `libm`, no `std` transcendentals, no `mul_add`, and an explicit scalar Vector/Quaternion. CI checks it with the same trace hash on native and wasmtime.

## Numeric representation (DECISION, recommend: keep float)

Keep f32 for poses and f64 for heading and time, exactly mirroring the C# types. The rules:
- `libm` crate only
- banker's rounding (`round_ties_even`) wherever C# uses `MathF.Round` without a mode
- canonical +0.0
- reject non-finite at every input
Fixed-point would make tiers 1–2 meaningless, because the reference is float, and would cost months. Revisit only if native↔wasm bitwise fails in Phase 2.

## Module order and gate per module

| # | Module | Golden slice | Main risks |
|---|---|---|---|
| 2.1 | Schema + ruleset (`serde`, `ts-rs`): field dims, hashes, ball spot, down & distance, roster count as data | Load all 85 definitions; round-trip; f64-first number parse | Sparse/wrong-side slot targets rejected by the migrator (D-012); case-insensitive `kind` enum |
| 2.2 | RNG + kernel tick + ordering | SplitMix64 bit-exact; command ordering | Draw-order contract |
| 2.3 | Locomotion | Unit vectors and 22-player free-run traces | atan2/sin/cos ULP; mixed f32/f64 shapes |
| 2.4 | Ball + QB throw + catch | Throw-plan vectors, flight traces, catch envelope | Golden-section search sensitivity; `Pow(q, 0.35)` |
| 2.5 | Offense (routes, progression, protection) | Route traces vs no defense; Hungarian assignment | Hungarian tie-breaks; 4-read cap (reference-fixed) |
| 2.6 | Defense = **new data-driven Coverage v2** (not a port; D-011) | Coverage-rule fixtures (numbering, landmarks, leverage, pass-off, carry) + Tier-3 sanity bands vs C# | Coaching correctness, which needs owner football review; no golden safety net |
| 2.7 | Contact + outcome resolution | Tackle/block/contest unit vectors; full-play lockstep and distributions | In-place pose mutation; solver order; RNG conditional draws |

## Required C# changes for Phase 1 (contract question)

These all go on a **new `reference/golden-export` branch**. Bug fixes go to `reference-fixed`.
- A new CLI command `golden` that drives `PlayDrill` with a fixed play, coverage and seed and emits per-tick JSON. Floats are written as shortest round-trip **plus raw bit patterns**.
- Exposing internal RNG and sub-state (`PassingState`, `ContactState`, `PlayState`) to that command. This needs `InternalsVisibleTo("OpenGridiron.Cli")` or a public diagnostics accessor. **DECISION:** an IVT is the smaller change and leaves the public contract alone.
- Unit-vector exporters live in the test project, which already has IVT.

## Hard conflicts to resolve before Phase 1

1. **Repo and licensing (DECISION).** The C# sim is Apache-2.0, so a Rust port is a derivative work. It is fine under Apache-2.0 with NOTICE retained.
   - If the PlayLab web app or server will be **closed/commercial**, it must not live in this repo, whose policy is GPLv3 client and Apache core.
   - Recommendation: put `playlab-core`/`batch`/`wasm`/`cli` (Apache-2.0) in this repo under `playlab/`, and put `web/` and `playlab-server` in a separate repo with a license of your choice.
   - This also conflicts with the master plan guardrail ("browser client is a separate future implementation", "no speculative projects"), so it needs an ADR.
2. **Data-driven coverages vs port fidelity.** Both reviewers agreed on this, so it is revised (D-011). Defense is **not** ported. The C# defender intents become scripted inputs for the other modules' goldens, and Coverage v2 is built data-driven from the start. This is the biggest football-correctness risk in the plan, so v2 coverage rules need owner or coach review at Gate 2.
3. **Performance targets.** The earlier estimate of "about 30 ms per C# play" is **withdrawn**. The 90 µs/tick figure comes from a 1-carrier/21-defender drill (D-020). Phase 1 measures the full-field C# play in Release. No reduced-fidelity contact mode will be built (D-021). Live mode trims coverages × seeds instead. Plays always run to dead ball. DECISION remains: accept "report against" for the < 0.5 ms single-play target.
4. **Multi-format rules** need roster size, eligibility identity, field dims, hashes and inbounds rules as data (audit §4). Flag-pull and no-block formats have no C# reference, so they are greenfield with no goldens. Football assumptions go to `docs/football-assumptions.md` in Phase 4.

## Risks register

| Risk | Likelihood | Mitigation |
|---|---|---|
| Lockstep re-sync masks real port bugs | Med | Tier 1 unit vectors are tight; per-module divergence budgets; distribution tier |
| Distribution tier too noisy for small differences | Med | Fixed seed set; report CI widths; bump N for flagged cases |
| C# reference bugs baked into goldens | High | `reference-fixed` branch; each fix has a failing fixture first |
| Contact port (6k LOC, ~2.8k in one file) stalls | High | Port in sub-slices: geometry → solver → blocking → tackling → contest → fumble |
| wasm perf on iPad 3–5× native | Med | Measure at Gate 3; early-terminate; worker pool |
