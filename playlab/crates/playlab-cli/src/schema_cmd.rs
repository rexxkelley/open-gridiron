// SPDX-License-Identifier: Apache-2.0
//! Playbook validation (`validate-plays`) and TS / JSON Schema generation (`generate-schemas`).

use playlab_core::ruleset::{DistanceBucket, FieldZone, Ruleset, Situation};
use playlab_core::schema::{
    DiagnosticCode, Diagnostics, PlayCategory, PlayDefinition, PlayV1, load_play,
};
use schemars::schema_for;
use std::collections::BTreeMap;
use std::fs;
use std::path::{Path, PathBuf};
use ts_rs::TS;

pub fn validate_plays(dir: &Path) -> Result<String, String> {
    let entries = fs::read_dir(dir).map_err(|e| format!("read dir {}: {e}", dir.display()))?;
    let mut paths: Vec<PathBuf> = Vec::new();
    for entry in entries {
        let entry = entry.map_err(|e| format!("dir entry in {}: {e}", dir.display()))?;
        let path = entry.path();
        if path.is_file() && path.extension().and_then(|s| s.to_str()) == Some("json") {
            paths.push(path);
        }
    }
    paths.sort();

    if paths.is_empty() {
        return Err(format!("no .json play files found in {}", dir.display()));
    }

    let mut total = 0usize;
    let mut ok_count = 0usize;
    let mut offense_count = 0usize;
    let mut defense_count = 0usize;
    let mut scrimmage_offense = 0usize;
    let mut scrimmage_defense = 0usize;
    let mut kick_only = 0usize;
    let mut host_adjudicated = 0usize;
    let mut diag_counts: BTreeMap<DiagnosticCode, usize> = BTreeMap::new();
    let mut failures = Vec::new();

    for path in &paths {
        total += 1;
        let name = path
            .file_name()
            .and_then(|s| s.to_str())
            .unwrap_or("<unknown>");
        let bytes = fs::read(path).map_err(|e| format!("read {}: {e}", path.display()))?;
        match load_play(&bytes) {
            Ok(play) => {
                ok_count += 1;
                if play.is_offense() {
                    offense_count += 1;
                } else {
                    defense_count += 1;
                }
                let cat = play.category();
                let cat_label = match cat {
                    PlayCategory::ScrimmageOffense => {
                        scrimmage_offense += 1;
                        "scrimmage-offense"
                    }
                    PlayCategory::ScrimmageDefense => {
                        scrimmage_defense += 1;
                        "scrimmage-defense"
                    }
                    PlayCategory::KickOnly => {
                        kick_only += 1;
                        "kick-only"
                    }
                    PlayCategory::HostAdjudicated => {
                        host_adjudicated += 1;
                        "host-adjudicated"
                    }
                };
                println!("OK   {name} [{cat_label}]");
            }
            Err(diags) => {
                for d in &diags.items {
                    *diag_counts.entry(d.code).or_default() += 1;
                }
                println!("ERR  {name}: {diags}");
                failures.push(format!("{name}: {diags}"));
            }
        }
    }

    let sparse_count = diag_counts
        .get(&DiagnosticCode::MigrateSparseSlotIds)
        .copied()
        .unwrap_or(0);
    let wrong_side_count = diag_counts
        .get(&DiagnosticCode::MigrateWrongSideManTarget)
        .copied()
        .unwrap_or(0);

    let summary = format!(
        "{ok_count}/{total} OK ({offense_count} offense, {defense_count} defense); \
         playable v1 scrimmage subset: {} ({scrimmage_offense} offense, {scrimmage_defense} defense); \
         excluded: {kick_only} kick-only, {host_adjudicated} host-adjudicated; \
         migrator diagnostics: {}={sparse_count}, {}={wrong_side_count}",
        scrimmage_offense + scrimmage_defense,
        DiagnosticCode::MigrateSparseSlotIds,
        DiagnosticCode::MigrateWrongSideManTarget,
    );

    if failures.is_empty() {
        Ok(summary)
    } else {
        Err(format!("{summary}\nfailures:\n  {}", failures.join("\n  ")))
    }
}

pub fn generate_schemas(out_dir: &Path) -> Result<String, String> {
    let ts_dir = out_dir.join("ts");
    let json_dir = out_dir.join("json");
    fs::create_dir_all(&ts_dir).map_err(|e| format!("create {}: {e}", ts_dir.display()))?;
    fs::create_dir_all(&json_dir).map_err(|e| format!("create {}: {e}", json_dir.display()))?;

    // Export TypeScript definitions using ts-rs.
    let ts_cfg = ts_rs::Config::new().with_out_dir(&ts_dir);
    PlayDefinition::export_all(&ts_cfg).map_err(|e| format!("ts PlayDefinition: {e}"))?;
    PlayV1::export_all(&ts_cfg).map_err(|e| format!("ts PlayV1: {e}"))?;
    Ruleset::export_all(&ts_cfg).map_err(|e| format!("ts Ruleset: {e}"))?;
    Situation::export_all(&ts_cfg).map_err(|e| format!("ts Situation: {e}"))?;
    FieldZone::export_all(&ts_cfg).map_err(|e| format!("ts FieldZone: {e}"))?;
    DistanceBucket::export_all(&ts_cfg).map_err(|e| format!("ts DistanceBucket: {e}"))?;
    PlayCategory::export_all(&ts_cfg).map_err(|e| format!("ts PlayCategory: {e}"))?;
    Diagnostics::export_all(&ts_cfg).map_err(|e| format!("ts Diagnostics: {e}"))?;

    let mut ts_files: Vec<String> = fs::read_dir(&ts_dir)
        .map_err(|e| format!("read {}: {e}", ts_dir.display()))?
        .filter_map(|e| e.ok())
        .filter(|e| e.path().extension().and_then(|s| s.to_str()) == Some("ts"))
        .filter_map(|e| e.file_name().to_str().map(str::to_string))
        .collect();
    ts_files.sort();

    // Emit JSON Schemas using schemars.
    let schemas = [
        (
            "play-definition.schema.json",
            serde_json::to_value(schema_for!(PlayDefinition)),
        ),
        (
            "ruleset.schema.json",
            serde_json::to_value(schema_for!(Ruleset)),
        ),
        (
            "situation.schema.json",
            serde_json::to_value(schema_for!(Situation)),
        ),
        (
            "diagnostics.schema.json",
            serde_json::to_value(schema_for!(Diagnostics)),
        ),
    ];

    let mut json_files = Vec::with_capacity(schemas.len());
    for (filename, value_res) in schemas {
        let value = value_res.map_err(|e| format!("serialize schema {filename}: {e}"))?;
        let mut text = serde_json::to_string_pretty(&value)
            .map_err(|e| format!("format schema {filename}: {e}"))?;
        text.push('\n');
        let path = json_dir.join(filename);
        fs::write(&path, text).map_err(|e| format!("write {}: {e}", path.display()))?;
        json_files.push(filename.to_string());
    }

    Ok(format!(
        "generated {} TS files in {} ({}) and {} JSON Schemas in {} ({})",
        ts_files.len(),
        ts_dir.display(),
        ts_files.join(", "),
        json_files.len(),
        json_dir.display(),
        json_files.join(", "),
    ))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn all_stock_plays_validate_and_round_trip_and_invalid_fixtures_fail() {
        let manifest_dir = PathBuf::from(env!("CARGO_MANIFEST_DIR"));
        let plays_dir = manifest_dir.join("../../../content/base/plays");
        let summary = validate_plays(&plays_dir).expect("stock plays must all validate");
        assert!(summary.contains("83/83 OK"), "{summary}");
        assert!(
            summary.contains("playable v1 scrimmage subset: 74 (52 offense, 22 defense)"),
            "{summary}"
        );
        assert!(
            summary.contains("MIGRATE_SPARSE_SLOT_IDS=0, MIGRATE_WRONG_SIDE_MAN_TARGET=0"),
            "{summary}"
        );

        // Round-trip every stock play: load -> serialize -> load == original.
        let mut count = 0usize;
        let mut paths: Vec<PathBuf> = fs::read_dir(&plays_dir)
            .unwrap()
            .filter_map(|e| e.ok().map(|x| x.path()))
            .filter(|p| p.is_file() && p.extension().and_then(|s| s.to_str()) == Some("json"))
            .collect();
        paths.sort();

        for path in paths {
            let raw = fs::read(&path).unwrap();
            let first = load_play(&raw).unwrap_or_else(|e| panic!("{}: {e}", path.display()));
            let serialized = first
                .to_canonical_json_bytes()
                .unwrap_or_else(|e| panic!("{}: {e}", path.display()));
            let second = load_play(&serialized)
                .unwrap_or_else(|e| panic!("round-trip {}: {e}", path.display()));
            assert_eq!(first, second, "round-trip mismatch for {}", path.display());

            // Canonical serialization must be idempotent.
            let serialized2 = second.to_canonical_json_bytes().unwrap();
            assert_eq!(
                serialized,
                serialized2,
                "canonical output unstable for {}",
                path.display()
            );
            count += 1;
        }
        assert_eq!(count, 83);

        // Negative fixtures under invalid/ must be rejected.
        let invalid_dir = plays_dir.join("invalid");
        let dup = fs::read(invalid_dir.join("duplicate-slot.offense.json")).unwrap();
        let dup_err = load_play(&dup).unwrap_err();
        assert!(
            dup_err.has_code(DiagnosticCode::PlayDuplicateSlot),
            "{dup_err}"
        );

        let unk = fs::read(invalid_dir.join("unknown-enum.offense.json")).unwrap();
        let unk_err = load_play(&unk).unwrap_err();
        assert!(
            unk_err.has_code(DiagnosticCode::PlayMalformedJson),
            "{unk_err}"
        );
    }
}
