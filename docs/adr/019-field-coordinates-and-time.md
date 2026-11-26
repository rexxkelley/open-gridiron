# ADR-019 · Field coordinates, units and time

**Status:** Proposed for founder review under M0-02. M0-A measures the Blender export and Godot import against this target.

## World coordinates

The simulation is right-handed. Longitudinal `+X` runs from the negative goal toward the positive goal. Lateral `+Y` is to the left of a player looking toward `+X` with their head up. `+Z` is up, and `+X × +Y = +Z`. The origin is the midpoint between goal lines and sidelines at ground elevation. The first drill assigns home toward `+X` and away toward `−X`. Team identity and world axes remain fixed when later rules switch ends. Use attack sign `d` of `+1` or `−1` for team-relative longitudinal and lateral offsets, mapping `(forward, left, up)` to `(d × forward, d × left, up)` before adding the anchor.

For symmetric dimensions `G` between goal lines, `D` for each end zone and `W` across the field, the field of play is between `x = −G/2` and `x = +G/2`. End lines are at `±(G/2 + D)` and sidelines at `y = ±W/2`. These are zero-width geometric planes. The geometric field including end zones spans the end lines and sidelines at `z = 0`. In-bounds ground points are strictly between the sidelines and end lines. Goal-line touch or crossing and body/ball contact with boundaries are adjudicated by rules in later milestones. Paint thickness and mesh bounds carry no rules meaning.

| Reference dimension | Football units | Meters |
|---|---:|---:|
| Goal line separation | 100 yd | 91.44 |
| Each end zone | 10 yd | 9.144 |
| Width | 160/3 yd | 48.768 |
| Goal lines | ±50 yd from center | ±45.72 |
| End lines | ±60 yd from center | ±54.864 |
| Sidelines | ±80/3 yd from center | ±24.384 |

Simulation uses meters, seconds, kilograms and radians, with vectors in m, m/s and m/s² as named by the owning type. Convert at the content or presentation boundary. Multiply by the factors in `FootballUnits` to obtain SI and divide by the same factors for display.

| Input unit | SI factor |
|---|---:|
| Yard | 0.9144 m |
| Foot | 0.3048 m |
| Inch | 0.0254 m |
| Avoirdupois pound | 0.45359237 kg |
| Mile per hour | 0.44704 m/s |
| Degree | π/180 rad |

Conversions retain numeric precision until the needed storage type or UI rounding. Reference field dimensions and time arithmetic use `double`; pose and velocity use `System.Numerics.Vector3` with single-precision components. Scoring and spots depend on authoritative positions and rule comparisons, independent of rounded UI yard labels.

## Godot and Blender

Points, velocities and directions map from simulation `(x, y, z)` to Godot world `(x, z, −y)` and back from Godot `(a, b, c)` to simulation `(a, −c, b)`. The origin is unchanged and the transform preserves handedness. Godot adapters convert the returned numeric tuple to engine vectors. Keep the world transform separate from the model's local orientation.

A Blender field scene uses the simulation world convention. In its local authoring space, a character instead faces Blender `−Y`, with `+Z` up and `+X` on the model's left. Export to glTF 2.0/GLB with meter scale and target mapping `(x, y, z) → (x, z, −y)`. Expect local model front `+Z`, up `+Y`, and left `+X` in GLB and Godot at identity. This agrees with the oriented-asset convention in [glTF coordinate system and units](https://registry.khronos.org/glTF/specs/2.0/glTF-2.0.html#coordinate-system-and-units) and [Godot model export considerations](https://docs.godotengine.org/en/stable/tutorials/assets_pipeline/importing_3d_scenes/model_export_considerations.html#d-asset-direction-conventions).

Place the character root at ground level below the pelvis, centered between the feet in its neutral pose. Author at Blender metric unit scale 1.0, one unit per meter, and import at one Godot unit per meter. Apply rotation and scale as appropriate before skinning/export and keep root and armature scale positive, uniform and ordinarily `(1, 1, 1)`. A one-meter cube, marked forward/left directions and the ground origin will verify the actual export/import path in M0-A. See [asset pipeline](../ASSET_PIPELINE.md).

Heading is a right-hand rotation about simulation `+Z` from `+X` toward `+Y`, in `[−π, π)`. Facing is `(cos(h), sin(h), 0)`. Normalize rotations modulo `2π`; shortest heading change is the normalized target minus current angle, computed as `normalize(target − current)`. Angular rates use rad/s. A Godot model with local front `+Z` has yaw `normalize(h + π/2)` about world `+Y`. At simulation heading zero the model faces Godot `+X`; at `+π/2` it faces Godot `−Z`. For later full orientations use a proper basis change `R_g = C R_s C⁻¹` for same-basis rotations and apply the model's local rest correction at its adapter. Yaw is the only angular state in v1.

## Time and timestamps

`SimulationTick` is a nonnegative signed 64-bit step count. Zero is initialized state. Tick `n` labels the end of step `n`, covering time from `(n−1)/rate` through `n/rate`. The next command targets tick 1 at initialization. Rate is fixed per match, with default 60 Hz. Derive elapsed seconds from the tick and rate. Clock state for later football rules uses integer ticks or explicitly rounded integer time units. Monotonic wall time is available to the outer driver for pacing. It has no simulation timestamp semantics. Within a tick, the event ordinal gives commit order.

## Alternatives and consequences

Using Godot axes in core would remove one mapping for the current client, while placing the vertical axis between the two football plane axes for all headless consumers. Using yards internally would simplify UI labels and complicate mechanics expressed in SI. The selected layout gives movement a conventional XY plane, keeps one explicit proper rotation at the adapter and lets content or presentation handle football units. A shared mathematical fixture tests the mapping. Exporter settings and actual importer behavior still require the M0-A proof.
