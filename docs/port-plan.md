# PlayLab port plan (C# → Rust)

Input: [engine-audit.md](engine-audit.md). Every item marked **DECISION** needs owner sign-off at Gate 0.

## Port scope

| Port (v1) | C# source | ≈LOC | Not ported (v1) |
|---|---|---:|---|
| RNG, tick, ordering | `Kernel/SplitMix64`, `MatchRunner` (subset) | 0.8k | Exhibition, clocks, OT |
| Locomotion | `Kernel/PlayerLocomotion`, `LocomotionProfiles` | 0.3k | Strategy / play caller |
| Ball + QB throw | `Passing/FootballPhysics`, `Quarterback`, `Possession`, `PassingRuntime` | 2.0k | Stats, reports |
| Catch / eligibility | `Passing/Catching`, `ForwardPassEligibility`, `Contact/ContestedCatching` | 1.5k | Teams, rosters, fatigue |
| Contact | `Contact/*` minus drill | 6.0k | Kicking (deferred; v1 plays are scrimmage downs only) |
| Play runtime + AI | `Intelligence/PlayRuntime`, `Offense*`, `Defense*`, `ScrimmageFrame`, `RoleAbilityProfiles`, `DefensiveStrength`, `PlayActionFake`, `PreSnapMotion` | 7.5k | Penalty enforcement / downs |
| Play-level rules | `Rules/PenaltyDetector` (live fouls only), `AlignmentValidator`, play-end rules | 0.6k | |
| Content | `PlaybookLoader` → serde schema | 0.7k | ContentPackLoader (manifest packs) |

Total ≈ 19k C# LOC.

## Golden comparison rule (DECISION)

Bitwise C#↔Rust parity is **not achievable**:
- .NET uses platform libm, and the state hashes are built from .NET JSON output.
- RNG draws are conditional, so the first sub-ULP difference that flips a draw diverges the rest of the play.

Proposed three-tier rule:
1. **Unit vectors: tight.** Per-function input→output tables exported from C#. These cover SplitMix64 (bit-exact), locomotion step, `FootballPhysics.Step`/`PredictPosition`, `Quarterback.Plan`, `Catching.Check`, the contact solver, and tackle probability. Tolerance is ≤ 1e-5 relative for f32 and **bit-exact for integer/RNG outputs and every branch decision**.
2. **Scenario traces: lockstep.** Each golden case records per-tick poses, ball state, RNG states and event lists. The Rust run compares tick by tick. Positions must stay within 1e-3 m, and the events and RNG draw counts of each tick must be identical. **On the first divergence beyond tolerance, Rust re-syncs to C# state and continues**, recording the divergence tick. A case passes when no event or draw mismatch occurs before re-sync and divergence stays inside the per-module budget. Re-sync keeps a single ULP flip from masking every later check.
3. **Outcome distributions: statistical.** Over N = 500 seeds per (play, coverage), completion %, sack %, INT %, and the mean and p50/p90 yards must match C# within 95% CI. A two-sample KS test on yards must give p > 0.01.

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
| 2.1 | Schema + ruleset (`serde`, `ts-rs`) | Load all 83 base plays; round-trip | Sparse-slot bug (fix as v2 migration), case-insensitive `kind` enum |
| 2.2 | RNG + kernel tick + ordering | SplitMix64 bit-exact; command ordering | Draw-order contract |
| 2.3 | Locomotion | Unit vectors and 22-player free-run traces | atan2/sin/cos ULP; mixed f32/f64 shapes |
| 2.4 | Ball + QB throw + catch | Throw-plan vectors, flight traces, catch envelope | Golden-section search sensitivity; `Pow(q, 0.35)` |
| 2.5 | Offense (routes, progression, protection) | Route traces vs no defense; Hungarian assignment | Hungarian tie-breaks; 4-read cap (reference-fixed) |
| 2.6 | Defense | Shell traces with decision reason, target and aim (Cover 0/1/2/3, seam carry, Dime Two Man, mirrored pressure) | Tie order in threat selection; `BitDecrement` lane midpoints |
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
2. **Data-driven coverages vs port fidelity.** The brief wants coverages as data, but C# coverage behavior is code. Recommendation:
   - **First**, port the C# behavior faithfully as the `legacy-v1` coverage interpreter, matching goldens.
   - **Then**, introduce coverage schema v2 (landmarks, leverage, match rules, pass-off) as a *documented intentional divergence* in Phase 4. It gets its own distribution-based acceptance tests and coach review.
3. **Performance targets.**
   - C# today is about 30 ms per 11v11 play (90 µs/tick).
   - The < 0.5 ms native target (1.4 µs/tick) needs roughly 60× speedup. Allocation removal and SoA plausibly give 5–15×, which lands around 2–6 ms.
   - Expected: **single-play targets will be missed at full contact fidelity**. The full stress test (240 plays) is plausible on iPad only with 4–6 workers, an early-terminate when the outcome is decided, and possibly a "fast" contact mode in live mode.
   - Native numbers will be reported at Gate 3. DECISION: accept "report against", or require a reduced-fidelity live mode.
4. **Multi-format rules** need roster size, eligibility identity, field dims, hashes and inbounds rules as data (audit §4). Flag-pull and no-block formats have no C# reference, so they are greenfield with no goldens. Football assumptions go to `docs/football-assumptions.md` in Phase 4.

## Risks register

| Risk | Likelihood | Mitigation |
|---|---|---|
| Lockstep re-sync masks real port bugs | Med | Tier 1 unit vectors are tight; per-module divergence budgets; distribution tier |
| Distribution tier too noisy for small differences | Med | Fixed seed set; report CI widths; bump N for flagged cases |
| C# reference bugs baked into goldens | High | `reference-fixed` branch; each fix has a failing fixture first |
| Contact port (6k LOC, ~2.8k in one file) stalls | High | Port in sub-slices: geometry → solver → blocking → tackling → contest → fumble |
| wasm perf on iPad 3–5× native | Med | Measure at Gate 3; early-terminate; worker pool |
