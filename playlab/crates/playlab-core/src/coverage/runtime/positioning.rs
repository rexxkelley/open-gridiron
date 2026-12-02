// SPDX-License-Identifier: Apache-2.0

use super::*;
use crate::num::{clamp_cs, max_csf, min_csf};

#[derive(Clone, Copy)]
pub(super) struct Aim {
    point: Vec2,
    rule: CoverageRule,
    target: Option<usize>,
    contact: Option<ContactRequest>,
    sprint: bool,
    square: bool,
}

impl Aim {
    fn new(point: Vec2, rule: CoverageRule) -> Self {
        Self {
            point,
            rule,
            target: None,
            contact: None,
            sprint: false,
            square: true,
        }
    }

    fn target(mut self, target: usize) -> Self {
        self.target = Some(target);
        self
    }
}

impl Coverage<'_> {
    pub(super) fn decision(&mut self, t: &Tick<'_>, slot: usize) -> DefenderDecision {
        let player = self.defender(slot);
        let pose = t.pose(player);
        let aim = if !t.live(player) {
            Aim::new(pose.position, CoverageRule::Inactive)
        } else if t.mode == Mode::Suspended {
            Aim::new(pose.position, CoverageRule::Suspended)
        } else if let Some(point) = self.break_on_ball(t, slot) {
            Aim {
                sprint: true,
                square: false,
                ..Aim::new(point, CoverageRule::BreakOnBall)
            }
        } else {
            self.job_aim(t, slot, pose)
        };
        let aim_point = self.field.clamp(aim.point);
        DefenderDecision {
            slot: slot as u8,
            defender_id: t.observation.players.entity_id(player),
            receiver_id: aim.target.map(|target| self.receiver(target).id),
            owner: aim
                .target
                .and_then(|target| self.owner(target))
                .map(|owner| owner as u8),
            rule: aim.rule,
            aim: aim_point,
            movement: if matches!(aim.rule, CoverageRule::Inactive | CoverageRule::Suspended) {
                MoveIntent::default()
            } else {
                movement(pose.position, aim_point, aim.sprint, aim.square)
            },
            contact: aim.contact,
        }
    }

    fn break_on_ball(&self, t: &Tick<'_>, slot: usize) -> Option<Vec2> {
        if t.mode != Mode::Flight
            || self.defenders[slot].green_dog
            || !matches!(self.job(slot), Job::Zone(_) | Job::Man(_))
        {
            return None;
        }
        let ball = t.observation.ball;
        let point = self.field.clamp(
            Vec2::new(ball.position.x, ball.position.y)
                + Vec2::new(ball.velocity.x, ball.velocity.y) * 0.15,
        );
        (ball.position.z <= 3.0 && self.in_reach(t, slot, point, 0.45)).then_some(point)
    }

    fn job_aim(&mut self, t: &Tick<'_>, slot: usize, pose: Pose) -> Aim {
        if let Some(claim) = self.defenders[slot].claim {
            return self.own_aim(t, slot, pose, claim);
        }
        let state = self.defenders[slot];
        match self.job(slot) {
            Job::Man(ManJob {
                green_dog: Some(lane),
                ..
            }) if state.green_dog => {
                let (aim, waypoint) = self.rush_aim(
                    t,
                    pose.position,
                    lane,
                    state.waypoint,
                    CoverageRule::GreenDog,
                );
                self.defenders[slot].waypoint = waypoint;
                aim
            }
            Job::Man(_) => {
                // A pass-off frees the man defender to recover toward the inside help.
                let aim = self.field.at_depth(
                    self.field.depth(pose.position),
                    0.5 * (pose.position.y + t.qb.position.y),
                );
                let mut result = Aim::new(aim, CoverageRule::Landmark);
                if let Some(note) = t.notes[slot] {
                    result.rule = note.rule;
                    result.target = Some(note.target);
                }
                result
            }
            Job::Zone(zone) => self.zone_aim(t, slot, zone),
            Job::Rush(lane) => {
                let rule = CoverageRule::Rush {
                    gap: lane.gap,
                    contain: lane.contain,
                };
                let (aim, waypoint) = self.rush_aim(t, pose.position, lane, state.waypoint, rule);
                self.defenders[slot].waypoint = waypoint;
                aim
            }
            Job::Spy(spy) => {
                let spot = self.field.landmark(spy.landmark, true);
                let scrambled = t.observation.read == PlayRead::Scramble;
                let y = clamp_cs(
                    t.qb.position.y,
                    spot.y - spy.half_width_meters as f32,
                    spot.y + spy.half_width_meters as f32,
                );
                if scrambled {
                    Aim {
                        sprint: true,
                        square: false,
                        ..Aim::new(t.qb.position, CoverageRule::Scramble)
                    }
                } else {
                    Aim::new(Vec2::new(spot.x, y), CoverageRule::Spy)
                }
            }
        }
    }

    fn own_aim(&self, t: &Tick<'_>, slot: usize, pose: Pose, claim: Claim) -> Aim {
        let state = self.recognition[claim.target];
        let target = self.target_pose(t, claim.target);
        let tracking = state.tracking_pose(
            target,
            t.elapsed,
            self.reaction(slot),
            t.observation.players.step_seconds(),
        );
        let (cushion, rule, technique) = match self.job(slot) {
            Job::Man(man) => (
                man.cushion_meters as f32,
                CoverageRule::Man(man.technique),
                Some(man.technique),
            ),
            Job::Zone(_) => (
                0.0,
                claim
                    .source
                    .map_or(CoverageRule::Own, |rule| CoverageRule::Match {
                        ordinal: rule.ordinal,
                        action: rule.action,
                    }),
                None,
            ),
            _ => unreachable!(),
        };
        let mut aim = self.leverage_aim(t, claim.target, tracking.position, claim.leverage);
        if !state.released() {
            let depth = self.field.depth(aim);
            let starting_depth = self.field.depth(tracking.position) + cushion;
            let extra = match technique {
                Some(ManTechnique::Bail) => max_csf(
                    starting_depth,
                    self.field.depth(pose.position) + 0.75 * YARD,
                ),
                Some(ManTechnique::Off | ManTechnique::Press) => max_csf(depth, starting_depth),
                None => depth,
            };
            aim = self.field.at_depth(extra, aim.y);
        } else {
            // Make for the receiver's playing hip instead of trailing his last exact position.
            let lead = Vec2::new(0.25 * YARD, 0.25 * YARD);
            aim = aim + (tracking.velocity * 0.08).clamp(-lead, lead);
        }

        let request = technique == Some(ManTechnique::Press)
            && self.field.depth(target.position) <= 5.0 * YARD
            && state.break_tick().is_none();
        Aim {
            sprint: state.released(),
            square: !state.released() && technique != Some(ManTechnique::Bail),
            contact: (request && self.can_contact(t, slot, target.position))
                .then_some(ContactRequest::Press),
            ..Aim::new(aim, t.notes[slot].map_or(rule, |note| note.rule)).target(claim.target)
        }
    }

    fn leverage_aim(&self, t: &Tick<'_>, target: usize, point: Vec2, leverage: Leverage) -> Vec2 {
        use LeveragePosition::*;
        let pose = self.target_pose(t, target);
        let side = self.recognition[target].side(self.receiver(target), &self.field, pose);
        let outside = self.field.side_sign(side);
        let (width, mut depth) = match leverage.position {
            Inside => (-1.0, 0.15),
            Outside => (1.0, 0.15),
            HeadUp => (0.0, 0.15),
            Trail => (0.0, -1.0),
            InsideTrail => (-1.0, -1.0),
            OutsideTrail => (1.0, -1.0),
            InsideTop => (-1.0, 1.0),
            OutsideTop => (1.0, 1.0),
            InsideLow => (-1.0, -0.75),
            OutsideLow => (1.0, -0.75),
        };
        if let Some(slot) = leverage.help_slot
            && !self.help_available(t, usize::from(slot), target)
        {
            depth = max_csf(depth, 1.0);
        }
        self.field.at_depth(
            self.field.depth(point) + depth * YARD,
            point.y + width * outside * 0.75 * YARD,
        )
    }

    fn help_available(&self, t: &Tick<'_>, slot: usize, target: usize) -> bool {
        let Job::Zone(zone) = self.job(slot) else {
            return false;
        };
        let player = self.defender(slot);
        if !t.live(player)
            || self.defenders[slot]
                .claim
                .is_some_and(|claim| claim.target != target)
            || t.selected[slot].is_some_and(|r| {
                r.target != target
                    && matches!(
                        r.action,
                        MatchAction::Drive { .. } | MatchAction::Carry { .. }
                    )
            })
        {
            return false;
        }
        let receiver = self.target_pose(t, target).position;
        let helper = t.pose(player).position;
        self.field.depth(helper) >= self.field.depth(receiver) - YARD
            && if zone.deep_lane.is_some() {
                // A post helper can overlap a seam without aligning over an outside receiver.
                (receiver.y - self.field.lane_clamp(zone, receiver.y)).abs() <= 8.0 * YARD
            } else {
                self.field.underneath_window(zone, receiver)
            }
    }

    fn zone_aim(&self, t: &Tick<'_>, slot: usize, zone: &ZoneJob) -> Aim {
        if let Some(note) = t.notes[slot] {
            let fallback = self.zone_fallback(t, slot, zone);
            let point = if note.rule == CoverageRule::ShortStopSwitch {
                self.target_pose(t, note.target).position
            } else {
                fallback.point
            };
            return Aim::new(point, note.rule).target(note.target);
        }
        if let Some(pick) = t.selected[slot]
            && let Some(aim) = self.transient_aim(t, slot, zone, pick)
        {
            return aim;
        }
        if let Some(replacement) = self
            .check
            .pressure_replacements
            .iter()
            .find(|r| usize::from(r.dropper_slot) == slot)
            && t.mode == Mode::Read
            && t.elapsed <= i64::from(self.doc.recognition.early_read_ticks)
        {
            let Job::Rush(blitz) = self.job(usize::from(replacement.blitzer_slot)) else {
                unreachable!()
            };
            let hot = self.index(replacement.hot_read);
            let hot_pos = self.target_pose(t, hot).position;
            let seam = self.field.landmark(blitz.path[0], false);
            let spot = self.field.zone_spot(zone);
            let blend = t.elapsed as f32 / f32::from(self.doc.recognition.early_read_ticks);
            let mut opening = seam.lerp(spot, blend);
            opening.x = spot.x;
            if t.live(self.receiver(hot).player) && self.field.underneath_window(zone, hot_pos) {
                opening.y = 0.5 * (opening.y + hot_pos.y);
            }
            return Aim::new(
                opening,
                CoverageRule::PressureReplacement {
                    blitzer_slot: replacement.blitzer_slot,
                },
            )
            .target(hot);
        }
        self.zone_fallback(t, slot, zone)
    }

    pub(super) fn transient_aim(
        &self,
        t: &Tick<'_>,
        slot: usize,
        zone: &ZoneJob,
        pick: RuleMatch,
    ) -> Option<Aim> {
        let p = self.target_pose(t, pick.target).position;
        let spot = self.field.zone_spot(zone);
        let track = |leverage| self.leverage_aim(t, pick.target, p, leverage);
        let (point, contact, sprint) = match pick.action {
            MatchAction::Carry { .. } => return None,
            MatchAction::Cap { leverage, .. } => {
                let hip = track(leverage);
                (
                    self.field
                        .zone_aim(zone, self.field.cap_depth(zone, p), hip.y),
                    None,
                    false,
                )
            }
            MatchAction::Support { leverage, .. }
                if self.owner(pick.target).is_some() || self.field.underneath_window(zone, p) =>
            {
                let hip = track(leverage);
                (
                    self.field.zone_aim(zone, self.field.depth(hip), hip.y),
                    None,
                    false,
                )
            }
            MatchAction::Support { .. } => return None,
            MatchAction::Wall { .. }
                if self.field.depth(p) <= self.field.depth(spot) + 1.5 * YARD
                    && (p.y - spot.y).abs() <= zone.half_width_meters as f32 + YARD
                    && self.in_reach(t, slot, p, UNDERNEATH_REACH_SECONDS) =>
            {
                let depth = max_csf(self.field.depth(p) + 0.5 * YARD, 0.0);
                let y = clamp_cs(
                    p.y,
                    spot.y - zone.half_width_meters as f32,
                    spot.y + zone.half_width_meters as f32,
                );
                let contact = self.can_contact(t, slot, p).then_some(ContactRequest::Wall);
                (self.field.zone_aim(zone, depth, y), contact, false)
            }
            MatchAction::Wall { .. } => return None,
            MatchAction::Drive { receiver }
                if zone.eyes != ZoneEyes::Quarterback || self.qb_keys(t, p) =>
            {
                let target = self.underneath_read(t, slot, zone, receiver, pick.target)?;
                (
                    self.field
                        .zone_aim(zone, self.field.depth(target) + 0.5 * YARD, target.y),
                    None,
                    true,
                )
            }
            MatchAction::Drive { .. } => return None,
        };
        Some(Aim {
            contact,
            sprint,
            square: !sprint,
            ..Aim::new(
                point,
                CoverageRule::Match {
                    ordinal: pick.ordinal,
                    action: pick.action,
                },
            )
            .target(pick.target)
        })
    }

    fn can_contact(&self, t: &Tick<'_>, slot: usize, point: Vec2) -> bool {
        let player = self.defender(slot);
        t.mode == Mode::Read
            && flag(t.observation.contact_permitted, player)
            && (t.pose(player).position - point).length_squared() <= (1.5 * YARD) * (1.5 * YARD)
    }

    fn qb_keys(&self, t: &Tick<'_>, target: Vec2) -> bool {
        let offset = target - t.qb.position;
        t.qb_eyes.dot(offset) >= 0.85 * offset.length()
    }

    fn zone_fallback(&self, t: &Tick<'_>, slot: usize, zone: &ZoneJob) -> Aim {
        let spot = self.field.zone_spot(zone);
        if t.mode == Mode::Flight {
            return Aim::new(spot, CoverageRule::Landmark);
        }
        if zone.eyes == ZoneEyes::RunPass
            && t.observation.read == PlayRead::Undeclared
            && t.observation.ball.phase != BallPhase::Preparing
            && self.field.offense_vector(t.qb.velocity).x > -1.0
            && !self.recognition.iter().any(|r| r.released())
        {
            let read_depth = min_csf(self.field.depth(spot), 8.0 * YARD);
            return Aim::new(
                self.field.zone_aim(zone, read_depth, spot.y),
                CoverageRule::Landmark,
            );
        }
        if zone.deep_lane.is_some() {
            return self.deep_aim(t, zone, spot);
        }
        // Zone eyes follow the primary keys inside the window and let crossers come to them.
        if zone.eyes != ZoneEyes::Quarterback {
            for key in &zone.reads {
                let index = self.index(*key);
                let p = self.target_pose(t, index).position;
                if self.recognition[index].released()
                    && t.live(self.receiver(index).player)
                    && self.field.underneath_window(zone, p)
                    && self.in_reach(t, slot, p, 1.0)
                {
                    return Aim::new(
                        Vec2::new(spot.x, 0.5 * (spot.y + p.y)),
                        CoverageRule::Landmark,
                    );
                }
            }
        }
        Aim::new(spot, CoverageRule::Landmark)
    }

    fn deep_aim(&self, t: &Tick<'_>, zone: &ZoneJob, spot: Vec2) -> Aim {
        let mut threats = [None::<(f32, Vec2)>; 2];
        for (index, receiver) in self.formation.receivers.iter().flatten().enumerate() {
            if !t.live(receiver.player) || !self.recognition[index].released() {
                continue;
            }
            let pose = t.pose(receiver.player);
            let depth = self.field.depth(pose.position);
            let v = self.field.offense_vector(pose.velocity);
            if !self.field.deep_window(zone, pose.position)
                || (v.x < self.doc.recognition.direction_min_meters_per_second as f32
                    || v.x < v.y.abs())
                    && depth < self.field.depth(spot) - 5.0 * YARD
            {
                continue;
            }
            let score = depth
                + if zone.eyes == ZoneEyes::Quarterback && self.qb_keys(t, pose.position) {
                    YARD
                } else {
                    0.0
                };
            let threat = Some((score, pose.position));
            if threats[0].is_none_or(|(s, _)| score > s) {
                threats[1] = threats[0];
                threats[0] = threat;
            } else if threats[1].is_none_or(|(s, _)| score > s) {
                threats[1] = threat;
            }
        }
        let Some((_, primary)) = threats[0] else {
            return Aim::new(spot, CoverageRule::Landmark);
        };
        let (depth, y) = threats[1].map_or(
            (self.field.cap_depth(zone, primary), primary.y),
            |(_, second)| {
                (
                    max_csf(
                        self.field.cap_depth(zone, primary),
                        self.field.cap_depth(zone, second),
                    ),
                    (primary.y + second.y) * 0.5,
                )
            },
        );
        Aim::new(self.field.zone_aim(zone, depth, y), CoverageRule::Landmark)
    }

    fn rush_aim(
        &self,
        t: &Tick<'_>,
        position: Vec2,
        lane: &RushLane,
        waypoint: u8,
        rule: CoverageRule,
    ) -> (Aim, u8) {
        let mut next = usize::from(waypoint);
        while next < lane.path.len() {
            let point = self.field.landmark(lane.path[next], false);
            let reached = (point - position).length_squared() <= (1.25 * YARD) * (1.25 * YARD);
            if !reached {
                return (
                    Aim {
                        sprint: true,
                        square: false,
                        ..Aim::new(point, rule)
                    },
                    next as u8,
                );
            }
            next += 1;
        }
        let mut point = t.qb.position;
        if lane.contain {
            let side = self.field.side_sign(self.field.called_side(lane.side));
            let entry = self.field.landmark(*lane.path.last().unwrap(), false);
            point.y = side * max_csf(side * entry.y, side * point.y + 1.25 * YARD);
            // Gain the passer's depth before turning back inside.
            if self.field.depth(position) <= self.field.depth(t.qb.position) {
                point = t.qb.position;
            }
        }
        (
            Aim {
                sprint: true,
                square: false,
                ..Aim::new(point, rule)
            },
            next as u8,
        )
    }
}

fn movement(position: Vec2, aim: Vec2, sprint: bool, square: bool) -> MoveIntent {
    let delta = aim - position;
    // Scale first so even a very large valid field cannot overflow length squared.
    let scale = max_csf(max_csf(delta.x.abs(), delta.y.abs()), 1.0);
    let scaled = delta / scale;
    let length = scaled.length();
    let distance = length * scale;
    let direction = if distance <= 0.15 {
        Vec2::ZERO
    } else {
        scaled * (min_csf(distance, 1.0) / length)
    };
    MoveIntent {
        longitudinal: crate::num::canon_zerof(direction.x),
        lateral: crate::num::canon_zerof(direction.y),
        sprint: sprint && distance > 2.0 * YARD,
        keep_facing: square,
    }
}
