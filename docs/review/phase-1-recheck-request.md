# Gate 1 re-check — triage fixes

Branch `playlab/phase-1`. The original Gate 1 reviews are `phase-1-codex.md` and `phase-1-gemini.md`. Triage is logged in `docs/decisions.md` D-038 to D-055. The commits under review are `5957e66..2f17cec`; Phase 2 Rust commits `966d534` and `85de8fc` are **out of scope**.

## What changed since the first review
- **Reference fixes (D-044, D-051).** `64e4b0c`, `78b702d`, `9be199b`, `a15f093`, `b6d15e5` and `9d54c01`, plus the test-only `af9ea7a`, which shows the catch-sweep finding does not reproduce.
- **Rust gate hardening (D-040, D-047, D-049, D-050)** in `dd4cfc2`:
  - canonical-byte detcheck with first-difference reporting;
  - clippy bans;
  - `numerics-vectors` 87/87 bit-exact;
  - `libm-vectors` ≤ 1 ULP from .NET.
- **Draw sites + actor, predicate margins, corpus v2 (D-038, D-039, D-041 to D-043, D-054, D-055)** in `4d9d582` and `2f17cec`:
  - 141 cases (128 matrix + 13 targeted);
  - 26 matrix candidates rejected on margin;
  - the QB scramble run outcome is unreachable within 15,200 seeds.

## Evidence (implementer-reported; the lead verified the Rust gates)
- `dotnet test`: 2,366 passed in Debug and in Release.
- Hash neutrality: 1,268 state hashes unchanged across 5 plays.
- Two scoped-clean Release exports reproduce all 141 hashes.
- Bench across 3 runs: p50 median 13.2 ms/play (range 13.1–13.3), p95 52.8 ms.

## Questions
1. Do the reference fixes implement the correct football rules? Check strip-first on the downing contact, touchback/safety by impetus, scramble/forward-pass legality and the definition of a designed screen. Did any fix change behavior beyond its scope?
2. Is draw-site/actor attribution now complete for every play-path draw? Are any draws still attributed to a generic site?
3. Margin instrumentation: are the exemptions (D-054 overlap ties, D-055 plant smoothstep) sound? Are any hot thresholds still uninstrumented, for example in contact, tackle or catch?
4. Does corpus v2 now cover the outcomes a coach needs? Is a missing scramble run acceptable?
5. Do your original blockers count as resolved?
