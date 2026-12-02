// SPDX-License-Identifier: Apache-2.0
//! Port of `Sim/Kernel/PlayerLocomotion.cs` (`Advance`, `VelocityChange`): grounded planar
//! semi-implicit Euler for one player per tick. Expression shapes and widths follow the C#
//! exactly: pose/velocity/capabilities are f32, heading is f64, `(float)Math.Cos(heading)`.
//! `PredicateMargins` (D-038 instrumentation) is not ported here.

use crate::kernel::{MoveIntent, PhysicalProperties, Pose};
use crate::math::Math;
use crate::num::{self, Vec2, canon_zero, clamp_cs, max_csf, min_csf};
use core::f64::consts::{PI, TAU};

// Versioned Simulation tuning (names as in PlayerLocomotion.cs).
const SIDE_SPEED_RATIO: f32 = 0.63;
const REVERSE_SPEED_RATIO: f32 = 0.48;
const SPRINT_FORWARD_ALIGNMENT: f32 = 0.8;
const HEADING_STEERING_AT_FULL_SPEED: f32 = 0.5;
const PLANT_HEADING_STEERING: f32 = 0.8;
const LATERAL_GRIP_AT_FULL_SPEED: f32 = 0.55;
const PLANT_START_COSINE: f32 = 0.995;
const PLANT_FULL_COSINE: f32 = 0.87;
const PLANT_GRIP: f32 = 1.3;
const CUT_MOMENTUM_RETENTION: f32 = 0.25;
const AGILITY_REFERENCE_RADIANS_PER_SECOND: f32 = 7.0;
const MAXIMUM_AGILITY: f32 = 1.25;
const CARRIER_BURST_SCALE: f32 = 1.18;
const SHARP_CUT_ALIGNMENT: f32 = -0.05;
const PIVOT_SPEED: f32 = 0.75;
pub(crate) const SPEED_EPSILON: f32 = 0.00001;
pub(crate) const SPEED_LIMIT_TOLERANCE: f32 = 0.00001;

/// Branches taken by [`advance`]; same names and order as the C# enum. Fixture coverage only.
#[derive(Clone, Copy, Debug, PartialEq, Eq, PartialOrd, Ord)]
pub enum LocomotionBranch {
    Rest,
    NearRest,
    NoPlant,
    PartialPlant,
    FullPlant,
    TurnLimited,
    TurnReached,
    KeepFacing,
    Sprint,
    CarrierBurst,
    SprintDenied,
    ForwardOrSide,
    Backpedal,
    BrakeToRest,
    Brake,
    ReversalToRest,
    Reversal,
    Propulsion,
    FrictionEllipseLimited,
    FrictionEllipseWithinBudget,
    LengthLimited,
    LengthWithinBudget,
    SpeedRescale,
    MomentumAboveRunCap,
    ClampX,
    ClampY,
}

/// C# `Action<LocomotionBranch>? observe`. Production callers pass `None`.
pub type Observer<'a> = Option<&'a mut dyn FnMut(LocomotionBranch)>;

fn emit(observe: &mut Observer, branch: LocomotionBranch) {
    if let Some(f) = observe {
        f(branch);
    }
}

/// `FieldCoordinates.NormalizeHeadingRadians`: C# double `%` is IEEE fmod. Panics on a
/// non-finite input (C# throws `ArgumentOutOfRangeException`).
pub fn normalize_heading_radians(radians: f64) -> f64 {
    assert!(radians.is_finite(), "heading {radians} is not finite");
    let heading = num::fmod(radians, TAU);
    if heading >= PI {
        return heading - TAU;
    }
    if heading < -PI {
        return heading + TAU;
    }
    canon_zero(heading)
}

/// `PlayerLocomotion.Advance`. The returned heading is canonical (+0), as the C#
/// `PlayerSnapshot` constructor makes it. Transcendentals come from `math` (D-069) in C# call
/// order: `atan2` (unless `keep_facing`), then `cos`, then `sin`.
#[allow(clippy::too_many_arguments)] // mirrors the C# signature plus the math source
pub fn advance<M: Math>(
    math: &mut M,
    previous: Pose,
    intent: MoveIntent,
    physical: &PhysicalProperties,
    step_seconds: f32,
    half_extents: Vec2,
    carrier_burst: bool,
    mut observe: Observer,
) -> Pose {
    use LocomotionBranch as B;
    let input = Vec2::new(intent.longitudinal, intent.lateral);
    let mut velocity = previous.velocity;
    let input_length = input.length();
    let speed = velocity.length();
    if input_length <= SPEED_EPSILON && velocity == Vec2::ZERO {
        emit(&mut observe, B::Rest);
        return previous;
    }

    let speed_fraction = clamp_cs(
        speed / physical.max_sprint_speed_meters_per_second,
        0.0,
        1.0,
    );
    let steering = 1.0 - (1.0 - LATERAL_GRIP_AT_FULL_SPEED) * speed_fraction;
    let mut heading = previous.heading;
    let mut target = Vec2::ZERO;
    let mut forward_cap = physical.max_speed_meters_per_second;
    let mut acceleration_scale = 1.0f32;
    let mut plant = 0.0f32;
    if input_length > SPEED_EPSILON {
        let desired = input / input_length;
        let cosine = if speed > PIVOT_SPEED {
            (velocity / speed).dot(desired)
        } else {
            1.0
        };
        plant = plant_of(cosine);
        emit(
            &mut observe,
            if plant == 0.0 {
                B::NoPlant
            } else if plant == 1.0 {
                B::FullPlant
            } else {
                B::PartialPlant
            },
        );
        if !intent.keep_facing {
            let offset = normalize_heading_radians(
                math.atan2(f64::from(desired.y), f64::from(desired.x)) - heading,
            );
            let carve = 1.0 - (1.0 - HEADING_STEERING_AT_FULL_SPEED) * speed_fraction;
            let steer = max_csf(carve, carve + (PLANT_HEADING_STEERING - carve) * plant);
            let turn = physical.turn_rate_radians_per_second * steer * step_seconds;
            let turn = f64::from(turn);
            emit(
                &mut observe,
                if offset.abs() > turn {
                    B::TurnLimited
                } else {
                    B::TurnReached
                },
            );
            heading = normalize_heading_radians(heading + clamp_cs(offset, -turn, turn));
        } else {
            emit(&mut observe, B::KeepFacing);
        }

        let facing = Vec2::new(math.cos(heading) as f32, math.sin(heading) as f32);
        let alignment = clamp_cs(facing.dot(desired), -1.0, 1.0);
        if intent.sprint && alignment >= SPRINT_FORWARD_ALIGNMENT {
            forward_cap = physical.max_sprint_speed_meters_per_second;
            acceleration_scale = if carrier_burst {
                CARRIER_BURST_SCALE
            } else {
                1.0
            };
            emit(
                &mut observe,
                if carrier_burst {
                    B::CarrierBurst
                } else {
                    B::Sprint
                },
            );
        } else if intent.sprint {
            emit(&mut observe, B::SprintDenied);
        }

        emit(
            &mut observe,
            if alignment >= 0.0 {
                B::ForwardOrSide
            } else {
                B::Backpedal
            },
        );
        let directional_cap = if alignment >= 0.0 {
            forward_cap * (SIDE_SPEED_RATIO + (1.0 - SIDE_SPEED_RATIO) * alignment)
        } else {
            forward_cap * (SIDE_SPEED_RATIO + (SIDE_SPEED_RATIO - REVERSE_SPEED_RATIO) * alignment)
        };
        target = desired * (directional_cap * min_csf(input_length, 1.0));
    }

    velocity = velocity
        + velocity_change(
            velocity,
            speed,
            target,
            physical,
            step_seconds,
            steering,
            acceleration_scale,
            plant,
            &mut observe,
        );
    // Existing sprint momentum survives a reduced cap. Steering cannot add speed above it.
    let maximum_speed = min_csf(
        physical.max_sprint_speed_meters_per_second,
        max_csf(speed, forward_cap),
    );
    let next_speed = velocity.length();
    if next_speed > maximum_speed {
        emit(&mut observe, B::SpeedRescale);
        velocity = velocity * (maximum_speed / next_speed);
    }
    if observe.is_some()
        && speed > forward_cap
        && next_speed > forward_cap
        && velocity.length() > forward_cap
    {
        emit(&mut observe, B::MomentumAboveRunCap);
    }

    let proposed = previous.position + velocity * step_seconds;
    let position = proposed.clamp(-half_extents, half_extents);
    if (position.x >= half_extents.x && velocity.x > 0.0)
        || (position.x <= -half_extents.x && velocity.x < 0.0)
    {
        emit(&mut observe, B::ClampX);
        velocity.x = 0.0;
    }
    if (position.y >= half_extents.y && velocity.y > 0.0)
        || (position.y <= -half_extents.y && velocity.y < 0.0)
    {
        emit(&mut observe, B::ClampY);
        velocity.y = 0.0;
    }

    Pose {
        position,
        velocity,
        heading: canon_zero(heading),
    }
}

#[allow(clippy::too_many_arguments)] // mirrors the C# signature
fn velocity_change(
    velocity: Vec2,
    speed: f32,
    target: Vec2,
    physical: &PhysicalProperties,
    step_seconds: f32,
    steering: f32,
    acceleration_scale: f32,
    plant: f32,
    observe: &mut Observer,
) -> Vec2 {
    use LocomotionBranch as B;
    let acceleration =
        physical.acceleration_meters_per_second_squared * physical.ground_traction * step_seconds;
    let braking =
        physical.braking_meters_per_second_squared * physical.ground_traction * step_seconds;
    let difference = target - velocity;
    if speed <= SPEED_EPSILON {
        emit(observe, B::NearRest);
        let limit = if target == Vec2::ZERO {
            braking
        } else {
            acceleration * acceleration_scale
        };
        return clamp_length(difference, limit, observe);
    }

    let travel = velocity / speed;
    let target_along_travel = target.dot(travel);
    if target == Vec2::ZERO {
        // Releasing the stick is a controlled stop at the athlete's braking rate, not a plant.
        let to_rest = speed <= braking;
        emit(observe, if to_rest { B::BrakeToRest } else { B::Brake });
        return if to_rest {
            -velocity
        } else {
            -travel * braking
        };
    }

    let agility = agility(physical);
    let planting = 1.0 + PLANT_GRIP * agility * plant;
    let planted = braking * planting;
    if speed > PIVOT_SPEED && target_along_travel < SHARP_CUT_ALIGNMENT * target.length() {
        let to_rest = speed <= planted;
        emit(
            observe,
            if to_rest {
                B::ReversalToRest
            } else {
                B::Reversal
            },
        );
        return if to_rest {
            -velocity
        } else {
            -travel * planted
        };
    }

    // Work in the frame of the new direction: grip cancels the velocity carried off that line,
    // while the legs drive along it. Carving loses grip with speed; a planted cleat grips fully.
    let line = target / target.length();
    let along_line = velocity.dot(line);
    let off_line = velocity - line * along_line;
    let drive = target.length() - along_line;
    let carve = steering * agility;
    let grip = braking * (carve + (planting - carve) * plant);
    if drive >= 0.0 {
        emit(observe, B::Propulsion);
        let cancel = clamp_length(-off_line, grip, observe);
        let push = acceleration * acceleration_scale + CUT_MOMENTUM_RETENTION * cancel.length();
        return cancel + line * min_csf(drive, push);
    }

    // Slowing along the line and cancelling drift share one friction ellipse.
    let mut slow_use = drive / planted;
    let mut grip_use = -off_line / grip;
    let total_use = num::sqrtf(slow_use * slow_use + grip_use.length_squared());
    if total_use > 1.0 {
        emit(observe, B::FrictionEllipseLimited);
        slow_use /= total_use;
        grip_use = grip_use / total_use;
    } else {
        emit(observe, B::FrictionEllipseWithinBudget);
    }
    line * (planted * slow_use) + grip_use * grip
}

fn agility(physical: &PhysicalProperties) -> f32 {
    min_csf(
        physical.turn_rate_radians_per_second / AGILITY_REFERENCE_RADIANS_PER_SECOND,
        MAXIMUM_AGILITY,
    )
}

/// `Plant`: 0 while carving within about 6 degrees of travel, 1 for a cut of 30 degrees or more.
fn plant_of(cosine: f32) -> f32 {
    let t = clamp_cs(
        (PLANT_START_COSINE - cosine) / (PLANT_START_COSINE - PLANT_FULL_COSINE),
        0.0,
        1.0,
    );
    t * t * (3.0 - 2.0 * t)
}

fn clamp_length(value: Vec2, limit: f32, observe: &mut Observer) -> Vec2 {
    let length = value.length();
    let limited = length > limit;
    emit(
        observe,
        if limited {
            LocomotionBranch::LengthLimited
        } else {
            LocomotionBranch::LengthWithinBudget
        },
    );
    if limited {
        value * (limit / length)
    } else {
        value
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::math::LibmMath;
    use alloc::vec::Vec;

    #[test]
    fn normalize_heading_wraps_into_half_open_range() {
        assert_eq!(normalize_heading_radians(PI), -PI);
        assert_eq!(normalize_heading_radians(-PI), -PI);
        assert_eq!(normalize_heading_radians(TAU).to_bits(), 0);
        assert_eq!(normalize_heading_radians(-0.0).to_bits(), 0);
        assert_eq!(normalize_heading_radians(3.0 * PI + 0.5), -PI + 0.5);
    }

    #[test]
    #[should_panic(expected = "not finite")]
    fn normalize_heading_rejects_nan() {
        normalize_heading_radians(f64::NAN);
    }

    #[test]
    fn rest_returns_previous_and_reports_branch() {
        let p = PhysicalProperties::WIDE_RECEIVER;
        let prev = Pose {
            position: Vec2::new(1.0, 2.0),
            velocity: Vec2::ZERO,
            heading: 0.5,
        };
        let mut seen = Vec::new();
        let mut obs = |b| seen.push(b);
        let next = advance(
            &mut LibmMath,
            prev,
            MoveIntent::default(),
            &p,
            1.0 / 60.0,
            Vec2::new(60.0, 30.0),
            false,
            Some(&mut obs),
        );
        assert_eq!(next, prev);
        assert_eq!(seen, [LocomotionBranch::Rest]);
    }
}
