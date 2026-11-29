# M7 broadcast graphics

This pass moves the exhibition presentation toward a photographic night broadcast. The target is the
look of a modern televised game under lights; it does not copy any game's art, layout, branding or
interface. Everything is generated in code or reuses the project's own athlete, and it is presentation
only: no node here reads or writes simulation state, and every random layout uses its own fixed seed.

## What changed

- **Lighting and grade** (`StadiumPresentation.cs`): AgX tonemap, a high soft-penumbra key light with
  three fills, SSAO, half-resolution SSIL, a sky that lights reflections only, light haze. See the
  [design system](../ui-design-system.md#3d-presentation-stadium-pass) for details.
- **Turf and paint** (`StadiumShaders.cs`, `PracticeField.cs`): view-dependent mowing bands from blade
  lean, footprint-filtered grain, infill flecks, centre-field wear and lit paint. Painted yard numerals
  with direction arrows, team names in the end zones and a midfield disc.
- **Bowl** (`StadiumBowl.cs`): continuous swept seating tiers with radial aisles, about 40,000
  shader-drawn fans, animated LED boards with patterns only, lit suites and a roof canopy carrying the
  floodlights.
- **Sidelines** (`SidelineTeams.cs`): 30 reserves per team and benches. The athlete is baked once per
  team from its Idle clip, with generated distance LODs, and drawn instanced with contact shadows.
- **Review capture** (`MainMenuRouter.GraphicsReview.cs`): `--graphics-review <dir>` saves a fixed set of
  shots with the HUD and name tags hidden. It also prints the static-frame time for the gameplay and
  close-up shots.

Field node names, positions, sizes and counts checked by `PracticeChecks` and `ExhibitionChecks` are
unchanged.

## Measurements

These are frame times on a static frame with vsync off, at 1920×1080 with 4× MSAA and SMAA. Hardware is
an Apple M5 (Metal 4). The before and after builds ran alternately, two runs each, from
`--graphics-review`.

| Shot | Before (604d2a0) | After |
|---|---:|---:|
| Gameplay camera, live play | 7.6–8.1 ms | 12.3–13.0 ms |
| Sideline close-up | 7.0–7.4 ms | 11.0–11.7 ms |

Measured costs of individual features within the gameplay frame:

| Feature | Cost |
|---|---:|
| SSIL, before switching to low quality at half resolution | 2.6 ms |
| Turf shader, before skipping faded octaves and moving relief to derivatives | 1.7 ms |
| Soft key-light shadows | about 1 ms |
| Crowd | about 0.7 ms |
| Sideline reserves with LODs, no shadow casting; 1.8 ms before LODs | about 0.9 ms |

The machine warms over repeated runs, so absolute times drift by about 1 ms. The before/after deltas
were measured back to back. Lower-end hardware and Windows/D3D12 were not measured.

## Reproduce

```powershell
$ogGodot = 'C:/Program Files/Godot 4/Godot_v4.7.2-stable_mono_win64_console.exe'
dotnet build src/OpenGridiron.Client
& $ogGodot --path src/OpenGridiron.Client --resolution 1920x1080 --disable-vsync -- --graphics-review captures/graphics
& $ogGodot --headless --path src/OpenGridiron.Client -- --exhibition-check
```

The capture prints `OPENGRIDIRON_GRAPHICS_REVIEW_OK` and `OPENGRIDIRON_GRAPHICS_FRAME_MS` lines. It needs a
rendering display; headless runs skip the sideline bake.

## Limitations

- Fans are flat, shader-drawn figures. They read well from broadcast and gameplay distances but look
  like cut-outs in tight close-ups.
- Sideline reserves hold one of two static idle poses.
- No depth of field, motion blur, video board, weather or day games.
- The on-field player models and uniforms are unchanged apart from the existing material polish.
- There is no graphics quality setting yet; SSIL, soft shadows and the sideline are always on.
