// SPDX-License-Identifier: Apache-2.0
//! `replay-stages <manifest.v5.json | trace.json.gz> [--stage locomotion|ball|release|all]` (P2-6,
//! P2-10, D-069, D-071, D-072, D-075a): replays the locomotion, ball and pass-release stages of C#
//! v5 golden traces in isolation, with `TapeMath` over that stage's math tape entries, and
//! compares bit-exactly.
//!
//! - **Locomotion** (stage 1): for every tick, `locomotion::advance` runs per player in ascending
//!   entity order from the previous committed `state.players` (tick 0: `initial`), the tick's
//!   `plannedIntents[].move` and `resolved.ratings.physicals`. Output must equal
//!   `proposedPlayers`. `plannedIntents` is captured before `MatchRunner`'s carrier stamina gate,
//!   so the gate is reproduced from the previous state: the carrier is the owner (1..=11) of a
//!   `Possessed` ball, it is rested when `latent.contact.stamina[slot] >= 0.2` (null = 1), a tired
//!   carrier loses `sprint`, and burst = `commanded && rested`.
//! - **Ball** (stage 3 = `FootballPhysics.Step`): when the previous ball is `InFlight`, `Loose`
//!   or `Grounded`, `ContactRuntime.AdvanceFlight`/`AdvanceLoose` steps it once with the
//!   full-field bounds and `1f / rate`. The result is compared with `tick.steppedBall`, `Step`'s
//!   output before contact rules rewrite it (D-075a), so every step is compared. A
//!   `steppedBall` without a stepping phase (or the reverse) is a divergence.
//! - **Release** (stage 2 span `tick.releaseMath`): `passing_runtime::release` replays the throw
//!   path of `ContactRuntime.Release` with that span of the tape, from the tick's committed poses,
//!   route cursors and pending pass, the previous ball and the outcome stream as of the release
//!   (previous `latent.contact.outcomeRandomState` advanced past the tick's earlier draws, which
//!   must match). The launched ball must equal `state.ball` and the nine dispersion draws must
//!   equal the trace's. Each `PassPreparing` tick also checks the committed deadline against
//!   `quarterback::preparation_ticks`.
//!
//! Every stage tape must be consumed exactly. Malformed input is an error, never a panic.

use super::ball_cmd::{phase, properties, quat, vec3};
use super::locomotion_cmd::{physical, vec2};
use super::passing_cmd::{qb_skill, style};
use super::{bits, f32_at, parse_u64, read_trace};
use playlab_core::ball::{self, BallPhase, BallSnapshot, FootballProperties};
use playlab_core::kernel::{MoveIntent, PhysicalProperties, Pose};
use playlab_core::locomotion::{self, LocomotionBranch};
use playlab_core::math::{MathCall, MathFn, TapeEntry, TapeMath, Width};
use playlab_core::num::{Vec2, Vec3};
use playlab_core::passing_runtime::{
    self, PassIntent, PlayRoster, ReceiverAssignment, RouteKind, ScrimmageFrame,
};
use playlab_core::possession::PlayerSnapshot;
use playlab_core::quarterback::{self, QuarterbackAttributes};
use playlab_core::rng::{DrawSite, SplitMix64};
use serde_json::Value;
use std::path::Path;

/// `CarrierMoves.BurstStaminaThreshold`.
const BURST_STAMINA_THRESHOLD: f32 = 0.2;
const LOCOMOTION_STAGE: u8 = 1;
const CONTACT_STAGE: u8 = 2;
const BALL_STAGE: u8 = 3;
const TRACE_VERSION: u64 = 5;
const FNS: [MathFn; 9] = [
    MathFn::Sin,
    MathFn::Cos,
    MathFn::Tan,
    MathFn::Atan2,
    MathFn::Acos,
    MathFn::Asin,
    MathFn::Exp,
    MathFn::Pow,
    MathFn::Log,
];

/// Which stages to replay.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Stages {
    locomotion: bool,
    ball: bool,
    release: bool,
}

impl Default for Stages {
    fn default() -> Self {
        Self {
            locomotion: true,
            ball: true,
            release: true,
        }
    }
}

/// Parses the optional `--stage locomotion|ball|release|all`; `None` is a usage error.
pub fn stages(flags: &[String]) -> Option<Stages> {
    let only = |name: &str| Stages {
        locomotion: name == "locomotion",
        ball: name == "ball",
        release: name == "release",
    };
    match flags {
        [] => Some(Stages::default()),
        [flag, stage] if flag == "--stage" => match stage.as_str() {
            "all" => Some(Stages::default()),
            name @ ("locomotion" | "ball" | "release") => Some(only(name)),
            _ => None,
        },
        _ => None,
    }
}

/// Replays one trace, or every case of a v4 manifest (`<dir>/<generation>/<cases[i].file>`).
/// `Err` holds the full report when any case diverges, or the reason the input is malformed.
pub fn run(path: &Path, stages: Stages) -> Result<String, String> {
    let doc = parse(&read_trace(path)?)?;
    let mut lines = Vec::new();
    let mut releases = Vec::new();
    let mut exact = 0;
    let mut total = 0;
    if doc["format"] == "opengridiron.golden-manifest" {
        let generation = doc["generation"]
            .as_str()
            .filter(|g| !g.is_empty() && !g.contains(['/', '\\', '.']))
            .ok_or("manifest: missing or invalid \"generation\"")?;
        let cases = doc["cases"]
            .as_array()
            .filter(|c| !c.is_empty())
            .ok_or("manifest: missing or empty \"cases\"")?;
        let dir = path.parent().unwrap_or(Path::new(".")).join(generation);
        for (i, case) in cases.iter().enumerate() {
            let file = case["file"]
                .as_str()
                .filter(|f| !f.contains(['/', '\\']) && !f.starts_with('.'))
                .ok_or(format!("manifest cases[{i}]: missing or invalid \"file\""))?;
            let trace = read_trace(&dir.join(file)).and_then(|t| parse(&t))?;
            let report = replay(&trace, stages).map_err(|e| format!("{file}: {e}"))?;
            exact += usize::from(report.exact());
            total += 1;
            lines.push(report.line());
            releases.extend(report.release_rows());
        }
    } else {
        let report = replay(&doc, stages)?;
        exact += usize::from(report.exact());
        total += 1;
        lines.push(report.line());
        releases.extend(report.release_rows());
    }
    let mut text = format!("cases bit-exact {exact}/{total}\n{}", lines.join("\n"));
    if stages.release {
        text += &release_table(&releases);
    }
    if exact == total { Ok(text) } else { Err(text) }
}

fn parse(text: &str) -> Result<Value, String> {
    serde_json::from_str(text).map_err(|e| format!("invalid JSON: {e}"))
}

/// One stage's result for one case.
#[derive(Default)]
struct StageReport {
    /// Poses (locomotion), `Step` calls (ball) or launches (release) replayed.
    replayed: usize,
    /// Of those, how many had a captured output to compare against.
    compared: usize,
    tape_entries: usize,
    tape_consumed: usize,
    /// Ticks whose stage tape had calls left over or ran out.
    incomplete_ticks: usize,
    diverged_ticks: usize,
    first: Option<String>,
}

impl StageReport {
    fn diverge(&mut self, message: String) {
        self.diverged_ticks += 1;
        self.first.get_or_insert(message);
    }

    fn summary(&self, unit: &str) -> String {
        let compared = if self.compared == self.replayed {
            String::new()
        } else {
            format!(" ({} compared)", self.compared)
        };
        let tape = format!(
            "tape {}/{} consumed{}",
            self.tape_consumed,
            self.tape_entries,
            if self.incomplete_ticks == 0 {
                String::new()
            } else {
                format!(", {} ticks incomplete", self.incomplete_ticks)
            }
        );
        match &self.first {
            None => format!("{} {unit}{compared} exact, {tape}", self.replayed),
            Some(first) => format!(
                "{} {unit}{compared}, {} ticks diverged, {tape}; first: {first}",
                self.replayed, self.diverged_ticks
            ),
        }
    }
}

/// The release stage of one case: launches in the [`StageReport`], plus the preparation
/// deadline checks and one table row per release tick.
#[derive(Default)]
struct ReleaseReport {
    stage: StageReport,
    preparations: usize,
    rows: Vec<ReleaseRow>,
}

struct ReleaseRow {
    tick: i64,
    target: Option<i32>,
    route: String,
    style: String,
    tape: usize,
    draws: usize,
    result: String,
}

struct CaseReport {
    id: String,
    ticks: usize,
    locomotion: Option<StageReport>,
    ball: Option<StageReport>,
    release: Option<ReleaseReport>,
}

impl CaseReport {
    fn exact(&self) -> bool {
        [&self.locomotion, &self.ball]
            .into_iter()
            .flatten()
            .chain(self.release.as_ref().map(|r| &r.stage))
            .all(|s| s.first.is_none())
    }

    fn release_rows(&self) -> Vec<String> {
        self.release
            .iter()
            .flat_map(|r| &r.rows)
            .map(|row| {
                format!(
                    "| {} | {} | {} | {} | {} | {} | {} | {} |",
                    self.id,
                    row.tick,
                    row.target.map_or("-".into(), |t| t.to_string()),
                    row.route,
                    row.style,
                    row.tape,
                    row.draws,
                    row.result
                )
            })
            .collect()
    }

    fn line(&self) -> String {
        let mut line = format!(
            "{} {}: {} ticks",
            if self.exact() { "ok  " } else { "FAIL" },
            self.id,
            self.ticks
        );
        if let Some(s) = &self.locomotion {
            line += &format!("; locomotion {}", s.summary("poses"));
        }
        if let Some(s) = &self.ball {
            line += &format!("; ball {}", s.summary("steps"));
        }
        if let Some(r) = &self.release {
            line += &format!(
                "; release {}, prep {} deadlines",
                r.stage.summary("launches"),
                r.preparations
            );
        }
        line
    }
}

fn release_table(rows: &[String]) -> String {
    format!(
        "\nrelease cases {}\n| case | tick | target | route | style | tape | draws | result |\n| --- | ---: | ---: | --- | --- | ---: | ---: | --- |\n{}",
        rows.len(),
        rows.join("\n")
    )
}

/// Committed or proposed player row, kept as raw values for bit comparison.
#[derive(Clone, Copy)]
struct Player {
    id: i64,
    entity: i64,
    team: i64,
    position: [f32; 3],
    velocity: [f32; 3],
    heading: f64,
}

fn i64_at(v: &Value, key: &str) -> Result<i64, String> {
    v[key]
        .as_i64()
        .ok_or(format!("\"{key}\": expected an integer, got {}", v[key]))
}

fn xyz(v: &Value) -> Result<[f32; 3], String> {
    Ok([f32_at(v, "xb")?, f32_at(v, "yb")?, f32_at(v, "zb")?])
}

fn players(v: &Value, what: &str) -> Result<Vec<Player>, String> {
    let rows = v
        .as_array()
        .filter(|r| !r.is_empty())
        .ok_or(format!("{what}: missing or empty player array"))?;
    rows.iter()
        .enumerate()
        .map(|(i, p)| {
            let at = |e: String| format!("{what}[{i}]: {e}");
            let row = Player {
                id: i64_at(p, "id").map_err(at)?,
                entity: i64_at(p, "entity").map_err(at)?,
                team: i64_at(p, "team").map_err(at)?,
                position: xyz(&p["position"]).map_err(at)?,
                velocity: xyz(&p["velocity"]).map_err(at)?,
                heading: bits(p, "headingb", 16).map(f64::from_bits).map_err(at)?,
            };
            let finite = row
                .position
                .iter()
                .chain(&row.velocity)
                .all(|c| c.is_finite())
                && row.heading.is_finite();
            if finite {
                Ok(row)
            } else {
                Err(at("non-finite pose".into()))
            }
        })
        .collect()
}

/// Ball snapshot in the trace `state.ball` projection.
fn ball_state(v: &Value) -> Result<BallSnapshot, String> {
    let int = |key: &str| {
        v[key]
            .as_i64()
            .and_then(|n| i32::try_from(n).ok())
            .ok_or(format!("ball \"{key}\": expected an int32, got {}", v[key]))
    };
    Ok(BallSnapshot {
        id: int("id")?,
        phase: phase(&v["phase"]).map_err(|e| format!("ball: {e}"))?,
        owner: if v["owner"].is_null() {
            None
        } else {
            Some(int("owner")?)
        },
        position: vec3(&v["position"]).map_err(|e| format!("ball position: {e}"))?,
        velocity: vec3(&v["velocity"]).map_err(|e| format!("ball velocity: {e}"))?,
        orientation: quat(&v["orientation"]).map_err(|e| format!("ball orientation: {e}"))?,
        angular_velocity: vec3(&v["angularVelocity"])
            .map_err(|e| format!("ball angularVelocity: {e}"))?,
    })
}

fn hex(v: &Value, digits: usize) -> Result<u64, String> {
    match v.as_str() {
        Some(s) if s.len() == digits && s.bytes().all(|b| b.is_ascii_hexdigit()) => {
            u64::from_str_radix(s, 16).map_err(|e| format!("{s:?}: {e}"))
        }
        _ => Err(format!("expected {digits} hex digits, got {v}")),
    }
}

/// One `math[]` element `[stage, fn, width, arg0Bits, arg1Bits|null, resultBits]`.
pub(super) fn tape_entry(v: &Value) -> Result<(u8, TapeEntry), String> {
    let a = v
        .as_array()
        .filter(|a| a.len() == 6)
        .ok_or(format!("expected a 6-element array, got {v}"))?;
    let small = |i: usize, max: u64, name: &str| {
        a[i].as_u64()
            .filter(|&n| n <= max)
            .map(|n| n as u8)
            .ok_or(format!("{name}: expected 0..={max}, got {}", a[i]))
    };
    let stage = small(0, 4, "stage")?;
    let func = FNS[usize::from(small(1, 8, "fn")?)];
    let (width, digits) = match small(2, 1, "width")? {
        0 => (Width::F32, 8),
        _ => (Width::F64, 16),
    };
    let arg0 = hex(&a[3], digits).map_err(|e| format!("arg0: {e}"))?;
    let arg1 = if a[4].is_null() {
        0
    } else {
        hex(&a[4], digits).map_err(|e| format!("arg1: {e}"))?
    };
    let result = hex(&a[5], digits).map_err(|e| format!("result: {e}"))?;
    let finite = match width {
        Width::F32 => f32::from_bits(result as u32).is_finite(),
        Width::F64 => f64::from_bits(result).is_finite(),
    };
    // Every replayed call (locomotion atan2/cos/sin, ball sinf/cosf) has a finite result for
    // finite args; a non-finite one is corrupt and could reach a panicking heading check.
    if !finite && matches!(stage, LOCOMOTION_STAGE | BALL_STAGE) {
        return Err(format!("non-finite result {}", a[5]));
    }
    Ok((
        stage,
        TapeEntry {
            call: MathCall {
                func,
                width,
                args: [arg0, arg1],
            },
            result,
        },
    ))
}

/// A stage's entries of one tick, with their indices in `tick.math`.
struct StageTape {
    entries: Vec<TapeEntry>,
    index: Vec<usize>,
}

fn stage_tapes(math: &Value) -> Result<[StageTape; 2], String> {
    let rows = math.as_array().ok_or("missing \"math\" array")?;
    let mut tapes = [LOCOMOTION_STAGE, BALL_STAGE].map(|_| StageTape {
        entries: Vec::new(),
        index: Vec::new(),
    });
    for (i, row) in rows.iter().enumerate() {
        let (stage, entry) = tape_entry(row).map_err(|e| format!("math[{i}]: {e}"))?;
        let slot = match stage {
            LOCOMOTION_STAGE => 0,
            BALL_STAGE => 1,
            _ => continue,
        };
        tapes[slot].entries.push(entry);
        tapes[slot].index.push(i);
    }
    Ok(tapes)
}

fn describe(call: &MathCall) -> String {
    let digits = if call.width == Width::F32 { 8 } else { 16 };
    format!(
        "{:?}/{:?}({:0digits$x}, {:0digits$x})",
        call.func, call.width, call.args[0], call.args[1]
    )
}

/// Records the tape outcome of one tick on `report`; true when the tape diverged.
fn check_tape(
    report: &mut StageReport,
    tape: &TapeMath,
    stage: &StageTape,
    tick: i64,
    name: &str,
) -> bool {
    let len = stage.entries.len();
    report.tape_entries += len;
    report.tape_consumed += tape.cursor().min(len);
    if tape.cursor() != len {
        report.incomplete_ticks += 1;
    }
    if let Some(d) = tape.divergence() {
        let at = stage
            .index
            .get(d.index)
            .map_or("past end".into(), |i| format!("math[{i}]"));
        let expected = d.expected.map_or("end of tape".into(), |e| {
            format!("{} = {:x}", describe(&e.call), e.result)
        });
        report.diverge(format!(
            "tick {tick} {name} tape[{}] ({at}): expected {expected}, actual {}",
            d.index,
            describe(&d.actual)
        ));
        return true;
    }
    if tape.cursor() < len {
        report.diverge(format!(
            "tick {tick} {name} tape: {} of {len} entries unconsumed from tape[{}] (math[{}])",
            len - tape.cursor(),
            tape.cursor(),
            stage.index[tape.cursor()]
        ));
        return true;
    }
    false
}

/// Compares fields as `(name, expected bits, actual bits)`; returns the first mismatch.
fn first_mismatch(fields: &[(&str, u64, u64)]) -> Option<String> {
    fields
        .iter()
        .find(|(_, want, got)| want != got)
        .map(|(name, want, got)| format!("{name} expected {want:x}, actual {got:x}"))
}

fn player_fields(want: &Player, got: &Player) -> Option<String> {
    let f = |v: f32| u64::from(v.to_bits());
    first_mismatch(&[
        ("id", want.id as u64, got.id as u64),
        ("entity", want.entity as u64, got.entity as u64),
        ("team", want.team as u64, got.team as u64),
        ("position.x", f(want.position[0]), f(got.position[0])),
        ("position.y", f(want.position[1]), f(got.position[1])),
        ("position.z", f(want.position[2]), f(got.position[2])),
        ("velocity.x", f(want.velocity[0]), f(got.velocity[0])),
        ("velocity.y", f(want.velocity[1]), f(got.velocity[1])),
        ("velocity.z", f(want.velocity[2]), f(got.velocity[2])),
        ("heading", want.heading.to_bits(), got.heading.to_bits()),
    ])
}

fn ball_fields(want: &BallSnapshot, got: &BallSnapshot) -> Option<String> {
    let f = |v: f32| u64::from(v.to_bits());
    let v3 = |v: Vec3| [v.x, v.y, v.z].map(f);
    let o = |b: &BallSnapshot| {
        [
            b.orientation.x,
            b.orientation.y,
            b.orientation.z,
            b.orientation.w,
        ]
    };
    if want.phase != got.phase {
        return Some(format!(
            "phase expected {:?}, actual {:?}",
            want.phase, got.phase
        ));
    }
    if want.owner != got.owner {
        return Some(format!(
            "owner expected {:?}, actual {:?}",
            want.owner, got.owner
        ));
    }
    let (wp, gp) = (v3(want.position), v3(got.position));
    let (wv, gv) = (v3(want.velocity), v3(got.velocity));
    let (wo, go) = (o(want).map(f), o(got).map(f));
    let (wa, ga) = (v3(want.angular_velocity), v3(got.angular_velocity));
    first_mismatch(&[
        ("id", want.id as u64, got.id as u64),
        ("position.x", wp[0], gp[0]),
        ("position.y", wp[1], gp[1]),
        ("position.z", wp[2], gp[2]),
        ("velocity.x", wv[0], gv[0]),
        ("velocity.y", wv[1], gv[1]),
        ("velocity.z", wv[2], gv[2]),
        ("orientation.x", wo[0], go[0]),
        ("orientation.y", wo[1], go[1]),
        ("orientation.z", wo[2], go[2]),
        ("orientation.w", wo[3], go[3]),
        ("angularVelocity.x", wa[0], ga[0]),
        ("angularVelocity.y", wa[1], ga[1]),
        ("angularVelocity.z", wa[2], ga[2]),
    ])
}

/// `plannedIntents[slot]` as `(move intent, commanded)`.
fn intent(v: &Value, slot: usize) -> Result<(MoveIntent, bool), String> {
    let at = |e: String| format!("plannedIntents[{slot}]: {e}");
    if v["slot"].as_u64() != Some(slot as u64) {
        return Err(at(format!("expected slot {slot}, got {}", v["slot"])));
    }
    let m = &v["move"];
    let flag = |key: &str, default: Option<bool>| match (&m[key], default) {
        (Value::Bool(b), _) => Ok(*b),
        (Value::Null, Some(d)) => Ok(d),
        (other, _) => Err(at(format!("\"{key}\": expected bool, got {other}"))),
    };
    let intent = MoveIntent {
        longitudinal: f32_at(m, "longitudinalb").map_err(at)?,
        lateral: f32_at(m, "lateralb").map_err(at)?,
        sprint: flag("sprint", None)?,
        keep_facing: flag("keepFacing", Some(false))?,
    };
    if !(intent.longitudinal.is_finite() && intent.lateral.is_finite()) {
        return Err(at("non-finite move axis".into()));
    }
    let commanded = v["commanded"].as_bool().ok_or(at(format!(
        "\"commanded\": expected bool, got {}",
        v["commanded"]
    )))?;
    Ok((intent, commanded))
}

/// `MatchRunner`'s carrier slot and rest state from the previous committed state.
fn carrier(
    previous: &Value,
    ball: &BallSnapshot,
    n: usize,
) -> Result<(Option<usize>, bool), String> {
    let slot = match (ball.phase, ball.owner) {
        (BallPhase::Possessed, Some(owner @ 1..=11)) => owner as usize - 1,
        _ => return Ok((None, true)),
    };
    if slot >= n {
        return Err(format!("carrier slot {slot} outside {n} players"));
    }
    let stamina = &previous["latent"]["contact"]["stamina"];
    let value = if stamina.is_null() {
        1.0
    } else {
        let row = stamina
            .as_array()
            .and_then(|s| s.get(slot))
            .ok_or(format!("latent.contact.stamina has no slot {slot}"))?;
        f32_at(row, "valueb").map_err(|e| format!("latent.contact.stamina[{slot}]: {e}"))?
    };
    Ok((Some(slot), value >= BURST_STAMINA_THRESHOLD))
}

/// Run constants from `metadata` and `resolved`.
struct Setup {
    physicals: Vec<PhysicalProperties>,
    half_extents: Vec2,
    locomotion_step: f32,
    football: FootballProperties,
    field_bounds: Vec2,
    ball_dt: f32,
    rate: i32,
}

/// Roster constants the release stage reads, from `initial` and `resolved`.
struct ReleaseSetup {
    teams: Vec<i32>,
    anchors: Vec<Vec3>,
    assignments: Vec<Option<ReceiverAssignment>>,
    /// Authored route name per slot, for the report.
    routes: Vec<String>,
    frame: ScrimmageFrame,
    quarterback: QuarterbackAttributes,
}

fn route_kind(name: &str) -> Option<RouteKind> {
    Some(match name {
        "Slant" => RouteKind::Slant,
        "Streak" => RouteKind::Streak,
        "Curl" => RouteKind::Curl,
        "Out" => RouteKind::Out,
        "Dig" => RouteKind::Dig,
        "Post" => RouteKind::Post,
        "Corner" => RouteKind::Corner,
        "Flat" => RouteKind::Flat,
        "Drag" => RouteKind::Drag,
        _ => return None,
    })
}

fn release_setup(doc: &Value, n: usize) -> Result<ReleaseSetup, String> {
    let initial = players(&doc["initial"]["players"], "initial.players")?;
    if initial.len() != n {
        return Err(format!("{} initial players, {n} physicals", initial.len()));
    }
    let resolved = &doc["resolved"];
    let mut assignments = vec![None; n];
    let mut routes = vec![String::from("-"); n];
    let rows = resolved["offense"]["assignments"]
        .as_array()
        .ok_or("resolved.offense.assignments: missing array")?;
    for (i, row) in rows.iter().enumerate() {
        let at = |e: String| format!("resolved.offense.assignments[{i}]: {e}");
        let slot = row["slot"]
            .as_u64()
            .map(|s| s as usize)
            .filter(|&s| s < n)
            .ok_or_else(|| at(format!("bad slot {}", row["slot"])))?;
        let route = row["route"].as_str().and_then(route_kind);
        // `PredictRouteVelocity` takes the first assignment for the slot.
        if assignments[slot].is_some() {
            continue;
        }
        assignments[slot] = Some(match (row["kind"].as_str(), route) {
            (Some("PassRoute" | "CheckRelease"), Some(route)) => {
                routes[slot] = format!("{route:?}");
                ReceiverAssignment::Route {
                    route,
                    depth_meters: f32_at(row, "depthMetersb").map_err(at)?,
                }
            }
            (Some(kind), _) => {
                routes[slot] = kind.to_owned();
                ReceiverAssignment::Other
            }
            (None, _) => return Err(at(format!("bad kind {}", row["kind"]))),
        });
    }
    let attack_sign = resolved["attackSign"]
        .as_i64()
        .filter(|s| s.abs() == 1)
        .ok_or(format!(
            "resolved.attackSign: expected +-1, got {}",
            resolved["attackSign"]
        ))?;
    Ok(ReleaseSetup {
        teams: initial.iter().map(|p| p.team as i32).collect(),
        anchors: initial
            .iter()
            .map(|p| Vec3::new(p.position[0], p.position[1], p.position[2]))
            .collect(),
        assignments,
        routes,
        frame: ScrimmageFrame {
            line_of_scrimmage: f32_at(resolved, "lineOfScrimmageXMetersb")
                .map_err(|e| format!("resolved: {e}"))?,
            attack_sign: attack_sign as i32,
        },
        quarterback: qb_skill(&resolved["ratings"]["quarterback"])
            .map_err(|e| format!("resolved.ratings.quarterback: {e}"))?,
    })
}

fn setup(doc: &Value) -> Result<Setup, String> {
    let config = &doc["metadata"]["configuration"];
    let rate = config["tickRateHz"]
        .as_u64()
        .filter(|r| (1..=240).contains(r))
        .ok_or(format!(
            "metadata.configuration.tickRateHz: expected 1..=240, got {}",
            config["tickRateHz"]
        ))? as u32;
    let resolved = &doc["resolved"];
    let physicals = resolved["ratings"]["physicals"]
        .as_array()
        .ok_or("resolved.ratings.physicals: missing array")?
        .iter()
        .enumerate()
        .map(|(i, p)| {
            let p = physical(p).map_err(|e| format!("resolved.ratings.physicals[{i}]: {e}"))?;
            p.validate()
                .map_err(|e| format!("resolved.ratings.physicals[{i}]: {e:?}"))?;
            Ok(p)
        })
        .collect::<Result<Vec<_>, String>>()?;
    let half_extents = vec2(&resolved["practiceHalfExtents"])
        .map_err(|e| format!("resolved.practiceHalfExtents: {e}"))?;
    if !(half_extents.x > 0.0
        && half_extents.y > 0.0
        && half_extents.x <= 1024.0
        && half_extents.y <= 1024.0)
    {
        return Err("resolved.practiceHalfExtents: outside (0, 1024]".into());
    }
    let football =
        properties(&resolved["football"]).map_err(|e| format!("resolved.football: {e}"))?;
    let field = &config["field"];
    let f64_at = |key: &str| {
        bits(field, key, 16)
            .map(f64::from_bits)
            .map_err(|e| format!("metadata.configuration.field: {e}"))
    };
    // `PlayRuntime`: (float)EndLineXMeters, (float)SidelineYMeters of the field dimensions.
    let field_bounds = Vec2::new(
        (f64_at("goalLineDistanceMetersb")? / 2.0 + f64_at("endZoneDepthMetersb")?) as f32,
        (f64_at("widthMetersb")? / 2.0) as f32,
    );
    Ok(Setup {
        physicals,
        half_extents,
        // `(float)Configuration.StepSeconds` vs `ContactRuntime._dt = 1f / rate`.
        locomotion_step: (1.0 / f64::from(rate)) as f32,
        football,
        field_bounds,
        ball_dt: 1.0 / rate as f32,
        rate: rate as i32,
    })
}

fn replay(doc: &Value, stages: Stages) -> Result<CaseReport, String> {
    if doc["format"] != "opengridiron.golden" || doc["schemaVersion"] != TRACE_VERSION {
        return Err(format!(
            "not a v{TRACE_VERSION} golden trace (format {}, schemaVersion {})",
            doc["format"], doc["schemaVersion"]
        ));
    }
    let setup = setup(doc)?;
    let release_setup = if stages.release {
        Some(release_setup(doc, setup.physicals.len())?)
    } else {
        None
    };
    let ticks = doc["ticks"]
        .as_array()
        .filter(|t| !t.is_empty())
        .ok_or("missing or empty \"ticks\"")?;
    let mut locomotion_report = stages.locomotion.then(StageReport::default);
    let mut ball_report = stages.ball.then(StageReport::default);
    let mut release_report = stages.release.then(ReleaseReport::default);
    let mut previous = &doc["initial"];
    for (t, tick) in ticks.iter().enumerate() {
        let state = &tick["state"];
        let number = i64_at(state, "tick").map_err(|e| format!("ticks[{t}].state: {e}"))?;
        let ctx = |e: String| format!("tick {number}: {e}");
        let [loco_tape, ball_tape] = stage_tapes(&tick["math"]).map_err(ctx)?;
        let previous_ball = ball_state(&previous["ball"]).map_err(ctx)?;
        if let Some(report) = &mut locomotion_report {
            replay_locomotion(
                report,
                &setup,
                previous,
                &previous_ball,
                tick,
                &loco_tape,
                number,
            )
            .map_err(ctx)?;
        }
        if let Some(report) = &mut ball_report {
            let stepped = match &tick["steppedBall"] {
                Value::Null => None,
                v => Some(ball_state(v).map_err(|e| ctx(format!("steppedBall: {e}")))?),
            };
            replay_ball(report, &setup, &previous_ball, stepped, &ball_tape, number);
        }
        if let (Some(report), Some(roster)) = (&mut release_report, &release_setup) {
            replay_release(report, &setup, roster, previous, tick, number).map_err(ctx)?;
        }
        previous = state;
    }
    Ok(CaseReport {
        id: doc["case"]["id"].as_str().unwrap_or("?").to_owned(),
        ticks: ticks.len(),
        locomotion: locomotion_report,
        ball: ball_report,
        release: release_report,
    })
}

fn replay_locomotion(
    report: &mut StageReport,
    setup: &Setup,
    previous: &Value,
    previous_ball: &BallSnapshot,
    tick: &Value,
    stage: &StageTape,
    number: i64,
) -> Result<(), String> {
    let before = players(&previous["players"], "previous players")?;
    let proposed = players(&tick["proposedPlayers"], "proposedPlayers")?;
    let n = before.len();
    let rows = tick["plannedIntents"]
        .as_array()
        .ok_or("missing \"plannedIntents\"")?;
    if proposed.len() != n || rows.len() != n || setup.physicals.len() != n {
        return Err(format!(
            "{n} players, {} proposedPlayers, {} plannedIntents, {} physicals",
            proposed.len(),
            rows.len(),
            setup.physicals.len()
        ));
    }
    let mut intents = rows
        .iter()
        .enumerate()
        .map(|(slot, row)| intent(row, slot))
        .collect::<Result<Vec<_>, String>>()?;
    let (carrier_slot, rested) = carrier(previous, previous_ball, n)?;
    if let Some(slot) = carrier_slot.filter(|_| !rested) {
        // An exhausted carrier loses the burst and the sprint gear until stamina recovers.
        intents[slot].0.sprint = false;
    }
    // `MatchRunner._entityOrder`: ascending entity ID, stable.
    let mut order: Vec<usize> = (0..n).collect();
    order.sort_by_key(|&slot| before[slot].entity);

    let mut tape = TapeMath::new(&stage.entries);
    let mut mismatch = None;
    for &slot in &order {
        let prev = before[slot];
        let (move_intent, commanded) = intents[slot];
        let mut rest = false;
        let mut observe = |b: LocomotionBranch| rest |= b == LocomotionBranch::Rest;
        let pose = locomotion::advance(
            &mut tape,
            Pose {
                position: Vec2::new(prev.position[0], prev.position[1]),
                velocity: Vec2::new(prev.velocity[0], prev.velocity[1]),
                heading: prev.heading,
            },
            move_intent,
            &setup.physicals[slot],
            setup.locomotion_step,
            setup.half_extents,
            carrier_slot == Some(slot) && commanded && rested,
            Some(&mut observe),
        );
        // C# returns the previous snapshot at rest, otherwise `new Vector3(position, 0)`.
        let z = |c: f32| if rest { c } else { 0.0 };
        let actual = Player {
            position: [pose.position.x, pose.position.y, z(prev.position[2])],
            velocity: [pose.velocity.x, pose.velocity.y, z(prev.velocity[2])],
            heading: pose.heading,
            ..prev
        };
        report.replayed += 1;
        report.compared += 1;
        if mismatch.is_none() {
            mismatch = player_fields(&proposed[slot], &actual)
                .map(|m| format!("tick {number} player {} {m}", prev.id));
        }
    }
    // The tape is the root cause when both diverge, so it is reported first.
    if !check_tape(report, &tape, stage, number, "locomotion")
        && let Some(m) = mismatch
    {
        report.diverge(m);
    }
    Ok(())
}

fn replay_ball(
    report: &mut StageReport,
    setup: &Setup,
    previous: &BallSnapshot,
    // `tick.steppedBall`: `Step`'s output before contact (D-075a).
    stepped: Option<BallSnapshot>,
    stage: &StageTape,
    number: i64,
) {
    let mut tape = TapeMath::new(&stage.entries);
    let steps = matches!(
        previous.phase,
        BallPhase::InFlight | BallPhase::Loose | BallPhase::Grounded
    );
    let mut mismatch = match (steps, stepped) {
        (true, None) => Some(format!(
            "tick {number} previous ball {:?} has no steppedBall",
            previous.phase
        )),
        (false, Some(_)) => Some(format!(
            "tick {number} steppedBall after a {:?} ball",
            previous.phase
        )),
        _ => None,
    };
    if steps {
        report.replayed += 1;
        match ball::step(
            &mut tape,
            *previous,
            &setup.football,
            setup.field_bounds,
            setup.ball_dt,
        ) {
            Err(e) => mismatch = Some(format!("tick {number} step rejected its input: {e:?}")),
            Ok(step) => {
                if let Some(want) = stepped {
                    report.compared += 1;
                    mismatch =
                        ball_fields(&want, &step.ball).map(|m| format!("tick {number} ball {m}"));
                }
            }
        }
    }
    if !check_tape(report, &tape, stage, number, "ball")
        && let Some(m) = mismatch
    {
        report.diverge(m);
    }
}

fn has_event(tick: &Value, kind: &str) -> bool {
    tick["events"]
        .as_array()
        .is_some_and(|e| e.iter().any(|e| e["kind"] == kind))
}

/// `tick.draws` as `(site, actor, value)`.
fn tick_draws(tick: &Value) -> Result<Vec<(DrawSite, i32, u64)>, String> {
    tick["draws"]
        .as_array()
        .ok_or("missing \"draws\" array")?
        .iter()
        .enumerate()
        .map(|(i, d)| {
            let site = d["site"]
                .as_str()
                .and_then(DrawSite::from_name)
                .ok_or(format!("draws[{i}]: unknown site {}", d["site"]))?;
            let actor = d["actor"]
                .as_i64()
                .and_then(|a| i32::try_from(a).ok())
                .ok_or(format!("draws[{i}]: bad actor {}", d["actor"]))?;
            Ok((
                site,
                actor,
                parse_u64(&d["value"]).map_err(|e| format!("draws[{i}]: {e}"))?,
            ))
        })
        .collect()
}

/// `latent.contact.pending` as the release reads it.
fn pass_intent(v: &Value) -> Result<PassIntent, String> {
    let receiver = match &v["receiver"] {
        Value::Null => None,
        r => Some(
            r["value"]
                .as_i64()
                .and_then(|n| i32::try_from(n).ok())
                .ok_or(format!("receiver: expected an int32 value, got {r}"))?,
        ),
    };
    Ok(PassIntent {
        receiver,
        style: style(&v["style"])?,
        placement: vec2(&v["placementMeters"]).map_err(|e| format!("placementMeters: {e}"))?,
        target: match &v["targetMeters"] {
            Value::Null => None,
            t => Some(vec3(t).map_err(|e| format!("targetMeters: {e}"))?),
        },
        velocity_preference: f32_at(v, "velocityPreferenceb")?,
    })
}

fn snapshots(rows: &[Player]) -> Vec<PlayerSnapshot> {
    rows.iter()
        .map(|p| PlayerSnapshot {
            player_id: p.id as i32,
            position: Vec3::new(p.position[0], p.position[1], p.position[2]),
            velocity: Vec3::new(p.velocity[0], p.velocity[1], p.velocity[2]),
            heading: p.heading,
        })
        .collect()
}

/// The release stage of one tick: the preparation deadline on `PassPreparing`, and on a tick
/// with `releaseMath` the launched ball, its draws and its tape span.
fn replay_release(
    report: &mut ReleaseReport,
    setup: &Setup,
    roster: &ReleaseSetup,
    previous: &Value,
    tick: &Value,
    number: i64,
) -> Result<(), String> {
    let contact = &tick["state"]["latent"]["contact"];
    if has_event(tick, "PassPreparing") {
        report.preparations += 1;
        let ticks = quarterback::preparation_ticks(&roster.quarterback, setup.rate)
            .map_err(|e| format!("preparation_ticks: {e:?}"))?;
        let deadline = contact["deadline"]
            .as_i64()
            .ok_or("latent.contact.deadline: expected an integer")?;
        if deadline != number + i64::from(ticks) {
            report.stage.diverge(format!(
                "tick {number} preparation deadline expected {deadline}, actual {}",
                number + i64::from(ticks)
            ));
        }
    }
    let span = &tick["releaseMath"];
    if span.is_null() {
        return Ok(());
    }
    let math = tick["math"].as_array().ok_or("missing \"math\" array")?;
    let (start, end) = match (span["start"].as_u64(), span["end"].as_u64()) {
        (Some(s), Some(e)) if s <= e && e as usize <= math.len() => (s as usize, e as usize),
        _ => {
            return Err(format!(
                "releaseMath {span} outside {} math rows",
                math.len()
            ));
        }
    };
    let mut entries = Vec::with_capacity(end - start);
    for (i, row) in math[start..end].iter().enumerate() {
        let (stage, entry) = tape_entry(row).map_err(|e| format!("math[{}]: {e}", start + i))?;
        if stage != CONTACT_STAGE {
            return Err(format!(
                "releaseMath row math[{}] has stage {stage}",
                start + i
            ));
        }
        entries.push(entry);
    }
    let stage = StageTape {
        index: (start..end).collect(),
        entries,
    };

    let committed = players(&tick["state"]["players"], "state.players")?;
    let poses = snapshots(&committed);
    let cursors = contact["routeCursors"]
        .as_array()
        .ok_or("latent.contact.routeCursors: missing array")?
        .iter()
        .map(|c| c.as_i64().and_then(|c| i32::try_from(c).ok()))
        .collect::<Option<Vec<_>>>()
        .ok_or("latent.contact.routeCursors: expected int32s")?;
    let pending =
        pass_intent(&contact["pending"]).map_err(|e| format!("latent.contact.pending: {e}"))?;
    let held = ball_state(&previous["ball"])?;
    let want = ball_state(&tick["state"]["ball"])?;

    // The outcome stream at the release: earlier draws this tick (tackles, strip checks) precede it.
    let draws = tick_draws(tick)?;
    let mut random = SplitMix64::new(
        parse_u64(&previous["latent"]["contact"]["outcomeRandomState"])
            .map_err(|e| format!("previous latent.contact.outcomeRandomState: {e}"))?,
    );
    let first = draws
        .iter()
        .position(|d| d.0 == DrawSite::QbDispersionYaw)
        .unwrap_or(draws.len());
    let mut mismatch = None;
    for (i, &(site, _, value)) in draws[..first].iter().enumerate() {
        if random.next_raw() != value && mismatch.is_none() {
            mismatch = Some(format!(
                "tick {number} pre-release draw {i} ({site:?}) is not the outcome stream"
            ));
        }
    }

    let anchors = &roster.anchors;
    let play = PlayRoster {
        teams: &roster.teams,
        physicals: &setup.physicals,
        anchors,
        assignments: &roster.assignments,
        frame: roster.frame,
        quarterback: roster.quarterback,
        football: setup.football,
        bounds: setup.half_extents,
        dt: setup.ball_dt,
    };
    let mut tape = TapeMath::new(&stage.entries);
    let mut got = Vec::new();
    let mut record = |site, actor, value| got.push((site, actor, value));
    let launched = passing_runtime::release(
        &mut tape,
        &play,
        &poses,
        &cursors,
        &pending,
        &held,
        &mut random,
        Some(&mut record),
    );
    let expected_draws = &draws[first..(first + got.len()).min(draws.len())];
    report.stage.replayed += 1;
    report.stage.compared += 1;
    if mismatch.is_none() {
        mismatch = match launched {
            Err(e) => Some(format!("tick {number} release rejected its input: {e:?}")),
            Ok(ball) => ball_fields(&want, &ball)
                .map(|m| format!("tick {number} launched ball {m}"))
                .or_else(|| {
                    (expected_draws != got.as_slice()).then(|| {
                        format!("tick {number} release draws expected {expected_draws:?}, actual {got:?}")
                    })
                }),
        };
    }
    let tape_diverged = check_tape(&mut report.stage, &tape, &stage, number, "release");
    if !tape_diverged && let Some(m) = &mismatch {
        report.stage.diverge(m.clone());
    }
    let slot = pending
        .receiver
        .and_then(|id| usize::try_from(i64::from(id) - 1).ok());
    report.rows.push(ReleaseRow {
        tick: number,
        target: pending.receiver,
        route: slot
            .and_then(|s| roster.routes.get(s))
            .cloned()
            .unwrap_or_else(|| "-".into()),
        style: format!("{:?}", pending.style),
        tape: stage.entries.len(),
        draws: got.len(),
        result: if tape_diverged || mismatch.is_some() {
            "FAIL".into()
        } else {
            "exact".into()
        },
    });
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use playlab_core::math::{LibmMath, Math};
    use playlab_core::num::Quaternion;
    use serde_json::{Value, json};

    trait Hex: Copy {
        const WIDTH: u8;
        fn hex(self) -> String;
    }
    impl Hex for f32 {
        const WIDTH: u8 = 0;
        fn hex(self) -> String {
            format!("{:08x}", self.to_bits())
        }
    }
    impl Hex for f64 {
        const WIDTH: u8 = 1;
        fn hex(self) -> String {
            format!("{:016x}", self.to_bits())
        }
    }

    /// Libm math that writes a v4 `math[]` row per call, tagged with the current stage.
    #[derive(Default)]
    struct Recorder {
        stage: u8,
        rows: Vec<Value>,
    }

    impl Recorder {
        fn push<T: Hex>(&mut self, func: MathFn, args: &[T], result: T) {
            let arg1 = args.get(1).map_or(Value::Null, |a| a.hex().into());
            self.rows.push(json!([
                self.stage,
                func as u8,
                T::WIDTH,
                args[0].hex(),
                arg1,
                result.hex()
            ]));
        }
    }

    macro_rules! record {
        ($($name:ident($($a:ident),+): $t:ty => $func:ident;)+) => {
            impl Math for Recorder {
                $(fn $name(&mut self, $($a: $t),+) -> $t {
                    let result = LibmMath.$name($($a),+);
                    self.push(MathFn::$func, &[$($a),+], result);
                    result
                })+
            }
        };
    }

    record! {
        sin(x): f64 => Sin; sinf(x): f32 => Sin;
        cos(x): f64 => Cos; cosf(x): f32 => Cos;
        tan(x): f64 => Tan; tanf(x): f32 => Tan;
        atan2(y, x): f64 => Atan2; atan2f(y, x): f32 => Atan2;
        acos(x): f64 => Acos; acosf(x): f32 => Acos;
        asin(x): f64 => Asin; asinf(x): f32 => Asin;
        exp(x): f64 => Exp; expf(x): f32 => Exp;
        pow(x, y): f64 => Pow; powf(x, y): f32 => Pow;
        log(x): f64 => Log; logf(x): f32 => Log;
    }

    fn v3(x: f32, y: f32, z: f32) -> Value {
        json!({ "xb": x.hex(), "yb": y.hex(), "zb": z.hex() })
    }

    fn player_json(p: &Player) -> Value {
        json!({
            "id": p.id, "entity": p.entity, "team": p.team,
            "position": v3(p.position[0], p.position[1], p.position[2]),
            "velocity": v3(p.velocity[0], p.velocity[1], p.velocity[2]),
            "headingb": p.heading.hex(),
        })
    }

    fn ball_json(b: &BallSnapshot) -> Value {
        let phase = format!("{:?}", b.phase);
        let o = b.orientation;
        json!({
            "id": b.id, "phase": phase, "owner": b.owner,
            "position": v3(b.position.x, b.position.y, b.position.z),
            "velocity": v3(b.velocity.x, b.velocity.y, b.velocity.z),
            "orientation": { "xb": o.x.hex(), "yb": o.y.hex(), "zb": o.z.hex(), "wb": o.w.hex() },
            "angularVelocity": v3(b.angular_velocity.x, b.angular_velocity.y, b.angular_velocity.z),
        })
    }

    const PREPARED_DEADLINE: i64 = 18;
    const RECEIVER_ID: i32 = 2;

    fn state(tick: i64, players: &[Player], ball: &BallSnapshot, stamina: f32, rng: u64) -> Value {
        let stamina: Vec<Value> = players
            .iter()
            .map(|_| json!({ "valueb": stamina.hex() }))
            .collect();
        json!({
            "tick": tick,
            "players": players.iter().map(player_json).collect::<Vec<_>>(),
            "ball": ball_json(ball),
            "latent": { "contact": {
                "stamina": stamina,
                "routeCursors": [0, 1, 0],
                "deadline": PREPARED_DEADLINE,
                "outcomeRandomState": rng,
                "pending": {
                    "kind": "Pass", "receiver": { "value": RECEIVER_ID }, "style": "Touch",
                    "placementMeters": { "xb": 0f32.hex(), "yb": 0f32.hex() },
                    "targetMeters": null, "velocityPreferenceb": 0f32.hex(),
                },
            } },
        })
    }

    fn release_roster<'a>(
        physicals: &'a [PhysicalProperties],
        anchors: &'a [Vec3],
        assignments: &'a [Option<ReceiverAssignment>],
        half: Vec2,
    ) -> PlayRoster<'a> {
        PlayRoster {
            teams: &[1, 1, 2],
            physicals,
            anchors,
            assignments,
            frame: ScrimmageFrame {
                line_of_scrimmage: -2.0,
                attack_sign: 1,
            },
            quarterback: QuarterbackAttributes::REFERENCE,
            football: FootballProperties::REFERENCE,
            bounds: half,
            dt: 1.0 / 60.0,
        }
    }

    /// A small synthetic v5 trace generated through Rust with a recording math source: three
    /// players (entity order differs from slot order), a tired sprinting carrier on tick 1 (the
    /// gate must drop its sprint) who releases a touch pass to slot 1's streak (`releaseMath`
    /// span after another stage-2 row, nine draws after one earlier draw), then a spinning ball
    /// in flight for the remaining ticks, each with its `steppedBall`. Each tick also carries a
    /// stage-0 and a stage-2 row that the replay must ignore. Tick 3 reports `PassPreparing`.
    fn fixture() -> Value {
        const RATE: f32 = 60.0;
        let physical = PhysicalProperties::WIDE_RECEIVER;
        let half = Vec2::new(59.864, 29.384);
        let bounds = Vec2::new((45.72f64 + 9.144) as f32, 24.384f64 as f32);
        let step = (1.0 / f64::from(RATE)) as f32;
        let mut players = vec![
            Player {
                id: 1,
                entity: 3,
                team: 1,
                position: [-5.0, 0.0, 0.0],
                velocity: [physical.max_sprint_speed_meters_per_second - 0.2, 0.0, 0.0],
                heading: 0.0,
            },
            Player {
                id: 2,
                entity: 1,
                team: 1,
                position: [0.0, 7.0, 0.0],
                velocity: [0.0, 0.0, 0.0],
                heading: 0.5,
            },
            Player {
                id: 3,
                entity: 2,
                team: 2,
                position: [3.0, -2.0, 0.0],
                velocity: [-1.0, 0.5, 0.0],
                heading: -2.0,
            },
        ];
        let mut ball = BallSnapshot {
            id: 1,
            phase: BallPhase::Possessed,
            owner: Some(1),
            position: Vec3::new(-5.0, 0.0, 1.1),
            velocity: Vec3::ZERO,
            orientation: Quaternion::IDENTITY,
            angular_velocity: Vec3::ZERO,
        };
        let tired = 0.1;
        let mut rng = SplitMix64::new(7);
        let initial = state(0, &players, &ball, tired, rng.state());
        let physicals = [physical; 3];
        let anchors: Vec<Vec3> = players
            .iter()
            .map(|p| Vec3::new(p.position[0], p.position[1], p.position[2]))
            .collect();
        let assignments = [
            Some(ReceiverAssignment::Other),
            Some(ReceiverAssignment::Route {
                route: RouteKind::Streak,
                depth_meters: 16.0,
            }),
            None,
        ];
        let roster = release_roster(&physicals, &anchors, &assignments, half);
        let mut ticks = Vec::new();
        for tick in 1..=24i64 {
            let mut rec = Recorder::default();
            rec.push(MathFn::Acos, &[0.5f32], 1.0f32);
            let planned = [
                // Sprint is gated off on tick 1 (carrier at stamina 0.1).
                MoveIntent {
                    longitudinal: 1.0,
                    lateral: 0.0,
                    sprint: true,
                    keep_facing: false,
                },
                MoveIntent {
                    longitudinal: 0.3,
                    lateral: 0.9,
                    sprint: false,
                    keep_facing: false,
                },
                MoveIntent {
                    longitudinal: -0.5,
                    lateral: 0.0,
                    sprint: false,
                    keep_facing: true,
                },
            ];
            let mut effective = planned;
            if ball.phase == BallPhase::Possessed {
                effective[0].sprint = false;
            }
            let mut order: Vec<usize> = (0..players.len()).collect();
            order.sort_by_key(|&s| players[s].entity);
            rec.stage = LOCOMOTION_STAGE;
            let mut next = players.clone();
            for &slot in &order {
                let p = players[slot];
                let pose = locomotion::advance(
                    &mut rec,
                    Pose {
                        position: Vec2::new(p.position[0], p.position[1]),
                        velocity: Vec2::new(p.velocity[0], p.velocity[1]),
                        heading: p.heading,
                    },
                    effective[slot],
                    &physical,
                    step,
                    half,
                    false,
                    None,
                );
                next[slot] = Player {
                    position: [pose.position.x, pose.position.y, 0.0],
                    velocity: [pose.velocity.x, pose.velocity.y, 0.0],
                    heading: pose.heading,
                    ..p
                };
            }
            rec.stage = 2;
            rec.push(MathFn::Sin, &[0.25f64], 0.0f64);
            let mut draws = Vec::new();
            let mut release_math = Value::Null;
            let mut stepped = Value::Null;
            let next_ball = if ball.phase == BallPhase::Possessed {
                let value = rng.next_raw();
                draws.push(json!({ "site": "TackleAttempt", "actor": 3, "value": value }));
                let start = rec.rows.len();
                let mut record = |site: DrawSite, actor, value| {
                    draws.push(
                        json!({ "site": format!("{site:?}"), "actor": actor, "value": value }),
                    );
                };
                let pending = pass_intent(&initial["latent"]["contact"]["pending"]).unwrap();
                let released = passing_runtime::release(
                    &mut rec,
                    &roster,
                    &snapshots(&next),
                    &[0, 1, 0],
                    &pending,
                    &ball,
                    &mut rng,
                    Some(&mut record),
                )
                .unwrap();
                release_math = json!({ "start": start, "end": rec.rows.len() });
                released
            } else {
                rec.stage = BALL_STAGE;
                let step = ball::step(
                    &mut rec,
                    ball,
                    &FootballProperties::REFERENCE,
                    bounds,
                    1.0 / RATE,
                )
                .unwrap()
                .ball;
                stepped = ball_json(&step);
                step
            };
            let events = if tick == 3 {
                json!([{ "kind": "PassPreparing", "tick": tick, "playerId": 1 }])
            } else {
                json!([{ "kind": "MovementIntentApplied", "tick": tick, "playerId": 1 }])
            };
            let intents: Vec<Value> = planned
                .iter()
                .enumerate()
                .map(|(slot, m)| {
                    json!({
                        "slot": slot,
                        "move": { "longitudinalb": m.longitudinal.hex(), "lateralb": m.lateral.hex(),
                                  "sprint": m.sprint, "keepFacing": m.keep_facing },
                        "commanded": false,
                    })
                })
                .collect();
            ticks.push(json!({
                "state": state(tick, &next, &next_ball, 1.0, rng.state()),
                "plannedIntents": intents,
                "proposedPlayers": next.iter().map(player_json).collect::<Vec<_>>(),
                "steppedBall": stepped,
                "releaseMath": release_math,
                "events": events,
                "draws": draws,
                "math": rec.rows,
            }));
            players = next;
            ball = next_ball;
        }
        let physical_rows: Vec<Value> = players
            .iter()
            .map(|_| {
                let p = physical;
                json!({
                    "massKilogramsb": p.mass_kilograms.hex(),
                    "maxSpeedMetersPerSecondb": p.max_speed_meters_per_second.hex(),
                    "maxSprintSpeedMetersPerSecondb": p.max_sprint_speed_meters_per_second.hex(),
                    "accelerationMetersPerSecondSquaredb": p.acceleration_meters_per_second_squared.hex(),
                    "brakingMetersPerSecondSquaredb": p.braking_meters_per_second_squared.hex(),
                    "turnRateRadiansPerSecondb": p.turn_rate_radians_per_second.hex(),
                    "heightMetersb": p.height_meters.hex(),
                    "groundTractionb": p.ground_traction.hex(),
                })
            })
            .collect();
        let f = FootballProperties::REFERENCE;
        json!({
            "format": "opengridiron.golden",
            "schemaVersion": 5,
            "case": { "id": "synthetic" },
            "metadata": { "configuration": {
                "tickRateHz": 60,
                "field": { "goalLineDistanceMetersb": 91.44f64.hex(),
                           "endZoneDepthMetersb": 9.144f64.hex(),
                           "widthMetersb": 48.768f64.hex() },
            } },
            "resolved": {
                "lineOfScrimmageXMetersb": (-2.0f32).hex(),
                "attackSign": 1,
                "offense": { "assignments": [
                    { "slot": 0, "kind": "PassProtect", "route": "Slant", "depthMetersb": 0f32.hex() },
                    { "slot": 1, "kind": "PassRoute", "route": "Streak", "depthMetersb": 16f32.hex() },
                ] },
                "ratings": {
                    "physicals": physical_rows,
                    "quarterback": {
                        "maximumThrowMetersPerSecondb": 30f32.hex(), "accuracyb": 0.85f32.hex(),
                        "releaseSpeedb": 0.75f32.hex(), "footworkb": 0.8f32.hex(),
                        "mechanicsb": 0.8f32.hex(), "movingAccuracyb": 0.65f32.hex(),
                        "movingStrengthb": 0.8f32.hex(), "orientationSensitivityb": 0.55f32.hex(),
                        "anticipationb": 0.9f32.hex(),
                    },
                },
                "practiceHalfExtents": { "xb": half.x.hex(), "yb": half.y.hex() },
                "football": {
                    "massKilogramsb": f.mass_kilograms.hex(),
                    "lengthMetersb": f.length_meters.hex(),
                    "radiusMetersb": f.radius_meters.hex(),
                    "gravityMetersPerSecondSquaredb": f.gravity_meters_per_second_squared.hex(),
                    "quadraticDragb": f.quadratic_drag.hex(),
                    "spiralRadiansPerSecondb": f.spiral_radians_per_second.hex(),
                    "restitutionb": f.restitution.hex(),
                    "groundFrictionb": f.ground_friction.hex(),
                },
            },
            "initial": initial,
            "ticks": ticks,
        })
    }

    /// Indices `(tick, math row)` of rows with `stage` (and `fn`, when given).
    fn rows(doc: &Value, stage: u8, func: Option<MathFn>) -> Vec<(usize, usize)> {
        let mut out = Vec::new();
        for (t, tick) in doc["ticks"].as_array().unwrap().iter().enumerate() {
            for (i, row) in tick["math"].as_array().unwrap().iter().enumerate() {
                if row[0] == stage && func.is_none_or(|f| row[1] == f as u8) {
                    out.push((t, i));
                }
            }
        }
        out
    }

    fn fail(doc: &Value) -> String {
        let r = replay(doc, Stages::default()).unwrap();
        assert!(!r.exact(), "expected a divergence: {}", r.line());
        r.line()
    }

    #[test]
    fn synthetic_trace_replays_bit_exact() {
        let doc = fixture();
        assert!(!rows(&doc, LOCOMOTION_STAGE, Some(MathFn::Atan2)).is_empty());
        assert_eq!(rows(&doc, BALL_STAGE, None).len(), 2 * 23);
        let r = replay(&doc, Stages::default()).unwrap();
        assert!(r.exact(), "{}", r.line());
        let (l, b) = (r.locomotion.as_ref().unwrap(), r.ball.as_ref().unwrap());
        assert_eq!((l.replayed, l.tape_consumed), (3 * 24, l.tape_entries));
        assert_eq!((b.replayed, b.compared, b.tape_consumed), (23, 23, 46));
        let only = replay(&doc, stages(&["--stage".into(), "ball".into()]).unwrap()).unwrap();
        assert!(only.locomotion.is_none() && only.exact());
    }

    #[test]
    fn ball_compares_the_stepped_ball_not_the_committed_one() {
        // Contact knocks the last tick's ball loose after `Step`: the committed ball changes,
        // the captured step output does not, so the tick is still compared in full.
        let mut doc = fixture();
        doc["ticks"][23]["state"]["ball"]["phase"] = "Loose".into();
        let r = replay(&doc, Stages::default()).unwrap();
        assert!(r.exact(), "{}", r.line());
        assert_eq!(r.ball.as_ref().unwrap().compared, 23);
        doc["ticks"][23]["steppedBall"]["velocity"]["xb"] = 0.5f32.hex().into();
        let line = fail(&doc);
        assert!(
            line.contains("first: tick 24 ball velocity.x expected 3f000000"),
            "{line}"
        );
        doc["ticks"][23]["steppedBall"] = Value::Null;
        assert!(fail(&doc).contains("first: tick 24 previous ball InFlight has no steppedBall"));
        let mut doc = fixture();
        doc["ticks"][0]["steppedBall"] = doc["ticks"][1]["steppedBall"].clone();
        assert!(fail(&doc).contains("first: tick 1 steppedBall after a Possessed ball"));
    }

    #[test]
    fn release_replays_its_tape_span_and_draws() {
        let doc = fixture();
        let only = replay(&doc, stages(&["--stage".into(), "release".into()]).unwrap()).unwrap();
        assert!(only.ball.is_none() && only.exact(), "{}", only.line());
        let release = only.release.as_ref().unwrap();
        let stage = &release.stage;
        assert_eq!((stage.replayed, release.preparations), (1, 1));
        assert!(stage.tape_entries > 0 && stage.tape_consumed == stage.tape_entries);
        let row = &only.release_rows()[0];
        assert!(
            row.starts_with("| synthetic | 1 | 2 | Streak | Touch | "),
            "{row}"
        );
        assert!(row.ends_with(" | 9 | exact |"), "{row}");

        type Corrupt = fn(&mut Value);
        let perturbed: [(&str, Corrupt); 5] = [
            ("first: tick 1 launched ball velocity.y", |d| {
                d["ticks"][0]["state"]["ball"]["velocity"]["yb"] = 1f32.hex().into()
            }),
            ("first: tick 1 release draws expected", |d| {
                d["ticks"][0]["draws"][4]["value"] = 5.into()
            }),
            ("first: tick 1 pre-release draw 0 (TackleAttempt)", |d| {
                d["ticks"][0]["draws"][0]["value"] = 5.into()
            }),
            (
                "first: tick 3 preparation deadline expected 17, actual 18",
                |d| d["ticks"][2]["state"]["latent"]["contact"]["deadline"] = 17.into(),
            ),
            ("(past end): expected end of tape", |d| {
                let end = d["ticks"][0]["releaseMath"]["end"].as_u64().unwrap();
                d["ticks"][0]["releaseMath"]["end"] = (end - 1).into();
            }),
        ];
        for (want, corrupt) in perturbed {
            let mut doc = fixture();
            corrupt(&mut doc);
            let r = replay(&doc, stages(&["--stage".into(), "release".into()]).unwrap()).unwrap();
            assert!(
                !r.exact() && r.line().contains(want),
                "{want}: {}",
                r.line()
            );
            if !want.contains("preparation") {
                assert!(r.release_rows()[0].ends_with("| FAIL |"));
            }
        }
        let mut doc = fixture();
        doc["ticks"][0]["releaseMath"]["start"] = 0.into();
        let e = replay(&doc, Stages::default()).err().unwrap();
        assert!(e.contains("releaseMath row math[0] has stage 0"), "{e}");
    }

    #[test]
    fn carrier_gate_is_reproduced() {
        let mut doc = fixture();
        // Without the stamina gate the tired carrier would sprint on tick 1.
        doc["initial"]["latent"]["contact"]["stamina"][0]["valueb"] = 1.0f32.hex().into();
        let line = fail(&doc);
        assert!(line.contains("first: tick 1 player 1 position.x"), "{line}");
        // A null stamina array is C#'s default (fully rested).
        doc["initial"]["latent"]["contact"]["stamina"] = Value::Null;
        assert!(fail(&doc).contains("first: tick 1 player 1 position.x"));
    }

    #[test]
    fn perturbed_result_bit_is_a_field_divergence() {
        // Stage-1 rows of tick 6 in entity order: player 2 (atan2, cos, sin), player 3 (keeps
        // facing: cos, sin), player 1 (atan2, cos, sin). Many low result bits are masked by the
        // f32 cast; these two flips are not.
        let flip = |doc: &mut Value, nth: usize, bit: u32| {
            let (t, i) = rows(doc, LOCOMOTION_STAGE, None)
                .into_iter()
                .filter(|&(t, _)| t == 5)
                .nth(nth)
                .unwrap();
            let row = &mut doc["ticks"][t]["math"][i];
            let v = u64::from_str_radix(row[5].as_str().unwrap(), 16).unwrap() ^ (1 << bit);
            row[5] = format!("{v:016x}").into();
            row[1].clone()
        };
        let mut doc = fixture();
        assert_eq!(flip(&mut doc, 1, 51), MathFn::Cos as u8);
        let line = fail(&doc);
        assert!(line.contains("1 ticks diverged"), "{line}");
        assert!(
            line.contains("first: tick 6 player 2 position.x expected"),
            "{line}"
        );

        // A perturbed atan2 result moves the heading, so the next call's arg leaves the tape.
        let mut doc = fixture();
        assert_eq!(flip(&mut doc, 5, 40), MathFn::Atan2 as u8);
        let line = fail(&doc);
        assert!(
            line.contains(
                "first: tick 6 locomotion tape[6] (math[7]): expected Cos/F64(0000000000000000"
            ),
            "{line}"
        );

        let mut doc = fixture();
        let (t, i) = rows(&doc, BALL_STAGE, Some(MathFn::Cos))[3];
        let row = &mut doc["ticks"][t]["math"][i];
        let flipped = u32::from_str_radix(row[5].as_str().unwrap(), 16).unwrap() ^ (1 << 12);
        row[5] = format!("{flipped:08x}").into();
        assert!(fail(&doc).contains("ball orientation."));
    }

    #[test]
    fn missing_tape_entries_are_tape_divergences() {
        let mut doc = fixture();
        let (t, i) = rows(&doc, LOCOMOTION_STAGE, None)[0];
        doc["ticks"][t]["math"].as_array_mut().unwrap().remove(i);
        // The release span no longer lines up; this test is about the locomotion tape.
        doc["ticks"][t]["releaseMath"] = Value::Null;
        let line = fail(&doc);
        assert!(
            line.contains("tick 1 locomotion tape[0] (math[1])"),
            "{line}"
        );

        let mut doc = fixture();
        let (t, i) = *rows(&doc, BALL_STAGE, None).last().unwrap();
        doc["ticks"][t]["math"].as_array_mut().unwrap().remove(i);
        let line = fail(&doc);
        assert!(
            line.contains("ball tape[1] (past end): expected end of tape"),
            "{line}"
        );
        assert!(line.contains("1 ticks incomplete"), "{line}");

        // An extra ball row on a tick without a step is left unconsumed.
        let mut doc = fixture();
        let extra = json!([3, 0, 0, "3f000000", null, "3ef57744"]);
        doc["ticks"][0]["math"].as_array_mut().unwrap().push(extra);
        assert!(fail(&doc).contains("tick 1 ball tape: 1 of 1 entries unconsumed"));
    }

    #[test]
    fn malformed_input_is_an_error_not_a_panic() {
        type Corrupt = fn(&mut Value);
        let cases: [(&str, Corrupt); 6] = [
            ("schemaVersion", |d| d["schemaVersion"] = 3.into()),
            ("math[1]: arg0", |d| {
                d["ticks"][0]["math"][1][3] = "xyz".into()
            }),
            ("fn: expected 0..=8", |d| {
                d["ticks"][0]["math"][1][1] = 9.into()
            }),
            ("non-finite result", |d| {
                d["ticks"][0]["math"][1][5] = format!("{:016x}", f64::NAN.to_bits()).into()
            }),
            ("non-finite pose", |d| {
                d["initial"]["players"][0]["headingb"] = f64::INFINITY.hex().into()
            }),
            ("plannedIntents", |d| {
                d["ticks"][2]["plannedIntents"]
                    .as_array_mut()
                    .unwrap()
                    .pop();
            }),
        ];
        for (want, corrupt) in cases {
            let mut doc = fixture();
            corrupt(&mut doc);
            let e = replay(&doc, Stages::default()).err().expect(want);
            assert!(e.contains(want), "{want}: {e}");
        }
        assert!(stages(&["--stage".into(), "contact".into()]).is_none());
        assert!(stages(&["--bogus".into()]).is_none());
    }
}
