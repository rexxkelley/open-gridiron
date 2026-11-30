# M1 movement and presentation contract

M1 starts at the reviewed M0-09 integration tip, 4b6d209. The owner's M1 request authorizes this milestone's contract work. Existing roadmap IDs remain canonical.

| Requested package | Roadmap mapping and ownership | Exit evidence |
|---|---|---|
| M1-01 specification | Cross-cutting contract gate. Lead owns this specification and Commands, Players and Configuration in Contracts. | Implementation handoffs use the same tick, axis, motion and rig conventions. |
| M1-02 authority | Roadmap M1-02. Lead owns Simulation Kernel and Content composition, and CLI replay/scenario adapters. | Bounded deterministic motion, versioned checkpoints and both backends replay. |
| M1-03 field | Roadmap M1-01. Field owner owns Contracts/FieldCoordinates.cs and new field tests. | Reference dimensions, markings, yards, region and bounds assertions. |
| M1-04 character | Roadmap M1-04A. Artist owns assets/source/m1, assets/export/m1 and provenance. | Source, export and original rig with meter scale, ground origin and poses. |
| M1-05 animation | Roadmap M1-04A. Same artist operates Blender sequentially using the frozen rig. | In-place named clips, export and visible angle checks. |
| M1-06 controls/presentation | Roadmap M1-03, M1-03B and M1-04B. Client owner owns Godot project and staging into its project tree. | Motion input works through authority with paced snapshots, animation, camera and fallback. |
| M1-07 tests | Roadmap M1-05. Test owner owns new tests under tests/OpenGridiron.Tests/Locomotion. | Independent movement scenarios and timings with allocations. |
| M1-08 integration | Roadmap M1-06. Lead integrates, runs cross-host checks and records evidence. Independent reviewer gets read-only diff and commands. | No unresolved critical/high finding; founder evaluates keyboard and hardware pad. |

## Authoritative intent and state

The existing command is refreshed each fixed tick. Two field-relative finite axes are clamped at ingress and radially capped by the integrator. Magnitude 0 is neutral and 1 is full stick; the unit direction is independent of magnitude. A compatible optional bool KeepFacing retains the previous authoritative heading (strafe/backpedal). Facing-relative user input can be rotated by heading in the adapter and submitted on the same field axes. Sprint is held; it requests the sprint cap only for forward travel. Commands are not positions or authoritative velocity.

Preserve the M0 backend, rules ID, tests and checkpoint bytes. The new backend is MatchRunner.LocomotionBackendId with wire value m1-locomotion-v1. The existing runner selects by replay metadata. It retains fixed tick order, ownership, immutable snapshots and replay. The optional KeepFacing field defaults to false. New configuration PracticeRunoffMeters defaults to zero for old data and is set to 5 in the default Simulation practice setup. The compatibility path keeps old recording field names and only emits extensions when required. M1 stores height, traction and runoff in its own checkpoint version. No persistent gait or stamina state is required for these short drills. Validate M1 starts at ground level, inside practice bounds, with finite speed within the sprint cap.

Use grounded planar semi-implicit Euler. Compute facing step toward desired direction at the configured angular rate, reduced by measured speed. Build the target velocity from analog intensity and forward/lateral/reverse caps relative to the resulting heading. Limit velocity change by acceleration and braking budgets in m/s², with lateral change limited by traction and speed-dependent agility. A cut over 90° first brakes along current travel, then accelerates into the new direction. Apply the new velocity for one fixed step. At practice bounds remove outward velocity along the clamped axis and preserve the tangential component. Mass and height describe the athlete; supplied acceleration and braking already express performance per unit mass. Ground traction is a dimensionless capability. Endurance is deferred, so sustained sprint is permitted. A coherent fixed set of tuning constants defines the versioned Simulation profile. Changes affecting playback require a new backend identity.

### Implemented tuning and numerical limits

- Full-stick speed is the running cap times a piecewise-linear facing factor. Pure lateral is 63% and pure reverse is 48%. Sprint may substitute the sprint cap when the intent is within about 37° of facing (dot product at least 0.8).
- Carving authority falls with speed. Heading rate falls linearly from the full turn rate at rest to 50% at sprint speed. Lateral grip falls from the athlete's braking traction times agility at rest to 55% of it at sprint speed. Agility is the turn rate over 7 rad/s, capped at 1.25.
- A plant engages as the stick swings off travel: none within about 6°, full by about 30° (smoothstep on the cosine between 0.995 and 0.87). A planted cleat grips with braking traction × (1 + 1.3 × agility) and swings the hips at 80% of the turn rate. Each tick resolves velocity in the frame of the new direction: grip cancels the velocity carried off that line, and the legs drive along it at the acceleration budget plus 25% of the cancelled momentum. Slowing along the line and cancelling drift share one friction ellipse. `LocomotionProfiles.MaximumPlantAcceleration` publishes the resulting per-athlete bound for presentation and tests.
- Releasing the stick is a controlled straight-line stop at exactly the braking budget, not a plant. It brakes to zero without crossing it.
- A direction more than about 93° from travel (dot product below −0.05) brakes straight at the planted grip down to the 0.75 m/s pivot band. The few degrees beyond 90° keep near-perpendicular input stable. The 0.00001 m/s threshold protects normalization near zero. A final sprint-cap projection catches overshoot. Hardened initial speed, acceleration and braking ranges are 0.1–30 m/s and 0.1–40 m/s² respectively, with turning 0.1–30 rad/s. Height range is 1–2.5 m and traction range is 0.2–2.
- Measured feel at 60 Hz (`LocomotionFeelTests`): the reference running back completes a 90° cut from 8 m/s in 0.37 s with 1.4 m of drift and is back to 90% of entry speed after 0.70 s; a 45° cut from full sprint takes 0.37 s and keeps 94% of its speed; a reversal from full sprint takes 0.52 s with a 1.7 m overshoot; a release from full sprint stops in 0.98 s and 4.3 m. The previous carving-only model took 2.38 s and 9.5 m of drift for the same 90° cut.
- The integrator uses float positions and planar velocities, double heading and a fixed step, typically 1/60 second. Bounds are rounded inward to a representable pose and M1 limits a practice half extent to 1,024 m to preserve float position resolution. Boundary clipping can remove normal momentum in one tick. Within the practice area, sprint cancellation and target changes respect the same velocity budget.

| Fictional athlete | Height (m) | Mass (kg) | Run / sprint (m/s) | Accel / brake (m/s²) | Turn (rad/s) | Traction |
|---|---:|---:|---:|---:|---:|---:|
| Wide receiver | 1.86 | 86 | 6.8 / 9.5 | 6.2 / 7.5 | 7.2 | 1.00 |
| Running back | 1.78 | 96 | 6.5 / 9.0 | 7.0 / 8.5 | 8.2 | 1.08 |
| Quarterback | 1.91 | 101 | 6.0 / 8.1 | 5.4 / 6.8 | 6.7 | 1.00 |
| Linebacker | 1.88 | 111 | 6.2 / 8.4 | 5.9 / 7.5 | 7.1 | 1.04 |
| Offensive lineman | 1.96 | 145 | 4.8 / 6.4 | 4.0 / 5.8 | 4.8 | 0.94 |

The five profiles are tuning values for this drill. Authored v1 rosters still resolve their own available capability values and receive the v1-compatible scale and traction defaults of 1.85 m and 1.0. The same integrator serves all five football positions.

The player snapshot remains position (m), velocity (m/s) and facing angle (rad). Presentation independently classifies idle, walk, jog, run, sprint, strafe, backpedal, brake and cuts from committed heading, velocity and changes across ticks. Animation gait changes use actual speed and safe crossfades. Keep recent committed poses and interpolate position and shortest-path yaw with one-tick render delay. Reset interpolation on reset and snap to the committed pose when paused. Camera and visual state never reach back into the authority.

## Field and asset handoff

Use ADR-019 axes. Godot world mapping is (x,z,-y); model yaw is heading + pi/2. Blender 1 unit = 1 m, local -Y forward, +Z up, +X left; GLB/Godot local +Z forward, +Y up, +X left. Player origin and Root stay at ground under pelvis. One skin, use M0 Root/Pelvis/Chest/Head and UpperArm/Forearm/Thigh/Shin/Foot with .L/.R suffixes and the M0 named sockets. Additional bones may be added for deformation without renaming these. Pose curves move the deform bones and pelvis, with no ground-root displacement. Runtime resource is staged from content/assets/export/m1/player.glb into res://assets/m1/player.glb. Suggested material names Jersey and Helmet for team tint.

| Clip | Loop | Nominal m/s |
|---|---|---:|
| Idle | Yes | 0 |
| Walk | Yes | 1.6 |
| Jog | Yes | 3.4 |
| Run | Yes | 5.8 |
| Sprint | Yes | 8.5 |
| StrafeLeft / StrafeRight | Yes | 3 |
| Backpedal | Yes | 2.7 |
| Brake | No | 4 |
| CutLeft / CutRight | No | 4.5 |

Prioritize Idle, Walk, Jog, Sprint and Brake. Record actual contact phases and any changed nominal speed before integration. Blend and scale playback in the client from committed motion. Foot IK can wait for witnessed gait quality.

Field math consumes FieldDimensions. The field of play is between goal lines, the end zones continue to the end lines, and the configurable practice runoff surrounds them. Use NFL Football Operations Rule 1 for reference geometry, including the inbound edge of the hash mark 70 ft 9 in from the sideline and 2 ft length. [2026 NFL rulebook](https://operations.nfl.com/rules-officiating/2026-nfl-rulebook).
