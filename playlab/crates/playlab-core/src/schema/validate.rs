// SPDX-License-Identifier: Apache-2.0
//! Strict JSON parsing, validation, and v1->v2 migration diagnostics for play definitions.

use alloc::collections::BTreeSet;
use alloc::format;
use alloc::string::String;
use alloc::vec::Vec;
use serde::{Deserialize, Deserializer};

use super::diagnostics::{DiagnosticCode, Diagnostics};
use super::{
    AssignmentKind, CURRENT_SCHEMA_VERSION, CoverageShell, LegacyDefense, MAXIMUM_ALIGNMENT_X,
    MAXIMUM_ALIGNMENT_Y, MAXIMUM_DEPTH_METERS, MAXIMUM_DOCUMENT_BYTES, MAXIMUM_JSON_DEPTH,
    MAXIMUM_MOTION_DISPLACEMENT_METERS, MAXIMUM_NAME_LENGTH, MAXIMUM_SLOTS, MINIMUM_DEPTH_METERS,
    MINIMUM_MOTION_DISPLACEMENT_METERS, MotionTiming, OffensePlay, PlayAssignment, PlayConcept,
    PlayDefinition, PlayKind, PlayMotion, PlaySlot, PlayV1, Point2, PositionRole, RouteKind,
};
use crate::num::{Vec2, canon_zerof};

/// Narrows an `f64` to `f32` matching C# `(float)doubleValue` (D-007), rejecting non-finite
/// values or overflows and canonicalizing `-0.0` to `+0.0`.
pub fn narrow_f64_to_f32(value: f64) -> Result<f32, &'static str> {
    if !value.is_finite() {
        return Err("number must be finite");
    }
    let narrowed = value as f32;
    if !narrowed.is_finite() {
        return Err("number overflows f32");
    }
    Ok(canon_zerof(narrowed))
}

/// Validates an `f64` as finite, integral, and within `[min, max]` before narrowing to `i32` (D-007).
pub fn checked_f64_to_i32(value: f64, min: i32, max: i32) -> Result<i32, &'static str> {
    if !value.is_finite() {
        return Err("integer must be finite");
    }
    if libm::trunc(value) != value {
        return Err("integer must not have a fractional part");
    }
    if value < f64::from(min) || value > f64::from(max) {
        return Err("integer out of allowed range");
    }
    Ok(value as i32)
}

/// Deserializes a JSON number via `f64` and narrows to `f32` (D-007).
pub(super) fn deserialize_cs_f32<'de, D>(deserializer: D) -> Result<f32, D::Error>
where
    D: Deserializer<'de>,
{
    let value = f64::deserialize(deserializer)?;
    narrow_f64_to_f32(value).map_err(serde::de::Error::custom)
}

/// Deserializes a JSON integer strictly as `i32` (mirrors C# `JsonElement.TryGetInt32`).
fn deserialize_cs_i32<'de, D>(deserializer: D) -> Result<i32, D::Error>
where
    D: Deserializer<'de>,
{
    let value = i64::deserialize(deserializer)?;
    i32::try_from(value).map_err(|_| serde::de::Error::custom("must be a 32-bit integer"))
}

/// Deserializes an optional field while rejecting explicit JSON `null` (mirrors C# `TryGetProperty`
/// followed by typed `Read*` calls).
fn deserialize_present_non_null<'de, D, T>(deserializer: D) -> Result<Option<T>, D::Error>
where
    D: Deserializer<'de>,
    T: Deserialize<'de>,
{
    T::deserialize(deserializer).map(Some)
}

fn deserialize_present_non_null_i32<'de, D>(deserializer: D) -> Result<Option<i32>, D::Error>
where
    D: Deserializer<'de>,
{
    deserialize_cs_i32(deserializer).map(Some)
}

fn deserialize_present_non_null_f32<'de, D>(deserializer: D) -> Result<Option<f32>, D::Error>
where
    D: Deserializer<'de>,
{
    deserialize_cs_f32(deserializer).map(Some)
}

/// Private raw DTO for strict structural JSON decoding before collecting semantic & migrator
/// diagnostics. Uses `deny_unknown_fields` and rejects duplicate keys via `serde_derive`.
#[derive(Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
struct RawPlayV1 {
    id: String,
    #[serde(deserialize_with = "deserialize_cs_i32")]
    schema_version: i32,
    name: String,
    shotgun: bool,
    #[serde(default, deserialize_with = "deserialize_present_non_null")]
    kind: Option<PlayKind>,
    #[serde(default, deserialize_with = "deserialize_present_non_null")]
    shell: Option<CoverageShell>,
    #[serde(default, deserialize_with = "deserialize_present_non_null")]
    concept: Option<PlayConcept>,
    #[serde(default, deserialize_with = "deserialize_present_non_null_i32")]
    read_target_slot: Option<i32>,
    #[serde(default, deserialize_with = "deserialize_present_non_null")]
    motion: Option<Vec<RawPlayMotion>>,
    slots: Vec<RawPlaySlot>,
    assignments: Vec<RawPlayAssignment>,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
struct RawPlayMotion {
    #[serde(deserialize_with = "deserialize_cs_i32")]
    slot: i32,
    alignment_meters: Point2,
    #[serde(default, deserialize_with = "deserialize_present_non_null")]
    timing: Option<MotionTiming>,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
struct RawPlaySlot {
    #[serde(deserialize_with = "deserialize_cs_i32")]
    slot: i32,
    role: PositionRole,
    alignment_meters: Point2,
    eligible: bool,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
struct RawPlayAssignment {
    #[serde(deserialize_with = "deserialize_cs_i32")]
    slot: i32,
    kind: AssignmentKind,
    #[serde(default, deserialize_with = "deserialize_present_non_null")]
    route: Option<RouteKind>,
    #[serde(default, deserialize_with = "deserialize_present_non_null_i32")]
    target_slot: Option<i32>,
    #[serde(default, deserialize_with = "deserialize_present_non_null")]
    zone_center: Option<Point2>,
    #[serde(default, deserialize_with = "deserialize_present_non_null_f32")]
    depth_meters: Option<f32>,
}

/// Checks JSON container nesting depth against `max_depth` (`System.Text.Json` `MaxDepth = 32`).
fn check_json_depth(bytes: &[u8], max_depth: usize) -> Result<(), &'static str> {
    let mut depth: usize = 0;
    let mut in_string = false;
    let mut escaped = false;

    for &b in bytes {
        if in_string {
            if escaped {
                escaped = false;
            } else if b == b'\\' {
                escaped = true;
            } else if b == b'"' {
                in_string = false;
            }
            continue;
        }

        match b {
            b'"' => in_string = true,
            b'{' | b'[' => {
                depth += 1;
                if depth > max_depth {
                    return Err("JSON exceeds maximum nesting depth of 32");
                }
            }
            b'}' | b']' => {
                depth = depth.saturating_sub(1);
            }
            _ => {}
        }
    }

    Ok(())
}

/// Parses and validates one schema-v1 play definition from UTF-8 JSON bytes.
///
/// Mirrors C# `PlaybookLoader` strictness (BOM handling, 256 KiB limit, depth limit 32, no
/// unknown or duplicate properties, `f64 -> f32` narrowing, case-insensitive `kind` and
/// case-sensitive other enums) plus D-012 migrator rules.
pub fn load_play(utf8_json: &[u8]) -> Result<PlayDefinition, Diagnostics> {
    if utf8_json.len() > MAXIMUM_DOCUMENT_BYTES {
        return Err(Diagnostics::single(
            DiagnosticCode::PlayDocumentTooLarge,
            "play document",
            format!("input exceeds the {MAXIMUM_DOCUMENT_BYTES}-byte limit"),
        ));
    }

    let json = utf8_json
        .strip_prefix(&[0xEF, 0xBB, 0xBF])
        .unwrap_or(utf8_json);
    if json.is_empty() {
        return Err(Diagnostics::single(
            DiagnosticCode::PlayEmptyDocument,
            "play document",
            "JSON document is empty",
        ));
    }

    if let Err(msg) = check_json_depth(json, MAXIMUM_JSON_DEPTH) {
        return Err(Diagnostics::single(
            DiagnosticCode::PlayMaxDepthExceeded,
            "play document",
            msg,
        ));
    }

    let raw: RawPlayV1 = serde_json::from_slice(json).map_err(|err| {
        Diagnostics::single(
            DiagnosticCode::PlayMalformedJson,
            format!("line {}, column {}", err.line(), err.column()),
            format!("{err}"),
        )
    })?;

    validate_and_build(raw)
}

/// Parses and validates an offense play definition (requires exactly one `Quarterback`).
pub fn load_offense(utf8_json: &[u8]) -> Result<OffensePlay, Diagnostics> {
    match load_play(utf8_json)? {
        PlayDefinition::Offense(offense) => Ok(offense),
        PlayDefinition::LegacyDefense(_) => Err(Diagnostics::single(
            DiagnosticCode::PlayMissingQuarterback,
            "play document.slots",
            "an offense definition requires exactly one Quarterback; found 0",
        )),
    }
}

/// Parses and validates a legacy defense play definition (requires zero `Quarterback`s).
pub fn load_defense(utf8_json: &[u8]) -> Result<LegacyDefense, Diagnostics> {
    match load_play(utf8_json)? {
        PlayDefinition::LegacyDefense(defense) => Ok(defense),
        PlayDefinition::Offense(_) => Err(Diagnostics::single(
            DiagnosticCode::PlayTooManyQuarterbacks,
            "play document.slots",
            "a defense definition must not contain a Quarterback",
        )),
    }
}

fn validate_and_build(raw: RawPlayV1) -> Result<PlayDefinition, Diagnostics> {
    let mut diags = Diagnostics::new();

    validate_id(&raw.id, &mut diags);
    if raw.schema_version != CURRENT_SCHEMA_VERSION {
        diags.push(
            DiagnosticCode::PlayInvalidSchemaVersion,
            "play document.schemaVersion",
            format!(
                "schema version {} is not supported; expected {CURRENT_SCHEMA_VERSION}",
                raw.schema_version
            ),
        );
    }
    validate_name(&raw.name, &mut diags);

    let kind = raw.kind.unwrap_or(PlayKind::Pass);
    let concept = raw.concept.unwrap_or(PlayConcept::Standard);
    let read_target_raw = raw.read_target_slot.unwrap_or(-1);
    if !(-1..=21).contains(&read_target_raw) {
        diags.push(
            DiagnosticCode::PlayInvalidReadTargetSlot,
            "play document.readTargetSlot",
            format!("readTargetSlot must be between -1 and 21; found {read_target_raw}"),
        );
    }

    let concept_requires_pass = matches!(concept, PlayConcept::PlayAction | PlayConcept::Bootleg);
    let concept_requires_run = concept == PlayConcept::RunPassOption;
    if (concept_requires_pass && kind != PlayKind::Pass)
        || (concept_requires_run && kind != PlayKind::Run)
    {
        let expected = if concept_requires_run { "Run" } else { "Pass" };
        diags.push(
            DiagnosticCode::PlayInvalidConceptKind,
            "play document.concept",
            format!("concept '{concept:?}' requires the {expected} play kind"),
        );
    }

    // Validate slots.
    if raw.slots.is_empty() || raw.slots.len() > MAXIMUM_SLOTS {
        diags.push(
            DiagnosticCode::PlayInvalidSlotCount,
            "play document.slots",
            format!(
                "slots must contain between 1 and {MAXIMUM_SLOTS} entries; found {}",
                raw.slots.len()
            ),
        );
    }

    let mut slot_set = BTreeSet::new();
    let mut qb_count = 0usize;
    for (i, s) in raw.slots.iter().enumerate() {
        let loc = format!("slots[{i}]");
        if !(0..=21).contains(&s.slot) {
            diags.push(
                DiagnosticCode::PlayInvalidSlotIndex,
                format!("{loc}.slot"),
                format!("slot must be between 0 and 21; found {}", s.slot),
            );
        } else if !slot_set.insert(s.slot) {
            diags.push(
                DiagnosticCode::PlayDuplicateSlot,
                format!("{loc}.slot"),
                format!("duplicates slot {}; slot indices must be unique", s.slot),
            );
        }

        validate_point(
            s.alignment_meters,
            &format!("{loc}.alignmentMeters"),
            &mut diags,
        );

        if s.role == PositionRole::Quarterback {
            qb_count += 1;
        }
    }

    if qb_count > 1 {
        diags.push(
            DiagnosticCode::PlayTooManyQuarterbacks,
            "play document.slots",
            format!("a play definition may have at most one Quarterback; found {qb_count}"),
        );
    }

    // D-012 migrator rule 1: reject sparse slot IDs (must be dense 0..slots.len()).
    let is_offense = qb_count > 0;
    if !raw.slots.is_empty() && slot_set.len() == raw.slots.len() {
        let expected_len = raw.slots.len() as i32;
        let is_dense = slot_set
            .iter()
            .enumerate()
            .all(|(idx, &slot_id)| slot_id == idx as i32);
        if !is_dense {
            diags.push(
                DiagnosticCode::MigrateSparseSlotIds,
                "play document.slots",
                format!(
                    "slot IDs must be dense 0..{expected_len}; found {:?}",
                    slot_set.iter().copied().collect::<Vec<_>>()
                ),
            );
        }
    }

    // Validate assignments.
    if raw.assignments.is_empty() || raw.assignments.len() > MAXIMUM_SLOTS {
        diags.push(
            DiagnosticCode::PlayInvalidAssignmentCount,
            "play document.assignments",
            format!(
                "assignments must contain between 1 and {MAXIMUM_SLOTS} entries; found {}",
                raw.assignments.len()
            ),
        );
    } else if raw.assignments.len() != slot_set.len() && !slot_set.is_empty() {
        diags.push(
            DiagnosticCode::PlayInvalidAssignmentCount,
            "play document.assignments",
            format!(
                "assignments must contain exactly one entry per slot; found {} assignments for {} slots",
                raw.assignments.len(),
                slot_set.len()
            ),
        );
    }

    let mut assigned = BTreeSet::new();
    let slot_count_i32 = raw.slots.len() as i32;
    for (i, a) in raw.assignments.iter().enumerate() {
        let loc = format!("assignments[{i}]");
        if !(0..=21).contains(&a.slot) {
            diags.push(
                DiagnosticCode::PlayInvalidSlotIndex,
                format!("{loc}.slot"),
                format!("slot must be between 0 and 21; found {}", a.slot),
            );
        } else if !slot_set.contains(&a.slot) {
            diags.push(
                DiagnosticCode::PlayUndefinedAssignmentSlot,
                format!("{loc}.slot"),
                format!("slot {} is not defined by any slot", a.slot),
            );
        } else if !assigned.insert(a.slot) {
            diags.push(
                DiagnosticCode::PlayDuplicateAssignment,
                format!("{loc}.slot"),
                format!("assigns slot {} more than once", a.slot),
            );
        }

        let target_slot = a.target_slot.unwrap_or(-1);
        if !(-1..=21).contains(&target_slot) {
            diags.push(
                DiagnosticCode::PlayInvalidTargetSlot,
                format!("{loc}.targetSlot"),
                format!("targetSlot must be between -1 and 21; found {target_slot}"),
            );
        }

        let zone_center = a.zone_center.unwrap_or(Point2::ZERO);
        validate_point(zone_center, &format!("{loc}.zoneCenter"), &mut diags);

        let depth_meters = a.depth_meters.unwrap_or(0.0);
        if !(MINIMUM_DEPTH_METERS..=MAXIMUM_DEPTH_METERS).contains(&depth_meters) {
            diags.push(
                DiagnosticCode::PlayInvalidDepth,
                format!("{loc}.depthMeters"),
                format!(
                    "depthMeters must be between {MINIMUM_DEPTH_METERS} and {MAXIMUM_DEPTH_METERS}; found {depth_meters}"
                ),
            );
        }

        if a.kind == AssignmentKind::Rush
            && zone_center != Point2::ZERO
            && (zone_center.x < -5.0 || zone_center.x >= 0.0 || zone_center.y.abs() > 15.0)
        {
            diags.push(
                DiagnosticCode::PlayInvalidRushLane,
                format!("{loc}.zoneCenter"),
                "rush zoneCenter must mark a rush lane behind the line of scrimmage",
            );
        }

        if a.kind == AssignmentKind::ManCover {
            if target_slot < 0 {
                diags.push(
                    DiagnosticCode::PlayMissingManCoverTarget,
                    loc.clone(),
                    "ManCover requires a non-negative targetSlot",
                );
            } else if is_offense {
                // D-012 migrator rule 2: ManCover belongs on defense, not offense.
                diags.push(
                    DiagnosticCode::MigrateWrongSideManTarget,
                    format!("{loc}.targetSlot"),
                    "ManCover assignment is authored on an offense play",
                );
            } else if target_slot >= slot_count_i32 {
                // D-012 migrator rule 2: defensive ManCover targets must lie in the opposing
                // offense's local slot space `0..offense_count` (never defense slots 11..=21).
                diags.push(
                    DiagnosticCode::MigrateWrongSideManTarget,
                    format!("{loc}.targetSlot"),
                    format!(
                        "ManCover targetSlot {target_slot} references outside opposing local slot range 0..{slot_count_i32}"
                    ),
                );
            }
        } else if target_slot >= 0 && !slot_set.contains(&target_slot) {
            diags.push(
                DiagnosticCode::PlayUndefinedTargetSlot,
                format!("{loc}.targetSlot"),
                format!("targetSlot {target_slot} is not defined by any slot"),
            );
        }
    }

    for &slot_id in &slot_set {
        if !assigned.contains(&slot_id) {
            diags.push(
                DiagnosticCode::PlayMissingAssignment,
                "play document.assignments",
                format!("slot {slot_id} has no assignment; every slot needs exactly one"),
            );
        }
    }

    // Validate readTargetSlot and RPO contract.
    if read_target_raw >= 0 && !slot_set.contains(&read_target_raw) {
        diags.push(
            DiagnosticCode::PlayUndefinedReadTargetSlot,
            "play document.readTargetSlot",
            format!("readTargetSlot {read_target_raw} is not defined by any slot"),
        );
    }

    if concept == PlayConcept::RunPassOption {
        if read_target_raw < 1 {
            diags.push(
                DiagnosticCode::PlayMissingRpoReadTarget,
                "play document.readTargetSlot",
                "a run-pass option requires a receiver read target slot",
            );
        } else {
            let slot_ok = raw
                .slots
                .iter()
                .find(|s| s.slot == read_target_raw)
                .is_some_and(|s| s.eligible);
            let assign_ok = raw
                .assignments
                .iter()
                .find(|a| a.slot == read_target_raw)
                .is_some_and(|a| a.kind == AssignmentKind::PassRoute);
            if !slot_ok || !assign_ok {
                diags.push(
                    DiagnosticCode::PlayInvalidRpoReadTarget,
                    "play document.readTargetSlot",
                    "readTargetSlot must name an eligible receiver with a PassRoute assignment",
                );
            }
        }
    }

    // Validate handoff recipient (OffenseCoordination.ValidateHandoffRecipient).
    validate_handoff_recipient(&raw, kind, concept, &mut diags);

    // Validate motion (PlaybookLoader.ParseMotion + PlayDefinition.ValidateMotion).
    validate_motion(&raw, &mut diags);

    if !diags.is_empty() {
        return Err(diags);
    }

    let motion = raw.motion.map(|mut list| {
        let m = list.remove(0);
        [PlayMotion {
            slot: m.slot as u8,
            alignment_meters: m.alignment_meters,
            timing: m.timing.unwrap_or(MotionTiming::Shift),
        }]
    });

    let v1 = PlayV1 {
        id: raw.id,
        schema_version: raw.schema_version,
        name: raw.name,
        shotgun: raw.shotgun,
        kind,
        shell: raw.shell,
        concept,
        read_target_slot: (read_target_raw >= 0).then_some(read_target_raw as u8),
        motion,
        slots: raw
            .slots
            .into_iter()
            .map(|s| PlaySlot {
                slot: s.slot as u8,
                role: s.role,
                alignment_meters: s.alignment_meters,
                eligible: s.eligible,
            })
            .collect(),
        assignments: raw
            .assignments
            .into_iter()
            .map(|a| PlayAssignment {
                slot: a.slot as u8,
                kind: a.kind,
                route: a.route.unwrap_or(RouteKind::Slant),
                target_slot: a.target_slot.filter(|&t| t >= 0).map(|t| t as u8),
                zone_center: a.zone_center.unwrap_or(Point2::ZERO),
                depth_meters: canon_zerof(a.depth_meters.unwrap_or(0.0)),
            })
            .collect(),
    };

    if is_offense {
        Ok(PlayDefinition::Offense(OffensePlay(v1)))
    } else {
        Ok(PlayDefinition::LegacyDefense(LegacyDefense(v1)))
    }
}

fn validate_handoff_recipient(
    raw: &RawPlayV1,
    kind: PlayKind,
    concept: PlayConcept,
    diags: &mut Diagnostics,
) {
    // Mirrors OffenseCoordination.HandoffSlot (`OffenseCoordination.cs:44-47`): non-Run plays
    // do not resolve a handoff slot.
    if kind != PlayKind::Run {
        return;
    }

    let mut non_qb_carries = raw
        .assignments
        .iter()
        .filter(|a| a.kind == AssignmentKind::Carry && a.slot > 0);
    let Some(first) = non_qb_carries.next() else {
        if concept == PlayConcept::RunPassOption {
            diags.push(
                DiagnosticCode::PlayInvalidHandoffRecipient,
                "play document.assignments",
                "a run-pass option needs a handoff recipient",
            );
        }
        return;
    };

    let multiple = non_qb_carries.next().is_some();
    let slot_valid = raw
        .slots
        .iter()
        .find(|s| s.slot == first.slot)
        .is_some_and(|s| s.eligible && PlayMotion::is_movable_role(s.role));

    if multiple || !slot_valid {
        diags.push(
            DiagnosticCode::PlayInvalidHandoffRecipient,
            "play document.assignments",
            "a designed handoff needs exactly one eligible back, receiver or tight end",
        );
    }
}

fn validate_motion(raw: &RawPlayV1, diags: &mut Diagnostics) {
    let Some(motion_list) = &raw.motion else {
        return;
    };

    if motion_list.len() != 1 {
        diags.push(
            DiagnosticCode::PlayInvalidMotionCount,
            "play document.motion",
            format!(
                "motion must contain exactly one pre-snap motion; found {}",
                motion_list.len()
            ),
        );
        return;
    }

    let m = &motion_list[0];
    let loc = "motion[0]";
    if !(0..=21).contains(&m.slot) {
        diags.push(
            DiagnosticCode::PlayInvalidSlotIndex,
            format!("{loc}.slot"),
            format!("slot must be between 0 and 21; found {}", m.slot),
        );
    }

    validate_point(m.alignment_meters, &format!("{loc}.alignmentMeters"), diags);

    let Some(source) = raw.slots.iter().find(|s| s.slot == m.slot) else {
        diags.push(
            DiagnosticCode::PlayUndefinedMotionSlot,
            format!("{loc}.slot"),
            format!("pre-snap motion references undefined slot {}", m.slot),
        );
        return;
    };

    if !source.eligible || !PlayMotion::is_movable_role(source.role) {
        diags.push(
            DiagnosticCode::PlayIneligibleMotionSlot,
            format!("{loc}.slot"),
            "pre-snap motion must move an eligible receiver, tight end, or back",
        );
    }

    let src = source.alignment_meters.to_vec2();
    let dst = m.alignment_meters.to_vec2();
    let delta = Vec2::new(src.x - dst.x, src.y - dst.y);
    let dist_sq = delta.length_squared();
    let min_sq = MINIMUM_MOTION_DISPLACEMENT_METERS * MINIMUM_MOTION_DISPLACEMENT_METERS;
    let max_sq = MAXIMUM_MOTION_DISPLACEMENT_METERS * MAXIMUM_MOTION_DISPLACEMENT_METERS;
    if dist_sq < min_sq || dist_sq > max_sq {
        diags.push(
            DiagnosticCode::PlayInvalidMotionDistance,
            format!("{loc}.alignmentMeters"),
            "pre-snap motion displacement must be between 0.5 and 12 meters",
        );
    }

    if m.alignment_meters.x > 0.0 {
        diags.push(
            DiagnosticCode::PlayMotionPastLos,
            format!("{loc}.alignmentMeters.x"),
            "pre-snap motion cannot finish beyond the line of scrimmage",
        );
    }

    let timing = m.timing.unwrap_or(MotionTiming::Shift);
    if timing == MotionTiming::AtSnap && m.alignment_meters.x > source.alignment_meters.x {
        diags.push(
            DiagnosticCode::PlayForwardMotionAtSnap,
            format!("{loc}.alignmentMeters.x"),
            "motion at the snap cannot move forward",
        );
    }
}

fn validate_point(p: Point2, location: &str, diags: &mut Diagnostics) {
    if p.x.abs() > MAXIMUM_ALIGNMENT_X {
        diags.push(
            DiagnosticCode::PlayInvalidAlignment,
            format!("{location}.x"),
            format!(
                "'{location}.x' must be between -{MAXIMUM_ALIGNMENT_X} and {MAXIMUM_ALIGNMENT_X}; found {}",
                p.x
            ),
        );
    }
    if p.y.abs() > MAXIMUM_ALIGNMENT_Y {
        diags.push(
            DiagnosticCode::PlayInvalidAlignment,
            format!("{location}.y"),
            format!(
                "'{location}.y' must be between -{MAXIMUM_ALIGNMENT_Y} and {MAXIMUM_ALIGNMENT_Y}; found {}",
                p.y
            ),
        );
    }
}

fn validate_id(id: &str, diags: &mut Diagnostics) {
    let bytes = id.as_bytes();
    let is_alnum_lower = |b: u8| b.is_ascii_lowercase() || b.is_ascii_digit();
    let valid = (1..=64).contains(&bytes.len())
        && is_alnum_lower(bytes[0])
        && is_alnum_lower(bytes[bytes.len() - 1])
        && bytes.iter().all(|&b| is_alnum_lower(b) || b == b'-');

    if !valid {
        diags.push(
            DiagnosticCode::PlayInvalidId,
            "play document.id",
            "id must be a slug of 1-64 lowercase letters, digits or hyphens with no leading or trailing hyphen",
        );
    }
}

fn validate_name(name: &str, diags: &mut Diagnostics) {
    if name.trim().is_empty()
        || name.chars().count() > MAXIMUM_NAME_LENGTH
        || name.trim().len() != name.len()
    {
        diags.push(
            DiagnosticCode::PlayInvalidName,
            "play document.name",
            format!(
                "name must be 1-{MAXIMUM_NAME_LENGTH} characters without leading or trailing whitespace"
            ),
        );
        return;
    }

    if name.chars().any(char::is_control) {
        diags.push(
            DiagnosticCode::PlayInvalidName,
            "play document.name",
            "name must not contain control characters",
        );
    }
}
