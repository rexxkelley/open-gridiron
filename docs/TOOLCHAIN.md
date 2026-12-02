# OpenGridiron Verified Toolchain

Last verified for M1: 2026-11-26 on Windows 11 (`win-x64`, OS Version `10.0.26200`). The pinned .NET, Godot and Blender versions remain in use. M1 verified Blender MCP read-only access and Godot MCP version reporting. Its core gates also ran in Ubuntu WSL2. [M1 results and limits](milestones/M1-completion.md).
The integrated M0 baseline at commit `89acdfb` was rechecked on the same date;
see [current integrated baseline](#current-integrated-baseline-m0-09-docs-check).
M0-07 also verified the Linux core path in WSL2 Ubuntu 26.04; see
[Linux verification](#linux-verification-m0-07). GitHub-hosted runners have not
executed the workflows yet.

## Pinned Baseline

| Component | Verified Version | Pin Location | Notes |
|---|---|---|---|
| .NET SDK | `10.0.103` (LTS) | `global.json` (`rollForward: latestFeature`) | Also installed locally: `8.0.418`, `9.0.317`. Target framework is `net10.0`. |
| Godot 4 .NET | `4.7.2.stable.mono.official.ed1daf0bf` | `src/OpenGridiron.Client/OpenGridiron.Client.csproj` (`Godot.NET.Sdk/4.7.2`) | Installed at `C:\Program Files\Godot 4\Godot_v4.7.2-stable_mono_win64.exe` (not on `PATH`). The CI download URL below was also verified. |
| Godot Renderer | `Forward Plus` (`d3d12` on Windows) | `src/OpenGridiron.Client/project.godot` | Provisional; founder approval pending per `MASTER_PLAN.md`. |
| Git | `2.53.0.windows.1` | — | Available on `PATH`. |
| Blender | `5.3.0` (`blender-v5.3-release`) | — | Installed at `%LOCALAPPDATA%\Programs\Blender 5.3\blender.exe`. Required only for asset authoring and M0-A checks. |
| PowerShell | `5.1` (Windows) / `7.7.0` (Linux verification only) | — | `scripts/*.ps1` target PowerShell 5.1 and PowerShell 7. |
| actionlint | `1.7.12` | — | Local workflow syntax validation only; not a runtime dependency. |

## Environment Limitations Observed

1. **Godot not on `PATH`**: Scripts accept `-GodotExe` or `OPENGRIDIRON_GODOT_EXE`, and auto-detect common Windows install paths (including `C:\Program Files\Godot 4\Godot_v4.7.2-stable_mono_win64_console.exe`).
2. **Godot export templates not installed**: `%APPDATA%\Godot\export_templates` exists but contains no 4.7.2 .NET templates. The editor runs scenes headlessly; desktop binary export and installer packaging remain untested.
3. **Blender MCP is authoring-only and session-specific**: M0-A verified Blender 5.3.0, the Blender MCP addon and local scene/code/screenshot capabilities in its authoring session. MCP is not exposed to every session and is never a runtime dependency. Asset work must record whether it used MCP, a local script or manual authoring.
4. **Linux is only locally verified**: `dotnet` is not system-installed in the WSL Ubuntu distribution, and no Linux Godot editor is installed. M0-07 used an isolated SDK and extracted ICU/PowerShell under the home directory; the Godot smoke ran on Windows only.
5. **Hosted CI is unexecuted**: the M0-07 workflows were syntax-checked with `actionlint` and their commands were run locally on Windows and WSL Linux. They have not run on `ubuntu-latest`/`windows-latest`, because this task did not authorize a push or merge.
6. **Shared `obj/` across operating systems**: restoring in Windows and then building the same checkout in WSL can reuse Windows-generated NuGet assets and report `NETSDK1064`. Use a fresh clone or `dotnet restore --force` when alternating hosts. CI checkouts are clean.
7. **No cross-platform bitwise replay promise**: strict replay hashes assume the same build, metadata and execution environment. Content, CLI and client evidence is Windows x64 unless a section says otherwise.

## Current integrated baseline (M0-09 docs check)

The commands below were actually run from the repository root at `89acdfb` on
Windows 11 with the pinned tools. They describe the integrated M0 state; they do
not constitute the founder's M0-09 gate or hosted-CI evidence.

```powershell
dotnet restore OpenGridiron.sln --locked-mode
.\scripts\test.ps1 -Configuration Release -NoRestore -SkipGodotSmoke
.\scripts\test.ps1 -Configuration Release -NoRestore
.\scripts\verify-architecture.ps1
.\scripts\check-licenses.ps1
dotnet format OpenGridiron.sln --verify-no-changes --no-restore
& "C:\Program Files\Godot 4\Godot_v4.7.2-stable_mono_win64_console.exe" --headless --path src/OpenGridiron.Client -- --practice-check
```

Observed results:

- Release solution build: 0 warnings, 0 errors.
- xUnit: 168 passed, 0 failed.
- CLI smoke: `OPENGRIDIRON_CLI_SMOKE_OK:`.
- Godot smoke via `scripts/test.ps1`: exit zero and `OPENGRIDIRON_GODOT_SMOKE_OK:`.
- Godot practice parity: exit zero, `OPENGRIDIRON_PRACTICE_CHECK_OK`, and the pinned tick hashes in `src/OpenGridiron.Client/README.md`.
- Architecture gate: 35 checks, 0 failures.
- License gate: 9 checks, 0 failures.
- Formatting verification: exit 0.
- CLI fixture: record and verify succeeded with final hash
  `edabefac633e57e3347e9c3d6c9ae97f52ab5138dccaf58d274890a4031cf1b6` under the
  documented fixture build/environment IDs.

The content loader and base pack are covered by the same 168-test suite. They are
not exposed through a public CLI command; see
[content-spec.md](content-spec.md) and [START_HERE.md](START_HERE.md).

## Build and Verification Commands

Windows (PowerShell 5.1 or 7):

```powershell
# Restore exactly the committed dependency graph
dotnet restore OpenGridiron.sln --locked-mode

# Build entire solution (Contracts, Simulation, CLI, Client, Tests)
.\scripts\build.ps1

# Run unit/architecture tests, CLI smoke check, and Godot headless smoke launch
.\scripts\test.ps1

# Headless core-only run with a TRX artifact
.\scripts\test.ps1 -Configuration Release -NoRestore -SkipGodotSmoke -ResultsDirectory TestResults

# Headless Godot practice parity check (same driver as the client)
& "C:\Program Files\Godot 4\Godot_v4.7.2-stable_mono_win64_console.exe" --headless --path src/OpenGridiron.Client -- --practice-check

# Quality gates
.\scripts\verify-architecture.ps1
.\scripts\check-licenses.ps1
dotnet format OpenGridiron.sln --verify-no-changes --no-restore
```

Linux (PowerShell 7; `dotnet` on `PATH` matching `global.json`):

```bash
dotnet restore OpenGridiron.sln --locked-mode
pwsh ./scripts/test.ps1 -Configuration Release -NoRestore -SkipGodotSmoke -ResultsDirectory TestResults
pwsh ./scripts/verify-architecture.ps1
pwsh ./scripts/check-licenses.ps1
dotnet format OpenGridiron.sln --verify-no-changes --no-restore
```

Direct `dotnet` commands work on both platforms:

```powershell
dotnet build OpenGridiron.sln --configuration Debug
dotnet test tests/OpenGridiron.Tests/OpenGridiron.Tests.csproj --configuration Debug
dotnet run --project src/OpenGridiron.Cli -- --smoke
```

Direct Godot headless smoke launch (after building):

```powershell
& "C:\Program Files\Godot 4\Godot_v4.7.2-stable_mono_win64_console.exe" --headless --path src/OpenGridiron.Client -- --smoke-exit
```

CLI drill and fixture replay (output to a temporary path; do not overwrite the
committed recording):

```powershell
dotnet run --project src/OpenGridiron.Cli -c Release -- simulate --players 22 --ticks 120 --seed 42 --json

$recording = Join-Path $env:TEMP 'seed42-drill-22.recording.json'
dotnet run --project src/OpenGridiron.Cli -c Release -- record `
  --scenario tests/OpenGridiron.Tests/Cli/Fixtures/seed42-drill-22.scenario.json `
  --output $recording `
  --build-id m0-05-fixture-build-v1 --environment-id m0-05-fixture-environment-v1

dotnet run --project src/OpenGridiron.Cli -c Release -- verify $recording `
  --expected-hash edabefac633e57e3347e9c3d6c9ae97f52ab5138dccaf58d274890a4031cf1b6 `
  --build-id m0-05-fixture-build-v1 --environment-id m0-05-fixture-environment-v1
```

See [cli.md](cli.md) for `replay`, `inspect`, `benchmark`, exit codes and the
recording/scenario formats.

## Dependency Restore, Lock Files and Caching (M0-07)

- `Directory.Build.props` enables `RestorePackagesWithLockFile`, and the repository commits `packages.lock.json` for `Contracts`, `Simulation`, `CLI` and `Tests`.
- CI restores with `dotnet restore OpenGridiron.sln --locked-mode`. A changed package reference without an updated lock file fails restore (`NU1004`) instead of silently floating.
- `OpenGridiron.Client` intentionally has no lock file: `Godot.NET.Sdk` adds `GodotSharpEditor` only in Debug, so one lock file cannot describe both configurations. The client's Godot package versions are pinned by the SDK version `4.7.2` in its project file.
- Package updates: edit `Directory.Packages.props` (or the Godot SDK version), run a normal `dotnet restore`, and commit the regenerated lock file with the change.
- CI caches the NuGet package folder through `actions/setup-dotnet` with `cache-dependency-path: "**/packages.lock.json"`. The cache key changes when a lock file changes.
- The pinned SDK is installed with `actions/setup-dotnet` `dotnet-version: 10.0.103`, and the workflow actions are pinned to commit SHAs with version comments.

## CI Workflows (M0-07)

`.github/workflows/ci.yml`:

| Job | Runner | Commands | Artifact |
|---|---|---|---|
| `core` | `windows-latest`, `ubuntu-latest` matrix | locked restore, `scripts/test.ps1 -Configuration Release -NoRestore -SkipGodotSmoke -ResultsDirectory TestResults` (build, full xUnit suite, CLI smoke marker) | `test-results-<os>`, `TestResults/OpenGridiron.Tests.trx`, 7 days |
| `architecture` | `ubuntu-latest` | locked restore of the test project, `scripts/verify-architecture.ps1`, `ArchitectureBoundaryTests` filter, `scripts/check-licenses.ps1` | — |
| `formatting` | `ubuntu-latest` | locked restore, `dotnet format OpenGridiron.sln --verify-no-changes --no-restore` | — |
| `godot-smoke` | `windows-latest`, `workflow_dispatch` only, advisory (`continue-on-error`) | downloads pinned Godot 4.7.2 mono archive, locked restore, `scripts/test-foundation.ps1 -GodotExe <downloaded console exe> -ResultsDirectory TestResults` | `godot-smoke-logs` (TRX), 7 days |

`.github/workflows/benchmarks.yml` is manual (`workflow_dispatch`) and advisory:
it builds Release, disables tiered compilation, runs the `KernelBenchmarks`
filter with detailed console output, and uploads `benchmark.log` for 14 days.
Benchmarks are not a PR gate because CI wall-clock and allocation noise is not a
stable acceptance threshold.

### Godot smoke conditions

The Godot smoke is available when a Godot 4.7.2 .NET editor is installed, or in
the advisory CI job, which downloads
`https://github.com/godotengine/godot/releases/download/4.7.2-stable/Godot_v4.7.2-stable_mono_win64.zip`
(verified: 116,582,061 bytes on 2026-11-26) and uses
`Godot_v4.7.2-stable_mono_win64_console.exe`. Success requires exit zero and the
`OPENGRIDIRON_GODOT_SMOKE_OK:` and `OPENGRIDIRON_FOUNDATION_OK:` markers for the combined run. Linux and container runners have no
verified Godot editor; export templates remain unavailable. Do not describe the
Godot job as a hosted-CI gate until it has actually run on GitHub.

## Linux Verification (M0-07)

Environment: WSL2 `Linux 6.18.33.1-microsoft-standard-WSL2`, Ubuntu 26.04 LTS
(`resolute`), x86_64. The distribution has no system .NET SDK, no `pwsh` and no
system ICU; `sudo` required an interactive password, so everything was installed
under the user's home directory without changing the system:

- .NET SDK `10.0.103` via `dotnet-install.sh` into `~/.dotnet`.
- `libicu78` `.deb` extracted with `dpkg-deb -x` and exposed with
  `LD_LIBRARY_PATH` (the SDK aborts without ICU).
- PowerShell `7.7.0` Linux tarball extracted into `~/pwsh`.
- Commands run from the Windows-mounted checkout at `/mnt/c/...`:

```bash
export PATH=$HOME/.dotnet:$PATH LD_LIBRARY_PATH=$HOME/icu/usr/lib/x86_64-linux-gnu
dotnet restore OpenGridiron.sln --locked-mode --force
pwsh ./scripts/test.ps1 -Configuration Release -NoRestore -SkipGodotSmoke -ResultsDirectory TestResults
pwsh ./scripts/verify-architecture.ps1
pwsh ./scripts/check-licenses.ps1
dotnet format OpenGridiron.sln --verify-no-changes --no-restore
```

Results from the M0-07 run at that time (the integrated suite later grew to 168
tests): locked restore succeeded for all five projects; the Release solution
build reported 0 warnings and 0 errors; xUnit reported 105 passed, 0 failed; the
CLI printed `OPENGRIDIRON_CLI_SMOKE_OK:`; the architecture gate reported 35
checks and 0 failures; the license gate reported 9 checks and 0 failures; and
formatting verification exited 0. The Godot smoke was **not** run on Linux
because no Linux Godot editor is installed.

This is a local Linux result, not hosted-CI evidence. The WSL setup is useful for
reproducing the Linux job but is not the exact `ubuntu-latest` image; the hosted
matrix has not been executed.

## Architecture Gate and Negative Proof (M0-07)

`scripts/verify-architecture.ps1` checks the approved consumer → dependency graph
from `docs/architecture.md`, the pinned Godot SDK on the client, absence of
Godot/GPL-client references in core project files, absence of package
dependencies in Contracts, exact solution membership and stray project files.
`dotnet test --filter FullyQualifiedName~ArchitectureBoundaryTests` adds the
semantic checks over compiled assemblies.

Deliberate negative proof (2026-11-26, Windows):

1. Added `<ProjectReference Include="..\OpenGridiron.Client\OpenGridiron.Client.csproj" />`
   to `src/OpenGridiron.Cli/OpenGridiron.Cli.csproj`.
2. `scripts/verify-architecture.ps1` exited 1 with 36 checks and 2 failures:
   the CLI reference set was wrong and the project file contained a GPL client
   reference.
3. `dotnet test ... --filter FullyQualifiedName~ArchitectureBoundaryTests` failed
   2 of 7 cases (`SolutionProjectReferences_FollowApprovedDirection` and
   `CoreProjectFiles_DoNotReferenceGodotOrGplClient`).
4. Reverted the edge; the gate returned 35 checks / 0 failures and the
   architecture tests returned 7 passed / 0 failed.

A `Simulation → Client` edge was also tried and made NuGet fail restore with
`MSB4006` (circular dependency), which is an additional guard but not a clean
test-level proof; the `Cli → Client` edge was used for the recorded evidence.

## Windows Verification (M0-07)

Historical M0-07 evidence, before the CLI, content and practice-client slices
were integrated:

- Full `scripts/test.ps1` Debug run with the downloaded Godot 4.7.2 archive:
  105 tests passed, CLI marker printed, Godot marker printed.
- `scripts/test.ps1 -Configuration Release -NoRestore -SkipGodotSmoke` after
  `dotnet restore --locked-mode`: 105 tests passed, 0 warnings, CLI marker
  printed.
- `scripts/verify-architecture.ps1`: 35 checks, 0 failures.
- `scripts/check-licenses.ps1`: 9 checks, 0 failures.
- `dotnet format OpenGridiron.sln --verify-no-changes --no-restore`: exit 0.
- `actionlint 1.7.12` on `.github/workflows/ci.yml` and
  `.github/workflows/benchmarks.yml`: exit 0.

## Review capture (M7 GF-01)

One command records the AI-vs-AI review through Godot Movie Maker at 1280×720 and 30 fps with audio, then builds a
24-tile frame sheet. It needs a GPU window, so it does not run headless. Local authoring tooling only: it is not part
of CI or release builds.

```powershell
.\scripts\capture-review.ps1                      # 7200 frames = 4 minutes -> TestResults/review-capture/
.\scripts\capture-review.ps1 -Frames 1350         # 45-second smoke run
.\scripts\capture-review.ps1 -OutDir D:\captures\after-gf02 -NoSheet
```

Outputs in the output directory: `review.avi` (MJPEG video plus PCM audio), `review.sheet.png`, and
`capture-log.txt`. The sheet comes from `scripts/review-frame-sheet.ps1`, which uses `ffmpeg` from `PATH` or the
WinGet package folder (`winget install Gyan.FFmpeg`) and also prints the mean and max audio level; without ffmpeg,
pass `-NoSheet` and keep the `.avi`.

The fixture is fixed in `ReviewFinalCapture.cs`: Harbor Sentinels (home) vs Cascadia Timber, both AI, seed 42, 300 s
quarters, default gameplay feel. Godot's `--fixed-fps 30` gives every frame the same delta, so the production
controller loop produces the same play sequence on every run. `capture-log.txt` records the final snapshot, the box
score, every result cue and a SHA-256 over them; two runs on the same build must print the same `sha256=`. Its
`look` lines record the live renderer, anti-aliasing and the effective `WorldEnvironment` (tonemap, SSAO, SSIL, glow,
colour adjustment) and the vignette, which shows whether the M7 grade is active in the capture.

For close-up animation review, `-- --animation-review` runs one athlete through every presentation action with a
fixed camera per beat and prints each beat's movie frame (see
[M7 animation polish](milestones/M7-animation-polish.md#2026-12-01-quality-pass)).

Equivalent manual command (the window flags precede `--`, the review flags follow it):

```powershell
& "C:\Program Files\Godot 4\Godot_v4.7.2-stable_mono_win64_console.exe" --path src/OpenGridiron.Client `
    --write-movie out/review.avi --fixed-fps 30 --resolution 1280x720 -- --review-movie out --review-frames 7200
```
