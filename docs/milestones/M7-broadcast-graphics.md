# M7 broadcast graphics

This pass moves the exhibition presentation toward a photographic night broadcast. The target is the
look of a modern televised game under lights; it does not copy any game's art, layout, branding or
interface. Everything is generated in code or reuses the project's own athlete and fictional team
emblems. It is presentation only: no node here writes simulation state (the video boards read committed
snapshots and events), and every random layout uses its own fixed seed.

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

## Second pass

- **Team art** (`TeamArt.cs`): helmet emblems on both sides of every on-field helmet, as decals on the head
  bone. A painted team emblem at midfield. Both come from the existing fictional team logos.
- **Field boundary** (`PracticeField.cs`): six-foot white border, yellow coaching-box lines and orange
  pylons. Reserves and benches moved back behind them.
- **Jersey collar** (`content/assets/source/m1/build.py`): the collar trim is now an even band around the
  neck opening. A plane cut also caught the shoulder tops, which showed as a ragged grey yoke in every
  close-up. The M1, M2 and M3 assets were rebuilt; their animation data is unchanged (largest value
  difference 6e-7).
- **Video boards** (`VideoBoards.cs`): end-zone boards with emblems, score, timeouts, possession, period,
  clock and down and distance. A touchdown, field goal or safety plays a celebration on the boards and a
  cheer from that team's fans, using a per-fan allegiance.
- **Lens** (`StadiumPresentation.cs`, `StadiumBowl.cs`, `StadiumShaders.cs`): floodlight halos, a far depth
  of field on the stands, a gentle vignette, and a faint fixed tone per mowing band.

The review capture adds `08_helmet_emblem`, `09_video_board` and `10_score_celebration`.

## Measurements

### First pass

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

### Second pass

Same setup, alternating runs against the first pass (0645e60):

| Shot | First pass | Second pass |
|---|---:|---:|
| Gameplay camera, live play | 11.2–12.1 ms | 12.8–13.5 ms |
| Sideline close-up | 10.4–11.1 ms | 12.0–12.6 ms |

Within one run, switching each feature off in turn:

| Feature | Cost |
|---|---:|
| Far depth of field (low bokeh quality measured the same) | about 1.0 ms |
| Vignette, 44 helmet decals, floodlight halos, video boards (each) | within the ±0.3 ms noise |

The boards cost almost nothing while static. Their screen re-renders about once a second while the game
clock runs, and every frame only during a celebration.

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
  like cut-outs in tight close-ups. Depth of field starts at 85 m, so it does not soften the nearer
  stands behind a close-up.
- Sideline reserves hold one of two static idle poses.
- No motion blur, replays on the boards, weather or day games.
- Helmet vent holes show the head inside, and the vent rim catches the key light.
- The on-field player models and uniforms are unchanged apart from the existing material polish.
- There is no graphics quality setting yet; SSIL, soft shadows, depth of field and the sideline are always
  on.
