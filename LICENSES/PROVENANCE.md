# Asset and Package Provenance Log

Every external or generated asset, package, and dataset must be recorded here per `AGENTS.md` and `docs/ASSET_PIPELINE.md`.

## Repository Assets

| Asset ID | Path | Source / Author | License | Status / Notes |
|---|---|---|---|---|
| `bootstrap.godot.icon` | `src/OpenGridiron.Client/icon.svg` | Godot Engine default project template icon | MIT (Godot Engine) | Placeholder from initial Godot project creation; replace with original CC-BY-4.0 icon before public release. |
| `m0a.calibration` | `content/assets/source/m0-a/m0-a.blend` (`calibration` collection), `content/assets/export/m0-a/calibration.glb` | OpenGridiron contributors, AI-assisted Blender Python authored for this project, 2026-11-25 | CC-BY-4.0 | Original Blender primitives, marker geometry and materials. No external inputs. Credit OpenGridiron contributors. Metric scale 1, local Blender −Y forward, +Z up, +X left, ground origin. |
| `m0a.player` | `content/assets/source/m0-a/m0-a.blend` (`player` collection), `content/assets/export/m0-a/player.glb` | OpenGridiron contributors, AI-assisted Blender Python authored for this project, 2026-11-25 | CC-BY-4.0 | Original primitive meshes, materials, `CalibrationHumanoid` rig and two-second `Idle`. No external inputs. Credit OpenGridiron contributors. Same scale and axes as `m0a.calibration`, with origin below pelvis. |
| `m1.practice-player` | `content/assets/source/m1/player.blend`, `content/assets/export/m1/player.glb` | OpenGridiron contributors, AI-assisted Blender Python authored for this project, 2026-11-26 | CC-BY-4.0 | Original geometry, geometric numerals, materials, `PracticeHumanoid` rig and eleven authored clips. No imported models, fonts, textures, motion capture or team marks. Credit OpenGridiron contributors. Blender 5.3.0, glTF I/O 5.3.43. One meter per unit, Blender −Y forward, +Z up, +X left, ground origin. M7 motion revision at 60 FPS and shared model rebuild with a project-authored procedural textile normal map. See [rig and clip metadata](../docs/milestones/M1-character.md). |
| `m2.passing-assets` | `content/assets/source/m2/football.blend`, `content/assets/source/m2/player-actions.blend`, `content/assets/export/m2/football.glb`, `content/assets/export/m2/player-actions.glb` | OpenGridiron contributors, AI-assisted Blender Python authored for this project, 2026-11-26 | CC-BY-4.0 | Original prolate football with geometric panels, seams, laces, lace bed and four stripe bands, plus eight original in-place gameplay actions appended to the unchanged M1 `PracticeHumanoid` rig. No imported models, fonts, textures, motion capture, audio or team marks. Credit OpenGridiron contributors. Blender 5.3.0, glTF I/O 5.3.43. Football origin at its centre with GLB +Z long axis; actions at 30 FPS with a stationary ground root. M7 uses the shared project-owned player model and its embedded textile normal map. See [M2 asset notes](../docs/milestones/M2-assets.md). |

## NuGet Dependencies (Pinned in `Directory.Packages.props` and `OpenGridiron.Client.csproj`)

| Package | Version | Scope | License | Purpose |
|---|---|---|---|---|
| `Godot.NET.Sdk` | `4.7.2` | `OpenGridiron.Client` only | MIT | Godot 4.7.2 C# MSBuild SDK (brings `GodotSharp` 4.7.2, `Godot.SourceGenerators` 4.7.2, `GodotSharpEditor` 4.7.2 in Debug). |
| `Microsoft.NET.Test.Sdk` | `17.14.1` | `OpenGridiron.Tests` only | MIT | .NET test host and discovery. |
| `xunit` | `2.9.3` | `OpenGridiron.Tests` only | Apache-2.0 | Unit and architecture test framework. |
| `xunit.runner.visualstudio` | `2.8.2` | `OpenGridiron.Tests` only | Apache-2.0 | `dotnet test` adapter for xUnit. |
| `coverlet.collector` | `6.0.4` | `OpenGridiron.Tests` only | MIT | Code coverage collector for test runs. |
| `m3.player-contact` | `content/assets/source/m3/player-contact.blend`, `content/assets/export/m3/player-contact.glb` | OpenGridiron contributors, AI-assisted Blender Python authored for this project, 2026-11-26 | CC-BY-4.0 | Original seventeen in-place contact actions appended to the unchanged M1 `PracticeHumanoid` rig. No imported models, fonts, textures, motion capture, audio or team marks. Credit OpenGridiron contributors. Blender 5.3.0 build 02f0899d78e3, glTF I/O 5.3.43. 60 FPS, stationary ground root, 1.914 m reference rest height. Includes the M7 motion revision, sustained bull-rush loop and revised dive tackle impact pose. The shared M7 player model includes its embedded textile normal map. See [M3 asset notes](../docs/milestones/M3-assets.md). |
| `m6.team-logos` | `content/assets/export/logos/ironworks-forge.svg`, `cascadia-timber.svg`, `sunbelt-zephyrs.svg`, `harbor-sentinels.svg` | OpenGridiron contributors, original SVG geometry authored for this project, 2026-11-26 | CC-BY-4.0 | Original 256×256 fictional team shield emblems. No NFL/NCAA marks or external artwork. See [teams README](../content/base/teams/README.md). |
