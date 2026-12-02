// SPDX-License-Identifier: Apache-2.0

use core::cmp::Ordering;

use super::*;
use crate::kernel::{Kernel, MAX_PLAYERS};
use crate::num::Vec2;
use crate::ruleset::METERS_PER_YARD;
use crate::schema::PositionRole;

pub(super) const SIDE_CAPACITY: usize = MAX_PLAYERS / 2;
const BREAK_REACTION_BASE_TICKS: i64 = 6;
const BACKFIELD_DEPTH: f32 = (2.0 * METERS_PER_YARD) as f32;
const ATTACHED_WIDTH: f32 = (1.5 * METERS_PER_YARD) as f32;
const BUNCH_WIDTH: f32 = (3.0 * METERS_PER_YARD) as f32;

/// Right and left are from the offense's point of view (ADR-019).
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum OffenseSide {
    Left,
    Right,
}

impl OffenseSide {
    pub(super) const fn sign(self) -> f64 {
        match self {
            Self::Left => 1.0,
            Self::Right => -1.0,
        }
    }

    pub(super) const fn opposite(self) -> Self {
        match self {
            Self::Left => Self::Right,
            Self::Right => Self::Left,
        }
    }

    const fn index(self) -> usize {
        match self {
            Self::Left => 0,
            Self::Right => 1,
        }
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum AttackDirection {
    PositiveX,
    NegativeX,
}

impl AttackDirection {
    pub(super) const fn sign(self) -> f64 {
        match self {
            Self::PositiveX => 1.0,
            Self::NegativeX => -1.0,
        }
    }
}

/// Eligibility and on-line status have already been admitted by the offense and rule authority.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct EligibleReceiver {
    pub entity_id: i32,
    pub on_line: bool,
    pub role: PositionRole,
}

/// Host binding in authored slot order, with awareness normalized to [0, 1].
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct DefenderBinding {
    pub entity_id: i32,
    pub awareness: f32,
}

/// Call with the final, admitted snap alignment. Rebind from new alignment to preview a shift.
pub struct SnapAlignment<'a> {
    pub players: &'a Kernel,
    pub ruleset: &'a Ruleset,
    pub format: CoverageFormat,
    pub attack: AttackDirection,
    pub los_x: f32,
    pub snap_y: f32,
    /// Outside shoulders of both tackles, ascending in world Y. A tackle-less host supplies
    /// its admitted protection box bounds in the same coordinates.
    pub tackle_box_y: [f32; 2],
    pub quarterback: i32,
    pub eligibles: &'a [EligibleReceiver],
    pub defenders: &'a [DefenderBinding],
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum CoverageBindError {
    Document(CoverageError),
    Geometry,
    Roster,
    UnsupportedDistribution(Distribution),
}

#[derive(Clone, Copy, Debug)]
pub(super) struct Receiver {
    pub(super) id: i32,
    pub(super) player: usize,
    pub(super) side: Option<OffenseSide>,
}

#[derive(Clone, Copy, Debug)]
pub(super) struct Defender {
    pub(super) player: usize,
    pub(super) reaction: i64,
}

pub(super) struct Formation {
    pub(super) receivers: [Option<Receiver>; SIDE_CAPACITY],
    pub(super) defenders: [Option<Defender>; SIDE_CAPACITY],
    pub(super) roster: [i32; MAX_PLAYERS],
    pub(super) len: usize,
    pub(super) quarterback: usize,
    pub(super) field_side: OffenseSide,
    pub(super) strength: OffenseSide,
    bunch: [u16; SIDE_CAPACITY],
    pub(super) call: OffenseSide,
    pub(super) distribution: Distribution,
}

impl Formation {
    pub(super) fn bind(
        doc: &CoverageDocument,
        snap: &SnapAlignment<'_>,
    ) -> Result<Self, CoverageBindError> {
        use CoverageBindError::{Geometry, Roster};

        let field = snap.ruleset;
        let half_width = field.sideline_y_meters() as f32;
        let end_line = field.end_line_x_meters() as f32;
        let [tackle_lo, tackle_hi] = snap.tackle_box_y;
        if !(-end_line..end_line).contains(&snap.los_x)
            || f64::from(snap.los_x) * snap.attack.sign() >= field.end_line_x_meters()
            || !(-half_width..=half_width).contains(&snap.snap_y)
            || !(-half_width..tackle_hi).contains(&tackle_lo)
            || tackle_hi > half_width
            || !(tackle_lo..=tackle_hi).contains(&snap.snap_y)
        {
            return Err(Geometry);
        }
        let players = snap.players;
        let side_len = usize::from(field.players_per_side);
        if players.len() != side_len * 2
            || snap.defenders.len() != side_len
            || snap.eligibles.is_empty()
            || snap.eligibles.len() >= side_len
        {
            return Err(Roster);
        }
        let mut roster = [0; MAX_PLAYERS];
        for (slot, id) in roster[..players.len()].iter_mut().enumerate() {
            *id = players.entity_id(slot);
        }
        if players
            .entity_order()
            .windows(2)
            .any(|p| roster[usize::from(p[0])] == roster[usize::from(p[1])])
        {
            return Err(Roster);
        }
        let find = |id| {
            roster[..players.len()]
                .iter()
                .position(|&value| value == id)
                .ok_or(Roster)
        };
        let quarterback = find(snap.quarterback)?;
        let offense = players.team_id(quarterback);
        let defense = players.team_id(find(snap.defenders[0].entity_id)?);
        if offense == defense
            || (0..players.len()).any(|slot| {
                let team = players.team_id(slot);
                team != offense && team != defense
            })
        {
            return Err(Roster);
        }

        let mut seen = 1 << quarterback;
        let mut defenders = [None; SIDE_CAPACITY];
        for (slot, binding) in snap.defenders.iter().enumerate() {
            let player = find(binding.entity_id)?;
            if players.team_id(player) != defense
                || seen & (1 << player) != 0
                || !(0.0..=1.0).contains(&binding.awareness)
            {
                return Err(Roster);
            }
            seen |= 1 << player;
            defenders[slot] = Some(Defender {
                player,
                reaction: BREAK_REACTION_BASE_TICKS
                    + crate::num::round_ties_even((1.0 - f64::from(binding.awareness)) * 6.0)
                        as i64,
            });
        }

        let mut eligible = [None; SIDE_CAPACITY];
        let mut attached = [0; 2];
        let mut counts = [0; 3];
        let attack = snap.attack.sign() as f32;
        let [left, right] = [OffenseSide::Left, OffenseSide::Right];
        for (index, binding) in snap.eligibles.iter().enumerate() {
            let player = find(binding.entity_id)?;
            if players.team_id(player) != offense || seen & (1 << player) != 0 {
                return Err(Roster);
            }
            seen |= 1 << player;
            let p = players.pose(player).position;
            let depth = (p.x - snap.los_x) * attack;
            let side = if depth <= -BACKFIELD_DEPTH && (tackle_lo..=tackle_hi).contains(&p.y) {
                None
            } else {
                let side = if (p.y - snap.snap_y) * attack >= 0.0 {
                    left
                } else {
                    right
                };
                let tackle = if attack * side.sign() as f32 > 0.0 {
                    tackle_hi
                } else {
                    tackle_lo
                };
                let outside_tackle = (p.y - tackle) * attack * side.sign() as f32;
                if binding.role == PositionRole::TightEnd
                    && binding.on_line
                    && (0.0..=ATTACHED_WIDTH).contains(&outside_tackle)
                {
                    attached[side.index()] += 1;
                }
                Some(side)
            };
            counts[side.map_or(2, OffenseSide::index)] += 1;
            eligible[index] = Some(Receiver {
                id: binding.entity_id,
                player,
                side,
            });
        }

        let field_side = if f64::from(snap.snap_y) * snap.attack.sign() < 0.0 {
            left
        } else {
            right
        };
        let strength = match (counts[0], attached[0]).cmp(&(counts[1], attached[1])) {
            Ordering::Greater => left,
            Ordering::Less => right,
            Ordering::Equal => field_side,
        };
        let call = match doc.orient_by {
            Orientation::PassingStrength => strength,
            Orientation::Field => field_side,
            Orientation::Boundary => field_side.opposite(),
        };
        let distribution = Distribution {
            call_side: counts[call.index()],
            away_side: counts[call.opposite().index()],
            backfield: counts[2],
        };
        // Eligible IDs are unique, so the last tie breaker gives a total order.
        let group = |r: Receiver| match r.side {
            Some(side) if side == call => 0,
            Some(_) => 1,
            None => 2,
        };
        let numbers = &mut eligible[..snap.eligibles.len()];
        numbers.sort_unstable_by(|a, b| {
            let (a, b) = (a.unwrap(), b.unwrap());
            let (pa, pb) = (
                players.pose(a.player).position,
                players.pose(b.player).position,
            );
            let width = |p: Vec2| (p.y - snap.snap_y).abs();
            let depth = |p: Vec2| (p.x - snap.los_x).abs();
            group(a)
                .cmp(&group(b))
                .then_with(|| {
                    if a.side.is_none() {
                        depth(pa)
                            .partial_cmp(&depth(pb))
                            .unwrap()
                            .then_with(|| width(pb).partial_cmp(&width(pa)).unwrap())
                    } else {
                        width(pb)
                            .partial_cmp(&width(pa))
                            .unwrap()
                            .then_with(|| depth(pa).partial_cmp(&depth(pb)).unwrap())
                    }
                })
                .then_with(|| a.id.cmp(&b.id))
        });
        let mut bunch = [0; SIDE_CAPACITY];
        for (i, a) in numbers.iter().flatten().enumerate() {
            for (j, b) in numbers.iter().flatten().enumerate().skip(i + 1) {
                for (k, c) in numbers.iter().flatten().enumerate().skip(j + 1) {
                    if let Some(side) = a.side
                        && b.side == Some(side)
                        && c.side == Some(side)
                        && clustered([a, b, c].map(|r| players.pose(r.player).position))
                    {
                        bunch[i] |= (1 << j) | (1 << k);
                        bunch[j] |= (1 << i) | (1 << k);
                        bunch[k] |= (1 << i) | (1 << j);
                    }
                }
            }
        }
        Ok(Self {
            receivers: eligible,
            defenders,
            roster,
            len: players.len(),
            quarterback,
            field_side,
            strength,
            bunch,
            call,
            distribution,
        })
    }

    pub(super) fn bunch_for(&self, a: usize, b: usize) -> bool {
        self.bunch[a] & (1 << b) != 0
    }
}

fn clustered([a, b, c]: [Vec2; 3]) -> bool {
    [(a, b), (a, c), (b, c)]
        .into_iter()
        .all(|(a, b)| (a.y - b.y).abs() <= BUNCH_WIDTH && (a.x - b.x).abs() <= BACKFIELD_DEPTH)
}

pub(super) fn in_backfield(depth: f32, y: f32, box_y: [f32; 2]) -> bool {
    depth <= -BACKFIELD_DEPTH && (box_y[0]..=box_y[1]).contains(&y)
}
