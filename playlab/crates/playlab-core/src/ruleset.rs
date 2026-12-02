// SPDX-License-Identifier: Apache-2.0
//! Data-only ruleset and scrimmage-situation types (D-013, D-035, D-048).

use serde::{Deserialize, Deserializer, Serialize};

/// Exact international yard in meters (`OpenGridiron.Contracts.FootballUnits.MetersPerYard`).
pub const METERS_PER_YARD: f64 = 0.9144;
/// Exact international foot in meters (`OpenGridiron.Contracts.FootballUnits.MetersPerFoot`).
pub const METERS_PER_FOOT: f64 = 0.3048;
/// Exact international inch in meters (`OpenGridiron.Contracts.FootballUnits.MetersPerInch`).
pub const METERS_PER_INCH: f64 = 0.0254;
/// Painted length of an inbounds hash mark (`FieldLayout.HashMarkLengthMeters`).
pub const HASH_MARK_LENGTH_METERS: f64 = 2.0 * METERS_PER_FOOT;
/// Fixed simulation tick rate in Hz.
pub const FIXED_TICK_RATE_HZ: u16 = 60;

/// Placeholder for eligible-receiver numbering rules (D-013; expanded in Phase 4).
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub enum EligibleNumberingRule {
    #[default]
    Standard,
}

/// Data-only field geometry, roster-shape and tick-rate configuration.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub struct Ruleset {
    pub field_length_meters: f64,
    pub end_zone_depth_meters: f64,
    pub width_meters: f64,
    pub hash_inset_from_sideline_meters: f64,
    pub players_per_side: u8,
    pub min_players_on_line: u8,
    pub eligible_numbering: EligibleNumberingRule,
    pub tick_rate_hz: u16,
}

impl Ruleset {
    /// Pro 2025 preset matching C# `FieldDimensions.Reference` and the 70 ft 9 in hash inset.
    pub const fn pro_2025() -> Self {
        Self {
            field_length_meters: 100.0 * METERS_PER_YARD,
            end_zone_depth_meters: 10.0 * METERS_PER_YARD,
            width_meters: (160.0 / 3.0) * METERS_PER_YARD,
            hash_inset_from_sideline_meters: 70.0 * METERS_PER_FOOT + 9.0 * METERS_PER_INCH,
            players_per_side: 11,
            min_players_on_line: 7,
            eligible_numbering: EligibleNumberingRule::Standard,
            tick_rate_hz: FIXED_TICK_RATE_HZ,
        }
    }

    #[inline]
    pub fn goal_line_x_meters(&self) -> f64 {
        self.field_length_meters / 2.0
    }

    #[inline]
    pub fn end_line_x_meters(&self) -> f64 {
        self.goal_line_x_meters() + self.end_zone_depth_meters
    }

    #[inline]
    pub fn sideline_y_meters(&self) -> f64 {
        self.width_meters / 2.0
    }

    /// Lateral distance from the field center line to the inbound edge of each hash mark.
    #[inline]
    pub fn hash_inbound_y_meters(&self) -> f64 {
        self.sideline_y_meters() - self.hash_inset_from_sideline_meters
    }

    /// Lateral distance from the field center line to the painted center of each hash mark.
    #[inline]
    pub fn hash_mark_center_y_meters(&self) -> Option<f64> {
        let inbound = self.hash_inbound_y_meters();
        if inbound >= 0.0 {
            Some(inbound + HASH_MARK_LENGTH_METERS / 2.0)
        } else {
            None
        }
    }

    /// Validates field geometry, roster shape, and fixed tick rate (mirrors C# `FieldDimensions`).
    pub fn validate(&self) -> Result<(), &'static str> {
        let goal_line_f32 = (self.field_length_meters / 2.0) as f32;
        if !self.field_length_meters.is_finite()
            || !goal_line_f32.is_finite()
            || goal_line_f32 <= 0.0
        {
            return Err("ruleset field_length_meters must be finite and positive");
        }

        let end_line_f32 = (self.field_length_meters / 2.0 + self.end_zone_depth_meters) as f32;
        if !self.end_zone_depth_meters.is_finite()
            || self.end_zone_depth_meters <= 0.0
            || !end_line_f32.is_finite()
            || end_line_f32 <= goal_line_f32
        {
            return Err("ruleset end_zone_depth_meters must be finite and positive");
        }

        let sideline_f32 = (self.width_meters / 2.0) as f32;
        if !self.width_meters.is_finite() || !sideline_f32.is_finite() || sideline_f32 <= 0.0 {
            return Err("ruleset width_meters must be finite and positive");
        }

        if !self.hash_inset_from_sideline_meters.is_finite()
            || self.hash_inset_from_sideline_meters < 0.0
            || self.hash_inset_from_sideline_meters > self.sideline_y_meters()
        {
            return Err("ruleset hash_inset_from_sideline_meters must lie between 0 and width/2");
        }

        if self.players_per_side == 0 || self.players_per_side > 11 {
            return Err("ruleset players_per_side must be between 1 and 11");
        }

        if self.min_players_on_line > self.players_per_side {
            return Err("ruleset min_players_on_line cannot exceed players_per_side");
        }

        if self.tick_rate_hz != FIXED_TICK_RATE_HZ {
            return Err("ruleset tick_rate_hz must be fixed at 60");
        }

        Ok(())
    }
}

/// Field-position zones measured from the offense's own goal line (`GameSituationEvaluator.FieldZone`).
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub enum FieldZone {
    BackedUp,
    OwnTerritory,
    Midfield,
    OpponentTerritory,
    RedZone,
    GoalLine,
}

/// Classifies field position from the offense's own goal line (mirrors C# `ClassifyFieldZone`).
pub fn classify_field_zone(yards_from_own_goal: f32) -> FieldZone {
    if yards_from_own_goal <= 10.0 {
        FieldZone::BackedUp
    } else if yards_from_own_goal < 45.0 {
        FieldZone::OwnTerritory
    } else if yards_from_own_goal < 60.0 {
        FieldZone::Midfield
    } else if yards_from_own_goal < 80.0 {
        FieldZone::OpponentTerritory
    } else if yards_from_own_goal < 95.0 {
        FieldZone::RedZone
    } else {
        FieldZone::GoalLine
    }
}

/// Down-and-distance yardage bucket (`GameSituationEvaluator.DistanceBucket`).
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub enum DistanceBucket {
    Short,
    Medium,
    Long,
}

/// Scrimmage situation input, including the PlayLab lateral ball spot (D-035, D-048).
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub struct Situation {
    #[serde(deserialize_with = "deserialize_cs_f32")]
    pub line_of_scrimmage_x_meters: f32,
    pub attack_sign: i8,
    #[serde(deserialize_with = "deserialize_cs_f32")]
    pub ball_lateral_spot_y_meters: f32,
    pub down: u8,
    #[serde(deserialize_with = "deserialize_cs_f32")]
    pub distance_yards: f32,
}

impl Situation {
    /// Standard 1st-and-10 at midfield attacking +X on the center line.
    pub const fn default_midfield() -> Self {
        Self {
            line_of_scrimmage_x_meters: 0.0,
            attack_sign: 1,
            ball_lateral_spot_y_meters: 0.0,
            down: 1,
            distance_yards: 10.0,
        }
    }

    /// Yards from the offense's own goal line toward the defended goal line.
    pub fn yards_from_own_goal(&self, ruleset: &Ruleset) -> f32 {
        let los = f64::from(self.line_of_scrimmage_x_meters);
        let sign = f64::from(self.attack_sign);
        ((sign * los + ruleset.goal_line_x_meters()) / METERS_PER_YARD) as f32
    }

    /// Field zone derived from the line of scrimmage and ruleset geometry.
    pub fn field_zone(&self, ruleset: &Ruleset) -> FieldZone {
        classify_field_zone(self.yards_from_own_goal(ruleset))
    }

    /// Yardage bucket (`<= 2.5` short, `<= 6.5` medium, `> 6.5` long).
    pub fn distance_bucket(&self) -> DistanceBucket {
        if self.distance_yards <= 2.5 {
            DistanceBucket::Short
        } else if self.distance_yards <= 6.5 {
            DistanceBucket::Medium
        } else {
            DistanceBucket::Long
        }
    }

    /// True when the line to gain is the opponent's goal line.
    pub fn is_goal_to_go(&self, ruleset: &Ruleset) -> bool {
        let field_yards = (ruleset.field_length_meters / METERS_PER_YARD) as f32;
        self.yards_from_own_goal(ruleset) + self.distance_yards >= field_yards
    }

    /// Validates scrimmage situation bounds against the supplied ruleset.
    pub fn validate(&self, ruleset: &Ruleset) -> Result<(), &'static str> {
        ruleset.validate()?;

        if self.attack_sign != 1 && self.attack_sign != -1 {
            return Err("situation attack_sign must be 1 or -1");
        }

        if !self.line_of_scrimmage_x_meters.is_finite()
            || self.line_of_scrimmage_x_meters.abs() >= ruleset.goal_line_x_meters() as f32
        {
            return Err(
                "situation line_of_scrimmage_x_meters must lie strictly between goal lines",
            );
        }

        if !self.ball_lateral_spot_y_meters.is_finite()
            || self.ball_lateral_spot_y_meters.abs() >= ruleset.sideline_y_meters() as f32
        {
            return Err("situation ball_lateral_spot_y_meters must lie inside the sidelines");
        }

        if self.down < 1 || self.down > 4 {
            return Err("situation down must be between 1 and 4");
        }

        let max_yards = (ruleset.field_length_meters / METERS_PER_YARD) as f32;
        if !self.distance_yards.is_finite()
            || self.distance_yards <= 0.0
            || self.distance_yards > max_yards
        {
            return Err(
                "situation distance_yards must be finite, positive, and within field length",
            );
        }

        Ok(())
    }
}

/// Parses a JSON number as `f64`, rejects non-finite values, and narrows to `f32` (D-007).
fn deserialize_cs_f32<'de, D>(deserializer: D) -> Result<f32, D::Error>
where
    D: Deserializer<'de>,
{
    let value = f64::deserialize(deserializer)?;
    if !value.is_finite() {
        return Err(serde::de::Error::custom("number must be finite"));
    }
    let narrowed = value as f32;
    if !narrowed.is_finite() {
        return Err(serde::de::Error::custom("number overflows f32"));
    }
    Ok(crate::num::canon_zerof(narrowed))
}

#[cfg(test)]
mod tests {
    use super::*;

    // Cross-checked directly against `OpenGridiron.Contracts.FieldDimensions.Reference` and
    // `FieldLayout.HashMarkInboundEdgeFromSidelineMeters` in `FieldCoordinates.cs`.
    #[test]
    fn pro_2025_matches_csharp_reference_constants() {
        let r = Ruleset::pro_2025();
        assert!(r.validate().is_ok());
        assert_eq!(
            r.field_length_meters.to_bits(),
            (100.0 * 0.9144f64).to_bits()
        );
        assert_eq!(
            r.end_zone_depth_meters.to_bits(),
            (10.0 * 0.9144f64).to_bits()
        );
        assert_eq!(
            r.width_meters.to_bits(),
            ((160.0 / 3.0) * 0.9144f64).to_bits()
        );
        assert_eq!(
            r.hash_inset_from_sideline_meters.to_bits(),
            (70.0 * 0.3048f64 + 9.0 * 0.0254f64).to_bits()
        );
        assert_eq!(r.goal_line_x_meters(), 45.72);
        assert_eq!(r.end_line_x_meters(), 54.864);
        assert_eq!(r.sideline_y_meters(), 24.384);
        // 24.384 - 21.5646 = 2.8194 m (9 ft 3 in from center, 18 ft 6 in between hashes).
        assert!((r.hash_inbound_y_meters() - 2.8194).abs() < 1e-12);
        assert!((r.hash_mark_center_y_meters().unwrap() - 3.1242).abs() < 1e-12);
        assert_eq!(r.players_per_side, 11);
        assert_eq!(r.min_players_on_line, 7);
        assert_eq!(r.eligible_numbering, EligibleNumberingRule::Standard);
        assert_eq!(r.tick_rate_hz, 60);
    }

    #[test]
    fn ruleset_validation_rejects_invalid_configs() {
        let mut bad = Ruleset::pro_2025();
        bad.tick_rate_hz = 30;
        assert!(bad.validate().is_err());

        let mut bad = Ruleset::pro_2025();
        bad.min_players_on_line = 12;
        assert!(bad.validate().is_err());

        let mut bad = Ruleset::pro_2025();
        bad.field_length_meters = 0.0;
        assert!(bad.validate().is_err());

        let mut bad = Ruleset::pro_2025();
        bad.hash_inset_from_sideline_meters = 25.0;
        assert!(bad.validate().is_err());
    }

    #[test]
    fn situation_derives_field_zone_and_validates() {
        let r = Ruleset::pro_2025();
        let mid = Situation::default_midfield();
        assert!(mid.validate(&r).is_ok());
        assert_eq!(mid.yards_from_own_goal(&r), 50.0);
        assert_eq!(mid.field_zone(&r), FieldZone::Midfield);
        assert!(!mid.is_goal_to_go(&r));

        let own_5 = Situation {
            line_of_scrimmage_x_meters: -45.0 * METERS_PER_YARD as f32,
            attack_sign: 1,
            ball_lateral_spot_y_meters: 2.8194,
            down: 1,
            distance_yards: 10.0,
        };
        assert!(own_5.validate(&r).is_ok());
        assert_eq!(own_5.field_zone(&r), FieldZone::BackedUp);

        // Attacking -X from -35 yd is opponent 15-yard line (85 yards from own goal -> RedZone).
        let redzone_neg = Situation {
            line_of_scrimmage_x_meters: -35.0 * METERS_PER_YARD as f32,
            attack_sign: -1,
            ball_lateral_spot_y_meters: -2.8194,
            down: 3,
            distance_yards: 4.0,
        };
        assert!(redzone_neg.validate(&r).is_ok());
        assert_eq!(redzone_neg.field_zone(&r), FieldZone::RedZone);
        assert_eq!(redzone_neg.distance_bucket(), DistanceBucket::Medium);

        let goal_line = Situation {
            line_of_scrimmage_x_meters: 46.0 * METERS_PER_YARD as f32,
            attack_sign: 1,
            ball_lateral_spot_y_meters: 0.0,
            down: 1,
            distance_yards: 4.0,
        };
        assert_eq!(goal_line.field_zone(&r), FieldZone::GoalLine);
        assert!(goal_line.is_goal_to_go(&r));

        let mut bad = mid.clone();
        bad.attack_sign = 0;
        assert!(bad.validate(&r).is_err());

        let mut bad = mid;
        bad.ball_lateral_spot_y_meters = 24.384;
        assert!(bad.validate(&r).is_err());
    }
}
