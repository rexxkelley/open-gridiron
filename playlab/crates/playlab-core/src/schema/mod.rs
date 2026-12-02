// SPDX-License-Identifier: Apache-2.0
//! Schema-v1 play definitions, strict loader, canonical serialization, and v1->v2 migration checks.

pub mod diagnostics;
pub mod validate;

use alloc::string::String;
use alloc::vec::Vec;
use core::fmt;
use serde::{Deserialize, Deserializer, Serialize, Serializer};

use crate::num::{Vec2, canon_zerof};

pub use diagnostics::{Diagnostic, DiagnosticCode, Diagnostics};
pub use validate::{checked_f64_to_i32, load_defense, load_offense, load_play, narrow_f64_to_f32};

/// Current supported playbook JSON schema version (`PlayDefinition.CurrentSchemaVersion`).
pub const CURRENT_SCHEMA_VERSION: i32 = 1;
/// Upper bound in bytes for an in-memory or on-disk play document (`PlaybookLoader.MaximumDocumentBytes`).
pub const MAXIMUM_DOCUMENT_BYTES: usize = 256 * 1024;
/// Maximum JSON nesting depth (`PlaybookLoader.DocumentOptions.MaxDepth`).
pub const MAXIMUM_JSON_DEPTH: usize = 32;
/// Maximum roster slots in a single play definition (`PlaybookLoader.MaximumSlots`).
pub const MAXIMUM_SLOTS: usize = 11;
/// Longitudinal alignment bound in meters (`PlaybookLoader.MaximumAlignmentX`).
pub const MAXIMUM_ALIGNMENT_X: f32 = 60.0;
/// Lateral alignment bound in meters (`PlaybookLoader.MaximumAlignmentY`).
pub const MAXIMUM_ALIGNMENT_Y: f32 = 40.0;
/// Minimum route/assignment depth in meters (`PlaybookLoader.MinimumDepthMeters`).
pub const MINIMUM_DEPTH_METERS: f32 = -5.0;
/// Maximum route/assignment depth in meters (`PlaybookLoader.MaximumDepthMeters`).
pub const MAXIMUM_DEPTH_METERS: f32 = 40.0;
/// Maximum play name length (`PlaybookLoader.MaximumNameLength`).
pub const MAXIMUM_NAME_LENGTH: usize = 80;
/// Shortest legal pre-snap motion displacement in meters (`PlayMotion.MinimumDisplacementMeters`).
pub const MINIMUM_MOTION_DISPLACEMENT_METERS: f32 = 0.5;
/// Longest legal pre-snap motion displacement in meters (`PlayMotion.MaximumDisplacementMeters`).
pub const MAXIMUM_MOTION_DISPLACEMENT_METERS: f32 = 12.0;

/// The 7 kicking/return formations in `content/base/plays/` (`ExhibitionFactory.KickFormationIds`).
pub const KICK_ONLY_PLAY_IDS: [&str; 7] = [
    "kickoff-dynamic",
    "kickoff-return",
    "punt-standard",
    "punt-return",
    "field-goal",
    "field-goal-block",
    "field-goal-safe",
];

/// Host-adjudicated clock plays out of scope for v1 scrimmage simulation (D-010).
pub const HOST_ADJUDICATED_PLAY_IDS: [&str; 2] = ["qb-kneel", "qb-spike"];

/// High-level play category for filtering the playable v1 scrimmage subset (D-010).
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub enum PlayCategory {
    ScrimmageOffense,
    ScrimmageDefense,
    KickOnly,
    HostAdjudicated,
}

/// Play-frame 2D point in meters (`System.Numerics.Vector2` in JSON `{ x, y }`).
#[derive(Debug, Clone, Copy, PartialEq, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub struct Point2 {
    #[serde(
        deserialize_with = "validate::deserialize_cs_f32",
        serialize_with = "serialize_canon_f32"
    )]
    pub x: f32,
    #[serde(
        deserialize_with = "validate::deserialize_cs_f32",
        serialize_with = "serialize_canon_f32"
    )]
    pub y: f32,
}

impl Point2 {
    pub const ZERO: Self = Self { x: 0.0, y: 0.0 };

    pub const fn new(x: f32, y: f32) -> Self {
        Self { x, y }
    }

    pub fn to_vec2(self) -> Vec2 {
        Vec2::new(self.x, self.y)
    }

    pub fn from_vec2(v: Vec2) -> Self {
        Self {
            x: canon_zerof(v.x),
            y: canon_zerof(v.y),
        }
    }
}

/// Roster slot role within a play (`OpenGridiron.Contracts.PositionRole`).
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub enum PositionRole {
    Quarterback,
    RunningBack,
    Fullback,
    Receiver,
    TightEnd,
    Center,
    Guard,
    Tackle,
    End,
    DefensiveTackle,
    Linebacker,
    Cornerback,
    Safety,
}

/// Assignment primitive (`OpenGridiron.Contracts.AssignmentKind`).
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub enum AssignmentKind {
    PassRoute,
    PassProtect,
    RunBlock,
    Rush,
    ManCover,
    ZoneCover,
    Carry,
    CheckRelease,
    Pursue,
    Contain,
}

/// Legacy defensive coverage shell label (`OpenGridiron.Contracts.CoverageShell`).
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub enum CoverageShell {
    Man,
    Cover2,
    Cover3,
}

/// Play family (`OpenGridiron.Contracts.PlayKind`).
///
/// Deserialized **case-insensitively** (`"pass"`, `"PASS"`, `"Pass"`, `"run"`, `"RUN"`, `"Run"`),
/// preserving C# `PlaybookLoader.cs:211-217` (`StringComparison.OrdinalIgnoreCase` /
/// `Enum.Parse<PlayKind>(kindText, ignoreCase: true)`), while all other schema enums are
/// case-sensitive (`PlaybookLoader.cs:656-673`).
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub enum PlayKind {
    #[default]
    Pass,
    Run,
}

impl<'de> Deserialize<'de> for PlayKind {
    fn deserialize<D>(deserializer: D) -> Result<Self, D::Error>
    where
        D: Deserializer<'de>,
    {
        struct PlayKindVisitor;
        impl serde::de::Visitor<'_> for PlayKindVisitor {
            type Value = PlayKind;
            fn expecting(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
                f.write_str("a play kind string ('Pass' or 'Run', case-insensitive)")
            }
            fn visit_str<E: serde::de::Error>(self, value: &str) -> Result<PlayKind, E> {
                // C# PlaybookLoader.cs:211-217 parses `kind` with StringComparison.OrdinalIgnoreCase.
                if value.eq_ignore_ascii_case("Pass") {
                    Ok(PlayKind::Pass)
                } else if value.eq_ignore_ascii_case("Run") {
                    Ok(PlayKind::Run)
                } else {
                    Err(E::custom(alloc::format!("unknown play kind '{value}'")))
                }
            }
        }
        deserializer.deserialize_str(PlayKindVisitor)
    }
}

/// Authored concept layered on [`PlayKind`] (`OpenGridiron.Contracts.PlayConcept`).
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub enum PlayConcept {
    #[default]
    Standard,
    PlayAction,
    Bootleg,
    RunPassOption,
}

/// Pre-snap motion timing (`OpenGridiron.Contracts.MotionTiming`).
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub enum MotionTiming {
    #[default]
    Shift,
    AtSnap,
}

/// Route tree kind (`OpenGridiron.Contracts.RouteKind`).
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub enum RouteKind {
    #[default]
    Slant,
    Streak,
    Curl,
    Out,
    Dig,
    Post,
    Corner,
    Flat,
    Drag,
}

/// One aligned participant slot in a play definition (`OpenGridiron.Contracts.PlaySlot`).
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub struct PlaySlot {
    pub slot: u8,
    pub role: PositionRole,
    pub alignment_meters: Point2,
    pub eligible: bool,
}

/// One authored pre-snap motion (`OpenGridiron.Contracts.PlayMotion`).
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub struct PlayMotion {
    pub slot: u8,
    pub alignment_meters: Point2,
    pub timing: MotionTiming,
}

impl PlayMotion {
    /// Receivers, tight ends and backs may motion; the quarterback and interior linemen may not.
    pub const fn is_movable_role(role: PositionRole) -> bool {
        matches!(
            role,
            PositionRole::Receiver
                | PositionRole::TightEnd
                | PositionRole::RunningBack
                | PositionRole::Fullback
        )
    }
}

/// One slot assignment (`OpenGridiron.Contracts.PlayAssignment`).
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub struct PlayAssignment {
    pub slot: u8,
    pub kind: AssignmentKind,
    pub route: RouteKind,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    #[cfg_attr(feature = "ts", ts(optional))]
    pub target_slot: Option<u8>,
    pub zone_center: Point2,
    #[serde(serialize_with = "serialize_canon_f32")]
    pub depth_meters: f32,
}

/// Canonical schema-v1 play definition payload (`OpenGridiron.Contracts.PlayDefinition`).
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub struct PlayV1 {
    pub id: String,
    pub schema_version: i32,
    pub name: String,
    pub shotgun: bool,
    pub kind: PlayKind,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    #[cfg_attr(feature = "ts", ts(optional))]
    pub shell: Option<CoverageShell>,
    pub concept: PlayConcept,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    #[cfg_attr(feature = "ts", ts(optional))]
    pub read_target_slot: Option<u8>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    #[cfg_attr(feature = "ts", ts(optional))]
    pub motion: Option<[PlayMotion; 1]>,
    pub slots: Vec<PlaySlot>,
    pub assignments: Vec<PlayAssignment>,
}

impl PlayV1 {
    /// Returns a copy with `slots` and `assignments` ordered by `slot` ascending and `-0.0`
    /// normalized to `+0.0` for deterministic canonical serialization.
    pub fn canonicalized(&self) -> Self {
        let mut clone = self.clone();
        clone.slots.sort_by_key(|s| s.slot);
        clone.assignments.sort_by_key(|a| a.slot);
        for s in &mut clone.slots {
            s.alignment_meters = Point2::new(
                canon_zerof(s.alignment_meters.x),
                canon_zerof(s.alignment_meters.y),
            );
        }
        for a in &mut clone.assignments {
            a.zone_center = Point2::new(canon_zerof(a.zone_center.x), canon_zerof(a.zone_center.y));
            a.depth_meters = canon_zerof(a.depth_meters);
        }
        if let Some([m]) = &mut clone.motion {
            m.alignment_meters = Point2::new(
                canon_zerof(m.alignment_meters.x),
                canon_zerof(m.alignment_meters.y),
            );
        }
        clone
    }

    pub fn is_kick_only(&self) -> bool {
        KICK_ONLY_PLAY_IDS.contains(&self.id.as_str())
    }

    pub fn is_host_adjudicated(&self) -> bool {
        HOST_ADJUDICATED_PLAY_IDS.contains(&self.id.as_str())
            || (self.kind == PlayKind::Run
                && self.assignments.iter().any(|a| {
                    a.slot == 0 && a.kind == AssignmentKind::Carry && a.depth_meters < 0.0
                }))
    }
}

/// Validated v1 offensive play definition (has exactly one `Quarterback`).
#[derive(Debug, Clone, PartialEq, Serialize)]
#[serde(transparent)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS), ts(as = "PlayV1"))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub struct OffensePlay(pub PlayV1);

impl OffensePlay {
    pub fn v1(&self) -> &PlayV1 {
        &self.0
    }

    pub fn category(&self) -> PlayCategory {
        if self.0.is_kick_only() {
            PlayCategory::KickOnly
        } else if self.0.is_host_adjudicated() {
            PlayCategory::HostAdjudicated
        } else {
            PlayCategory::ScrimmageOffense
        }
    }

    pub fn is_playable_scrimmage(&self) -> bool {
        self.category() == PlayCategory::ScrimmageOffense
    }
}

/// Legacy v1 defensive play definition (D-011): used only for migration diagnostics and
/// C#-scripted golden replays. Coverage v2 is authored separately.
#[derive(Debug, Clone, PartialEq, Serialize)]
#[serde(transparent)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS), ts(as = "PlayV1"))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub struct LegacyDefense(pub PlayV1);

impl LegacyDefense {
    pub fn v1(&self) -> &PlayV1 {
        &self.0
    }

    pub fn category(&self) -> PlayCategory {
        if self.0.is_kick_only() {
            PlayCategory::KickOnly
        } else {
            PlayCategory::ScrimmageDefense
        }
    }

    pub fn is_playable_scrimmage(&self) -> bool {
        self.category() == PlayCategory::ScrimmageDefense
    }
}

/// Validated v1 play definition classified as either offense or [`LegacyDefense`].
#[derive(Debug, Clone, PartialEq, Serialize)]
#[serde(untagged)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub enum PlayDefinition {
    Offense(OffensePlay),
    LegacyDefense(LegacyDefense),
}

impl PlayDefinition {
    pub fn v1(&self) -> &PlayV1 {
        match self {
            Self::Offense(o) => &o.0,
            Self::LegacyDefense(d) => &d.0,
        }
    }

    pub fn is_offense(&self) -> bool {
        matches!(self, Self::Offense(_))
    }

    pub fn is_defense(&self) -> bool {
        matches!(self, Self::LegacyDefense(_))
    }

    pub fn as_offense(&self) -> Option<&OffensePlay> {
        match self {
            Self::Offense(o) => Some(o),
            Self::LegacyDefense(_) => None,
        }
    }

    pub fn as_legacy_defense(&self) -> Option<&LegacyDefense> {
        match self {
            Self::LegacyDefense(d) => Some(d),
            Self::Offense(_) => None,
        }
    }

    pub fn category(&self) -> PlayCategory {
        match self {
            Self::Offense(o) => o.category(),
            Self::LegacyDefense(d) => d.category(),
        }
    }

    pub fn is_playable_scrimmage(&self) -> bool {
        matches!(
            self.category(),
            PlayCategory::ScrimmageOffense | PlayCategory::ScrimmageDefense
        )
    }

    /// Serializes this play definition into deterministic, canonical JSON bytes (fixed field order,
    /// sorted slots/assignments, `+0.0` canonicalized, no maps).
    pub fn to_canonical_json_bytes(&self) -> Result<Vec<u8>, serde_json::Error> {
        serde_json::to_vec(&self.v1().canonicalized())
    }
}

fn serialize_canon_f32<S>(value: &f32, serializer: S) -> Result<S::Ok, S::Error>
where
    S: Serializer,
{
    serializer.serialize_f32(canon_zerof(*value))
}

#[cfg(test)]
mod tests {
    use super::*;

    const MINIMAL_PASS: &str = r#"{
      "id": "test-pass",
      "schemaVersion": 1,
      "name": "Test Pass",
      "shotgun": true,
      "slots": [
        { "slot": 0, "role": "Quarterback", "alignmentMeters": { "x": -5.0, "y": 0.0 }, "eligible": false },
        { "slot": 1, "role": "Receiver", "alignmentMeters": { "x": 0.0, "y": 10.0 }, "eligible": true }
      ],
      "assignments": [
        { "slot": 0, "kind": "PassProtect" },
        { "slot": 1, "kind": "PassRoute", "route": "Slant", "depthMeters": 6.0 }
      ]
    }"#;

    #[test]
    fn play_kind_is_case_insensitive_while_other_enums_are_case_sensitive() {
        for kind in ["Pass", "pass", "PASS", "pAsS"] {
            let doc = MINIMAL_PASS.replace(
                "\"shotgun\": true,",
                &alloc::format!("\"shotgun\": true, \"kind\": \"{kind}\","),
            );
            let play = load_play(doc.as_bytes()).expect(kind);
            assert_eq!(play.v1().kind, PlayKind::Pass);
        }

        let lower_run = MINIMAL_PASS.replace(
            "\"shotgun\": true,",
            "\"shotgun\": true, \"kind\": \"run\",",
        );
        let play = load_play(lower_run.as_bytes()).expect("run");
        assert_eq!(play.v1().kind, PlayKind::Run);

        // Other enums must remain strictly case-sensitive.
        let lower_role = MINIMAL_PASS.replace("\"Quarterback\"", "\"quarterback\"");
        assert!(load_play(lower_role.as_bytes()).is_err());

        let lower_route = MINIMAL_PASS.replace("\"Slant\"", "\"slant\"");
        assert!(load_play(lower_route.as_bytes()).is_err());

        let lower_concept = MINIMAL_PASS.replace(
            "\"shotgun\": true,",
            "\"shotgun\": true, \"concept\": \"standard\",",
        );
        assert!(load_play(lower_concept.as_bytes()).is_err());
    }

    #[test]
    fn rejects_unknown_fields_duplicate_properties_nulls_and_depth_limit() {
        let unknown =
            MINIMAL_PASS.replace("\"shotgun\": true,", "\"shotgun\": true, \"extra\": 1,");
        assert_eq!(
            load_play(unknown.as_bytes()).unwrap_err().items[0].code,
            DiagnosticCode::PlayMalformedJson
        );

        let duplicate = MINIMAL_PASS.replace(
            "\"shotgun\": true,",
            "\"shotgun\": true, \"shotgun\": false,",
        );
        assert_eq!(
            load_play(duplicate.as_bytes()).unwrap_err().items[0].code,
            DiagnosticCode::PlayMalformedJson
        );

        let null_shell =
            MINIMAL_PASS.replace("\"shotgun\": true,", "\"shotgun\": true, \"shell\": null,");
        assert_eq!(
            load_play(null_shell.as_bytes()).unwrap_err().items[0].code,
            DiagnosticCode::PlayMalformedJson
        );

        let mut deep = alloc::string::String::new();
        for _ in 0..33 {
            deep.push('[');
        }
        deep.push('1');
        for _ in 0..33 {
            deep.push(']');
        }
        assert_eq!(
            load_play(deep.as_bytes()).unwrap_err().items[0].code,
            DiagnosticCode::PlayMaxDepthExceeded
        );

        let oversized = alloc::vec![b' '; MAXIMUM_DOCUMENT_BYTES + 1];
        assert_eq!(
            load_play(&oversized).unwrap_err().items[0].code,
            DiagnosticCode::PlayDocumentTooLarge
        );
    }

    #[test]
    fn number_parsing_matches_f64_then_f32_rounding_midpoints_and_integer_checks() {
        // 1.0 + 2^-24 is the exact midpoint between 1.0f32 (even LSB) and 1.0 + 2^-23.
        // 1.000000059604644825 is strictly above the midpoint, so direct decimal->f32 rounds UP
        // to 0x3f80_0001, whereas decimal->f64->f32 rounds to the midpoint in f64 and then
        // rounds-to-even DOWN to 1.0f32 (0x3f80_0000), matching C# `PlaybookLoader` (D-007).
        let doc_double_round = MINIMAL_PASS.replace(
            "\"depthMeters\": 6.0",
            "\"depthMeters\": 1.000000059604644825",
        );
        let play = load_play(doc_double_round.as_bytes()).unwrap();
        assert_eq!(play.v1().assignments[1].depth_meters.to_bits(), 0x3f80_0000);

        // Just above the f64 rounding threshold for the midpoint rounds UP in f64 and then UP in f32.
        let doc_above = MINIMAL_PASS.replace(
            "\"depthMeters\": 6.0",
            "\"depthMeters\": 1.0000000596046449",
        );
        let play_above = load_play(doc_above.as_bytes()).unwrap();
        assert_eq!(
            play_above.v1().assignments[1].depth_meters.to_bits(),
            0x3f80_0001
        );

        // Negative zero normalizes to +0.0.
        let doc_neg_zero = MINIMAL_PASS.replace("\"y\": 0.0", "\"y\": -0.0");
        let play_nz = load_play(doc_neg_zero.as_bytes()).unwrap();
        assert_eq!(play_nz.v1().slots[0].alignment_meters.y.to_bits(), 0);

        // Non-finite floats rejected.
        let doc_inf = MINIMAL_PASS.replace("\"x\": -5.0", "\"x\": 1e400");
        assert!(load_play(doc_inf.as_bytes()).is_err());

        // Non-integral or `.0` integer fields rejected just like System.Text.Json TryGetInt32.
        let doc_float_slot = MINIMAL_PASS.replace("\"slot\": 0,", "\"slot\": 0.0,");
        assert!(load_play(doc_float_slot.as_bytes()).is_err());

        let doc_frac_slot = MINIMAL_PASS.replace("\"slot\": 0,", "\"slot\": 0.5,");
        assert!(load_play(doc_frac_slot.as_bytes()).is_err());

        // Direct checked_f64_to_i32 checks finiteness, integrality, and bounds before `as`.
        assert!(checked_f64_to_i32(f64::NAN, -1, 21).is_err());
        assert!(checked_f64_to_i32(f64::INFINITY, -1, 21).is_err());
        assert!(checked_f64_to_i32(1.5, -1, 21).is_err());
        assert!(checked_f64_to_i32(22.0, -1, 21).is_err());
        assert_eq!(checked_f64_to_i32(-1.0, -1, 21), Ok(-1));
        assert_eq!(checked_f64_to_i32(21.0, -1, 21), Ok(21));
    }

    #[test]
    fn migrator_rejects_sparse_slots_and_wrong_side_man_targets() {
        let sparse = MINIMAL_PASS
            .replace("\"slot\": 1,", "\"slot\": 2,")
            .replace("\"slot\": 1,", "\"slot\": 2,");
        let err = load_play(sparse.as_bytes()).unwrap_err();
        assert!(err.has_code(DiagnosticCode::MigrateSparseSlotIds), "{err}");

        let defense_wrong_side = r#"{
          "id": "bad-def",
          "schemaVersion": 1,
          "name": "Bad Def",
          "shotgun": false,
          "slots": [
            { "slot": 0, "role": "Cornerback", "alignmentMeters": { "x": 5.0, "y": -10.0 }, "eligible": false },
            { "slot": 1, "role": "Safety", "alignmentMeters": { "x": 10.0, "y": 0.0 }, "eligible": false }
          ],
          "assignments": [
            { "slot": 0, "kind": "ManCover", "targetSlot": 11 },
            { "slot": 1, "kind": "ZoneCover", "zoneCenter": { "x": 12.0, "y": 0.0 }, "depthMeters": 12.0 }
          ]
        }"#;
        let err = load_play(defense_wrong_side.as_bytes()).unwrap_err();
        assert!(
            err.has_code(DiagnosticCode::MigrateWrongSideManTarget),
            "{err}"
        );

        let offense_man_cover = MINIMAL_PASS.replace(
            "\"kind\": \"PassRoute\", \"route\": \"Slant\", \"depthMeters\": 6.0",
            "\"kind\": \"ManCover\", \"targetSlot\": 0",
        );
        let err = load_play(offense_man_cover.as_bytes()).unwrap_err();
        assert!(
            err.has_code(DiagnosticCode::MigrateWrongSideManTarget),
            "{err}"
        );
    }

    #[test]
    fn read_target_slot_negative_one_normalizes_and_round_trips() {
        let with_neg_one = MINIMAL_PASS.replace(
            "\"shotgun\": true,",
            "\"shotgun\": true, \"readTargetSlot\": -1,",
        );
        let play = load_play(with_neg_one.as_bytes()).unwrap();
        assert_eq!(play.v1().read_target_slot, None);
        let json = play.to_canonical_json_bytes().unwrap();
        let reloaded = load_play(&json).unwrap();
        assert_eq!(play, reloaded);
    }

    #[test]
    fn strips_utf8_bom_and_validates_concept_motion_and_handoff_rules() {
        let mut with_bom = alloc::vec![0xEF, 0xBB, 0xBF];
        with_bom.extend_from_slice(MINIMAL_PASS.as_bytes());
        assert!(load_offense(&with_bom).is_ok());
        assert!(load_defense(&with_bom).is_err());

        let rpo_no_target = MINIMAL_PASS.replace(
            "\"shotgun\": true,",
            "\"shotgun\": true, \"kind\": \"Run\", \"concept\": \"RunPassOption\",",
        );
        let err = load_play(rpo_no_target.as_bytes()).unwrap_err();
        assert!(
            err.has_code(DiagnosticCode::PlayMissingRpoReadTarget),
            "{err}"
        );

        let pa_run = MINIMAL_PASS.replace(
            "\"shotgun\": true,",
            "\"shotgun\": true, \"kind\": \"Run\", \"concept\": \"PlayAction\",",
        );
        let err = load_play(pa_run.as_bytes()).unwrap_err();
        assert!(
            err.has_code(DiagnosticCode::PlayInvalidConceptKind),
            "{err}"
        );

        let forward_at_snap = MINIMAL_PASS.replace(
            "\"shotgun\": true,",
            "\"shotgun\": true, \"motion\": [{ \"slot\": 1, \"alignmentMeters\": { \"x\": 1.0, \"y\": 10.0 }, \"timing\": \"AtSnap\" }],",
        );
        let err = load_play(forward_at_snap.as_bytes()).unwrap_err();
        assert!(err.has_code(DiagnosticCode::PlayMotionPastLos), "{err}");
        assert!(
            err.has_code(DiagnosticCode::PlayForwardMotionAtSnap),
            "{err}"
        );
    }
}
