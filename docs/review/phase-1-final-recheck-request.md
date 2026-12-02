# Gate 1 narrow re-check (D-061)

Branch `playlab/phase-1`. Scope: **only** the items in D-056 to D-060 and D-064 to D-068, i.e. commits `d9d998d..11ee9b6`:
- P1-F fixes `d9d998d..35d9b16`
- P2-4 `cc96674`
- P1-G `d67bdc6`, `0aec9e7`, `e682eff`, `11ee9b6`

Your earlier report is `docs/review/phase-1-recheck-codex.md`.

## Check
1. For each blocker/major in `phase-1-recheck-codex.md` and the Gemini re-check items listed in D-058: resolved / partially / not, with evidence.
2. **Contact slop (D-064, D-066, D-067).** Is the 3 mm slop logic correct in both the overlap and the reach/graze paths? Does it create new discontinuities or order dependence? Is the outcome-rate shift explained by the mechanism?
3. Is the margin instrumentation complete for the play path and hash-neutral (commit `d67bdc6`)? Is the `GoldenMargins` scale fix correct?
4. Corpus v3 (148 cases): do the outcome labels really carry evidence (D-059)? Does the manifest reproduce?
5. Rust `DrawSite` parity (`cc96674`): does it match the C# enum 1:1, and does `draw-sites` actually fail on unknown sites?

## Evidence (implementer-reported)
- Release `dotnet test` 2,387/2,387.
- Two v3 generations produce identical hashes.
- Lead-verified Rust gates: 63 tests, detcheck byte-identical across 5 seeds, all vector commands OK.
