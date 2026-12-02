// SPDX-License-Identifier: Apache-2.0

use super::*;
use crate::num::{Vec2, clamp_cs, max_csf, min_csf};
use crate::ruleset::METERS_PER_YARD;

pub(super) const YARD: f32 = METERS_PER_YARD as f32;

pub(super) struct Field {
    attack: f32,
    call: OffenseSide,
    los: f32,
    ball_y: f32,
    half_width: f32,
    end_line: f32,
    hash_y: f32,
    numbers_y: f32,
    drop_limit: f32,
    pub(super) vertical_depth: f32,
    pub(super) tackle_box_y: [f32; 2],
}

impl Field {
    pub(super) fn new(doc: &CoverageDocument, snap: &SnapAlignment<'_>, call: OffenseSide) -> Self {
        let field = snap.ruleset;
        let attack = snap.attack.sign();
        let available = field.end_line_x_meters() - attack * f64::from(snap.los_x);
        Self {
            attack: attack as f32,
            call,
            los: snap.los_x,
            ball_y: snap.snap_y,
            half_width: field.sideline_y_meters() as f32,
            end_line: field.end_line_x_meters() as f32,
            hash_y: field.hash_inbound_y_meters() as f32,
            numbers_y: (field.sideline_y_meters()
                - doc.applicability.numbers_inset_from_sideline_meters)
                as f32,
            drop_limit: (available - METERS_PER_YARD) as f32,
            vertical_depth: crate::num::min_cs(
                doc.recognition.vertical_depth_meters,
                available * 0.6,
            ) as f32,
            tackle_box_y: snap.tackle_box_y,
        }
    }

    pub(super) fn depth(&self, p: Vec2) -> f32 {
        (p.x - self.los) * self.attack
    }

    pub(super) fn at_depth(&self, d: f32, y: f32) -> Vec2 {
        Vec2::new(self.los + d * self.attack, y)
    }

    pub(super) fn offense_vector(&self, v: Vec2) -> Vec2 {
        v * self.attack
    }

    pub(super) fn side_of_ball(&self, p: Vec2) -> OffenseSide {
        if (p.y - self.ball_y) * self.attack >= 0.0 {
            OffenseSide::Left
        } else {
            OffenseSide::Right
        }
    }

    pub(super) fn side_sign(&self, side: OffenseSide) -> f32 {
        side.sign() as f32 * self.attack
    }

    pub(super) fn called_side(&self, side: CoverageSide) -> OffenseSide {
        if side == CoverageSide::Call {
            self.call
        } else {
            self.call.opposite()
        }
    }

    pub(super) fn clamp(&self, aim: Vec2) -> Vec2 {
        aim.clamp(
            Vec2::new(-self.end_line, -self.half_width),
            Vec2::new(self.end_line, self.half_width),
        )
    }

    pub(super) fn landmark(&self, point: Landmark, drop: bool) -> Vec2 {
        let sign = self.side_sign(self.called_side(point.side));
        let anchor = match point.anchor {
            LateralAnchor::Ball => self.ball_y,
            LateralAnchor::Middle => 0.0,
            LateralAnchor::Hash => sign * self.hash_y,
            LateralAnchor::Numbers => sign * self.numbers_y,
            LateralAnchor::Sideline => sign * self.half_width,
        };
        let depth = if drop {
            min_csf(point.depth_meters as f32, self.drop_limit)
        } else {
            point.depth_meters as f32
        };
        self.clamp(self.at_depth(depth, anchor + sign * point.offset_outward_meters as f32))
    }

    pub(super) fn lane_clamp(&self, zone: &ZoneJob, y: f32) -> f32 {
        zone.deep_lane.map_or(y, |lane| {
            let sign = self.side_sign(self.call);
            let edges = lane_bounds(lane);
            let edge = |fraction: u8| (f32::from(fraction) / 6.0 - 1.0) * self.half_width;
            sign * clamp_cs(sign * y, edge(edges.start), edge(edges.end))
        })
    }

    pub(super) fn zone_spot(&self, zone: &ZoneJob) -> Vec2 {
        let mut aim = self.landmark(zone.landmark, true);
        aim.y = self.lane_clamp(zone, aim.y);
        aim
    }

    pub(super) fn underneath_window(&self, zone: &ZoneJob, target: Vec2) -> bool {
        let spot = self.zone_spot(zone);
        (spot.y - target.y).abs() <= zone.half_width_meters as f32
            && self.depth(target) >= min_csf(-5.0 * YARD, self.depth(spot) - 8.0 * YARD)
            && self.depth(target) <= self.depth(spot) + 5.0 * YARD
    }

    pub(super) fn deep_window(&self, zone: &ZoneJob, target: Vec2) -> bool {
        (target.y - self.lane_clamp(zone, target.y)).abs() <= 2.0 * YARD
    }

    pub(super) fn zone_aim(&self, zone: &ZoneJob, depth: f32, y: f32) -> Vec2 {
        self.clamp(self.at_depth(depth, self.lane_clamp(zone, y)))
    }

    pub(super) fn cap_depth(&self, zone: &ZoneJob, target: Vec2) -> f32 {
        max_csf(self.depth(self.zone_spot(zone)), self.depth(target) + YARD)
    }
}
