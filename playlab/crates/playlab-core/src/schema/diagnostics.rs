// SPDX-License-Identifier: Apache-2.0
//! Stable diagnostic codes for playbook loading and v1->v2 migration checks.

use alloc::string::String;
use alloc::vec;
use alloc::vec::Vec;
use core::fmt;
use serde::{Deserialize, Serialize};

/// Stable diagnostic identifier emitted by [`super::load_play`] and the migrator.
#[derive(Debug, Clone, Copy, PartialEq, Eq, PartialOrd, Ord, Serialize, Deserialize)]
#[serde(rename_all = "SCREAMING_SNAKE_CASE")]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub enum DiagnosticCode {
    PlayDocumentTooLarge,
    PlayEmptyDocument,
    PlayMaxDepthExceeded,
    PlayMalformedJson,
    PlayInvalidSchemaVersion,
    PlayInvalidId,
    PlayInvalidName,
    PlayInvalidConceptKind,
    PlayMissingRpoReadTarget,
    PlayInvalidRpoReadTarget,
    PlayUndefinedReadTargetSlot,
    PlayInvalidReadTargetSlot,
    PlayInvalidSlotCount,
    PlayInvalidSlotIndex,
    PlayDuplicateSlot,
    PlayTooManyQuarterbacks,
    PlayMissingQuarterback,
    PlayInvalidAlignment,
    PlayInvalidAssignmentCount,
    PlayUndefinedAssignmentSlot,
    PlayDuplicateAssignment,
    PlayMissingAssignment,
    PlayInvalidTargetSlot,
    PlayUndefinedTargetSlot,
    PlayMissingManCoverTarget,
    PlayInvalidDepth,
    PlayInvalidRushLane,
    PlayInvalidHandoffRecipient,
    PlayInvalidMotionCount,
    PlayUndefinedMotionSlot,
    PlayIneligibleMotionSlot,
    PlayInvalidMotionDistance,
    PlayMotionPastLos,
    PlayForwardMotionAtSnap,
    /// D-012 migrator rule: slot indices are not dense `0..slots.len()`.
    MigrateSparseSlotIds,
    /// D-012 migrator rule: a `ManCover` target references the wrong side (e.g. `>= slots.len()`,
    /// defense-side roster slots `11..=21`, or `ManCover` authored on an offense play).
    MigrateWrongSideManTarget,
}

impl DiagnosticCode {
    pub const fn as_str(self) -> &'static str {
        match self {
            Self::PlayDocumentTooLarge => "PLAY_DOCUMENT_TOO_LARGE",
            Self::PlayEmptyDocument => "PLAY_EMPTY_DOCUMENT",
            Self::PlayMaxDepthExceeded => "PLAY_MAX_DEPTH_EXCEEDED",
            Self::PlayMalformedJson => "PLAY_MALFORMED_JSON",
            Self::PlayInvalidSchemaVersion => "PLAY_INVALID_SCHEMA_VERSION",
            Self::PlayInvalidId => "PLAY_INVALID_ID",
            Self::PlayInvalidName => "PLAY_INVALID_NAME",
            Self::PlayInvalidConceptKind => "PLAY_INVALID_CONCEPT_KIND",
            Self::PlayMissingRpoReadTarget => "PLAY_MISSING_RPO_READ_TARGET",
            Self::PlayInvalidRpoReadTarget => "PLAY_INVALID_RPO_READ_TARGET",
            Self::PlayUndefinedReadTargetSlot => "PLAY_UNDEFINED_READ_TARGET_SLOT",
            Self::PlayInvalidReadTargetSlot => "PLAY_INVALID_READ_TARGET_SLOT",
            Self::PlayInvalidSlotCount => "PLAY_INVALID_SLOT_COUNT",
            Self::PlayInvalidSlotIndex => "PLAY_INVALID_SLOT_INDEX",
            Self::PlayDuplicateSlot => "PLAY_DUPLICATE_SLOT",
            Self::PlayTooManyQuarterbacks => "PLAY_TOO_MANY_QUARTERBACKS",
            Self::PlayMissingQuarterback => "PLAY_MISSING_QUARTERBACK",
            Self::PlayInvalidAlignment => "PLAY_INVALID_ALIGNMENT",
            Self::PlayInvalidAssignmentCount => "PLAY_INVALID_ASSIGNMENT_COUNT",
            Self::PlayUndefinedAssignmentSlot => "PLAY_UNDEFINED_ASSIGNMENT_SLOT",
            Self::PlayDuplicateAssignment => "PLAY_DUPLICATE_ASSIGNMENT",
            Self::PlayMissingAssignment => "PLAY_MISSING_ASSIGNMENT",
            Self::PlayInvalidTargetSlot => "PLAY_INVALID_TARGET_SLOT",
            Self::PlayUndefinedTargetSlot => "PLAY_UNDEFINED_TARGET_SLOT",
            Self::PlayMissingManCoverTarget => "PLAY_MISSING_MAN_COVER_TARGET",
            Self::PlayInvalidDepth => "PLAY_INVALID_DEPTH",
            Self::PlayInvalidRushLane => "PLAY_INVALID_RUSH_LANE",
            Self::PlayInvalidHandoffRecipient => "PLAY_INVALID_HANDOFF_RECIPIENT",
            Self::PlayInvalidMotionCount => "PLAY_INVALID_MOTION_COUNT",
            Self::PlayUndefinedMotionSlot => "PLAY_UNDEFINED_MOTION_SLOT",
            Self::PlayIneligibleMotionSlot => "PLAY_INELIGIBLE_MOTION_SLOT",
            Self::PlayInvalidMotionDistance => "PLAY_INVALID_MOTION_DISTANCE",
            Self::PlayMotionPastLos => "PLAY_MOTION_PAST_LOS",
            Self::PlayForwardMotionAtSnap => "PLAY_FORWARD_MOTION_AT_SNAP",
            Self::MigrateSparseSlotIds => "MIGRATE_SPARSE_SLOT_IDS",
            Self::MigrateWrongSideManTarget => "MIGRATE_WRONG_SIDE_MAN_TARGET",
        }
    }
}

impl fmt::Display for DiagnosticCode {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str(self.as_str())
    }
}

/// One structured validation or migration diagnostic.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub struct Diagnostic {
    pub code: DiagnosticCode,
    pub location: String,
    pub message: String,
}

impl fmt::Display for Diagnostic {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(f, "[{}] {}: {}", self.code, self.location, self.message)
    }
}

/// Collection of diagnostics returned when loading or migrating a play fails.
#[derive(Debug, Clone, PartialEq, Eq, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
#[cfg_attr(feature = "ts", derive(ts_rs::TS))]
#[cfg_attr(feature = "json-schema", derive(schemars::JsonSchema))]
pub struct Diagnostics {
    pub items: Vec<Diagnostic>,
}

impl Diagnostics {
    pub fn new() -> Self {
        Self { items: Vec::new() }
    }

    pub fn single(
        code: DiagnosticCode,
        location: impl Into<String>,
        message: impl Into<String>,
    ) -> Self {
        Self {
            items: vec![Diagnostic {
                code,
                location: location.into(),
                message: message.into(),
            }],
        }
    }

    pub fn push(
        &mut self,
        code: DiagnosticCode,
        location: impl Into<String>,
        message: impl Into<String>,
    ) {
        self.items.push(Diagnostic {
            code,
            location: location.into(),
            message: message.into(),
        });
    }

    pub fn is_empty(&self) -> bool {
        self.items.is_empty()
    }

    pub fn len(&self) -> usize {
        self.items.len()
    }

    pub fn has_code(&self, code: DiagnosticCode) -> bool {
        self.items.iter().any(|d| d.code == code)
    }
}

impl fmt::Display for Diagnostics {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        for (i, item) in self.items.iter().enumerate() {
            if i > 0 {
                f.write_str("; ")?;
            }
            write!(f, "{item}")?;
        }
        Ok(())
    }
}

impl core::error::Error for Diagnostics {}
