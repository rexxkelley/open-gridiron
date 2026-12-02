// SPDX-License-Identifier: Apache-2.0
//! Port of `Sim/Passing/FootballPhysics.cs`: bounded deterministic football flight, bounce, roll
//! and orientation. Expression shapes and widths follow the C# exactly (all f32, `System.Numerics`
//! semantics via [`crate::num`]). Positions are meters, velocities m/s, orientations proper
//! local-to-world quaternions with local +X as the long axis, angular velocities world rad/s.
//! Contact uses a sphere of `radius_meters` around the center. Nothing allocates.
//!
//! C# throws `ArgumentOutOfRangeException` on invalid input; here every entry point returns
//! [`BallError`] instead and computes nothing.

use crate::math::Math;
use crate::num::{Quaternion, Vec2, Vec3, clamp_cs, max_csf, min_csf, sqrtf};

/// Largest accepted release or prediction speed.
pub const MAXIMUM_BALL_SPEED_METERS_PER_SECOND: f32 = 50.0;
/// Largest accepted ongoing flight speed (gravity may push a released ball past the release cap).
pub const MAXIMUM_BALL_STEP_SPEED_METERS_PER_SECOND: f32 = 100.0;
pub const MAXIMUM_ANGULAR_SPEED_RADIANS_PER_SECOND: f32 = 250.0;
pub const MAXIMUM_PREDICTION_SECONDS: f32 = 20.0;
pub const MAXIMUM_STEP_SECONDS: f32 = 0.25;
pub const MAXIMUM_HALF_EXTENT_METERS: f32 = 1024.0;

const MAXIMUM_BALL_HEIGHT_METERS: f32 = 250.0;
/// Canonical substep, independent of the caller's tick rate: `1f / 120f`.
const INTEGRATION_SUBSTEP_SECONDS: f32 = 1.0 / 120.0;
const MAXIMUM_PREDICTION_CHUNKS: i32 = 2401;
const GROUND_TOLERANCE_METERS: f32 = 0.0001;
const OUTSIDE_TOLERANCE_METERS: f32 = 0.0001;
const CONTACT_TIME_TOLERANCE_SECONDS: f32 = 0.000001;
const CONTACT_SPEED_TOLERANCE_METERS_PER_SECOND: f32 = 0.0001;
const RESTING_VERTICAL_SPEED_METERS_PER_SECOND: f32 = 0.5;
const RESTING_HORIZONTAL_SPEED_METERS_PER_SECOND: f32 = 0.2;
const ROLLING_STOP_SPEED_METERS_PER_SECOND: f32 = 0.05;
const ROLLING_ANGULAR_DAMPING_PER_SECOND: f32 = 3.0;
const IMPACT_ANGULAR_DAMPING_PER_GROUND_FRICTION: f32 = 0.5;
const MINIMUM_AXIS_LENGTH: f32 = 0.000001;
/// C# `float.Epsilon` is the smallest positive subnormal, not `f32::EPSILON`.
const FLOAT_EPSILON: f32 = f32::from_bits(1);

/// `BallPhase` (same order as C#).
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum BallPhase {
    Dead,
    Ready,
    Snapping,
    Possessed,
    Preparing,
    InFlight,
    Loose,
    Grounded,
}

/// `BallSnapshot`. `id` and `owner` are carried through unchanged.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct BallSnapshot {
    pub id: i32,
    pub phase: BallPhase,
    pub owner: Option<i32>,
    pub position: Vec3,
    pub velocity: Vec3,
    pub orientation: Quaternion,
    pub angular_velocity: Vec3,
}

/// `FootballProperties` (SI; quadratic drag is normalized at the reference mass).
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct FootballProperties {
    pub mass_kilograms: f32,
    pub length_meters: f32,
    pub radius_meters: f32,
    pub gravity_meters_per_second_squared: f32,
    pub quadratic_drag: f32,
    pub spiral_radians_per_second: f32,
    pub restitution: f32,
    pub ground_friction: f32,
}

impl FootballProperties {
    /// `FootballProperties.Reference`.
    pub const REFERENCE: Self = Self {
        mass_kilograms: 0.411,
        length_meters: 0.280,
        radius_meters: 0.086,
        gravity_meters_per_second_squared: 9.80665,
        quadratic_drag: 0.0075,
        spiral_radians_per_second: 49.0,
        restitution: 0.42,
        ground_friction: 0.65,
    };

    /// `FootballProperties.Validate`. NaN fails every range, as in C#.
    pub fn validate(&self) -> Result<(), BallError> {
        let ok = (0.2..=1.0).contains(&self.mass_kilograms)
            && (0.16..=0.5).contains(&self.length_meters)
            && (0.04..=0.16).contains(&self.radius_meters)
            && self.radius_meters <= self.length_meters / 2.0
            && (0.0..=20.0).contains(&self.gravity_meters_per_second_squared)
            && (0.0..=0.065).contains(&self.quadratic_drag)
            && (0.0..=120.0).contains(&self.spiral_radians_per_second)
            && (0.0..=0.85).contains(&self.restitution)
            && (0.05..=1.5).contains(&self.ground_friction);
        if ok {
            Ok(())
        } else {
            Err(BallError::Properties)
        }
    }
}

/// `BallStep`: the stepped ball plus the first separated flight segment.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct BallStep {
    pub ball: BallSnapshot,
    pub sweep_start: Vec3,
    pub sweep_end: Vec3,
    pub ground_contact: bool,
    pub out_of_bounds: bool,
    pub sweep_seconds: f32,
}

/// Which C# argument check failed.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum BallError {
    Properties,
    HalfExtents,
    StepSeconds,
    PredictionSeconds,
    Position,
    Velocity,
    AngularVelocity,
    Orientation,
    Direction,
}

/// `Align`: the shortest proper orientation mapping local +X to `direction`. A zero direction is
/// the identity; a vertical one uses world +Y as the roll reference.
pub fn align(direction: Vec3) -> Result<Quaternion, BallError> {
    if !direction.is_finite() {
        return Err(BallError::Direction);
    }
    let length = direction.length();
    if !length.is_finite() {
        return Err(BallError::Direction);
    }
    if length <= MINIMUM_AXIS_LENGTH {
        return Ok(Quaternion::IDENTITY);
    }

    let long_axis = direction / length;
    let mut reference = if long_axis.z.abs() < 0.999 {
        Vec3::UNIT_Z
    } else {
        Vec3::UNIT_Y
    };
    let mut local_y = reference.cross(long_axis);
    let mut y_length = local_y.length();
    if y_length <= MINIMUM_AXIS_LENGTH {
        reference = if long_axis.y.abs() < 0.999 {
            Vec3::UNIT_Y
        } else {
            Vec3::UNIT_X
        };
        local_y = reference.cross(long_axis);
        y_length = local_y.length();
    }

    local_y = local_y / y_length;
    let local_z = long_axis.cross(local_y);
    let basis = [
        [long_axis.x, long_axis.y, long_axis.z],
        [local_y.x, local_y.y, local_y.z],
        [local_z.x, local_z.y, local_z.z],
    ];
    Ok(Quaternion::from_rotation_matrix(basis).normalize())
}

/// `Step`: advances an in-flight or loose ball by at most one fixed tick, stopping at the first
/// ground or practice-boundary hit. Held and grounded phases do not move. `math` supplies the
/// spin rotation's `sinf`/`cosf` (D-069).
pub fn step<M: Math>(
    math: &mut M,
    ball: BallSnapshot,
    properties: &FootballProperties,
    half_extents: Vec2,
    dt: f32,
) -> Result<BallStep, BallError> {
    properties.validate()?;
    validate_half_extents(half_extents)?;
    validate_step_seconds(dt)?;
    let (mut position, mut velocity, mut angular_velocity, mut orientation) =
        validate_ball_snapshot(&ball, half_extents)?;

    let sweep_start = ball.position;
    let radius = properties.radius_meters;
    let with = |position, velocity, orientation, angular_velocity| BallSnapshot {
        position,
        velocity,
        orientation,
        angular_velocity,
        ..ball
    };
    let result = |ball, sweep_end, ground_contact, out_of_bounds, sweep_seconds| BallStep {
        ball,
        sweep_start,
        sweep_end,
        ground_contact,
        out_of_bounds,
        sweep_seconds,
    };
    if !matches!(ball.phase, BallPhase::InFlight | BallPhase::Loose) {
        return Ok(result(ball, sweep_start, false, false, 0.0));
    }

    if is_outside(position, half_extents) {
        clamp_to_bounds(&mut position, half_extents);
        let grounded = position.z <= radius + GROUND_TOLERANCE_METERS;
        if grounded {
            position.z = radius;
        }
        let stopped = with(position, Vec3::ZERO, orientation, Vec3::ZERO);
        return Ok(result(stopped, position, grounded, true, 0.0));
    }

    clamp_to_bounds(&mut position, half_extents);
    if position.z < radius {
        position.z = radius;
    }

    // An in-flight ball released without explicit spin gets the reference spiral about its long
    // axis.
    if ball.phase == BallPhase::InFlight
        && angular_velocity == Vec3::ZERO
        && properties.spiral_radians_per_second > 0.0
    {
        let long_axis = orientation.transform(Vec3::UNIT_X);
        angular_velocity = long_axis * properties.spiral_radians_per_second;
    }

    let on_ground = position.z <= radius + GROUND_TOLERANCE_METERS;
    if on_ground && velocity.z <= 0.0 {
        if velocity.z < -CONTACT_SPEED_TOLERANCE_METERS_PER_SECOND {
            position.z = radius;
            bounce(&mut velocity, &mut angular_velocity, properties);
            let bounced = with(position, velocity, orientation, angular_velocity);
            return Ok(result(bounced, position, true, false, 0.0));
        }

        return Ok(roll(
            math,
            ball,
            sweep_start,
            position,
            velocity,
            angular_velocity,
            orientation,
            properties,
            half_extents,
            dt,
        ));
    }

    let flight = advance_flight(&mut position, &mut velocity, dt, properties, half_extents);
    orientation = rotate(math, orientation, angular_velocity, flight.elapsed);

    if flight.hit {
        if flight.ground_contact {
            position.z = radius;
            bounce(&mut velocity, &mut angular_velocity, properties);
        }
        if flight.out_of_bounds {
            clamp_to_bounds(&mut position, half_extents);
            velocity = Vec3::ZERO;
            angular_velocity = Vec3::ZERO;
        }
    }

    let next = with(position, velocity, orientation, angular_velocity);
    Ok(result(
        next,
        position,
        flight.ground_contact,
        flight.out_of_bounds,
        flight.elapsed,
    ))
}

/// `PredictPosition`: free flight for `seconds` on the same canonical substeps as [`step`], with
/// no contact. `dt` is only validated.
pub fn predict_position(
    origin: Vec3,
    velocity: Vec3,
    properties: &FootballProperties,
    dt: f32,
    seconds: f32,
) -> Result<Vec3, BallError> {
    properties.validate()?;
    validate_step_seconds(dt)?;
    // The range rejects NaN and infinities too, as C#'s `!IsFinite || < 0 || > max`.
    if !(0.0..=MAXIMUM_PREDICTION_SECONDS).contains(&seconds) {
        return Err(BallError::PredictionSeconds);
    }
    if !origin.is_finite()
        || origin.x.abs() > MAXIMUM_HALF_EXTENT_METERS
        || origin.y.abs() > MAXIMUM_HALF_EXTENT_METERS
        || origin.z < -1.0
        || origin.z > MAXIMUM_BALL_HEIGHT_METERS
    {
        return Err(BallError::Position);
    }
    validate_ball_speed(velocity)?;

    let mut position = origin;
    let mut current_velocity = velocity;
    let mut remaining = seconds;
    let mut chunk = 0;
    while chunk < MAXIMUM_PREDICTION_CHUNKS && remaining > 0.0 {
        let substep = min_csf(remaining, INTEGRATION_SUBSTEP_SECONDS);
        let next = advance_chunk(position, current_velocity, substep, properties);
        position = next.position;
        current_velocity = next.velocity;
        remaining -= substep;
        chunk += 1;
    }
    Ok(position)
}

/// `PredictLanding`: the first ground or practice-boundary contact point, bounded to
/// [`MAXIMUM_PREDICTION_SECONDS`], on the same integrator as [`step`].
pub fn predict_landing(
    origin: Vec3,
    velocity: Vec3,
    properties: &FootballProperties,
    half_extents: Vec2,
    dt: f32,
) -> Result<Vec3, BallError> {
    properties.validate()?;
    validate_half_extents(half_extents)?;
    validate_step_seconds(dt)?;
    if !origin.is_finite()
        || origin.x.abs() > half_extents.x + 100.0
        || origin.y.abs() > half_extents.y + 100.0
        || origin.z < -1.0
        || origin.z > MAXIMUM_BALL_HEIGHT_METERS
    {
        return Err(BallError::Position);
    }
    validate_ball_speed(velocity)?;

    let mut position = origin;
    if position.z < properties.radius_meters {
        position.z = properties.radius_meters;
    }
    let radius = properties.radius_meters;
    let mut current_velocity = velocity;
    let flight = advance_flight(
        &mut position,
        &mut current_velocity,
        MAXIMUM_PREDICTION_SECONDS,
        properties,
        half_extents,
    );
    if flight.ground_contact {
        position.z = radius;
    }
    clamp_to_bounds(&mut position, half_extents);
    Ok(position)
}

#[allow(clippy::too_many_arguments)] // mirrors the C# signature
fn roll<M: Math>(
    math: &mut M,
    ball: BallSnapshot,
    sweep_start: Vec3,
    mut position: Vec3,
    mut velocity: Vec3,
    mut angular_velocity: Vec3,
    mut orientation: Quaternion,
    properties: &FootballProperties,
    half_extents: Vec2,
    dt: f32,
) -> BallStep {
    let radius = properties.radius_meters;
    position.z = radius;
    velocity.z = 0.0;
    let horizontal = Vec2::new(velocity.x, velocity.y);
    let speed = horizontal.length();
    let with = |position, velocity, orientation, angular_velocity| BallSnapshot {
        position,
        velocity,
        orientation,
        angular_velocity,
        ..ball
    };
    let result = |ball, sweep_end, out_of_bounds, sweep_seconds| BallStep {
        ball,
        sweep_start,
        sweep_end,
        ground_contact: false,
        out_of_bounds,
        sweep_seconds,
    };
    if speed <= ROLLING_STOP_SPEED_METERS_PER_SECOND {
        let resting = with(position, Vec3::ZERO, orientation, Vec3::ZERO);
        return result(resting, position, false, 0.0);
    }

    let direction = horizontal / speed;
    let deceleration = properties.ground_friction * properties.gravity_meters_per_second_squared;
    let mut travel_seconds = dt;
    if deceleration > 0.0 {
        let stop_seconds = speed / deceleration;
        if stop_seconds < travel_seconds {
            travel_seconds = stop_seconds;
        }
    }

    let travel_distance =
        speed * travel_seconds - 0.5 * deceleration * travel_seconds * travel_seconds;
    let mut boundary_distance = travel_distance;
    if direction.x > MINIMUM_AXIS_LENGTH {
        boundary_distance = min_csf(
            boundary_distance,
            (half_extents.x - position.x) / direction.x,
        );
    } else if direction.x < -MINIMUM_AXIS_LENGTH {
        boundary_distance = min_csf(
            boundary_distance,
            (-half_extents.x - position.x) / direction.x,
        );
    }
    if direction.y > MINIMUM_AXIS_LENGTH {
        boundary_distance = min_csf(
            boundary_distance,
            (half_extents.y - position.y) / direction.y,
        );
    } else if direction.y < -MINIMUM_AXIS_LENGTH {
        boundary_distance = min_csf(
            boundary_distance,
            (-half_extents.y - position.y) / direction.y,
        );
    }

    boundary_distance = max_csf(0.0, boundary_distance);
    let out_of_bounds = boundary_distance < travel_distance - OUTSIDE_TOLERANCE_METERS;
    let used_distance = if out_of_bounds {
        boundary_distance
    } else {
        travel_distance
    };
    let used_seconds = travel_seconds_for(speed, deceleration, used_distance);
    position += Vec3::new(direction.x, direction.y, 0.0) * used_distance;
    orientation = rotate(math, orientation, angular_velocity, used_seconds);
    angular_velocity *= max_csf(0.0, 1.0 - ROLLING_ANGULAR_DAMPING_PER_SECOND * used_seconds);

    if out_of_bounds {
        clamp_to_bounds(&mut position, half_extents);
        let out_ball = with(position, Vec3::ZERO, orientation, Vec3::ZERO);
        return result(out_ball, position, true, used_seconds);
    }

    let mut next_speed = max_csf(0.0, speed - deceleration * used_seconds);
    if next_speed <= ROLLING_STOP_SPEED_METERS_PER_SECOND {
        next_speed = 0.0;
        angular_velocity = Vec3::ZERO;
    }

    let rolling = with(
        position,
        Vec3::new(direction.x * next_speed, direction.y * next_speed, 0.0),
        orientation,
        angular_velocity,
    );
    result(rolling, position, false, used_seconds)
}

/// C# `TravelSeconds`.
fn travel_seconds_for(speed: f32, deceleration: f32, distance: f32) -> f32 {
    if distance <= 0.0 {
        return 0.0;
    }
    if deceleration <= 0.0 {
        return distance / speed;
    }
    let discriminant = speed * speed - 2.0 * deceleration * distance;
    if discriminant <= 0.0 {
        return speed / deceleration;
    }
    (speed - sqrtf(discriminant)) / deceleration
}

/// `AdvanceFlight`'s `out` parameters plus its return value (`hit`).
struct Flight {
    hit: bool,
    ground_contact: bool,
    out_of_bounds: bool,
    elapsed: f32,
}

/// `AdvanceFlight`: canonical 1/120 s substeps with `remaining -= substep` accumulated in f32, so
/// a rate that does not divide evenly (e.g. 30 Hz) ends with a tiny extra substep.
fn advance_flight(
    position: &mut Vec3,
    velocity: &mut Vec3,
    seconds: f32,
    properties: &FootballProperties,
    half_extents: Vec2,
) -> Flight {
    let mut elapsed = 0.0f32;
    let mut remaining = seconds;
    let radius = properties.radius_meters;

    let mut chunk = 0;
    while chunk < MAXIMUM_PREDICTION_CHUNKS && remaining > 0.0 {
        let substep = min_csf(remaining, INTEGRATION_SUBSTEP_SECONDS);
        let chunk_position = *position;
        let chunk_velocity = *velocity;
        let next = advance_chunk(chunk_position, chunk_velocity, substep, properties);

        if let Some(contact) = try_find_contact(
            chunk_position,
            chunk_velocity,
            next.acceleration,
            substep,
            radius,
            half_extents,
        ) {
            *position = position_at(
                chunk_position,
                chunk_velocity,
                next.acceleration,
                contact.seconds,
            );
            *velocity = chunk_velocity + next.acceleration * contact.seconds;
            if contact.ground {
                position.z = radius;
            }
            if contact.bounds {
                clamp_to_bounds(position, half_extents);
            }
            elapsed += contact.seconds;
            return Flight {
                hit: true,
                ground_contact: contact.ground,
                out_of_bounds: contact.bounds,
                elapsed,
            };
        }

        *position = next.position;
        *velocity = next.velocity;
        remaining -= substep;
        elapsed += substep;
        chunk += 1;
    }

    Flight {
        hit: false,
        ground_contact: false,
        out_of_bounds: false,
        elapsed,
    }
}

struct Chunk {
    position: Vec3,
    velocity: Vec3,
    acceleration: Vec3,
}

/// `AdvanceChunk`: implicit midpoint, `v_mid = v0 + 0.5h (g + drag(v_mid))` with two fixed-point
/// refinements and quadratic drag `-k |v| v`; position advances with `v_mid`.
fn advance_chunk(
    position: Vec3,
    velocity: Vec3,
    seconds: f32,
    properties: &FootballProperties,
) -> Chunk {
    let gravity = Vec3::new(0.0, 0.0, -properties.gravity_meters_per_second_squared);
    let drag = properties.quadratic_drag
        * (FootballProperties::REFERENCE.mass_kilograms / properties.mass_kilograms);
    let mut midpoint = velocity + gravity * (0.5 * seconds);
    for _ in 0..2 {
        let midpoint_speed = midpoint.length();
        // C# `-drag * midpointSpeed * midpoint`: the scalar product rounds first.
        let midpoint_drag = midpoint * (-drag * midpoint_speed);
        midpoint = velocity + (gravity + midpoint_drag) * (0.5 * seconds);
    }

    let final_midpoint_speed = midpoint.length();
    let final_drag = midpoint * (-drag * final_midpoint_speed);
    let acceleration = gravity + final_drag;
    Chunk {
        velocity: velocity + acceleration * seconds,
        position: position + midpoint * seconds,
        acceleration,
    }
}

struct Contact {
    seconds: f32,
    ground: bool,
    bounds: bool,
}

/// `TryFindContact`: earliest outward crossing of the ground plane (`z = radius`) or one of the
/// four practice walls within the chunk, under the chunk's constant acceleration.
fn try_find_contact(
    position: Vec3,
    velocity: Vec3,
    acceleration: Vec3,
    seconds: f32,
    radius: f32,
    half_extents: Vec2,
) -> Option<Contact> {
    let ground = plane_contact_seconds(
        position.z,
        radius,
        -1.0,
        velocity.z,
        acceleration.z,
        seconds,
    );
    let positive_x = plane_contact_seconds(
        position.x,
        half_extents.x,
        1.0,
        velocity.x,
        acceleration.x,
        seconds,
    );
    let negative_x = plane_contact_seconds(
        position.x,
        -half_extents.x,
        -1.0,
        velocity.x,
        acceleration.x,
        seconds,
    );
    let positive_y = plane_contact_seconds(
        position.y,
        half_extents.y,
        1.0,
        velocity.y,
        acceleration.y,
        seconds,
    );
    let negative_y = plane_contact_seconds(
        position.y,
        -half_extents.y,
        -1.0,
        velocity.y,
        acceleration.y,
        seconds,
    );

    let best = min_csf(
        ground,
        min_csf(
            positive_x,
            min_csf(negative_x, min_csf(positive_y, negative_y)),
        ),
    );
    if !best.is_finite() {
        return None;
    }
    let earliest_wall = min_csf(
        positive_x,
        min_csf(negative_x, min_csf(positive_y, negative_y)),
    );
    Some(Contact {
        seconds: best,
        ground: ground <= best + CONTACT_TIME_TOLERANCE_SECONDS,
        bounds: earliest_wall <= best + CONTACT_TIME_TOLERANCE_SECONDS,
    })
}

/// `PlaneContactSeconds`: first time a coordinate reaches a plane while moving outward. The
/// offset is measured outward, so a coordinate already outside yields 0 and an inward crossing is
/// not a hit. `outward_sign` is the C# `int` +-1, promoted to float (exact).
fn plane_contact_seconds(
    coordinate: f32,
    wall: f32,
    outward_sign: f32,
    velocity: f32,
    acceleration: f32,
    seconds: f32,
) -> f32 {
    let offset = outward_sign * (coordinate - wall);
    let outward_velocity = outward_sign * velocity;
    let outward_acceleration = outward_sign * acceleration;
    if offset > OUTSIDE_TOLERANCE_METERS {
        return 0.0;
    }

    if offset.abs() <= OUTSIDE_TOLERANCE_METERS {
        if outward_velocity > CONTACT_SPEED_TOLERANCE_METERS_PER_SECOND {
            return 0.0;
        }
        if outward_velocity.abs() <= CONTACT_SPEED_TOLERANCE_METERS_PER_SECOND {
            // At the plane with no outward motion: only an outward acceleration is an immediate
            // contact. Otherwise a resting ball touching a wall is still inside.
            return if outward_acceleration > CONTACT_SPEED_TOLERANCE_METERS_PER_SECOND {
                0.0
            } else {
                f32::INFINITY
            };
        }
    }

    let constant_term = offset;
    let linear_term = outward_velocity;
    let half_acceleration = 0.5 * outward_acceleration;
    if half_acceleration.abs() <= FLOAT_EPSILON {
        if linear_term.abs() <= FLOAT_EPSILON {
            return f32::INFINITY;
        }
        let linear = -constant_term / linear_term;
        return if is_valid_contact(linear, linear_term, outward_acceleration, seconds) {
            clamp_cs(linear, 0.0, seconds)
        } else {
            f32::INFINITY
        };
    }

    let discriminant = linear_term * linear_term - 2.0 * outward_acceleration * constant_term;
    if discriminant < 0.0 {
        return f32::INFINITY;
    }

    let root = sqrtf(discriminant);
    let first = (-linear_term - root) / outward_acceleration;
    let second = (-linear_term + root) / outward_acceleration;
    let mut best = f32::INFINITY;
    if is_valid_contact(first, linear_term, outward_acceleration, seconds) {
        best = min_csf(best, first);
    }
    if is_valid_contact(second, linear_term, outward_acceleration, seconds) {
        best = min_csf(best, second);
    }
    if best.is_finite() {
        clamp_cs(best, 0.0, seconds)
    } else {
        f32::INFINITY
    }
}

fn is_valid_contact(
    seconds: f32,
    outward_velocity: f32,
    outward_acceleration: f32,
    limit_seconds: f32,
) -> bool {
    seconds >= -CONTACT_TIME_TOLERANCE_SECONDS
        && seconds <= limit_seconds + CONTACT_TIME_TOLERANCE_SECONDS
        && outward_velocity + outward_acceleration * seconds
            >= -CONTACT_SPEED_TOLERANCE_METERS_PER_SECOND
}

/// `PositionAt`: `position + velocity * t + 0.5f * acceleration * t * t` (left to right).
fn position_at(position: Vec3, velocity: Vec3, acceleration: Vec3, seconds: f32) -> Vec3 {
    position + velocity * seconds + acceleration * 0.5 * seconds * seconds
}

/// `Bounce`: friction loss on the horizontal velocity, restitution on the vertical, angular
/// damping, and a rest snap.
fn bounce(velocity: &mut Vec3, angular_velocity: &mut Vec3, properties: &FootballProperties) {
    let impact_speed = -velocity.z;
    if impact_speed <= CONTACT_SPEED_TOLERANCE_METERS_PER_SECOND {
        velocity.z = 0.0;
    } else {
        let horizontal_speed = Vec2::new(velocity.x, velocity.y).length();
        let friction_loss =
            properties.ground_friction * (1.0 + properties.restitution) * impact_speed;
        let next_horizontal = max_csf(0.0, horizontal_speed - friction_loss);
        if horizontal_speed > 0.0 {
            let scale = next_horizontal / horizontal_speed;
            velocity.x *= scale;
            velocity.y *= scale;
        }

        let bounce = impact_speed * properties.restitution;
        velocity.z = if bounce <= RESTING_VERTICAL_SPEED_METERS_PER_SECOND {
            0.0
        } else {
            bounce
        };
        *angular_velocity *= max_csf(
            0.0,
            1.0 - IMPACT_ANGULAR_DAMPING_PER_GROUND_FRICTION * properties.ground_friction,
        );
    }

    let resting_horizontal = Vec2::new(velocity.x, velocity.y).length();
    if velocity.z == 0.0 && resting_horizontal <= RESTING_HORIZONTAL_SPEED_METERS_PER_SECOND {
        *velocity = Vec3::ZERO;
        *angular_velocity = Vec3::ZERO;
    }
}

/// `Rotate`: `Normalize(Multiply(CreateFromAxisAngle(axis, |w| t), orientation))`.
fn rotate<M: Math>(
    math: &mut M,
    orientation: Quaternion,
    angular_velocity: Vec3,
    seconds: f32,
) -> Quaternion {
    let angular_speed = angular_velocity.length();
    if angular_speed <= MINIMUM_AXIS_LENGTH || seconds <= 0.0 {
        return orientation;
    }
    let axis = angular_velocity / angular_speed;
    let step = Quaternion::from_axis_angle(math, axis, angular_speed * seconds);
    (step * orientation).normalize()
}

fn validate_half_extents(h: Vec2) -> Result<(), BallError> {
    if !h.x.is_finite()
        || !h.y.is_finite()
        || h.x <= 0.0
        || h.y <= 0.0
        || h.x > MAXIMUM_HALF_EXTENT_METERS
        || h.y > MAXIMUM_HALF_EXTENT_METERS
    {
        return Err(BallError::HalfExtents);
    }
    Ok(())
}

fn validate_step_seconds(dt: f32) -> Result<(), BallError> {
    if !dt.is_finite() || dt <= 0.0 || dt > MAXIMUM_STEP_SECONDS {
        return Err(BallError::StepSeconds);
    }
    Ok(())
}

/// `ValidateBallSnapshot`: returns position, velocity, angular velocity and the normalized
/// orientation.
fn validate_ball_snapshot(
    ball: &BallSnapshot,
    half_extents: Vec2,
) -> Result<(Vec3, Vec3, Vec3, Quaternion), BallError> {
    let p = ball.position;
    if !p.is_finite()
        || p.z < -1.0
        || p.z > MAXIMUM_BALL_HEIGHT_METERS
        || p.x.abs() > half_extents.x + 100.0
        || p.y.abs() > half_extents.y + 100.0
    {
        return Err(BallError::Position);
    }
    validate_speed(ball.velocity, MAXIMUM_BALL_STEP_SPEED_METERS_PER_SECOND)?;
    if !ball.angular_velocity.is_finite()
        || ball.angular_velocity.length() > MAXIMUM_ANGULAR_SPEED_RADIANS_PER_SECOND
    {
        return Err(BallError::AngularVelocity);
    }
    let length_squared = ball.orientation.length_squared();
    if !ball.orientation.is_finite()
        || !length_squared.is_finite()
        || length_squared <= FLOAT_EPSILON
    {
        return Err(BallError::Orientation);
    }
    Ok((
        p,
        ball.velocity,
        ball.angular_velocity,
        ball.orientation.normalize(),
    ))
}

fn validate_ball_speed(velocity: Vec3) -> Result<(), BallError> {
    validate_speed(velocity, MAXIMUM_BALL_SPEED_METERS_PER_SECOND)
}

/// `ValidateBallSpeed` / `ValidateStateSpeed` (they differ only in the cap).
fn validate_speed(velocity: Vec3, cap: f32) -> Result<(), BallError> {
    if !velocity.is_finite() {
        return Err(BallError::Velocity);
    }
    let speed = velocity.length();
    if !speed.is_finite() || speed > cap {
        return Err(BallError::Velocity);
    }
    Ok(())
}

fn is_outside(position: Vec3, half_extents: Vec2) -> bool {
    position.x.abs() > half_extents.x + OUTSIDE_TOLERANCE_METERS
        || position.y.abs() > half_extents.y + OUTSIDE_TOLERANCE_METERS
}

fn clamp_to_bounds(position: &mut Vec3, half_extents: Vec2) {
    position.x = clamp_cs(position.x, -half_extents.x, half_extents.x);
    position.y = clamp_cs(position.y, -half_extents.y, half_extents.y);
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::math::LibmMath;

    const HALF: Vec2 = Vec2::new(5.0, 6.0);

    fn flying(position: Vec3, velocity: Vec3) -> BallSnapshot {
        BallSnapshot {
            id: 1,
            phase: BallPhase::Loose,
            owner: None,
            position,
            velocity,
            orientation: Quaternion::IDENTITY,
            angular_velocity: Vec3::new(0.0, 1.0, 0.0),
        }
    }

    /// 1/120 s chunks with `remaining -= substep` in f32. At 60 Hz the tick is exactly two
    /// chunks; at 30 Hz four full chunks leave a 1.8626451e-9 s residual that runs as a fifth
    /// chunk, so the free-flight elapsed time is 0x3d08888a, one ULP above the 30 Hz `dt`.
    #[test]
    fn substep_accumulation_matches_float_arithmetic() {
        let props = FootballProperties::REFERENCE;
        let ball = flying(Vec3::new(0.0, 0.0, 2.0), Vec3::new(8.0, 1.0, 3.0));
        let cases = [
            (60.0, 0x3c88_8889u32),
            (50.0, 0x3ca3_d70a),
            (30.0, 0x3d08_888a),
        ];
        for (rate, elapsed_bits) in cases {
            let dt = (1.0f64 / rate) as f32;
            let s = step(&mut LibmMath, ball, &props, HALF, dt).unwrap();
            assert!(!s.ground_contact && !s.out_of_bounds);
            assert_eq!(s.sweep_seconds.to_bits(), elapsed_bits, "rate {rate}");
        }
        assert_ne!((1.0f64 / 30.0) as f32, f32::from_bits(0x3d08_888a));
    }

    #[test]
    fn predict_position_is_exact_for_vacuum_constant_acceleration() {
        let props = FootballProperties {
            quadratic_drag: 0.0,
            ..FootballProperties::REFERENCE
        };
        let p = predict_position(
            Vec3::new(0.0, 0.0, 2.0),
            Vec3::new(10.0, 0.0, 10.0),
            &props,
            1.0 / 60.0,
            0.5,
        )
        .unwrap();
        let g = props.gravity_meters_per_second_squared;
        assert!((p.x - 5.0).abs() < 1e-4);
        assert!((p.z - (2.0 + 5.0 - 0.5 * g * 0.25)).abs() < 1e-4, "{p:?}");
    }

    #[test]
    fn predict_landing_agrees_with_stepping_to_first_contact() {
        let props = FootballProperties::REFERENCE;
        let half = Vec2::new(60.0, 30.0);
        let (origin, velocity) = (Vec3::new(0.0, 0.0, 2.0), Vec3::new(15.0, 2.0, 9.0));
        let landing = predict_landing(origin, velocity, &props, half, 1.0 / 60.0).unwrap();
        let mut ball = BallSnapshot {
            phase: BallPhase::InFlight,
            angular_velocity: Vec3::ZERO,
            ..flying(origin, velocity)
        };
        let dt = (1.0f64 / 60.0) as f32;
        let mut first = None;
        for _ in 0..600 {
            let s = step(&mut LibmMath, ball, &props, half, dt).unwrap();
            ball = s.ball;
            if s.ground_contact {
                first = Some(s.sweep_end);
                break;
            }
        }
        let first = first.expect("ball lands");
        assert!((landing.z - props.radius_meters).abs() == 0.0);
        assert!(landing.distance(first) < 1e-3, "{landing:?} vs {first:?}");
    }

    #[test]
    fn bounce_then_roll_then_settle() {
        let props = FootballProperties::REFERENCE;
        let dt = (1.0f64 / 60.0) as f32;
        let mut ball = flying(Vec3::new(0.0, 0.0, 0.5), Vec3::new(4.0, 0.0, -3.0));
        let (mut bounced, mut rolled) = (false, false);
        for _ in 0..600 {
            let s = step(&mut LibmMath, ball, &props, Vec2::new(50.0, 30.0), dt).unwrap();
            bounced |= s.ground_contact;
            rolled |= !s.ground_contact && s.ball.position.z == props.radius_meters;
            ball = s.ball;
        }
        assert!(bounced && rolled);
        assert_eq!(ball.velocity, Vec3::ZERO);
        assert_eq!(ball.angular_velocity, Vec3::ZERO);
        assert_eq!(ball.position.z, props.radius_meters);
    }

    #[test]
    fn held_phase_does_not_move_and_bad_input_is_rejected() {
        let props = FootballProperties::REFERENCE;
        let held = BallSnapshot {
            phase: BallPhase::Possessed,
            owner: Some(1),
            ..flying(Vec3::new(0.0, 0.0, 1.2), Vec3::ZERO)
        };
        let s = step(&mut LibmMath, held, &props, HALF, 0.016).unwrap();
        assert_eq!(s.ball, held);
        assert_eq!(
            step(&mut LibmMath, held, &props, HALF, 0.3),
            Err(BallError::StepSeconds)
        );
        assert_eq!(
            step(&mut LibmMath, held, &props, Vec2::new(0.0, 1.0), 0.016),
            Err(BallError::HalfExtents)
        );
        let zero_q = BallSnapshot {
            orientation: Quaternion::new(0.0, 0.0, 0.0, 0.0),
            ..held
        };
        assert_eq!(
            step(&mut LibmMath, zero_q, &props, HALF, 0.016),
            Err(BallError::Orientation)
        );
        let fast = flying(Vec3::ZERO, Vec3::new(101.0, 0.0, 0.0));
        assert_eq!(
            step(&mut LibmMath, fast, &props, HALF, 0.016),
            Err(BallError::Velocity)
        );
        let bad_props = FootballProperties {
            mass_kilograms: f32::NAN,
            ..props
        };
        assert_eq!(
            step(&mut LibmMath, held, &bad_props, HALF, 0.016),
            Err(BallError::Properties)
        );
        assert_eq!(
            predict_position(Vec3::ZERO, Vec3::new(51.0, 0.0, 0.0), &props, 0.016, 1.0),
            Err(BallError::Velocity)
        );
        assert_eq!(
            predict_position(Vec3::ZERO, Vec3::ZERO, &props, 0.016, 20.5),
            Err(BallError::PredictionSeconds)
        );
    }

    #[test]
    fn align_maps_long_axis_and_handles_degenerate_directions() {
        assert_eq!(align(Vec3::ZERO), Ok(Quaternion::IDENTITY));
        assert_eq!(
            align(Vec3::new(f32::NAN, 0.0, 0.0)),
            Err(BallError::Direction)
        );
        for d in [
            Vec3::new(3.0, -4.0, 1.0),
            Vec3::new(0.0, 0.0, 2.0),
            Vec3::new(0.0, 0.0, -1.0),
            Vec3::new(-1.0, 0.0, 0.0),
        ] {
            let q = align(d).unwrap();
            let x = q.transform(Vec3::UNIT_X);
            assert!(x.distance(d.normalize()) < 1e-5, "{d:?} -> {x:?}");
            assert!((q.length() - 1.0).abs() < 1e-6);
        }
    }
}
