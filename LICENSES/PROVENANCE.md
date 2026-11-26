# Asset and Package Provenance Log

Every external or generated asset, package, and dataset must be recorded here per `AGENTS.md` and `docs/ASSET_PIPELINE.md`.

## Repository Assets

| Asset ID | Path | Source / Author | License | Status / Notes |
|---|---|---|---|---|
| `bootstrap.godot.icon` | `src/OpenGridiron.Client/icon.svg` | Godot Engine default project template icon | MIT (Godot Engine) | Placeholder from initial Godot project creation; replace with original CC-BY-4.0 icon before public release. |

## NuGet Dependencies (Pinned in `Directory.Packages.props` and `OpenGridiron.Client.csproj`)

| Package | Version | Scope | License | Purpose |
|---|---|---|---|---|
| `Godot.NET.Sdk` | `4.7.2` | `OpenGridiron.Client` only | MIT | Godot 4.7.2 C# MSBuild SDK (brings `GodotSharp` 4.7.2, `Godot.SourceGenerators` 4.7.2, `GodotSharpEditor` 4.7.2 in Debug). |
| `Microsoft.NET.Test.Sdk` | `17.14.1` | `OpenGridiron.Tests` only | MIT | .NET test host and discovery. |
| `xunit` | `2.9.3` | `OpenGridiron.Tests` only | Apache-2.0 | Unit and architecture test framework. |
| `xunit.runner.visualstudio` | `2.8.2` | `OpenGridiron.Tests` only | Apache-2.0 | `dotnet test` adapter for xUnit. |
| `coverlet.collector` | `6.0.4` | `OpenGridiron.Tests` only | MIT | Code coverage collector for test runs. |
