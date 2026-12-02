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

## P1-C — Golden instrumentation + corpus v2 (D-038, D-039, D-041, D-042, D-043 C# part); runs after P1-D

This ticket will be issued after P1-D lands, because it edits draw call sites across the same files.
