# M5 Gameplay Feel & UX Pass

## Summary

This pass upgrades OpenGridiron's 11v11 interactive practice experience on top of the authoritative M0–M5 simulation without weakening license boundaries, deterministic 60 Hz execution, or replay parity.

### Key Gameplay & Presentation Improvements

1. **Movement & Input Responsiveness**
   - Added validated `GameplayFeelConfig` (defaults, Godot `[Export]` overrides, and `--feel-config <path>` JSON loading) governing deadzone (`0.14`), stick response curve (`1.45`), sprint trigger threshold (`0.40`), pass hold windows, input buffer ticks (`9` ticks / 150 ms), camera framing/smoothing/shake, audio/haptics, and HUD toggles.
   - Sampled movement and pass-lead vectors from `_unshakenCameraBasis` so impact camera shake never perturbs player steering.
   - Preserved pose interpolation across pause/resume and froze camera smoothing while paused (updating explicitly on single-step commits and camera switches).
2. **Quarterback, Carrier & Defensive Controls**
   - **Direct `1–5` icon passing** + `Auto` tap/hold pass styles (`Lob` ≤ 9 ticks, `Touch` 10–21 ticks, `Bullet` > 21 ticks) alongside explicit style cycling (`F` / `LB`).
   - **Directional pass lead (`I/J/K/L` / right stick)** mapped into authoritative `BallIntent.PlacementMeters`.
   - **QB pocket & scramble feel**: automatic `KeepFacing` downfield while behind the line of scrimmage on pass plays; sprint or crossing the LOS latches scramble mode cleanly.
   - **Run & handoff feel**: automatic mesh handoff on `shotgun-inside-zone` / `shotgun-outside-zone` (hold Sprint to keep) plus buffered manual handoff (`Space`/`A`), instant RB/YAC ball-carrier takeover, and held `ProtectBall` (`X`/`RB`).
   - **Playable Defense vs Active AI QB**: `PlayDrill` binds all defenders to `ControllerId(2)` regardless of `ScriptedQuarterback`. Toggling Defense (`O`/`F2`) or switching defenders (`Tab`/`DpadUp`) activates the opposing scripted AI QB in pre-snap so human defenders play against live passes and runs while context-sensitive `Space`/`A` submits `Shed` when engaged, `Recover` when loose, or `Tackle` when open.
3. **Contact Feel, Animation Polish & Visual Feedback**
   - Fixed the `BullRush` infinite one-shot animation lock in `ContactActor`, clamped `PrepareThrow` speed scale, added early-exit one-shot recovery, added a bounded `0.28 s` hold for `PlayHandoffTuck()`, and added frame-rate `AdvanceTransitions(delta)` so `TackleFall`/`SackFall` cleanly settle into `Grounded` after whistle.
   - Shared cached rig `PackedScene` and borrowed `AnimationLibrary` across all 22 actors (44 donor loads reduced to 2).
   - Added `PlayRoutePreview` pre-snap turf route ribbons/arrowheads (sky blue pass routes, gold selected route, amber run lanes & mesh handoff arrow), overhead `1–5` receiver badges, glowing controlled-player ground ring + directional facing chevron + defensive tackle-range color cue, ball ground shadow + airborne landing reticle, broadcast scorebug HUD, centered color-coded outcome banner with committed signed yardage (`TURNOVER` prioritized over `CATCH` on defensive fumble recovery), and a non-occluding top-right pre-snap selection panel.
4. **Context-Aware 11v11 Camera**
   - Wider pre-snap framing exposing all wideouts and deep safeties.
   - Smooth ball-in-flight midpoint blend avoiding abrupt sideline whip-pans.
   - Velocity-led YAC follow and Defense camera framing both the controlled defender and the opposing QB/ball carrier simultaneously.
   - Micro-shake on tackles, sacks, fumbles, and pass breakups (disabled while paused).
5. **Original Procedural Audio & Gamepad Haptics**
   - Added `PlayAudio` synthesizing 17 deterministic 22,050 Hz 16-bit mono PCM `AudioStreamWav` cues (snap, velocity-pitched throws, catch, interception, drop, pass breakup, block engage/shed, tackle, broken tackle, fumble, handoff, referee whistle, turf footsteps, UI clicks) plus `Input.StartJoyVibration` haptics. Zero external audio assets; headless-safe; single gain path; `M` mute toggle.
6. **Practice Flow & Performance**
   - Default interactive session pools include all 8 offenses (`shotgun-slants`, `shotgun-verticals`, `shotgun-levels`, `shotgun-mesh`, `shotgun-qb-draw`, `shotgun-qb-sweep`, `shotgun-inside-zone`, `shotgun-outside-zone`) and all 5 defenses (`cover1`, `cover2`, `cover3`, `cover1-blitz`, `cover3-blitz`).
   - Added `Enter`/`A` quick-advance from Result and `Backspace` exact same-play replay.
   - Moved contact/motion updates to commit-only cadence, preallocated roster lookup arrays, and dirty-checked HUD/focus/banner strings to eliminate per-frame managed allocations on unchanged frames.
   - Regenerated stale NuGet `packages.lock.json` files so `OpenGridiron.Cli` and `OpenGridiron.Tests` declare zero `GodotSharp` or `OpenGridiron.Client` dependencies and pass `dotnet restore --locked-mode`.

## Control Reference

| Context | Keyboard | Gamepad | Action |
| :--- | :--- | :--- | :--- |
| **Pre-Snap** | `Enter` | `A` | Snap ball |
| | `[` / `]` | D-pad Left / Right | Cycle offense (8 plays) |
| | `Shift+[` / `Shift+]` | `LB` / `RB` | Cycle defense (5 calls) |
| | `1`–`5`, `Q` / `E` | `Y` / D-pad | Select primary target |
| | `O` / `F2` | `Back` + `Tab` / `O` | Toggle Offense / Defense (activates AI QB on Defense) |
| **Offense (QB)** | `WASD` / Arrows | Left Stick | Pocket movement (`KeepFacing` behind LOS) |
| | `Shift` | `RT` | Sprint / latch scramble |
| | `1`–`5` or `Space` | `A` / Face | Throw (Auto: tap=Lob, medium=Touch, hold=Bullet; or manual handoff on Zone) |
| | `I/J/K/L` | Right Stick | Directional pass lead (`PlacementMeters`) |
| | `F` | `LB` | Cycle pass style (`Auto` / `Bullet` / `Touch` / `Lob`) |
| **Offense (Carrier)** | `WASD` + `Shift` | Left Stick + `RT` | Run & sprint |
| | `X` (hold) | `RB` (hold) | Protect ball (`CarryProtect`) |
| **Defense** | `WASD` + `Shift` | Left Stick + `RT` | Move & sprint |
| | `Space` / `Enter` | `A` | Context action: `Shed` (engaged) / `Recover` (loose) / `Tackle` (open) |
| | `Tab` | `Dpad Up` | Switch to best nearby defender (never kicks back to QB) |
| **Practice / Global** | `Enter` / `R` | `A` / `Back` | Quick advance / Next play |
| | `Backspace` | — | Replay exact same play & seed |
| | `C` / `V` / `B` | `X` / `Y` | Camera mode / Film overlay / Capsule fallback |
| | `P` / `.` | `Start` | Pause / Single-step while paused |
| | `M` | — | Mute / unmute audio |

## Measured Before vs. After Performance (Godot 4.7.2 Mono, D3D12 Forward+, 1280×720)

Measured using the identical screenshot-free 300-frame live Godot probe (`--play`, local AMD Radeon Graphics, VSync 60 Hz):

| Metric | Baseline (Before) | Post-Pass (After) | Notes |
| :--- | ---: | ---: | :--- |
| Startup to first frame | 399 ms | 435 ms (warm) / 621 ms (cold) | Includes upfront synthesis of 17 procedural PCM cues + shared rig/library cache |
| Mean frame time (300 frames) | 16.78 ms | 16.89–16.90 ms | Locked 60.0 FPS (VSync) |
| Median (p50) frame time | 16.75 ms | 16.73–16.75 ms | Steady 60 Hz pacing |
| p95 frame time | 17.19 ms | 17.15–17.30 ms | Consistent with baseline despite routes, badges, shadow, reticle & audio |
| p99 frame time | 21.87 ms | 22.09–22.20 ms | Includes live snap/transition spikes |
| Static memory | 105.0 MB | 106.0–106.1 MB | +1 MB for 17 synthesized PCM audio buffers + route/reticle meshes |
| Managed allocs on unchanged frames | Per-frame dicts/strings | 0 B verified (1,024-frame Track 3 probe) | Commit-only contact/motion updates + dirty-checked HUD/focus/banner |

## Verification Executed

- `dotnet restore OpenGridiron.sln --locked-mode`: succeeded cleanly; zero `GodotSharp` or `opengridiron.client` entries in `src/OpenGridiron.Cli/packages.lock.json` or `tests/OpenGridiron.Tests/packages.lock.json`.
- `./scripts/test-play.ps1`:
  - `OpenGridiron.sln` Release + `OpenGridiron.Client` Debug: `0 Warning(s), 0 Error(s)`.
  - xUnit suite: **1,011 / 1,011 passed** (including 9 new deterministic scenarios in `GameplayFeelTests.cs`, covering pass styles/placement, keep-facing vs sprint, handoff + RB protect-ball, engaged shed + defender switching, open-field tackle, replay parity, and live Defense vs active AI QB).
  - CLI 100-play practice soak: `PRACTICE_SESSION_OK plays=100 pass_plays=60 run_plays=40 throws=58 catches=42 interceptions=2 downs=52 fumbles=3 ticks=25635`.
  - Godot checks: `OPENGRIDIRON_PLAY_CHECK_OK`, `OPENGRIDIRON_PRACTICE_SESSION_OK plays=3 ended=3 selection=8`, `OPENGRIDIRON_MANUAL_INPUT_OK auto_pass_windows=5 explicit_pass=True defenders=2 auto_handoff=True replay=True quick_advance=True pause_continuity=True`, `OPENGRIDIRON_PLAY_OK`.
- Live rendered Godot 4.7.2 Mono visual inspection (1280×720 D3D12 Forward+) verified pre-snap route ribbons, non-occluding top-right selection panel, `1–5` receiver badges, QB pocket `KeepFacing`, ball ground shadow + gold landing reticle, YAC carrier takeover, centered emerald outcome banner, amber run lane + auto-handoff + `PROTECT` HUD, and live Defense vs AI QB camera framing.

## Known Limitations & Environment Notes

- **Blender MCP unavailable**: No Blender MCP server was connected in this session; all animation/rig/visual polish used existing verified M2/M3 `.glb` assets and procedural Godot meshes/materials without modifying `.blend` sources.
- **Gamepad hardware & live audio listening**: Gamepad vibration (`Input.StartJoyVibration`), analog stick curve feel, and synthesized audio mix balance were validated structurally and in live Godot runs, but require human physical controller and speaker/headphone playtesting to tune final taste preferences.
- **Mid-play Offense→Defense toggle**: Switching to Defense during **Pre-Snap** activates the opposing AI QB for the play. Switching mid-play from a manual-QB snap hands off defender control immediately, while the opposing AI QB takes over starting on the next play (preserving `ManualDefenseCanTakeAnAssignedPlayerWithoutAutomaticQuarterbackMovement`).

## Human Playtesting Checklist

1. **Pre-Snap Readability**: Launch `--play`, cycle all 8 offenses (`[`/`]`) and 5 defenses (`Shift+[`/`]`). Confirm route ribbons, run lanes, `1–5` badges, and all 22 players are clearly visible with zero HUD overlap.
2. **Passing Feel**: Snap (`Enter`), drop back (`S`/`A`) to verify QB keeps eyes downfield; test tap (`Lob`), medium hold (`Touch`), and long hold (`Bullet`) on keys `1–5` with `I/J/K/L` pass lead. Confirm smooth ball-flight camera blend and landing reticle readability.
3. **Run & YAC Takeover**: Select `shotgun-inside-zone` and `shotgun-outside-zone`; test auto handoff vs holding `Shift` (QB keep) vs tapping `Space` early (buffered manual handoff); hold `X` (`RB`) as RB/WR to feel `CarryProtect`.
4. **Defense vs AI QB**: Press `O` in pre-snap, snap (`Enter`), rush/cover against the live AI QB, press `Tab` to switch defenders, and press `Space` (`A`) to `Shed` when engaged or `Tackle` in open space. Confirm camera keeps both your defender and the QB/carrier framed.
5. **Audio, Haptics & Practice Flow**: Verify audio mix (snap, throw pitch scaling, catch, tackle, whistle, footsteps), test `M` mute toggle, test `Enter` quick advance and `Backspace` exact replay, and test `P`/`.` pause-step continuity.
