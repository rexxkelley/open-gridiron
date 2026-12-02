// SPDX-License-Identifier: Apache-2.0
//! `locomotion-vectors <locomotion.json>` (P2-2 Tier-1): runs `locomotion::advance` on every C#
//! case and reports branch agreement plus, per output field, exact-bit matches and the max
//! absolute and ULP errors. Fails on any branch-set mismatch, a position/velocity error above
//! 1e-5 (m, m/s) or a heading error above 1e-9 rad.

use super::{bits, f32_at, ulp_distance};
use playlab_core::kernel::{MoveIntent, PhysicalProperties, Pose};
use playlab_core::locomotion::{self, LocomotionBranch};
use playlab_core::num::Vec2;
use serde_json::Value;
use std::collections::BTreeSet;
use std::fmt::Write;

const POSE_TOLERANCE: f64 = 1e-5;
const HEADING_TOLERANCE: f64 = 1e-9;
const FIELDS: [&str; 5] = [
    "position.x",
    "position.y",
    "velocity.x",
    "velocity.y",
    "heading",
];

#[derive(Default)]
struct FieldStats {
    exact: usize,
    max_abs: f64,
    max_ulp: u64,
    /// Case IDs whose bits differ (at most 8 listed).
    inexact: Vec<String>,
}

fn vec2(v: &Value) -> Result<Vec2, String> {
    Ok(Vec2::new(f32_at(v, "xb")?, f32_at(v, "yb")?))
}

fn heading(v: &Value) -> Result<f64, String> {
    bits(v, "headingRadiansb", 16).map(f64::from_bits)
}

fn pose(v: &Value) -> Result<Pose, String> {
    Ok(Pose {
        position: vec2(&v["positionMeters"])?,
        velocity: vec2(&v["velocityMetersPerSecond"])?,
        heading: heading(v)?,
    })
}

fn physical(v: &Value) -> Result<PhysicalProperties, String> {
    let f = |k: &str| f32_at(v, &format!("{k}b"));
    Ok(PhysicalProperties {
        mass_kilograms: f("massKilograms")?,
        max_speed_meters_per_second: f("maxSpeedMetersPerSecond")?,
        max_sprint_speed_meters_per_second: f("maxSprintSpeedMetersPerSecond")?,
        acceleration_meters_per_second_squared: f("accelerationMetersPerSecondSquared")?,
        braking_meters_per_second_squared: f("brakingMetersPerSecondSquared")?,
        turn_rate_radians_per_second: f("turnRateRadiansPerSecond")?,
        height_meters: f("heightMeters")?,
        ground_traction: f("groundTraction")?,
    })
}

fn flag(v: &Value, key: &str, default: Option<bool>) -> Result<bool, String> {
    match (&v[key], default) {
        (Value::Bool(b), _) => Ok(*b),
        (Value::Null, Some(d)) => Ok(d),
        (other, _) => Err(format!("\"{key}\": expected bool, got {other}")),
    }
}

pub fn verify(text: &str) -> Result<String, String> {
    let doc: Value = serde_json::from_str(text).map_err(|e| format!("invalid JSON: {e}"))?;
    let cases = doc["table"]["cases"]
        .as_array()
        .filter(|c| !c.is_empty())
        .ok_or("missing or empty \"table.cases\" array")?;
    let mut stats: [FieldStats; 5] = Default::default();
    let (mut set_equal, mut sequence_equal) = (0usize, 0usize);
    let mut mismatches = Vec::new();
    let mut over = Vec::new();

    for (i, case) in cases.iter().enumerate() {
        let id = case["id"].as_str().unwrap_or("?").to_string();
        let ctx = |e: String| format!("case {i} ({id}): {e}");
        let input = &case["input"];
        let intent = &input["intent"];
        let intent = MoveIntent {
            longitudinal: f32_at(intent, "longitudinalb").map_err(ctx)?,
            lateral: f32_at(intent, "lateralb").map_err(ctx)?,
            sprint: flag(intent, "sprint", None).map_err(ctx)?,
            keep_facing: flag(intent, "keepFacing", Some(false)).map_err(ctx)?,
        };
        let previous = pose(&input["previous"]).map_err(ctx)?;
        let physical = physical(&input["physical"]).map_err(ctx)?;
        let dt = f32_at(input, "dtb").map_err(ctx)?;
        let half_extents = vec2(&input["halfExtents"]).map_err(ctx)?;
        let burst = flag(input, "carrierBurst", None).map_err(ctx)?;
        let want = pose(&case["output"]).map_err(ctx)?;
        let want_branches: Vec<String> = case["branches"]
            .as_array()
            .ok_or_else(|| ctx("missing \"branches\"".into()))?
            .iter()
            .map(|b| b.as_str().map(str::to_string))
            .collect::<Option<_>>()
            .ok_or_else(|| ctx("non-string branch".into()))?;

        let mut seen: Vec<LocomotionBranch> = Vec::new();
        let mut observe = |b| seen.push(b);
        let got = locomotion::advance(
            previous,
            intent,
            &physical,
            dt,
            half_extents,
            burst,
            Some(&mut observe),
        );
        let got_branches: Vec<String> = seen.iter().map(|b| format!("{b:?}")).collect();
        if got_branches == want_branches {
            sequence_equal += 1;
        }
        let (want_set, got_set): (BTreeSet<_>, BTreeSet<_>) = (
            want_branches.iter().collect(),
            got_branches.iter().collect(),
        );
        if want_set == got_set {
            set_equal += 1;
        } else {
            mismatches.push(format!(
                "{id}: C# {want_branches:?} vs Rust {got_branches:?}"
            ));
        }

        let pairs32 = [
            (want.position.x, got.position.x),
            (want.position.y, got.position.y),
            (want.velocity.x, got.velocity.x),
            (want.velocity.y, got.velocity.y),
        ];
        for (k, (w, g)) in pairs32.into_iter().enumerate() {
            record(
                &mut stats[k],
                &id,
                w.to_bits() == g.to_bits(),
                (f64::from(w) - f64::from(g)).abs(),
                ulp_distance(w.to_bits().into(), g.to_bits().into(), 0x8000_0000),
            );
        }
        record(
            &mut stats[4],
            &id,
            want.heading.to_bits() == got.heading.to_bits(),
            (want.heading - got.heading).abs(),
            ulp_distance(want.heading.to_bits(), got.heading.to_bits(), 1 << 63),
        );
        for (k, name) in FIELDS.iter().enumerate() {
            let (w, g) = if k < 4 {
                (f64::from(pairs32[k].0), f64::from(pairs32[k].1))
            } else {
                (want.heading, got.heading)
            };
            let limit = if k < 4 {
                POSE_TOLERANCE
            } else {
                HEADING_TOLERANCE
            };
            let d = (w - g).abs();
            if d.is_nan() || d > limit {
                over.push(format!("{id} {name}: C# {w:e} vs Rust {g:e}"));
            }
        }
    }

    let n = cases.len();
    let mut report = format!(
        "{n} cases; branch sets equal {set_equal}/{n} (sequence-equal {sequence_equal}/{n})\n"
    );
    for (name, s) in FIELDS.iter().zip(&stats) {
        let _ = writeln!(
            report,
            "  {name:<11} exact {:>3}/{n}  max |err| {:.3e}  max ulp {}{}",
            s.exact,
            s.max_abs,
            s.max_ulp,
            if s.inexact.is_empty() {
                String::new()
            } else {
                format!("  inexact: {}", s.inexact.join(", "))
            }
        );
    }
    if mismatches.is_empty() && over.is_empty() {
        return Ok(report.trim_end().to_string());
    }
    for m in &mismatches {
        let _ = writeln!(report, "  branch mismatch {m}");
    }
    for o in &over {
        let _ = writeln!(report, "  over tolerance {o}");
    }
    Err(report.trim_end().to_string())
}

fn record(s: &mut FieldStats, id: &str, exact: bool, abs: f64, ulp: u64) {
    if exact {
        s.exact += 1;
    } else if s.inexact.len() < 8 {
        s.inexact.push(id.to_string());
    }
    if abs > s.max_abs {
        s.max_abs = abs;
    }
    s.max_ulp = s.max_ulp.max(ulp);
}

#[cfg(test)]
mod tests {
    use super::*;

    const LOCOMOTION: &str = include_str!("../../../goldens/vectors/locomotion.json");
    const NUMERICS: &str = include_str!("../../../goldens/vectors/numerics.json");

    #[test]
    fn committed_locomotion_vectors_pass() {
        let report = verify(LOCOMOTION).unwrap();
        assert!(report.contains("branch sets equal 200/200"), "{report}");
    }

    fn mutated(f: impl FnOnce(&mut Value)) -> String {
        let mut doc: Value = serde_json::from_str(LOCOMOTION).unwrap();
        f(&mut doc["table"]["cases"][0]);
        doc.to_string()
    }

    #[test]
    fn perturbed_output_fails_with_case_and_field() {
        // "rest" output position.x 0 -> 1e-3.
        let bad = mutated(|c| c["output"]["positionMeters"]["xb"] = "3a83126f".into());
        let err = verify(&bad).unwrap_err();
        assert!(err.contains("over tolerance rest position.x"), "{err}");
    }

    #[test]
    fn branch_mismatch_fails() {
        let bad = mutated(|c| c["branches"] = serde_json::json!(["NearRest"]));
        let err = verify(&bad).unwrap_err();
        assert!(err.contains("branch mismatch rest"), "{err}");
    }

    /// `Vec2::clamp` (.NET `Vector2.Clamp`) is bit-exact on every numerics.json row.
    #[test]
    fn vec2_clamp_matches_numerics_vectors() {
        let doc: Value = serde_json::from_str(NUMERICS).unwrap();
        let t = &doc["table"];
        let (min, max) = (
            vec2(&t["clampMinimum"]).unwrap(),
            vec2(&t["clampMaximum"]).unwrap(),
        );
        let cases = t["cases"].as_array().unwrap();
        for case in cases {
            let a = vec2(&case["a"]).unwrap();
            let want = vec2(&case["vector2"]["clamp"]).unwrap();
            let got = a.clamp(min, max);
            assert_eq!(
                (got.x.to_bits(), got.y.to_bits()),
                (want.x.to_bits(), want.y.to_bits()),
                "{}",
                case["branch"]
            );
        }
        assert!(cases.len() >= 87);
    }
}
