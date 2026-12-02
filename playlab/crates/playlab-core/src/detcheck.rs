// SPDX-License-Identifier: Apache-2.0
//! Fixed determinism workload (D-029): native and wasm32 must produce identical canonical bytes.

use crate::num::*;
use crate::rng::{DrawSite, SplitMix64};
use alloc::vec::Vec;

/// RNG draws per workload run.
pub const DRAWS: usize = 10_000;

/// Seeds the native test and the Node wasm runner both evaluate.
pub const SEEDS: [u64; 5] = [0, 1, 42, 0xDEAD_BEEF, u64::MAX];

/// FNV-1a 64 of [`canonical_bytes`].
pub fn detcheck(seed: u64) -> u64 {
    fnv1a64(&canonical_bytes(seed))
}

pub fn fnv1a64(bytes: &[u8]) -> u64 {
    bytes.iter().fold(0xcbf2_9ce4_8422_2325, |h, &b| {
        (h ^ u64::from(b)).wrapping_mul(0x0000_0100_0000_01b3)
    })
}

/// 10k draws plus mixed `num` and Vec math, as little-endian raw bits (NaN canonicalized,
/// since wasm does not guarantee NaN payloads).
pub fn canonical_bytes(seed: u64) -> Vec<u8> {
    let mut out = Vec::with_capacity(DRAWS / 4 * 400);
    let mut rng = SplitMix64::new(seed);
    for _ in 0..DRAWS / 4 {
        let raw = rng.next_u64(DrawSite::Detcheck, None);
        let u = rng.next_unit_interval(DrawSite::Detcheck, None);
        let v = rng.next_unit_interval(DrawSite::Detcheck, None);
        let w = rng.next_unit_interval(DrawSite::Detcheck, None);
        let x = u * 20.0 - 10.0;
        out.extend_from_slice(&raw.to_le_bytes());

        for r in [
            u,
            sin(x),
            cos(x),
            tan(x * 0.1),
            atan2(x, v - 0.5),
            acos(v * 2.0 - 1.0),
            exp(x * 0.5),
            pow(v, 1.0 + w),
            log(w + 1e-9),
            sqrt(u),
            round_ties_even(x * 4.0),
            canon_zero(x * 0.0),
            min_cs(x, -x),
            max_cs(x * 0.0, -(x * 0.0)),
            clamp_cs(x, -5.0, 5.0),
        ] {
            put64(&mut out, r);
        }

        let (xf, vf, wf) = (x as f32, v as f32, w as f32);
        for r in [
            sinf(xf),
            cosf(xf),
            tanf(xf * 0.1),
            atan2f(xf, vf - 0.5),
            acosf(vf * 2.0 - 1.0),
            expf(xf * 0.5),
            powf(vf, 1.0 + wf),
            logf(wf + 1e-6),
            sqrtf(vf),
            round_ties_evenf(xf * 4.0),
            canon_zerof(xf * 0.0),
            min_csf(xf, -xf),
            max_csf(xf * 0.0, -(xf * 0.0)),
        ] {
            put32(&mut out, r);
        }

        let a = Vec3::new(xf, vf * 3.0, wf - 0.5);
        let b = Vec3::new(-wf, xf * 0.25, vf);
        let n = a.normalize();
        let l = a.lerp(b, wf);
        let p = Vec2::new(xf, wf);
        let q = Vec2::new(vf, -xf).normalize();
        let pl = p.lerp(q, vf);
        for r in [
            a.dot(b),
            a.length(),
            a.length_squared(),
            a.distance(b),
            n.x,
            n.y,
            n.z,
            l.x,
            l.y,
            l.z,
            p.dot(q),
            p.length(),
            p.distance(q),
            pl.x,
            pl.y,
        ] {
            put32(&mut out, r);
        }
    }
    out
}

fn put64(out: &mut Vec<u8>, x: f64) {
    let bits = if x.is_nan() {
        0x7ff8_0000_0000_0000
    } else {
        x.to_bits()
    };
    out.extend_from_slice(&bits.to_le_bytes());
}

fn put32(out: &mut Vec<u8>, x: f32) {
    let bits = if x.is_nan() { 0x7fc0_0000 } else { x.to_bits() };
    out.extend_from_slice(&bits.to_le_bytes());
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
        assert_eq!(canonical_bytes(7), canonical_bytes(7));
        assert_ne!(detcheck(0), detcheck(1));
        assert_eq!(canonical_bytes(0).len(), DRAWS / 4 * (8 + 15 * 8 + 28 * 4));
    }
}
