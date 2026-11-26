# M0-09 foundation integration and independent review

**Recommendation: CONDITIONALLY READY for M1.** The engineering checks passed, including the authored 22-player scenario from content load through CLI recording, replay and Godot presentation. Independent review found no Critical or High defects. Two Medium replay validation findings were reproduced and corrected. Founder acceptance of the gate and the outstanding ADR and release decisions remain open.

- Starting local `main`: `89acdfbad2233ff88c29c68f6a207720bd4d62a8`. All five implementation tips were already integrated. The main working tree was clean.
- Verified code and test baseline: `a3c7ff406f604067fb730c678739ebf36626507a` on `integration/m0-09`. The completion-report commit adds documentation to that baseline. M0-09 leaves the main checkout and parallel worktrees in place.
- Proposed tag: `v0.0.1-foundation` on the accepted completion commit, after founder sign-off. No tag, publication or push was performed.

## Work packages and history

| Package | Integrated commit or tip | Status and evidence |
|---|---|---|
| M0-01 Bootstrap | `9d17da5`; merge `4eeedde` | Solution, pinned SDK and Godot, smoke entry points. Rebuilt and launched. |
| M0-02 Architecture | `c8dadd1`; merge `ab4dc9d` | Layer graph, authority and fixed-tick decisions hold. ADR-018 through ADR-021 remain marked proposed. |
| M0-03 Contracts | `c8dadd1`; merge `ab4dc9d` | Contracts v1, fixed units, binding rules, deterministic order and immutable projections. M0-09 changed no shared contract. |
| M0-04 Kernel | `144a83e` | Fixed-tick seeded runner, admission, committed events and checkpoints. Soak, replay fixtures and benchmark passed. |
| M0-05 CLI | `t3/cli-replay-verify` at `7cd2761`; merge `35c8bed` | Existing synthetic fixture verifies. Authored pack now records and verifies through the same host, with clean failure diagnostics. |
| M0-06 Godot | `t3/godot-practice-client` at `54a1405`; merge `4a57804` | Scene loads and renders the authority. Both pacing schedules matched the direct runner and all authored hashes matched the CLI. |
| M0-07 Gates | `feat/m0-07-infrastructure` at `cd83591`; merge `662c722` | Windows and Linux commands run locally. Hosted matrix and cache/artifact upload are pending. |
| M0-08 Content | `t3/m0-08-content-validation` at `398c8fe`; merge `a1b6071` | Base pack resolves 22 players across Iron and Timber, with stable IDs, field and gameplay digest. Both hosts load it. |
| M0-A Assets | `t3/m0-a-asset-pipeline` at `f8e6301`; merge `b263fa3` | Editable Blender source, two GLBs, provenance and independently rerun import and playback evidence. |
| M0-09 Review | `641780b`, `5681b40` and verified tip above | Integration, replay corrections, independent tests and docs. Pending founder acceptance. |

M0-09 merged the independent regression work at `1b63ef9` and the documentation work at `4cbaf99` (including UTF-8 normalization at `a279e63`). Their assigned paths did not overlap production changes. The solution, project references, central dependencies, simulation kernel and Contracts v1 are unchanged from `89acdfb`.

## Architecture and defects

Both hosts compose the same BCL-only `MatchRunner`. CLI I/O and Godot pacing live outside ticks. Godot reads immutable snapshots and submits typed intents through `IMatchHost`. Only the serialized runner changes gameplay state. Simulation advancement uses the configured fixed step, and the presentation driver drops excess wall-time backlog after its catch-up cap. Godot physics and authoring tools have no authority role. Event ordinals are contiguous per tick and follow applied commands in player order. Ownership, invalid input, sequence watermarks, immutable snapshots and disposal are covered by the suite.

The data loader remains engine-independent. `ContentDrill.Create` is the shared composition seam for the current one-controller-per-player policy. The replay DTOs deliberately describe a bounded disk format under the CLI and translate into the same kernel contracts. Keeping replay format, gameplay contracts, rules/backend and content versions distinct leaves future networking adapters, calibrated physics and policies free to use typed ingress. Stochastic policies will need their own PRNG replay treatment before they consume streams in live play.

| Severity | Finding | Resolution |
|---|---|---|
| Critical / High | None found in the reviewed scope. | No outstanding Critical or High finding. |
| Medium | The recording reader accepted a repeated controller sequence across ticks. The equivalent live admission rejects it. | Reject duplicate controller/sequence pairs across the tape. Test that out-of-order execution of distinct sequences still verifies. [Decoder](../../src/OpenGridiron.Cli/RecordingCodec.cs) |
| Medium | The synthetic CLI drill could be labelled with arbitrary pack metadata and still verify. | Pin the synthetic pack ID and digest. The authored path validates the selected pack before construction. `verify --content` also reconstructs and checks the installed pack's tick-zero roster and controller bindings. The canonical synthetic fixture remains readable. [Content selection](../../src/OpenGridiron.Cli/ContentInput.cs) |
| Medium | Content had no complete CLI and Godot composition pathway. | Add an optional pack argument to both hosts and an automated cross-host validation sequence. The default synthetic entry points remain available. |
| Medium | External file reads could allocate past their checked bound if the file grew between the length check and reading/allocation. CLI JSON also permitted duplicate members. | Read from one opened stream using the single checked length and detect size changes. Reject duplicate scenario and recording members. Pack paths are intended for local staged files. |
| Low | The advisory Godot workflow exercised only bootstrap. | It now runs the content-backed parity script, which also runs build, tests and smoke and propagates a failed validation exit. |
| Low | The bootstrap README used UTF-16LE, and several setup claims described already superseded entry points. | Normalize README encoding and align setup and architecture docs with observed behavior. |
| Low | Regenerated GLBs are functionally equivalent but can differ in bytes and index accessor placement. | Document measured reproducibility through axes, scale, skinning and idle playback assertions. [Asset evidence](M0-A-evidence.md) |

## Integrated scenario and deterministic scope

[Scenario](../../content/scenarios/m0-09-base.json) uses match 17, 60 Hz, a 91.44 m field of play, 9.144 m end zones and 48.768 m width. It validates `og.base.m0` with digest `375e1c3c8fcfec796418af41c8ddfbd0baf6b69eba4a30a67d33e2db873f7dc6`, resolves 22 player/entity IDs across two teams and supplies seeds `(11, 13, 42)`. Authored starting poses remain fixed; the seeds initialize the authoritative streams.

The schedule moves player/controller 1 on +X at tick 1 and +Y at tick 3. Tick 2 is idle. Each executed move produces one `MovementIntentApplied` event at ordinal 0. The CLI records the checkpoint, applied commands, events and hashes, then restores and verifies them. Godot independently loads the pack and runs the same inputs through the actual driver and pose adapter. It compares each commit to direct runner execution and checks that unauthorized and nonfinite submissions preserve the prior snapshot.

| Tick | Identical CLI and Godot canonical SHA-256 |
|---:|---|
| 0 | `7bbe1ea447d0d6bd15b0e1b15677ef31762166534442947eb917a326850212bd` |
| 1 | `92c540625df8a9f4bd10abbfd46faaa4e46224dd34d12c89e124050c625b5773` |
| 2 | `46ea16fdcf1cd33812a5734c4046f8a304368b722827c720850589108406059c` |
| 3 | `10315604866f75d45d8b892ab56bd847c124ef3affef636f937bd7858a90c14f` |

Exact replay is scoped to the same compatible build, environment, initialized state and applied commands. Windows and WSL test results establish portability of the tested commands. Cross-platform bitwise equivalence remains outside the stated guarantee. Offline replay verifies the self-contained recording and provides consistency checks. Installed-content validation requires the pack option. Neither mode authenticates a recording.

## Toolchain and verification

Windows 11 x64 build `10.0.26200`, AMD Ryzen 7 5800H (8 cores, 16 logical processors), Git `2.53.0.windows.1`, .NET SDK `10.0.103`, runtime `10.0.3`, MSBuild `18.0.11+c2435c3e0`, VSTest `18.0.1`, PowerShell `5.1.26100.9818`. Linux used a fresh Ubuntu 26.04 WSL2 clone, kernel `6.18.33.1-microsoft-standard-WSL2` x64, SDK `10.0.103` and PowerShell `7.7.0`. Godot .NET `4.7.2.stable.mono.official.ed1daf0bf` and Blender `5.3.0` (`02f0899d78e3`) ran on Windows. Blender glTF exporter `5.3.43`, MCP addon `2.0`, protocol `16`.

| Command | Actual result |
|---|---|
| `dotnet restore OpenGridiron.sln --locked-mode` | Passed on Windows and clean Ubuntu WSL2. |
| `./scripts/test.ps1 -Configuration Debug -NoRestore` | Windows build 0 warnings/errors, 185 tests passed, CLI and Godot bootstrap smoke. |
| `./scripts/test-foundation.ps1 -ResultsDirectory TestResults` | Windows Release build 0 warnings/errors, 185 tests passed, TRX written, CLI and Godot smoke, record and verify exit 0, `OPENGRIDIRON_PRACTICE_CHECK_OK` and `OPENGRIDIRON_FOUNDATION_OK`. |
| `pwsh -NoProfile -File scripts/test.ps1 -Configuration <Debug or Release> -NoRestore -SkipGodotSmoke -ResultsDirectory TestResults` | WSL Debug and Release each built with 0 warnings/errors, passed 185 tests and emitted the CLI smoke marker. |
| `./scripts/verify-architecture.ps1` and `./scripts/check-licenses.ps1` | 35 architecture and 9 license checks passed on both systems. |
| `dotnet format OpenGridiron.sln --verify-no-changes --no-restore` | Exit 0 on both. Build treats configured analyzer warnings as errors. |
| `dotnet test tests/OpenGridiron.Tests/OpenGridiron.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~Endurance_HundredThousandTicksKeepBuffersBounded"` | Passed, with bounded queue and finite committed state. |
| `godot --headless --path src/OpenGridiron.Client --import` and `-- --practice-check` | Independent Windows import and runtime verification passed. The authored scene also passed the combined script. |
| `blender --background --factory-startup <source.blend> --python-exit-code 1 --python content/assets/source/m0-a/check_blender.py` and disposable Godot `--import` / `--script res://check.gd` | Tracked and regenerated sources/exports passed Blender and `M0_A_GODOT_PASS`. |

CI workflows parsed with PyYAML 6.0.3. Local commands wrote ignored TRX files. Hosted Actions, runner images, cache and artifact upload behavior were not exercised. The benchmark remains a manual workflow. The review found no tracked build, test, editor-cache or local credential files. Canonical license texts, GPL variant, release attribution for the bootstrap icon, and distribution policy for authored data and tools remain founder decisions. The repository preserves the Apache core/GPL client dependency boundary and CC BY 4.0 asset provenance. [Licensing and provenance](../../LICENSES/README.md)

## Runtime and asset evidence

The independent Forward+ / D3D12 capture at 1280×720 showed the field, HUD, camera framing and two distinguishable sets of capsules. The test verified the reference field and its lines, end zones, hash marks and both axes. A synthetic key-driven single step moved player 1 by +0.016667 m on Godot X for D and by −0.016666 m on Godot Z for W. Pause, resume, reset and synthetic controller RB/Back worked. Physical gamepad stick and LB, Linux Godot and desktop export templates were unavailable for verification. The Godot content run averaged 9.83 µs/tick for 10,000 driver/authority ticks, excluding renderer/GPU timing.

Blender MCP read-only scene inspection succeeded. The editable source was opened, and the assets were regenerated in a disposable copy. Godot measured a 1 m cube, ground origin `(0,0,0)`, local +Z forward, +X left and a 19-joint skinned proxy spanning Y = 0–1.90 m. The 2.0-second `Idle` played with 2.963° chest excursion, matching endpoints and a stationary root. GLBs are self-contained. Authoring, export settings and independent regeneration observations are recorded in the [asset evidence](M0-A-evidence.md).

## Performance baseline

Windows x64 Release, SDK/runtime and CPU above, `DOTNET_TieredCompilation=0`. Use `dotnet test tests/OpenGridiron.Tests/OpenGridiron.Tests.csproj -c Release --no-build --filter FullyQualifiedName~KernelBenchmarks.RecordBaseline --logger "console;verbosity=detailed"`. The kernel benchmark warms each scenario for 10,000 operations, measures batches on one thread and measures current-thread managed allocations. Mean is measured wall time divided by operations.

| Scenario | Operations | Wall ms | Mean µs | p50 µs | p95 µs | p99 µs | Bytes/op |
|---|---:|---:|---:|---:|---:|---:|---:|
| Idle, empty | 20,000 | 4.23 | 0.21 | 0.20 | 0.20 | 0.60 | 144.00 |
| Idle, one | 20,000 | 13.27 | 0.66 | 0.60 | 0.90 | 1.20 | 392.00 |
| Idle, 22 | 20,000 | 60.89 | 3.04 | 2.70 | 3.70 | 5.10 | 2,544.00 |
| 22 submissions and tick | 20,000 | 209.50 | 10.48 | 9.80 | 10.90 | 16.00 | 11,304.32 |
| 22-player snapshot construction | 20,000 | 49.17 | 2.46 | 2.20 | 3.00 | 3.80 | 2,504.00 |
| Rolling lead-eight input | 100,000 | 401.77 | 4.02 | 3.70 | 4.60 | 5.30 | 3,400.10 |

The extended scenario processed about 249,000 ticks/s. The runner retains the latest committed snapshot and fixed-capacity admission structures. The endurance checks showed bounded buffers. Current-thread allocation totals measure churn. Process memory growth was not sampled.

`dotnet run --project src/OpenGridiron.Cli -c Release --no-build -- benchmark --players 22 --ticks 10000 --warmup 2000 --seed 42 --json` measured 266,034 ticks/s, 3.40 µs p50, 4.30 µs p95 and 3,400.10 B/tick. To reproduce replay throughput, copy the foundation scenario to a temporary directory, set `ticks` to 10,000 and time Release CLI DLL invocations of `record --scenario <copy> --content content/base --output <recording>` and `verify <recording> --content content/base`. Reuse the destination for four pairs and omit the first pair. The median end-to-end times were 375.37 ms to record and 420.10 ms to verify (about 23,800 verified ticks/s), including process startup, file I/O and pack validation. The recording was 1,219,370 bytes. These placeholder measurements establish a reference with no performance gate for M1.

## Independent work and gate disposition

| Assignment | Result |
|---|---|
| A, GPT-6.2 Medium, read-only architecture | Reproduced both replay findings and verified Windows/WSL build and tests and Godot/asset assertions. |
| B, OpenCode Go DeepSeek V4.1 Flash High, regression | Added 13 content integration tests. They exposed the absent pack option on the starting baseline and passed after composition landed. Includes offline replay, installed-pack checking, input/event ordering and changed content rejection. |
| C, GPT-6.2 Medium, Godot and Blender | Verified actual render, input plumbing, MCP, source regeneration and import/playback with no blocking finding. |
| D, OpenCode Go DeepSeek V4.1 Flash High, documentation | Updated five documentation files, corrected README encoding and reran starting-baseline checks. Lead aligned the docs with the final content path. |

| Acceptance criterion | Disposition |
|---|---|
| Integration, consistent contracts, standalone build, no unresolved Critical or High defects | Pass locally. |
| 22-player authored execution, ownership, scheduled input, events, immutable snapshots, record/replay and altered content rejection | Pass locally. |
| All existing and new tests, architecture, formatting, analyzers, license gate and 100,000-tick stability | Pass on Windows and Ubuntu WSL2. |
| Godot project import, supported runtime, parity, field/axes and controls | Pass on Windows. Hardware pad, Linux runtime and exports unverified. |
| Blender source, GLB, scale/orientation/origin, skeleton and playback | Pass. Export reproduction verified functionally. |
| Repeatable instructions and initial performance baseline | Pass. See scripts and commands above. |
| Hosted CI and external release | Pending. Local evidence is recorded separately. |
| Founder acceptance of M0, ADR-018 through ADR-021, final licensing and M1 start | Pending human decision. |

The [M1 implementation handoff](M1-locomotion-handoff.md) states dependencies, ownership, acceptance and recommended models. Start locomotion and technical art together once the founder accepts the foundation and confirms coordinate and movement semantics. M0-09 contains no M1 implementation.
