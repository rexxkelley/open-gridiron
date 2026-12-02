// SPDX-License-Identifier: Apache-2.0
//! `ball-vectors <ball.json>` (P2-3 Tier-1): runs `ball::step` on every C# `FootballPhysics.Step`
//! case (`table.steps`) and `ball::predict_position` on every `PredictPosition` case
//! (`table.predictions`). Reports phase and contact-kind agreement (`groundContact`,
//! `outOfBounds`) plus, per output field, exact-bit component matches and the max absolute and
//! ULP errors. Fails on a phase or contact-kind disagreement, a position error above 1e-5 m
//! (ball position, sweep start/end, prediction) or a velocity error above 1e-4 m/s.
//! Orientation, angular velocity and sweep seconds are reported, not gated.

use super::{f32_at, ulp_distance};
use playlab_core::ball::{self, BallPhase, BallSnapshot, FootballProperties};
use playlab_core::math::LibmMath;
use playlab_core::num::{Quaternion, Vec2, Vec3};
use serde_json::Value;
use std::fmt::Write;

const POSITION_TOLERANCE: f64 = 1e-5;
const VELOCITY_TOLERANCE: f64 = 1e-4;

/// Field name, tolerance (None = reported only).
const FIELDS: [(&str, Option<f64>); 8] = [
    ("position", Some(POSITION_TOLERANCE)),
    ("velocity", Some(VELOCITY_TOLERANCE)),
    ("orientation", None),
    ("angularVelocity", None),
    ("sweepStart", Some(POSITION_TOLERANCE)),
    ("sweepEnd", Some(POSITION_TOLERANCE)),
    ("sweepSeconds", None),
    ("prediction", Some(POSITION_TOLERANCE)),
];

#[derive(Default)]
struct Stats {
    exact: usize,
    total: usize,
    max_abs: f64,
    max_ulp: u64,
    inexact: Vec<String>,
}

pub(super) fn vec3(v: &Value) -> Result<Vec3, String> {
    Ok(Vec3::new(
        f32_at(v, "xb")?,
        f32_at(v, "yb")?,
        f32_at(v, "zb")?,
    ))
}

pub(super) fn quat(v: &Value) -> Result<Quaternion, String> {
    Ok(Quaternion::new(
        f32_at(v, "xb")?,
        f32_at(v, "yb")?,
        f32_at(v, "zb")?,
        f32_at(v, "wb")?,
    ))
}

pub(super) fn phase(v: &Value) -> Result<BallPhase, String> {
    use BallPhase::*;
    Ok(match v.as_str() {
        Some("Dead") => Dead,
        Some("Ready") => Ready,
        Some("Snapping") => Snapping,
        Some("Possessed") => Possessed,
        Some("Preparing") => Preparing,
        Some("InFlight") => InFlight,
        Some("Loose") => Loose,
        Some("Grounded") => Grounded,
        _ => return Err(format!("unknown ball phase {v}")),
    })
}

pub(super) fn id(v: &Value) -> Result<i32, String> {
    v["value"]
        .as_i64()
        .and_then(|n| i32::try_from(n).ok())
        .ok_or(format!("expected {{\"value\": int32}}, got {v}"))
}

pub(super) fn snapshot(v: &Value) -> Result<BallSnapshot, String> {
    Ok(BallSnapshot {
        id: id(&v["id"])?,
        phase: phase(&v["phase"])?,
        owner: if v["owner"].is_null() {
            None
        } else {
            Some(id(&v["owner"])?)
        },
        position: vec3(&v["positionMeters"])?,
        velocity: vec3(&v["velocityMetersPerSecond"])?,
        orientation: quat(&v["orientation"])?,
        angular_velocity: vec3(&v["angularVelocityRadiansPerSecond"])?,
    })
}

pub(super) fn properties(v: &Value) -> Result<FootballProperties, String> {
    let f = |k: &str| f32_at(v, &format!("{k}b"));
    Ok(FootballProperties {
        mass_kilograms: f("massKilograms")?,
        length_meters: f("lengthMeters")?,
        radius_meters: f("radiusMeters")?,
        gravity_meters_per_second_squared: f("gravityMetersPerSecondSquared")?,
        quadratic_drag: f("quadraticDrag")?,
        spiral_radians_per_second: f("spiralRadiansPerSecond")?,
        restitution: f("restitution")?,
        ground_friction: f("groundFriction")?,
    })
}

fn flag(v: &Value, key: &str) -> Result<bool, String> {
    v[key]
        .as_bool()
        .ok_or(format!("\"{key}\": expected bool, got {}", v[key]))
}

/// Accumulates component pairs `(want, got)` of one field for case `id`; pushes tolerance violations to `over`.
fn compare(
    stats: &mut Stats,
    over: &mut Vec<String>,
    id: &str,
    (name, tolerance): (&str, Option<f64>),
    pairs: &[(f32, f32)],
) {
    let mut exact = true;
    for &(w, g) in pairs {
        stats.total += 1;
        if w.to_bits() == g.to_bits() {
            stats.exact += 1;
        } else {
            exact = false;
        }
        let d = (f64::from(w) - f64::from(g)).abs();
        if d > stats.max_abs {
            stats.max_abs = d;
        }
        stats.max_ulp = stats.max_ulp.max(ulp_distance(
            w.to_bits().into(),
            g.to_bits().into(),
            0x8000_0000,
        ));
        if let Some(limit) = tolerance
            && (d.is_nan() || d > limit)
        {
            over.push(format!("{id} {name}: C# {w:e} vs Rust {g:e}"));
        }
    }
    if !exact && stats.inexact.len() < 8 {
        stats.inexact.push(id.to_string());
    }
}

fn v3(v: Vec3) -> [f32; 3] {
    [v.x, v.y, v.z]
}

fn pairs<const N: usize>(want: [f32; N], got: [f32; N]) -> Vec<(f32, f32)> {
    want.into_iter().zip(got).collect()
}

pub fn verify(text: &str) -> Result<String, String> {
    let doc: Value = serde_json::from_str(text).map_err(|e| format!("invalid JSON: {e}"))?;
    let steps = doc["table"]["steps"]
        .as_array()
        .filter(|c| !c.is_empty())
        .ok_or("missing or empty \"table.steps\" array")?;
    let predictions = doc["table"]["predictions"]
        .as_array()
        .filter(|c| !c.is_empty())
        .ok_or("missing or empty \"table.predictions\" array")?;
    let mut stats: [Stats; 8] = Default::default();
    let mut over = Vec::new();
    let mut kind_mismatch = Vec::new();
    let mut kind_equal = 0usize;

    for (i, case) in steps.iter().enumerate() {
        let id = case["branch"].as_str().unwrap_or("?").to_string();
        let ctx = |e: String| format!("step {i} ({id}): {e}");
        let input = &case["input"];
        let output = &case["output"];
        let got = ball::step(
            &mut LibmMath,
            snapshot(&input["ball"]).map_err(ctx)?,
            &properties(&input["properties"]).map_err(ctx)?,
            Vec2::new(
                f32_at(&input["halfExtents"], "xb").map_err(ctx)?,
                f32_at(&input["halfExtents"], "yb").map_err(ctx)?,
            ),
            f32_at(input, "dtb").map_err(ctx)?,
        )
        .map_err(|e| ctx(format!("ball::step rejected the input: {e:?}")))?;
        let want = snapshot(&output["ball"]).map_err(ctx)?;
        let want_kind = (
            want.phase,
            flag(output, "groundContact").map_err(ctx)?,
            flag(output, "outOfBounds").map_err(ctx)?,
        );
        let got_kind = (got.ball.phase, got.ground_contact, got.out_of_bounds);
        if want_kind == got_kind && want.id == got.ball.id && want.owner == got.ball.owner {
            kind_equal += 1;
        } else {
            kind_mismatch.push(format!(
                "{id}: C# (phase, ground, out) {want_kind:?} vs Rust {got_kind:?}"
            ));
        }

        let (wq, gq) = (want.orientation, got.ball.orientation);
        let fields: [Vec<(f32, f32)>; 7] = [
            pairs(v3(want.position), v3(got.ball.position)),
            pairs(v3(want.velocity), v3(got.ball.velocity)),
            pairs([wq.x, wq.y, wq.z, wq.w], [gq.x, gq.y, gq.z, gq.w]),
            pairs(v3(want.angular_velocity), v3(got.ball.angular_velocity)),
            pairs(
                v3(vec3(&output["sweepStart"]).map_err(ctx)?),
                v3(got.sweep_start),
            ),
            pairs(
                v3(vec3(&output["sweepEnd"]).map_err(ctx)?),
                v3(got.sweep_end),
            ),
            vec![(
                f32_at(output, "sweepSecondsb").map_err(ctx)?,
                got.sweep_seconds,
            )],
        ];
        for (k, p) in fields.iter().enumerate() {
            compare(&mut stats[k], &mut over, &id, FIELDS[k], p);
        }
    }

    for (i, case) in predictions.iter().enumerate() {
        let id = case["branch"].as_str().unwrap_or("?").to_string();
        let ctx = |e: String| format!("prediction {i} ({id}): {e}");
        let input = &case["input"];
        let got = ball::predict_position(
            vec3(&input["origin"]).map_err(ctx)?,
            vec3(&input["velocity"]).map_err(ctx)?,
            &properties(&input["properties"]).map_err(ctx)?,
            f32_at(input, "dtb").map_err(ctx)?,
            f32_at(input, "secondsb").map_err(ctx)?,
        )
        .map_err(|e| ctx(format!("ball::predict_position rejected the input: {e:?}")))?;
        let want = vec3(&case["output"]).map_err(ctx)?;
        compare(
            &mut stats[7],
            &mut over,
            &id,
            FIELDS[7],
            &pairs(v3(want), v3(got)),
        );
    }

    let n = steps.len();
    let mut report = format!(
        "{n} steps, {} predictions; phase + contact kind equal {kind_equal}/{n}\n",
        predictions.len()
    );
    for ((name, tol), s) in FIELDS.iter().zip(&stats) {
        let _ = writeln!(
            report,
            "  {name:<15} exact {:>3}/{:<3} max |err| {:.3e}  max ulp {}{}{}",
            s.exact,
            s.total,
            s.max_abs,
            s.max_ulp,
            if tol.is_none() { "  (not gated)" } else { "" },
            if s.inexact.is_empty() {
                String::new()
            } else {
                format!("  inexact: {}", s.inexact.join(", "))
            }
        );
    }
    if kind_mismatch.is_empty() && over.is_empty() {
        return Ok(report.trim_end().to_string());
    }
    for m in &kind_mismatch {
        let _ = writeln!(report, "  contact-kind mismatch {m}");
    }
    for o in &over {
        let _ = writeln!(report, "  over tolerance {o}");
    }
    Err(report.trim_end().to_string())
}

#[cfg(test)]
mod tests {
    use super::*;

    const BALL: &str = include_str!("../../../goldens/vectors/ball.json");

    #[test]
    fn committed_ball_vectors_pass() {
        let report = verify(BALL).unwrap();
        assert!(report.contains("contact kind equal 11/11"), "{report}");
    }

    fn mutated(f: impl FnOnce(&mut Value)) -> String {
        let mut doc: Value = serde_json::from_str(BALL).unwrap();
        f(&mut doc["table"]);
        doc.to_string()
    }

    #[test]
    fn perturbed_position_fails_with_case_and_field() {
        // free-flight-default-spiral sweepEnd.x 0.13326189 -> 0.14.
        let bad = mutated(|t| t["steps"][1]["output"]["sweepEnd"]["xb"] = "3e0f5c29".into());
        let err = verify(&bad).unwrap_err();
        assert!(
            err.contains("over tolerance free-flight-default-spiral sweepEnd"),
            "{err}"
        );
    }

    #[test]
    fn contact_kind_mismatch_fails() {
        let bad = mutated(|t| t["steps"][3]["output"]["groundContact"] = false.into());
        let err = verify(&bad).unwrap_err();
        assert!(
            err.contains("contact-kind mismatch swept-ground-bounce"),
            "{err}"
        );
    }

    #[test]
    fn malformed_input_is_rejected() {
        assert!(verify("{}").is_err());
        let bad = mutated(|t| t["steps"][0]["input"]["ball"]["phase"] = "Flying".into());
        assert!(verify(&bad).unwrap_err().contains("unknown ball phase"));
    }
}
