// SPDX-License-Identifier: Apache-2.0
//! Port of `Sim/Passing/Quarterback.cs`: `PreparationTicks`, `EstimateFlightSeconds` and `Plan`'s bounded launch-velocity search for a pass style,
//! receiver lead by committed velocity, the infeasible best-approximation fallback and seeded skill
//! dispersion. Expression shapes and widths follow the C# exactly (f32 unless C# widens to double);
//! transcendentals come from `M: Math` (D-069) and draws go through [`SplitMix64`] with the C#
//! `DrawSite`s (D-039). Ball flight predictions reuse [`crate::ball`]. Nothing allocates.
//!
//! Tape order per plan: `cos`/`sin` (f64) for the fallback direction and each orientation penalty;
//! `tanf` touch then lob per style-time solve; `cosf`/`sinf` per best-approximation launch; then
//! the nine dispersion draws and `cosf`/`sinf`(/`tanf`) of yaw (and pitch).

use crate::ball::{self, BallError, FootballProperties};
use crate::math::Math;
use crate::num::{Vec2, Vec3, clamp_cs, max_csf, min_csf, sqrt, sqrtf};
use crate::possession::PlayerSnapshot;
use crate::rng::{DrawRecorder, DrawSite, SplitMix64};

const MINIMUM_RELEASE_SECONDS: f32 = 0.16;
const MAXIMUM_RELEASE_SECONDS: f32 = 0.48;
const MAXIMUM_PLACEMENT_METERS: f32 = 4.0;
const MAXIMUM_FLIGHT_SECONDS: f32 = 8.0;
const TOUCH_LAUNCH_RADIANS: f32 = 0.384;
const LOB_LAUNCH_RADIANS: f32 = 0.698;
const TOUCH_BASE_SECONDS: f32 = 0.27;
const TOUCH_SECONDS_PER_METER: f32 = 0.037;
const LOB_BASE_SECONDS: f32 = 0.46;
const LOB_SECONDS_PER_METER: f32 = 0.044;
const DRIVEN_ARC_BLEND_START_METERS: f32 = 13.0;
const DRIVEN_ARC_BLEND_END_METERS: f32 = 30.0;
const REFERENCE_ARM_METERS_PER_SECOND: f32 = 30.0;
const SPEED_TOLERANCE: f32 = 0.002;
const HIT_TOLERANCE_METERS: f32 = 0.35;
const MAXIMUM_BALL_SPEED_METERS_PER_SECOND: f32 = 50.0;
#[allow(clippy::excessive_precision)] // the C# literal, rounded to f32 the same way
const GOLDEN_RATIO: f32 = 0.618_033_988_75;
const VELOCITY_ITERATIONS: i32 = 9;
const MINIMUM_TIME_ITERATIONS: i32 = 18;
const FEASIBLE_TIME_ITERATIONS: i32 = 14;
const GOLDEN_SECTION_ITERATIONS: i32 = 13;
const APPROXIMATION_SAMPLES: i32 = 17;
const APPROXIMATION_REFINEMENTS: i32 = 2;

/// `PassStyle` (same order as C#).
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum PassStyle {
    Touch,
    Bullet,
    Lob,
}

/// `QuarterbackAttributes`.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct QuarterbackAttributes {
    pub maximum_throw_meters_per_second: f32,
    pub accuracy: f32,
    pub release_speed: f32,
    pub footwork: f32,
    pub mechanics: f32,
    pub moving_accuracy: f32,
    pub moving_strength: f32,
    pub orientation_sensitivity: f32,
    pub anticipation: f32,
}

impl QuarterbackAttributes {
    pub const REFERENCE: Self = Self {
        maximum_throw_meters_per_second: 30.0,
        accuracy: 0.85,
        release_speed: 0.75,
        footwork: 0.8,
        mechanics: 0.8,
        moving_accuracy: 0.65,
        moving_strength: 0.8,
        orientation_sensitivity: 0.55,
        anticipation: 0.9,
    };

    /// `Validate`. NaN fails every range, as in C#.
    pub fn validate(&self) -> Result<(), QuarterbackError> {
        let unit = [
            self.accuracy,
            self.release_speed,
            self.footwork,
            self.mechanics,
            self.moving_accuracy,
            self.moving_strength,
            self.orientation_sensitivity,
            self.anticipation,
        ];
        if (12.0..=42.0).contains(&self.maximum_throw_meters_per_second)
            && unit.iter().all(|v| (0.0..=1.0).contains(v))
        {
            Ok(())
        } else {
            Err(QuarterbackError::Skill)
        }
    }
}

/// `ThrowPlan`.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct ThrowPlan {
    pub aim: Vec3,
    pub velocity: Vec3,
    pub landing: Vec3,
    pub reachable: bool,
}

/// Which C# argument check failed.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum QuarterbackError {
    Skill,
    Pose,
    Geometry,
    Preference,
    StepSeconds,
    HalfExtents,
    Target,
    Ball(BallError),
    TickRate,
}

impl From<BallError> for QuarterbackError {
    fn from(e: BallError) -> Self {
        Self::Ball(e)
    }
}

/// The pass request half of the C# `Plan` signature.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct ThrowRequest {
    pub origin: Vec3,
    pub target: Vec3,
    pub placement: Vec2,
    pub style: PassStyle,
    pub velocity_preference: f32,
    pub pressure_factor: f32,
    pub full_field_dispersion_scale: f32,
}

/// `PreparationTicks`: the release windup, `max(1, ceil(seconds * rate))`.
pub fn preparation_ticks(
    skill: &QuarterbackAttributes,
    tick_rate_hz: i32,
) -> Result<i32, QuarterbackError> {
    skill.validate()?;
    if !(1..=1000).contains(&tick_rate_hz) {
        return Err(QuarterbackError::TickRate);
    }
    let seconds = MAXIMUM_RELEASE_SECONDS
        - (MAXIMUM_RELEASE_SECONDS - MINIMUM_RELEASE_SECONDS) * skill.release_speed;
    // `Math.Ceiling` of the f32 product widened to double; the value is in (0, 480].
    let product = f64::from(seconds * tick_rate_hz as f32);
    let truncated = product as i32;
    let ceiling = truncated + i32::from(f64::from(truncated) < product);
    Ok(ceiling.max(1))
}

/// `EstimateFlightSeconds`: the drag-inclusive flight time `Plan` would solve for `aim` at full
/// arm strength, clamped to [0.12, 8] s. Tape: `cos`/`sin` (f64) of heading 0, then the
/// trajectory solve's calls. Like C#, nothing is validated.
#[allow(clippy::too_many_arguments)] // mirrors the C# signature plus the math source
pub fn estimate_flight_seconds<M: Math>(
    math: &mut M,
    origin: Vec3,
    aim: Vec3,
    style: PassStyle,
    velocity_preference: f32,
    skill: &QuarterbackAttributes,
    ball: &FootballProperties,
    dt: f32,
) -> Result<f32, QuarterbackError> {
    let preference = clamp_cs(velocity_preference, -1.0, 1.0);
    let fallback = fallback_direction(math, 0.0, origin, aim);
    let solution = build_trajectory(
        math,
        origin,
        aim,
        skill.maximum_throw_meters_per_second,
        style,
        preference,
        ball,
        dt,
        fallback,
    )?;
    Ok(clamp_cs(solution.seconds, 0.12, MAXIMUM_FLIGHT_SECONDS))
}

/// `Quarterback.Plan`.
#[allow(clippy::too_many_arguments)] // mirrors the C# signature plus the math source and recorder
pub fn plan<M: Math>(
    math: &mut M,
    quarterback: &PlayerSnapshot,
    receiver: Option<&PlayerSnapshot>,
    request: &ThrowRequest,
    skill: &QuarterbackAttributes,
    ball: &FootballProperties,
    half_extents: Vec2,
    dt: f32,
    random: &mut SplitMix64,
    mut recorder: DrawRecorder<'_>,
) -> Result<ThrowPlan, QuarterbackError> {
    skill.validate()?;
    ball.validate()?;
    let &ThrowRequest {
        origin,
        target,
        placement,
        style,
        velocity_preference,
        pressure_factor,
        full_field_dispersion_scale,
    } = request;
    if !quarterback.is_valid() || receiver.is_some_and(|r| !r.is_valid()) {
        return Err(QuarterbackError::Pose);
    }
    if !origin.is_finite()
        || !target.is_finite()
        || !placement.x.is_finite()
        || !placement.y.is_finite()
    {
        return Err(QuarterbackError::Geometry);
    }
    if !velocity_preference.is_finite() {
        return Err(QuarterbackError::Preference);
    }
    if !dt.is_finite() || dt <= 0.0 || dt > 0.25 {
        return Err(QuarterbackError::StepSeconds);
    }
    if !half_extents.x.is_finite()
        || !half_extents.y.is_finite()
        || half_extents.x <= 0.0
        || half_extents.y <= 0.0
    {
        return Err(QuarterbackError::HalfExtents);
    }

    let preference = clamp_cs(velocity_preference, -1.0, 1.0);
    let requested = target + placement_offset(placement);
    if !requested.is_finite() {
        return Err(QuarterbackError::Target);
    }

    let heading = quarterback.heading;
    let movement = min_csf(horizontal_speed(quarterback.velocity) / 8.0, 1.5);
    let lead_factor = 0.55 + 0.45 * skill.anticipation;
    let fallback = fallback_direction(math, heading, origin, requested);

    let mut aim = requested;
    let penalty = orientation_penalty(math, heading, origin, aim);
    let budget = skill_speed_budget(skill, movement, penalty);
    let mut solution = build_trajectory(
        math, origin, aim, budget, style, preference, ball, dt, fallback,
    )?;

    if let Some(receiver) = receiver {
        let receiver_velocity = Vec3::new(receiver.velocity.x, receiver.velocity.y, 0.0);
        if !solution.feasible {
            let estimate = max_csf(
                solution.seconds,
                min_csf(
                    horizontal_distance(origin, requested) / nominal_horizontal_speed(style),
                    2.0,
                ),
            );
            let lead = receiver_velocity * (estimate * lead_factor);
            let next_aim = requested + lead;
            if next_aim.is_finite() {
                aim = next_aim;
                let penalty = orientation_penalty(math, heading, origin, aim);
                let budget = skill_speed_budget(skill, movement, penalty);
                solution = build_trajectory(
                    math, origin, aim, budget, style, preference, ball, dt, fallback,
                )?;
            }
        } else {
            for _ in 0..3 {
                if !solution.feasible {
                    break;
                }
                let lead = receiver_velocity * (solution.seconds * lead_factor);
                let next_aim = requested + lead;
                if !next_aim.is_finite() || next_aim.distance(aim) <= 0.01 {
                    break;
                }
                aim = next_aim;
                let penalty = orientation_penalty(math, heading, origin, aim);
                let budget = skill_speed_budget(skill, movement, penalty);
                solution = build_trajectory(
                    math, origin, aim, budget, style, preference, ball, dt, fallback,
                )?;
            }
        }
    }

    let within_bounds =
        aim.x.abs() <= half_extents.x + 0.001 && aim.y.abs() <= half_extents.y + 0.001;
    let reachable = solution.feasible && within_bounds && aim.z >= 0.0;
    let mut velocity = solution.velocity;
    if !reachable {
        let penalty = orientation_penalty(math, heading, origin, aim);
        let budget = skill_speed_budget(skill, movement, penalty);
        velocity = best_approximation(math, origin, aim, budget, ball, half_extents, dt, fallback)?;
    }

    let penalty = orientation_penalty(math, heading, origin, aim);
    let aim_distance = horizontal_distance(origin, aim);
    let spread = Spread {
        movement,
        orientation_penalty: penalty,
        distance_meters: aim_distance,
        style,
        pressure_factor,
        full_field_dispersion_scale,
        actor: quarterback.player_id,
    };
    velocity = disperse(math, velocity, skill, &spread, random, &mut recorder);
    velocity = clamp_speed(velocity, skill_speed_budget(skill, movement, penalty));
    if !velocity.is_finite() {
        velocity = fallback * min_csf(1.0, skill.maximum_throw_meters_per_second);
    }

    let mut landing = ball::predict_landing(origin, velocity, ball, half_extents, dt)?;
    if !landing.is_finite() {
        landing = origin;
    }
    Ok(ThrowPlan {
        aim,
        velocity,
        landing,
        reachable,
    })
}

/// `PlacementOffset`: clamps the requested offset to 4 m, in double precision.
fn placement_offset(placement: Vec2) -> Vec3 {
    let x = f64::from(placement.x);
    let y = f64::from(placement.y);
    let length = sqrt(x * x + y * y);
    if length <= f64::from(MAXIMUM_PLACEMENT_METERS) {
        return Vec3::new(placement.x, placement.y, 0.0);
    }
    let scale = f64::from(MAXIMUM_PLACEMENT_METERS) / length;
    Vec3::new((x * scale) as f32, (y * scale) as f32, 0.0)
}

fn skill_speed_budget(
    skill: &QuarterbackAttributes,
    movement: f32,
    orientation_penalty: f32,
) -> f32 {
    let moving_factor = 1.0 - 0.15 * movement * (1.0 - skill.moving_strength);
    let orientation_factor = 1.0 - 0.10 * orientation_penalty * skill.orientation_sensitivity;
    skill.maximum_throw_meters_per_second * max_csf(moving_factor * orientation_factor, 0.55)
}

fn nominal_horizontal_speed(style: PassStyle) -> f32 {
    match style {
        PassStyle::Bullet => 24.0,
        PassStyle::Lob => 11.0,
        PassStyle::Touch => 17.0,
    }
}

fn facing<M: Math>(math: &mut M, heading: f64) -> Vec2 {
    let x = math.cos(heading) as f32;
    Vec2::new(x, math.sin(heading) as f32)
}

fn orientation_penalty<M: Math>(math: &mut M, heading: f64, origin: Vec3, aim: Vec3) -> f32 {
    let facing = facing(math, heading);
    let direction = planar_direction(origin, aim);
    if direction.length_squared() <= 0.000001 {
        return 0.0;
    }
    let alignment = clamp_cs(facing.dot(direction), -1.0, 1.0);
    (1.0 - alignment) * 0.5
}

fn fallback_direction<M: Math>(math: &mut M, heading: f64, origin: Vec3, aim: Vec3) -> Vec3 {
    let facing = facing(math, heading);
    let direction = planar_direction(origin, aim);
    if direction.length_squared() > 0.000001 {
        return Vec3::new(direction.x, direction.y, 0.0);
    }
    Vec3::new(facing.x, facing.y, 0.0)
}

fn planar_direction(origin: Vec3, aim: Vec3) -> Vec2 {
    let x = f64::from(aim.x) - f64::from(origin.x);
    let y = f64::from(aim.y) - f64::from(origin.y);
    let length = sqrt(x * x + y * y);
    if !length.is_finite() || length <= 1e-9 {
        return Vec2::ZERO;
    }
    Vec2::new((x / length) as f32, (y / length) as f32)
}

/// `FlightSolution`. `error` defaults to 0 where C# omits it.
#[derive(Clone, Copy)]
struct FlightSolution {
    velocity: Vec3,
    seconds: f32,
    feasible: bool,
    error: f32,
}

impl FlightSolution {
    fn new(velocity: Vec3, seconds: f32, feasible: bool) -> Self {
        Self {
            velocity,
            seconds,
            feasible,
            error: 0.0,
        }
    }

    fn speed(&self) -> f32 {
        self.velocity.length()
    }

    fn within(&self, speed_budget: f32) -> bool {
        self.feasible && self.speed() <= speed_budget * (1.0 + SPEED_TOLERANCE)
    }

    /// `Within(budget) && Error <= HitTolerance`, written out where C# spells it with `Speed`.
    fn fits(&self, speed_budget: f32) -> bool {
        self.speed() <= speed_budget * (1.0 + SPEED_TOLERANCE) && self.error <= HIT_TOLERANCE_METERS
    }
}

#[allow(clippy::too_many_arguments)] // mirrors the C# signature plus the math source
fn build_trajectory<M: Math>(
    math: &mut M,
    origin: Vec3,
    aim: Vec3,
    speed_budget: f32,
    style: PassStyle,
    preference: f32,
    ball: &FootballProperties,
    dt: f32,
    fallback_direction: Vec3,
) -> Result<FlightSolution, QuarterbackError> {
    let horizontal_distance = horizontal_distance(origin, aim);
    let vertical_distance = aim.z - origin.z;
    if horizontal_distance <= 0.01 && vertical_distance.abs() <= 0.01 {
        return Ok(FlightSolution::new(
            fallback_direction * min_csf(2.0, speed_budget),
            dt,
            false,
        ));
    }

    let gravity = max_csf(ball.gravity_meters_per_second_squared, 0.001);
    let floor_seconds = max_csf(dt, horizontal_distance / max_csf(speed_budget, 0.001));
    if !floor_seconds.is_finite() || floor_seconds > MAXIMUM_FLIGHT_SECONDS {
        return Ok(FlightSolution::new(
            fallback_direction * speed_budget,
            dt,
            false,
        ));
    }

    let optimum_seconds =
        sqrtf(2.0 * max_csf(max_csf(horizontal_distance, vertical_distance.abs()), 0.05) / gravity);
    let mut ceiling_seconds = min_csf(
        MAXIMUM_FLIGHT_SECONDS,
        max_csf(optimum_seconds * 2.4, floor_seconds + 2.0 * dt),
    );
    if ceiling_seconds <= floor_seconds {
        ceiling_seconds = floor_seconds + dt;
    }

    let floor_solution = required_velocity(origin, aim, floor_seconds, ball, dt)?;
    let ceiling_solution = required_velocity(origin, aim, ceiling_seconds, ball, dt)?;

    let mut best = if floor_solution.within(speed_budget) {
        floor_solution
    } else if ceiling_solution.within(speed_budget) {
        ceiling_solution
    } else if floor_solution.error <= ceiling_solution.error {
        floor_solution
    } else {
        ceiling_solution
    };
    let mut best_speed = best.speed();
    let mut left = floor_seconds;
    let mut right = ceiling_seconds;
    let mut i = 0;
    while i < GOLDEN_SECTION_ITERATIONS && right - left > 0.0005 {
        let first = right - GOLDEN_RATIO * (right - left);
        let second = left + GOLDEN_RATIO * (right - left);
        let first_solution = required_velocity(origin, aim, first, ball, dt)?;
        let second_solution = required_velocity(origin, aim, second, ball, dt)?;
        if first_solution.speed() < best_speed && first_solution.error <= HIT_TOLERANCE_METERS {
            best = first_solution;
            best_speed = first_solution.speed();
        }
        if second_solution.speed() < best_speed && second_solution.error <= HIT_TOLERANCE_METERS {
            best = second_solution;
            best_speed = second_solution.speed();
        }
        if first_solution.speed() <= second_solution.speed() {
            right = second;
        } else {
            left = first;
        }
        i += 1;
    }

    if best.speed() > speed_budget * (1.0 + SPEED_TOLERANCE) || best.error > HIT_TOLERANCE_METERS {
        return Ok(FlightSolution::new(best.velocity, best.seconds, false));
    }

    let mut minimum_seconds = best.seconds;
    if floor_solution.fits(speed_budget) {
        minimum_seconds = floor_seconds;
    } else {
        let mut lower = floor_seconds;
        let mut upper = minimum_seconds;
        let mut i = 0;
        while i < MINIMUM_TIME_ITERATIONS && upper - lower > 0.0002 {
            let middle = (lower + upper) * 0.5;
            let candidate = required_velocity(origin, aim, middle, ball, dt)?;
            if candidate.fits(speed_budget) {
                upper = middle;
            } else {
                lower = middle;
            }
            i += 1;
        }
        minimum_seconds = upper;
    }

    let arc_seconds = sqrtf(2.0 * max_csf(horizontal_distance, 0.1) / gravity);
    let mut style_seconds = style_flight_seconds(
        math,
        style,
        minimum_seconds,
        speed_budget,
        horizontal_distance,
        vertical_distance,
        gravity,
        arc_seconds,
        preference,
    );
    style_seconds = clamp_cs(
        style_seconds,
        minimum_seconds,
        max_csf(minimum_seconds, MAXIMUM_FLIGHT_SECONDS),
    );
    let mut desired = required_velocity(origin, aim, style_seconds, ball, dt)?;
    if !desired.within(speed_budget) || desired.error > HIT_TOLERANCE_METERS {
        if style_seconds > best.seconds {
            let mut lower = best.seconds;
            let mut upper = style_seconds;
            let mut i = 0;
            while i < FEASIBLE_TIME_ITERATIONS && upper - lower > 0.0002 {
                let middle = (lower + upper) * 0.5;
                let candidate = required_velocity(origin, aim, middle, ball, dt)?;
                if candidate.within(speed_budget) && candidate.error <= HIT_TOLERANCE_METERS {
                    lower = middle;
                } else {
                    upper = middle;
                }
                i += 1;
            }
            desired = required_velocity(origin, aim, lower, ball, dt)?;
        } else {
            desired = required_velocity(origin, aim, minimum_seconds, ball, dt)?;
        }
    }

    let feasible = desired.within(speed_budget) && desired.error <= HIT_TOLERANCE_METERS;
    Ok(FlightSolution::new(
        desired.velocity,
        desired.seconds,
        feasible,
    ))
}

#[allow(clippy::too_many_arguments)] // mirrors the C# signature plus the math source
fn style_flight_seconds<M: Math>(
    math: &mut M,
    style: PassStyle,
    minimum_seconds: f32,
    speed_budget: f32,
    horizontal_distance: f32,
    vertical_distance: f32,
    gravity: f32,
    arc_seconds: f32,
    preference: f32,
) -> f32 {
    let bias = 1.0 - 0.10 * preference;
    let arm_scale = clamp_cs(
        1.0 + 0.5 * (REFERENCE_ARM_METERS_PER_SECOND / max_csf(speed_budget, 1.0) - 1.0),
        0.9,
        1.15,
    );
    let arc_blend = smooth_step(
        DRIVEN_ARC_BLEND_START_METERS,
        DRIVEN_ARC_BLEND_END_METERS,
        horizontal_distance,
    );
    let touch_arc = flight_seconds_for_elevation(
        math,
        horizontal_distance,
        vertical_distance,
        TOUCH_LAUNCH_RADIANS,
        gravity,
        arc_seconds * 0.62,
    );
    let touch_driven =
        (TOUCH_BASE_SECONDS + TOUCH_SECONDS_PER_METER * horizontal_distance) * arm_scale;
    let touch_seconds = max_csf(
        minimum_seconds,
        (touch_driven + (touch_arc - touch_driven) * arc_blend) * bias,
    );
    let budget_scale = clamp_cs(speed_budget / 30.0, 0.55, 1.15);
    let bullet_target_speed = clamp_cs(19.5 + horizontal_distance * 0.22, 19.5, 26.0)
        * budget_scale
        * (1.0 + 0.08 * preference);
    let bullet_seconds = clamp_cs(
        horizontal_distance / max_csf(bullet_target_speed, 1.0),
        minimum_seconds,
        max_csf(minimum_seconds, touch_seconds * 0.82),
    );
    let lob_arc = flight_seconds_for_elevation(
        math,
        horizontal_distance,
        vertical_distance,
        LOB_LAUNCH_RADIANS,
        gravity,
        arc_seconds * 0.95,
    );
    let lob_driven = (LOB_BASE_SECONDS + LOB_SECONDS_PER_METER * horizontal_distance) * arm_scale;
    match style {
        PassStyle::Bullet => max_csf(
            minimum_seconds,
            bullet_seconds * (1.0 + 0.08 * max_csf(0.0, -preference)),
        ),
        PassStyle::Touch => touch_seconds,
        PassStyle::Lob => max_csf(
            touch_seconds * 1.2,
            (lob_driven + (lob_arc - lob_driven) * arc_blend) * bias,
        ),
    }
}

fn smooth_step(edge0: f32, edge1: f32, value: f32) -> f32 {
    let t = clamp_cs((value - edge0) / (edge1 - edge0), 0.0, 1.0);
    t * t * (3.0 - 2.0 * t)
}

fn flight_seconds_for_elevation<M: Math>(
    math: &mut M,
    horizontal_distance: f32,
    vertical_distance: f32,
    elevation_radians: f32,
    gravity: f32,
    fallback_seconds: f32,
) -> f32 {
    let rise = horizontal_distance * math.tanf(elevation_radians) - vertical_distance;
    if rise > 0.01 {
        sqrtf(2.0 * rise / gravity)
    } else {
        fallback_seconds
    }
}

fn required_velocity(
    origin: Vec3,
    aim: Vec3,
    seconds: f32,
    ball: &FootballProperties,
    dt: f32,
) -> Result<FlightSolution, QuarterbackError> {
    if !seconds.is_finite() || seconds <= 0.0 {
        return Ok(FlightSolution::new(Vec3::ZERO, max_csf(seconds, dt), false));
    }

    let delta = aim - origin;
    let inverse_seconds = 1.0 / seconds;
    let mut velocity = Vec3::new(
        delta.x * inverse_seconds,
        delta.y * inverse_seconds,
        delta.z * inverse_seconds + 0.5 * ball.gravity_meters_per_second_squared * seconds,
    );
    let mut error = f32::MAX;
    for _ in 0..VELOCITY_ITERATIONS {
        if !velocity.is_finite() || velocity.length() > MAXIMUM_BALL_SPEED_METERS_PER_SECOND {
            return Ok(FlightSolution::new(velocity, seconds, false));
        }
        let predicted = ball::predict_position(origin, velocity, ball, dt, seconds)?;
        if !predicted.is_finite() || !velocity.is_finite() {
            return Ok(FlightSolution::new(Vec3::ZERO, seconds, false));
        }
        let residual = aim - predicted;
        error = residual.length();
        if error <= 0.005 {
            break;
        }
        velocity += residual * (0.85 * inverse_seconds);
        if velocity.length() > MAXIMUM_BALL_SPEED_METERS_PER_SECOND {
            return Ok(FlightSolution::new(velocity, seconds, false));
        }
    }

    if !velocity.is_finite() || error > 0.005 {
        if !velocity.is_finite() || velocity.length() > MAXIMUM_BALL_SPEED_METERS_PER_SECOND {
            return Ok(FlightSolution::new(Vec3::ZERO, seconds, false));
        }
        let final_position = ball::predict_position(origin, velocity, ball, dt, seconds)?;
        error = if final_position.is_finite() {
            final_position.distance(aim)
        } else {
            f32::MAX
        };
    }

    Ok(FlightSolution {
        velocity,
        seconds,
        feasible: error <= HIT_TOLERANCE_METERS,
        error,
    })
}

#[allow(clippy::too_many_arguments)] // mirrors the C# signature plus the math source
fn best_approximation<M: Math>(
    math: &mut M,
    origin: Vec3,
    aim: Vec3,
    speed_budget: f32,
    ball: &FootballProperties,
    half_extents: Vec2,
    dt: f32,
    fallback_direction: Vec3,
) -> Result<Vec3, QuarterbackError> {
    let mut planar = planar_direction(origin, aim);
    if planar.length_squared() <= 0.000001 {
        planar = Vec2::new(fallback_direction.x, fallback_direction.y);
    }
    if planar.length_squared() <= 0.000001 {
        planar = Vec2::new(1.0, 0.0);
    } else {
        planar = planar.normalize();
    }

    let mut best_angle = 0.6f32;
    let mut best_distance = f32::MAX;
    let mut lower = -0.35f32;
    let mut upper = 1.48f32;
    for _ in 0..=APPROXIMATION_REFINEMENTS {
        let step = (upper - lower) / (APPROXIMATION_SAMPLES - 1) as f32;
        for i in 0..APPROXIMATION_SAMPLES {
            let angle = lower + step * i as f32;
            let velocity = launch_at_angle(math, planar, speed_budget, angle);
            let landing = ball::predict_landing(origin, velocity, ball, half_extents, dt)?;
            if !landing.is_finite() {
                continue;
            }
            let distance = landing.distance(aim);
            if distance < best_distance {
                best_distance = distance;
                best_angle = angle;
            }
        }
        lower = max_csf(-0.35, best_angle - step * 2.0);
        upper = min_csf(1.48, best_angle + step * 2.0);
    }

    Ok(launch_at_angle(math, planar, speed_budget, best_angle))
}

fn launch_at_angle<M: Math>(
    math: &mut M,
    direction: Vec2,
    speed: f32,
    elevation_radians: f32,
) -> Vec3 {
    let horizontal = speed * math.cosf(elevation_radians);
    Vec3::new(
        direction.x * horizontal,
        direction.y * horizontal,
        speed * math.sinf(elevation_radians),
    )
}

/// `Disperse`'s scalar inputs.
struct Spread {
    movement: f32,
    orientation_penalty: f32,
    distance_meters: f32,
    style: PassStyle,
    pressure_factor: f32,
    full_field_dispersion_scale: f32,
    actor: i32,
}

fn disperse<M: Math>(
    math: &mut M,
    velocity: Vec3,
    skill: &QuarterbackAttributes,
    s: &Spread,
    random: &mut SplitMix64,
    recorder: &mut DrawRecorder<'_>,
) -> Vec3 {
    let speed = velocity.length();
    if speed <= 0.0001 {
        return velocity;
    }

    let base_sigma = (1.0 - skill.accuracy) * 0.044 + (1.0 - skill.mechanics) * 0.014 + 0.0006;
    let movement_sigma = min_csf(s.movement, 1.5)
        * (1.0 - skill.moving_accuracy)
        * 0.068
        * (1.25 - 0.5 * skill.footwork);
    let stationary_scale = if s.movement < 0.25 { 0.45 } else { 1.0 };
    let orientation_sigma =
        s.orientation_penalty * skill.orientation_sensitivity * 0.048 * stationary_scale;
    let distance_sigma = min_csf(s.distance_meters / 35.0, 1.6) * 0.0075;
    let pressure_sigma = clamp_cs(s.pressure_factor, 0.0, 1.0) * 0.044;
    let style_factor = match s.style {
        PassStyle::Bullet => 0.88,
        PassStyle::Lob => 1.18,
        PassStyle::Touch => 1.0,
    };
    let sigma = ((base_sigma + movement_sigma + orientation_sigma + distance_sigma)
        * s.full_field_dispersion_scale
        + pressure_sigma)
        * style_factor;

    let yaw = bounded_normal(random, DrawSite::QbDispersionYaw, s.actor, recorder) * sigma;
    let pitch =
        bounded_normal(random, DrawSite::QbDispersionPitch, s.actor, recorder) * sigma * 0.56;
    let moving_speed_sigma = min_csf(s.movement, 1.5) * (1.0 - skill.moving_accuracy) * 0.012;
    let speed_error = bounded_normal(random, DrawSite::QbDispersionSpeed, s.actor, recorder)
        * (0.005 + 0.018 * (1.0 - skill.mechanics) + moving_speed_sigma);

    let yaw_cosine = math.cosf(yaw);
    let yaw_sine = math.sinf(yaw);
    let mut rotated = Vec3::new(
        velocity.x * yaw_cosine - velocity.y * yaw_sine,
        velocity.x * yaw_sine + velocity.y * yaw_cosine,
        velocity.z,
    );
    let horizontal = sqrtf(rotated.x * rotated.x + rotated.y * rotated.y);
    if horizontal > 0.0001 {
        rotated.z += math.tanf(pitch) * horizontal;
    }

    let length = rotated.length();
    if length <= 0.0001 || !length.is_finite() {
        return velocity;
    }
    let dispersed_speed = speed * (1.0 + speed_error);
    rotated * (dispersed_speed / length)
}

/// `BoundedNormal`: three unit intervals summed in double, `(float)((sum - 1.5) * 2)`.
fn bounded_normal(
    random: &mut SplitMix64,
    site: DrawSite,
    actor: i32,
    recorder: &mut DrawRecorder<'_>,
) -> f32 {
    let mut draw = || random.next_unit_interval(site, actor, reborrow(recorder));
    let sum = draw() + draw() + draw();
    ((sum - 1.5) * 2.0) as f32
}

/// Reborrows the recorder for one draw (shortening the trait object's lifetime).
fn reborrow<'a>(recorder: &'a mut DrawRecorder<'_>) -> DrawRecorder<'a> {
    match recorder {
        Some(record) => Some(&mut **record),
        None => None,
    }
}

fn clamp_speed(velocity: Vec3, maximum: f32) -> Vec3 {
    let speed = velocity.length();
    if !speed.is_finite() || speed <= maximum || speed <= 0.0001 {
        return velocity;
    }
    velocity * (maximum / speed)
}

fn horizontal_distance(first: Vec3, second: Vec3) -> f32 {
    let x = f64::from(second.x) - f64::from(first.x);
    let y = f64::from(second.y) - f64::from(first.y);
    sqrt(x * x + y * y) as f32
}

fn horizontal_speed(velocity: Vec3) -> f32 {
    sqrtf(velocity.x * velocity.x + velocity.y * velocity.y)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::math::LibmMath;

    fn qb() -> PlayerSnapshot {
        PlayerSnapshot {
            player_id: 1,
            position: Vec3::ZERO,
            velocity: Vec3::ZERO,
            heading: 0.0,
        }
    }

    fn request(target: Vec3) -> ThrowRequest {
        ThrowRequest {
            origin: Vec3::new(0.0, 0.0, 1.9),
            target,
            placement: Vec2::ZERO,
            style: PassStyle::Touch,
            velocity_preference: 0.0,
            pressure_factor: 0.0,
            full_field_dispersion_scale: 1.0,
        }
    }

    fn run(target: Vec3, draws: &mut usize) -> Result<ThrowPlan, QuarterbackError> {
        let mut count = |_: DrawSite, _: i32, _: u64| *draws += 1;
        plan(
            &mut LibmMath,
            &qb(),
            None,
            &request(target),
            &QuarterbackAttributes::REFERENCE,
            &FootballProperties::REFERENCE,
            Vec2::new(60.0, 26.65),
            1.0 / 60.0,
            &mut SplitMix64::new(9),
            Some(&mut count),
        )
    }

    #[test]
    fn short_throw_is_reachable_and_lands_near_the_target() {
        let mut draws = 0;
        let p = run(Vec3::new(9.0, 1.0, 1.3), &mut draws).unwrap();
        assert!(p.reachable);
        assert_eq!(draws, 9);
        assert!(
            p.landing.distance(Vec3::new(9.0, 1.0, 0.086)) < 4.0,
            "{p:?}"
        );
    }

    #[test]
    fn preparation_ticks_round_up_the_windup() {
        let skill = QuarterbackAttributes::REFERENCE;
        // 0.48 - 0.32 * 0.75 = 0.24 s (f32 0.24000001) -> ceil(14.400001) = 15.
        assert_eq!(preparation_ticks(&skill, 60), Ok(15));
        let instant = QuarterbackAttributes {
            release_speed: 1.0,
            ..skill
        };
        assert_eq!(preparation_ticks(&instant, 1), Ok(1));
        assert_eq!(
            preparation_ticks(&skill, 0),
            Err(QuarterbackError::TickRate)
        );
    }

    #[test]
    fn estimate_flight_seconds_is_clamped() {
        let math = &mut LibmMath;
        let skill = QuarterbackAttributes::REFERENCE;
        let ball = FootballProperties::REFERENCE;
        let origin = Vec3::new(0.0, 0.0, 1.9);
        let at = |m: &mut LibmMath, aim| {
            estimate_flight_seconds(
                m,
                origin,
                aim,
                PassStyle::Touch,
                0.0,
                &skill,
                &ball,
                1.0 / 60.0,
            )
            .unwrap()
        };
        let short = at(math, Vec3::new(2.0, 0.0, 1.3));
        let long = at(math, Vec3::new(30.0, 0.0, 1.3));
        assert!(
            (0.12..=8.0).contains(&short) && short < long,
            "{short} {long}"
        );
    }

    #[test]
    fn out_of_range_and_invalid_inputs() {
        let mut draws = 0;
        let p = run(Vec3::new(5.0, 29.0, 1.2), &mut draws).unwrap();
        assert!(!p.reachable);
        assert_eq!(
            run(Vec3::new(f32::NAN, 0.0, 0.0), &mut draws),
            Err(QuarterbackError::Geometry)
        );
    }
}
