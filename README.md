# OpenGridiron

Open-source American football simulation platform built with an engine-independent .NET simulation core and a Godot 4 .NET desktop client.

> **Status: M0-09 verified locally, pending founder acceptance.** The repository builds, tests and runs locally on the verified Windows toolchain. The integrated M0 slices are a fixed-tick authoritative drill kernel, a headless CLI with replay verification, a Godot practice client consuming the same authority, a validated base content pack, and the M0-A asset-pipeline evidence. Football mechanics remain limited to a single movement drill: no ball, contact, rules, AI, special teams, networking or franchise. M0 gate acceptance and ADR-018 through ADR-021 approval remain founder decisions. See [Current status](#current-status) and the [M0-09 verification report](docs/milestones/M0-09-foundation.md).

## Documentation

- [docs/START_HERE.md](docs/START_HERE.md) - Environment setup and the current integrated M0 workflow
- [docs/MASTER_PLAN.md](docs/MASTER_PLAN.md) - Product vision, ratified ADRs, architecture and milestone gates
- [docs/architecture.md](docs/architecture.md) - Implemented module boundaries and authority ownership
- [docs/cli.md](docs/cli.md) - Headless drill, recording, replay and benchmark commands
- [docs/content-spec.md](docs/content-spec.md) - Content manifest, field/player pack and validation rules
- [docs/ASSET_PIPELINE.md](docs/ASSET_PIPELINE.md) - Blender authoring, export and Godot import conventions
- [docs/TOOLCHAIN.md](docs/TOOLCHAIN.md) - Verified local tool versions, pins and known environment limitations
- [LICENSES/README.md](LICENSES/README.md) - Layered licensing boundaries and open founder decisions

## Repository layout (M0 integration baseline)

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
    assets/source/m0-a/        # Editable Blender source and reproducible scripts
    assets/export/m0-a/        # Calibration and player GLB exports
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
& $godot --path src/OpenGridiron.Client

# Headless parity and smoke checks
& $godot --headless --path src/OpenGridiron.Client -- --practice-check
& $godot --headless --path src/OpenGridiron.Client -- --smoke-exit
```

Practice controls are WASD or arrows to move player 1, Shift to request sprint, P to pause, Period to advance one tick while paused, and R to reset. The [client README](src/OpenGridiron.Client/README.md) records the current capsule/field behavior and the M0-09 parity fixture.

Run `./scripts/test-foundation.ps1` in PowerShell to verify the authored scenario through CLI record/replay and Godot parity.

## Current status

| Slice | State at baseline `89acdfb` | Known limits |
|---|---|---|
| Contracts v1 | Implemented in `OpenGridiron.Contracts`; ADR-018 through ADR-021 remain proposed for founder approval. | Contract changes require the contract owner and review. |
| Simulation kernel | `MatchRunner` implements a fixed-tick, seeded drill with up to 22 players, typed admission, immutable snapshots, ordered events, checkpoints and canonical hashes. | Movement is a 1 m/s drill with instant velocity and heading changes. No acceleration curve, boundaries, collision, ball, rules, AI or networking. |
| Headless CLI | `simulate`, `record`, `replay`, `verify`, `inspect` and `benchmark` share the real kernel. Strict replay pins metadata and reports the first divergence. | No visual replay or film room. Exact hash equality assumes the same build, metadata and execution environment. |
| Godot client | The practice scene renders the field and 22 capsule players from the same authority, with keyboard/gamepad input, camera, pause, single-step and reset. A headless parity check exercises the real driver. | Capsules only; no content-pack loading, ball, contact, rules, menus or production animation. |
| Content | `ContentPackLoader` validates the versioned manifest, field and 22-player pack, resolves immutable inputs and computes a gameplay digest. | The CLI and Godot can compose a practice drill from the validated pack. Overrides, registries and runtime mods are deferred. |
| Assets (M0-A) | Original calibration and player proxy sources, GLB exports, provenance and import evidence exist. | The proxy is not staged into the shipping client, has no locomotion clips and establishes no production rig. |
| CI and quality gates | Workflows, scripts, architecture and license gates are checked in and were run locally. | The hosted GitHub workflows have not executed yet; Linux evidence is local WSL2 only. |
| Licensing | Apache-2.0 / GPLv3 / CC BY 4.0 boundaries and provenance are documented. | Canonical license texts, GPLv3-only versus later, and external release policy remain founder decisions. |

## Known limitations

- This is an M0 foundation, not a playable football game. The drill exercises authority, determinism and replay; it does not decide football outcomes.
- Cross-platform bitwise replay is not promised. Same-build replay is the M0 requirement; compare normalized projections and event order across native identities.
- Godot 4.7.2 .NET export templates are not installed in the verified environment, so desktop export packaging has not been tested.
- The recorded CLI fixture uses a built-in drill content descriptor. It is not an M0-08 content-pack digest; composition of the loader into the CLI/client is later integration work.
- M0-A rebuilds can produce different GLB bytes even when parsed scene data and measurements match. Validate assets with the documented measurements and import checks.
- Hosted CI is unexecuted. Do not describe the workflows, the Godot smoke or the Linux path as hosted-CI gates until they have actually run.

## Contributing and licensing

Read [AGENTS.md](AGENTS.md) and [CONTRIBUTING.md](CONTRIBUTING.md) before editing. Keep the single-writer, deterministic-tick and validated-input boundaries. Do not resolve founder-owned license, ADR approval or release decisions in a feature change.

The Apache-2.0 simulation/SDK, GPLv3 official client and CC BY 4.0 original documentation/art boundaries are described in [LICENSES/README.md](LICENSES/README.md). Pending decisions there are not implied to be resolved by this repository state.
