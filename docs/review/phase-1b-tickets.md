# Phase 1 follow-up tickets (Gate 1 triage)

Worktree `C:\Users\rexxs\Documents\open-gridiron-playlab`, branch `playlab/phase-1`. Read `AGENTS.md` and `docs/decisions.md` D-038 to D-048 first. Reviews: `docs/review/phase-1-codex.md`, `docs/review/phase-1-gemini.md`.

## P1-D — Reference fixes (D-044); runs now

**Paths:** `src/OpenGridiron.Simulation/**` (gameplay files only), `tests/OpenGridiron.Tests/**`. Do not touch `playlab/` or `src/OpenGridiron.Cli/Golden*`.

- **One commit per fix**, message `reference-fixed: <summary>` ending with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
- Stage only your own files with `git add <paths>`, never `git add -A`, because another agent is editing `playlab/` concurrently.
- For each fix: write a failing test first, confirm it fails, then make the fix and confirm the full `dotnet test` stays green.
- If an existing test asserted the buggy behavior, update it and explain why in the commit body. Never weaken an unrelated test.

The seven fixes:
1. **5th primary read reachable.** `Intelligence/OffenseCoordination.cs:~230` caps `unlockedReads` at 4. Make the cap the number of primaries.
2. **Behind-LOS scramble vs. forward pass.** A scramble trace or latch currently blocks a legal forward pass while the QB is still behind the LOS. Track escape commitment, LOS crossing and forward release separately. A forward pass is illegal only once the passer is beyond the LOS, or after a prior forward pass. Test both manual admission and CPU continuation.
3. **Down-tick strip in scrimmage.** `Contact/ContactRuntime.cs:~628` (`endedBeforeBall = scrimmage.HasValue`) suppresses strip evaluation on the down tick. Rule: if the ball comes loose before or at the same contact that downs the runner, it is a fumble and the ball stays live. The same-tick tie resolves as strip-first; state this in a comment and in the test name.
4. **Ball out of an end zone, ruled by impetus.** `Rules/PlayOfficiating.cs:~149` gives touchback possession by original offense. Fix:
   - The team that last possessed or provided impetus is the "impetus team".
   - Ball dead out of bounds behind the **opponent's** goal line → touchback, opponent's ball.
   - Ball dead out of bounds behind **its own** goal line → safety.
   - Cover an interception return followed by a fumble.
5. **Simultaneous catch.** `Contact/ContestedCatching.cs:~243` uses the unscaled drill probability plus an extra draw. Use the same scaled chance as the main path and no extra draw. Pin the candidate order.
6. **Catch sweep interval.** Catching compares a ball sweep truncated at a boundary against a full-tick player sweep (`Passing/FootballPhysics.cs:~425`, `Passing/Catching.cs:~68`). Use the same interval for both, and use that time for the in-bounds check.
7. **RB screen targets the RB.** `content/base/plays/shotgun-rb-screen.offense.json` never throws to the RB (0/3 in the corpus), because `OffenseCoordination` skips the behind-LOS RB in the primary window. A designed screen target must be eligible in its window. Fix the targeting only; OL convoy release is out of scope and should be noted.

**Done when:** each fix is committed. In your report give, per fix: the commit, the test name, and before/after evidence. Also report the final full `dotnet test` counts and confirm `dotnet build` of the Godot client project if Godot is available.

## P1-E — Rust gate hardening (D-040, D-043 rust part, D-047); runs now in parallel

**Paths:** `playlab/crates/**`, `playlab/tools/**`, `playlab/clippy.toml`, `playlab/README.md`. **Do not commit.**

1. **detcheck canonical bytes.**
   - wasm exports `detcheck_bytes(seed) -> len`, plus a pointer accessor into its memory.
   - Node copies the buffer and compares it byte for byte with the native buffer, which a native test or bin writes to a file.
   - On a mismatch, report the first differing offset and the operation index. To make that possible, record a parallel op-index table in the workload.
   - Add workload rows for subnormals, ±0, zero-length `normalize`, huge/tiny magnitudes, and `lerp` edge values.
   - Keep the pinned FNV digests.
2. **Clippy bans.** Add `f32`/`f64` `min`, `max`, `clamp`, `round` and `powi` to `disallowed-methods`, and route them through the `num` wrappers.
3. **`rng-vectors` strictness.** Reject empty draw arrays and verify the `finalState` field and lengths.
4. **New commands.**
   - `playlab-cli numerics-vectors <numerics.json>`: bit-exact pass/fail for every `Vec2`/`Vec3` op that core implements; ops core does not implement are listed as skipped.
   - `playlab-cli libm-vectors <libm.json>`: per function, report the count, exact matches, and max/mean ULP difference between `libm` and the .NET values. Informational, exit 0 unless the file is malformed.

   Run both against `playlab/goldens/vectors/` and paste the output.
5. **Gates.** fmt, clippy -D warnings, test, wasm build and detcheck (`powershell -File tools/detcheck.ps1`) all green, with actual output reported.

## P1-H — Math tape + corpus v4 (D-069 to D-071)

**Paths:** `src/OpenGridiron.Simulation/**` (math call sites plus the one gameplay fix), `src/OpenGridiron.Cli/Golden*`, `tests/OpenGridiron.Tests/**`, `playlab/goldens/**`, `docs/golden-format.md`. Commit with `phase1:` or `reference-fixed:` prefixes, staging explicit paths only. Another agent is editing `playlab/crates`.

1. **`SimMath`.**
   - Add `internal static class SimMath` in `Kernel/` with `Sin`, `Cos`, `Tan`, `Atan2`, `Acos`, `Asin` (if used), `Exp`, `Pow` and `Log`, in both `double` and `float` overloads that call the exact same `Math`/`MathF` functions used today.
   - When a `[ThreadStatic]` tape recorder is non-null, append `(fn id, width, arg bits..., result bits)`.
   - Replace **every** transcendental call in the play path: `Kernel`, `Passing`, `Contact`, `Intelligence` and `Rules`. Grep for `Math.` and `MathF.`. Leave `Sqrt`, `Abs`, `Min`, `Max`, `Clamp`, `Round` and `Floor` untouched: they are IEEE-exact or reproduced in Rust.
   - `System.Numerics` calls that use sin/cos internally (`Quaternion.CreateFromAxisAngle`) must be recorded too. Wrap them, or record the internal sin/cos via an equivalent wrapper that is proven bit-identical.
   - Out-of-scope paths (Exhibition, Kicking, Strategy) may stay unchanged.
2. **Hash neutrality.** The existing state-hash fixture test must pass unchanged.
3. **Trace v4.** Each tick carries `math: [...]` in call order. Margin rejection is off; margin records stay in traces. Update `golden-format.md`: the D-069 Tier-2 rule, the tape format, and margins as diagnostics.
4. **`reference-fixed:` three-player simultaneous catch (D-070).** Write a failing test first. In the probe from `docs/review/phase-1-final-recheck-codex.md` (ContestedCatching.cs:239), moving a weaker second receiver closer raised INT from 362 to 643 over 1,000 seeds. Resolve the whole simultaneous group before awarding an INT. The regression must assert that the INT rate is non-increasing as any offensive receiver gets closer, for 2- and 3-player contests.
5. **Corpus v4.** Same case list and seeds as v3. Remove the v2/v3 export paths for new generation; v4 only, and old manifests stay archived. Regenerate with `generate.ps1` from a scoped-clean committed tree, and run it twice to confirm the hashes reproduce. The coverage test must still pass; re-search any lost outcome.

**Report:** commits, full Release `dotnet test` counts, hash neutrality, tape volume per play (entries and bytes), coverage table, any re-searched outcomes.

## P1-F — Football fix-on-fix (D-058), issued after the Gate 1 re-check

**Paths:** `src/OpenGridiron.Simulation/**` (gameplay), `src/OpenGridiron.Contracts/**` only to restore the `ForwardPassEligibility` signatures, and `tests/OpenGridiron.Tests/**`. **Not** `src/OpenGridiron.Cli/Golden*` or `playlab/`.

- Commit one `reference-fixed:` commit per item, staging by explicit path. Another agent is editing `playlab/crates` concurrently.
- Each item needs a failing test first.
- The items are D-058 (a) to (g) in `docs/decisions.md`. Evidence: `docs/review/phase-1-recheck-codex.md` (new findings) and `phase-1-recheck-gemini.md` (NF-1 to NF-5, NF-2's safety kickoff direction).
- For (c), prove that CPU scramble runs exist again: a test seed where the QB scrambles and crosses the line of scrimmage, and a test seed where a scrambler behind the line throws to an open receiver.
- For (e), add a monotonicity test that sweeps receiver-closer to defender-closer and asserts the INT rate is non-increasing as the receiver advantage grows.
- Full `dotnet test` green after every commit; the Godot client builds.

## P1-G — Margins + corpus v3 (D-056, D-057, D-059), after P1-F

The paths and rules are as in P1-C. Regenerate as `corpus.v3.json`/`manifest.v3.json` with `generate.ps1` from a scoped-clean committed tree. Report the per-site rejection counts and the outcome coverage table.

## P1-C — Golden instrumentation + corpus v2 (D-038, D-039, D-041, D-042, D-043 C# part); runs after P1-D

P1-D has landed (`9d54c01`), so this ticket is now issued.

**Paths:**
- `src/OpenGridiron.Simulation/**`, limited to diagnostic hooks and draw call-site edits; no behavior change
- `src/OpenGridiron.Cli/Golden*`
- `tests/OpenGridiron.Tests/Golden/**`
- `playlab/goldens/**`
- `docs/golden-format.md`

Don't touch `playlab/crates`. You may commit, with message prefix `phase1:`, staging by explicit path.

1. **Semantic draw sites + actor (D-039).**
   - Add `internal enum DrawSite` with descriptive names for **every** draw in the play path. Pass-play, contact, catching, fumble, tackle, shed, QB dispersion and route-variation draws are the minimum; grep `SplitMix64` usages.
   - Change `Next`/`NextUnitInterval` to take `(DrawSite site, int actor)`. `actor` is a PlayerId value, or `-1` when there is no actor.
   - Helpers such as `BoundedNormal` receive the site from their caller. QB dispersion's yaw, pitch and speed must be **distinct** sites.
   - Keep caller file:line as a secondary diagnostic field.
   - Out-of-scope paths (exhibition, kicking, strategy) may use a generic site per file, but must still compile.
   - **No behavior change:** the state hashes of every existing test must be identical. Prove it with a test that compares old vs new hashes on 5 cases, using the committed manifest hashes only as a cross-check (they will change because the draw-log format changes). Also show that `dotnet test` is fully green.
2. **Predicate margins (D-038).**
   - Add an optional margin observer of the same style as the locomotion observer: null on every sim path, a null check only.
   - Instrument at least: sprint alignment ≥ 0.8; plant cosine thresholds (0.995/0.87); the turn limit `|offset| > turn`; reverse/neutral speed thresholds in `VelocityChange` (0.75, −0.05); catch envelope distance, alignment and relative speed; tackle/wrap range; contact manifold fraction ties (equal fractions → record 0 margin); shed margin `RushMargin > 0.06`; `SpeedEpsilon` comparisons.
   - Record `(tick, site, actor, value, threshold)`. Per case, report the minimum relative margin `|v - t| / max(|t|, 1e-6)` and its site.
3. **Trace changes.**
   - Each draw entry is `{site, actor, value, file, line}`.
   - Remove the per-tick `committedSnapshot` duplication from `latent` (D-042).
   - Mark defense-policy diagnostic fields in `latent` as exempt via a documented field list (D-041), not by deleting them.
   - Default diagnostic catch flags to false for non-play backends (D-043).
4. **Corpus v2** (`playlab/goldens/corpus.v2.json`; keep v1 for history).
   - **Matrix:** 8 offense concepts × 8 coverages × 2 seeds, drawn from `content/base/plays`.
     - Offense: a 5-receiver dropback progression, a quick game, a deep shot, play action, `shotgun-rb-screen`, an RPO, inside zone and outside zone or power.
     - Coverages: Cover 0, Cover 1, Cover 2, Cover 3, quarters, two-man, split-field and a 5-man pressure.
     - Use both attack signs and include a red-zone LOS.
   - **Targeted outcomes:** extend `golden` with `--search <play> <coverage> <outcome> [--max-seeds N]` to find seeds producing each required outcome:
     - interception
     - pass breakup / incompletion
     - forced fumble with recovery
     - sack
     - QB scramble run
     - carrier out of bounds
     - broken tackle
     - TD
     - 5th-read completion
     - screen completion to the RB
     - play-action completion
     - safety or touchback if reachable

     Add the hits to the corpus with `notes` naming the outcome. Report any outcome not found within 2,000 seeds.
   - **Rejection:** drop any case whose minimum margin is < 1e-4 and take the next seed (keeping the same matrix cell), logging how many were rejected.
   - **Generator test:** asserts each required outcome kind (other than those reported unreachable) appears at least once in corpus v2.
5. **Publish safety (D-043).**
   - Write the per-case files under a generation directory, then atomically replace `manifest.v2.json` last.
   - `--source-commit` must be a clean HEAD. The generator refuses a dirty tree, detected via a `--tree-clean` argument computed by the caller script, since the CLI must not shell out; `--allow-dirty` overrides.
   - Provide `playlab/goldens/generate.ps1`, which computes HEAD and cleanliness and runs the whole generation in Release.
6. **Docs.** Update `docs/golden-format.md`: format v2, the draw sites, the margin rule, the exempt-field list, an outcome-coverage table for corpus v2, and how to search seeds. Re-run `--bench` 3× and report the median and spread.

**Acceptance:**
- `dotnet build` passes and the full `dotnet test` is green.
- Generation from a clean committed tree produces `manifest.v2.json`, and its hashes reproduce on a second run.
- The outcome-coverage test passes.
- Report rejected-case counts and unreachable outcomes.
