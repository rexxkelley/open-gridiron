# Phase 1 tickets

Worktree `C:\Users\rexxs\Documents\open-gridiron-playlab`, branch `playlab/phase-1`. Read `AGENTS.md`, `docs/engine-audit.md`, `docs/port-plan.md` and `docs/decisions.md` first. Two agents work in this worktree at the same time on **disjoint paths**. **Do not commit, stash, reset or switch branches**; the lead commits. Do not touch paths outside your ticket.

---

## P1-A — C# golden export harness

**Paths you own:**
- `src/OpenGridiron.Cli/Golden*.cs` and its registration in `Program.cs`
- minimal `internal` hooks in `src/OpenGridiron.Simulation` (diagnostic only)
- `tests/OpenGridiron.Tests/Golden/**`
- `playlab/goldens/**`
- `docs/golden-format.md`

**Goal.** For a corpus of plays × coverages × seeds, dump the reference C# behavior that the Rust port must match. The decisions that apply are D-001 to D-011, D-027, D-030 and D-031.

1. **Draw log (D-030).**
   - Add optional `[CallerFilePath] string file = "", [CallerLineNumber] int line = 0` parameters to `SplitMix64.Next()` and `NextUnitInterval()`.
   - Add an `internal static` `[ThreadStatic]` recorder, null by default, that appends `(site = relative file:line, value)`.
   - `NextUnitInterval` must log **one** entry with the site of its caller, not of the inner `Next`.
   - There must be no behavior, state or hash change. Prove it: the existing test suite still passes, and a test shows an identical state hash with and without the recorder.
2. **Detached per-tick projection (CX-2).** Expose an `internal` diagnostic capture on `MatchRunner` that the CLI can read. Add `[assembly: InternalsVisibleTo("OpenGridiron.Cli")]`. For each committed tick, capture:
   - players: id, team, position, velocity (f32), heading (f64);
   - ball: phase, owner, position, velocity, orientation, angular velocity;
   - the **planned movement and contact intents for every slot after the Plan stage and before locomotion**. Defender intents are what Rust replays as scripted input (D-011).
   - events in order;
   - the draw log for that tick;
   - RNG states;
   - a `latent` object holding the sub-states (`PassingState`/`ContactState`/`PlayState`) serialized for diagnostics only.

   Every float appears both as a shortest round-trip decimal and as raw IEEE bits in hex (`"x": 1.25, "xb": "3fa00000"`).
3. **CLI.**
   - `golden --corpus <file> --out <dir>` runs every case in **full-field mode** (`UsesFullField`, LOS, attack sign, ball spot and hash pinned per case; CX-8) until the rep/play ends. It writes `<dir>/<caseId>.json.gz` plus `<dir>/manifest.json` with the per-case SHA-256 of the uncompressed bytes, the source commit (`git rev-parse HEAD` passed in via a `--source-commit` arg, since the CLI must not shell out), build and environment ids, and the terminal outcome (event kind, yards from LOS, ball possessor, tick count).
   - Exit code: non-zero on any failure.
4. **Corpus.** Write `playlab/goldens/corpus.v1.json` with about 50 cases.
   - Use real content from `content/base/plays`: at least 6 pass concepts (include a 5-receiver progression, play action and a screen if available), 2 runs and an RPO if present.
   - Use at least 6 coverages (Cover 0, 1, 2, 3, quarters, a blitz).
   - Use both attack signs, at least 3 hash/ball-spot positions and a red-zone LOS.
   - Use 2–3 seeds per combination where useful.
   - Schema: `{ "id", "offense", "defense", "seed", "losXMeters", "attackSign", "ballSpotYMeters"?, "strengthCall"?, "notes" }`. If ball spot/hash is not an existing `PlayOptions` input, record that in the format doc as a gap. Do not invent a sim input.
   - Exclude any case where a terminal event does not occur within the existing 900-tick cap, and report it.
5. **Goldens are artifacts, not commits (D-031).** `playlab/goldens/out/` is gitignored. Commit only the corpus, the manifest of hashes (`playlab/goldens/manifest.v1.json`) and the generator. The manifest records `environment`, so regeneration on another OS/arch is detected rather than silently compared.
6. **Unit vectors (Tier 1, D-003).** Add a test-project exporter: a test, or a `[Fact(Skip=...)]` with an env-var switch, that writes small JSON tables to `playlab/goldens/vectors/`. These vectors are committed.
   - `splitmix64.json`: several seeds, including 0 and 2^64-1, with 64 draws each plus unit intervals.
   - `numerics.json`: `System.Numerics` `Vector2/Vector3` `Length`, `LengthSquared`, `Normalize`, `Dot`, `Distance`, `Lerp`, `Clamp`, plus the `Quaternion` `CreateFromAxisAngle`, `Multiply`, `Normalize` and `CreateFromRotationMatrix` operations the sim uses. Include edge values and record raw bits. **Also report whether .NET 10 `Vector3.Lerp` matches `a*(1-t)+b*t` or `a+(b-a)*t` bitwise over the table**, which resolves the audit's UNVERIFIED item.
   - `libm.json`: `Math`/`MathF` `Sin`, `Cos`, `Atan2`, `Tan`, `Acos`, `Exp`, `Pow`, `Log`, `Sqrt` over about 200 inputs each that resemble sim usage.
   - `locomotion.json`: about 200 `PlayerLocomotion.Advance` input→output cases covering every branch named in `docs/review/phase-0-notes/kernel-movement.md` §2.
   - `ball.json`: `FootballPhysics.Step`/`PredictPosition` cases including a ground bounce and a wall contact.

   Each file lists the branches covered.
7. **Determinism self-check.** A test runs 5 corpus cases twice in one process and asserts identical golden bytes.
8. **Benchmark (D-020).**
   - Add `golden --bench` (or a separate flag) that runs the corpus in **Release** with diagnostics **off** and reports per-play wall time p50/p95, ticks per play and allocated bytes per play. Use `Stopwatch` and `GC.GetAllocatedBytesForCurrentThread` in the CLI only.
   - Record the CPU and the results in `docs/golden-format.md`.
9. **Docs.** `docs/golden-format.md` covers the file format, field semantics, the comparison rule (copy the three-tier rule from `docs/port-plan.md` and make it concrete with per-field tolerances), how to regenerate, and the benchmark results.

**Acceptance:**
- `dotnet build` passes.
- `dotnet test` is fully green; report the counts. The existing behavior is unchanged.
- The golden run over the full corpus succeeds and the manifest is written.
- The determinism test passes.
- The Godot client still builds if Godot is available; say so if it is not.

Report the files changed, test output, benchmark numbers and any cases excluded.

---

## P1-B — Rust workspace foundation

**Paths you own:** `playlab/Cargo.toml`, `playlab/Cargo.lock`, `playlab/rust-toolchain.toml`, `playlab/clippy.toml`, `playlab/rustfmt.toml`, `playlab/crates/**`, `playlab/tools/**`, `playlab/README.md`, `playlab/NOTICE`, `playlab/.gitignore`.

**Goal.** A minimal, strict workspace that later modules grow into. YAGNI applies: create only the crates listed here. `batch`, `wasm` and `server` come in Phase 3.

1. **Workspace and toolchain.**
   - Workspace with `crates/playlab-core` and `crates/playlab-cli`.
   - `rust-toolchain.toml` pins `1.96.0` with `rustfmt`, `clippy` and target `wasm32-unknown-unknown` (already installed).
   - License `Apache-2.0`. Add `playlab/NOTICE` stating the port derives from the OpenGridiron simulation (Apache-2.0).
   - `[profile.release]`: `lto`, `codegen-units = 1`. No `target-cpu=native`, ever.
2. **`playlab-core`.**
   - `#![no_std]` with `extern crate alloc`; `#![forbid(unsafe_code)]`.
   - The only dependency is `libm` (pin an exact version).
   - **`rng`**: `SplitMix64` that is bit-exact to `src/OpenGridiron.Simulation/Kernel/SplitMix64.cs`, with `next_u64`, `next_unit_interval` (`(x >> 11) as f64 * 2^-53`), `state` and `state_after(seed, n)`. Draws take a `site: DrawSite` argument, a `#[repr(u16)]` enum that starts with a few placeholder variants, and report it to an optional recorder trait object or `&mut dyn FnMut` passed by the caller. There is no global or thread-local state.
   - **`num`**: f32/f64 wrappers over `libm` for `sin`, `cos`, `tan`, `atan2`, `acos`, `exp`, `pow`, `log` and `sqrt`. Also:
     - `round_ties_even`;
     - `canon_zero`, which maps -0.0 to +0.0;
     - `min_cs`/`max_cs`, which match .NET `MathF.Min`/`Max` semantics for NaN and signed zero (look up the .NET 10 definition and cite it in a doc comment);
     - `clamp_cs`, which panics on `min > max` like `Math.Clamp`;
     - `Vec2`/`Vec3` scalar f32 types with `length`, `length_squared`, `normalize`, `dot`, `distance` and `lerp`.

     The `lerp` formula is provisional; mark it `// GOLDEN-PENDING: numerics.json` because P1-A determines the exact .NET formula.
   - Lint: `clippy.toml` `disallowed-methods` bans `f32::`/`f64::` `sin`, `cos`, `tan`, `atan2`, `acos`, `exp`, `powf`, `ln`, `sqrt` and `mul_add` (sqrt goes through `num` for one audit point). `disallowed-types` bans `std::collections::HashMap` and `HashSet` (D-006, D-008).
3. **`playlab-cli`** (std, `serde`/`serde_json`, exact pinned versions). Command: `playlab-cli rng-vectors <path-to-splitmix64.json>` verifies core against the C# vector file. P1-A writes `playlab/goldens/vectors/splitmix64.json`. If it does not exist yet, write the command against the schema described in P1-A item 6 and test it with a tiny inline fixture.
4. **Determinism check (D-029).**
   - A fixed workload in core: 10k RNG draws plus mixed `num` calls plus Vec math, folded into a canonical byte buffer (little-endian raw bits) and FNV-1a-64.
   - Expose it natively (test) and as a `wasm32-unknown-unknown` cdylib entry with **no wasm-bindgen** and an `extern "C" fn detcheck(seed: u64) -> u64`. Put that entry in a tiny crate `crates/playlab-detcheck`; this crate is allowed because CI needs it.
   - `playlab/tools/detcheck.mjs` loads the `.wasm` with Node 24, calls `detcheck` for several seeds (BigInt), and compares the results against the native values that a test writes to a file or prints.
   - Provide `playlab/tools/detcheck.ps1` that builds both and compares, with a non-zero exit on mismatch.
5. **Quality gates.** `cargo fmt --check`, `cargo clippy --workspace --all-targets -- -D warnings`, `cargo test --workspace`, the wasm32 build, and detcheck all pass. Unit tests cover:
   - SplitMix64 known values: compute them independently from the algorithm; seed 0's first output is `0xE220A8397B1DCDAF`, so verify it;
   - `round_ties_even` at 0.5, 1.5, 2.5 and -0.5;
   - `canon_zero`;
   - `min_cs`/`max_cs` edge cases.
6. **README.** Explain how to build and test and how to run detcheck, plus the rules: no std math, no HashMap, no `mul_add`, no unsafe.

**Acceptance:** report the actual command output for every gate above, plus the files created.
