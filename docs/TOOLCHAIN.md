# OpenGridiron Verified Toolchain (M0-01)

Last verified: 2026-11-25 on Windows 11 (`win-x64`, OS Version `10.0.26200`).

## Pinned Baseline

| Component | Verified Version | Pin Location | Notes |
|---|---|---|---|
| .NET SDK | `10.0.103` (LTS) | `global.json` (`rollForward: latestFeature`) | Also installed locally: `8.0.418`, `9.0.317`. Target framework is `net10.0`. |
| Godot 4 .NET | `4.7.2.stable.mono.official.ed1daf0bf` | `src/OpenGridiron.Client/OpenGridiron.Client.csproj` (`Godot.NET.Sdk/4.7.2`) | Installed at `C:\Program Files\Godot 4\Godot_v4.7.2-stable_mono_win64.exe` (not on `PATH`). |
| Godot Renderer | `Forward Plus` (`d3d12` on Windows) | `src/OpenGridiron.Client/project.godot` | Provisional; founder approval pending per `MASTER_PLAN.md`. |
| Git | `2.53.0.windows.1` | — | Available on `PATH`. |
| Blender | `5.3.0` (`blender-v5.3-release`) | — | Installed at `%LOCALAPPDATA%\Programs\Blender 5.3\blender.exe`. Not required for M0-01 builds. |

## Environment Limitations Observed

1. **Godot not on `PATH`**: Scripts accept `-GodotExe` or `OPENGRIDIRON_GODOT_EXE`, and auto-detect common Windows install paths (including `C:\Program Files\Godot 4\Godot_v4.7.2-stable_mono_win64_console.exe`).
2. **Godot Export Templates not installed**: `%APPDATA%\Godot\export_templates` was not present during M0-01 verification. Desktop binary exports cannot be tested until 4.7.2 .NET export templates are installed.
3. **Blender MCP not exposed in this session**: Only the `t3-code` MCP server was exposed to the bootstrap session. Blender MCP capability verification is deferred to `M0-A` in a session with Blender MCP connected.
4. **Linux / macOS CI not yet run**: Only local Windows verification was executed in M0-01. Cross-platform CI matrix is owned by `M0-07`.

## Build and Verification Commands

```powershell
# Build entire solution (Contracts, Simulation, CLI, Client, Tests)
.\scripts\build.ps1

# Run unit/architecture tests, CLI smoke check, and Godot headless smoke launch
.\scripts\test.ps1
```

Direct `dotnet` commands:

```powershell
dotnet build OpenGridiron.sln --configuration Debug
dotnet test tests/OpenGridiron.Tests/OpenGridiron.Tests.csproj --configuration Debug
dotnet run --project src/OpenGridiron.Cli -- --smoke
```

Direct Godot headless smoke launch (after building):

```powershell
& "C:\Program Files\Godot 4\Godot_v4.7.2-stable_mono_win64_console.exe" --headless --path src/OpenGridiron.Client -- --smoke-exit
```
