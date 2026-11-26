# OpenGridiron — Start here

Start with the [client launch and controls](../src/OpenGridiron.Client/README.md) to play the M1 practice drill. The [M1 contract](milestones/M1-movement-contract.md) documents movement, geometry, rig conventions and ownership. See the [M1 completion report](milestones/M1-completion.md) for the verification gate and hands-on review. The M0 workflow below remains available as a regression reference.

## 1. Read the governing documents

Before changing code or starting a new ticket:

- [AGENTS.md](../AGENTS.md) — non-negotiable authority, determinism, licensing and work-protocol boundaries.
- [MASTER_PLAN.md](MASTER_PLAN.md) — product scope, ratified ADR-001 through ADR-017, milestones and gates.
- [architecture.md](architecture.md) — implemented module boundaries and authority ownership.
- [adr/README.md](adr/README.md) — ADR-018 through ADR-021, still proposed for founder approval.
- [milestones/M0-handoff.md](milestones/M0-handoff.md) — work-package paths, dependencies, acceptance evidence and current status.
- [TOOLCHAIN.md](TOOLCHAIN.md) — verified tool versions, commands, pins and environment limitations.

Do not treat a planned feature or a passed unit test as founder acceptance of an ADR, a license, or the M0 milestone gate.

## 2. Prepare the environment

Install what the work actually needs:

1. **.NET SDK** matching `global.json` (`10.0.103`, `rollForward: latestFeature`).
2. **Godot 4.7.2 .NET** for client work. It is not on `PATH` in the verified environment; the scripts also accept `-GodotExe` or `OPENGRIDIRON_GODOT_EXE`.
3. **PowerShell 5.1 or 7** for the repository scripts.
4. **Git** and your coding-agent host.
5. **Blender 5.3** only for asset work. Blender MCP is optional authoring tooling, never a runtime requirement.

Check the installed tools rather than assuming them:

```powershell
git --version
dotnet --info
dotnet --list-sdks

$godot = 'C:/Program Files/Godot 4/Godot_v4.7.2-stable_mono_win64_console.exe'
if (Test-Path $godot) { & $godot --version }
```

If a tool is missing or a version differs, record the blocker and use the documented fallback. Do not force a newer .NET SDK or claim a smoke check you did not run.

## 3. Verify the integrated baseline

From the repository root, run the core path first:

```powershell
dotnet restore OpenGridiron.sln --locked-mode
.\scripts\build.ps1
.\scripts\test.ps1 -Configuration Release -NoRestore -SkipGodotSmoke
```

Expected on the M1 integration branch:

- build completes with zero warnings and zero errors;
- xUnit reports 305 passed, 0 failed;
- the CLI prints `OPENGRIDIRON_CLI_SMOKE_OK:`.

Run the Godot path when the pinned editor is available:

```powershell
.\scripts\test.ps1 -Configuration Release -NoRestore
```

That adds a headless launch of `src/OpenGridiron.Client` and requires exit zero plus `OPENGRIDIRON_GODOT_SMOKE_OK:`. Run the deeper client parity check explicitly:

```powershell
$godot = 'C:/Program Files/Godot 4/Godot_v4.7.2-stable_mono_win64_console.exe'
& $godot --headless --path src/OpenGridiron.Client -- --practice-check
```

A successful check prints tick hashes and `OPENGRIDIRON_PRACTICE_CHECK_OK`.

Run the quality gates:

```powershell
.\scripts\verify-architecture.ps1
.\scripts\check-licenses.ps1
dotnet format OpenGridiron.sln --verify-no-changes --no-restore
```

At baseline the architecture gate reports 35 checks and 0 failures, the license gate reports 9 checks and 0 failures, and formatting exits zero. See [TOOLCHAIN.md](TOOLCHAIN.md) for the recorded environment and historical M0-07 evidence.

## 4. Run the actual M0 workflow

### Core kernel and CLI

The CLI shares the real `MatchRunner`; it is not a second simulation path. The main commands are:

```powershell
dotnet run --project src/OpenGridiron.Cli -c Release -- --smoke
dotnet run --project src/OpenGridiron.Cli -c Release -- simulate --players 22 --ticks 120 --seed 42 --json
dotnet run --project src/OpenGridiron.Cli -c Release -- inspect tests/OpenGridiron.Tests/Cli/Fixtures/seed42-drill-22.recording.json --json
```

Record and verify the checked-in seed-42 fixture through a temporary file so the committed recording is not overwritten:

```powershell
$recording = Join-Path $env:TEMP 'seed42-drill-22.recording.json'
dotnet run --project src/OpenGridiron.Cli -c Release -- record `
  --scenario tests/OpenGridiron.Tests/Cli/Fixtures/seed42-drill-22.scenario.json `
  --output $recording `
  --build-id m0-05-fixture-build-v1 --environment-id m0-05-fixture-environment-v1

dotnet run --project src/OpenGridiron.Cli -c Release -- verify $recording `
  --expected-hash edabefac633e57e3347e9c3d6c9ae97f52ab5138dccaf58d274890a4031cf1b6 `
  --build-id m0-05-fixture-build-v1 --environment-id m0-05-fixture-environment-v1
```

`--build-id` and `--environment-id` are controlled reproduction labels. Matching strings do not prove that a process actually ran in that environment. Full format and exit-code details are in [cli.md](cli.md).

### Godot practice client

Build the solution, then launch or inspect the practice scene:

```powershell
$godot = 'C:/Program Files/Godot 4/Godot_v4.7.2-stable_mono_win64_console.exe'
dotnet build OpenGridiron.sln -c Debug
& $godot --path src/OpenGridiron.Client
& $godot --headless --path src/OpenGridiron.Client -- --practice-check
& $godot --headless --path src/OpenGridiron.Client -- --smoke-exit
```

The main scene is `res://scenes/Practice.tscn`. Controls are WASD or arrows to move player 1, Shift to request sprint, P to pause, Period to advance one tick while paused, and R to reset. The field, capsule players and camera are presentation; the kernel remains authoritative. See the [client README](../src/OpenGridiron.Client/README.md) for the current behavior and parity hashes.

### Content validation

`OpenGridiron.Simulation.Content.ContentPackLoader` validates `content/base/` and returns an immutable resolved pack. It is currently exercised by tests rather than a public CLI command:

```powershell
dotnet test tests/OpenGridiron.Tests/OpenGridiron.Tests.csproj -c Release `
  --filter "FullyQualifiedName~OpenGridiron.Tests.Content"
```

The loader does not depend on the kernel or CLI. Wiring the resolved configuration, roster and gameplay digest into the CLI or client composition is integration work, not an already-shipped command. See [content-spec.md](content-spec.md) for the pack format and diagnostics.

### Asset pipeline

M0-A produced original calibration and player proxy sources, GLB exports and import evidence. The proxy is not staged into the shipping client. To reproduce the checks (use the installed Blender executable if `blender` is not on `PATH`):

```powershell
blender --background --factory-startup --python-exit-code 1 --python content/assets/source/m0-a/build.py
blender --background --factory-startup content/assets/source/m0-a/m0-a.blend --python-exit-code 1 --python content/assets/source/m0-a/check_blender.py
```

Import validation uses a disposable Godot project, not the OpenGridiron client tree. Exact commands, measurements and limitations are in [milestones/M0-A-evidence.md](milestones/M0-A-evidence.md). Rebuilds can change GLB bytes, so validate measurements and playback rather than byte equality.

## 5. Status, compatibility and limitations

Implemented at the integrated baseline:

- Contracts v1 and the fixed-tick `MatchRunner` with seeded streams, typed admission, immutable snapshots, ordered events, checkpoints and canonical hashes.
- A headless CLI for deterministic drill simulation, recording, replay verification, inspection and benchmark measurement.
- A Godot practice client with a 22-capsule field, keyboard/gamepad input, camera, pause, single-step, reset and a parity check against the real kernel.
- An authored field/player pack that both hosts can load. `./scripts/test-foundation.ps1` verifies the content-backed CLI recording, replay and Godot parity.
- M0-A asset-pipeline evidence and provenance.

Not implemented or not yet accepted:

- Football mechanics beyond the movement drill: no ball, pass, catch, contact, blocking, rules, downs, clock, scoring, AI, special teams, networking or franchise.
- Content overrides, registries and runtime mods.
- Production rig, locomotion clips or client-staged GLB assets.
- Desktop export packaging. The Godot export-template directory is empty in the verified environment.
- Hosted CI execution. Workflows are committed and were run locally; GitHub-hosted runners have not reported.
- Cross-platform bitwise replay. Same-build replay is the requirement; compare normalized snapshots and events when native identities differ.
- Founder approval of ADR-018 through ADR-021, canonical license texts, GPLv3-only versus later, and the M0 integration gate.

## 6. Verify and play M1

Run `./scripts/test-locomotion.ps1` with the pinned Godot .NET executable. It runs the M0 regression first, then imports the M1 rig and compares an authored 1,680-tick CLI recording with Godot at simulated 30, 60 and 120 FPS. Run the main scene normally for the interactive drill. [Controls and launch commands](../src/OpenGridiron.Client/README.md).

The [M1 completion report](milestones/M1-completion.md) records the local results, outstanding human gameplay evaluation and proposed development tag. Founder decisions on the ADRs and release licensing remain recorded in the [M0-09 evidence](milestones/M0-09-foundation.md).
