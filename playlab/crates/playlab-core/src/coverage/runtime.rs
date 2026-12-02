// SPDX-License-Identifier: Apache-2.0

mod assignments;
mod positioning;
#[cfg(test)]
mod scenarios;

use super::field::{Field, YARD};
use super::formation::{Formation, Receiver, SIDE_CAPACITY, in_backfield};
use super::recognition::RecognitionState;
use super::validate::{action_receiver, primary_reads};
use super::*;
use crate::ball::{BallPhase, BallSnapshot};
use crate::kernel::{Kernel, MoveIntent, Pose};
use crate::math::Math;
use crate::num::Vec2;

const UNDERNEATH_REACH_SECONDS: f32 = 1.35;
const CROSSING_LOOKAHEAD_SECONDS: f32 = 0.65;

/// Observable play read supplied by the authority.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub enum PlayRead {
    #[default]
    Undeclared,
    Pass,
    Scramble,
    Run,
}

/// Immutable committed inputs to one planning tick. Masks use kernel slots, with slot zero in
/// the least significant bit. Protection and contact permission are observations from the host.
pub struct CoverageObservation<'a> {
    pub players: &'a Kernel,
    pub ball: &'a BallSnapshot,
    pub read: PlayRead,
    pub inactive: u32,
    pub protecting: u32,
    pub contact_permitted: u32,
}

impl<'a> CoverageObservation<'a> {
    pub fn new(players: &'a Kernel, ball: &'a BallSnapshot) -> Self {
        Self {
            players,
            ball,
            read: PlayRead::Undeclared,
            inactive: 0,
            protecting: 0,
            contact_permitted: 0,
        }
    }

    fn live(&self, player: usize) -> bool {
        !flag(self.inactive, player)
    }
}

fn flag(mask: u32, player: usize) -> bool {
    mask & (1 << player) != 0
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum CoverageStepError {
    TickOrder,
    Observation,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum ContactRequest {
    Press,
    Wall,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum CoverageRule {
    Inactive,
    Suspended,
    Man(ManTechnique),
    Own,
    Landmark,
    Match { ordinal: usize, action: MatchAction },
    CarryConflict { ordinal: usize, owner: u8 },
    ExchangeDeclined { ordinal: usize },
    HandOff { ordinal: usize },
    Swap { ordinal: usize },
    ShortStopSwitch,
    PressureReplacement { blitzer_slot: u8 },
    Rush { gap: RushGap, contain: bool },
    GreenDog,
    Spy,
    Scramble,
    BreakOnBall,
}

#[derive(Clone, Copy, Debug, PartialEq)]
pub struct DefenderDecision {
    pub slot: u8,
    pub defender_id: i32,
    pub receiver_id: Option<i32>,
    /// Durable owner of receiver_id, in authored slot order.
    pub owner: Option<u8>,
    pub rule: CoverageRule,
    pub aim: Vec2,
    pub movement: MoveIntent,
    pub contact: Option<ContactRequest>,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct ReceiverDecision {
    pub key: ReceiverKey,
    pub receiver_id: i32,
    pub owner: Option<u8>,
    pub zone_help: Option<u8>,
    pub released: bool,
    pub uncovered: bool,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum CoverageEvent {
    Break { receiver_id: i32 },
    Uncovered { receiver_id: i32 },
}

#[derive(Clone, Debug, PartialEq)]
pub struct CoverageFrame {
    pub tick: i64,
    defenders: [Option<DefenderDecision>; SIDE_CAPACITY],
    receivers: [Option<ReceiverDecision>; SIDE_CAPACITY],
    breaks: u16,
    newly_uncovered: u16,
}

impl CoverageFrame {
    pub fn defenders(&self) -> impl Iterator<Item = &DefenderDecision> {
        self.defenders.iter().flatten()
    }

    pub fn receivers(&self) -> impl Iterator<Item = &ReceiverDecision> {
        self.receivers.iter().flatten()
    }

    /// Events are ordered by frozen receiver number. An exposure emits once until covered again.
    pub fn events(&self) -> impl Iterator<Item = CoverageEvent> + '_ {
        self.receivers().enumerate().flat_map(|(index, r)| {
            [
                (self.breaks & (1 << index) != 0).then_some(CoverageEvent::Break {
                    receiver_id: r.receiver_id,
                }),
                (self.newly_uncovered & (1 << index) != 0).then_some(CoverageEvent::Uncovered {
                    receiver_id: r.receiver_id,
                }),
            ]
            .into_iter()
            .flatten()
        })
    }
}

#[derive(Clone, Copy)]
struct Claim {
    target: usize,
    leverage: Leverage,
    source: Option<RuleMatch>,
}

#[derive(Clone, Copy)]
struct RuleMatch {
    ordinal: usize,
    action: MatchAction,
    target: usize,
}

#[derive(Clone, Copy)]
struct AssignmentNote {
    rule: CoverageRule,
    target: usize,
}

#[derive(Clone, Copy, Default)]
struct DefenderState {
    claim: Option<Claim>,
    green_dog: bool,
    waypoint: u8,
}

/// One snapped coverage. Authored data is borrowed and all mutable play state is inline.
pub struct Coverage<'a> {
    doc: &'a CoverageDocument,
    check: &'a CoverageCheck,
    formation: Formation,
    field: Field,
    snap_tick: i64,
    last_tick: Option<i64>,
    possession_left_qb: bool,
    recognition: [RecognitionState; SIDE_CAPACITY],
    defenders: [DefenderState; SIDE_CAPACITY],
    uncovered: u16,
}

impl<'a> Coverage<'a> {
    pub fn bind(
        doc: &'a CoverageDocument,
        snap: &SnapAlignment<'_>,
    ) -> Result<Self, CoverageBindError> {
        doc.validate_for(snap.format, snap.ruleset)
            .map_err(CoverageBindError::Document)?;
        let formation = Formation::bind(doc, snap)?;
        let check = doc
            .checks
            .iter()
            .find(|check| check.distribution == formation.distribution)
            .ok_or(CoverageBindError::UnsupportedDistribution(
                formation.distribution,
            ))?;
        let mut coverage = Self {
            doc,
            check,
            field: Field::new(doc, snap, formation.call),
            formation,
            snap_tick: snap.players.tick(),
            last_tick: None,
            possession_left_qb: false,
            recognition: [RecognitionState::default(); SIDE_CAPACITY],
            defenders: [DefenderState::default(); SIDE_CAPACITY],
            uncovered: 0,
        };
        for (slot, a) in check.assignments.iter().enumerate() {
            if let Job::Man(man) = &a.job {
                coverage.defenders[slot].claim = Some(Claim {
                    target: coverage.index(man.target),
                    leverage: man.leverage,
                    source: None,
                });
            }
        }
        Ok(coverage)
    }

    pub fn distribution(&self) -> Distribution {
        self.formation.distribution
    }
    pub fn call_side(&self) -> OffenseSide {
        self.formation.call
    }
    pub fn field_side(&self) -> OffenseSide {
        self.formation.field_side
    }
    pub fn passing_strength(&self) -> OffenseSide {
        self.formation.strength
    }

    pub fn receiver_id(&self, key: ReceiverKey) -> Option<i32> {
        self.distribution()
            .index(key)
            .and_then(|index| self.formation.receivers[index])
            .map(|r| r.id)
    }

    fn index(&self, key: ReceiverKey) -> usize {
        self.distribution().index(key).unwrap()
    }
    fn receiver(&self, index: usize) -> Receiver {
        self.formation.receivers[index].unwrap()
    }
    fn defender(&self, slot: usize) -> usize {
        self.formation.defenders[slot].unwrap().player
    }
    fn reaction(&self, slot: usize) -> i64 {
        self.formation.defenders[slot].unwrap().reaction
    }
    fn job(&self, slot: usize) -> &Job {
        &self.check.assignments[slot].job
    }

    /// Plan from committed kernel state. The first observation may be at the snap or the
    /// following tick. After that every tick must be supplied in order. Errors preserve state.
    pub fn step<M: Math>(
        &mut self,
        math: &mut M,
        observation: &CoverageObservation<'_>,
    ) -> Result<CoverageFrame, CoverageStepError> {
        self.step_at(math, observation, observation.players.tick())
    }

    fn step_at<M: Math>(
        &mut self,
        math: &mut M,
        observation: &CoverageObservation<'_>,
        tick: i64,
    ) -> Result<CoverageFrame, CoverageStepError> {
        self.validate_observation(observation, tick)?;
        self.last_tick = Some(tick);
        let elapsed = tick - self.snap_tick;
        let players = observation.players;
        let qb = players.pose(self.formation.quarterback);
        let qb_id = players.entity_id(self.formation.quarterback);
        let mode = match observation.ball.phase {
            BallPhase::InFlight if observation.read != PlayRead::Run => Mode::Flight,
            BallPhase::Snapping | BallPhase::Preparing | BallPhase::Possessed
                if !self.possession_left_qb
                    && observation.ball.owner.is_none_or(|id| id == qb_id)
                    && observation.read != PlayRead::Run =>
            {
                Mode::Read
            }
            _ => Mode::Suspended,
        };
        self.possession_left_qb |= observation.read == PlayRead::Run
            || matches!(
                observation.ball.phase,
                BallPhase::InFlight | BallPhase::Loose | BallPhase::Grounded | BallPhase::Dead
            )
            || matches!(
                observation.ball.phase,
                BallPhase::Possessed | BallPhase::Preparing
            ) && observation.ball.owner.is_some_and(|id| id != qb_id);
        let qb_eyes = if mode == Mode::Read {
            Vec2::new(math.cos(qb.heading) as f32, math.sin(qb.heading) as f32)
        } else {
            Vec2::ZERO
        };
        let mut context = Tick {
            observation,
            mode,
            elapsed,
            qb,
            qb_eyes,
            notes: [None; SIDE_CAPACITY],
            selected: [None; SIDE_CAPACITY],
            exchanged: 0,
        };
        for slot in 0..self.check.assignments.len() {
            if !context.live(self.defender(slot))
                || self.defenders[slot]
                    .claim
                    .is_some_and(|claim| !context.live(self.receiver(claim.target).player))
            {
                self.defenders[slot].claim = None;
            }
        }
        if mode == Mode::Read {
            for (index, &receiver) in self.formation.receivers.iter().enumerate() {
                let Some(receiver) = receiver else { break };
                if context.live(receiver.player) {
                    self.recognition[index].observe(
                        &self.field,
                        self.doc.recognition,
                        receiver,
                        players.pose(receiver.player),
                        elapsed,
                        flag(observation.protecting, receiver.player),
                    );
                }
            }
            self.resolve_assignments(&mut context);
        }

        let mut frame = CoverageFrame {
            tick,
            defenders: [None; SIDE_CAPACITY],
            receivers: [None; SIDE_CAPACITY],
            breaks: 0,
            newly_uncovered: 0,
        };
        for slot in 0..self.check.assignments.len() {
            frame.defenders[slot] = Some(self.decision(&context, slot));
        }
        let d = self.distribution();
        let keys = (1..=d.call_side)
            .map(|number| ReceiverKey::Numbered {
                side: CoverageSide::Call,
                number,
            })
            .chain((1..=d.away_side).map(|number| ReceiverKey::Numbered {
                side: CoverageSide::Away,
                number,
            }))
            .chain((1..=d.backfield).map(|number| ReceiverKey::Backfield { number }));
        let mut uncovered = 0;
        for (index, key) in keys.enumerate() {
            let receiver = self.receiver(index);
            let state = self.recognition[index];
            let owner = self.owner(index);
            let active = mode == Mode::Read && context.live(receiver.player);
            let zone_help = active
                .then(|| self.zone_help(&context, key, index, &frame))
                .flatten();
            let exposed = active && state.released() && owner.is_none() && zone_help.is_none();
            if exposed {
                uncovered |= 1 << index;
            }
            if active && state.break_tick() == Some(elapsed) {
                frame.breaks |= 1 << index;
            }
            frame.receivers[index] = Some(ReceiverDecision {
                key,
                receiver_id: receiver.id,
                owner: owner.map(|slot| slot as u8),
                zone_help,
                released: state.released(),
                uncovered: exposed,
            });
        }
        frame.newly_uncovered = uncovered & !self.uncovered;
        self.uncovered = uncovered;
        Ok(frame)
    }

    fn validate_observation(
        &self,
        observation: &CoverageObservation<'_>,
        tick: i64,
    ) -> Result<(), CoverageStepError> {
        let next = self.last_tick.unwrap_or(self.snap_tick).checked_add(1);
        if next != Some(tick) && !(self.last_tick.is_none() && tick == self.snap_tick) {
            return Err(CoverageStepError::TickOrder);
        }
        let players = observation.players;
        let ball = observation.ball;
        let mask = observation.inactive | observation.protecting | observation.contact_permitted;
        if players.len() != self.formation.len
            || players.step_seconds()
                != (1.0 / f64::from(self.doc.applicability.ruleset.tick_rate_hz)) as f32
            || mask >> players.len() != 0
            || self.formation.roster[..players.len()]
                .iter()
                .enumerate()
                .any(|(slot, &id)| players.entity_id(slot) != id)
            || ![
                ball.position.x,
                ball.position.y,
                ball.position.z,
                ball.velocity.x,
                ball.velocity.y,
                ball.velocity.z,
            ]
            .into_iter()
            .all(f32::is_finite)
        {
            return Err(CoverageStepError::Observation);
        }
        Ok(())
    }

    fn owner(&self, target: usize) -> Option<usize> {
        self.defenders
            .iter()
            .position(|s| s.claim.is_some_and(|claim| claim.target == target))
    }

    fn reads(&self, t: &Tick<'_>, slot: usize, read: RouteRead) -> bool {
        let target = self.index(read.receiver);
        t.live(self.receiver(target).player)
            && self.recognition[target].recognizes(
                read.cue,
                self.doc.recognition,
                t.elapsed,
                self.reaction(slot),
            )
    }

    fn target_pose(&self, t: &Tick<'_>, target: usize) -> Pose {
        t.pose(self.receiver(target).player)
    }

    fn in_reach(&self, t: &Tick<'_>, slot: usize, target: Vec2, seconds: f32) -> bool {
        let player = self.defender(slot);
        let reach = t
            .observation
            .players
            .physical(player)
            .max_sprint_speed_meters_per_second
            * seconds
            + YARD;
        t.live(player) && (t.pose(player).position - target).length_squared() <= reach * reach
    }

    fn underneath_read(
        &self,
        t: &Tick<'_>,
        slot: usize,
        zone: &ZoneJob,
        key: ReceiverKey,
        target: usize,
    ) -> Option<Vec2> {
        let pose = self.target_pose(t, target);
        let pos = pose.position;
        if self.field.underneath_window(zone, pos)
            && self.in_reach(t, slot, pos, UNDERNEATH_REACH_SECONDS)
        {
            return Some(pos);
        }
        // A primary back read can close the window from the inside as the back
        // emerges. Use reachable meeting space ahead of the observed swing.
        let is_primary_back = matches!(key, ReceiverKey::Backfield { .. })
            && primary_reads(self.job(slot)).contains(&key);
        if pose.velocity.y.abs() > pose.velocity.x.abs()
            && (-6.0 * YARD..=self.doc.recognition.short_depth_meters as f32)
                .contains(&self.field.depth(pos))
        {
            let intercept = self
                .field
                .clamp(pos + pose.velocity * CROSSING_LOOKAHEAD_SECONDS);
            if (is_primary_back || self.field.underneath_window(zone, intercept))
                && self.in_reach(t, slot, intercept, UNDERNEATH_REACH_SECONDS)
            {
                return Some(intercept);
            }
        }
        None
    }

    fn zone_help(
        &self,
        t: &Tick<'_>,
        key: ReceiverKey,
        index: usize,
        frame: &CoverageFrame,
    ) -> Option<u8> {
        let target = self.target_pose(t, index).position;
        let id = self.receiver(index).id;
        let velocity = self
            .field
            .offense_vector(self.target_pose(t, index).velocity);
        let threatening_depth = velocity.x
            >= self.doc.recognition.direction_min_meters_per_second as f32
            && velocity.x >= velocity.y.abs();
        for decision in frame.defenders() {
            let slot = usize::from(decision.slot);
            let Job::Zone(zone) = self.job(slot) else {
                continue;
            };
            if !t.live(self.defender(slot)) || self.defenders[slot].claim.is_some() {
                continue;
            }
            if decision.receiver_id == Some(id)
                && matches!(
                    decision.rule,
                    CoverageRule::ShortStopSwitch | CoverageRule::Match { .. }
                )
                && (self.in_reach(t, slot, target, UNDERNEATH_REACH_SECONDS)
                    || zone.deep_lane.is_some() && self.field.deep_window(zone, target))
            {
                return Some(decision.slot);
            }
            let window = if zone.deep_lane.is_some() {
                self.field.deep_window(zone, target)
                    && (threatening_depth
                        || self.field.depth(target)
                            >= self.field.depth(self.field.zone_spot(zone)) - 5.0 * YARD)
                    && self.in_reach(
                        t,
                        slot,
                        self.field
                            .at_depth(self.field.cap_depth(zone, target), target.y),
                        1.0,
                    )
            } else {
                self.underneath_read(t, slot, zone, key, index).is_some()
                    && (decision.receiver_id.is_none()
                        || decision.receiver_id == Some(id)
                        || (decision.aim - target).length_squared() <= 25.0 * YARD * YARD)
            };
            if window {
                return Some(decision.slot);
            }
        }
        None
    }
}

#[derive(Clone, Copy, PartialEq, Eq)]
enum Mode {
    Read,
    Flight,
    Suspended,
}

struct Tick<'a> {
    observation: &'a CoverageObservation<'a>,
    mode: Mode,
    elapsed: i64,
    qb: Pose,
    qb_eyes: Vec2,
    notes: [Option<AssignmentNote>; SIDE_CAPACITY],
    selected: [Option<RuleMatch>; SIDE_CAPACITY],
    exchanged: u16,
}

impl Tick<'_> {
    fn pose(&self, player: usize) -> Pose {
        self.observation.players.pose(player)
    }
    fn live(&self, player: usize) -> bool {
        self.observation.live(player)
    }
}
