# PlayLab Phase 0 — Independent Domain, Port-Fidelity & Architecture Review

- **Reviewer:** Independent review sub-agent (Gemini)
- **Worktree / Branch:** `C:\Users\rexxs\Documents\open-gridiron-playlab` (`playlab/phase-0`, base `main` @ `573de62`)
- **Reviewed docs:** `docs/review/phase-0-request.md`, `docs/engine-audit.md`, `docs/port-plan.md`, `docs/review/phase-0-notes/{defense-ai,offense-playformat,contact-outcomes,kernel-movement,inventory}.md`, plus direct verification against C# source (`src/OpenGridiron.Simulation`, `src/OpenGridiron.Contracts`) and `content/base/plays/*.json`.

---

## Executive Verdict & Gate 0 Decisions

The Phase 0 audit is unusually thorough on C# mechanics and determinism, and all nine "High" bugs in `docs/engine-audit.md §5` check out against source. However, **direct inspection of the C# code and base playbooks uncovered three blocker-level football defects the audit missed** (hardcoded `targetSlot` cross-field man chases, stateless permanent cut lag in man coverage, and wrong 2-Man leverage), **a factual hash-mark error in `inventory.md`**, **critical missing scrimmage modules in the port scope (`PlayOfficiating`, `PlayFlip`, parameterized `FieldDimensions`/format config)**, and **a strategic mistake in porting `DefenseCoordination` v1 faithfully before building Coverage v2**.

| Gate 0 Question (`phase-0-request.md`) | Recommendation |
|---|---|
| 1. Three-tier golden rule + re-sync budget | **Keep structure, tighten gates:** require 0 discrete branch/target/draw mismatches before re-sync; allow re-sync *only* on near-boundary predicates (`< 1e-4`), max 0 re-syncs in kernel/locomotion/ball and ≤ 1–2/play in full 22-player contact; replace `N = 500` KS/95%-CI with paired-seed equivalence (TOST) at `N = 2,000–5,000`. |
| 2. Audit §5 High bugs & missed bugs | **All 9 verified** (High #5 slightly overstated for pure AI-vs-AI, real for `ForwardPassEligibility`). **4 missed High/Major issues** added below (hardcoded `targetSlot` chases, stateless cut lag, 2-Man over-the-top leverage, and `ContactRuntime` `0.73x` YAC / `2.28x` dispersion scrimmage hacks). |
| 3. Float + pure-Rust `libm` vs. fixed-point | **Keep `f32`/`f64` + pinned pure-Rust `libm`**, but close missing native↔wasm hazards: `serde_json` `f64→f32` double-rounding, `min`/`max` `-0.0` & NaN semantics, subnormal FTZ/DAZ guards, Clippy ban on `std` transcendentals, and explicit `round_ties_even` before `as i32`. |
| 4. Port scope (~19k LOC) completeness | **Incomplete for a scrimmage stress tester.** Must add `PlayOfficiating` (forward progress, boundary spot, TD/safety/touchback), `PlayFlip` (left/right & hash flips), parameterized `FieldDimensions`/ruleset/roster size, and v2 play schema (custom routes + explicit QB read order) up front. |
| 5. Defense accuracy & coach-misleading gaps | Current defense will **actively mislead coaches** on Man vs. horizontal routes, Man vs. mismatched formations, 2-Man, Palms, Seam Match 3, Cover 2 Cloud, Quarters vs. 3×1, Fire Zone hot rules, and hash/field-boundary leverage. |
| 6. Port C# coverages faithfully first vs. Coverage v2 first | **Do NOT faithfully port `DefenseCoordination` v1.** Use C# goldens for movement, ball flight, QB ballistics, catching, contact, blocking, and route execution; build **data-driven Coverage v2** directly instead of spending Phases 1–3 preserving 1,341 LOC of broken, slot-indexed, hash-blind heuristics. |

---

## 1. Football Errors (with the Correct Rule)

### [BLOCKER] 1.1 Hardcoded offensive `targetSlot` man assignments cause 14–16 m cross-field chases (missed by audit)
- **Where:** `content/base/plays/{cover1,cover1-blitz,dime-two-man,nickel-robber-bracket,nickel-double-mug-cover0,dime-cross-pressure,goal-line-bear}.defense.json`, `src/OpenGridiron.Simulation/Intelligence/DefensiveStrength.cs:184-248`, `DefenseCoordination.cs:1138-1151`.
- **What is wrong:** Every man-coverage defense JSON hardcodes fixed offensive slot numbers (`targetSlot: 1..5`). Furthermore, `DefensiveStrength.AlignDefense` only moves man defenders over their detached target when `state.Mirrored == true` (`DefensiveStrength.cs:188-195, 233-241`). When offensive strength resolves to `Left` (the default `AuthoredSide`, so `Mirrored == false`), man defenders keep their fixed authored coordinates even when the target slot is on the opposite side of the field:
  - Against `shotgun-dagger`, `shotgun-smash`, `shotgun-drive`, and `shotgun-doubles-rpo-slant` (strength = Left due to TE at `slot 4, y = +6.6 m`, slot WR at `slot 5, y = -7.65 m`), `dime-two-man.defense.json` lines Slot 7 CB up at `y = -7.6 m` targeting Slot 4 (`+6.6 m`, **14.2 m away**) and Slot 8 CB at `y = +7.5 m` targeting Slot 5 (`-7.65 m`, **15.15 m away**).
  - `cover1.defense.json` and `nickel-robber-bracket.defense.json` put Slot 8 Nickel CB at `y = +8.0..8.5 m` targeting Slot 5 at `-7.65 m` (**15.65–16.15 m away**).
  - Against `shotgun-bunch-spot` (`slots 3/4/5` all on `+Y`: `+8.7, +7.0, +5.35 m`), `dime-two-man` leaves Slot 7 CB stranded on the `-Y` side at `-7.6 m` with nobody over the bunch.
  - Against `empty-choice` (`slot 1 WR` at `+7 m`, `slot 4 WR` at `-8 m`), `nickel-double-mug-cover0` puts Slot 9 Safety (`-5.6 m`) on Slot 1 (`+7 m`, 12.6 m away) and Slot 10 Safety (`+4.6 m`) on Slot 4 (`-8 m`, 12.6 m away).
- **Correct football rule:** Man defenders align and match by **observable receiver distribution** — numbering eligible receivers `#1, #2, #3` outside-in from each sideline (plus backfield `#3`/RB rules and Banjo/Box checks against Bunch/Stack), never by an opaque offensive database slot ID. In PlayLab, where coaches draw arbitrary formations, slot-indexed man targets invalidate every stress test against man coverage.

### [BLOCKER] 1.2 Stateless cut lag in `PlanManCoverage` permanently handicaps man defenders on horizontal routes (missed by audit)
- **Where:** `src/OpenGridiron.Simulation/Intelligence/DefenseCoordination.cs:703-712`.
- **What is wrong:** `bool cutting = MathF.Abs(recVel.Y) > 3.2f && recPos.X > 2.5f;` has **no transition detector or timer**. Because any Drag, Dig, Out, Slant, or Corner sustains `|recVel.Y| > 3.2 m/s` on every tick after the break, `cutting` stays `true` for the entire horizontal stem. Every tick, the defender aims *behind* the receiver (`-recVel.Y * breakLag`) and scales his lateral velocity to `0.3..0.8x` of the receiver's (`mirrorVelocity.Y *= Math.Clamp(1f - breakLag * 4f, 0.3f, 1f)`).
- **Correct football rule:** Break reaction lag is a **transient 0.12–0.20 s window** triggered by a sharp change in receiver direction (lateral acceleration / heading change). Once the defender plants and flips his hips, he runs full speed in-phase with the receiver. Leaving this stateless bug intact will wildly exaggerate separation for Mesh, Drag, Drive, Dig, and Out concepts against Man coverage.

### [BLOCKER] 1.3 Two-Man plays over-the-top cushion instead of trail/underneath-inside leverage (audit caught only the safety bug)
- **Where:** `src/OpenGridiron.Simulation/Intelligence/DefenseCoordination.cs:684-696, 729-734, 1094-1113`, `content/base/plays/dime-two-man.defense.json:6, 25-31`.
- **What is wrong:** Audit §5 High #1 correctly identifies that `dime-two-man` safeties miss every deep branch and settle at `10.5 m` on seams. It misses that the **5 underneath man defenders also play the wrong technique**: `HasDeepMiddleSafety` (`:1094`) only checks `|ZoneCenter.Y| <= 4.5f`, so 2-Man gets `hasPostHelp = false`, giving underneath defenders inside shade *plus* **over-the-top cushion** (`baseCushionX = +0.85 m` full-field / `+1.55 m` practice, plus off-man pedaling through tick 22 at `:729-734`).
- **Correct football rule:** In **Cover 2 Man Under (2-Man)**, underneath man defenders play **tight inside-underneath / trail leverage** (press or upfield-inside hip trail) to deny slants, crossers, curls, and digs underneath while funneling verticals up into the two deep-half safeties over the top. Playing soft over-the-top cushion in 2-Man gives up cheap underneath throws and misleads coaches on how curls/slants/hitches perform against 2-Man.

### [MAJOR] 1.4 Factual hash-mark error in `inventory.md` and incomplete multi-format rules analysis (5v5 Flag, 7v7, 8-Man, NFHS, NCAA, Pro)
- **Where:** `docs/review/phase-0-notes/inventory.md:57, 484` (contradicts `offense-playformat.md:146`), `docs/engine-audit.md:64, 73-75`, `docs/review/phase-0-notes/contact-outcomes.md:99-105`, `src/OpenGridiron.Contracts/FieldCoordinates.cs:80-83, 127-138`, `src/OpenGridiron.Simulation/Rules/PenaltyDetector.cs:72-120`.
- **Errors & omissions in the audit:**
  1. `inventory.md:57, 484` states *"there is no 18 ft 6 in / 6.17 yd college hash"*. **18 ft 6 in is the NFL hash separation** (70 ft 9 in from each sideline on a 160 ft field: `70'9" + 18'6" + 70'9" = 160'0"`), matching goalpost width — NOT the college hash!
  2. `engine-audit.md:74` lists "illegal contact" as missing without noting that the 5-yard illegal contact rule is **Pro-only** (NCAA and NFHS have no 5-yard chuck limit; defenders may contact until the ball is in the air, short of defensive holding).
  3. `contact-outcomes.md:103` contrasts Pro DPI (spot foul) vs. NCAA (15-yd max + auto 1st), omitting **NFHS** (15 yd from previous spot, **no automatic 1st down**).
  4. **Ineligible receiver downfield is omitted across the entire audit**, yet RPOs (`shotgun-doubles-rpo-slant`, `shotgun-bubble-rpo`, `pistol-rpo-glance`) are in the base catalog and `PenaltyDetector.cs:72-82` has no check. Without it, RPO stress tests allow run-blocking linemen 4+ yards downfield before a late throw with zero penalty.
  5. `PenaltyDetector.cs:112-114` enforces Offensive Holding from `SpotOfFoul` unconditionally; on pass plays behind the LOS, holding is enforced from the previous spot (or safety in the end zone).
  6. 5v5 Flag, 7v7, and 8-Man omissions in `engine-audit.md:75`: missing 8-man 5-on-LOS / hash geometry, 7v7 one-hand touch / no-QB-run / no-OL / no-fumble, and 5v5 Flag 7-yd rush line / no-QB-run-unless-blitzed / no-run zones / pass clock / dead-ball on ground.
- **Correct multi-format rules reference (required for PlayLab format config):**

| Rule / Geometry | Pro (NFL) | NCAA | NFHS (HS 11-Man) | NFHS 8-Man | 7v7 Passing | 5v5 Flag (NFL Flag / IFAF) |
|---|---|---|---|---|---|---|
| **Field (L × W + EZ)** | 100 × 53⅓ yd (+10) | 100 × 53⅓ yd (+10) | 100 × 53⅓ yd (+10) | **80 × 40 yd (+10)** | 40 × 53⅓ (or 40) yd (+10) | **50 × 25 yd (+7–10)** |
| **Hash from sideline (separation)** | 70'9" (18'6") | **60'0" (40'0")** | **53'4" (53'4")** | **45'0" (30'0")** | Midfield / configurable | Center (no hash offset) |
| **Players / min on LOS** | 11 / **7** | 11 / **7** | 11 / **7** | **8 / 5** (3 interior, 2 ends) | 7 / Center-snapper only (no OL) | 5 / Center-snapper only |
| **Catch inbounds** | 2 feet / body part | **1 foot** | **1 foot** | **1 foot** | **1 foot** | **1 foot** |
| **Down rule** | Down by contact (or give-up) | **Down on knee/elbow** (no contact needed) | **Down on knee/elbow** (no contact needed) | Down on knee/elbow | **One-hand touch** | **Flag pull** (no tackling / no flag-guarding) |
| **Pass rush / blocking** | Full blocking & rush | Full blocking & rush | Full blocking & rush | Full blocking & rush | **No blocking, no rush, 4.0 s pass clock** | **No blocking/contact; 7-yd rush line; 7 s pass clock** |
| **QB run / fumbles** | Legal / live fumble | Legal / live fumble | Legal / live fumble | Legal / live fumble | **No QB run / no fumbles** | **No QB run past LOS unless blitzed; no-run zones; dead on ground** |
| **Ineligible downfield** | **1 yd** | **3 yd** | **3 yd** | **3 yd** | N/A | N/A |
| **5-yd illegal contact** | Yes | **No** | **No** | **No** | No contact | No contact |
| **DPI** | Spot foul + auto 1st | Max 15 yd + auto 1st | **15 yd, NO auto 1st** | **15 yd, NO auto 1st** | Spot / 15 yd (league) | Spot / 10 yd + auto 1st |

- **Tactical impact of hashes:** On NCAA (60') and NFHS (53'4") hashes, the field side is 33–36 yd wide while the boundary side is 17–20 yd wide. Because `DefenseCoordination` ignores ball lateral spot and mirrors around `Y = 0` (`DefensiveStrength.cs:205-248`), field/boundary coverages (e.g., Cover 3 Cloud boundary / Quarters field) cannot be expressed today.

### [MAJOR] 1.5 Authored coverage names do not match how coaches teach them (highest coach-misleading risk)
- **Where:** `DefenseCoordination.cs:592-614, 780-1007, 1229`, `PlayRuntime.cs:107-139`, `content/base/plays/{dime-palms-look,base-34-seam-match,cover2,nickel-robber-bracket,cover3-blitz,nickel-slot-fire-three,dime-cross-pressure,dime-quarters,nickel-double-mug-sim-two}.defense.json`.
- **Gaps that will most mislead a coach running a stress test:**
  1. **Palms / 2-Read (`dime-palms-look.defense.json`):** Taught as a 2-read pattern-match (CB reads `#2`: traps `#2-out` while Safety caps `#1` vertical; if `#2` goes vertical, CB plays `#1` MEG and Safety matches `#2` vertical). In C#, it is spot-drop `Cover2` with a `Contain` spy and no Tampa-2 middle-hole runner — leaving the deep middle (`|Y| <= 2.5 m`, clamped out at `DefenseCoordination.cs:867-868`) completely empty.
  2. **Cover 3 Seam Match (`base-34-seam-match.defense.json`):** Taught as Rip/Liz Match 3 where the seam-flat defender carries `#2` vertical *all the way* (converting to man). In C#, underneath defenders drop off at `11.8 m` and retreat to `10.5 m` (`DefenseCoordination.cs:948-960`), while the single-high FS caps only one vertical (`:813-833`), falsely making Match 3 get torched by Four Verticals just like spot-drop Cover 3.
  3. **Cover 2 Cloud Corners (`cover2.defense.json`):** Taught to jam/funnel `#1` inside and **sink under the `#2` corner route while trapping the flat** (high-low Smash discipline). In C#, corners never jam `#1`, discard any receiver behind `-0.5 m` (`:1229`, blinding them to bubbles/swings/screens until late), and chase a single nearest threat — misrepresenting both Smash and flat/screen reads.
  4. **Quarters vs. 3×1 (`dime-quarters.defense.json`, `nickel-three-high-quarters.defense.json`):** Spot-drop 4-deep lanes with no MOD/MEG/Solo/Poach rules. Against Trips (3×1), the backside Quarters safety sits idle in an empty lane instead of poaching `#3` vertical, making Trips 4-Verts and Flood look artificially unstoppable against Quarters.
  5. **Robber / Bracket (`nickel-robber-bracket.defense.json`):** Taught as a low-hole safety reading QB eyes to jump crossers/digs (or a true inside-low / outside-high double on a designated `#1` threat). In C#, Slot 10 is just a generic zone at `(7, 7.5)` with no QB-eye read or bracket target.
  6. **Blitz / Fire-Zone / Sim-Pressure responsibilities:**
     - `dime-cross-pressure.defense.json` has only one plain `Rush` LB (`slot 4`) — no crossing blitz path or second blitzer.
     - `cover3-blitz.defense.json` (3-under 3-deep fire zone) puts the lone middle hook LB at `(6, +4)`, vacating the weak hook/seam (`y = -4`) entirely.
     - `nickel-slot-fire-three.defense.json` rotates Slot 10 Safety down to `(6.25, +12)` with no hot-eyes rule on the vacated blitz seam (`y = +6.8`) and no sprint until `dist > 3.8 m` (`DefenseCoordination.cs:1005`).
     - Stunts (`DefenseCoordination.cs:592-614`) trigger blindly on 25% of seeds without checking if the partner DE/DT is rushing, breaking simulated pressures (`nickel-double-mug-sim-two` drops DE Slot 0 into zone while DT Slot 1 loops outside to `y = -4.4`, abandoning the B-gap).

### [MAJOR] 1.6 No press/jam release, permanent `scrambleCommitted` latch behind LOS, and hidden scrimmage physics hacks (missed/understated by audit)
- **Where:** `DefenseCoordination.cs:718-734`, `OffenseCoordination.cs:176-186, 218, 342-361`, `ContactRuntime.cs:1688, 2488-2505`, `ContestedCatching.cs:223, 236`.
- **Football errors:**
  1. **No press-man disruption:** Man defenders maintain `ManSpacingMeters = 0.9 m` (`DefenseCoordination.cs:718-726`) and pedal off through tick 22 (`:729-734`). Quick timing routes (Slant, Fade, Hitch) run on clean timing against Cover 0 press, misleading coaches on press-man leverage.
  2. **No off-schedule / throw-on-the-run after pocket escape:** Once `OffenseCoordination.cs:176` or `:351` latches `scrambleCommitted = true` behind the LOS (including any forward climb past `x = -2.5 m` with `vx > 1.5 m/s`), the AI QB permanently stops evaluating throws. (Audit §5 High #5 caught `ForwardPassEligibility.cs:218-224` blocking passes on `DecisionTrace.Scramble`, which is real for human/UI callers, but missed that the AI QB already refuses to throw once escaping!)
  3. **Scrimmage-only speed/catch/dispersion calibration hacks:** `ContactRuntime.cs:2493-2497` permanently throttles every pass catcher to **`0.73x MaxSprintSpeed`** after the catch (turning a 9.5 m/s WR into a 6.93 m/s runner slower than a linebacker!) and throttles open-field runners past 7 m to **`0.85x`**, while chasing defenders run at `1.0–1.1x`. Combined with `fullFieldDispersionScale = 2.28f` (`ContactRuntime.cs:1688`) and `0.50x` contested offense / `1.25x` defender INT boost (`ContestedCatching.cs:223, 236`), these exhibition-tuning workarounds artificially suppress YAC, screens, crossers, and explosive plays in a coaching stress test.

### [MINOR] 1.7 Verification of Audit §5 "High" Bugs (Question 2 summary)
All nine High bugs in `docs/engine-audit.md §5` were checked directly against C# source:
- **Confirmed as High:** #1 (`dime-two-man` safeties, `DefenseCoordination.cs:780-960` — actually worse due to 1.3 above), #2 (no crosser pass-off / vertical ownership, `:786-991`), #3 (sparse slots + note `PlaybookLoader.cs:461` also validates defense `targetSlot` against the *defense's* own `slotIndices`!), #4 (`unlockedReads <= 4`, `OffenseCoordination.cs:230-242` — note emergency hot release at `:370` *does* iterate up to 5), #6 (`MotionTiming.AtSnap` zero snap velocity, `PreSnapMotion.cs:55-82` + `PlayDrill.cs:89, 155`), #7 (scrimmage suppresses down-moment `TackleStrip`, `ContactRuntime.cs:628, 1582`), #8 (`simultaneousCatchToOffense` unscaled + extra draws, `ContestedCatching.cs:217-258`), #9 (defense fumble OOB through offense's end zone awards touchback to defense, `PlayOfficiating.cs:149-157`).
- **Confirmed, slightly overstated for AI-vs-AI:** #5 (`ForwardPassEligibility.cs:218-224` falsely sets `PreviouslyCrossedLineOfScrimmage` on `DecisionTrace.Scramble` behind LOS — hits human/hybrid control and UI queries, while pure AI-vs-AI already stopped throwing due to `scrambleCommitted` in `OffenseCoordination.cs:176`).

---

## 2. Port-Fidelity Concerns

### [MAJOR] 2.1 Lockstep re-sync can mask real port bugs without a near-boundary predicate guard and strict per-module budgets (Question 1)
- **Where:** `docs/port-plan.md:26-28, 81`.
- **Concern:** Re-syncing Rust to C# state on the first divergence beyond `1e-3 m` and continuing allows a real logic bug (e.g., wrong rounding mode, inverted leverage sign, stale body read) to be wiped out every few ticks before it can trigger an event or RNG mismatch — especially if "per-module budget" is left undefined.
- **Required fix:**
  1. **Zero tolerance for discrete mismatches before re-sync:** Tier 2 must assert identical `DecisionReason`, target `PlayerId`, active branch ID, event list, and per-subsystem RNG draw count on every tick prior to re-sync.
  2. **Gate re-sync on near-boundary predicates:** A re-sync may ONLY be accepted if the diverging tick had a recorded predicate within `1e-4` of its threshold (e.g., `|roll - chance| < 1e-4`, `|d1 - d2| < 1e-4 m`, `|dist - radius| < 1e-4 m`). Any position drift `> 1e-3 m` or branch flip with no near-boundary predicate is a **hard test failure**.
  3. **Concrete per-module budgets:**
     - Modules 2.2 (RNG/kernel) & 2.3 (Locomotion free-run): **0 re-syncs** over 360 ticks, `< 5e-4 m` cumulative drift.
     - Module 2.4 (Ball flight + QB plan): **0 re-syncs** on flight traces (`< 1e-4 m`); ≤ **1 re-sync** on `Quarterback.Plan` only if golden-section/bisection hits a 1-ULP tie (`< 1e-3 m/s` delta).
     - Modules 2.5–2.7 (Full 22-player play + contact): ≤ **1–2 boundary-justified re-syncs** per 360-tick play; also report the raw **no-resync** first-divergence tick in CI artifacts.

### [MAJOR] 2.2 Tier 3 statistical gate (`N = 500`, 95% CI, KS `p > 0.01`) is both under-powered for rare events and prone to multiple-testing CI flake (Question 1)
- **Where:** `docs/port-plan.md:29, 82`.
- **Concern:** At `N = 500`, a binomial rate near 50% has a `±4.4%` 95% CI half-width (two-sample diff `±6.2%`), and rare events like INT % (~3%) or sack % (~6%) have `±1.5–2.1%` noise — allowing a **30–50% relative regression** in INT or sack rate to pass undetected. Meanwhile, testing 5 metrics × 20 `(play, coverage)` pairs at unadjusted 95% CI guarantees ~5 false failures per run.
- **Required fix:** Run **paired-seed** comparisons on the same fixed `SplitMix64` seed set with **TOST equivalence bounds** (e.g., `|Δcomp%| < 1.5%`, `|Δsack%| < 1.0%`, `|ΔINT%| < 0.75%`, `|Δmean yds| < 0.3 yd`, plus Wasserstein/KS on yards) at **`N = 2,000–5,000`** (fast in Rust native CI).

### [MAJOR] 2.3 Missing native↔wasm32 bitwise-equality hazards in the float plan (Question 3)
- **Where:** `docs/port-plan.md:31-40`, `docs/review/phase-0-notes/kernel-movement.md:204-216`, `docs/review/phase-0-notes/inventory.md:221`.
- **Verdict on float vs. fixed-point:** Keeping `f32`/`f64` + pure-Rust `libm` (no fixed-point) is **correct** — fixed-point would destroy Tier 1–2 comparability with C# and add months of risk.
- **Missing hazards that must be explicitly mitigated:**
  1. **`serde_json` `f64 → f32` double-rounding on parse:** `serde_json` parses JSON numbers into `f64` and casts `as f32`, which can differ by **1 ULP** from C#'s single-rounding `float.Parse` / `Utf8JsonReader.GetSingle()`! Use single-rounding `f32` decimal parsing (e.g., `RawValue` + `str::parse::<f32>()`) for playbooks and always load golden vectors from exported `u32`/`u64` bit patterns.
  2. **`f32::min`/`f32::max` and NaN / `-0.0` semantics:** WebAssembly `f32.min`/`f32.max` propagate NaN and treat `-0.0 < +0.0`, whereas Rust's `f32::min`/`max` follow IEEE `minNum`/`maxNum` (ignoring NaN) and x86 vs ARM64 differ on `-0.0` ordering! Write explicit helpers (`if a < b { a } else { b }`) matching C# `MathF.Min`/`Math.Clamp`, canonicalize `-0.0 → +0.0` before hashing, and assert `is_finite()` at boundaries (since wasm NaN payloads/signs are non-deterministic across V8/JSC/Wasmtime).
  3. **Subnormal (denormal) FTZ/DAZ mismatch:** WebAssembly never flushes subnormals, while native x86/ARM64 host processes (or FFI/audio threads) can enable FTZ/DAZ, diverging on tiny squared lengths (e.g., `Catching.cs:75` `travelLengthSquared <= 1e-12f`). Assert IEEE default FP control word in native CLI/test entrypoints.
  4. **Explicit `round_ties_even()` + bounded `as i32` casts:** Rust `as i32` saturates while C# `(int)float` is platform-dependent on overflow/NaN; always call `f32::round_ties_even()` before casting at all ~20 un-moded `MathF.Round` sites (`DefenseCoordination.cs:90-91, 350, 740`, `OffenseCoordination.cs:228, 1075`, etc.) and use `i64`/`u64` (never `usize`) for ticks and RNG on `wasm32`.
  5. **Pin `libm` exact version & enforce via Clippy:** Pin `libm = "=0.2.x"` (minor `libm` releases occasionally change approximations by 1 ULP) and configure `clippy.toml` `disallowed-methods` to forbid `f32`/`f64` `std` transcendentals (`sin, cos, tan, acos, atan2, powf, exp, ln, round, mul_add`) inside `playlab-core`. Also ban `wasm32` `relaxed-simd` and `-C target-cpu=native` in `.cargo/config.toml`.
  6. **Note on `sqrt`:** `inventory.md:221` incorrectly states `MathF.Sqrt` is "libm/hardware dependent; not bit-identical". IEEE-754 mandates exact 0.5-ULP rounding for `sqrt` (`kernel-movement.md:123` is right), so hardware/wasm `f32::sqrt`/`f64::sqrt` is safe and bit-identical across IEEE platforms.

### [MAJOR] 2.4 Ambiguity between `reference/golden-export` vs. `reference-fixed`, and practice vs. `fullField` mode
- **Where:** `docs/port-plan.md:56`, `ContactRuntime.cs:1688, 2479-2505`, `DefenseCoordination.cs:693-695, 925-972`.
- **Concerns:**
  1. `port-plan.md:56` defines two C# branches (`reference/golden-export` and `reference-fixed`) without specifying which branch drives Tier 2/3 goldens. Exporting scenario goldens before fixing the 9 High bugs forces Rust to faithfully replicate bugs only to delete them. **Fix:** Export Tier 1 unit vectors from `main`/`reference/golden-export`, apply verified bug fixes on `reference-fixed`, and run Tier 2/3 scenario goldens against `reference-fixed`.
  2. The port plan never declares whether PlayLab runs C#'s **practice mode** (`scrimmage == null`) or **full-field mode** (`UsesFullField == true`, `scrimmage.HasValue`), even though they use radically different constants (`2.28x` dispersion, `0.73x` YAC cap, `0.50x` contested catch, `0.85 m` vs `1.55 m` man cushion, `48 m` vs `112 m` clamp). Pin the mode and explicitly decide whether to drop the scrimmage calibration hacks (recommend: **drop `0.73x` YAC cap and `2.28x` dispersion hack** as documented intentional divergences for PlayLab, or parameterize them in difficulty/level profiles).

### [MINOR] 2.5 Minor documentation discrepancies to clean up before Phase 1
- `engine-audit.md:18` says 57 offense + 26 defense (= 83), while `offense-playformat.md:10` says "84 total: 57 offense, 26 defense" (`README.md` is the 84th file).
- `port-plan.md:51` places `BitDecrement` lane midpoints under Module 2.6 (`Defense`), though `ResolveDeepZoneLanes` lives in `PlayRuntime.cs:107-139`.
- `ContactGeometry.cs:24` hardcodes `TickSeconds = 1f / 60f` (ignoring `rate`); document whether Rust uses `_dt` cleanly (safe at 60 Hz, fixes non-60 Hz).

---

## 3. Architecture Concerns

### [BLOCKER] 3.1 Do NOT faithfully port `DefenseCoordination` v1 before Coverage v2 (Question 6)
- **Where:** `docs/port-plan.md:67-69`.
- **Concern:** `port-plan.md` recommends porting C#'s `DefenseCoordination` faithfully as `legacy-v1` (matching goldens), then introducing data-driven Coverage v2 in Phase 4. Given the verified findings in §1 above, `DefenseCoordination.cs` (~1,341 LOC) is fundamentally incompatible with PlayLab's core value proposition:
  - Its 7 man calls hardcode `targetSlot: 1..5` and chase receivers 15 m across the field on stock formations;
  - Its stateless `cutting` lag breaks man coverage on every horizontal route;
  - Its 2-Man safeties drop to 10.5 m and its man defenders play wrong leverage;
  - It has no receiver numbering (`#1/#2/#3`), no hash/field-boundary awareness, no pattern-match (Palms, Match 3, Quarters), no crosser pass-off, and hardcoded 11-man indexing.
- **Recommended architecture:**
  - **Port faithfully with C# Tier 1–3 goldens:** `SplitMix64` + kernel tick, `PlayerLocomotion`, `FootballPhysics`, `Quarterback` throw solver, `Catching` + `ContestedCatching`, `ContactRuntime` (geometry/solver/blocking/tackling/fumbles), `ReceiverRoutes` polyline runner, and `OffensePolicy.Blocking` Hungarian protection. This captures the real value of the C# sim (~11–12k LOC).
  - **Build Coverage v2 directly in Rust (skip `legacy-v1` parity):** Author a declarative Coverage v2 interpreter with receiver distribution numbering (`#1/#2/#3` outside-in per side + backfield), hash/field-boundary landmarks, leverage modes (`press/off`, `inside/outside/trail`), pattern-match state machines (Match 3 Rip/Liz, Palms 2-Read, Quarters MOD/MEG/Solo, Banjo vs. Bunch, 2-Man trail), explicit rush/stunt/contain pairs, and validate it with football-coaching acceptance scenarios + distribution tests rather than golden-locking broken C# heuristics. Use a minimal ~150-LOC scripted-defender harness in Phase 2 to golden-test movement/catching/contact without porting `DefenseCoordination.cs`.

### [BLOCKER] 3.2 Port scope (~19k LOC) omits essential scrimmage-play components (Question 4)
- **Where:** `docs/port-plan.md:5-18, 75`.
- **Missing modules needed for a single-play scrimmage stress tester:**
  1. **`PlayOfficiating` (`Rules/PlayOfficiating.cs`, ~280 LOC) & `ScrimmageSpots`:** Excluded/unlisted in the port table, yet it owns **Forward Progress** (`:208-235`), **Boundary Spot** (`:259-274`), **TD / Safety / Touchback** arbitration, **forward-fumble-OOB spotting**, and **Completion / INT / Incompletion** classification. Without it, a stress tester cannot report accurate yards gained!
  2. **`PlayFlip` (`Strategy/PlayFlip.cs`):** Coaches need Left/Right formation flips and Left/Right hash symmetry.
  3. **Parameterized `FieldDimensions`, `RulesetConfig`, and dynamic roster counts in Module 2.1 (NOT Phase 4):** Deferring multi-format rules to Phase 4 (`port-plan.md:75`) while porting C#'s `OffenseCount = 11`, `slot < 11 == offense`, `slot == 0 == QB`, `slot == 1 == RB`, and `FieldDimensions.Reference` across Modules 2.2–2.7 guarantees a full-codebase rewrite later. Model explicit `Side`, `Role`, `qb_idx`, `offense_count`, `defense_count`, and `FieldConfig { length, end_zone, width, hash_from_sideline, los_x, ball_y }` from Module 2.1 (instantiated as 11v11 NFL at `ball_y = 0` for C# goldens).
  4. **Play Schema v2 (custom routes, explicit QB read order, blocking schemes):** `PlayDefinition` v1 cannot represent coach-drawn waypoints, option routes, explicit read order (`1 → 2 → 3 → checkdown`), or explicit blocking calls (`offense-playformat.md §3`). Design Schema v2 in Module 2.1 with a lossless v1 importer for the 83 base plays.
  5. **`ContactProfiles` alongside `LocomotionProfiles` + `SlotAbilityOverride`:** `port-plan.md:10, 14` lists `LocomotionProfiles` and `RoleAbilityProfiles` but omits `ContactProfiles`, which `RoleAbilityProfiles.ContactFor` depends on (`RoleAbilityProfiles.cs:79-92`).
  6. **Clarify human-input vs. AI-only scope:** Confirm whether PlayLab v1 is 100% AI-vs-AI stress testing or also includes live interactive QB/user playtesting (which would pull in `DefensiveControl` / `CarryAssist` / `ForwardPassEligibility`).

### [MAJOR] 3.3 Do not split into a "fast contact mode" to chase an artificial `< 0.5 ms` single-thread target
- **Where:** `docs/port-plan.md:70-74`.
- **Concern:** Proposing a reduced-fidelity "fast contact mode" for live/interactive preview creates a **split-brain simulator** where the coach's live preview disagrees with the full-fidelity batch stress test, undermining trust and doubling maintenance.
- **Better path:** Optimize *exact* physics first (zero-allocation SoA layout, bounding-box broadphase in `ContactGeometry` instead of O(N²) 231 pairs/tick, and analytical-seed acceleration of `Quarterback.Plan`'s dozens of `PredictPosition` probes). Then run the 240-play stress test across **4–6 Web Workers with progressive streaming UI**: even at 10–15 ms/play in iPad wasm, 4 workers complete 240 plays in **0.6–0.9 seconds** (with first results visible in < 200 ms) at 100% full contact fidelity. Set the performance gate on **end-to-end batch wall-clock latency**, not single-core ms/play.

### [MAJOR] 3.4 Repo placement & C# IVT boundary
- **Where:** `docs/port-plan.md:58, 63-66`, `docs/MASTER_PLAN.md:35, 107`.
- **Concerns:**
  1. **Repo placement:** Putting `playlab-core`/`wasm`/`cli` inside `open-gridiron` under `playlab/` injects a Rust/Cargo/wasm-pack toolchain into a pure-.NET/Godot repository and conflicts with `MASTER_PLAN.md:35, 58` ("no speculative projects", browser client is a separate implementation). Keeping **all** of PlayLab in its own repo (Apache-2.0 for `playlab-core` with OpenGridiron `NOTICE`, separate license if desired for `web/`/`server/`) referencing a pinned OpenGridiron commit for golden export is much cleaner.
  2. **Avoid `InternalsVisibleTo("OpenGridiron.Cli")`:** `OpenGridiron.Tests` already has `InternalsVisibleTo("OpenGridiron.Tests")` (`SplitMix64.cs:6`). Placing both unit-vector and scenario golden exporters in a dedicated harness under `OpenGridiron.Tests` on `reference/golden-export` leaves `OpenGridiron.Simulation`'s assembly attributes untouched.

---

## 4. Coach UX Gaps

### [BLOCKER] 4.1 Planned stress-test metrics (Comp %, Sack %, INT %, Mean/p50/p90 Yards) won't change a coach's decision
- **Where:** `docs/port-plan.md:29`.
- **Gap:** Aggregate outcome stats tell a coach *that* a play struggled (e.g., "58% comp, 9% sack, 7.2 avg yds"), never *why* or *what to fix*. To change a play call or redraw a route/protection, a coach needs **diagnostic attribution** baked into the sim's batch output from day one:
  1. **Football efficiency metrics:** **Success Rate** (40% of YTG on 1st, 60% on 2nd, 100% on 3rd/4th), **Explosive Play Rate** (≥ 15 yd pass / ≥ 10 yd run), **Negative Play Rate** (≤ 0 yds / TFL / sack / turnover), and **Turnover-Worthy Play Rate** (INT + PBU on tight throws + fumbles).
  2. **Progression & Route Attribution:** Target share by **Read #1 / #2 / #3 / Checkdown / Scramble / Sack**, **open rate at route break**, and **separation (yds) at throw & arrival** per receiver. (Tells the coach: *"Your primary Dig was open only 14% vs. Cover 3; 55% of completions were 3-yd checkdowns."*)
  3. **Protection & Pressure Attribution:** Median **time-to-throw** vs. **time-to-pressure**, **free-rusher rate** (unblocked blitzer!), and **which blocker/gap surrendered pressure** (tells the coach to slide protection or keep the RB in).
  4. **Coverage-Suite Vulnerability Matrix:** Side-by-side results across Cover 0 / Cover 1 / Cover 2 / 2-Man / Cover 3 Sky & Match / Cover 4 Quarters / Sim Pressure, automatically surfacing **"Beaters"** and **"Killers"**.
  5. **Run-Game Attribution:** **Yards Before Contact (YBC)** vs. **Yards After Contact (YAC)**, **Stuffed Rate** (≤ 0 yds), **Box Count** (6/7/8-man box), and **primary tackler/gap fit** (e.g., *"Play-side DE set edge on 70% of reps"*).
  6. **1-Click Representative Film ("Worst / Median / Best"):** Deterministic seed links from any cell straight to the 2D canvas replay (e.g., *"Show 3 representative INTs vs. Cover 2"*) with **decision-reason overlays** showing why the QB threw and which defender broke on it.

### [BLOCKER] 4.2 Missing Hash-Spot, Field-Zone, and Situational Stress-Test Controls
- **Where:** `docs/engine-audit.md:64, 90`, `docs/review/phase-0-notes/defense-ai.md:49`.
- **Gap:** Every play currently runs from `Y = 0` (center of field) with no red-zone end-line awareness (`endLineLimit = 46 m` in `ReceiverRoutes.cs:329`). A real coach must test plays on **Left Hash / Middle / Right Hash** (boundary vs. field spacing is decisive in NCAA/NFHS) and across **Field Zones** (Backed Up / Open Field / High Red Zone / Low Red Zone / Goal Line) and **Down & Distance** (which drives Success Rate and defensive shell expectations).

### [MAJOR] 4.3 Coach Play-Editor Expressiveness Is Blocked by Schema v1 Limitations
- **Where:** `docs/review/phase-0-notes/offense-playformat.md:108-129`.
- **Gap:** `offense-playformat.md` identifies these gaps, but `port-plan.md` does not schedule them into the schema architecture:
  - **Missing everyday routes & option routes:** Only 9 fixed polylines exist (missing Hitch, Comeback, Wheel, Texas/Angle, Seam-Bender, Bubble/Tunnel Screen, Whip, Deep Over, Back-Shoulder Fade, and Man/Zone Option routes).
  - **No coach-authored QB read order:** `OffenseCoordination.BuildProgressionOrder` guesses reads by `depthMeters` and flips high-low on `seed & 1`. Coaches MUST author explicit `1 → 2 → 3 → Checkdown` + pre-snap Alert/Hot tags, or the sim isn't testing their play.
  - **No explicit blocking/protection schemes:** Coaches need selectable protection (`5-Man Slide L/R`, `Half-Slide`, `6-Man Max`, `Chip`) and run schemes (`IZ`, `OZ`, `Duo`, `Power`, `Counter`, `Pin-Pull`) rather than inferring from `lane.Y` and `Fullback` presence.
  - **No live motion:** `MotionTiming.AtSnap` teleports with zero velocity (`PreSnapMotion.cs:55-82`). Jet, orbit, and return motion require path, speed, snap-trigger timing, and defensive motion reaction (man travel vs. zone bump/spin).

### [MAJOR] 4.4 No Level-of-Play Talent Presets or Matchup Sliders
- **Where:** `src/OpenGridiron.Simulation/Intelligence/RoleAbilityProfiles.cs:13-53`, `docs/port-plan.md:14`.
- **Gap:** Running NFL-grade defaults (`WR 9.5 m/s`, pro QB arm velocity/anticipation) on a high-school or 5v5 flag play produces misleading route-timing and throw-window results. Coaches need **Level-of-Play Presets** (Youth Flag, HS JV, HS Varsity, College, Pro) plus quick **Unit / Key-Matchup Overrides** (e.g., *"Faster Slot WR"*, *"Weak LT vs. Elite Edge"*, *"Backup QB arm"*) so stress tests reflect their actual roster.

### [MINOR] 4.5 No Real-Time Formation & Rule-Legality Linting in the Editor
- **Where:** `src/OpenGridiron.Simulation/Rules/AlignmentValidator.cs:14-113`, `PenaltyDetector.cs:41-120`.
- **Gap:** Coaches drawing plays on an iPad benefit enormously from live format-aware linting: warning when a slot receiver **covers up the tight end** (ineligible receiver), when LOS count is `< 7` (11-man) or `< 5` (8-man), or when an RPO triggers **ineligible man downfield** (`> 1 yd` Pro / `> 3 yd` NCAA & NFHS) during stress-test reps.
