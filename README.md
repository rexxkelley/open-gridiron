# OpenGridiron

Open-source American football simulation platform built with an engine-independent .NET simulation core and a Godot 4 .NET desktop client.

> **Status: M1 player locomotion and character presentation.** The interactive Godot practice drill shares its fixed-tick movement backend with the headless CLI. Milestone acceptance includes a hands-on keyboard and controller review. [M1 completion report](docs/milestones/M1-completion.md).

## Documentation

- [docs/START_HERE.md](docs/START_HERE.md) - Environment setup, M1 practice and the M0 regression workflow
- [docs/MASTER_PLAN.md](docs/MASTER_PLAN.md) - Product vision, ratified ADRs, architecture and milestone gates
- [docs/architecture.md](docs/architecture.md) - Implemented module boundaries and authority ownership
- [docs/cli.md](docs/cli.md) - Headless drill, recording, replay and benchmark commands
- [docs/content-spec.md](docs/content-spec.md) - Content manifest, field/player pack and validation rules
- [docs/ASSET_PIPELINE.md](docs/ASSET_PIPELINE.md) - Blender authoring, export and Godot import conventions
- [docs/TOOLCHAIN.md](docs/TOOLCHAIN.md) - Verified local tool versions, pins and known environment limitations
- [LICENSES/README.md](LICENSES/README.md) - Layered licensing boundaries and open founder decisions

## Repository layout

```text
OpenGridiron/
  global.json                  # Pinned .NET SDK 10.0.103 (latestFeature)
  Directory.Build.props        # Shared net10.0, nullable, analyzers, deterministic build
  Directory.Packages.props     # Central Package Management pins
  OpenGridiron.sln             # Contracts, Simulation, CLI, Client and Tests
  .github/workflows/           # CI and advisory benchmark workflows (hosted runs pending)
  content/
    base/                      # Fictional field, players and manifest pack
    schemas/                   # JSON Schema documents mirroring loader rules
    assets/source/            # Editable Blender sources and reproducible scripts
    assets/export/            # Calibration and animated player GLB exports
  docs/                        # Master plan, ADRs, specs, handoffs and toolchain notes
  LICENSES/                    # License boundaries and asset/package provenance
  NOTICE                       # Third-party notice placeholder
  scripts/                     # Build, test, architecture and license gates
  src/
    OpenGridiron.Contracts/    # Pure .NET contracts v1 (Apache-2.0)
    OpenGridiron.Simulation/   # Kernel and content loader (Apache-2.0)
    OpenGridiron.Cli/          # Headless drill, recording and replay (Apache-2.0)
    OpenGridiron.Client/       # Godot 4.7.2 .NET practice client (GPLv3)
  tests/
    OpenGridiron.Tests/        # Contracts, kernel, CLI, content and architecture tests
```

## Quick start (Windows PowerShell)

Prerequisites are a supported .NET SDK matching `global.json` and, for the client, the pinned Godot 4.7.2 .NET editor. See [docs/TOOLCHAIN.md](docs/TOOLCHAIN.md) for exact verified versions and fallback environment notes.

```powershell
# Restore the committed dependency graph and build everything
dotnet restore OpenGridiron.sln --locked-mode
.\scripts\build.ps1

# Core tests, CLI smoke check, and Godot headless smoke when Godot is found
.\scripts\test.ps1

# Core-only run (no Godot required)
.\scripts\test.ps1 -SkipGodotSmoke
```

The integrated baseline currently runs 168 xUnit tests. The scripts print `OPENGRIDIRON_CLI_SMOKE_OK:` and, when the Godot smoke runs, `OPENGRIDIRON_GODOT_SMOKE_OK:`.

Individual commands:

```powershell
dotnet build OpenGridiron.sln
dotnet test tests/OpenGridiron.Tests/OpenGridiron.Tests.csproj
dotnet run --project src/OpenGridiron.Cli -- --smoke
dotnet run --project src/OpenGridiron.Cli -c Release -- simulate --players 22 --ticks 120 --seed 42 --json
```

The CLI also runs the checked-in recording fixture. Use a temporary output path so the committed fixture is not overwritten:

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

See [docs/cli.md](docs/cli.md) for `record`, `replay`, `verify`, `inspect`, `benchmark`, exit codes and the full fixture contract.

To open the Godot practice client, open `src/OpenGridiron.Client/project.godot` in Godot 4.7.2 .NET and run the main scene (`res://scenes/Practice.tscn`), or use the console executable:

```powershell
$godot = 'C:/Program Files/Godot 4/Godot_v4.7.2-stable_mono_win64_console.exe'
dotnet build OpenGridiron.sln
& $godot --headless --path src/OpenGridiron.Client --import
& $godot --path src/OpenGridiron.Client

# Headless parity and smoke checks
& $godot --headless --path src/OpenGridiron.Client -- --practice-check
& $godot --headless --path src/OpenGridiron.Client -- --smoke-exit
```

Use WASD, the arrow keys or the gamepad stick to move, and Shift or the controller bumper to sprint. The controls, camera options and asset staging are documented in the [client README](src/OpenGridiron.Client/README.md).

Run `./scripts/test-locomotion.ps1` in PowerShell for the local M1 verification gate, including the M0 regression and the M1 headless replay.

## Current status

| Slice | M1 behavior | Known limits |
|---|---|---|
| Contracts v1 | Implemented in `OpenGridiron.Contracts`; ADR-018 through ADR-021 remain proposed for founder approval. | Contract changes require the contract owner and review. |
| Simulation kernel | `MatchRunner` implements fixed-tick bounded acceleration, braking, sprint, directional movement and practice limits. It publishes immutable snapshots and supports deterministic checkpoint replay. | The drill covers grounded movement for up to 22 synthetic players. Ball, contact, officiating and AI are deferred. |
| Headless CLI | `simulate`, `record`, `replay`, `verify`, `inspect` and `benchmark` share the real kernel. Strict replay pins metadata and reports the first divergence. | No visual replay or film room. Exact hash equality assumes the same build, metadata and execution environment. |
| Godot client | The practice scene renders a rigged controllable player, field and roster. It interpolates poses and follows the controlled player with a sports camera. | The capsule mode and the M0 validation entry points support debugging and regression checks. |
| Content | `ContentPackLoader` validates the versioned manifest, field and 22-player pack, resolves immutable inputs and computes a gameplay digest. | The CLI and Godot can compose a practice drill from the validated pack. Overrides, registries and runtime mods are deferred. |
| Assets | The M1 practice player ships as a generated GLB, with an editable Blender source and original asset provenance. | One authored rig and outfit serve the drill. |
| CI and quality gates | Workflows, scripts, architecture and license gates are checked in and were run locally. | The hosted GitHub workflows have not executed yet; Linux evidence is local WSL2 only. |
| Licensing | Apache-2.0 / GPLv3 / CC BY 4.0 boundaries and provenance are documented. | Canonical license texts, GPLv3-only versus later, and external release policy remain founder decisions. |

## Known limitations

- The drill covers player movement and character presentation. Football actions begin with the future passing drill.
- Exact replay is scoped to the same build, backend, runtime, inputs and execution environment.
- Godot 4.7.2 .NET export templates are not installed in the verified environment, so desktop export packaging has not been tested.
- The legacy CLI fixture uses the built-in drill digest. Authored scenarios use the installed content digest.
- M0-A rebuilds can produce different GLB bytes even when parsed scene data and measurements match. Validate assets with the documented measurements and import checks.
- Hosted CI is unexecuted. Do not describe the workflows, the Godot smoke or the Linux path as hosted-CI gates until they have actually run.

## Contributing and licensing

Read [AGENTS.md](AGENTS.md) and [CONTRIBUTING.md](CONTRIBUTING.md) before editing. Keep the single-writer, deterministic-tick and validated-input boundaries. Do not resolve founder-owned license, ADR approval or release decisions in a feature change.

The Apache-2.0 simulation/SDK, GPLv3 official client and CC BY 4.0 original documentation/art boundaries are described in [LICENSES/README.md](LICENSES/README.md). Pending decisions there are not implied to be resolved by this repository state.
