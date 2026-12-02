// SPDX-License-Identifier: Apache-2.0
//! Pass release and per-tick catch arbitration (module 2.4c, D-075a).
//!
//! - [`release`] ports the throw path of `ContactRuntime.Release` as the full-field play runs it:
//!   origin at the throwing hand, the receiver lead from `PredictRouteVelocity` (play-frame
//!   `ReceiverRoutes.PredictForPlay` refined against [`quarterback::estimate_flight_seconds`]),
//!   QB pressure from the nearest opponent, `Quarterback.Plan` with the 2.28 full-field dispersion
//!   scale, then `FootballPhysics.Align` and the spiral spin. The throw-hit strip that precedes it
//!   belongs to the contact stage and is not ported; callers skip stripped releases.
//! - [`arbitrate_catch`] ports `PassingRuntime.AdvanceFree`'s lone-receiver arbitration: each
//!   receiver in slot order is checked against the tick's sweep (interpolated to the sweep end
//!   when the ball stopped early), the earliest eligible fraction wins with ties to the lower
//!   slot, and only the winner rolls. The full-field play uses `ContestedCatching` instead.
//!
//! Not ported yet: the drill `PassingRuntime.Release` lead (canonical `ReceiverRoutes.Predict`
//! over a nominal-speed horizon, lerped 0.7 toward the committed velocity), `ReceiverRoutes`
//! `Plan`/`PlanForPlay`/`Intercept`, and a release to a slot without an offense assignment
//! (canonical `Predict` with `RouteAt(seed)`). Nothing allocates.

use crate::ball::{self, BallPhase, BallSnapshot, FootballProperties};
use crate::catching::{self, CatchAttributes, CatchOpportunity, CatchReason};
use crate::kernel::PhysicalProperties;
use crate::locomotion::normalize_heading_radians;
use crate::math::Math;
use crate::num::{Vec2, Vec3, clamp_cs, max_csf, min_csf, sqrtf};
use crate::possession::{self, PlayerSnapshot, PossessionError};
use crate::quarterback::{self, PassStyle, QuarterbackAttributes, QuarterbackError, ThrowRequest};
use crate::rng::{DrawRecorder, SplitMix64};

const ARRIVAL_RADIUS_METERS: f32 = 0.45;
const POSITION_EPSILON_METERS: f32 = 0.0001;
const INTERCEPT_ARRIVAL_SPEED_METERS_PER_SECOND: f32 = 2.0;
const MAXIMUM_PREDICTION_SECONDS: f32 = 10.0;
const PREDICTION_STEP_SECONDS: f32 = 1.0 / 60.0;
const MAXIMUM_PREDICTION_STEPS: i32 = 600;
const MAXIMUM_WAYPOINTS: usize = 5;
const FULL_FIELD_DISPERSION_SCALE: f32 = 2.28;

/// `RouteKind` (same order as C#).
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum RouteKind {
    Slant,
    Streak,
    Curl,
    Out,
    Dig,
    Post,
    Corner,
    Flat,
    Drag,
}

impl RouteKind {
    /// `ReceiverRoutes.Waypoints`: canonical offsets for +X attack from the +Y half.
    fn waypoints(self) -> &'static [(f32, f32)] {
        match self {
            Self::Slant => &[(0.0, 0.0), (1.2, -0.45), (3.2, -1.65), (5.2, -3.0)],
            Self::Streak => &[(0.0, 0.0), (4.6, 0.0), (9.1, 0.0), (13.7, 0.0)],
            Self::Curl => &[(0.0, 0.0), (4.6, 0.15), (9.1, 0.1), (7.8, -0.5)],
            Self::Out => &[(0.0, 0.0), (4.6, 0.15), (4.6, 2.1), (4.6, 3.7)],
            Self::Dig => &[
                (0.0, 0.0),
                (4.6, 0.15),
                (9.1, 0.1),
                (9.1, -1.9),
                (9.1, -3.7),
            ],
            Self::Post => &[
                (0.0, 0.0),
                (4.6, 0.1),
                (9.1, 0.0),
                (11.7, -2.0),
                (14.4, -4.1),
            ],
            Self::Corner => &[
                (0.0, 0.0),
                (4.6, -0.1),
                (9.1, 0.0),
                (11.7, 2.0),
                (14.4, 4.1),
            ],
            Self::Flat => &[(0.0, 0.0), (0.8, 0.2), (0.8, 1.8), (0.8, 3.4)],
            Self::Drag => &[
                (0.0, 0.0),
                (0.9, -0.2),
                (3.2, -2.0),
                (5.8, -4.0),
                (8.0, -5.4),
            ],
        }
    }
}

/// `ScrimmageFrame`: play-local translation and half-turn.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct ScrimmageFrame {
    pub line_of_scrimmage: f32,
    pub attack_sign: i32,
}

impl ScrimmageFrame {
    fn to_play(self, point: Vec3) -> Vec3 {
        let sign = self.attack_sign as f32;
        Vec3::new(
            sign * (point.x - self.line_of_scrimmage),
            sign * point.y,
            point.z,
        )
    }

    fn direction(self, direction: Vec3) -> Vec3 {
        let sign = self.attack_sign as f32;
        Vec3::new(sign * direction.x, sign * direction.y, direction.z)
    }
}

/// A receiver's offense assignment as `PredictRouteVelocity` reads it.
#[derive(Clone, Copy, Debug, PartialEq)]
pub enum ReceiverAssignment {
    /// `PassRoute` or `CheckRelease`: the release leads the route.
    Route { route: RouteKind, depth_meters: f32 },
    /// Any other assignment kind: the release aims at the receiver's committed velocity.
    Other,
}

/// Per-slot roster constants of a full-field play.
#[derive(Clone, Copy, Debug)]
pub struct PlayRoster<'a> {
    pub teams: &'a [i32],
    pub physicals: &'a [PhysicalProperties],
    /// `roster[slot].Pose.PositionMeters`: the initial world alignment (route anchor).
    pub anchors: &'a [Vec3],
    /// `None` where the offense has no assignment for the slot (not ported).
    pub assignments: &'a [Option<ReceiverAssignment>],
    pub frame: ScrimmageFrame,
    pub quarterback: QuarterbackAttributes,
    pub football: FootballProperties,
    /// The practice half extents `Quarterback.Plan` bounds the aim with.
    pub bounds: Vec2,
    pub dt: f32,
}

/// The committed `Pending` pass intent.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct PassIntent {
    /// Target player ID (slot + 1).
    pub receiver: Option<i32>,
    pub style: PassStyle,
    pub placement: Vec2,
    pub target: Option<Vec3>,
    pub velocity_preference: f32,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum ReleaseError {
    /// Slot counts disagree, or the pass has neither a valid receiver nor a target.
    Roster,
    /// The target slot has no assignment (canonical `Predict` is not ported).
    UnassignedReceiver,
    Possession(PossessionError),
    Quarterback(QuarterbackError),
    Ball(ball::BallError),
}

impl From<PossessionError> for ReleaseError {
    fn from(e: PossessionError) -> Self {
        Self::Possession(e)
    }
}

impl From<QuarterbackError> for ReleaseError {
    fn from(e: QuarterbackError) -> Self {
        Self::Quarterback(e)
    }
}

/// `ContactRuntime.Release` throw path (slot 0 throws): the launched ball. `players` are the
/// contact-finalized poses of the tick, `cursors` the staged route cursors and `ball` the held
/// ball (only its ID survives). Tape order: `Hand`, the lead's flight estimates and route
/// `acosf`s, then `Plan`.
#[allow(clippy::too_many_arguments)] // the C# reads these from runtime fields and state
pub fn release<M: Math>(
    math: &mut M,
    roster: &PlayRoster<'_>,
    players: &[PlayerSnapshot],
    cursors: &[i32],
    pending: &PassIntent,
    ball: &BallSnapshot,
    random: &mut SplitMix64,
    recorder: DrawRecorder<'_>,
) -> Result<BallSnapshot, ReleaseError> {
    let n = players.len();
    if n == 0
        || [
            roster.teams.len(),
            roster.physicals.len(),
            roster.anchors.len(),
            roster.assignments.len(),
            cursors.len(),
        ]
        .iter()
        .any(|&len| len != n)
    {
        return Err(ReleaseError::Roster);
    }
    let quarterback = &players[0];
    let height = roster.physicals[0].height_meters;
    let origin = possession::hand(math, quarterback, height)? + Vec3::UNIT_Z * (0.24 * height);
    let target_slot = match pending.receiver {
        Some(id) if id >= 1 && (id as usize) <= n => Some(id as usize - 1),
        Some(_) => return Err(ReleaseError::Roster),
        None => None,
    };
    let target = match (pending.target, target_slot) {
        (Some(target), _) => target,
        (None, Some(slot)) => {
            players[slot].position + Vec3::UNIT_Z * (roster.physicals[slot].height_meters * 0.72)
        }
        (None, None) => return Err(ReleaseError::Roster),
    };
    let lead = match target_slot {
        Some(slot) if pending.target.is_none() => Some(predict_route_velocity(
            math,
            roster,
            &players[slot],
            slot,
            cursors[slot],
            origin,
            pending,
        )?),
        _ => None,
    };

    let mut nearest = f32::MAX;
    for (slot, player) in players.iter().enumerate() {
        if roster.teams[slot] != roster.teams[0] {
            let d = Vec2::new(player.position.x, player.position.y)
                .distance(Vec2::new(quarterback.position.x, quarterback.position.y));
            if d < nearest {
                nearest = d;
            }
        }
    }
    let pressure_factor = clamp_cs((4.2 - nearest) / 3.0, 0.0, 1.0);

    let plan = quarterback::plan(
        math,
        quarterback,
        lead.as_ref(),
        &ThrowRequest {
            origin,
            target,
            placement: pending.placement,
            style: pending.style,
            velocity_preference: pending.velocity_preference,
            pressure_factor,
            full_field_dispersion_scale: FULL_FIELD_DISPERSION_SCALE,
        },
        &roster.quarterback,
        &roster.football,
        roster.bounds,
        roster.dt,
        random,
        recorder,
    )?;
    let orientation = ball::align(plan.velocity).map_err(ReleaseError::Ball)?;
    let spin = orientation.transform(Vec3::UNIT_X) * roster.football.spiral_radians_per_second;
    Ok(BallSnapshot {
        phase: BallPhase::InFlight,
        owner: None,
        position: origin,
        velocity: plan.velocity,
        orientation,
        angular_velocity: spin,
        ..*ball
    })
}

/// `ContactRuntime.PredictRouteVelocity` for a play: the receiver with the velocity that reaches
/// the projected route point when the ball arrives.
fn predict_route_velocity<M: Math>(
    math: &mut M,
    roster: &PlayRoster<'_>,
    receiver: &PlayerSnapshot,
    slot: usize,
    cursor: i32,
    origin: Vec3,
    pending: &PassIntent,
) -> Result<PlayerSnapshot, ReleaseError> {
    let (route, depth) = match roster.assignments[slot] {
        None => return Err(ReleaseError::UnassignedReceiver),
        Some(ReceiverAssignment::Other) => return Ok(*receiver),
        Some(ReceiverAssignment::Route {
            route,
            depth_meters,
        }) => (route, depth_meters),
    };
    let frame = roster.frame;
    let position = frame.to_play(receiver.position);
    let velocity = frame.direction(receiver.velocity);
    let origin = frame.to_play(origin);
    let physical = &roster.physicals[slot];
    let catch_height = physical.height_meters * 0.72;
    let estimate = |math: &mut M, aim: Vec3| {
        quarterback::estimate_flight_seconds(
            math,
            origin,
            aim,
            pending.style,
            pending.velocity_preference,
            &roster.quarterback,
            &roster.football,
            roster.dt,
        )
    };
    let mut horizon = estimate(math, Vec3::new(position.x, position.y, catch_height))?;
    let anchor = frame.to_play(roster.anchors[slot]);
    let predict = |math: &mut M, seconds: f32| {
        predict_for_play(
            math, route, anchor, position, velocity, cursor, seconds, physical, depth,
        )
    };
    let mut projected = predict(math, horizon);
    for _ in 0..3 {
        let refined = estimate(math, Vec3::new(projected.x, projected.y, catch_height))?;
        if (refined - horizon).abs() <= 0.015 {
            horizon = refined;
            break;
        }
        horizon = refined;
        projected = predict(math, horizon);
    }
    let predicted = (projected - position) / horizon;
    Ok(PlayerSnapshot {
        velocity: frame.direction(predicted),
        ..*receiver
    })
}

/// `ReceiverRoutes.ScaledWaypoints`: depth-scaled waypoints; returns the point count.
fn scaled_waypoints(
    route: RouteKind,
    target_depth: f32,
    out: &mut [Vec2; MAXIMUM_WAYPOINTS],
) -> usize {
    let canonical = route.waypoints();
    let mut canonical_depth = 0.0;
    for &(x, _) in canonical {
        canonical_depth = max_csf(canonical_depth, x);
    }
    let scale_x = if target_depth > 1.5 && canonical_depth > 0.5 {
        clamp_cs(target_depth / canonical_depth, 0.55, 2.25)
    } else {
        1.0
    };
    let scale_y = if matches!(
        route,
        RouteKind::Post | RouteKind::Corner | RouteKind::Slant | RouteKind::Drag
    ) {
        clamp_cs(0.65 + 0.35 * scale_x, 0.8, 1.55)
    } else {
        1.0
    };
    for (slot, &(x, y)) in out.iter_mut().zip(canonical) {
        *slot = Vec2::new(x * scale_x, y * scale_y);
    }
    canonical.len()
}

/// `ReceiverRoutes.PredictForPlay`, in the play frame. Tape: one `acosf` per `CornerSpeed`
/// evaluation of an interior waypoint.
#[allow(clippy::too_many_arguments)] // mirrors the C# signature plus the math source
fn predict_for_play<M: Math>(
    math: &mut M,
    route: RouteKind,
    anchor: Vec3,
    player_position: Vec3,
    player_velocity: Vec3,
    index: i32,
    seconds: f32,
    physical: &PhysicalProperties,
    target_depth: f32,
) -> Vec3 {
    if seconds <= 0.0 {
        return player_position;
    }
    let mut buffer = [Vec2::ZERO; MAXIMUM_WAYPOINTS];
    let count = scaled_waypoints(route, target_depth, &mut buffer);
    let points = &buffer[..count];
    let last = count - 1;
    let lateral = if anchor.y < 0.0 { -1.0 } else { 1.0 };
    let world = |i: usize| Vec2::new(anchor.x + points[i].x, anchor.y + points[i].y * lateral);
    let mut position = Vec2::new(player_position.x, player_position.y);
    let mut velocity = Vec2::new(player_velocity.x, player_velocity.y);
    let sit = route == RouteKind::Curl;
    let mut cursor = if index >= count as i32 && !sit {
        count
    } else {
        // `AdvanceCursor`.
        let mut c = clamp_cs(index, 0, last as i32) as usize;
        while c < last && position.distance(world(c)) <= ARRIVAL_RADIUS_METERS {
            c += 1;
        }
        c
    };
    let mut remaining = min_csf(seconds, MAXIMUM_PREDICTION_SECONDS);
    let acceleration = physical.acceleration_meters_per_second_squared * physical.ground_traction;
    let braking = physical.braking_meters_per_second_squared * physical.ground_traction;
    let maximum_speed = physical.max_sprint_speed_meters_per_second;

    let mut step = 0;
    while step < MAXIMUM_PREDICTION_STEPS && remaining > 0.0 {
        step += 1;
        let dt = min_csf(PREDICTION_STEP_SECONDS, remaining);
        remaining -= dt;
        if !sit && cursor == last && position.distance(world(last)) <= 1.15 {
            cursor = count;
        }
        let past_final = !sit && cursor >= count;
        let (target, corner_speed, final_stop) = if !sit && past_final {
            let previous = world(count - 2);
            let end = world(last);
            let mut run = end - previous;
            run = if run.length_squared() < 0.001 {
                Vec2::new(1.0, 0.0)
            } else {
                run.normalize()
            };
            let mut projected = position + run * 6.5;
            if projected.y.abs() > 22.0 {
                projected = Vec2::new(
                    min_csf(46.0, position.x + 5.5),
                    clamp_cs(position.y, -22.0, 22.0),
                );
            } else {
                projected.x = min_csf(46.0, projected.x);
            }
            (projected, maximum_speed, false)
        } else {
            let final_stop = sit && cursor >= last;
            let corner = if final_stop {
                0.0
            } else {
                corner_speed(math, points, cursor)
            };
            (world(cursor), corner, final_stop)
        };

        let to_target = target - position;
        let distance = to_target.length();
        let speed = velocity.length();
        if final_stop
            && distance <= ARRIVAL_RADIUS_METERS
            && speed <= INTERCEPT_ARRIVAL_SPEED_METERS_PER_SECOND
        {
            break;
        }
        let allowed = if final_stop {
            min_csf(maximum_speed, sqrtf(2.0 * braking * distance))
        } else {
            min_csf(
                maximum_speed,
                sqrtf(corner_speed * corner_speed + 2.0 * braking * distance),
            )
        };
        let direction = if distance <= POSITION_EPSILON_METERS {
            Vec2::ZERO
        } else {
            to_target / distance
        };
        let desired = direction * allowed;
        let budget = (if allowed >= speed {
            acceleration
        } else {
            braking
        }) * dt;
        let mut difference = desired - velocity;
        let difference_length = difference.length();
        if difference_length > budget {
            difference = difference * (budget / difference_length);
        }
        velocity = velocity + difference;
        let velocity_length = velocity.length();
        if velocity_length > maximum_speed {
            velocity = velocity * (maximum_speed / velocity_length);
        }
        position = position + velocity * dt;
        while cursor < last && position.distance(world(cursor)) <= ARRIVAL_RADIUS_METERS {
            cursor += 1;
        }
    }
    Vec3::new(position.x, position.y, 0.0)
}

/// `ReceiverRoutes.CornerSpeed`: the largest speed that still makes the waypoint's cut.
fn corner_speed<M: Math>(math: &mut M, points: &[Vec2], cursor: usize) -> f32 {
    if cursor == 0 || cursor >= points.len() - 1 {
        return 20.0;
    }
    let incoming = points[cursor] - points[cursor - 1];
    let outgoing = points[cursor + 1] - points[cursor];
    let incoming_length = incoming.length();
    let outgoing_length = outgoing.length();
    if incoming_length <= POSITION_EPSILON_METERS || outgoing_length <= POSITION_EPSILON_METERS {
        return 20.0;
    }
    let cosine = clamp_cs(
        incoming.dot(outgoing) / (incoming_length * outgoing_length),
        -1.0,
        1.0,
    );
    match math.acosf(cosine) {
        t if t <= 0.35 => 20.0,
        t if t <= 0.8 => 6.5,
        t if t <= 1.4 => 4.0,
        t if t <= 2.0 => 2.6,
        t if t <= 2.7 => 1.4,
        _ => 0.7,
    }
}

/// One receiver for [`arbitrate_catch`], in slot order.
#[derive(Clone, Copy, Debug)]
pub struct CatchReceiver {
    /// Committed pose at the start of the tick.
    pub previous: PlayerSnapshot,
    /// Proposed pose at the end of the tick.
    pub current: PlayerSnapshot,
    pub physical: PhysicalProperties,
}

/// The ball's sweep over one tick, from `FootballPhysics.Step`.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct BallSweep {
    pub start: Vec3,
    pub end: Vec3,
    pub seconds: f32,
    /// The ball's velocity before the step.
    pub velocity: Vec3,
}

/// The outcome of [`arbitrate_catch`].
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct CatchArbitration {
    /// `PassDiagnostics.ClosestApproachMeters` (negative = none yet) and its `Reason`.
    pub closest_approach: f32,
    pub reason: CatchReason,
    /// The winning receiver's index in the input, its opportunity and whether the roll caught.
    pub winner: Option<(usize, CatchOpportunity, bool)>,
}

/// `PassingRuntime.AdvanceFree`'s per-tick arbitration for an in-flight pass with no outcome.
/// Tape: each receiver's `Check` in order, then the winner's `Resolve`. Draws once
/// (`CatchExecution`, winner's player ID) when a receiver is eligible.
#[allow(clippy::too_many_arguments)] // mirrors the C# state the loop reads
pub fn arbitrate_catch<M: Math>(
    math: &mut M,
    sweep: &BallSweep,
    dt: f32,
    receivers: &[CatchReceiver],
    skill: &CatchAttributes,
    closest_approach: f32,
    reason: CatchReason,
    random: &mut SplitMix64,
    recorder: DrawRecorder<'_>,
) -> CatchArbitration {
    let mut result = CatchArbitration {
        closest_approach,
        reason,
        winner: None,
    };
    let fraction = clamp_cs(sweep.seconds / dt, 0.0, 1.0);
    let mut best: Option<(usize, CatchOpportunity)> = None;
    for (i, receiver) in receivers.iter().enumerate() {
        let to = if fraction < 0.9999 {
            interpolate(&receiver.previous, &receiver.current, fraction)
        } else {
            receiver.current
        };
        let chance = catching::check(
            math,
            sweep.start,
            sweep.end,
            sweep.velocity,
            &receiver.previous,
            &to,
            &receiver.physical,
            skill,
        );
        if chance.distance.is_finite()
            && (result.closest_approach < 0.0 || chance.distance < result.closest_approach)
        {
            result.closest_approach = chance.distance;
            result.reason = chance.reason;
        }
        if chance.eligible && best.is_none_or(|(_, b)| chance.fraction < b.fraction) {
            best = Some((i, chance));
        }
    }
    if let Some((i, chance)) = best {
        let caught = catching::resolve(
            math,
            &chance,
            skill,
            random,
            receivers[i].current.player_id,
            recorder,
        );
        result.winner = Some((i, chance, caught));
    }
    result
}

/// `InterpolateReceiver`. A non-finite heading is left for `Check` to reject.
fn interpolate(from: &PlayerSnapshot, to: &PlayerSnapshot, ratio: f32) -> PlayerSnapshot {
    let heading = if from.heading.is_finite() && to.heading.is_finite() {
        normalize_heading_radians(
            from.heading + normalize_heading_radians(to.heading - from.heading) * f64::from(ratio),
        )
    } else {
        f64::NAN
    };
    PlayerSnapshot {
        player_id: from.player_id,
        position: from.position.lerp(to.position, ratio),
        velocity: from.velocity.lerp(to.velocity, ratio),
        heading,
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::catching::CatchKind;
    use crate::math::LibmMath;
    use crate::num::Quaternion;
    use alloc::vec::Vec;

    fn snapshot(id: i32, x: f32, y: f32, vx: f32, vy: f32) -> PlayerSnapshot {
        PlayerSnapshot {
            player_id: id,
            position: Vec3::new(x, y, 0.0),
            velocity: Vec3::new(vx, vy, 0.0),
            heading: 0.0,
        }
    }

    #[test]
    fn streak_prediction_runs_downfield_and_curl_sits() {
        let physical = PhysicalProperties::WIDE_RECEIVER;
        let anchor = Vec3::new(0.0, 10.0, 0.0);
        let at = |route, seconds| {
            predict_for_play(
                &mut LibmMath,
                route,
                anchor,
                Vec3::new(5.0, 10.0, 0.0),
                Vec3::new(8.0, 0.0, 0.0),
                1,
                seconds,
                &physical,
                16.0,
            )
        };
        let streak = at(RouteKind::Streak, 1.0);
        assert!(
            streak.x > 12.0 && (streak.y - 10.0).abs() < 0.01,
            "{streak:?}"
        );
        assert_eq!(at(RouteKind::Streak, 0.0), Vec3::new(5.0, 10.0, 0.0));
        let curl = at(RouteKind::Curl, 3.0);
        assert!(curl.x < 20.0, "curl sits short of its depth: {curl:?}");
    }

    #[test]
    fn scaled_waypoints_stretch_deep_routes() {
        let mut out = [Vec2::ZERO; MAXIMUM_WAYPOINTS];
        assert_eq!(scaled_waypoints(RouteKind::Post, 28.8, &mut out), 5);
        // 28.8 / 14.4 = 2 in X, 0.65 + 0.35 * 2 = 1.35 in Y.
        let scale_y: f32 = 0.65 + 0.35 * 2.0;
        assert_eq!(out[4], Vec2::new(28.8, -4.1 * scale_y));
        assert_eq!(scaled_waypoints(RouteKind::Out, 1.0, &mut out), 4);
        assert_eq!(out[3], Vec2::new(4.6, 3.7));
    }

    #[test]
    fn release_launches_from_the_hand_toward_the_led_receiver() {
        let physicals = [PhysicalProperties::WIDE_RECEIVER; 3];
        let roster = PlayRoster {
            teams: &[1, 1, 2],
            physicals: &physicals,
            anchors: &[
                Vec3::ZERO,
                Vec3::new(0.0, 10.0, 0.0),
                Vec3::new(8.0, 0.0, 0.0),
            ],
            assignments: &[
                None,
                Some(ReceiverAssignment::Route {
                    route: RouteKind::Streak,
                    depth_meters: 16.0,
                }),
                None,
            ],
            frame: ScrimmageFrame {
                line_of_scrimmage: 0.0,
                attack_sign: 1,
            },
            quarterback: QuarterbackAttributes::REFERENCE,
            football: FootballProperties::REFERENCE,
            bounds: Vec2::new(60.0, 26.65),
            dt: 1.0 / 60.0,
        };
        let players = [
            snapshot(1, -6.0, 0.0, 0.0, 0.0),
            snapshot(2, 8.0, 10.0, 8.0, 0.0),
            snapshot(3, 2.0, 0.0, 0.0, 0.0),
        ];
        let held = BallSnapshot {
            id: 99,
            phase: BallPhase::Preparing,
            owner: Some(1),
            position: Vec3::ZERO,
            velocity: Vec3::ZERO,
            orientation: Quaternion::IDENTITY,
            angular_velocity: Vec3::ZERO,
        };
        let pending = PassIntent {
            receiver: Some(2),
            style: PassStyle::Touch,
            placement: Vec2::ZERO,
            target: None,
            velocity_preference: 0.0,
        };
        let mut draws = 0;
        let mut count = |_, _, _| draws += 1;
        let ball = release(
            &mut LibmMath,
            &roster,
            &players,
            &[0, 1, 0],
            &pending,
            &held,
            &mut SplitMix64::new(5),
            Some(&mut count),
        )
        .unwrap();
        assert_eq!(draws, 9);
        assert_eq!(
            (ball.id, ball.phase, ball.owner),
            (99, BallPhase::InFlight, None)
        );
        assert!(ball.velocity.x > 0.0 && ball.velocity.y > 0.0, "{ball:?}");
        assert!(ball.angular_velocity.length() > 0.0);
        let unassigned = PassIntent {
            receiver: Some(3),
            ..pending
        };
        assert_eq!(
            release(
                &mut LibmMath,
                &roster,
                &players,
                &[0, 1, 0],
                &unassigned,
                &held,
                &mut SplitMix64::new(5),
                None,
            ),
            Err(ReleaseError::UnassignedReceiver)
        );
    }

    fn receiver(id: i32, y: f32) -> CatchReceiver {
        // Facing back toward the throw.
        let pose = PlayerSnapshot {
            heading: 3.0,
            ..snapshot(id, 10.0, y, 0.0, 0.0)
        };
        CatchReceiver {
            previous: pose,
            current: pose,
            physical: PhysicalProperties::WIDE_RECEIVER,
        }
    }

    fn arbitrate(receivers: &[CatchReceiver], draws: &mut Vec<i32>) -> CatchArbitration {
        let mut record = |_, actor, _| draws.push(actor);
        arbitrate_catch(
            &mut LibmMath,
            &BallSweep {
                start: Vec3::new(9.8, 0.0, 1.3),
                end: Vec3::new(10.1, 0.0, 1.28),
                seconds: 1.0 / 60.0,
                velocity: Vec3::new(18.0, 0.0, -1.2),
            },
            1.0 / 60.0,
            receivers,
            &CatchAttributes::REFERENCE,
            -1.0,
            CatchReason::None,
            &mut SplitMix64::new(3),
            Some(&mut record),
        )
    }

    #[test]
    fn earliest_eligible_receiver_rolls_once_and_ties_go_to_the_lower_slot() {
        let mut draws = Vec::new();
        // Same pose: equal fractions, so the first (lower slot) keeps the catch.
        let tie = arbitrate(&[receiver(3, 0.3), receiver(4, 0.3)], &mut draws);
        let (winner, chance, _) = tie.winner.expect("eligible tie");
        assert_eq!((winner, draws.as_slice()), (0, &[3][..]));
        assert_ne!(chance.kind, CatchKind::None);
        assert!(tie.closest_approach >= 0.0);

        draws.clear();
        let none = arbitrate(&[receiver(3, 6.0)], &mut draws);
        assert_eq!((none.winner, draws.len()), (None, 0));
        assert_eq!(none.reason, CatchReason::OutsideReach);
    }
}
