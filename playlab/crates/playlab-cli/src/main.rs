// SPDX-License-Identifier: Apache-2.0
//! PlayLab developer CLI: checks playlab-core against the C# Tier-1 vectors (`goldens/vectors/`).
//!
//! - `rng-vectors <splitmix64.json>`: bit-exact SplitMix64 draws, unit intervals and final state.
//! - `numerics-vectors <numerics.json>`: bit-exact `Vec2`/`Vec3` ops that core implements; the
//!   rest are listed as skipped (D-047). Includes `Vector2.Clamp` and the quaternion and
//!   rotation-matrix rows.
//! - `libm-vectors <libm.json>`: informational ULP statistics of `num` (libm) vs .NET (D-047).
//! - `locomotion-vectors <locomotion.json>`: `locomotion::advance` vs C# `PlayerLocomotion.Advance`
//!   (branch sets, exact bits, max abs/ULP error per field; tolerances 1e-5 pose, 1e-9 heading).
//! - `ball-vectors <ball.json>`: `ball::step`/`predict_position` vs C# `FootballPhysics` (phase and
//!   contact kind, exact bits, max abs/ULP error per field; tolerances 1e-5 m, 1e-4 m/s).
//! - `quarterback-vectors`, `catching-vectors`, `possession-vectors` (P2-7): `quarterback::plan`,
//!   `catching::check`/`resolve` and `possession` vs C# with each case's math tape, bit-exact on
//!   every output, draw and branch.
//! - `draw-sites <trace.json.gz>`: maps every draw site name in a C# golden trace onto
//!   `rng::DrawSite`; fails on an unknown name (D-060).
//! - `replay-stages <manifest.v4.json | trace.json.gz> [--stage locomotion|ball|all]`: replays the
//!   locomotion and ball stages of v4 traces against their math tape, bit-exact (D-069, D-072).
//! - `validate-plays <dir>`: validates all schema-v1 plays and prints playable subset & diagnostics.
//! - `generate-schemas <out-dir>`: emits TypeScript (`<out-dir>/ts/`) and JSON Schemas (`<out-dir>/json/`).
//!
//! Exit codes: 0 OK, 1 mismatch or malformed file, 2 usage error.
#![forbid(unsafe_code)]

mod ball_cmd;
mod locomotion_cmd;
mod passing_cmd;
mod replay_cmd;
mod schema_cmd;

use playlab_core::math::LibmMath;
use playlab_core::num::{self, Quaternion, Vec2, Vec3};
use playlab_core::rng::{DrawSite, SplitMix64};
use serde_json::Value;
use std::collections::BTreeMap;
use std::io::Read;
use std::path::Path;
use std::process::ExitCode;

const USAGE: &str = "usage: playlab-cli <rng-vectors|numerics-vectors|libm-vectors|locomotion-vectors|ball-vectors|quarterback-vectors|catching-vectors|possession-vectors|draw-sites|validate-plays|generate-schemas> <path>
       playlab-cli replay-stages <manifest.v4.json|trace.json.gz> [--stage locomotion|ball|all]";

fn main() -> ExitCode {
    let args: Vec<String> = std::env::args().skip(1).collect();
    let (cmd, path, stages) = match args.as_slice() {
        [cmd, path] => (cmd, path, None),
        [cmd, path, flags @ ..] if cmd == "replay-stages" => match replay_cmd::stages(flags) {
            Some(stages) => (cmd, path, Some(stages)),
            None => {
                eprintln!("{USAGE}");
                return ExitCode::from(2);
            }
        },
        _ => {
            eprintln!("{USAGE}");
            return ExitCode::from(2);
        }
    };
    let result = match cmd.as_str() {
        "rng-vectors"
        | "numerics-vectors"
        | "libm-vectors"
        | "locomotion-vectors"
        | "ball-vectors"
        | "quarterback-vectors"
        | "catching-vectors"
        | "possession-vectors" => {
            let run: fn(&str) -> Result<String, String> = match cmd.as_str() {
                "rng-vectors" => verify_rng_vectors,
                "numerics-vectors" => verify_numerics_vectors,
                "libm-vectors" => libm_report,
                "locomotion-vectors" => locomotion_cmd::verify,
                "ball-vectors" => ball_cmd::verify,
                "quarterback-vectors" => passing_cmd::verify_quarterback,
                "catching-vectors" => passing_cmd::verify_catching,
                "possession-vectors" => passing_cmd::verify_possession,
                _ => unreachable!(),
            };
            std::fs::read_to_string(path)
                .map_err(|e| format!("read {path}: {e}"))
                .and_then(|text| run(&text))
        }
        "draw-sites" => read_trace(Path::new(path)).and_then(|text| draw_sites_report(&text)),
        "replay-stages" => replay_cmd::run(Path::new(path), stages.unwrap_or_default()),
        "validate-plays" => schema_cmd::validate_plays(Path::new(path)),
        "generate-schemas" => schema_cmd::generate_schemas(Path::new(path)),
        _ => {
            eprintln!("{USAGE}");
            return ExitCode::from(2);
        }
    };
    match result {
        Ok(report) => {
            println!("{cmd} OK: {report}");
            ExitCode::SUCCESS
        }
        Err(e) => {
            eprintln!("{cmd} FAILED: {e}");
            ExitCode::FAILURE
        }
    }
}

// ---------------------------------------------------------------------------------------------
// rng-vectors

/// Schema: `{ "cases": [ { "seed": U64, "draws": [U64...], "finalState": U64,
/// "unitIntervals": [F64...]?, "unitIntervalsBits": [HEX...]? } ] }`. U64 is a JSON integer, a
/// decimal string or a `0x` hex string. Every list is the sequence from a fresh `SplitMix64(seed)`;
/// `draws` is non-empty, the optional lists have the same length, and `finalState` is the state
/// after the draws.
fn verify_rng_vectors(text: &str) -> Result<String, String> {
    let doc: Value = serde_json::from_str(text).map_err(|e| format!("invalid JSON: {e}"))?;
    let cases = doc["cases"]
        .as_array()
        .filter(|c| !c.is_empty())
        .ok_or("missing or empty \"cases\" array")?;
    let (mut draws, mut units) = (0usize, 0usize);
    for (i, case) in cases.iter().enumerate() {
        let seed = parse_u64(&case["seed"]).map_err(|e| format!("case {i} seed: {e}"))?;
        let ctx = |k: &str, j: usize| format!("case {i} (seed {seed:#018x}) {k}[{j}]");

        let expected = case["draws"]
            .as_array()
            .filter(|d| !d.is_empty())
            .ok_or(format!("case {i}: missing or empty \"draws\""))?;
        let mut rng = SplitMix64::new(seed);
        for (j, want) in expected.iter().enumerate() {
            let want = parse_u64(want).map_err(|e| format!("{}: {e}", ctx("draws", j)))?;
            let got = rng.next_raw();
            if got != want {
                return Err(format!(
                    "{}: expected {want:#018x}, got {got:#018x}",
                    ctx("draws", j)
                ));
            }
        }
        draws += expected.len();

        let final_state = parse_u64(&case["finalState"])
            .map_err(|e| format!("case {i} (seed {seed:#018x}) finalState: {e}"))?;
        let derived = SplitMix64::state_after(seed, expected.len() as u64);
        if rng.state() != final_state || derived != final_state {
            return Err(format!(
                "case {i} (seed {seed:#018x}) finalState: expected {final_state:#018x}, \
                 got {:#018x} (state_after {derived:#018x})",
                rng.state()
            ));
        }

        for key in ["unitIntervals", "unitIntervalsBits"] {
            let Some(list) = case.get(key) else { continue };
            let list = list
                .as_array()
                .ok_or(format!("case {i}: \"{key}\" is not an array"))?;
            if list.len() != expected.len() {
                return Err(format!(
                    "case {i}: \"{key}\" has {} entries, \"draws\" has {}",
                    list.len(),
                    expected.len()
                ));
            }
            let mut rng = SplitMix64::new(seed);
            for (j, want) in list.iter().enumerate() {
                let want = if key == "unitIntervals" {
                    want.as_f64()
                        .map(f64::to_bits)
                        .ok_or("not a number".to_string())
                } else {
                    want.as_str()
                        .ok_or("not a string".to_string())
                        .and_then(parse_hex)
                }
                .map_err(|e| format!("{}: {e}", ctx(key, j)))?;
                let got = rng.next_unit_interval_raw().to_bits();
                if got != want {
                    return Err(format!(
                        "{}: expected bits {want:016x}, got {got:016x}",
                        ctx(key, j)
                    ));
                }
            }
            units += list.len();
        }
    }
    Ok(format!(
        "{} cases, {draws} draws, {units} unit intervals, final states match",
        cases.len()
    ))
}

fn parse_u64(v: &Value) -> Result<u64, String> {
    match v {
        Value::Number(n) => n.as_u64().ok_or(format!("{n} is not a u64")),
        Value::String(s) if s.starts_with("0x") || s.starts_with("0X") => parse_hex(s),
        Value::String(s) => s.parse().map_err(|e| format!("{s:?}: {e}")),
        _ => Err(format!("expected u64, got {v}")),
    }
}

fn parse_hex(s: &str) -> Result<u64, String> {
    let digits = s.trim_start_matches("0x").trim_start_matches("0X");
    u64::from_str_radix(digits, 16).map_err(|e| format!("{s:?}: {e}"))
}

/// Raw bits from the `<key>` hex field, which must have exactly `width` hex digits.
fn bits(v: &Value, key: &str, width: usize) -> Result<u64, String> {
    match v[key].as_str() {
        Some(s) if s.len() == width => parse_hex(s),
        _ => Err(format!(
            "\"{key}\": expected {width} hex digits, got {}",
            v[key]
        )),
    }
}

fn f32_at(v: &Value, key: &str) -> Result<f32, String> {
    bits(v, key, 8).map(|b| f32::from_bits(b as u32))
}

// ---------------------------------------------------------------------------------------------
// draw-sites

/// Reads a golden trace or manifest: gzip (by magic bytes) or plain UTF-8 JSON.
fn read_trace(path: &Path) -> Result<String, String> {
    let raw = std::fs::read(path).map_err(|e| format!("read {}: {e}", path.display()))?;
    if raw.starts_with(&[0x1f, 0x8b]) {
        let mut text = String::new();
        flate2::read::GzDecoder::new(raw.as_slice())
            .read_to_string(&mut text)
            .map_err(|e| format!("gunzip {}: {e}", path.display()))?;
        Ok(text)
    } else {
        String::from_utf8(raw).map_err(|e| format!("{}: {e}", path.display()))
    }
}

/// `draw-sites`: maps every `ticks[].draws[].site` of a golden trace onto [`DrawSite`] by name.
/// Fails on an unknown name, an actor outside i32 or a value outside u64.
fn draw_sites_report(text: &str) -> Result<String, String> {
    let doc: Value = serde_json::from_str(text).map_err(|e| format!("invalid JSON: {e}"))?;
    let ticks = doc["ticks"].as_array().ok_or("missing \"ticks\" array")?;
    let mut counts = [0usize; DrawSite::ALL.len()];
    let mut unknown: BTreeMap<&str, usize> = BTreeMap::new();
    for (t, tick) in ticks.iter().enumerate() {
        let draws = tick["draws"]
            .as_array()
            .ok_or(format!("ticks[{t}]: missing \"draws\" array"))?;
        for (d, draw) in draws.iter().enumerate() {
            let at = format!("ticks[{t}].draws[{d}]");
            let name = draw["site"]
                .as_str()
                .ok_or(format!("{at}: \"site\" is not a string"))?;
            draw["actor"]
                .as_i64()
                .and_then(|a| i32::try_from(a).ok())
                .ok_or(format!("{at}: \"actor\" is not an i32"))?;
            parse_u64(&draw["value"]).map_err(|e| format!("{at}: value: {e}"))?;
            match DrawSite::from_name(name) {
                Some(site) => counts[site as usize] += 1,
                None => *unknown.entry(name).or_default() += 1,
            }
        }
    }
    let total: usize = counts.iter().sum::<usize>() + unknown.values().sum::<usize>();
    let case = doc["case"]["id"].as_str().unwrap_or("?");
    let mut report = format!("{case}: {total} draws in {} ticks", ticks.len());
    for (&site, &n) in DrawSite::ALL.iter().zip(&counts).filter(|(_, n)| **n > 0) {
        report += &format!("\n  {:<24} = {:>2}  {n}", site.name(), site as u16);
    }
    if unknown.is_empty() {
        Ok(report)
    } else {
        Err(format!("unknown draw sites {unknown:?}\n{report}"))
    }
}

// ---------------------------------------------------------------------------------------------
// numerics-vectors

/// Per-case result fields that core implements; any other field is reported as skipped.
/// `clamp` is `Vec2` only: the sim never calls `Vector3.Clamp`.
const VEC_OPS: [&str; 7] = [
    "length",
    "lengthSquared",
    "dot",
    "distance",
    "normalize",
    "lerp",
    "clamp",
];

/// Table keys that carry inputs or metadata rather than op results, or are checked separately
/// (`quaternions`, `rotations`: see [`verify_quaternion_rows`]).
const NUMERICS_META: [&str; 6] = [
    "branches",
    "clampMinimum",
    "clampMaximum",
    "cases",
    "quaternions",
    "rotations",
];

/// Bit-exact check of `table.cases[*].vector2|vector3` against `num::Vec2`/`Vec3`, with `a` and
/// `b` as the operands, `t` the lerp weight and `table.clampMinimum`/`clampMaximum` the clamp
/// bounds (Vector2 uses the x/y components).
fn verify_numerics_vectors(text: &str) -> Result<String, String> {
    let doc: Value = serde_json::from_str(text).map_err(|e| format!("invalid JSON: {e}"))?;
    let table = doc["table"].as_object().ok_or("missing \"table\" object")?;
    let cases = table
        .get("cases")
        .and_then(Value::as_array)
        .filter(|c| !c.is_empty())
        .ok_or("missing or empty \"table.cases\"")?;
    let bound = |key: &str| -> Result<Vec2, String> {
        let v = &table.get(key).ok_or(format!("missing \"table.{key}\""))?;
        Ok(Vec2::new(f32_at(v, "xb")?, f32_at(v, "yb")?))
    };
    let (clamp_min, clamp_max) = (bound("clampMinimum")?, bound("clampMaximum")?);

    let mut tally: BTreeMap<String, (usize, usize)> = BTreeMap::new();
    let mut skipped: BTreeMap<String, usize> = BTreeMap::new();
    let mut failures = Vec::new();
    for (i, case) in cases.iter().enumerate() {
        let branch = case["branch"].as_str().unwrap_or("?");
        let err = |e: String| format!("case {i} ({branch}): {e}");
        let a = &case["a"];
        let b = &case["b"];
        let (ax, ay, az) = (f32_at(a, "xb"), f32_at(a, "yb"), f32_at(a, "zb"));
        let (bx, by, bz) = (f32_at(b, "xb"), f32_at(b, "yb"), f32_at(b, "zb"));
        let t = f32_at(case, "tb").map_err(err)?;
        let a3 = Vec3::new(ax.map_err(err)?, ay.map_err(err)?, az.map_err(err)?);
        let b3 = Vec3::new(bx.map_err(err)?, by.map_err(err)?, bz.map_err(err)?);
        let (a2, b2) = (Vec2::new(a3.x, a3.y), Vec2::new(b3.x, b3.y));

        for (dim, comps) in [
            ("vector2", &["x", "y"][..]),
            ("vector3", &["x", "y", "z"][..]),
        ] {
            let res = case[dim]
                .as_object()
                .ok_or_else(|| err(format!("missing \"{dim}\"")))?;
            let vec = |v: Vec3| [v.x, v.y, v.z];
            let c = a2.clamp(clamp_min, clamp_max);
            let c = [c.x, c.y, 0.0];
            let (n, l) = if dim == "vector2" {
                let (n, l) = (a2.normalize(), a2.lerp(b2, t));
                ([n.x, n.y, 0.0], [l.x, l.y, 0.0])
            } else {
                (vec(a3.normalize()), vec(a3.lerp(b3, t)))
            };
            let scalar = |op: &str| match (dim, op) {
                ("vector2", "length") => a2.length(),
                ("vector2", "lengthSquared") => a2.length_squared(),
                ("vector2", "dot") => a2.dot(b2),
                ("vector2", "distance") => a2.distance(b2),
                (_, "length") => a3.length(),
                (_, "lengthSquared") => a3.length_squared(),
                (_, "dot") => a3.dot(b3),
                _ => a3.distance(b3),
            };
            for key in res.keys().filter(|k| !k.ends_with('b')) {
                let op = format!("{}.{key}", if dim == "vector2" { "Vec2" } else { "Vec3" });
                if !VEC_OPS.contains(&key.as_str()) || (dim == "vector3" && key == "clamp") {
                    *skipped.entry(op).or_default() += 1;
                    continue;
                }
                let mut checks = Vec::new();
                match key.as_str() {
                    "normalize" | "lerp" | "clamp" => {
                        let got = match key.as_str() {
                            "normalize" => n,
                            "lerp" => l,
                            _ => c,
                        };
                        for (c, comp) in comps.iter().enumerate() {
                            let want = f32_at(&case[dim][key], &format!("{comp}b")).map_err(err)?;
                            checks.push((format!("{op}.{comp}"), want, got[c]));
                        }
                    }
                    _ => {
                        let want = f32_at(&case[dim], &format!("{key}b")).map_err(err)?;
                        checks.push((op.clone(), want, scalar(key)));
                    }
                }
                let entry = tally.entry(op).or_default();
                entry.1 += 1;
                let mut ok = true;
                for (name, want, got) in checks {
                    if want.to_bits() != got.to_bits() {
                        ok = false;
                        failures.push(format!(
                            "case {i} ({branch}) {name}: expected {:08x}, got {:08x}",
                            want.to_bits(),
                            got.to_bits()
                        ));
                    }
                }
                entry.0 += usize::from(ok);
            }
        }
    }
    verify_quaternion_rows(table, &mut tally, &mut failures)?;
    for (key, v) in table {
        if !NUMERICS_META.contains(&key.as_str()) {
            let n = v.as_array().map_or(1, Vec::len);
            *skipped.entry(key.clone()).or_default() += n;
        }
    }

    let mut report = format!("{} cases\n", cases.len());
    for (op, (pass, total)) in &tally {
        report += &format!("  {op:<20} {pass}/{total} bit-exact\n");
    }
    report += "  skipped (no core op):";
    for (op, n) in &skipped {
        report += &format!(" {op} ({n})");
    }
    if failures.is_empty() {
        Ok(report)
    } else {
        Err(format!(
            "{} mismatches\n{report}\n  {}",
            failures.len(),
            failures.join("\n  ")
        ))
    }
}

fn quat_at(v: &Value) -> Result<Quaternion, String> {
    Ok(Quaternion::new(
        f32_at(v, "xb")?,
        f32_at(v, "yb")?,
        f32_at(v, "zb")?,
        f32_at(v, "wb")?,
    ))
}

/// Bit-exact check of the `quaternions` rows (`CreateFromAxisAngle(axis, angle)`,
/// `Multiply(axisAngle, other)`, `Normalize(product)`) and the `rotations` rows
/// (`CreateFromRotationMatrix`). Each op takes the C# inputs from the file, so a mismatch is
/// attributed to that op alone.
fn verify_quaternion_rows(
    table: &serde_json::Map<String, Value>,
    tally: &mut BTreeMap<String, (usize, usize)>,
    failures: &mut Vec<String>,
) -> Result<(), String> {
    let rows = |key: &str| {
        table
            .get(key)
            .and_then(Value::as_array)
            .filter(|r| !r.is_empty())
            .ok_or(format!("missing or empty \"table.{key}\""))
    };
    let mut check = |op: &str, row: String, want: Quaternion, got: Quaternion| {
        let entry = tally.entry(op.to_string()).or_default();
        entry.1 += 1;
        let (w, g) = (
            [want.x, want.y, want.z, want.w],
            [got.x, got.y, got.z, got.w],
        );
        let mut ok = true;
        for ((c, w), g) in ["x", "y", "z", "w"].iter().zip(w).zip(g) {
            if w.to_bits() != g.to_bits() {
                ok = false;
                failures.push(format!(
                    "{row} {op}.{c}: expected {:08x}, got {:08x}",
                    w.to_bits(),
                    g.to_bits()
                ));
            }
        }
        entry.0 += usize::from(ok);
    };
    for (i, q) in rows("quaternions")?.iter().enumerate() {
        let err = |e: String| format!("quaternions[{i}]: {e}");
        let axis = Vec3::new(
            f32_at(&q["axis"], "xb").map_err(err)?,
            f32_at(&q["axis"], "yb").map_err(err)?,
            f32_at(&q["axis"], "zb").map_err(err)?,
        );
        let angle = f32_at(q, "angleb").map_err(err)?;
        let axis_angle = quat_at(&q["axisAngle"]).map_err(err)?;
        let other = quat_at(&q["other"]).map_err(err)?;
        let product = quat_at(&q["product"]).map_err(err)?;
        let row = format!("quaternions[{i}]");
        let got = Quaternion::from_axis_angle(&mut LibmMath, axis, angle);
        check(
            "Quaternion.createFromAxisAngle",
            row.clone(),
            axis_angle,
            got,
        );
        check(
            "Quaternion.multiply",
            row.clone(),
            product,
            axis_angle * other,
        );
        let normalized = quat_at(&q["normalized"]).map_err(err)?;
        check("Quaternion.normalize", row, normalized, product.normalize());
    }
    for (i, r) in rows("rotations")?.iter().enumerate() {
        let branch = r["branch"].as_str().unwrap_or("?");
        let err = |e: String| format!("rotations[{i}] ({branch}): {e}");
        let m = &r["matrix"];
        let mut matrix = [[0.0f32; 3]; 3];
        for (row, cells) in matrix.iter_mut().enumerate() {
            for (col, cell) in cells.iter_mut().enumerate() {
                *cell = f32_at(m, &format!("m{}{}b", row + 1, col + 1)).map_err(err)?;
            }
        }
        let want = quat_at(&r["output"]).map_err(err)?;
        check(
            "Quaternion.fromRotationMatrix",
            format!("rotations[{i}] ({branch})"),
            want,
            Quaternion::from_rotation_matrix(matrix),
        );
    }
    Ok(())
}

// ---------------------------------------------------------------------------------------------
// libm-vectors

type F32Fn = fn(&[f32]) -> f32;
type F64Fn = fn(&[f64]) -> f64;

/// `num` wrapper and arity for each .NET function name in `libm.json`.
fn libm_fn(name: &str) -> Option<(usize, F32Fn, F64Fn)> {
    Some(match name {
        "sin" => (1, |a| num::sinf(a[0]), |a| num::sin(a[0])),
        "cos" => (1, |a| num::cosf(a[0]), |a| num::cos(a[0])),
        "tan" => (1, |a| num::tanf(a[0]), |a| num::tan(a[0])),
        "acos" => (1, |a| num::acosf(a[0]), |a| num::acos(a[0])),
        "exp" => (1, |a| num::expf(a[0]), |a| num::exp(a[0])),
        "log" => (1, |a| num::logf(a[0]), |a| num::log(a[0])),
        "sqrt" => (1, |a| num::sqrtf(a[0]), |a| num::sqrt(a[0])),
        // .NET call order: Atan2(y = a, x = b), Pow(x = a, y = b).
        "atan2" => (2, |a| num::atan2f(a[0], a[1]), |a| num::atan2(a[0], a[1])),
        "pow" => (2, |a| num::powf(a[0], a[1]), |a| num::pow(a[0], a[1])),
        _ => return None,
    })
}

/// Distance in representable values between two non-NaN floats of the same width, given as raw
/// bits (`sign` is the sign-bit mask). -0 and +0 are 0 ULP apart.
fn ulp_distance(x: u64, y: u64, sign: u64) -> u64 {
    let ordered = |b: u64| {
        if b & sign != 0 {
            -((b & !sign) as i128)
        } else {
            b as i128
        }
    };
    (ordered(x) - ordered(y)).unsigned_abs() as u64
}

#[derive(Default)]
struct UlpStats {
    count: usize,
    exact: usize,
    nan_mismatch: usize,
    max: u64,
    sum: u128,
}

impl UlpStats {
    fn add(&mut self, want: u64, got: u64, is_nan: impl Fn(u64) -> bool, sign: u64) {
        self.count += 1;
        if want == got {
            self.exact += 1;
            return;
        }
        match (is_nan(want), is_nan(got)) {
            (true, true) => {}
            (false, false) => {
                let d = ulp_distance(want, got, sign);
                self.max = self.max.max(d);
                self.sum += u128::from(d);
            }
            _ => self.nan_mismatch += 1,
        }
    }

    fn line(&self, name: &str, width: &str) -> String {
        let mean = self.sum as f64 / self.count as f64;
        let mut s = format!(
            "  {name:<6} {width} count={:<4} exact={:<4} maxUlp={:<3} meanUlp={mean:.4}",
            self.count, self.exact, self.max
        );
        if self.nan_mismatch > 0 {
            s += &format!(" nanMismatch={}", self.nan_mismatch);
        }
        s
    }
}

/// Informational: per function and width, row count, bit-exact matches and the max/mean ULP
/// difference between `num` (libm) and the .NET result. Only a malformed file is an error.
fn libm_report(text: &str) -> Result<String, String> {
    let doc: Value = serde_json::from_str(text).map_err(|e| format!("invalid JSON: {e}"))?;
    let functions = doc["table"]["functions"]
        .as_array()
        .filter(|f| !f.is_empty())
        .ok_or("missing or empty \"table.functions\"")?;
    let mut lines = Vec::new();
    let mut skipped = Vec::new();
    for f in functions {
        let name = f["name"].as_str().ok_or("function without \"name\"")?;
        let Some((arity, f32fn, f64fn)) = libm_fn(name) else {
            skipped.push(name.to_string());
            continue;
        };
        for (width, digits) in [("f32", 8), ("f64", 16)] {
            let rows = f[width]
                .as_array()
                .filter(|r| !r.is_empty())
                .ok_or(format!("{name}: missing or empty \"{width}\""))?;
            let mut stats = UlpStats::default();
            for (j, row) in rows.iter().enumerate() {
                let field = |key: &str| {
                    bits(row, key, digits).map_err(|e| format!("{name} {width}[{j}]: {e}"))
                };
                let args = [field("ab")?, if arity == 2 { field("bb")? } else { 0 }];
                let want = field("resultb")?;
                if digits == 8 {
                    let args = args.map(|b| f32::from_bits(b as u32));
                    let got = u64::from(f32fn(&args[..arity]).to_bits());
                    stats.add(want, got, |b| f32::from_bits(b as u32).is_nan(), 1 << 31);
                } else {
                    let got = f64fn(&args.map(f64::from_bits)[..arity]).to_bits();
                    stats.add(want, got, |b| f64::from_bits(b).is_nan(), 1 << 63);
                }
            }
            lines.push(stats.line(name, width));
        }
    }
    let mut report = format!(
        "{} functions (informational, D-047)\n{}",
        functions.len(),
        lines.join("\n")
    );
    if !skipped.is_empty() {
        report += &format!("\n  skipped (no num wrapper): {}", skipped.join(", "));
    }
    Ok(report)
}

#[cfg(test)]
mod tests {
    use super::*;

    const SPLITMIX: &str = include_str!("../../../goldens/vectors/splitmix64.json");
    const NUMERICS: &str = include_str!("../../../goldens/vectors/numerics.json");
    const LIBM: &str = include_str!("../../../goldens/vectors/libm.json");

    // Values computed independently (Node BigInt reimplementation of SplitMix64).
    const FIXTURE: &str = r#"{
      "algorithm": "splitmix64-v1",
      "cases": [
        { "seed": 0,
          "draws": ["0xE220A8397B1DCDAF", "0x6E789E6AA1B965F4", "0x06C45D188009454F"],
          "finalState": "15755400384260043839",
          "unitIntervals": [0.8833108082136426, 0.43152799704850997, 0.026433771592597743],
          "unitIntervalsBits": ["3fec4415072f63b9", "3fdb9e279aa86e58", "3f9b117462002500"] },
        { "seed": "18446744073709551615",
          "draws": [16490336266968443936, "0xE99FF867DBF682C9", "0x382FF84CB27281E9"],
          "finalState": 15755400384260043838,
          "unitIntervals": [0.8939429202831845, 0.9125972035944532, 0.21948196289526756] }
      ]
    }"#;

    #[test]
    fn accepts_matching_fixture() {
        assert_eq!(
            verify_rng_vectors(FIXTURE).unwrap(),
            "2 cases, 6 draws, 9 unit intervals, final states match"
        );
    }

    #[test]
    fn rejects_wrong_draw() {
        let bad = FIXTURE.replace("0x6E789E6AA1B965F4", "0x6E789E6AA1B965F5");
        assert!(verify_rng_vectors(&bad).unwrap_err().contains("draws[1]"));
    }

    #[test]
    fn rejects_wrong_unit_interval_bits_and_malformed_input() {
        let bad = FIXTURE.replace("3fec4415072f63b9", "3fec4415072f63ba");
        assert!(
            verify_rng_vectors(&bad)
                .unwrap_err()
                .contains("unitIntervalsBits[0]")
        );
        let bad = FIXTURE.replace("0.8939429202831845", "0.8939429202831846");
        assert!(
            verify_rng_vectors(&bad)
                .unwrap_err()
                .contains("unitIntervals[0]")
        );
        assert!(verify_rng_vectors("{}").is_err());
        assert!(verify_rng_vectors(r#"{"cases":[{"seed":-1,"draws":[]}]}"#).is_err());
    }

    #[test]
    fn rejects_empty_draws_bad_final_state_and_length_mismatch() {
        let empty = r#"{"cases":[{"seed":0,"draws":[],"finalState":0}]}"#;
        assert!(
            verify_rng_vectors(empty)
                .unwrap_err()
                .contains("empty \"draws\"")
        );
        let bad = FIXTURE.replace("15755400384260043839", "15755400384260043840");
        assert!(verify_rng_vectors(&bad).unwrap_err().contains("finalState"));
        let missing = FIXTURE.replace("\"finalState\": 15755400384260043838,", "");
        assert!(
            verify_rng_vectors(&missing)
                .unwrap_err()
                .contains("finalState")
        );
        let short = FIXTURE.replace(", 0.21948196289526756", "");
        assert!(
            verify_rng_vectors(&short)
                .unwrap_err()
                .contains("\"unitIntervals\" has 2 entries")
        );
    }

    #[test]
    fn committed_splitmix_vectors_pass() {
        verify_rng_vectors(SPLITMIX).unwrap();
    }

    #[test]
    fn committed_numerics_vectors_are_bit_exact() {
        let report = verify_numerics_vectors(NUMERICS).unwrap();
        assert!(report.contains("Vec3.lerp            87/87"), "{report}");
        assert!(report.contains("Vec2.clamp           87/87"), "{report}");
        assert!(!report.contains("Vec2.clamp ("), "{report}");
        assert!(report.contains("Vec3.clamp (87)"), "{report}");
        for (op, n) in [
            ("Quaternion.createFromAxisAngle", 6),
            ("Quaternion.multiply", 6),
            ("Quaternion.normalize", 6),
            ("Quaternion.fromRotationMatrix", 5),
        ] {
            let line = format!("{op:<20} {n}/{n} bit-exact");
            assert!(report.contains(&line), "{report}");
        }
        assert!(!report.contains("quaternions ("), "{report}");
    }

    #[test]
    fn quaternion_mismatch_names_row_and_component() {
        // quaternions[2] (UnitY, pi) axisAngle.w is b33bbd2e; flip its last bit.
        let bad = NUMERICS.replacen("\"wb\": \"b33bbd2e\"", "\"wb\": \"b33bbd2f\"", 1);
        assert_ne!(bad, NUMERICS);
        let err = verify_numerics_vectors(&bad).unwrap_err();
        assert!(
            err.contains("quaternions[2] Quaternion.createFromAxisAngle.w"),
            "{err}"
        );
    }

    #[test]
    fn numerics_mismatch_names_case_and_component() {
        // First case (zero-norm) Vector3 distance is 406f7751; flip its last bit.
        let bad = NUMERICS.replacen(
            "\"distanceb\": \"406f7751\"",
            "\"distanceb\": \"406f7750\"",
            1,
        );
        assert_ne!(bad, NUMERICS);
        let err = verify_numerics_vectors(&bad).unwrap_err();
        assert!(err.contains("case 0 (zero-norm) Vec3.distance"), "{err}");
        assert!(verify_numerics_vectors(r#"{"table":{"cases":[]}}"#).is_err());
    }

    #[test]
    fn libm_report_covers_every_function_and_rejects_malformed() {
        let report = libm_report(LIBM).unwrap();
        for name in [
            "sin", "cos", "atan2", "tan", "acos", "exp", "pow", "log", "sqrt",
        ] {
            assert!(
                report.contains(&format!("  {name:<6} f32 count=200")),
                "{report}"
            );
            assert!(
                report.contains(&format!("  {name:<6} f64 count=200")),
                "{report}"
            );
        }
        let bad = LIBM.replacen("\"resultb\": \"80000000\"", "\"resultb\": \"800\"", 1);
        assert!(libm_report(&bad).unwrap_err().contains("resultb"));
    }

    #[test]
    fn draw_sites_map_known_names_and_reject_unknown() {
        let trace = r#"{"case":{"id":"t"},"ticks":[{"draws":[]},{"draws":[
            {"site":"QbDispersionYaw","actor":10,"value":18446744073709551615,"file":"f","line":1},
            {"site":"FumbleRecovery","actor":-1,"value":0,"file":"f","line":2}]}]}"#;
        let report = draw_sites_report(trace).unwrap();
        assert!(report.starts_with("t: 2 draws in 2 ticks"), "{report}");
        assert!(
            report.contains("QbDispersionYaw          =  0  1"),
            "{report}"
        );
        assert!(
            report.contains("FumbleRecovery           = 10  1"),
            "{report}"
        );
        let bad = trace.replace("FumbleRecovery", "Detcheck");
        assert!(
            draw_sites_report(&bad)
                .unwrap_err()
                .contains("\"Detcheck\": 1")
        );
        let bad = trace.replace("\"actor\":-1", "\"actor\":4294967296");
        assert!(draw_sites_report(&bad).unwrap_err().contains("actor"));
        assert!(draw_sites_report(r#"{"ticks":[{}]}"#).is_err());
    }

    /// `rng::DrawSite` lists the C# `DrawSite` members in declaration order, so names and
    /// (implicit, 0-based) discriminants agree one-to-one.
    #[test]
    fn draw_site_enum_matches_csharp_source() {
        let path = concat!(
            env!("CARGO_MANIFEST_DIR"),
            "/../../../src/OpenGridiron.Simulation/Kernel/SplitMix64.cs"
        );
        let source = std::fs::read_to_string(path).unwrap();
        let body = source.split("internal enum DrawSite").nth(1).unwrap();
        let body = &body[body.find('{').unwrap() + 1..body.find('}').unwrap()];
        let csharp: Vec<&str> = body
            .split(',')
            .map(str::trim)
            .filter(|n| !n.is_empty())
            .collect();
        assert!(csharp.iter().all(|n| n.chars().all(char::is_alphanumeric)));
        let rust: Vec<&str> = DrawSite::ALL.iter().map(|s| s.name()).collect();
        assert_eq!(rust, csharp);
    }

    #[test]
    fn ulp_distance_crosses_zero_and_counts_neighbours() {
        let s = 1 << 31;
        assert_eq!(ulp_distance(0x8000_0000, 0, s), 0);
        assert_eq!(ulp_distance(0x8000_0001, 0x0000_0001, s), 2);
        assert_eq!(ulp_distance(0x3f80_0000, 0x3f80_0002, s), 2);
    }
}
