// SPDX-License-Identifier: Apache-2.0
//! P2-7 Tier-1 checks, replayed with `TapeMath` over each case's C# math tape (D-069):
//! - `quarterback-vectors <quarterback.json>`: `quarterback::plan` vs `Quarterback.Plan`.
//! - `catching-vectors <catching.json>`: `catching::check` + `resolve` vs `Catching.Check/Resolve`,
//!   plus `Resolve`-only cases.
//! - `possession-vectors <possession.json>`: every `possession` entry point vs `Possession`,
//!   including the C# argument rejections (Rust must return `Err`).
//!
//! Every output field, every draw `(site, actor, value)` and the final RNG state must be bit-exact,
//! and each case's tape must be consumed exactly with no divergence. The report counts bit-exact
//! cases per C# branch label. Any difference fails.

use super::ball_cmd::{phase, properties, snapshot, vec3};
use super::locomotion_cmd::{physical, vec2};
use super::replay_cmd::tape_entry;
use super::{bits, f32_at, parse_u64};
use playlab_core::ball::BallSnapshot;
use playlab_core::catching::{self, CatchAttributes, CatchKind, CatchOpportunity, CatchReason};
use playlab_core::math::{TapeEntry, TapeMath};
use playlab_core::num::Vec3;
use playlab_core::possession::{self, PlayerSnapshot, SnapStyle};
use playlab_core::quarterback::{self, PassStyle, QuarterbackAttributes, ThrowRequest};
use playlab_core::rng::{DrawSite, SplitMix64};
use serde_json::Value;
use std::collections::BTreeMap;
use std::fmt::Write;

type Draw = (DrawSite, i32, u64);
type Field = (&'static str, u64, u64);

#[derive(Default)]
struct Tally {
    cases: usize,
    exact: usize,
    fields: BTreeMap<&'static str, [usize; 2]>,
    draws: [usize; 2],
    tape: [usize; 2],
    branches: BTreeMap<String, [usize; 2]>,
    failures: Vec<String>,
}

impl Tally {
    /// Scores one replayed case. `draws` is `(C#, Rust)`.
    fn case(
        &mut self,
        id: &str,
        branches: &[String],
        fields: &[Field],
        draws: (&[Draw], &[Draw]),
        tape: &TapeMath,
        tape_len: usize,
    ) {
        let mut issues = Vec::new();
        for &(name, want, got) in fields {
            let f = self.fields.entry(name).or_default();
            f[1] += 1;
            if want == got {
                f[0] += 1;
            } else {
                issues.push(format!("{name}: C# {want:#x} vs Rust {got:#x}"));
            }
        }
        let (want, got) = draws;
        let same = want.iter().zip(got).filter(|(w, g)| w == g).count();
        self.draws[0] += same;
        self.draws[1] += want.len();
        if same != want.len() || want.len() != got.len() {
            let first = (0..want.len().max(got.len()))
                .find(|&i| want.get(i) != got.get(i))
                .unwrap_or(0);
            issues.push(format!(
                "draw {first}: C# {:?} vs Rust {:?} ({} vs {} draws)",
                want.get(first),
                got.get(first),
                want.len(),
                got.len()
            ));
        }
        self.tape[0] += tape.cursor().min(tape_len);
        self.tape[1] += tape_len;
        if let Some(d) = tape.divergence() {
            issues.push(format!(
                "tape[{}]: expected {:?}, actual {:?}",
                d.index, d.expected, d.actual
            ));
        } else if tape.cursor() != tape_len {
            issues.push(format!("tape consumed {}/{tape_len}", tape.cursor()));
        }

        self.cases += 1;
        let exact = issues.is_empty();
        self.exact += usize::from(exact);
        for b in branches {
            let entry = self.branches.entry(b.clone()).or_default();
            entry[0] += usize::from(exact);
            entry[1] += 1;
        }
        if let Some(first) = issues.first() {
            self.failures.push(format!("{id}: {first}"));
        }
    }

    fn report(self, extra: &str) -> Result<String, String> {
        let mut r = format!("cases bit-exact {}/{}{extra}\n", self.exact, self.cases);
        let fields: Vec<String> = self
            .fields
            .iter()
            .map(|(n, [e, t])| format!("{n} {e}/{t}"))
            .collect();
        let _ = writeln!(r, "  fields: {}", fields.join(", "));
        let _ = writeln!(
            r,
            "  draws (site, actor, value) {}/{}; tape {}/{} consumed",
            self.draws[0], self.draws[1], self.tape[0], self.tape[1]
        );
        let branches: Vec<String> = self
            .branches
            .iter()
            .map(|(n, [e, t])| format!("{n} {e}/{t}"))
            .collect();
        let _ = writeln!(r, "  branches: {}", branches.join(", "));
        if self.failures.is_empty() && self.cases > 0 {
            return Ok(r.trim_end().to_string());
        }
        for f in self.failures.iter().take(20) {
            let _ = writeln!(r, "  FAIL {f}");
        }
        Err(r.trim_end().to_string())
    }
}

fn table(text: &str) -> Result<Value, String> {
    let mut doc: Value = serde_json::from_str(text).map_err(|e| format!("invalid JSON: {e}"))?;
    doc.get_mut("table")
        .map(Value::take)
        .ok_or("missing \"table\" object".into())
}

fn array<'a>(v: &'a Value, key: &str) -> Result<&'a Vec<Value>, String> {
    v[key]
        .as_array()
        .filter(|a| !a.is_empty())
        .ok_or(format!("missing or empty \"{key}\" array"))
}

fn tape(v: &Value) -> Result<Vec<TapeEntry>, String> {
    v.as_array()
        .ok_or("missing \"math\" array")?
        .iter()
        .enumerate()
        .map(|(i, row)| {
            tape_entry(row)
                .map(|(_, e)| e)
                .map_err(|e| format!("math[{i}]: {e}"))
        })
        .collect()
}

fn draws(v: &Value) -> Result<Vec<Draw>, String> {
    v.as_array()
        .ok_or("missing \"draws\" array")?
        .iter()
        .map(|d| {
            let site = d["site"]
                .as_str()
                .and_then(DrawSite::from_name)
                .ok_or(format!("unknown draw site {}", d["site"]))?;
            let actor = d["actor"]
                .as_i64()
                .and_then(|a| i32::try_from(a).ok())
                .ok_or(format!("bad actor {}", d["actor"]))?;
            Ok((site, actor, bits(d, "value", 16)?))
        })
        .collect()
}

fn labels(v: &Value) -> Vec<String> {
    match v {
        Value::Array(a) => a
            .iter()
            .filter_map(|b| b.as_str().map(String::from))
            .collect(),
        Value::String(s) => vec![s.clone()],
        _ => Vec::new(),
    }
}

fn flag(v: &Value, key: &str) -> Result<bool, String> {
    v[key]
        .as_bool()
        .ok_or(format!("\"{key}\": expected bool, got {}", v[key]))
}

fn player(v: &Value) -> Result<PlayerSnapshot, String> {
    Ok(PlayerSnapshot {
        player_id: super::ball_cmd::id(&v["playerId"])?,
        position: vec3(&v["positionMeters"])?,
        velocity: vec3(&v["velocityMetersPerSecond"])?,
        heading: bits(v, "headingRadiansb", 16).map(f64::from_bits)?,
    })
}

fn b32(x: f32) -> u64 {
    u64::from(x.to_bits())
}

fn v3(prefix: [&'static str; 3], want: Vec3, got: Vec3) -> [Field; 3] {
    [
        (prefix[0], b32(want.x), b32(got.x)),
        (prefix[1], b32(want.y), b32(got.y)),
        (prefix[2], b32(want.z), b32(got.z)),
    ]
}

// ---------------------------------------------------------------------------------------------
// quarterback-vectors

pub(super) fn style(v: &Value) -> Result<PassStyle, String> {
    match v.as_str() {
        Some("Touch") => Ok(PassStyle::Touch),
        Some("Bullet") => Ok(PassStyle::Bullet),
        Some("Lob") => Ok(PassStyle::Lob),
        _ => Err(format!("unknown pass style {v}")),
    }
}

pub(super) fn qb_skill(v: &Value) -> Result<QuarterbackAttributes, String> {
    let f = |k: &str| f32_at(v, &format!("{k}b"));
    Ok(QuarterbackAttributes {
        maximum_throw_meters_per_second: f("maximumThrowMetersPerSecond")?,
        accuracy: f("accuracy")?,
        release_speed: f("releaseSpeed")?,
        footwork: f("footwork")?,
        mechanics: f("mechanics")?,
        moving_accuracy: f("movingAccuracy")?,
        moving_strength: f("movingStrength")?,
        orientation_sensitivity: f("orientationSensitivity")?,
        anticipation: f("anticipation")?,
    })
}

pub fn verify_quarterback(text: &str) -> Result<String, String> {
    let t = table(text)?;
    let half_extents = vec2(&t["halfExtents"]).map_err(|e| format!("halfExtents: {e}"))?;
    let dt = f32_at(&t, "dtb")?;
    let props = playlab_core::ball::FootballProperties::REFERENCE;
    let mut tally = Tally::default();
    for (i, case) in array(&t, "cases")?.iter().enumerate() {
        let id = case["id"].as_str().unwrap_or("?");
        let ctx = |e: String| format!("case {i} ({id}): {e}");
        let input = &case["input"];
        let receiver = match &input["receiver"] {
            Value::Null => None,
            r => Some(player(r).map_err(ctx)?),
        };
        let request = ThrowRequest {
            origin: vec3(&input["origin"]).map_err(ctx)?,
            target: vec3(&input["target"]).map_err(ctx)?,
            placement: vec2(&input["placement"]).map_err(ctx)?,
            style: style(&input["style"]).map_err(ctx)?,
            velocity_preference: f32_at(input, "velocityPreferenceb").map_err(ctx)?,
            pressure_factor: f32_at(input, "pressureFactorb").map_err(ctx)?,
            full_field_dispersion_scale: f32_at(input, "fullFieldDispersionScaleb").map_err(ctx)?,
        };
        let entries = tape(&case["math"]).map_err(ctx)?;
        let want_draws = draws(&case["draws"]).map_err(ctx)?;
        let mut rng = SplitMix64::new(parse_u64(&input["seed"]).map_err(ctx)?);
        let mut math = TapeMath::new(&entries);
        let mut got_draws = Vec::new();
        let mut record = |s, a, v| got_draws.push((s, a, v));
        let got = quarterback::plan(
            &mut math,
            &player(&input["quarterback"]).map_err(ctx)?,
            receiver.as_ref(),
            &request,
            &qb_skill(&input["skill"]).map_err(ctx)?,
            &props,
            half_extents,
            dt,
            &mut rng,
            Some(&mut record),
        )
        .map_err(|e| ctx(format!("plan rejected the input: {e:?}")))?;
        let out = &case["output"];
        let mut fields = Vec::new();
        fields.extend(v3(
            ["aim.x", "aim.y", "aim.z"],
            vec3(&out["aim"]).map_err(ctx)?,
            got.aim,
        ));
        fields.extend(v3(
            ["velocity.x", "velocity.y", "velocity.z"],
            vec3(&out["velocity"]).map_err(ctx)?,
            got.velocity,
        ));
        fields.extend(v3(
            ["landing.x", "landing.y", "landing.z"],
            vec3(&out["landing"]).map_err(ctx)?,
            got.landing,
        ));
        fields.push((
            "reachable",
            u64::from(flag(out, "reachable").map_err(ctx)?),
            u64::from(got.reachable),
        ));
        fields.push((
            "finalState",
            parse_u64(&case["finalState"]).map_err(ctx)?,
            rng.state(),
        ));
        tally.case(
            id,
            &labels(&case["branches"]),
            &fields,
            (&want_draws, &got_draws),
            &math,
            entries.len(),
        );
    }
    tally.report("")
}

// ---------------------------------------------------------------------------------------------
// catching-vectors

fn catch_skill(v: &Value) -> Result<CatchAttributes, String> {
    Ok(CatchAttributes {
        hands: f32_at(v, "handsb")?,
        reach_meters: f32_at(v, "reachMetersb")?,
        tracking: f32_at(v, "trackingb")?,
    })
}

fn kind(v: &Value) -> Result<CatchKind, String> {
    use CatchKind::*;
    Ok(match v.as_str() {
        Some("None") => None,
        Some("Standing") => Standing,
        Some("Running") => Running,
        Some("OverShoulder") => OverShoulder,
        Some("High") => High,
        Some("Low") => Low,
        _ => return Err(format!("unknown catch kind {v}")),
    })
}

fn reason(v: &Value) -> Result<CatchReason, String> {
    use CatchReason::*;
    Ok(match v.as_str() {
        Some("None") => None,
        Some("OutsideReach") => OutsideReach,
        Some("BelowReach") => BelowReach,
        Some("AboveReach") => AboveReach,
        Some("TooFast") => TooFast,
        Some("PoorAlignment") => PoorAlignment,
        Some("SkillError") => SkillError,
        Some("NoOpportunity") => NoOpportunity,
        Some("Underthrown") => Underthrown,
        Some("Overthrown") => Overthrown,
        _ => return Err(format!("unknown catch reason {v}")),
    })
}

fn opportunity(v: &Value) -> Result<CatchOpportunity, String> {
    Ok(CatchOpportunity {
        eligible: flag(v, "eligible")?,
        fraction: f32_at(v, "fractionb")?,
        quality: f32_at(v, "qualityb")?,
        kind: kind(&v["kind"])?,
        reason: reason(&v["reason"])?,
        distance: f32_at(v, "distanceb")?,
    })
}

pub fn verify_catching(text: &str) -> Result<String, String> {
    let t = table(text)?;
    let mut tally = Tally::default();
    for (i, case) in array(&t, "cases")?.iter().enumerate() {
        let id = case["id"].as_str().unwrap_or("?");
        let ctx = |e: String| format!("case {i} ({id}): {e}");
        let input = &case["input"];
        let skill = catch_skill(&input["skill"]).map_err(ctx)?;
        let current = player(&input["current"]).map_err(ctx)?;
        let entries = tape(&case["math"]).map_err(ctx)?;
        let want_draws = draws(&case["draws"]).map_err(ctx)?;
        let mut rng = SplitMix64::new(parse_u64(&input["seed"]).map_err(ctx)?);
        let mut math = TapeMath::new(&entries);
        let mut got_draws = Vec::new();
        let mut record = |s, a, v| got_draws.push((s, a, v));
        let got = catching::check(
            &mut math,
            vec3(&input["from"]).map_err(ctx)?,
            vec3(&input["to"]).map_err(ctx)?,
            vec3(&input["ballVelocity"]).map_err(ctx)?,
            &player(&input["previous"]).map_err(ctx)?,
            &current,
            &physical(&input["physical"]).map_err(ctx)?,
            &skill,
        );
        let caught = catching::resolve(
            &mut math,
            &got,
            &skill,
            &mut rng,
            current.player_id,
            Some(&mut record),
        );
        let want = opportunity(&case["output"]).map_err(ctx)?;
        let fields = [
            (
                "eligible",
                u64::from(want.eligible),
                u64::from(got.eligible),
            ),
            ("fraction", b32(want.fraction), b32(got.fraction)),
            ("quality", b32(want.quality), b32(got.quality)),
            ("kind", want.kind as u64, got.kind as u64),
            ("reason", want.reason as u64, got.reason as u64),
            ("distance", b32(want.distance), b32(got.distance)),
            (
                "caught",
                u64::from(flag(case, "caught").map_err(ctx)?),
                u64::from(caught),
            ),
            (
                "finalState",
                parse_u64(&case["finalState"]).map_err(ctx)?,
                rng.state(),
            ),
        ];
        tally.case(
            id,
            &labels(&case["branches"]),
            &fields,
            (&want_draws, &got_draws),
            &math,
            entries.len(),
        );
    }

    let resolves = array(&t, "resolves")?;
    for (i, case) in resolves.iter().enumerate() {
        let id = case["id"].as_str().unwrap_or("?");
        let ctx = |e: String| format!("resolve {i} ({id}): {e}");
        let input = &case["input"];
        let entries = tape(&case["math"]).map_err(ctx)?;
        let want_draws = draws(&case["draws"]).map_err(ctx)?;
        let actor = input["actor"]
            .as_i64()
            .and_then(|a| i32::try_from(a).ok())
            .ok_or(ctx(format!("bad actor {}", input["actor"])))?;
        let mut rng = SplitMix64::new(parse_u64(&input["seed"]).map_err(ctx)?);
        let mut math = TapeMath::new(&entries);
        let mut got_draws = Vec::new();
        let mut record = |s, a, v| got_draws.push((s, a, v));
        let caught = catching::resolve(
            &mut math,
            &opportunity(&input["opportunity"]).map_err(ctx)?,
            &catch_skill(&input["skill"]).map_err(ctx)?,
            &mut rng,
            actor,
            Some(&mut record),
        );
        let fields = [
            (
                "caught",
                u64::from(flag(case, "caught").map_err(ctx)?),
                u64::from(caught),
            ),
            (
                "finalState",
                parse_u64(&case["finalState"]).map_err(ctx)?,
                rng.state(),
            ),
        ];
        tally.case(
            id,
            &[format!("resolve-only:{id}")],
            &fields,
            (&want_draws, &got_draws),
            &math,
            entries.len(),
        );
    }
    tally.report(&format!(" (including {} resolve-only)", resolves.len()))
}

// ---------------------------------------------------------------------------------------------
// possession-vectors

fn ball_fields(want: &BallSnapshot, got: &BallSnapshot) -> Vec<Field> {
    let owner = |b: &BallSnapshot| b.owner.map_or(u64::MAX, |o| o as u64);
    let (wq, gq) = (want.orientation, got.orientation);
    let mut f = vec![
        ("ball.id", want.id as u64, got.id as u64),
        ("ball.phase", want.phase as u64, got.phase as u64),
        ("ball.owner", owner(want), owner(got)),
    ];
    f.extend(v3(
        ["ball.position.x", "ball.position.y", "ball.position.z"],
        want.position,
        got.position,
    ));
    f.extend(v3(
        ["ball.velocity.x", "ball.velocity.y", "ball.velocity.z"],
        want.velocity,
        got.velocity,
    ));
    f.extend([
        ("ball.orientation.x", b32(wq.x), b32(gq.x)),
        ("ball.orientation.y", b32(wq.y), b32(gq.y)),
        ("ball.orientation.z", b32(wq.z), b32(gq.z)),
        ("ball.orientation.w", b32(wq.w), b32(gq.w)),
    ]);
    f.extend(v3(
        ["ball.spin.x", "ball.spin.y", "ball.spin.z"],
        want.angular_velocity,
        got.angular_velocity,
    ));
    f
}

/// Rust result of one possession operation: a vector, a ball or a tick count, or a rejection.
enum Got {
    Vector(Vec3),
    Ball(BallSnapshot),
    Ticks(i32),
    Rejected,
}

fn run_possession(math: &mut TapeMath, op: &str, input: &Value) -> Result<Got, String> {
    let height = || f32_at(input, "heightMetersb");
    let p = || player(&input["player"]);
    let ball = || snapshot(&input["ball"]);
    let got = match op {
        "hand" => possession::hand(math, &p()?, height()?).map(Got::Vector),
        "ready" => possession::ready(&p()?, &properties(&input["properties"])?).map(Got::Ball),
        "attach" => possession::attach(math, ball()?, &p()?, height()?, phase(&input["phase"])?)
            .map(Got::Ball),
        "beginSnap" => possession::begin_snap(
            math,
            ball()?,
            &p()?,
            height()?,
            f32_at(input, "durationSecondsb")?,
        )
        .map(Got::Ball),
        "stepSnap" => possession::step_snap(
            math,
            ball()?,
            &p()?,
            height()?,
            flag(input, "receptionTick")?,
            f32_at(input, "dtb")?,
        )
        .map(Got::Ball),
        "release" => possession::release(
            math,
            ball()?,
            &p()?,
            height()?,
            vec3(&input["velocity"])?,
            vec3(&input["angularVelocity"])?,
        )
        .map(Got::Ball),
        "snapTicks" => {
            let style = match input["style"].as_str() {
                Some("Shotgun") => SnapStyle::Shotgun,
                Some("UnderCenter") => SnapStyle::UnderCenter,
                _ => return Err(format!("unknown snap style {}", input["style"])),
            };
            let rate = input["tickRateHz"]
                .as_i64()
                .and_then(|r| i32::try_from(r).ok())
                .ok_or(format!("bad tickRateHz {}", input["tickRateHz"]))?;
            possession::snap_ticks(style, rate).map(Got::Ticks)
        }
        _ => return Err(format!("unknown operation {op:?}")),
    };
    Ok(got.unwrap_or(Got::Rejected))
}

pub fn verify_possession(text: &str) -> Result<String, String> {
    let t = table(text)?;
    let mut tally = Tally::default();
    for (i, case) in array(&t, "cases")?.iter().enumerate() {
        let op = case["operation"].as_str().unwrap_or("?");
        let branch = labels(&case["branch"]);
        let id = format!("{i}:{op}");
        let ctx = |e: String| format!("case {id}: {e}");
        let entries = tape(&case["math"]).map_err(ctx)?;
        let mut math = TapeMath::new(&entries);
        let got = run_possession(&mut math, op, &case["input"]).map_err(ctx)?;
        let out = &case["output"];
        let want_error = !case["error"].is_null();
        let mut fields = vec![(
            "rejected",
            u64::from(want_error),
            u64::from(matches!(got, Got::Rejected)),
        )];
        match (&got, want_error) {
            (Got::Vector(v), false) => fields.extend(v3(
                ["hand.x", "hand.y", "hand.z"],
                vec3(out).map_err(ctx)?,
                *v,
            )),
            (Got::Ball(b), false) => fields.extend(ball_fields(&snapshot(out).map_err(ctx)?, b)),
            (Got::Ticks(n), false) => fields.push((
                "ticks",
                out.as_i64().ok_or(ctx(format!("bad ticks {out}")))? as u64,
                *n as u64,
            )),
            _ => {}
        }
        tally.case(&id, &branch, &fields, (&[], &[]), &math, entries.len());
    }
    tally.report("")
}

#[cfg(test)]
mod tests {
    use super::*;

    const QB: &str = include_str!("../../../goldens/vectors/quarterback.json");
    const CATCHING: &str = include_str!("../../../goldens/vectors/catching.json");
    const POSSESSION: &str = include_str!("../../../goldens/vectors/possession.json");

    fn mutated(text: &str, f: impl FnOnce(&mut Value)) -> String {
        let mut doc: Value = serde_json::from_str(text).unwrap();
        f(&mut doc["table"]);
        doc.to_string()
    }

    #[test]
    fn committed_vectors_are_bit_exact() {
        let qb = verify_quarterback(QB).unwrap();
        assert!(qb.contains("cases bit-exact 150/150"), "{qb}");
        let c = verify_catching(CATCHING).unwrap();
        assert!(c.contains("cases bit-exact 206/206"), "{c}");
        let p = verify_possession(POSSESSION).unwrap();
        assert!(p.contains("cases bit-exact 51/51"), "{p}");
    }

    #[test]
    fn perturbed_output_draw_and_tape_fail() {
        let bad = mutated(QB, |t| {
            t["cases"][0]["output"]["velocity"]["xb"] = "3f800000".into()
        });
        assert!(verify_quarterback(&bad).unwrap_err().contains("velocity.x"));

        let bad = mutated(QB, |t| {
            t["cases"][0]["draws"][4]["site"] = "CatchExecution".into()
        });
        assert!(verify_quarterback(&bad).unwrap_err().contains("draw 4"));

        // A perturbed recorded result (the pitch `tanf`) is returned as-is, so the output changes.
        let bad = mutated(QB, |t| {
            let tape = t["cases"][0]["math"].as_array_mut().unwrap();
            tape.last_mut().unwrap()[5] = "3f000000".into();
        });
        assert!(verify_quarterback(&bad).unwrap_err().contains("velocity.z"));

        let bad = mutated(CATCHING, |t| {
            t["cases"][0]["math"].as_array_mut().unwrap().pop();
        });
        let err = verify_catching(&bad).unwrap_err();
        assert!(err.contains("standing: tape["), "{err}");

        let bad = mutated(POSSESSION, |t| {
            t["cases"][0]["math"][0][3] = "00000001".into()
        });
        assert!(verify_possession(&bad).unwrap_err().contains("tape[0]"));
    }

    #[test]
    fn rejection_agreement_is_checked() {
        // Claim the first (valid) hand case was rejected in C#.
        let bad = mutated(POSSESSION, |t| {
            t["cases"][0]["error"] = "ArgumentException".into()
        });
        assert!(verify_possession(&bad).unwrap_err().contains("rejected"));
    }

    #[test]
    fn malformed_input_is_an_error_not_a_panic() {
        assert!(verify_quarterback("{}").is_err());
        assert!(verify_catching("[1]").is_err());
        assert!(verify_possession("not json").is_err());
        let bad = mutated(QB, |t| t["cases"][0]["input"]["style"] = "Shovel".into());
        assert!(
            verify_quarterback(&bad)
                .unwrap_err()
                .contains("unknown pass style")
        );
        let bad = mutated(CATCHING, |t| t["cases"][0]["math"][0][1] = 99.into());
        assert!(verify_catching(&bad).is_err());
        let bad = mutated(POSSESSION, |t| t["cases"][0]["operation"] = "punt".into());
        assert!(verify_possession(&bad).is_err());
    }
}
