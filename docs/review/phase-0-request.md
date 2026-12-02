# Phase 0 review request — engine audit and port plan

Branch `playlab/phase-0` (worktree `C:\Users\rexxs\Documents\open-gridiron-playlab`), base `main` @ `573de62`. **No source code changed.**

## What changed
- `docs/engine-audit.md`: summary audit.
- `docs/port-plan.md`: scope, golden comparison rule, module order, conflicts.
- `docs/review/phase-0-notes/*.md`: detailed per-area notes with file:line citations.
- `docs/decisions.md`: decision log (empty until triage).

## Key files to check the audit against
`src/OpenGridiron.Simulation/Kernel/PlayerLocomotion.cs`, `Kernel/MatchRunner.cs`, `Passing/FootballPhysics.cs`, `Passing/Quarterback.cs`, `Passing/Catching.cs`, `Contact/ContactRuntime.cs`, `Contact/ContestedCatching.cs`, `Intelligence/DefenseCoordination.cs`, `Intelligence/OffenseCoordination.cs`, `Intelligence/PlaybookLoader.cs`, `Rules/RulesetCatalog.cs`, `content/base/plays/*.json`.

## Specific questions
1. Is the three-tier golden rule (tight unit vectors / lockstep with re-sync / outcome distributions) sound? Can re-sync hide real port bugs, and what budget would you set?
2. Are any of the "High" bugs in audit §5 wrong or overstated? Are there missed ones, especially in defense, catch resolution or the scramble/progression logic?
3. Is "keep f32/f64 + pure-Rust libm, no fixed point" right for native↔wasm bitwise equality? Are there missing hazards (e.g. denormals, NaN canonicalization, `f32` parse, `as` casts)?
4. Is the port scope (about 19k LOC, kicking/exhibition excluded) complete for a single-play stress tester? Is anything that a scrimmage play needs missing?
5. Football: is the defense description accurate to how the coverages *should* work? Which gaps would most mislead a coach using a stress test?
6. Is the plan to port C# coverages faithfully first and introduce data-driven coverage v2 later right? Or should v2 come first and the C# be used only for movement/ball/contact goldens?

## Known risks
- The audit is static; the high bugs are not yet reproduced at runtime.
- Performance targets are probably unreachable at full contact fidelity (port-plan §Conflicts 3).
- Repo/licensing placement of the web app is undecided.

## Evidence / numbers
- `dotnet test` @ 573de62: 2,341 passed / 0 failed / 0 skipped, 5 m 48 s.
- C# perf, quoted from repo docs (not re-measured): 22-player contact p50 90 µs/tick, about 10.8 KB/tick allocation.
- No benchmarks this phase.
