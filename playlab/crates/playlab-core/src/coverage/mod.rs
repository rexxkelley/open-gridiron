// SPDX-License-Identifier: Apache-2.0
//! Coverage v2 authoring and deterministic defender intent planning.

mod field;
mod formation;
mod recognition;
mod runtime;
mod validate;

use field::Field;
use formation::Receiver;
pub use formation::{
    AttackDirection, CoverageBindError, DefenderBinding, EligibleReceiver, OffenseSide,
    SnapAlignment,
};
pub use runtime::{
    ContactRequest, Coverage, CoverageEvent, CoverageFrame, CoverageObservation, CoverageRule,
    CoverageStepError, DefenderDecision, PlayRead, ReceiverDecision,
};
use validate::lane_bounds;

use alloc::{string::String, vec::Vec};
use serde::{Deserialize, Serialize};

use crate::ruleset::Ruleset;

pub use validate::{CoverageError, CoverageErrorCode, load_coverage};

pub const SCHEMA_VERSION: u8 = 2;

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub struct CoverageDocument {
    pub schema_version: u8,
    pub id: String,
    pub name: String,
    pub applicability: Applicability,
    pub orient_by: Orientation,
    pub recognition: Recognition,
    pub checks: Vec<CoverageCheck>,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub struct Applicability {
    pub format: CoverageFormat,
    pub ruleset: Ruleset,
    pub numbers_inset_from_sideline_meters: f64,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub enum CoverageFormat {
    Pro11,
    College11,
    HighSchool11,
    EightMan,
    SevenOnSeven,
    FiveOnFiveFlag,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub enum Orientation {
    PassingStrength,
    Field,
    Boundary,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub enum CoverageSide {
    Call,
    Away,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(tag = "kind", rename_all_fields = "camelCase", deny_unknown_fields)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub enum ReceiverKey {
    Numbered { side: CoverageSide, number: u8 },
    Backfield { number: u8 },
}

#[derive(Debug, Clone, Copy, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub struct Recognition {
    pub short_depth_meters: f64,
    pub vertical_depth_meters: f64,
    pub direction_min_meters_per_second: f64,
    pub confirm_ticks: u16,
    pub early_read_ticks: u16,
    pub break_reaction_ticks: u16,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub struct Distribution {
    pub call_side: u8,
    pub away_side: u8,
    pub backfield: u8,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub struct CoverageCheck {
    pub distribution: Distribution,
    pub assignments: Vec<DefenderAssignment>,
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    #[cfg_attr(feature = "ts", ts(as = "Option<_>", optional))]
    pub exchanges: Vec<CoverageExchange>,
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    #[cfg_attr(feature = "ts", ts(as = "Option<_>", optional))]
    pub pressure_replacements: Vec<PressureReplacement>,
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    #[cfg_attr(feature = "ts", ts(as = "Option<_>", optional))]
    pub shared_deep: Vec<SharedDeep>,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub struct DefenderAssignment {
    pub slot: u8,
    pub job: Job,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(tag = "kind", deny_unknown_fields)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub enum Job {
    Man(ManJob),
    Zone(ZoneJob),
    Rush(RushLane),
    Spy(SpyJob),
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub struct ManJob {
    pub target: ReceiverKey,
    pub technique: ManTechnique,
    pub leverage: Leverage,
    pub cushion_meters: f64,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    #[cfg_attr(feature = "ts", ts(optional))]
    pub green_dog: Option<RushLane>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub enum ManTechnique {
    Press,
    Off,
    Bail,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub struct Leverage {
    pub position: LeveragePosition,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    #[cfg_attr(feature = "ts", ts(optional))]
    pub help_slot: Option<u8>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub enum LeveragePosition {
    Inside,
    Outside,
    HeadUp,
    Trail,
    InsideTrail,
    OutsideTrail,
    InsideTop,
    OutsideTop,
    InsideLow,
    OutsideLow,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub struct ZoneJob {
    pub landmark: Landmark,
    pub half_width_meters: f64,
    pub eyes: ZoneEyes,
    /// Primary release reads. Conditional help can key or act on other receivers.
    pub reads: Vec<ReceiverKey>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    #[cfg_attr(feature = "ts", ts(optional))]
    pub deep_lane: Option<DeepLane>,
    /// First satisfied rule has priority while the job is reading releases.
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    #[cfg_attr(feature = "ts", ts(as = "Option<_>", optional))]
    pub rules: Vec<MatchRule>,
}

#[derive(Debug, Clone, Copy, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub struct Landmark {
    pub depth_meters: f64,
    pub anchor: LateralAnchor,
    pub side: CoverageSide,
    pub offset_outward_meters: f64,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub enum LateralAnchor {
    Ball,
    Middle,
    Hash,
    Numbers,
    Sideline,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub enum ZoneEyes {
    Quarterback,
    Release,
    Hot,
    RunPass,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub enum DeepLane {
    CallHalf,
    AwayHalf,
    CallThird,
    MiddleThird,
    AwayThird,
    CallOuterQuarter,
    CallInnerQuarter,
    AwayInnerQuarter,
    AwayOuterQuarter,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub struct MatchRule {
    pub when: RouteRead,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    #[cfg_attr(feature = "ts", ts(optional))]
    pub and: Option<RouteRead>,
    pub action: MatchAction,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub struct RouteRead {
    pub receiver: ReceiverKey,
    pub cue: RouteCue,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub enum RouteCue {
    Release,
    VerticalStem,
    Vertical,
    Out,
    In,
    Under,
    Flat,
    EarlyFlat,
    SettledShort,
    Wheel,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(tag = "kind", rename_all_fields = "camelCase", deny_unknown_fields)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub enum MatchAction {
    Carry {
        receiver: ReceiverKey,
        leverage: Leverage,
    },
    Cap {
        receiver: ReceiverKey,
        leverage: Leverage,
    },
    Support {
        receiver: ReceiverKey,
        leverage: Leverage,
    },
    Wall {
        receiver: ReceiverKey,
    },
    Drive {
        receiver: ReceiverKey,
    },
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub struct RushLane {
    pub side: CoverageSide,
    pub gap: RushGap,
    pub contain: bool,
    pub path: Vec<Landmark>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub enum RushGap {
    A,
    B,
    C,
    D,
    Edge,
}

#[derive(Debug, Clone, Copy, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub struct SpyJob {
    pub landmark: Landmark,
    pub half_width_meters: f64,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(tag = "kind", rename_all_fields = "camelCase", deny_unknown_fields)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub enum CoverageExchange {
    HandOff {
        from_slot: u8,
        to_slot: u8,
        when: RouteRead,
    },
    Swap {
        first_slot: u8,
        second_slot: u8,
        first_receiver: ReceiverKey,
        second_receiver: ReceiverKey,
        when: RouteRead,
        require_bunch: bool,
    },
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub struct PressureReplacement {
    pub blitzer_slot: u8,
    pub dropper_slot: u8,
    pub hot_read: ReceiverKey,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub struct SharedDeep {
    pub first_slot: u8,
    pub second_slot: u8,
    pub reason: String,
}

#[cfg(test)]
mod tests;
