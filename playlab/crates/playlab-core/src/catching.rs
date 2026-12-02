// SPDX-License-Identifier: Apache-2.0
//! Port of `Sim/Passing/Catching.cs`: the per-tick catch envelope and the seeded catch roll.
//! Eligibility is physical only; [`resolve`] draws exactly once for an eligible opportunity and
//! never for an ineligible one. Expression shapes follow the C# (f32, `System.Numerics` semantics
//! via [`crate::num`]); transcendentals come from `M: Math` (D-069). The C# predicate-margin
//! observations are diagnostics only (D-069) and are not ported.

use crate::kernel::PhysicalProperties;
use crate::locomotion::normalize_heading_radians;
use crate::math::Math;
use crate::num::{Vec2, Vec3, clamp_cs, max_csf, min_csf};
use crate::possession::PlayerSnapshot;
use crate::rng::{DrawRecorder, DrawSite, SplitMix64};

const LOWEST_CATCH_HEIGHT_METERS: f32 = 0.18;
const VERTICAL_REACH_FACTOR: f32 = 0.85;
const BODY_RADIUS_METERS: f32 = 0.35;
const POSITION_EPSILON_METERS: f32 = 0.0001;
/// cos(105 degrees): a receiver can reach slightly behind the shoulder but not turn away.
const MINIMUM_ALIGNMENT_COSINE: f32 = -0.258_819_05;
const RUNNING_SPEED_METERS_PER_SECOND: f32 = 2.5;
const OVER_SHOULDER_ALIGNMENT: f32 = 0.5;
const BASE_CATCH_SPEED_METERS_PER_SECOND: f32 = 14.0;
const CATCH_SPEED_PER_TRACKING: f32 = 12.0;
const MAXIMUM_POSITION_MAGNITUDE_METERS: f32 = 10_000.0;
const MAXIMUM_SPEED_MAGNITUDE_METERS_PER_SECOND: f32 = 1_000.0;

/// `CatchKind` (same order as C#).
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum CatchKind {
    None,
    Standing,
    Running,
    OverShoulder,
    High,
    Low,
}

/// `CatchReason` (same order as C#; [`check`] produces the first six and `NoOpportunity`).
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum CatchReason {
    None,
    OutsideReach,
    BelowReach,
    AboveReach,
    TooFast,
    PoorAlignment,
    SkillError,
    NoOpportunity,
    Underthrown,
    Overthrown,
}

/// `CatchAttributes`. Not validated here: [`check`] and [`resolve`] clamp with fallbacks.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct CatchAttributes {
    pub hands: f32,
    pub reach_meters: f32,
    pub tracking: f32,
}

impl CatchAttributes {
    pub const REFERENCE: Self = Self {
        hands: 0.82,
        reach_meters: 0.92,
        tracking: 0.84,
    };
}

/// `CatchOpportunity`: the closest approach of one tick's ball path to one receiver.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct CatchOpportunity {
    pub eligible: bool,
    pub fraction: f32,
    pub quality: f32,
    pub kind: CatchKind,
    pub reason: CatchReason,
    pub distance: f32,
}

const NO_OPPORTUNITY: CatchOpportunity = CatchOpportunity {
    eligible: false,
    fraction: 0.0,
    quality: 0.0,
    kind: CatchKind::None,
    reason: CatchReason::NoOpportunity,
    distance: 0.0,
};

/// `Check`: finds the closest relative approach within the tick and tests it against the
/// receiver's height, reach, facing and relative-speed envelope. Tape: `cos`, `sin` (f64) of the
/// interpolated heading, unless the input is out of range. A snapshot that the C# constructor
/// would reject (non-finite or out-of-range heading) yields `NoOpportunity` instead of a panic.
#[allow(clippy::too_many_arguments)] // mirrors the C# signature plus the math source
pub fn check<M: Math>(
    math: &mut M,
    from: Vec3,
    to: Vec3,
    ball_velocity: Vec3,
    previous: &PlayerSnapshot,
    current: &PlayerSnapshot,
    physical: &PhysicalProperties,
    skill: &CatchAttributes,
) -> CatchOpportunity {
    let p = MAXIMUM_POSITION_MAGNITUDE_METERS;
    let s = MAXIMUM_SPEED_MAGNITUDE_METERS_PER_SECOND;
    if !is_bounded(from, p)
        || !is_bounded(to, p)
        || !is_bounded(ball_velocity, s)
        || !is_bounded(previous.position, p)
        || !is_bounded(current.position, p)
        || !is_bounded(previous.velocity, s)
        || !is_bounded(current.velocity, s)
        || !previous.is_valid()
        || !current.is_valid()
    {
        return NO_OPPORTUNITY;
    }

    let reach = finite_clamp(skill.reach_meters, 0.35, 1.2, 0.92);
    let tracking = finite_clamp(skill.tracking, 0.0, 1.0, 0.84);
    let relative_start = from - previous.position;
    let relative_end = to - current.position;
    let relative_travel = relative_end - relative_start;
    let highest_catch_height = physical.height_meters + VERTICAL_REACH_FACTOR * reach;
    let horizontal_start = Vec2::new(relative_start.x, relative_start.y);
    let horizontal_travel = Vec2::new(relative_travel.x, relative_travel.y);
    let travel_length_squared = horizontal_travel.length_squared();
    let mut fraction = if travel_length_squared <= 1e-12 {
        0.0
    } else {
        clamp_cs(
            -horizontal_start.dot(horizontal_travel) / travel_length_squared,
            0.0,
            1.0,
        )
    };

    // Restrict the planar closest point to the portion at a reachable height.
    if relative_travel.z.abs() > POSITION_EPSILON_METERS {
        let at_bottom = (LOWEST_CATCH_HEIGHT_METERS - relative_start.z) / relative_travel.z;
        let at_top = (highest_catch_height - relative_start.z) / relative_travel.z;
        let entry = max_csf(0.0, min_csf(at_bottom, at_top));
        let exit = min_csf(1.0, max_csf(at_bottom, at_top));
        if entry <= exit {
            fraction = clamp_cs(fraction, entry, exit);
        }
    }

    let ball = from.lerp(to, fraction);
    let receiver = previous.position.lerp(current.position, fraction);
    let relative = ball - receiver;
    let distance = relative.length();
    let horizontal = Vec2::new(relative.x, relative.y);
    let horizontal_distance = horizontal.length();
    let ball_height = relative.z;

    let heading_delta = normalize_heading_radians(current.heading - previous.heading);
    let heading = normalize_heading_radians(previous.heading + heading_delta * f64::from(fraction));
    let facing = Vec2::new(math.cos(heading) as f32, math.sin(heading) as f32);
    let alignment = if horizontal_distance <= BODY_RADIUS_METERS
        || horizontal_distance <= POSITION_EPSILON_METERS
    {
        1.0
    } else {
        facing.dot(horizontal / horizontal_distance)
    };

    let receiver_velocity = previous.velocity.lerp(current.velocity, fraction);
    let relative_speed = (ball_velocity - receiver_velocity).length();
    let receiver_speed = Vec2::new(receiver_velocity.x, receiver_velocity.y).length();

    let maximum_relative_speed =
        BASE_CATCH_SPEED_METERS_PER_SECOND + CATCH_SPEED_PER_TRACKING * tracking;
    let lowest_height = LOWEST_CATCH_HEIGHT_METERS - POSITION_EPSILON_METERS;
    let highest_height = highest_catch_height + POSITION_EPSILON_METERS;
    let reason = if horizontal_distance > reach {
        CatchReason::OutsideReach
    } else if ball_height < lowest_height {
        CatchReason::BelowReach
    } else if ball_height > highest_height {
        CatchReason::AboveReach
    } else if alignment < MINIMUM_ALIGNMENT_COSINE {
        CatchReason::PoorAlignment
    } else if relative_speed > maximum_relative_speed {
        CatchReason::TooFast
    } else {
        CatchReason::None
    };

    let eligible = reason == CatchReason::None;
    let horizontal_quality = 1.0 - clamp_cs(horizontal_distance / reach, 0.0, 1.0);
    let vertical_center = (LOWEST_CATCH_HEIGHT_METERS + highest_catch_height) * 0.5;
    let vertical_half_span = (highest_catch_height - LOWEST_CATCH_HEIGHT_METERS) * 0.5;
    let vertical_quality = if vertical_half_span <= POSITION_EPSILON_METERS {
        0.0
    } else {
        1.0 - clamp_cs(
            (ball_height - vertical_center).abs() / vertical_half_span,
            0.0,
            1.0,
        )
    };
    let alignment_quality = if horizontal_distance <= BODY_RADIUS_METERS {
        1.0
    } else {
        clamp_cs(
            (alignment - MINIMUM_ALIGNMENT_COSINE) / (1.0 - MINIMUM_ALIGNMENT_COSINE),
            0.0,
            1.0,
        )
    };
    let speed_quality = 1.0 - clamp_cs(relative_speed / maximum_relative_speed, 0.0, 1.0);
    let quality = clamp_cs(
        0.4 * horizontal_quality
            + 0.2 * vertical_quality
            + 0.2 * alignment_quality
            + 0.2 * speed_quality,
        0.0,
        1.0,
    );
    let kind = if eligible {
        classify(
            ball_height,
            receiver_speed,
            alignment,
            physical.height_meters,
        )
    } else {
        CatchKind::None
    };

    CatchOpportunity {
        eligible,
        fraction: clamp_cs(fraction, 0.0, 1.0),
        quality,
        kind,
        reason,
        distance: max_csf(distance, 0.0),
    }
}

/// `Resolve`: one eligible catch attempt. Draws exactly once (`CatchExecution`, `actor`) when
/// eligible; tape: one `powf` from [`execution_chance`].
pub fn resolve<M: Math>(
    math: &mut M,
    opportunity: &CatchOpportunity,
    skill: &CatchAttributes,
    random: &mut SplitMix64,
    actor: i32,
    recorder: DrawRecorder<'_>,
) -> bool {
    if !opportunity.eligible {
        return false;
    }
    let hands = finite_clamp(skill.hands, 0.0, 1.0, 0.0);
    let tracking = finite_clamp(skill.tracking, 0.0, 1.0, 0.84);
    let quality = if opportunity.quality.is_finite() {
        clamp_cs(opportunity.quality, 0.0, 1.0)
    } else {
        0.0
    };
    let chance = execution_chance(math, hands, tracking, quality);
    let roll = random.next_unit_interval(DrawSite::CatchExecution, actor, recorder);
    roll < f64::from(chance)
}

/// `ExecutionChance`.
pub fn execution_chance<M: Math>(math: &mut M, hands: f32, tracking: f32, quality: f32) -> f32 {
    let hands_factor = clamp_cs(hands * 1.15, 0.0, 0.98);
    let placement = 0.62 + 0.38 * math.powf(clamp_cs(quality, 0.0, 1.0), 0.35);
    let tracking_factor = 0.88 + 0.12 * clamp_cs(tracking, 0.0, 1.0);
    clamp_cs(hands_factor * placement * tracking_factor, 0.0, 0.98)
}

fn classify(ball_height: f32, receiver_speed: f32, alignment: f32, height: f32) -> CatchKind {
    let knee_height = height * 0.32;
    let shoulder_height = height * 0.92;
    if ball_height <= knee_height {
        return CatchKind::Low;
    }
    if ball_height >= shoulder_height {
        return if receiver_speed >= RUNNING_SPEED_METERS_PER_SECOND
            && alignment >= OVER_SHOULDER_ALIGNMENT
        {
            CatchKind::OverShoulder
        } else {
            CatchKind::High
        };
    }
    if receiver_speed >= RUNNING_SPEED_METERS_PER_SECOND {
        CatchKind::Running
    } else {
        CatchKind::Standing
    }
}

fn finite_clamp(value: f32, minimum: f32, maximum: f32, fallback: f32) -> f32 {
    if value.is_finite() {
        clamp_cs(value, minimum, maximum)
    } else {
        fallback
    }
}

fn is_bounded(v: Vec3, maximum: f32) -> bool {
    v.is_finite() && v.x.abs() <= maximum && v.y.abs() <= maximum && v.z.abs() <= maximum
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::math::LibmMath;

    fn receiver(velocity: Vec3) -> PlayerSnapshot {
        PlayerSnapshot {
            player_id: 2,
            position: Vec3::ZERO,
            velocity,
            heading: 0.0,
        }
    }

    fn chest_high(velocity: Vec3) -> CatchOpportunity {
        let r = receiver(Vec3::ZERO);
        check(
            &mut LibmMath,
            Vec3::new(0.73, 0.1, 1.21),
            Vec3::new(0.47, 0.1, 1.19),
            velocity,
            &r,
            &r,
            &PhysicalProperties::WIDE_RECEIVER,
            &CatchAttributes::REFERENCE,
        )
    }

    #[test]
    fn eligible_attempt_draws_once_and_ineligible_never() {
        let ok = chest_high(Vec3::new(-16.0, 0.0, -1.0));
        assert!(ok.eligible, "{ok:?}");
        assert_eq!(ok.kind, CatchKind::Standing);
        let fast = chest_high(Vec3::new(-40.0, 0.0, 0.0));
        assert_eq!(fast.reason, CatchReason::TooFast);

        let mut draws = 0;
        let mut count = |_: DrawSite, _: i32, _: u64| draws += 1;
        let mut rng = SplitMix64::new(3);
        let skill = &CatchAttributes::REFERENCE;
        resolve(&mut LibmMath, &fast, skill, &mut rng, 2, Some(&mut count));
        resolve(&mut LibmMath, &ok, skill, &mut rng, 2, Some(&mut count));
        assert_eq!(draws, 1);
    }

    #[test]
    fn unbounded_or_invalid_input_is_no_opportunity() {
        let r = receiver(Vec3::ZERO);
        let bad = PlayerSnapshot {
            heading: f64::NAN,
            ..r
        };
        let far = Vec3::new(20_000.0, 0.0, 1.0);
        let props = &PhysicalProperties::WIDE_RECEIVER;
        let skill = &CatchAttributes::REFERENCE;
        let m = &mut LibmMath;
        assert_eq!(
            check(m, far, Vec3::ZERO, Vec3::ZERO, &r, &r, props, skill),
            NO_OPPORTUNITY
        );
        assert_eq!(
            check(
                m,
                Vec3::ZERO,
                Vec3::ZERO,
                Vec3::ZERO,
                &bad,
                &r,
                props,
                skill
            ),
            NO_OPPORTUNITY
        );
    }
}
