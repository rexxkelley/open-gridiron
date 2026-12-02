# Phase 2 tickets

Worktree `C:\Users\rexxs\Documents\open-gridiron-playlab`, branch `playlab/phase-1` (Phase 2 work starts here while Gate 1 closes; the branch is renamed at the gate). Read `AGENTS.md`, `docs/port-plan.md`, `docs/decisions.md` and `playlab/README.md` first. The core rules apply throughout: no std math, no HashMap/HashSet, no `mul_add`, no unsafe, `#![no_std]` + alloc in core, and clippy `-D warnings`.

## P2-1 — Schema + ruleset (module 2.1)

**Paths:** `playlab/crates/playlab-core/src/schema/**`, `playlab/crates/playlab-core/src/ruleset.rs`, `playlab/crates/playlab-cli/**` (new subcommands only), `playlab/crates/playlab-core/Cargo.toml`, `playlab/Cargo.toml`/`Cargo.lock`, `playlab/schema/**` (generated TS and JSON Schema), `playlab/README.md`. **Do not commit** (another agent may be committing C# paths). Do not touch `src/`, `tests/`, `playlab/goldens/`.

**C# references** (read them, port the validation semantics):
- `src/OpenGridiron.Simulation/Intelligence/PlaybookLoader.cs`
- `src/OpenGridiron.Contracts/IntelligenceContracts.cs`
- `src/OpenGridiron.Contracts/FieldCoordinates.cs`
- `src/OpenGridiron.Simulation/Rules/RulesetCatalog.cs` and `RulesetDefinition` (find it)
- `docs/review/phase-0-notes/offense-playformat.md` §1

The data lives in `content/base/plays/*.json`: 85 files, offense and defense, schemaVersion 1.

1. **Types.** Rust types for the v1 play definition: slots, roles, alignment, assignments, route kinds, depth, zone/target fields, shell, motion, RPO and play-action fields — everything the loader accepts. Requirements:
   - Use `serde` derive (`default-features = false`, `alloc`).
   - Mirror C# strictness: unknown fields rejected, duplicate properties rejected, size and depth limits, the same range checks.
   - Enums are case-sensitive, **except** where the C# loader is case-insensitive (the `kind` enum, per the audit). Preserve that exactly and add a comment citing the C# line.
2. **Number parsing (D-007).** JSON numbers parse as f64, then narrow to f32 exactly as C# does. Integer fields must be validated as finite, in range and integral before any `as` cast. Test with values near an f32 rounding midpoint.
3. **PlayLab extensions (D-013, D-035, D-048).** A `Ruleset` struct, data-only:
   - field length between goal lines, end-zone depth, width, hash inset from the sideline;
   - players per side, minimum players on the line, eligible-numbering rule placeholder (an enum with one variant);
   - tick rate (fixed 60);
   - a `pro_2025()` preset whose geometry equals C# `FieldDimensions.Reference` and the 70 ft 9 in hash, with the values cross-checked in a test against the C# constants by value.

   Also a `Situation` struct: LOS X, attack sign, **ball lateral spot Y** (new; D-035), down, distance, field zone derived from LOS.

   Do **not** add other format presets; that is Phase 4.
4. **Loader + migrator diagnostics.** `load_play(bytes) -> Result<PlayDefinition, Diagnostics>` with stable diagnostic codes. Defense definitions load into a `LegacyDefense` type, used only for migration diagnostics and the C#-scripted golden replay. Two migrator rules (D-012):
   - Reject sparse slot IDs and man targets that reference the wrong side, with explicit codes.
   - Accept everything the stock files contain. Report how many of the 85 files trip each code, which should be 0.
5. **CLI.** `playlab-cli validate-plays <dir>` loads every file and prints per-file OK/diagnostic. It must load **all 85 definitions** (D-010), including the 7 kick-only ones, and report the playable subset.
6. **TypeScript + JSON Schema generation (brief §7).**
   - Use `ts-rs`, pinned exactly. Generation must not pull std into core: put derives behind a non-default `ts` feature and generate from `playlab-cli` or a test with `--features ts`.
   - Output goes to `playlab/schema/ts/`.
   - If `schemars` is cheap, also emit a JSON Schema to `playlab/schema/json/`; otherwise say so and skip it.
   - Licenses of new crates must be MIT/Apache; list them.
7. **Round-trip test.** Load → serialize → load gives an equal value for all 85 files. Canonical serialization must be stable: field order fixed, no map types.

**Gates (report actual output):**
- fmt, clippy -D warnings (including `--features ts`), test, wasm32 build of core;
- `validate-plays content/base/plays` with all 85 OK;
- ts generation, with the list of generated files;
- detcheck still passes.
