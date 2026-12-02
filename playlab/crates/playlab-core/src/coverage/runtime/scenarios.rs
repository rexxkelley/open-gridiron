// SPDX-License-Identifier: Apache-2.0

extern crate std;

use super::*;
use crate::kernel::{MAX_PLAYERS, PhysicalProperties, PlayerInit};
use crate::locomotion;
use crate::math::LibmMath;
use crate::num::{Quaternion, Vec3};
use crate::ruleset::FIXED_TICK_RATE_HZ;
use crate::schema::PositionRole;

const C1: ReceiverKey = numbered(CoverageSide::Call, 1);
const C2: ReceiverKey = numbered(CoverageSide::Call, 2);
const C3: ReceiverKey = numbered(CoverageSide::Call, 3);
const A1: ReceiverKey = numbered(CoverageSide::Away, 1);
const A2: ReceiverKey = numbered(CoverageSide::Away, 2);
const B1: ReceiverKey = ReceiverKey::Backfield { number: 1 };

const fn numbered(side: CoverageSide, number: u8) -> ReceiverKey {
    ReceiverKey::Numbered { side, number }
}

macro_rules! install {
    ($name:literal) => {{
        let data = include_bytes!(concat!("../../../../../content/coverages/", $name, ".json"));
        let doc = load_coverage(data).unwrap_or_else(|e| panic!("{}: {e:?}", $name));
        assert_eq!(doc.id, $name);
        doc
    }};
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
enum Concept {
    Verticals,
    Trips,
    Mesh,
    FlatWheel,
    BoundaryTrips,
    Empty,
}

const CONCEPTS: [Concept; 4] = [
    Concept::Verticals,
    Concept::Trips,
    Concept::Mesh,
    Concept::FlatWheel,
];

struct Rep {
    players: [PlayerInit; MAX_PLAYERS],
    rules: Ruleset,
    ball: BallSnapshot,
    eligibles: [EligibleReceiver; 5],
    defenders: [DefenderBinding; SIDE_CAPACITY],
    concept: Concept,
    los: f32,
    spot: f32,
    attack: AttackDirection,
    inactive: u32,
    protecting: u32,
    contact: u32,
    read: PlayRead,
}

impl Rep {
    fn new(concept: Concept) -> Self {
        let mut players = core::array::from_fn(|i| PlayerInit {
            entity_id: i as i32 + 1,
            player_id: i as i32 + 1,
            team_id: if i < SIDE_CAPACITY { 1 } else { 2 },
            pose: Pose::default(),
            physical: PhysicalProperties::WIDE_RECEIVER,
        });
        players[0].pose.position = Vec2::new(-5.0, 0.0);
        for (index, player) in players[1..6].iter_mut().enumerate() {
            player.pose.position = Vec2::new(0.0, index as f32 - 2.0);
        }
        let attached = if concept == Concept::Trips || concept == Concept::Empty {
            -3.9
        } else {
            6.5
        };
        for (i, point) in [
            Vec2::new(0.0, -16.0),
            Vec2::new(-0.5, -6.8),
            Vec2::new(0.0, 16.0),
            Vec2::new(0.0, attached),
            if concept == Concept::Empty {
                Vec2::new(-0.5, 6.5)
            } else {
                Vec2::new(-4.0, 0.0)
            },
        ]
        .into_iter()
        .enumerate()
        {
            players[6 + i].pose.position = point;
        }
        if concept == Concept::BoundaryTrips {
            players[7].pose.position.y = 6.8;
            players[8].pose.position.y = 16.0;
            players[9].pose.position.y = 3.9;
        }
        let eligibles = core::array::from_fn(|i| EligibleReceiver {
            entity_id: (7 + i) as i32,
            on_line: i == 0 || i == 2 || i == 3,
            role: if i == 3 {
                PositionRole::TightEnd
            } else {
                PositionRole::Receiver
            },
        });
        let defenders = core::array::from_fn(|i| DefenderBinding {
            entity_id: (12 + i) as i32,
            awareness: 1.0,
        });
        Self {
            players,
            eligibles,
            defenders,
            concept,
            rules: Ruleset::pro_2025(),
            ball: BallSnapshot {
                id: 1,
                phase: BallPhase::Preparing,
                owner: Some(1),
                position: Vec3::new(-5.0, 0.0, 1.0),
                velocity: Vec3::ZERO,
                orientation: Quaternion::IDENTITY,
                angular_velocity: Vec3::ZERO,
            },
            los: 0.0,
            spot: 0.0,
            attack: AttackDirection::PositiveX,
            inactive: 0,
            protecting: 0,
            contact: 0,
            read: PlayRead::Pass,
        }
    }

    fn kernel(&self) -> Kernel {
        Kernel::new(
            &self.players,
            u32::from(FIXED_TICK_RATE_HZ),
            Vec2::new(80.0, 40.0),
        )
        .unwrap()
    }

    fn bind<'a>(&self, doc: &'a CoverageDocument) -> Result<Coverage<'a>, CoverageBindError> {
        let players = self.kernel();
        Coverage::bind(
            doc,
            &SnapAlignment {
                players: &players,
                ruleset: &self.rules,
                format: CoverageFormat::Pro11,
                attack: self.attack,
                los_x: self.los,
                snap_y: self.spot,
                tackle_box_y: [self.spot - 2.6, self.spot + 2.6],
                quarterback: 1,
                eligibles: &self.eligibles,
                defenders: &self.defenders,
            },
        )
    }

    fn start_defense(&mut self, coverage: &Coverage<'_>) {
        for slot in 0..SIDE_CAPACITY {
            let pose = match coverage.job(slot) {
                Job::Zone(zone) => coverage.field.zone_spot(zone),
                Job::Rush(lane) => {
                    let spot = coverage.field.landmark(lane.path[0], false);
                    coverage.field.at_depth(0.8, spot.y)
                }
                Job::Man(man) => {
                    let target = self.players[coverage.receiver(coverage.index(man.target)).player]
                        .pose
                        .position;
                    coverage.field.at_depth(
                        coverage.field.depth(target) + man.cushion_meters as f32,
                        target.y,
                    )
                }
                Job::Spy(spy) => coverage.field.landmark(spy.landmark, true),
            };
            self.players[slot + SIDE_CAPACITY].pose.position = pose;
        }
    }

    fn observation<'a>(&'a self, players: &'a Kernel) -> CoverageObservation<'a> {
        CoverageObservation {
            players,
            ball: &self.ball,
            read: self.read,
            inactive: self.inactive,
            protecting: self.protecting,
            contact_permitted: self.contact,
        }
    }

    fn observe(&self, coverage: &mut Coverage<'_>, tick: i64) -> CoverageFrame {
        coverage
            .step_at(&mut LibmMath, &self.observation(&self.kernel()), tick)
            .unwrap()
    }

    fn move_defense(&mut self, frame: &CoverageFrame) {
        for d in frame.defenders() {
            let player = &mut self.players[usize::from(d.slot) + SIDE_CAPACITY];
            player.pose = locomotion::advance(
                &mut LibmMath,
                player.pose,
                d.movement,
                &player.physical,
                1.0 / 60.0,
                Vec2::new(80.0, 40.0),
                false,
                None,
            );
        }
    }

    fn offense(&mut self, tick: i64) {
        assert!(self.attack == AttackDirection::PositiveX);
        for i in 6..=10 {
            let v = match (self.concept, i, tick) {
                (Concept::Mesh, 7, 9..) => Vec2::new(1.3, 8.0),
                (Concept::Mesh, 9, 9..) => Vec2::new(1.3, -8.0),
                (Concept::FlatWheel, 7, ..=24) => Vec2::new(1.2, -8.0),
                (Concept::FlatWheel, 10, _) => Vec2::ZERO,
                (Concept::Trips | Concept::BoundaryTrips, 10, _) => Vec2::new(2.3, 4.8),
                (Concept::Mesh, 10, 45..) | (Concept::Verticals, 10, 25..) => Vec2::new(2.5, -3.6),
                (Concept::Empty, 10, _) | (_, 6..=9, _) => Vec2::new(8.8, 0.0),
                _ => Vec2::ZERO,
            };
            self.players[i].pose.velocity = v;
            if tick != 0 {
                self.players[i].pose.position = self.players[i].pose.position + v / 60.0;
            }
        }
    }
}

fn defender(frame: &CoverageFrame, slot: usize) -> &DefenderDecision {
    frame.defenders().nth(slot).unwrap()
}

fn receiver(frame: &CoverageFrame, key: ReceiverKey) -> &ReceiverDecision {
    frame.receivers().find(|r| r.key == key).unwrap()
}

fn run(doc: &CoverageDocument, concept: Concept, assert_coverage: bool) -> (Rep, CoverageFrame) {
    let mut rep = Rep::new(concept);
    let mut coverage = rep.bind(doc).unwrap();
    rep.start_defense(&coverage);
    let mut last = None;
    for tick in 0..=75 {
        rep.offense(tick);
        let frame = rep.observe(&mut coverage, tick);
        let mut owned = 0;
        for d in frame.defenders() {
            assert_eq!(d.movement.admit(), Some(d.movement));
        }
        for r in frame.receivers() {
            if let Some(slot) = r.owner {
                assert!(!flag(owned, usize::from(slot)));
                owned |= 1 << slot;
            }
            if assert_coverage {
                assert!(
                    !r.uncovered,
                    "{} {concept:?} tick {tick}: {r:?}, {:?}: {:?}",
                    doc.id,
                    rep.players[(r.receiver_id - 1) as usize].pose.position,
                    frame
                        .defenders()
                        .map(|d| (
                            d.slot,
                            d.rule,
                            d.aim,
                            rep.players[(d.defender_id - 1) as usize].pose.position
                        ))
                        .collect::<alloc::vec::Vec<_>>()
                );
            }
        }
        if tick == 14 && concept == Concept::FlatWheel {
            let c2 = receiver(&frame, C2);
            if doc.id == "cover-3-match" || doc.id == "quarters" {
                assert_eq!(c2.owner, None);
                assert_eq!(c2.zone_help, Some(8));
            }
        }
        rep.move_defense(&frame);
        last = Some(frame);
    }
    (rep, last.unwrap())
}

#[test]
fn cover_1_four_concepts() {
    let doc = install!("cover-1");
    for concept in CONCEPTS {
        let (rep, frame) = run(&doc, concept, true);
        let expected = if concept == Concept::Trips {
            [(A1, 6), (B1, 4), (C1, 7), (C2, 8), (C3, 5)]
        } else {
            [(A1, 6), (A2, 4), (C1, 7), (C2, 8), (B1, 5)]
        };
        for (key, slot) in expected {
            assert_eq!(
                receiver(&frame, key).owner,
                Some(slot),
                "{concept:?} {key:?}"
            );
        }
        let call_corner = defender(&frame, 7);
        assert!(
            call_corner.aim.y < rep.players[6].pose.position.y,
            "{concept:?}: {call_corner:?}"
        );
        std::println!("cover-1 {concept:?}: PASS");
    }
}

fn match_four_concepts(doc: &CoverageDocument, quarters: bool) {
    for concept in CONCEPTS {
        let (rep, frame) = run(doc, concept, true);
        let c2 = if quarters { 10 } else { 8 };
        let a2 = if quarters { 9 } else { 4 };
        let c3 = if quarters { 9 } else { 5 };
        assert_eq!(receiver(&frame, C1).owner, Some(7), "{concept:?}");
        assert_eq!(receiver(&frame, A1).owner, Some(6), "{concept:?}");
        match concept {
            Concept::Trips => {
                assert_eq!(receiver(&frame, C2).owner, Some(c2));
                assert_eq!(receiver(&frame, C3).owner, Some(c3));
                assert_eq!(receiver(&frame, B1).zone_help, Some(4));
            }
            Concept::Mesh => {
                assert_eq!(receiver(&frame, C2).owner, None);
                assert_eq!(receiver(&frame, A2).owner, None);
                for key in [C2, A2] {
                    assert!(receiver(&frame, key).zone_help.is_some());
                }
            }
            Concept::FlatWheel | Concept::Verticals => {
                assert_eq!(receiver(&frame, C2).owner, Some(c2));
                assert_eq!(receiver(&frame, A2).owner, Some(a2));
            }
            _ => unreachable!(),
        }
        assert!(
            defender(&frame, 7).aim.y < rep.players[6].pose.position.y,
            "{concept:?}"
        );
        let c2_aim = defender(&frame, usize::from(c2)).aim;
        if concept != Concept::Mesh {
            let target = rep.players[7].pose.position;
            assert_eq!(
                c2_aim.y > target.y,
                quarters,
                "{concept:?} {c2_aim:?} {target:?}"
            );
        }
        std::println!("{} {concept:?}: PASS", doc.id);
    }
}

#[test]
fn cover_3_match_four_concepts() {
    match_four_concepts(&install!("cover-3-match"), false);
}

#[test]
fn quarters_four_concepts() {
    match_four_concepts(&install!("quarters"), true);
}

#[test]
fn cover_0_rushes_six_and_locks_inside() {
    let (rep, frame) = run(&install!("cover-0"), Concept::Verticals, true);
    assert_eq!(
        frame
            .defenders()
            .filter(|r| matches!(r.rule, CoverageRule::Rush { .. }))
            .count(),
        6
    );
    assert!(defender(&frame, 7).aim.y > rep.players[6].pose.position.y);
    assert_eq!(receiver(&frame, C2).owner, Some(8));
    std::println!("cover-0 Verticals: PASS");
}

#[test]
fn cover_2_midpoints_both_verticals_from_the_half() {
    let (rep, frame) = run(&install!("cover-2"), Concept::Verticals, false);
    assert_eq!(receiver(&frame, C1).owner, None);
    assert_eq!(receiver(&frame, C1).zone_help, Some(10));
    assert_ne!(receiver(&frame, C2).zone_help, None);
    assert!(
        (rep.players[6].pose.position.y..rep.players[7].pose.position.y)
            .contains(&defender(&frame, 10).aim.y)
    );
    std::println!("cover-2 Verticals: PASS");
}

#[test]
fn two_man_preserves_inside_trail_with_top_help() {
    let (rep, frame) = run(&install!("2-man"), Concept::Verticals, true);
    let trail = defender(&frame, 7);
    let receiver_pos = rep.players[6].pose.position;
    assert_eq!(trail.owner, Some(7));
    assert!(trail.aim.y > receiver_pos.y && trail.aim.x < receiver_pos.x);
    std::println!("2-man Verticals: PASS");
}

#[test]
fn sky_and_cloud_exchange_the_call_flat_and_third() {
    let (_, sky) = run(&install!("cover-3-sky"), Concept::Verticals, false);
    let (_, cloud) = run(&install!("cover-3-cloud"), Concept::Verticals, false);
    assert_eq!(receiver(&sky, C1).zone_help, Some(7));
    assert_eq!(receiver(&cloud, C1).zone_help, Some(10));
    assert!(defender(&sky, 7).aim.x > defender(&sky, 10).aim.x);
    assert!(defender(&cloud, 10).aim.x > defender(&cloud, 7).aim.x);
    std::println!("cover-3-sky Verticals: PASS\ncover-3-cloud Verticals: PASS");
}

#[test]
fn cover_6_checks_trips_into_the_boundary() {
    let (_, frame) = run(&install!("cover-6"), Concept::BoundaryTrips, false);
    assert_eq!(receiver(&frame, C1).owner, Some(7));
    assert_eq!(receiver(&frame, A1).zone_help, Some(9));
    assert_eq!(
        receiver(&frame, numbered(CoverageSide::Away, 3)).owner,
        None
    );
    std::println!("cover-6 BoundaryTrips: PASS");
}

#[test]
fn tampa_2_sends_the_mike_down_the_pole() {
    let (rep, frame) = run(&install!("tampa-2"), Concept::Trips, false);
    assert!(defender(&frame, 5).aim.x > 18.0 * YARD);
    assert!(defender(&frame, 5).aim.y.abs() < 8.0 * YARD);
    assert!(defender(&frame, 10).aim.x > rep.players[7].pose.position.x);
    std::println!("tampa-2 Trips: PASS");
}

#[test]
fn fire_zone_replaces_both_blitzers_at_the_snap() {
    let doc = install!("fire-zone");
    let mut rep = Rep::new(Concept::Trips);
    let mut coverage = rep.bind(&doc).unwrap();
    rep.start_defense(&coverage);
    let snap = rep.observe(&mut coverage, 0);
    assert_eq!(
        defender(&snap, 0).rule,
        CoverageRule::PressureReplacement { blitzer_slot: 4 }
    );
    assert_eq!(defender(&snap, 10).receiver_id, Some(8));
    assert_eq!(
        defender(&snap, 10).rule,
        CoverageRule::PressureReplacement { blitzer_slot: 8 }
    );
    assert_eq!(
        defender(&snap, 8).rule,
        CoverageRule::Rush {
            gap: RushGap::Edge,
            contain: true
        }
    );
    let (_, frame) = run(&doc, Concept::Trips, false);
    assert_eq!(
        frame
            .defenders()
            .filter(|r| matches!(r.rule, CoverageRule::Rush { .. }))
            .count(),
        5
    );
    std::println!("fire-zone Trips: PASS");
}

#[test]
fn bracket_helps_the_primary_with_complementary_leverage() {
    let (rep, frame) = run(&install!("cover-1-bracket"), Concept::Verticals, true);
    let primary = defender(&frame, 7);
    let help = defender(&frame, 10);
    assert!(
        primary.aim.y < rep.players[6].pose.position.y
            && help.aim.y > rep.players[6].pose.position.y
    );
    assert_eq!(help.owner, Some(7));
    std::println!("cover-1-bracket Verticals: PASS");
}

#[test]
fn robber_drives_the_mesh_from_the_hole_without_taking_ownership() {
    let doc = install!("cover-1-robber");
    let mut rep = Rep::new(Concept::Mesh);
    let mut coverage = rep.bind(&doc).unwrap();
    rep.start_defense(&coverage);
    rep.players[0].pose.heading = 0.1;
    let mut cut = false;
    for tick in 0..=75 {
        rep.offense(tick);
        let frame = rep.observe(&mut coverage, tick);
        let robber = defender(&frame, 10);
        if let CoverageRule::Match {
            action: MatchAction::Drive { .. },
            ..
        } = robber.rule
        {
            assert!(robber.owner.is_some_and(|slot| slot != 10));
            cut = true;
        }
        rep.move_defense(&frame);
    }
    assert!(cut);
    std::println!("cover-1-robber Mesh: PASS");
}

#[test]
fn short_stop_switch_waits_for_two_playable_windows_and_keeps_the_seam_owner() {
    let doc = install!("cover-3-match");
    let mut rep = Rep::new(Concept::Verticals);
    rep.los = 50.5;
    rep.defenders[7].awareness = 0.0;
    for player in &mut rep.players[..SIDE_CAPACITY] {
        player.pose.position.x += rep.los;
    }
    let mut coverage = rep.bind(&doc).unwrap();
    let available = rep.rules.end_line_x_meters() as f32 - rep.los;
    assert!((coverage.field.vertical_depth - available * 0.6).abs() < 1e-5);
    rep.start_defense(&coverage);
    let mut switched = None;
    let mut declined = false;
    for tick in 0..=53 {
        let short = &mut rep.players[6].pose;
        short.velocity = if tick < 26 {
            Vec2::new(3.0, 0.0)
        } else {
            Vec2::ZERO
        };
        short.position.x = rep.los + 0.05 * tick.min(25) as f32;
        let seam = &mut rep.players[7].pose;
        seam.velocity = if tick <= 26 {
            Vec2::new(9.0, 0.0)
        } else {
            Vec2::new(1.6, 0.0)
        };
        if tick > 0 {
            seam.position.x += seam.velocity.x / 60.0;
        }

        // The corner is too wide of the seam on the first read. Move him into range.
        rep.players[SIDE_CAPACITY + 7].pose.position.y = 9.5 - (tick - 8).max(0) as f32 * 0.15;
        let frame = rep.observe(&mut coverage, tick);
        if tick == 0 {
            assert!(
                (defender(&frame, 9).aim.x - (rep.rules.end_line_x_meters() as f32 - YARD)).abs()
                    < 1e-5
            );
        }
        if tick == 24 {
            assert_eq!(
                receiver(&frame, C2).owner,
                Some(8),
                "compressed vertical should be live"
            );
        }
        if matches!(
            defender(&frame, 7).rule,
            CoverageRule::ExchangeDeclined { .. }
        ) {
            declined = true;
            assert_eq!(receiver(&frame, C2).owner, Some(8));
            assert_ne!(defender(&frame, 8).rule, CoverageRule::ShortStopSwitch);
        }
        if defender(&frame, 7).rule == CoverageRule::ShortStopSwitch {
            assert!(declined);
            assert!(switched.replace(tick).is_none());
            assert_eq!(defender(&frame, 8).rule, CoverageRule::ShortStopSwitch);
            assert_eq!(defender(&frame, 8).receiver_id, Some(7));
            assert_eq!(receiver(&frame, C2).owner, Some(7));
            assert_eq!(receiver(&frame, C1).zone_help, Some(8));
        }
        if switched.is_some() {
            assert_eq!(receiver(&frame, C2).owner, Some(7));
        }
    }
    assert_eq!(switched, Some(48));
}

#[test]
fn awareness_delays_the_wheel_break_once_without_resetting_on_a_steady_stem() {
    let mut doc = install!("cover-1");
    // D-077 fixes the baseline for runtime. The authored field round-trips for compatibility.
    doc.recognition.break_reaction_ticks = 0;
    let mut sharp = Rep::new(Concept::FlatWheel);
    let mut slow = Rep::new(Concept::FlatWheel);
    slow.defenders[8].awareness = 0.0;
    let (mut fast_coverage, mut slow_coverage) =
        (sharp.bind(&doc).unwrap(), slow.bind(&doc).unwrap());
    sharp.start_defense(&fast_coverage);
    slow.start_defense(&slow_coverage);
    let mut breaks = 0;
    for tick in 0..=50 {
        sharp.offense(tick);
        slow.offense(tick);
        let fast = sharp.observe(&mut fast_coverage, tick);
        let late = slow.observe(&mut slow_coverage, tick);
        assert_eq!(
            fast.events().collect::<alloc::vec::Vec<_>>(),
            late.events().collect::<alloc::vec::Vec<_>>()
        );
        for event in fast.events() {
            if event == (CoverageEvent::Break { receiver_id: 8 }) {
                assert_eq!(tick, 27);
                breaks += 1;
            }
        }
        let fast_aim = defender(&fast, 8).aim;
        let slow_aim = defender(&late, 8).aim;
        if (33..39).contains(&tick) {
            assert!(fast_aim.y > slow_aim.y, "{tick}: {fast_aim:?} {slow_aim:?}");
        } else {
            assert_eq!(fast_aim, slow_aim, "{tick}");
        }
        let cue = |coverage: &Coverage<'_>, name| {
            coverage.recognition[coverage.index(C2)].recognizes(
                name,
                doc.recognition,
                tick,
                coverage.reaction(8),
            )
        };
        assert_eq!(
            cue(&fast_coverage, RouteCue::EarlyFlat),
            (2..=24).contains(&tick)
        );
        assert_eq!(cue(&fast_coverage, RouteCue::Wheel), tick >= 33);
        assert_eq!(cue(&slow_coverage, RouteCue::Wheel), tick >= 39);
    }
    assert_eq!(breaks, 1);
}

#[test]
fn declined_handoff_retains_ownership_until_the_receiver_is_accepted() {
    let mut doc = install!("cover-1");
    doc.checks[0].exchanges.push(CoverageExchange::HandOff {
        from_slot: 8,
        to_slot: 10,
        when: RouteRead {
            receiver: C2,
            cue: RouteCue::Under,
        },
    });
    let mut rep = Rep::new(Concept::Mesh);
    let mut coverage = rep.bind(&doc).unwrap();
    rep.start_defense(&coverage);
    for tick in 0..=45 {
        rep.offense(tick);
        rep.inactive = if tick < 34 {
            1 << (SIDE_CAPACITY + 10)
        } else {
            0
        };
        let frame = rep.observe(&mut coverage, tick);
        if tick == 31 {
            assert_eq!(
                defender(&frame, 8).rule,
                CoverageRule::ExchangeDeclined { ordinal: 0 }
            );
            assert_eq!(receiver(&frame, C2).owner, Some(8));
        } else if tick == 34 {
            assert_eq!(
                defender(&frame, 8).rule,
                CoverageRule::HandOff { ordinal: 0 }
            );
            assert_eq!(
                defender(&frame, 10).rule,
                CoverageRule::HandOff { ordinal: 0 }
            );
        } else if tick > 34 {
            assert_eq!(defender(&frame, 10).rule, CoverageRule::Own);
        }
        assert_eq!(
            receiver(&frame, C2).owner,
            Some(if tick < 34 { 8 } else { 10 })
        );
    }
}

#[test]
fn bunch_banjo_swaps_only_the_clustered_pair_and_preserves_the_point_man() {
    let mut doc = install!("cover-1");
    doc.checks[1].exchanges.push(CoverageExchange::Swap {
        first_slot: 7,
        second_slot: 8,
        first_receiver: C1,
        second_receiver: C2,
        when: RouteRead {
            receiver: C2,
            cue: RouteCue::Under,
        },
        require_bunch: true,
    });
    for bunch in [false, true] {
        let mut rep = Rep::new(Concept::Trips);
        for (i, y) in [(6, if bunch { -8.0 } else { -16.0 }), (7, -7.0), (9, -6.0)] {
            rep.players[i].pose.position.y = y;
        }
        let mut coverage = rep.bind(&doc).unwrap();
        assert_eq!(
            coverage
                .formation
                .bunch_for(coverage.index(C1), coverage.index(C2)),
            bunch
        );
        rep.start_defense(&coverage);
        let mut swap_tick = None;
        for tick in 0..=12 {
            rep.players[7].pose.velocity.y = 4.0;
            rep.players[7].pose.position.y += 4.0 / 60.0;
            let frame = rep.observe(&mut coverage, tick);
            if defender(&frame, 7).rule == (CoverageRule::Swap { ordinal: 0 }) {
                assert!(swap_tick.replace(tick).is_none());
                assert_eq!(defender(&frame, 8).rule, CoverageRule::Swap { ordinal: 0 });
            }
            assert_eq!(receiver(&frame, C3).owner, Some(5));
            assert_eq!(
                receiver(&frame, C1).owner,
                Some(if bunch && tick >= 2 { 8 } else { 7 })
            );
            assert_eq!(
                receiver(&frame, C2).owner,
                Some(if bunch && tick >= 2 { 7 } else { 8 })
            );
        }
        assert_eq!(swap_tick, bunch.then_some(2));
    }
}

#[test]
fn snap_numbering_freezes_and_respects_ties_attached_strength_hashes_and_attack_signs() {
    let doc = install!("cover-1");
    let mut rep = Rep::new(Concept::Verticals);
    assert_eq!(rep.bind(&doc).unwrap().field_side(), OffenseSide::Right);
    let hash = rep.rules.hash_inbound_y_meters() as f32;
    rep.spot = -hash;
    rep.players[10].pose.position.y = -hash;
    rep.players[6].pose.position.y = -10.0;
    rep.players[7].pose.position = rep.players[6].pose.position;
    rep.eligibles.reverse();
    let coverage = rep.bind(&doc).unwrap();
    assert_eq!(coverage.call_side(), OffenseSide::Left);
    assert_eq!(coverage.receiver_id(A1), Some(7));
    assert_eq!(coverage.receiver_id(A2), Some(8));
    assert_eq!(coverage.receiver_id(B1), Some(11));
    let mut frozen = coverage;
    rep.players[7].pose.position.y = 4.0;
    let shifted = rep.bind(&doc).unwrap();
    assert_eq!(
        shifted.distribution(),
        Distribution {
            call_side: 3,
            away_side: 1,
            backfield: 1
        }
    );
    let frame = rep.observe(&mut frozen, 0);
    assert_eq!(receiver(&frame, A2).receiver_id, 8);
    assert_eq!(receiver(&frame, A2).owner, Some(4));

    let mut rep = Rep::new(Concept::Verticals);
    rep.players[9].pose.position.y = 3.9;
    assert_eq!(
        rep.bind(&doc).unwrap().passing_strength(),
        OffenseSide::Left
    );
    rep.attack = AttackDirection::NegativeX;
    for player in &mut rep.players {
        player.pose.position = -player.pose.position;
    }
    let mut mirrored = rep.bind(&doc).unwrap();
    assert_eq!(mirrored.field_side(), OffenseSide::Right);
    assert_eq!(mirrored.passing_strength(), OffenseSide::Left);
    assert_eq!(mirrored.receiver_id(C1), Some(9));
    rep.start_defense(&mirrored);
    let frame = rep.observe(&mut mirrored, 0);
    assert!(defender(&frame, 7).aim.y < rep.players[8].pose.position.y);

    let mut rep = Rep::new(Concept::Verticals);
    rep.players[10].pose.position = Vec2::new(-1.0, 0.0);
    assert_eq!(rep.bind(&doc).unwrap().receiver_id(C3), Some(11));
    rep.players[6].pose.position.y = 18.0;
    assert!(matches!(
        rep.bind(&doc),
        Err(CoverageBindError::UnsupportedDistribution(Distribution {
            call_side: 4,
            away_side: 1,
            backfield: 0
        }))
    ));
}

#[test]
fn green_dog_commits_and_late_release_is_uncovered_with_no_recall() {
    let doc = install!("2-man");
    for engaged in [false, true] {
        let mut rep = Rep::new(Concept::Verticals);
        let mut coverage = rep.bind(&doc).unwrap();
        rep.start_defense(&coverage);
        let commit = if engaged { 0 } else { 37 };
        let mut exposures = 0;
        for tick in 0..=45 {
            rep.protecting = if engaged && tick == 0 { 1 << 10 } else { 0 };
            if tick >= 40 {
                rep.players[10].pose.velocity.y = -5.0;
                rep.players[10].pose.position.y -= 5.0 / 60.0;
            }
            let frame = rep.observe(&mut coverage, tick);
            assert_eq!(
                defender(&frame, 5).rule == CoverageRule::GreenDog,
                tick >= commit
            );
            assert_eq!(receiver(&frame, B1).owner, (tick < commit).then_some(5));
            if frame
                .events()
                .any(|event| event == (CoverageEvent::Uncovered { receiver_id: 11 }))
            {
                assert_eq!(tick, 42);
                exposures += 1;
            }
        }
        assert_eq!(exposures, 1);
    }

    let mut rep = Rep::new(Concept::Verticals);
    let mut coverage = rep.bind(&doc).unwrap();
    rep.players[10].pose.position.y = -2.7;
    rep.players[10].pose.velocity.y = -5.0;
    rep.protecting = 1 << 10;
    let frame = rep.observe(&mut coverage, 0);
    assert_eq!(receiver(&frame, B1).owner, Some(5));
    assert_eq!(
        defender(&frame, 5).rule,
        CoverageRule::Man(ManTechnique::Off)
    );
}

#[test]
fn competing_carries_use_ordinal_then_slot_and_do_not_steal_existing_ownership() {
    let mut doc = install!("quarters");
    for slot in [4, 5] {
        let Job::Zone(zone) = &mut doc.checks[0].assignments[slot].job else {
            unreachable!()
        };
        zone.rules.clear();
        if slot == 4 {
            zone.rules.push(MatchRule {
                when: RouteRead {
                    receiver: A2,
                    cue: RouteCue::Flat,
                },
                and: None,
                action: MatchAction::Drive { receiver: A2 },
            });
        }
        zone.rules.push(MatchRule {
            when: RouteRead {
                receiver: C1,
                cue: RouteCue::VerticalStem,
            },
            and: None,
            action: MatchAction::Carry {
                receiver: C1,
                leverage: Leverage {
                    position: LeveragePosition::InsideTop,
                    help_slot: None,
                },
            },
        });
    }
    let mut rep = Rep::new(Concept::Verticals);
    let mut coverage = rep.bind(&doc).unwrap();
    rep.start_defense(&coverage);
    for tick in 0..=75 {
        rep.offense(tick);
        let frame = rep.observe(&mut coverage, tick);
        if tick >= 2 {
            assert_eq!(receiver(&frame, C1).owner, Some(5));
        }
        if tick == 2 {
            assert_eq!(
                defender(&frame, 4).rule,
                CoverageRule::CarryConflict {
                    ordinal: 1,
                    owner: 5
                }
            );
        }
        if tick >= 65 {
            assert_eq!(
                defender(&frame, 7).rule,
                CoverageRule::CarryConflict {
                    ordinal: 0,
                    owner: 5
                }
            );
        }
    }
}

#[test]
fn public_step_uses_committed_tick_and_rejects_invalid_observations_without_staging() {
    let doc = install!("cover-1");
    let rep = Rep::new(Concept::Verticals);
    let mut coverage = rep.bind(&doc).unwrap();
    let mut players = rep.kernel();
    let mut observation = rep.observation(&players);
    observation.inactive = 1 << MAX_PLAYERS;
    assert_eq!(
        coverage.step(&mut LibmMath, &observation),
        Err(CoverageStepError::Observation)
    );
    let frame = coverage
        .step(&mut LibmMath, &rep.observation(&players))
        .unwrap();
    assert_eq!(frame.tick, 0);
    assert_eq!(
        coverage.step(&mut LibmMath, &rep.observation(&players)),
        Err(CoverageStepError::TickOrder)
    );
    players
        .step(&mut LibmMath, &[MoveIntent::default(); MAX_PLAYERS])
        .unwrap();
    assert_eq!(
        coverage
            .step(&mut LibmMath, &rep.observation(&players))
            .unwrap()
            .tick,
        1
    );
}

#[test]
#[ignore = "manual native release timing"]
fn coverage_step_timing() {
    let doc = install!("cover-3-match");
    let mut rep = Rep::new(Concept::Trips);
    let mut coverage = rep.bind(&doc).unwrap();
    rep.start_defense(&coverage);
    rep.offense(30);
    let players = rep.kernel();
    let observation = rep.observation(&players);
    let start = std::time::Instant::now();
    for tick in 0..100_000 {
        std::hint::black_box(
            coverage
                .step_at(&mut LibmMath, std::hint::black_box(&observation), tick)
                .unwrap(),
        );
    }
    std::println!("100,000 coverage steps, 22 players: {:?}", start.elapsed());
}

#[test]
fn eligible_release_preserves_direction_across_the_snap_line_and_restarts_dwell() {
    let doc = install!("cover-1");
    let mut rep = Rep::new(Concept::Verticals);
    let mut coverage = rep.bind(&doc).unwrap();
    let back = coverage.index(B1);
    let crossing = coverage.index(C2);
    for tick in 0..=24 {
        // One tentative left step does not define the back's release side.
        let back_pose = &mut rep.players[10].pose;
        back_pose.velocity = if tick == 0 {
            Vec2::new(0.0, 1.5)
        } else {
            Vec2::new(0.0, -1.5)
        };
        back_pose.position.y += back_pose.velocity.y / 60.0;
        // A magnitude tie tests the forward cue before a sustained inward break.
        let crossing_pose = &mut rep.players[7].pose;
        crossing_pose.velocity = if tick < 5 {
            Vec2::new(1.5, 1.5)
        } else {
            Vec2::new(0.0, 6.0)
        };
        crossing_pose.position = Vec2::new(1.0, (tick - 15) as f32 * 0.1);
        rep.observe(&mut coverage, tick);
        let cue = |idx: usize, c| coverage.recognition[idx].recognizes(c, doc.recognition, tick, 6);
        assert_eq!(cue(back, RouteCue::Release), tick >= 3);
        assert_eq!(cue(back, RouteCue::EarlyFlat), tick >= 3);
        if (2..=4).contains(&tick) {
            assert!(cue(crossing, RouteCue::VerticalStem));
        }
        if tick >= 13 {
            assert!(cue(crossing, RouteCue::Under));
            assert!(!cue(crossing, RouteCue::Flat));
        }
    }
}

#[test]
fn spot_drops_use_authored_numbers_and_ruleset_hashes() {
    let mut doc = install!("cover-2");
    let mut rep = Rep::new(Concept::Verticals);
    doc.applicability.numbers_inset_from_sideline_meters = 8.25;
    rep.rules.hash_inset_from_sideline_meters = 20.5;
    doc.applicability.ruleset = rep.rules.clone();
    rep.spot = -(rep.rules.hash_inbound_y_meters() as f32);
    rep.players[10].pose.position.y = rep.spot;
    let mut coverage = rep.bind(&doc).unwrap();
    let frame = rep.observe(&mut coverage, 0);
    let call = coverage.call_side();
    let sign = call.sign() as f32;
    assert!(
        (defender(&frame, 8).aim.y - sign * rep.rules.hash_inbound_y_meters() as f32).abs() < 1e-5
    );
    assert!(
        (defender(&frame, 7).aim.y - sign * (rep.rules.sideline_y_meters() - 8.25) as f32).abs()
            < 1e-5
    );
}

#[test]
fn press_requests_use_host_permission_and_in_flight_breaks_yield_to_pursuit() {
    let doc = install!("cover-1");
    let mut rep = Rep::new(Concept::Verticals);
    let mut coverage = rep.bind(&doc).unwrap();
    rep.start_defense(&coverage);
    let press = SIDE_CAPACITY + 7;
    rep.players[press].pose.position = rep.players[6].pose.position + Vec2::new(0.5, 0.0);
    let frame = rep.observe(&mut coverage, 0);
    assert_eq!(defender(&frame, 7).contact, None);
    rep.contact = 1 << press;
    let frame = rep.observe(&mut coverage, 1);
    assert_eq!(defender(&frame, 7).contact, Some(ContactRequest::Press));

    rep.ball.phase = BallPhase::InFlight;
    rep.ball.owner = None;
    rep.ball.position = Vec3::new(1.0, -16.0, 1.2);
    let frame = rep.observe(&mut coverage, 2);
    assert_eq!(defender(&frame, 7).rule, CoverageRule::BreakOnBall);
    assert_eq!(defender(&frame, 7).contact, None);
    rep.ball.phase = BallPhase::Possessed;
    rep.ball.owner = Some(7);
    rep.players[press].pose.position.y = -30.0;
    let frame = rep.observe(&mut coverage, 3);
    assert!(frame.defenders().all(|d| d.rule == CoverageRule::Suspended
        && d.movement.longitudinal == 0.0
        && d.movement.lateral == 0.0));
}

#[test]
fn spy_mirrors_quarterback_then_drives_the_declared_scramble() {
    let mut doc = install!("cover-1");
    let Job::Man(back) = &mut doc.checks[0].assignments[5].job else {
        unreachable!()
    };
    back.leverage.help_slot = None;
    doc.checks[0].assignments[10].job = Job::Spy(SpyJob {
        landmark: Landmark {
            depth_meters: 7.3152,
            anchor: LateralAnchor::Ball,
            side: CoverageSide::Call,
            offset_outward_meters: 0.0,
        },
        half_width_meters: 4.572,
    });
    let mut rep = Rep::new(Concept::Verticals);
    let mut coverage = rep.bind(&doc).unwrap();
    rep.start_defense(&coverage);
    rep.players[0].pose.position.y = 3.0;
    let frame = rep.observe(&mut coverage, 0);
    assert_eq!(defender(&frame, 10).rule, CoverageRule::Spy);
    assert_eq!(defender(&frame, 10).aim, Vec2::new(7.3152, 3.0));
    rep.read = PlayRead::Scramble;
    let frame = rep.observe(&mut coverage, 1);
    assert_eq!(defender(&frame, 10).rule, CoverageRule::Scramble);
    assert_eq!(defender(&frame, 10).aim, rep.players[0].pose.position);
}
