# Phase 1 review request — golden reference harness

Branch `playlab/phase-1`, commit `acb53f8` (diff vs `fc13ba9`). Tickets: `docs/review/phase-1-tickets.md`. Decisions: `docs/decisions.md` D-024 to D-037.

## What changed
- **C# exporter.** Files: `src/OpenGridiron.Cli/Golden{Cli,Corpus,Json,Trace}.cs`, `Program.cs`.
  - The `golden` command runs a full-field corpus and writes gzipped per-tick traces plus a manifest.
  - `--bench` runs a Release benchmark.
- **Diagnostic hooks.** Files: `src/OpenGridiron.Simulation/Kernel/{MatchRunner,MatchRunnerDiagnostics,SplitMix64,PlayerLocomotion}.cs`.
  - Detached per-tick capture.
  - Caller-info draw log.
  - Locomotion branch observer.
- **Tests.** `tests/OpenGridiron.Tests/Golden/**`: a hash-neutrality check with capture on and off, a determinism double-run, and vector exporters.
- **Corpus and vectors.**
  - `playlab/goldens/corpus.v1.json`: 51 cases.
  - `manifest.v1.json`.
  - `vectors/{splitmix64,numerics,libm,locomotion,ball}.json`.
- **Rust workspace** `playlab/`:
  - Crates `playlab-core` (`no_std`; `rng`, `num`, `detcheck`), `playlab-cli` (`rng-vectors`) and `playlab-detcheck` (wasm probe).
  - Tools `tools/detcheck.{mjs,ps1}`.
  - Config `clippy.toml` (bans) and toolchain pin 1.96.0.
- **Docs.** `docs/golden-format.md`: the format, the comparison rule with tolerances, and benchmark results.

## Evidence (reported by implementers, Rust gates re-run by the lead)
| Check | Result |
|---|---|
| `dotnet test` | 2,347 passed, 0 failed, 0 skipped |
| Golden export | 51/51 cases, 83–325 ticks, 0 exclusions, hashes verified |
| C# determinism double-run | 5 cases identical bytes |
| Godot 4.7.2 smoke | `OPENGRIDIRON_GODOT_SMOKE_OK` |
| Rust fmt/clippy -D warnings/test | pass, 16 tests (lead re-run under the 1.96.0 pin) |
| detcheck native vs wasm (Node 24) | 5 seeds equal |
| `rng-vectors` vs C# `splitmix64.json` | OK: 6 cases, 384 draws, 768 unit intervals |
| C# bench (Ryzen 7 5800H, Release) | 20.4 ms p50 / 67.1 ms p95 per play, 210 ticks, 7.6 MB allocated per play |

## Specific questions
1. Does the capture really leave the simulation unchanged? Check every hook in `MatchRunner`, `SplitMix64` and `PlayerLocomotion` for arithmetic, allocation-order or draw-order effects.
2. Are the captured intents really the **pre-locomotion planned intents for all 22 slots**, sufficient for Rust to script the defense (D-011)? Is any defender behavior decided *after* planning, such as contact intents, shed bursts or ball-reaction, and therefore missing?
3. Is the draw log site attribution correct for `NextUnitInterval` and for helper methods that draw on behalf of a caller? A site that always reports the helper's line is useless.
4. Does `docs/golden-format.md` define tolerances that are concrete and strict enough to enforce D-001 (zero re-syncs)?
5. Corpus coverage: does it exercise the 5th read, screen, RPO, play action, red zone, both attack signs, sacks, INT, fumble, broken tackle and incompletion? Which outcomes are missing?
6. Rust: is `SplitMix64`/`num` bit-exact and free of hidden non-determinism? Is detcheck strong enough when it compares only an FNV hash? Is `lerp` via `libm::fmaf` correct against `numerics.json`?
7. Football (Gemini): do the corpus cases represent realistic play × coverage matchups that a coach would test?

## Known risks / gaps
- No lateral ball-spot input in C# (D-035), so all goldens are at center.
- The draw log has no actor attribution, and near-boundary case flagging (D-004) is not implemented yet.
- Vector files are about 1.6 MB committed.
