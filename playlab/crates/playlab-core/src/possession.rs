// SPDX-License-Identifier: Apache-2.0
//! Port of `Sim/Passing/Possession.cs`: ball placement, the hand socket, the launch-locked snap
//! transfer and the held-ball release. Expression shapes follow the C# (f32, `System.Numerics`
//! semantics via [`crate::num`]); transcendentals come from `M: Math` (D-069). C# throws on
//! invalid input; here each entry point returns [`PossessionError`] instead.

use crate::ball::{BallPhase, BallSnapshot, FootballProperties};
use crate::locomotion::normalize_heading_radians;
use crate::math::Math;
use crate::num::{Quaternion, Vec3, round_away_from_zerof};
use core::f64::consts::PI;

/// Radial tolerance between the snap arrival point and the quarterback's hand.
pub const SNAP_CATCH_TOLERANCE_METERS: f32 = 0.45;
/// Upper bound on the launch-locked transfer speed.
pub const MAXIMUM_SNAP_SPEED_METERS_PER_SECOND: f32 = 12.5;
pub const UNDER_CENTER_SNAP_SECONDS: f32 = 0.30;
pub const SHOTGUN_SNAP_SECONDS: f32 = 0.65;
pub const MINIMUM_HEIGHT_METERS: f32 = 1.0;
pub const MAXIMUM_HEIGHT_METERS: f32 = 2.5;

const HAND_FORWARD_METERS: f32 = 0.20;
const HAND_RIGHT_METERS: f32 = 0.16;
const HAND_HEIGHT_RATIO: f32 = 0.58;
const MAXIMUM_SNAP_SECONDS: f32 = 2.0;
const MAXIMUM_STEP_SECONDS: f32 = 0.25;
const MAXIMUM_RELEASE_SPEED_METERS_PER_SECOND: f32 = 45.0;
const DIRECTION_EPSILON: f32 = 0.00001;

/// The parts of the C# `PlayerSnapshot` the passing modules read. Valid snapshots have finite
/// fields and a heading in `[-pi, pi)`, as the C# constructor enforces.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct PlayerSnapshot {
    pub player_id: i32,
    pub position: Vec3,
    pub velocity: Vec3,
    pub heading: f64,
}

impl PlayerSnapshot {
    /// The C# constructor's pose checks.
    pub fn is_valid(&self) -> bool {
        self.position.is_finite()
            && self.velocity.is_finite()
            && self.heading.is_finite()
            && (-PI..PI).contains(&self.heading)
    }
}

/// `SnapStyle` (same order as C#).
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum SnapStyle {
    Shotgun,
    UnderCenter,
}

/// Which C# argument check failed.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum PossessionError {
    Properties,
    Player,
    Height,
    Phase,
    TickRate,
    Duration,
    SnapSpeed,
    StepSeconds,
    NonFinitePosition,
    Owner,
    Velocity,
    AngularVelocity,
}

/// `Ready`: football 1 at the center's snap spot, unowned.
pub fn ready(
    center: &PlayerSnapshot,
    ball: &FootballProperties,
) -> Result<BallSnapshot, PossessionError> {
    ball.validate().map_err(|_| PossessionError::Properties)?;
    valid_player(center)?;
    let spot = center.position;
    Ok(BallSnapshot {
        id: 1,
        phase: BallPhase::Ready,
        owner: None,
        position: Vec3::new(spot.x, spot.y, ball.radius_meters),
        velocity: Vec3::ZERO,
        orientation: Quaternion::IDENTITY,
        angular_velocity: Vec3::ZERO,
    })
}

/// `Hand`: the throwing-hand socket, forward and to the right (+Y is the player's left). Tape
/// order: `cosf`, then `sinf`, of the heading cast to f32.
pub fn hand<M: Math>(
    math: &mut M,
    player: &PlayerSnapshot,
    height_meters: f32,
) -> Result<Vec3, PossessionError> {
    valid_player(player)?;
    validate_height(height_meters)?;
    let heading = player.heading as f32;
    let forward = Vec3::new(math.cosf(heading), math.sinf(heading), 0.0);
    let right = Vec3::new(forward.y, -forward.x, 0.0);
    Ok(player.position
        + forward * HAND_FORWARD_METERS
        + right * HAND_RIGHT_METERS
        + Vec3::new(0.0, 0.0, height_meters * HAND_HEIGHT_RATIO))
}

/// `Attach`: a held ball at the owner's hand for the possessed or preparing phase.
pub fn attach<M: Math>(
    math: &mut M,
    ball: BallSnapshot,
    owner: &PlayerSnapshot,
    height_meters: f32,
    phase: BallPhase,
) -> Result<BallSnapshot, PossessionError> {
    if !matches!(phase, BallPhase::Possessed | BallPhase::Preparing) {
        return Err(PossessionError::Phase);
    }
    let position = hand(math, owner, height_meters)?;
    let heading = normalize_heading_radians(owner.heading) as f32;
    let orientation = Quaternion::from_axis_angle(math, Vec3::UNIT_Z, heading);
    Ok(BallSnapshot {
        id: ball.id,
        phase,
        owner: Some(owner.player_id),
        position,
        velocity: owner.velocity,
        orientation,
        angular_velocity: Vec3::ZERO,
    })
}

/// `SnapTicks`: the reception tick, `MathF.Round(seconds * rate, AwayFromZero)`, at least 1.
pub fn snap_ticks(style: SnapStyle, tick_rate_hz: i32) -> Result<i32, PossessionError> {
    if !(1..=1000).contains(&tick_rate_hz) {
        return Err(PossessionError::TickRate);
    }
    let seconds = match style {
        SnapStyle::UnderCenter => UNDER_CENTER_SNAP_SECONDS,
        SnapStyle::Shotgun => SHOTGUN_SNAP_SECONDS,
    };
    // The product is at most 650, so the cast is exact.
    Ok((round_away_from_zerof(seconds * tick_rate_hz as f32) as i32).max(1))
}

/// `BeginSnap`: a launch-locked transfer from the ready spot toward the quarterback's hand.
pub fn begin_snap<M: Math>(
    math: &mut M,
    ball: BallSnapshot,
    quarterback: &PlayerSnapshot,
    height_meters: f32,
    duration_seconds: f32,
) -> Result<BallSnapshot, PossessionError> {
    if ball.phase != BallPhase::Ready || ball.owner.is_some() {
        return Err(PossessionError::Phase);
    }
    if !(0.05..=MAXIMUM_SNAP_SECONDS).contains(&duration_seconds) {
        return Err(PossessionError::Duration);
    }
    let target = hand(math, quarterback, height_meters)?;
    let velocity = (target - ball.position) / duration_seconds;
    let speed = velocity.length();
    if !velocity.is_finite() || speed > MAXIMUM_SNAP_SPEED_METERS_PER_SECOND {
        return Err(PossessionError::SnapSpeed);
    }
    Ok(BallSnapshot {
        phase: BallPhase::Snapping,
        owner: None,
        velocity,
        orientation: if speed > 0.0 {
            align_long_axis(math, velocity)
        } else {
            ball.orientation
        },
        angular_velocity: Vec3::ZERO,
        ..ball
    })
}

/// `StepSnap`: one tick of the transfer. On the reception tick the ball is tested once against
/// the quarterback's current hand; a miss continues as a loose football.
pub fn step_snap<M: Math>(
    math: &mut M,
    ball: BallSnapshot,
    quarterback: &PlayerSnapshot,
    height_meters: f32,
    reception_tick: bool,
    dt: f32,
) -> Result<BallSnapshot, PossessionError> {
    if ball.phase != BallPhase::Snapping {
        return Err(PossessionError::Phase);
    }
    if !dt.is_finite() || dt <= 0.0 || dt > MAXIMUM_STEP_SECONDS {
        return Err(PossessionError::StepSeconds);
    }
    let position = ball.position + ball.velocity * dt;
    if !position.is_finite() {
        return Err(PossessionError::NonFinitePosition);
    }
    let advanced = BallSnapshot { position, ..ball };
    if !reception_tick {
        return Ok(advanced);
    }
    let target = hand(math, quarterback, height_meters)?;
    if position.distance(target) <= SNAP_CATCH_TOLERANCE_METERS {
        return attach(
            math,
            advanced,
            quarterback,
            height_meters,
            BallPhase::Possessed,
        );
    }
    Ok(BallSnapshot {
        phase: BallPhase::Loose,
        owner: None,
        ..advanced
    })
}

/// `Release`: commits a throw from the owner's hand. The caller owns legality and events.
pub fn release<M: Math>(
    math: &mut M,
    ball: BallSnapshot,
    owner: &PlayerSnapshot,
    height_meters: f32,
    velocity: Vec3,
    angular_velocity: Vec3,
) -> Result<BallSnapshot, PossessionError> {
    if !matches!(ball.phase, BallPhase::Possessed | BallPhase::Preparing)
        || ball.owner != Some(owner.player_id)
    {
        return Err(PossessionError::Owner);
    }
    if !velocity.is_finite() {
        return Err(PossessionError::Velocity);
    }
    if !angular_velocity.is_finite() {
        return Err(PossessionError::AngularVelocity);
    }
    let speed = velocity.length();
    if speed <= 0.0 || speed > MAXIMUM_RELEASE_SPEED_METERS_PER_SECOND {
        return Err(PossessionError::Velocity);
    }
    let position = hand(math, owner, height_meters)?;
    Ok(BallSnapshot {
        id: ball.id,
        phase: BallPhase::InFlight,
        owner: None,
        position,
        velocity,
        orientation: align_long_axis(math, velocity),
        angular_velocity,
    })
}

/// `AlignLongAxis`: the shortest arc from +X to `direction` (a half-turn about +Z when opposite).
fn align_long_axis<M: Math>(math: &mut M, direction: Vec3) -> Quaternion {
    let normalized = direction.normalize();
    let cross = Vec3::UNIT_X.cross(normalized);
    let length = cross.length();
    if length <= DIRECTION_EPSILON {
        return if Vec3::UNIT_X.dot(normalized) > 0.0 {
            Quaternion::IDENTITY
        } else {
            Quaternion::from_axis_angle(math, Vec3::UNIT_Z, core::f32::consts::PI)
        };
    }
    Quaternion::new(
        cross.x,
        cross.y,
        cross.z,
        1.0 + Vec3::UNIT_X.dot(normalized),
    )
    .normalize()
}

fn validate_height(height_meters: f32) -> Result<(), PossessionError> {
    if !height_meters.is_finite()
        || !(MINIMUM_HEIGHT_METERS..=MAXIMUM_HEIGHT_METERS).contains(&height_meters)
    {
        return Err(PossessionError::Height);
    }
    Ok(())
}

fn valid_player(player: &PlayerSnapshot) -> Result<(), PossessionError> {
    if player.is_valid() {
        Ok(())
    } else {
        Err(PossessionError::Player)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::math::LibmMath;

    fn player(heading: f64) -> PlayerSnapshot {
        PlayerSnapshot {
            player_id: 1,
            position: Vec3::new(-4.0, 3.0, 0.0),
            velocity: Vec3::ZERO,
            heading,
        }
    }

    #[test]
    fn snap_reaches_the_hand_on_the_reception_tick() {
        let qb = player(0.0);
        let center = PlayerSnapshot {
            position: Vec3::new(0.0, 3.0, 0.0),
            ..qb
        };
        let m = &mut LibmMath;
        let mut ball = ready(&center, &FootballProperties::REFERENCE).unwrap();
        ball = begin_snap(m, ball, &qb, 1.9, SHOTGUN_SNAP_SECONDS).unwrap();
        let ticks = snap_ticks(SnapStyle::Shotgun, 60).unwrap();
        assert_eq!(ticks, 39);
        for t in 1..=ticks {
            ball = step_snap(m, ball, &qb, 1.9, t == ticks, 1.0 / 60.0).unwrap();
        }
        assert_eq!((ball.phase, ball.owner), (BallPhase::Possessed, Some(1)));
    }

    #[test]
    fn invalid_input_is_rejected_without_panicking() {
        let m = &mut LibmMath;
        assert_eq!(hand(m, &player(0.0), 2.6), Err(PossessionError::Height));
        assert_eq!(
            hand(m, &player(f64::NAN), 1.9),
            Err(PossessionError::Player)
        );
        assert_eq!(hand(m, &player(PI), 1.9), Err(PossessionError::Player));
        assert_eq!(
            snap_ticks(SnapStyle::UnderCenter, 0),
            Err(PossessionError::TickRate)
        );
        let held = attach(
            m,
            ready(&player(0.0), &FootballProperties::REFERENCE).unwrap(),
            &player(0.0),
            1.9,
            BallPhase::Possessed,
        )
        .unwrap();
        let fast = Vec3::new(46.0, 0.0, 0.0);
        assert_eq!(
            release(m, held, &player(0.0), 1.9, fast, Vec3::ZERO),
            Err(PossessionError::Velocity)
        );
    }
}
