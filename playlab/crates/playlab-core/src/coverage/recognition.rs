// SPDX-License-Identifier: Apache-2.0

use super::formation::in_backfield;
use super::*;
use crate::kernel::Pose;

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
enum Stem {
    #[default]
    Still,
    Forward,
    Outward,
    Inward,
    Backward,
}

#[derive(Clone, Copy, Debug, Default)]
pub(super) struct RecognitionState {
    candidate: Stem,
    candidate_lateral: Option<OffenseSide>,
    dwell: u16,
    confirmed: Stem,
    candidate_origin: Pose,
    last_confirmed_pose: Pose,
    break_origin: Pose,
    break_tick: Option<i64>,
    break_dwell: u16,
    release_side: Option<OffenseSide>,
    released: bool,
    moving_now: bool,
    early_flat: bool,
    seen_flat: bool,
    wheel: bool,
    settled_short: bool,
    depth: f32,
    vertical_dwell: u16,
    flat_dwell: u16,
}

impl RecognitionState {
    pub(super) fn observe(
        &mut self,
        field: &Field,
        recognition: Recognition,
        receiver: Receiver,
        pose: Pose,
        elapsed: i64,
        protection: bool,
    ) {
        self.depth = field.depth(pose.position);
        let velocity = field.offense_vector(pose.velocity);
        let min_speed = recognition.direction_min_meters_per_second as f32;
        let back_in_box = receiver.side.is_none()
            && in_backfield(self.depth, pose.position.y, field.tackle_box_y);
        // An eligible who actually escapes the backfield can release on the frame the
        // contact stage still reports his previous protection engagement.
        let block = protection && (receiver.side.is_some() || back_in_box);
        let mut lateral = None;
        let raw = if block || (velocity.x.abs() < min_speed && velocity.y.abs() < min_speed) {
            Stem::Still
        } else if velocity.x.abs() >= velocity.y.abs() {
            if velocity.x > 0.0 {
                Stem::Forward
            } else {
                Stem::Backward
            }
        } else {
            let direction = if velocity.y > 0.0 {
                OffenseSide::Left
            } else {
                OffenseSide::Right
            };
            lateral = Some(direction);
            if receiver
                .side
                .or(self.release_side)
                .is_none_or(|side| side == direction)
            {
                Stem::Outward
            } else {
                Stem::Inward
            }
        };
        self.moving_now = raw != Stem::Still;
        if raw != self.candidate || lateral != self.candidate_lateral {
            self.candidate = raw;
            self.candidate_lateral = lateral;
            self.dwell = 0;
            self.flat_dwell = 0;
            self.candidate_origin = self.last_confirmed_pose;
        }
        self.vertical_dwell = dwell(
            self.vertical_dwell,
            raw == Stem::Forward && self.depth >= field.vertical_depth,
        );
        self.flat_dwell = dwell(
            self.flat_dwell,
            raw == Stem::Outward && self.depth <= recognition.short_depth_meters as f32,
        );
        if self.flat_dwell == recognition.confirm_ticks {
            self.seen_flat = true;
            self.early_flat = elapsed <= i64::from(recognition.early_read_ticks);
        } else if self.flat_dwell == 0 {
            self.early_flat = false;
        }

        self.dwell = self.dwell.saturating_add(1);
        if self.dwell == recognition.confirm_ticks && raw != self.confirmed {
            if self.released {
                self.break_tick = Some(elapsed);
                self.break_origin = self.candidate_origin;
                self.break_dwell = self.dwell;
            }
            self.confirmed = raw;
            self.wheel = raw == Stem::Forward && self.seen_flat;
            if matches!(raw, Stem::Forward | Stem::Inward | Stem::Backward)
                || raw == Stem::Outward && self.flat_dwell < recognition.confirm_ticks
            {
                self.seen_flat = false;
            }
            if receiver.side.is_none() && self.release_side.is_none() {
                self.release_side = lateral;
            }
            self.settled_short = self.released
                && raw == Stem::Still
                && !block
                && elapsed <= i64::from(recognition.early_read_ticks)
                && self.depth <= recognition.short_depth_meters as f32;
            self.released |= self.moving_now;
        }
        if raw == self.confirmed {
            self.last_confirmed_pose = pose;
        }
    }

    pub(super) fn released(self) -> bool {
        self.released
    }

    pub(super) fn moving_now(self) -> bool {
        self.moving_now
    }

    pub(super) fn break_tick(self) -> Option<i64> {
        self.break_tick
    }

    pub(super) fn side(self, receiver: Receiver, field: &Field, pose: Pose) -> OffenseSide {
        receiver
            .side
            .or(self.release_side)
            .unwrap_or_else(|| field.side_of_ball(pose.position))
    }

    pub(super) fn cues_ready(self, elapsed: i64, reaction: i64) -> bool {
        self.candidate == self.confirmed
            && self
                .break_tick
                .is_none_or(|tick| elapsed - tick >= reaction)
    }

    pub(super) fn recognizes(
        self,
        cue: RouteCue,
        recognition: Recognition,
        elapsed: i64,
        reaction: i64,
    ) -> bool {
        if cue == RouteCue::Release {
            return self.released;
        }
        if !self.cues_ready(elapsed, reaction) {
            return false;
        }
        let short = self.depth <= recognition.short_depth_meters as f32;
        match cue {
            RouteCue::Release => unreachable!(),
            RouteCue::VerticalStem => self.confirmed == Stem::Forward,
            RouteCue::Vertical => self.vertical_dwell >= recognition.confirm_ticks,
            RouteCue::Out => self.confirmed == Stem::Outward && !short,
            RouteCue::In => self.confirmed == Stem::Inward && !short,
            RouteCue::Under => self.confirmed == Stem::Inward && short,
            RouteCue::Flat => self.flat_dwell >= recognition.confirm_ticks,
            RouteCue::EarlyFlat => self.early_flat,
            RouteCue::SettledShort => self.settled_short && short,
            RouteCue::Wheel => self.wheel,
        }
    }

    pub(super) fn tracking_pose(self, pose: Pose, elapsed: i64, reaction: i64, dt: f32) -> Pose {
        if !self.released || self.cues_ready(elapsed, reaction) {
            return pose;
        }
        let (prior, ticks) = if self.candidate != self.confirmed {
            (self.candidate_origin, i64::from(self.dwell))
        } else {
            (
                self.break_origin,
                elapsed - self.break_tick.unwrap() + i64::from(self.break_dwell),
            )
        };
        Pose {
            position: prior.position + prior.velocity * (ticks as f32 * dt),
            ..prior
        }
    }
}

fn dwell(count: u16, condition: bool) -> u16 {
    if condition {
        count.saturating_add(1)
    } else {
        0
    }
}
