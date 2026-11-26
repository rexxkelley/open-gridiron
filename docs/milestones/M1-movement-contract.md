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
