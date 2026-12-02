// SPDX-License-Identifier: Apache-2.0
//! Kernel player state: a fixed-capacity struct-of-arrays for at most [`MAX_PLAYERS`] players,
//! stepped by [`crate::locomotion::advance`] in ascending entity ID (`MatchRunner._entityOrder`).
//! Nothing allocates after construction (the arrays are inline); see `tests/kernel_alloc.rs`.

use crate::locomotion::{self, SPEED_LIMIT_TOLERANCE};
use crate::math::Math;
use crate::num::{Vec2, canon_zero, canon_zerof, clamp_cs};
use core::f64::consts::PI;

pub const MAX_PLAYERS: usize = 22;
/// `SimulationConfiguration.MaximumTickRateHz`.
pub const MAX_TICK_RATE_HZ: u32 = 240;
/// `MatchRunner`: locomotion practice half extents cannot exceed 1024 m.
pub const MAX_HALF_EXTENT_METERS: f32 = 1024.0;

/// `PlayerPhysicalProperties` (all f32, SI units).
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct PhysicalProperties {
    pub mass_kilograms: f32,
    pub max_speed_meters_per_second: f32,
    pub max_sprint_speed_meters_per_second: f32,
    pub acceleration_meters_per_second_squared: f32,
    pub braking_meters_per_second_squared: f32,
    pub turn_rate_radians_per_second: f32,
    pub height_meters: f32,
    pub ground_traction: f32,
}

impl PhysicalProperties {
    /// `LocomotionProfiles.WideReceiver` (default traction 1).
    pub const WIDE_RECEIVER: Self = Self {
        mass_kilograms: 86.0,
        max_speed_meters_per_second: 6.8,
        max_sprint_speed_meters_per_second: 9.5,
        acceleration_meters_per_second_squared: 6.2,
        braking_meters_per_second_squared: 7.5,
        turn_rate_radians_per_second: 7.2,
        height_meters: 1.86,
        ground_traction: 1.0,
    };

    /// The `PlayerPhysicalProperties` constructor checks plus
    /// `PlayerLocomotion.ValidateInitialPlayer`'s capability range.
    pub fn validate(&self) -> Result<(), KernelError> {
        let positive = |v: f32| v.is_finite() && v > 0.0;
        let ok = positive(self.mass_kilograms)
            && positive(self.max_speed_meters_per_second)
            && positive(self.max_sprint_speed_meters_per_second)
            && self.max_sprint_speed_meters_per_second >= self.max_speed_meters_per_second
            && positive(self.acceleration_meters_per_second_squared)
            && positive(self.braking_meters_per_second_squared)
            && positive(self.turn_rate_radians_per_second)
            && self.height_meters.is_finite()
            && (1.0..=2.5).contains(&self.height_meters)
            && self.ground_traction.is_finite()
            && (0.2..=2.0).contains(&self.ground_traction)
            // ValidateInitialPlayer
            && self.max_speed_meters_per_second >= 0.1
            && self.max_sprint_speed_meters_per_second <= 30.0
            && (0.1..=40.0).contains(&self.acceleration_meters_per_second_squared)
            && (0.1..=40.0).contains(&self.braking_meters_per_second_squared)
            && (0.1..=30.0).contains(&self.turn_rate_radians_per_second);
        if ok {
            Ok(())
        } else {
            Err(KernelError::Capability)
        }
    }
}

/// `MoveIntent`. Build commands with [`MoveIntent::admit`]; [`Kernel::step`] re-admits every
/// intent, so raw values never reach locomotion through the kernel.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct MoveIntent {
    pub longitudinal: f32,
    pub lateral: f32,
    pub sprint: bool,
    pub keep_facing: bool,
}

impl MoveIntent {
    /// C# admission (`GameplayCommands.cs`): non-finite axes are rejected (`NonfiniteIntent`),
    /// then `ClampAxis(axis) => axis == 0 ? 0 : Math.Clamp(axis, -1, 1)` (canonical +0).
    pub fn admit(self) -> Option<Self> {
        if !self.longitudinal.is_finite() || !self.lateral.is_finite() {
            return None;
        }
        let axis = |a: f32| canon_zerof(clamp_cs(a, -1.0, 1.0));
        Some(Self {
            longitudinal: axis(self.longitudinal),
            lateral: axis(self.lateral),
            ..self
        })
    }
}

/// Planar pose (`PlayerSnapshot` position/velocity X,Y; Z is always 0) and f64 heading.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct Pose {
    pub position: Vec2,
    pub velocity: Vec2,
    pub heading: f64,
}

/// One player at construction (`PlayerInitialization`).
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct PlayerInit {
    pub entity_id: i32,
    pub player_id: i32,
    pub team_id: i32,
    pub pose: Pose,
    pub physical: PhysicalProperties,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum KernelError {
    TooManyPlayers,
    NonPositiveId,
    DuplicatePlayerId,
    NonfinitePose,
    HeadingOutOfRange,
    Capability,
    /// Not inside the practice bounds, or velocity above sprint speed (+ tolerance).
    PoseOutOfBounds,
    TickRate,
    HalfExtents,
    IntentCount,
    NonfiniteIntent,
    /// C# `checked(tick + 1)` throws `OverflowException`.
    TickOverflow,
}

/// Fixed-capacity struct-of-arrays player state. Slots are sorted by player ID (as the C#
/// roster); stepping visits them in ascending entity ID.
#[derive(Clone, Debug)]
pub struct Kernel {
    len: usize,
    entity_id: [i32; MAX_PLAYERS],
    player_id: [i32; MAX_PLAYERS],
    team_id: [i32; MAX_PLAYERS],
    position_x: [f32; MAX_PLAYERS],
    position_y: [f32; MAX_PLAYERS],
    velocity_x: [f32; MAX_PLAYERS],
    velocity_y: [f32; MAX_PLAYERS],
    heading: [f64; MAX_PLAYERS],
    physical: [PhysicalProperties; MAX_PLAYERS],
    entity_order: [u8; MAX_PLAYERS],
    tick: i64,
    step_seconds: f32,
    half_extents: Vec2,
}

impl Kernel {
    /// Validates every player as the C# `PlayerSnapshot`/`PlayerPhysicalProperties` constructors
    /// and `ValidateInitialPlayer` do. The step is `(float)(1.0 / tickRateHz)`.
    pub fn new(
        players: &[PlayerInit],
        tick_rate_hz: u32,
        half_extents: Vec2,
    ) -> Result<Self, KernelError> {
        if players.len() > MAX_PLAYERS {
            return Err(KernelError::TooManyPlayers);
        }
        if !(1..=MAX_TICK_RATE_HZ).contains(&tick_rate_hz) {
            return Err(KernelError::TickRate);
        }
        let extent_ok = |e: f32| e.is_finite() && e > 0.0 && e <= MAX_HALF_EXTENT_METERS;
        if !extent_ok(half_extents.x) || !extent_ok(half_extents.y) {
            return Err(KernelError::HalfExtents);
        }
        for p in players {
            validate_player(p, half_extents)?;
        }

        // Roster slots in ascending player ID (C# Array.Sort; IDs are unique, so no ties).
        let mut slots = [0u8; MAX_PLAYERS];
        for (i, s) in slots.iter_mut().enumerate().take(players.len()) {
            *s = i as u8;
        }
        let slots = &mut slots[..players.len()];
        slots.sort_unstable_by_key(|&i| players[usize::from(i)].player_id);
        if slots
            .windows(2)
            .any(|w| players[usize::from(w[0])].player_id == players[usize::from(w[1])].player_id)
        {
            return Err(KernelError::DuplicatePlayerId);
        }

        let mut k = Self {
            len: players.len(),
            entity_id: [0; MAX_PLAYERS],
            player_id: [0; MAX_PLAYERS],
            team_id: [0; MAX_PLAYERS],
            position_x: [0.0; MAX_PLAYERS],
            position_y: [0.0; MAX_PLAYERS],
            velocity_x: [0.0; MAX_PLAYERS],
            velocity_y: [0.0; MAX_PLAYERS],
            heading: [0.0; MAX_PLAYERS],
            physical: [PhysicalProperties::WIDE_RECEIVER; MAX_PLAYERS],
            entity_order: [0; MAX_PLAYERS],
            tick: 0,
            step_seconds: (1.0 / f64::from(tick_rate_hz)) as f32,
            half_extents,
        };
        for (slot, &source) in slots.iter().enumerate() {
            let p = &players[usize::from(source)];
            k.entity_id[slot] = p.entity_id;
            k.player_id[slot] = p.player_id;
            k.team_id[slot] = p.team_id;
            k.set_pose(slot, p.pose);
            k.heading[slot] = canon_zero(p.pose.heading);
            k.physical[slot] = p.physical;
            k.entity_order[slot] = slot as u8;
        }
        // `OrderBy(EntityId)` is stable: equal entity IDs keep slot order.
        let entity_id = k.entity_id;
        k.entity_order[..k.len].sort_unstable_by_key(|&s| (entity_id[usize::from(s)], s));
        Ok(k)
    }

    /// Advances one tick: re-admits every intent (indexed by slot), then runs locomotion per slot
    /// in ascending entity ID. On error nothing changes. Production passes `&mut LibmMath`.
    pub fn step<M: Math>(
        &mut self,
        math: &mut M,
        intents: &[MoveIntent],
    ) -> Result<(), KernelError> {
        if intents.len() != self.len {
            return Err(KernelError::IntentCount);
        }
        let next_tick = self.tick.checked_add(1).ok_or(KernelError::TickOverflow)?;
        let mut admitted = [MoveIntent::default(); MAX_PLAYERS];
        for (a, i) in admitted.iter_mut().zip(intents) {
            *a = i.admit().ok_or(KernelError::NonfiniteIntent)?;
        }
        for slot in self.entity_order.into_iter().take(self.len) {
            let slot = usize::from(slot);
            let next = locomotion::advance(
                math,
                self.pose(slot),
                admitted[slot],
                &self.physical[slot],
                self.step_seconds,
                self.half_extents,
                false,
                None,
            );
            self.set_pose(slot, next);
        }
        self.tick = next_tick;
        Ok(())
    }

    pub fn len(&self) -> usize {
        self.len
    }

    pub fn is_empty(&self) -> bool {
        self.len == 0
    }

    pub fn tick(&self) -> i64 {
        self.tick
    }

    pub fn step_seconds(&self) -> f32 {
        self.step_seconds
    }

    /// Slot indices in ascending entity ID.
    pub fn entity_order(&self) -> &[u8] {
        &self.entity_order[..self.len]
    }

    pub fn entity_id(&self, slot: usize) -> i32 {
        self.entity_id[slot]
    }

    pub fn player_id(&self, slot: usize) -> i32 {
        self.player_id[slot]
    }

    pub fn team_id(&self, slot: usize) -> i32 {
        self.team_id[slot]
    }

    pub fn physical(&self, slot: usize) -> &PhysicalProperties {
        &self.physical[slot]
    }

    pub fn pose(&self, slot: usize) -> Pose {
        Pose {
            position: Vec2::new(self.position_x[slot], self.position_y[slot]),
            velocity: Vec2::new(self.velocity_x[slot], self.velocity_y[slot]),
            heading: self.heading[slot],
        }
    }

    fn set_pose(&mut self, slot: usize, pose: Pose) {
        self.position_x[slot] = pose.position.x;
        self.position_y[slot] = pose.position.y;
        self.velocity_x[slot] = pose.velocity.x;
        self.velocity_y[slot] = pose.velocity.y;
        self.heading[slot] = pose.heading;
    }
}

fn validate_player(p: &PlayerInit, half_extents: Vec2) -> Result<(), KernelError> {
    if p.entity_id <= 0 || p.player_id <= 0 || p.team_id <= 0 {
        return Err(KernelError::NonPositiveId);
    }
    let Pose {
        position,
        velocity,
        heading,
    } = p.pose;
    if ![position.x, position.y, velocity.x, velocity.y]
        .iter()
        .all(|v| v.is_finite())
        || !heading.is_finite()
    {
        return Err(KernelError::NonfinitePose);
    }
    if !(-PI..PI).contains(&heading) {
        return Err(KernelError::HeadingOutOfRange);
    }
    p.physical.validate()?;
    if position.x.abs() > half_extents.x
        || position.y.abs() > half_extents.y
        || velocity.length() > p.physical.max_sprint_speed_meters_per_second + SPEED_LIMIT_TOLERANCE
    {
        return Err(KernelError::PoseOutOfBounds);
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::math::LibmMath;

    fn player(entity: i32, id: i32, x: f32) -> PlayerInit {
        PlayerInit {
            entity_id: entity,
            player_id: id,
            team_id: 1,
            pose: Pose {
                position: Vec2::new(x, 0.0),
                ..Pose::default()
            },
            physical: PhysicalProperties::WIDE_RECEIVER,
        }
    }

    const BOUNDS: Vec2 = Vec2::new(60.0, 30.0);

    #[test]
    fn admit_clamps_and_canonicalizes() {
        let i = MoveIntent {
            longitudinal: -0.0,
            lateral: 3.0,
            sprint: true,
            keep_facing: true,
        };
        let a = i.admit().unwrap();
        assert_eq!(a.longitudinal.to_bits(), 0);
        assert_eq!(a.lateral, 1.0);
        assert!(a.sprint && a.keep_facing);
        let low = MoveIntent {
            longitudinal: -7.5,
            ..MoveIntent::default()
        };
        assert_eq!(low.admit().unwrap().longitudinal, -1.0);
        for bad in [f32::NAN, f32::INFINITY] {
            let i = MoveIntent {
                lateral: bad,
                ..MoveIntent::default()
            };
            assert_eq!(i.admit(), None);
        }
    }

    #[test]
    fn slots_by_player_id_and_order_by_entity_id() {
        let k = Kernel::new(
            &[player(30, 2, 0.0), player(10, 3, 1.0), player(20, 1, 2.0)],
            60,
            BOUNDS,
        )
        .unwrap();
        assert_eq!([k.player_id(0), k.player_id(1), k.player_id(2)], [1, 2, 3]);
        // entity IDs per slot: 20, 30, 10 -> ascending entity order is slots 2, 0, 1.
        assert_eq!(k.entity_order(), &[2, 0, 1]);
        assert_eq!(k.step_seconds().to_bits(), 0x3c88_8889);
    }

    #[test]
    fn construction_validates() {
        let many = [player(1, 1, 0.0); MAX_PLAYERS + 1];
        assert_eq!(
            Kernel::new(&many, 60, BOUNDS).unwrap_err(),
            KernelError::TooManyPlayers
        );
        let dup = [player(1, 1, 0.0), player(2, 1, 0.0)];
        assert_eq!(
            Kernel::new(&dup, 60, BOUNDS).unwrap_err(),
            KernelError::DuplicatePlayerId
        );
        let mut p = player(1, 1, 61.0);
        assert_eq!(
            Kernel::new(&[p], 60, BOUNDS).unwrap_err(),
            KernelError::PoseOutOfBounds
        );
        p.pose.position.x = 0.0;
        p.pose.heading = PI;
        assert_eq!(
            Kernel::new(&[p], 60, BOUNDS).unwrap_err(),
            KernelError::HeadingOutOfRange
        );
        p.pose.heading = 0.0;
        p.physical.turn_rate_radians_per_second = 31.0;
        assert_eq!(
            Kernel::new(&[p], 60, BOUNDS).unwrap_err(),
            KernelError::Capability
        );
        assert_eq!(
            Kernel::new(&[], 241, BOUNDS).unwrap_err(),
            KernelError::TickRate
        );
        assert_eq!(
            Kernel::new(&[], 60, Vec2::new(1025.0, 1.0)).unwrap_err(),
            KernelError::HalfExtents
        );
    }

    #[test]
    fn step_checks_tick_overflow_and_intents_without_mutating() {
        let mut k = Kernel::new(&[player(1, 1, 0.0)], 60, BOUNDS).unwrap();
        let go = [MoveIntent {
            longitudinal: 1.0,
            ..MoveIntent::default()
        }];
        let nan = [MoveIntent {
            longitudinal: f32::NAN,
            ..MoveIntent::default()
        }];
        assert_eq!(
            k.step(&mut LibmMath, &nan),
            Err(KernelError::NonfiniteIntent)
        );
        assert_eq!(k.step(&mut LibmMath, &[]), Err(KernelError::IntentCount));
        assert_eq!(k.tick(), 0);
        k.step(&mut LibmMath, &go).unwrap();
        assert_eq!(k.tick(), 1);
        assert!(k.pose(0).velocity.x > 0.0);
        k.tick = i64::MAX;
        let before = k.pose(0);
        assert_eq!(k.step(&mut LibmMath, &go), Err(KernelError::TickOverflow));
        assert_eq!((k.tick(), k.pose(0)), (i64::MAX, before));
    }

    #[test]
    fn step_matches_direct_locomotion() {
        let mut k = Kernel::new(&[player(2, 1, 0.0), player(1, 2, 5.0)], 60, BOUNDS).unwrap();
        let intents = [
            MoveIntent {
                longitudinal: 0.6,
                lateral: 0.8,
                sprint: true,
                keep_facing: false,
            },
            MoveIntent {
                longitudinal: -1.0,
                ..MoveIntent::default()
            },
        ];
        let mut expected = [k.pose(0), k.pose(1)];
        for _ in 0..120 {
            k.step(&mut LibmMath, &intents).unwrap();
            for (slot, pose) in expected.iter_mut().enumerate() {
                *pose = locomotion::advance(
                    &mut LibmMath,
                    *pose,
                    intents[slot],
                    &PhysicalProperties::WIDE_RECEIVER,
                    k.step_seconds(),
                    BOUNDS,
                    false,
                    None,
                );
            }
        }
        assert_eq!([k.pose(0), k.pose(1)], expected);
        assert!(k.pose(0).position.y > 1.0 && k.pose(1).position.x < 5.0);
    }
}
