// SPDX-License-Identifier: Apache-2.0
//! Fixed determinism workload (D-029, D-040): native and wasm32 must produce identical canonical
//! bytes. Each result is one operation; [`Workload::ops`] maps byte offsets back to operations so
//! a native/wasm diff can name the first divergent one.

use crate::ball::{self, BallPhase, BallSnapshot, FootballProperties};
use crate::math::LibmMath;
use crate::num::*;
use crate::rng::SplitMix64;
use alloc::vec::Vec;

/// RNG draws per workload run.
pub const DRAWS: usize = 10_000;

/// Seeds the native test and the Node wasm runner both evaluate.
pub const SEEDS: [u64; 5] = [0, 1, 42, 0xDEAD_BEEF, u64::MAX];

/// One recorded result: where its bytes start, which workload row produced it, and what it is.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Op {
    pub offset: u32,
    pub row: u32,
    pub label: &'static str,
}

/// Canonical bytes plus the parallel op-index table (`ops[i]` covers
/// `ops[i].offset..ops[i + 1].offset`).
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Workload {
    pub bytes: Vec<u8>,
    pub ops: Vec<Op>,
    /// Length of the seeded section (rows `0..DRAWS / 4`); the fixed edge rows follow it.
    pub seeded_len: usize,
}

impl Workload {
    /// Index of the op whose bytes contain `offset` (an offset past the end maps to the last op).
    pub fn op_at(&self, offset: usize) -> usize {
        self.ops
            .partition_point(|op| op.offset as usize <= offset)
            .saturating_sub(1)
    }
}

/// FNV-1a 64 of [`canonical_bytes`].
pub fn detcheck(seed: u64) -> u64 {
    fnv1a64(&canonical_bytes(seed))
}

pub fn fnv1a64(bytes: &[u8]) -> u64 {
    bytes.iter().fold(0xcbf2_9ce4_8422_2325, |h, &b| {
        (h ^ u64::from(b)).wrapping_mul(0x0000_0100_0000_01b3)
    })
}

pub fn canonical_bytes(seed: u64) -> Vec<u8> {
    workload(seed).bytes
}

/// 10k draws plus mixed `num` and Vec math, then fixed edge rows (subnormals, ±0, zero-length
/// normalize, huge/tiny magnitudes, lerp edge values), NaN/±Inf rows for the C#-semantics
/// wrappers and fixed ball-step scenarios, as little-endian raw bits. NaN is canonicalized, since
/// wasm does not guarantee NaN payloads.
pub fn workload(seed: u64) -> Workload {
    let mut w = Writer {
        bytes: Vec::with_capacity(DRAWS / 4 * 240 + 64 * 1024),
        ops: Vec::with_capacity(DRAWS / 4 * 44 + 8 * 1024),
        row: 0,
    };
    seeded_rows(&mut w, seed);
    let seeded_len = w.bytes.len();
    edge_rows(&mut w);
    nonfinite_rows(&mut w);
    ball_rows(&mut w);
    Workload {
        bytes: w.bytes,
        ops: w.ops,
        seeded_len,
    }
}

struct Writer {
    bytes: Vec<u8>,
    ops: Vec<Op>,
    row: u32,
}

impl Writer {
    fn op(&mut self, label: &'static str, bits: &[u8]) {
        self.ops.push(Op {
            offset: self.bytes.len() as u32,
            row: self.row,
            label,
        });
        self.bytes.extend_from_slice(bits);
    }
    fn u64(&mut self, label: &'static str, x: u64) {
        self.op(label, &x.to_le_bytes());
    }
    fn f64(&mut self, label: &'static str, x: f64) {
        let bits = if x.is_nan() {
            0x7ff8_0000_0000_0000
        } else {
            x.to_bits()
        };
        self.u64(label, bits);
    }
    fn f32(&mut self, label: &'static str, x: f32) {
        let bits = if x.is_nan() { 0x7fc0_0000 } else { x.to_bits() };
        self.op(label, &bits.to_le_bytes());
    }
}

// Unchanged since P1-B: its bytes are still covered by the original pinned digests.
fn seeded_rows(w: &mut Writer, seed: u64) {
    let mut rng = SplitMix64::new(seed);
    for _ in 0..DRAWS / 4 {
        let raw = rng.next_raw();
        let u = rng.next_unit_interval_raw();
        let v = rng.next_unit_interval_raw();
        let wv = rng.next_unit_interval_raw();
        let x = u * 20.0 - 10.0;
        w.u64("draw", raw);

        for (label, r) in [
            ("u", u),
            ("sin", sin(x)),
            ("cos", cos(x)),
            ("tan", tan(x * 0.1)),
            ("atan2", atan2(x, v - 0.5)),
            ("acos", acos(v * 2.0 - 1.0)),
            ("exp", exp(x * 0.5)),
            ("pow", pow(v, 1.0 + wv)),
            ("log", log(wv + 1e-9)),
            ("sqrt", sqrt(u)),
            ("round_ties_even", round_ties_even(x * 4.0)),
            ("canon_zero", canon_zero(x * 0.0)),
            ("min_cs", min_cs(x, -x)),
            ("max_cs", max_cs(x * 0.0, -(x * 0.0))),
            ("clamp_cs", clamp_cs(x, -5.0, 5.0)),
        ] {
            w.f64(label, r);
        }

        let (xf, vf, wf) = (x as f32, v as f32, wv as f32);
        for (label, r) in [
            ("sinf", sinf(xf)),
            ("cosf", cosf(xf)),
            ("tanf", tanf(xf * 0.1)),
            ("atan2f", atan2f(xf, vf - 0.5)),
            ("acosf", acosf(vf * 2.0 - 1.0)),
            ("expf", expf(xf * 0.5)),
            ("powf", powf(vf, 1.0 + wf)),
            ("logf", logf(wf + 1e-6)),
            ("sqrtf", sqrtf(vf)),
            ("round_ties_evenf", round_ties_evenf(xf * 4.0)),
            ("canon_zerof", canon_zerof(xf * 0.0)),
            ("min_csf", min_csf(xf, -xf)),
            ("max_csf", max_csf(xf * 0.0, -(xf * 0.0))),
        ] {
            w.f32(label, r);
        }

        let a = Vec3::new(xf, vf * 3.0, wf - 0.5);
        let b = Vec3::new(-wf, xf * 0.25, vf);
        let p = Vec2::new(xf, wf);
        let q = Vec2::new(vf, -xf).normalize();
        vec3_ops(w, a, b);
        let l = a.lerp(b, wf);
        w.f32("Vec3.lerp.x", l.x);
        w.f32("Vec3.lerp.y", l.y);
        w.f32("Vec3.lerp.z", l.z);
        w.f32("Vec2.dot", p.dot(q));
        w.f32("Vec2.length", p.length());
        w.f32("Vec2.distance", p.distance(q));
        let pl = p.lerp(q, vf);
        w.f32("Vec2.lerp.x", pl.x);
        w.f32("Vec2.lerp.y", pl.y);
        w.row += 1;
    }
}

fn vec3_ops(w: &mut Writer, a: Vec3, b: Vec3) {
    let n = a.normalize();
    w.f32("Vec3.dot", a.dot(b));
    w.f32("Vec3.length", a.length());
    w.f32("Vec3.length_squared", a.length_squared());
    w.f32("Vec3.distance", a.distance(b));
    w.f32("Vec3.normalize.x", n.x);
    w.f32("Vec3.normalize.y", n.y);
    w.f32("Vec3.normalize.z", n.z);
}

const SUB64: f64 = f64::from_bits(1);
const SUB32: f32 = f32::from_bits(1);

/// Scalar edge inputs: ±0, subnormals, the normal boundary, huge/tiny magnitudes, midpoints.
const EDGE64: [f64; 15] = [
    0.0,
    -0.0,
    SUB64,
    -SUB64,
    f64::MIN_POSITIVE / 2.0,
    f64::MIN_POSITIVE,
    1e-300,
    -1e300,
    f64::MAX,
    f64::MIN,
    0.5,
    -0.5,
    1.0,
    -1.0,
    2.5,
];
const EDGE32: [f32; 15] = [
    0.0,
    -0.0,
    SUB32,
    -SUB32,
    f32::MIN_POSITIVE / 2.0,
    f32::MIN_POSITIVE,
    1e-30,
    -1e30,
    f32::MAX,
    f32::MIN,
    0.5,
    -0.5,
    1.0,
    -1.0,
    2.5,
];

/// Vector edges: zero / negative zero (zero-length normalize), subnormal, tiny (length² underflows
/// to 0), huge (length² overflows), mixed magnitudes, and an ordinary vector.
const EDGE_VECS: [Vec3; 8] = [
    Vec3::new(0.0, 0.0, 0.0),
    Vec3::new(-0.0, -0.0, -0.0),
    Vec3::new(SUB32, -SUB32, 0.0),
    Vec3::new(1e-30, -1e-30, 1e-30),
    Vec3::new(1e38, -1e38, 1e38),
    Vec3::new(f32::MAX, f32::MIN, 0.0),
    Vec3::new(3e38, 1e-40, -0.0),
    Vec3::new(3.0, 4.0, 12.0),
];

/// Lerp `t`: endpoints, ±0, midpoint, extrapolation, a subnormal and the largest value below 1.
const LERP_T: [f32; 8] = [0.0, -0.0, 1.0, 0.5, -1.0, 2.0, SUB32, 0.999_999_94];

fn edge_rows(w: &mut Writer) {
    for (i, &x) in EDGE64.iter().enumerate() {
        let y = EDGE64[(i + 1) % EDGE64.len()];
        for (label, r) in [
            ("edge sin", sin(x)),
            ("edge cos", cos(x)),
            ("edge tan", tan(x)),
            ("edge atan2", atan2(x, y)),
            ("edge acos", acos(x)),
            ("edge exp", exp(x)),
            ("edge pow", pow(x, y)),
            ("edge log", log(x)),
            ("edge sqrt", sqrt(x)),
            ("edge round_ties_even", round_ties_even(x)),
            ("edge canon_zero", canon_zero(x)),
            ("edge min_cs", min_cs(x, y)),
            ("edge max_cs", max_cs(x, y)),
            ("edge clamp_cs", clamp_cs(x, -1.0, 1.0)),
        ] {
            w.f64(label, r);
        }
        w.row += 1;
    }
    for (i, &x) in EDGE32.iter().enumerate() {
        let y = EDGE32[(i + 1) % EDGE32.len()];
        for (label, r) in [
            ("edge sinf", sinf(x)),
            ("edge cosf", cosf(x)),
            ("edge tanf", tanf(x)),
            ("edge atan2f", atan2f(x, y)),
            ("edge acosf", acosf(x)),
            ("edge expf", expf(x)),
            ("edge powf", powf(x, y)),
            ("edge logf", logf(x)),
            ("edge sqrtf", sqrtf(x)),
            ("edge round_ties_evenf", round_ties_evenf(x)),
            ("edge canon_zerof", canon_zerof(x)),
            ("edge min_csf", min_csf(x, y)),
            ("edge max_csf", max_csf(x, y)),
            ("edge clamp_csf", clamp_cs(x, -1.0, 1.0)),
        ] {
            w.f32(label, r);
        }
        w.row += 1;
    }
    for (i, &a) in EDGE_VECS.iter().enumerate() {
        let b = EDGE_VECS[(i + 1) % EDGE_VECS.len()];
        vec3_ops(w, a, b);
        let (p, q) = (Vec2::new(a.x, a.y), Vec2::new(b.x, b.y));
        let n = p.normalize();
        w.f32("Vec2.dot", p.dot(q));
        w.f32("Vec2.length", p.length());
        w.f32("Vec2.length_squared", p.length_squared());
        w.f32("Vec2.distance", p.distance(q));
        w.f32("Vec2.normalize.x", n.x);
        w.f32("Vec2.normalize.y", n.y);
        for t in LERP_T {
            let l = a.lerp(b, t);
            w.f32("Vec3.lerp.x", l.x);
            w.f32("Vec3.lerp.y", l.y);
            w.f32("Vec3.lerp.z", l.z);
            let l = p.lerp(q, t);
            w.f32("Vec2.lerp.x", l.x);
            w.f32("Vec2.lerp.y", l.y);
        }
        w.row += 1;
    }
}

/// Operands for the NaN/±Inf rows (D-060). Each ordered pair goes through `min_cs`/`max_cs` and
/// each value through `clamp_cs` with every [`CLAMP_BOUNDS`] pair, in f64 and f32. Expected .NET
/// results are pinned by `num`'s `min_max_clamp_match_dotnet_nan_and_infinity` test.
const NONFINITE: [f64; 6] = [f64::NAN, f64::INFINITY, f64::NEG_INFINITY, 1.0, -0.0, 0.0];

/// Clamp bounds that never trip the `min > max` panic: infinite, NaN and degenerate ranges.
const CLAMP_BOUNDS: [(f64, f64); 7] = [
    (f64::NEG_INFINITY, f64::INFINITY),
    (f64::NAN, 1.0),
    (-1.0, f64::NAN),
    (f64::NAN, f64::NAN),
    (f64::INFINITY, f64::INFINITY),
    (f64::NEG_INFINITY, f64::NEG_INFINITY),
    (-1.0, 1.0),
];

fn nonfinite_rows(w: &mut Writer) {
    for &a in &NONFINITE {
        for &b in &NONFINITE {
            w.f64("nonfinite min_cs", min_cs(a, b));
            w.f64("nonfinite max_cs", max_cs(a, b));
            w.f32("nonfinite min_csf", min_csf(a as f32, b as f32));
            w.f32("nonfinite max_csf", max_csf(a as f32, b as f32));
        }
        for (lo, hi) in CLAMP_BOUNDS {
            w.f64("nonfinite clamp_cs", clamp_cs(a, lo, hi));
            w.f32(
                "nonfinite clamp_csf",
                clamp_cs(a as f32, lo as f32, hi as f32),
            );
        }
        w.row += 1;
    }
}

/// A fixed `ball::step` run: one row per tick (flags as a u64, then 17 f32 state fields),
/// starting from `ball`.
struct BallScenario {
    ball: BallSnapshot,
    half_extents: Vec2,
    rate_hz: f64,
    ticks: u32,
}

const fn loose(position: Vec3, velocity: Vec3, angular_velocity: Vec3) -> BallSnapshot {
    BallSnapshot {
        id: 1,
        phase: BallPhase::Loose,
        owner: None,
        position,
        velocity,
        orientation: Quaternion::IDENTITY,
        angular_velocity,
    }
}

const FIELD: Vec2 = Vec2::new(60.0, 30.0);

/// Flight, bounce, roll and wall contact (D-060). `ball_scenarios_cover_each_contact_kind` checks
/// that each kind actually occurs.
const BALL_SCENARIOS: [BallScenario; 5] = [
    // A spiral pass (zero spin: step applies the reference spiral) that lands, bounces, rolls
    // and settles.
    BallScenario {
        ball: BallSnapshot {
            phase: BallPhase::InFlight,
            orientation: Quaternion::new(0.0, -0.3, 0.1, 0.95),
            ..loose(
                Vec3::new(0.0, 0.0, 2.0),
                Vec3::new(15.0, 2.0, 9.0),
                Vec3::ZERO,
            )
        },
        half_extents: FIELD,
        rate_hz: 60.0,
        ticks: 300,
    },
    // The same throw at 30 Hz: four 1/120 s chunks leave a residual fifth chunk.
    BallScenario {
        ball: BallSnapshot {
            phase: BallPhase::InFlight,
            ..loose(
                Vec3::new(0.0, 0.0, 2.0),
                Vec3::new(15.0, 2.0, 9.0),
                Vec3::ZERO,
            )
        },
        half_extents: FIELD,
        rate_hz: 30.0,
        ticks: 60,
    },
    // A loose ball that hits the +y sideline in flight, then drops at the wall.
    BallScenario {
        ball: loose(
            Vec3::new(0.0, 27.0, 1.5),
            Vec3::new(2.0, 12.0, 3.0),
            Vec3::new(0.0, 4.0, 1.0),
        ),
        half_extents: FIELD,
        rate_hz: 60.0,
        ticks: 90,
    },
    // A ball rolling on the ground into the +x boundary.
    BallScenario {
        ball: loose(
            Vec3::new(55.0, 0.0, 0.086),
            Vec3::new(12.0, 1.0, 0.0),
            Vec3::new(0.0, 6.0, 0.0),
        ),
        half_extents: FIELD,
        rate_hz: 60.0,
        ticks: 60,
    },
    // A ball that starts outside the practice area is clamped back and stopped.
    BallScenario {
        ball: loose(
            Vec3::new(61.0, -5.0, 3.0),
            Vec3::new(4.0, 0.0, 1.0),
            Vec3::ZERO,
        ),
        half_extents: FIELD,
        rate_hz: 60.0,
        ticks: 3,
    },
];

fn ball_rows(w: &mut Writer) {
    let props = FootballProperties::REFERENCE;
    for scenario in &BALL_SCENARIOS {
        let dt = (1.0 / scenario.rate_hz) as f32;
        let mut ball = scenario.ball;
        for _ in 0..scenario.ticks {
            let Ok(s) = ball::step(&mut LibmMath, ball, &props, scenario.half_extents, dt) else {
                // Never taken (the coverage test steps every scenario without error).
                w.u64("ball error", u64::MAX);
                w.row += 1;
                break;
            };
            ball = s.ball;
            let flags = u64::from(s.ground_contact)
                | u64::from(s.out_of_bounds) << 1
                | (ball.phase as u64) << 8;
            w.u64("ball flags", flags);
            let o = ball.orientation;
            for (label, x) in [
                ("ball position.x", ball.position.x),
                ("ball position.y", ball.position.y),
                ("ball position.z", ball.position.z),
                ("ball velocity.x", ball.velocity.x),
                ("ball velocity.y", ball.velocity.y),
                ("ball velocity.z", ball.velocity.z),
                ("ball orientation.x", o.x),
                ("ball orientation.y", o.y),
                ("ball orientation.z", o.z),
                ("ball orientation.w", o.w),
                ("ball angular.x", ball.angular_velocity.x),
                ("ball angular.y", ball.angular_velocity.y),
                ("ball angular.z", ball.angular_velocity.z),
                ("ball sweep_end.x", s.sweep_end.x),
                ("ball sweep_end.y", s.sweep_end.y),
                ("ball sweep_end.z", s.sweep_end.z),
                ("ball sweep_seconds", s.sweep_seconds),
            ] {
                w.f32(label, x);
            }
            w.row += 1;
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn fnv1a64_reference() {
        // Published FNV-1a 64 test vectors.
        assert_eq!(fnv1a64(b""), 0xcbf29ce484222325);
        assert_eq!(fnv1a64(b"a"), 0xaf63dc4c8601ec8c);
        assert_eq!(fnv1a64(b"foobar"), 0x85944171f73967e8);
    }

    #[test]
    fn workload_is_stable_and_seed_sensitive() {
        assert_eq!(workload(7), workload(7));
        assert_ne!(detcheck(0), detcheck(1));
        let wl = workload(0);
        assert_eq!(wl.seeded_len, DRAWS / 4 * (8 + 15 * 8 + 28 * 4));
        let edge = EDGE64.len() * 14 * 8
            + EDGE32.len() * 14 * 4
            + EDGE_VECS.len() * (13 + LERP_T.len() * 5) * 4;
        let n = NONFINITE.len();
        let nonfinite = n * (n * 24 + CLAMP_BOUNDS.len() * 12);
        let ticks: usize = BALL_SCENARIOS.iter().map(|s| s.ticks as usize).sum();
        assert_eq!(
            wl.bytes.len(),
            wl.seeded_len + edge + nonfinite + ticks * (8 + 17 * 4)
        );
        assert_eq!(
            wl.ops.len(),
            DRAWS / 4 * 44
                + 30 * 14
                + EDGE_VECS.len() * 53
                + n * (n * 4 + CLAMP_BOUNDS.len() * 2)
                + ticks * 18
        );
    }

    #[test]
    fn op_table_is_parallel_and_structure_is_seed_independent() {
        let wl = workload(1);
        let widths_ok = wl.ops.windows(2).all(|p| {
            let width = p[1].offset - p[0].offset;
            (width == 4 || width == 8) && p[1].row >= p[0].row
        });
        assert!(widths_ok);
        assert_eq!(wl.ops[0].offset, 0);
        let last = wl.ops.last().unwrap();
        assert_eq!(wl.bytes.len() - last.offset as usize, 4);
        assert_eq!(wl.op_at(0), 0);
        assert_eq!(wl.op_at(7), 0);
        assert_eq!(wl.op_at(8), 1);
        assert_eq!(wl.op_at(wl.bytes.len() + 100), wl.ops.len() - 1);
        assert_eq!(wl.ops, workload(u64::MAX).ops);
    }

    #[test]
    fn edge_rows_hit_the_intended_cases() {
        // Zero-length normalize is NaN; huge vectors normalize to 0 (length overflows to inf).
        assert!(Vec3::new(-0.0, -0.0, -0.0).normalize().x.is_nan());
        assert_eq!(EDGE_VECS[4].length(), f32::INFINITY);
        assert_eq!(EDGE_VECS[4].normalize().x, 0.0);
        // Tiny components: length² underflows to 0, so normalize divides by zero.
        assert_eq!(EDGE_VECS[3].length_squared(), 0.0);
        assert!(EDGE32[4].is_subnormal() && EDGE64[4].is_subnormal());
        assert!(LERP_T[6].is_subnormal() && LERP_T[7] < 1.0);
        // No clamp row trips the `min > max` panic.
        assert!(!CLAMP_BOUNDS.iter().any(|&(lo, hi)| lo > hi));
    }

    /// Every scenario steps without error, and together they cover in-flight travel, ground
    /// bounce, rolling, settling, in-flight wall contact, a ground roll into the boundary and
    /// the starts-outside clamp.
    #[test]
    fn ball_scenarios_cover_each_contact_kind() {
        let props = FootballProperties::REFERENCE;
        let radius = props.radius_meters;
        let mut seen = [false; 7];
        for (i, scenario) in BALL_SCENARIOS.iter().enumerate() {
            let dt = (1.0 / scenario.rate_hz) as f32;
            let mut ball = scenario.ball;
            for tick in 0..scenario.ticks {
                let s = ball::step(&mut LibmMath, ball, &props, scenario.half_extents, dt)
                    .unwrap_or_else(|e| panic!("scenario {i} tick {tick}: {e:?}"));
                let p = s.ball.position;
                let at_wall = p.x.abs() == FIELD.x || p.y.abs() == FIELD.y;
                seen[0] |= !s.ground_contact && !s.out_of_bounds && p.z > radius;
                seen[1] |= s.ground_contact && s.ball.velocity.z > 0.0;
                seen[2] |= !s.ground_contact && p.z == radius && s.ball.velocity != Vec3::ZERO;
                seen[3] |= p.z == radius && s.ball.velocity == Vec3::ZERO && !at_wall;
                seen[4] |= s.out_of_bounds && p.z > radius && s.sweep_seconds > 0.0;
                seen[5] |= i == 3 && s.out_of_bounds && p.x == FIELD.x && p.z == radius;
                seen[6] |= s.out_of_bounds && s.sweep_seconds == 0.0;
                ball = s.ball;
            }
        }
        assert_eq!(seen, [true; 7]);
    }
}
