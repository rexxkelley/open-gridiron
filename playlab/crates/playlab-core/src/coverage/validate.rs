// SPDX-License-Identifier: Apache-2.0

use core::ops::Range;

use super::*;
use crate::schema::{MAXIMUM_DOCUMENT_BYTES, MAXIMUM_NAME_LENGTH};

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum CoverageErrorCode {
    DocumentTooLarge,
    MalformedJson,
    UnsupportedVersion,
    InvalidIdentity,
    InvalidApplicability,
    InapplicableRuleset,
    InvalidRecognition,
    MissingChecks,
    InvalidDistribution,
    DuplicateCheck,
    InvalidDefenderSlots,
    InvalidLandmark,
    InvalidReceiver,
    MissingPrimaryRead,
    DuplicatePrimaryRead,
    InvalidHelp,
    InvalidRule,
    InvalidRush,
    DuplicateRushLane,
    InvalidExchange,
    InvalidPressureReplacement,
    DeepOverlap,
    InvalidDeepShare,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct CoverageError {
    pub code: CoverageErrorCode,
    pub check_index: Option<usize>,
    pub slot: Option<u8>,
}

impl CoverageError {
    fn new(code: CoverageErrorCode, check_index: Option<usize>, slot: Option<u8>) -> Self {
        Self {
            code,
            check_index,
            slot,
        }
    }
}

/// Deserialize strict, bounded JSON and validate the authoring data before use.
pub fn load_coverage(bytes: &[u8]) -> Result<CoverageDocument, CoverageError> {
    use CoverageErrorCode::*;

    if bytes.len() > MAXIMUM_DOCUMENT_BYTES {
        return Err(CoverageError::new(DocumentTooLarge, None, None));
    }
    let document: CoverageDocument =
        serde_json::from_slice(bytes).map_err(|_| CoverageError::new(MalformedJson, None, None))?;
    document.validate()?;
    Ok(document)
}

impl CoverageDocument {
    /// Validate references and declared responsibilities, without interpreting play behavior.
    pub fn validate(&self) -> Result<(), CoverageError> {
        use CoverageErrorCode::*;

        let error = |code| CoverageError::new(code, None, None);
        if self.schema_version != SCHEMA_VERSION {
            return Err(error(UnsupportedVersion));
        }
        if self.id.is_empty()
            || self.id.len() > MAXIMUM_NAME_LENGTH
            || self.id.starts_with('-')
            || self.id.ends_with('-')
            || !self
                .id
                .bytes()
                .all(|b| b.is_ascii_lowercase() || b.is_ascii_digit() || b == b'-')
            || self.name.trim().is_empty()
            || self.name.len() > MAXIMUM_NAME_LENGTH
        {
            return Err(error(InvalidIdentity));
        }

        let Applicability {
            format,
            ruleset,
            numbers_inset_from_sideline_meters,
        } = &self.applicability;
        let expected_players = match format {
            CoverageFormat::Pro11 | CoverageFormat::College11 | CoverageFormat::HighSchool11 => 11,
            CoverageFormat::EightMan => 8,
            CoverageFormat::SevenOnSeven => 7,
            CoverageFormat::FiveOnFiveFlag => 5,
        };
        if ruleset.validate().is_err()
            || ruleset.players_per_side != expected_players
            || !(0.0..ruleset.sideline_y_meters()).contains(numbers_inset_from_sideline_meters)
            || *numbers_inset_from_sideline_meters == 0.0
        {
            return Err(error(InvalidApplicability));
        }

        let recognition = self.recognition;
        if !positive_within(recognition.short_depth_meters, ruleset.field_length_meters)
            || !positive_within(
                recognition.vertical_depth_meters,
                ruleset.field_length_meters,
            )
            || recognition.short_depth_meters >= recognition.vertical_depth_meters
            || !positive_within(recognition.direction_min_meters_per_second, 20.0)
            || !(1..=120).contains(&recognition.early_read_ticks)
            || !(1..=recognition.early_read_ticks).contains(&recognition.confirm_ticks)
            || recognition.break_reaction_ticks > 120
        {
            return Err(error(InvalidRecognition));
        }

        if self.checks.is_empty() {
            return Err(error(MissingChecks));
        }
        for (index, check) in self.checks.iter().enumerate() {
            if self.checks[..index]
                .iter()
                .any(|earlier| earlier.distribution == check.distribution)
            {
                return Err(CoverageError::new(DuplicateCheck, Some(index), None));
            }
            check.validate(index, ruleset)?;
        }
        Ok(())
    }

    /// Check that a valid document is authored for this exact host format and ruleset.
    pub fn validate_for(
        &self,
        format: CoverageFormat,
        ruleset: &Ruleset,
    ) -> Result<(), CoverageError> {
        self.validate()?;
        if self.applicability.format != format || self.applicability.ruleset != *ruleset {
            return Err(CoverageError::new(
                CoverageErrorCode::InapplicableRuleset,
                None,
                None,
            ));
        }
        Ok(())
    }
}

impl CoverageCheck {
    fn validate(&self, index: usize, ruleset: &Ruleset) -> Result<(), CoverageError> {
        use CoverageErrorCode::*;

        let error = |code, slot| CoverageError::new(code, Some(index), slot);
        let players = usize::from(ruleset.players_per_side);
        let distribution = self.distribution;
        let eligible = usize::from(distribution.call_side)
            + usize::from(distribution.away_side)
            + usize::from(distribution.backfield);
        if eligible == 0 || eligible >= players {
            return Err(error(InvalidDistribution, None));
        }
        if self.assignments.len() != players {
            return Err(error(InvalidDefenderSlots, None));
        }

        for (position, assignment) in self.assignments.iter().enumerate() {
            if usize::from(assignment.slot) != position {
                return Err(error(InvalidDefenderSlots, Some(assignment.slot)));
            }
        }

        let mut primaries = [false; crate::schema::MAXIMUM_SLOTS];
        let mut rushes: Vec<&RushLane> = Vec::new();
        for assignment in &self.assignments {
            let slot = assignment.slot;
            self.validate_job(&assignment.job, slot, ruleset)
                .map_err(|code| error(code, Some(slot)))?;

            for &receiver in primary_reads(&assignment.job) {
                let read_index = distribution
                    .index(receiver)
                    .ok_or_else(|| error(InvalidReceiver, Some(slot)))?;
                if primaries[read_index] {
                    return Err(error(DuplicatePrimaryRead, Some(slot)));
                }
                primaries[read_index] = true;
            }

            if let Some(rush) = rush_lane(&assignment.job) {
                if rushes.iter().any(|earlier| {
                    earlier.side == rush.side
                        && (earlier.gap == rush.gap || (earlier.contain && rush.contain))
                }) {
                    return Err(error(DuplicateRushLane, Some(slot)));
                }
                rushes.push(rush);
            }
        }
        if primaries[..eligible].contains(&false) {
            return Err(error(MissingPrimaryRead, None));
        }

        self.validate_deep(index)?;
        self.validate_exchanges(index)?;
        Ok(())
    }

    fn validate_job(
        &self,
        job: &Job,
        slot: u8,
        ruleset: &Ruleset,
    ) -> Result<(), CoverageErrorCode> {
        use CoverageErrorCode::*;

        match job {
            Job::Man(man) => {
                if !nonnegative_within(man.cushion_meters, ruleset.field_length_meters) {
                    return Err(InvalidLandmark);
                }
                self.validate_help(slot, man.leverage)?;
                if man.green_dog.is_some() && !matches!(man.target, ReceiverKey::Backfield { .. }) {
                    return Err(InvalidRush);
                }
            }
            Job::Zone(zone) => {
                if !valid_landmark(zone.landmark, ruleset)
                    || zone.landmark.depth_meters < 0.0
                    || !positive_within(zone.half_width_meters, ruleset.width_meters)
                    || zone.deep_lane.is_some() && zone.landmark.depth_meters == 0.0
                {
                    return Err(InvalidLandmark);
                }
                for (position, rule) in zone.rules.iter().enumerate() {
                    if !self.has_receiver(rule.when.receiver)
                        || rule
                            .and
                            .is_some_and(|read| !self.has_receiver(read.receiver))
                        || !self.has_receiver(action_receiver(rule.action))
                    {
                        return Err(InvalidReceiver);
                    }
                    if rule.and.is_some_and(|condition| {
                        read_implies(rule.when, condition) || read_implies(condition, rule.when)
                    }) || zone.rules[..position]
                        .iter()
                        .any(|earlier| rule_shadows(earlier, rule))
                        || matches!(rule.action, MatchAction::Cap { .. })
                            && zone.deep_lane.is_none()
                    {
                        return Err(InvalidRule);
                    }
                    if let MatchAction::Carry { leverage, .. }
                    | MatchAction::Cap { leverage, .. }
                    | MatchAction::Support { leverage, .. } = rule.action
                    {
                        self.validate_help(slot, leverage)?;
                    }
                }
            }
            Job::Spy(spy) => {
                if !valid_landmark(spy.landmark, ruleset)
                    || spy.landmark.depth_meters < 0.0
                    || !positive_within(spy.half_width_meters, ruleset.width_meters)
                {
                    return Err(InvalidLandmark);
                }
            }
            Job::Rush(_) => {}
        }
        if let Some(rush) = rush_lane(job)
            && (rush.contain && matches!(rush.gap, RushGap::A | RushGap::B)
                || rush.path.is_empty()
                || rush.path.len() > 4
                || !rush
                    .path
                    .iter()
                    .all(|point| valid_landmark(*point, ruleset))
                || rush
                    .path
                    .last()
                    .is_some_and(|entry| entry.depth_meters > 0.0))
        {
            return Err(InvalidRush);
        }
        Ok(())
    }

    fn validate_help(&self, slot: u8, leverage: Leverage) -> Result<(), CoverageErrorCode> {
        if let Some(help) = leverage.help_slot
            && (help == slot || !matches!(self.job(help), Some(Job::Zone(_))))
        {
            return Err(CoverageErrorCode::InvalidHelp);
        }
        Ok(())
    }

    fn validate_deep(&self, index: usize) -> Result<(), CoverageError> {
        use CoverageErrorCode::*;

        let error = |code, slot| CoverageError::new(code, Some(index), Some(slot));
        for (position, share) in self.shared_deep.iter().enumerate() {
            let first = share.first_slot;
            let second = share.second_slot;
            let valid_pair = self.deep_lane(first).zip(self.deep_lane(second));
            if first >= second
                || share.reason.trim().is_empty()
                || share.reason.len() > MAXIMUM_NAME_LENGTH
                || !valid_pair.is_some_and(|(a, b)| overlaps(a, b))
                || self.shared_deep[..position]
                    .iter()
                    .any(|s| s.first_slot == first && s.second_slot == second)
            {
                return Err(error(InvalidDeepShare, first));
            }
        }
        for assignment in &self.assignments {
            let first = assignment.slot;
            let Some(lane) = self.deep_lane(first) else {
                continue;
            };
            for other in &self.assignments[usize::from(first) + 1..] {
                let second = other.slot;
                if self.deep_lane(second).is_some_and(|b| overlaps(lane, b))
                    && !self
                        .shared_deep
                        .iter()
                        .any(|s| s.first_slot == first && s.second_slot == second)
                {
                    return Err(error(DeepOverlap, second));
                }
            }
        }
        Ok(())
    }

    fn validate_exchanges(&self, index: usize) -> Result<(), CoverageError> {
        use CoverageErrorCode::*;

        let error = |code, slot| CoverageError::new(code, Some(index), Some(slot));
        for (position, exchange) in self.exchanges.iter().enumerate() {
            let (slot, valid) = match *exchange {
                CoverageExchange::HandOff {
                    from_slot,
                    to_slot,
                    when,
                } => (
                    from_slot,
                    from_slot != to_slot
                        && self.has_receiver(when.receiver)
                        && self
                            .job(from_slot)
                            .is_some_and(|job| can_own(job, when.receiver))
                        && matches!(self.job(to_slot), Some(Job::Zone(_))),
                ),
                CoverageExchange::Swap {
                    first_slot,
                    second_slot,
                    first_receiver,
                    second_receiver,
                    when,
                    ..
                } => (
                    first_slot,
                    first_slot < second_slot
                        && first_receiver != second_receiver
                        && [first_receiver, second_receiver].contains(&when.receiver)
                        && self.has_receiver(first_receiver)
                        && self.has_receiver(second_receiver)
                        && self
                            .job(first_slot)
                            .is_some_and(|job| can_own(job, first_receiver))
                        && self
                            .job(second_slot)
                            .is_some_and(|job| can_own(job, second_receiver)),
                ),
            };
            if !valid || self.exchanges[..position].contains(exchange) {
                return Err(error(InvalidExchange, slot));
            }
        }
        for (position, replacement) in self.pressure_replacements.iter().enumerate() {
            let blitzer = replacement.blitzer_slot;
            let dropper = replacement.dropper_slot;
            if !matches!(self.job(blitzer), Some(Job::Rush(_)))
                || !matches!(self.job(dropper), Some(Job::Zone(zone))
                    if zone.eyes == ZoneEyes::Hot
                        && zone.deep_lane.is_none()
                        && zone.reads.contains(&replacement.hot_read))
                || !self.has_receiver(replacement.hot_read)
                || self.pressure_replacements[..position]
                    .iter()
                    .any(|earlier| {
                        earlier.blitzer_slot == blitzer || earlier.dropper_slot == dropper
                    })
            {
                return Err(error(InvalidPressureReplacement, blitzer));
            }
        }
        Ok(())
    }

    fn job(&self, slot: u8) -> Option<&Job> {
        self.assignments.get(usize::from(slot)).map(|a| &a.job)
    }

    fn deep_lane(&self, slot: u8) -> Option<DeepLane> {
        match self.job(slot)? {
            Job::Zone(zone) => zone.deep_lane,
            _ => None,
        }
    }

    fn has_receiver(&self, receiver: ReceiverKey) -> bool {
        self.distribution.index(receiver).is_some()
    }
}

impl Distribution {
    pub(super) fn index(self, receiver: ReceiverKey) -> Option<usize> {
        let call = usize::from(self.call_side);
        let away = usize::from(self.away_side);
        let (number, count, offset) = match receiver {
            ReceiverKey::Numbered {
                side: CoverageSide::Call,
                number,
            } => (number, call, 0),
            ReceiverKey::Numbered {
                side: CoverageSide::Away,
                number,
            } => (number, away, call),
            ReceiverKey::Backfield { number } => (number, usize::from(self.backfield), call + away),
        };
        let number = usize::from(number);
        (1..=count).contains(&number).then(|| offset + number - 1)
    }
}

pub(super) fn primary_reads(job: &Job) -> &[ReceiverKey] {
    match job {
        Job::Man(man) => core::slice::from_ref(&man.target),
        Job::Zone(zone) => &zone.reads,
        Job::Rush(_) | Job::Spy(_) => &[],
    }
}

fn rush_lane(job: &Job) -> Option<&RushLane> {
    match job {
        Job::Rush(rush) => Some(rush),
        Job::Man(man) => man.green_dog.as_ref(),
        Job::Zone(_) | Job::Spy(_) => None,
    }
}

fn can_own(job: &Job, receiver: ReceiverKey) -> bool {
    match job {
        Job::Man(man) => man.target == receiver,
        Job::Zone(zone) => zone.rules.iter().any(|rule| {
            matches!(rule.action, MatchAction::Carry { receiver: target, .. } if target == receiver)
        }),
        Job::Rush(_) | Job::Spy(_) => false,
    }
}

pub(super) fn action_receiver(action: MatchAction) -> ReceiverKey {
    match action {
        MatchAction::Carry { receiver, .. }
        | MatchAction::Cap { receiver, .. }
        | MatchAction::Support { receiver, .. }
        | MatchAction::Wall { receiver }
        | MatchAction::Drive { receiver } => receiver,
    }
}

fn rule_shadows(earlier: &MatchRule, later: &MatchRule) -> bool {
    let covers = |read| {
        read_implies(later.when, read)
            || later
                .and
                .is_some_and(|condition| read_implies(condition, read))
    };
    covers(earlier.when) && earlier.and.is_none_or(covers)
}

fn read_implies(confirmed: RouteRead, required: RouteRead) -> bool {
    confirmed.receiver == required.receiver
        && (confirmed.cue == required.cue
            || matches!(
                (confirmed.cue, required.cue),
                (RouteCue::EarlyFlat, RouteCue::Flat)
                    | (RouteCue::Vertical, RouteCue::VerticalStem)
            ))
}

/// Twelfths from the away sideline so halves, thirds and quarters share exact edges.
pub(super) fn lane_bounds(lane: DeepLane) -> Range<u8> {
    match lane {
        DeepLane::AwayHalf => 0..6,
        DeepLane::CallHalf => 6..12,
        DeepLane::AwayThird => 0..4,
        DeepLane::MiddleThird => 4..8,
        DeepLane::CallThird => 8..12,
        DeepLane::AwayOuterQuarter => 0..3,
        DeepLane::AwayInnerQuarter => 3..6,
        DeepLane::CallInnerQuarter => 6..9,
        DeepLane::CallOuterQuarter => 9..12,
    }
}

fn overlaps(a: DeepLane, b: DeepLane) -> bool {
    let a = lane_bounds(a);
    let b = lane_bounds(b);
    a.start < b.end && b.start < a.end
}

fn valid_landmark(point: Landmark, ruleset: &Ruleset) -> bool {
    let longitudinal_extent = ruleset.field_length_meters + ruleset.end_zone_depth_meters;
    (-longitudinal_extent..=longitudinal_extent).contains(&point.depth_meters)
        && (-ruleset.width_meters..=ruleset.width_meters).contains(&point.offset_outward_meters)
}

fn nonnegative_within(value: f64, maximum: f64) -> bool {
    (0.0..=maximum).contains(&value)
}

fn positive_within(value: f64, maximum: f64) -> bool {
    value > 0.0 && value <= maximum
}
