# M5 gameplay quality pass

`M5-QA` branches from the integrated M0–M5 commit `19b9352`. It covers the 11v11 practice authority, playbook fixtures, Godot presentation and regression tests. It uses the pinned .NET 10 and Godot 4.7.2 .NET toolchain and the original M1–M3 Blender assets.

## What changed

- The quarterback now leads the receiver's actual assignment and route cursor. Receivers reuse the M2 braking-aware route planner and can adjust to reachable passes. The check-release back has a bounded release window. Coverage uses committed receiver movement and nearby ball flight, and Cover 1 safeties retain their deep landmarks.
- The authority rules an ordinary pass dead at first ground contact or exit from the field. Tipped and dropped passes use an airborne continuation before the ground or boundary ends the rep. Offensive linemen are excluded from the catch contest and are rejected as named receivers. A catch transfers possession and starts a short run-after-catch window. The whistle freezes all committed poses and rejects later input.
- Protection and run blocking assign distinct opponents from visible geometry and preserve active engagements. The draw and sweep use different `Carry.ZoneCenter` landmarks in the existing playbook schema. The coordinates are relative to the line of scrimmage. A zero landmark retains the quarterback's aligned lateral lane.
- Manual input owns the quarterback's decisions. Tab selects a nearby defender and Space requests a tackle. After a completed pass the offensive controls follow the receiver. The client uses the existing command envelope and the authority checks controller identity, role and possession. `--auto-qb` selects the scripted practice mode.
- The default launch opens 11v11 with a follow camera, striped turf and shadows, readable team uniforms, a receiver marker and a compact selection panel. Film overlays remain available. Godot now plays the original throw and catch clips on committed preparation, release and catch events, uses line stances for the pre-snap formation, and settles gait at the whistle.

## Measured results

| 100 scripted reps, seed 7 | `19b9352` | M5-QA |
| --- | ---: | ---: |
| Throws | 60 | 60 |
| Offensive catches | 0 | 17 |
| Interceptions | 20 | 2 |
| Downs | 40 | 41 |
| Total ticks | 24,793 | 22,413 |

The seed-42 cohort also completed 100 reps, with 20 catches on 60 throws and one interception. In a separate seed-500 cohort, median pass-rep duration fell from 480 to 233 ticks and median run-rep duration rose from 79 to 151 ticks. The timings include the new live run after a catch. These samples describe the practice fixtures.

An isolated Release probe measured `AdvanceOneTick` after 45 warm-up reps, over the next 100 reps with tiered compilation disabled. On the quietest paired run, median cost was 47.4 → 50.4 µs and p95 was 60.1 → 64.2 µs. Timing varied with other local processes. The probe excluded scene rendering, match initialization, replay serialization and terminal-idle ticks.

## Verification

- `scripts/test-play.ps1` completed with `OPENGRIDIRON_PLAY_OK`. The Release build and 897 xUnit cases passed. The chained gates ran earlier milestone regressions, three-shell play replays, the 100-rep batch and both Godot 11v11 checks. Architecture and license gates also passed.
- Multiple rendered Godot launches exercised pre-snap selection, a manual dropback and release, an incomplete pass, a sprinting sweep, a defender switch, film view and a completed seed-43 slant from QB P1 to WR P3. The receiver took movement input after acquiring the ball. Screenshots and local diagnostic logs are under `TestResults/gameplay/`.
- An accelerated rendered Godot session completed 160 scripted reps and 36,137 committed ticks, just over ten minutes of practice time at 60 Hz. It took 81 seconds of wall time and reached the configured tick target without a stall.
- Blender 5.3 rendered the original source poses for a line engagement, a contest and a tackle wrap. The line engagement has visible hand and helmet overlap when the actors are close. Godot pairs existing clips at their event markers and retains the capsule fallback.

## Compatibility and follow-up

The 11v11 backend is `m4-play-v2`. Record fresh exact-play tapes for the revised behavior. Contract shapes and package dependencies are unchanged. The older standalone movement, passing and contact drills still run through their milestone checks.

The practice passing rate remains low and takes further calibration. Airborne tips cannot be caught a second time in this pass. Contact still uses simplified discs and independent actor clips, so hands can miss, pads can intersect, and feet can slide on cuts. The rendered keyboard playback does not cover physical gamepads or the ten-minute manual acceptance session. The next M5 ticket should tune passing across the existing coverage matrix and improve foot planting and paired tackle alignment against committed contact poses.
