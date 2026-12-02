// SPDX-License-Identifier: Apache-2.0
//! Injectable transcendental math source (D-069).
//!
//! Every transcendental call in the play path goes through a generic `M: Math`:
//! - [`LibmMath`] (zero-sized) is production and free-running Tier 3. It delegates to [`num`],
//!   so it monomorphizes to the same direct `libm` calls as before: no `dyn`, no allocation.
//! - [`TapeMath`] replays a C# math tape for Tier-2 bit-exact lockstep. It checks each call's
//!   fn id, width and argument bits against the tape and returns the recorded result.
//!
//! `sqrt` is not on the tape: IEEE 754 requires it to be correctly rounded, so libm and .NET agree.

use crate::num;

/// Tape fn id. The discriminants are the wire format shared with the C# `SimMath` tape (P1-H).
#[repr(u8)]
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum MathFn {
    Sin = 0,
    Cos = 1,
    Tan = 2,
    Atan2 = 3,
    Acos = 4,
    Asin = 5,
    Exp = 6,
    Pow = 7,
    Log = 8,
}

/// Tape width id: `f32` (`MathF`) = 0, `f64` (`Math`) = 1.
#[repr(u8)]
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Width {
    F32 = 0,
    F64 = 1,
}

/// One transcendental call. `args` hold raw IEEE bits (an `f32` zero-extended to `u64`); the
/// second slot is 0 for unary functions.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct MathCall {
    pub func: MathFn,
    pub width: Width,
    pub args: [u64; 2],
}

/// One tape entry: the call and its recorded result bits (an `f32` zero-extended to `u64`).
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct TapeEntry {
    pub call: MathCall,
    pub result: u64,
}

/// The first point where the sim's calls left the tape. `expected` is `None` when the tape ran
/// out.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Divergence {
    pub index: usize,
    pub expected: Option<TapeEntry>,
    pub actual: MathCall,
}

/// Raw-bit conversion for the two tape widths.
trait Bits: Copy {
    const WIDTH: Width;
    fn bits(self) -> u64;
    fn from_bits64(bits: u64) -> Self;
}

impl Bits for f32 {
    const WIDTH: Width = Width::F32;
    fn bits(self) -> u64 {
        u64::from(self.to_bits())
    }
    fn from_bits64(bits: u64) -> Self {
        // Truncation only matters on a width mismatch, which is already a recorded divergence.
        f32::from_bits(bits as u32)
    }
}

impl Bits for f64 {
    const WIDTH: Width = Width::F64;
    fn bits(self) -> u64 {
        self.to_bits()
    }
    fn from_bits64(bits: u64) -> Self {
        f64::from_bits(bits)
    }
}

fn call<T: Bits>(func: MathFn, args: &[T]) -> MathCall {
    MathCall {
        func,
        width: T::WIDTH,
        args: [args[0].bits(), args.get(1).map_or(0, |a| a.bits())],
    }
}

/// Production math: `libm` through [`num`].
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct LibmMath;

const _: () = assert!(size_of::<LibmMath>() == 0);

/// Replays a borrowed math tape in call order.
#[derive(Clone, Debug)]
pub struct TapeMath<'a> {
    tape: &'a [TapeEntry],
    cursor: usize,
    divergence: Option<Divergence>,
}

impl<'a> TapeMath<'a> {
    pub fn new(tape: &'a [TapeEntry]) -> Self {
        Self {
            tape,
            cursor: 0,
            divergence: None,
        }
    }

    /// Calls consumed so far. A clean run ends with `cursor() == tape.len()` and no divergence.
    pub fn cursor(&self) -> usize {
        self.cursor
    }

    /// The first divergence, if any. Later mismatches are not recorded.
    pub fn divergence(&self) -> Option<Divergence> {
        self.divergence
    }

    /// Checks `actual` against the next entry and returns its recorded result, even on a
    /// mismatch. Past the end of the tape it records the divergence and returns `fallback()`.
    fn replay<T: Bits>(&mut self, actual: MathCall, fallback: impl FnOnce() -> T) -> T {
        let index = self.cursor;
        self.cursor += 1;
        let expected = self.tape.get(index).copied();
        if expected.is_none_or(|e| e.call != actual) && self.divergence.is_none() {
            self.divergence = Some(Divergence {
                index,
                expected,
                actual,
            });
        }
        expected.map_or_else(fallback, |e| T::from_bits64(e.result))
    }
}

/// Declares every [`Math`] method once and implements it for each source.
macro_rules! math_source {
    ($($name:ident($($a:ident),+): $t:ty => $func:ident;)+) => {
        /// A source of transcendentals. Methods take `&mut self` so a tape can advance its cursor.
        pub trait Math {
            $(fn $name(&mut self, $($a: $t),+) -> $t;)+
        }

        impl Math for LibmMath {
            $(#[inline(always)]
            fn $name(&mut self, $($a: $t),+) -> $t {
                num::$name($($a),+)
            })+
        }

        impl Math for TapeMath<'_> {
            $(fn $name(&mut self, $($a: $t),+) -> $t {
                self.replay(call::<$t>(MathFn::$func, &[$($a),+]), || num::$name($($a),+))
            })+
        }

        #[cfg(test)]
        impl Math for tests::Recorder {
            $(fn $name(&mut self, $($a: $t),+) -> $t {
                let result = num::$name($($a),+);
                self.0.push(TapeEntry {
                    call: call::<$t>(MathFn::$func, &[$($a),+]),
                    result: result.bits(),
                });
                result
            })+
        }
    };
}

math_source! {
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

#[cfg(test)]
mod tests {
    use super::*;
    use crate::ball::{self, BallPhase, BallSnapshot, FootballProperties};
    use crate::kernel::{MoveIntent, PhysicalProperties, Pose};
    use crate::locomotion;
    use crate::num::{Quaternion, Vec2, Vec3};
    use alloc::vec::Vec;

    /// Records every call made through `LibmMath` semantics.
    #[derive(Default)]
    pub(super) struct Recorder(pub(super) Vec<TapeEntry>);

    /// Every trait method once, plus a real locomotion run and ball flight + roll, so the tape
    /// covers the threaded call sites. Returns all outputs as raw bits.
    fn workload<M: Math>(m: &mut M) -> Vec<u64> {
        let mut out = Vec::new();
        for x in [0.3f64, -1.7, 0.0, -0.0, 1e-300, 4.0] {
            let y = x * 0.5 - 0.25;
            out.extend(
                [
                    m.sin(x),
                    m.cos(x),
                    m.tan(x),
                    m.atan2(y, x),
                    m.acos(y),
                    m.asin(y),
                    m.exp(x),
                    m.pow(x.abs(), y),
                    m.log(x.abs()),
                ]
                .map(f64::to_bits),
            );
            let (x, y) = (x as f32, y as f32);
            out.extend(
                [
                    m.sinf(x),
                    m.cosf(x),
                    m.tanf(x),
                    m.atan2f(y, x),
                    m.acosf(y),
                    m.asinf(y),
                    m.expf(x),
                    m.powf(x.abs(), y),
                    m.logf(x.abs()),
                ]
                .map(|r| u64::from(r.to_bits())),
            );
        }

        let mut pose = Pose {
            position: Vec2::new(1.0, 2.0),
            velocity: Vec2::new(3.0, -1.0),
            heading: 0.4,
        };
        let intent = MoveIntent {
            longitudinal: -0.6,
            lateral: 0.8,
            sprint: true,
            keep_facing: false,
        };
        for _ in 0..30 {
            pose = locomotion::advance(
                m,
                pose,
                intent,
                &PhysicalProperties::WIDE_RECEIVER,
                1.0 / 60.0,
                Vec2::new(60.0, 30.0),
                false,
                None,
            );
            out.extend([pose.position.x, pose.position.y].map(|v| u64::from(v.to_bits())));
            out.push(pose.heading.to_bits());
        }

        let mut b = BallSnapshot {
            id: 1,
            phase: BallPhase::InFlight,
            owner: None,
            position: Vec3::new(0.0, 0.0, 2.0),
            velocity: Vec3::new(12.0, 3.0, 4.0),
            orientation: Quaternion::IDENTITY,
            angular_velocity: Vec3::ZERO,
        };
        for _ in 0..90 {
            let s = ball::step(
                m,
                b,
                &FootballProperties::REFERENCE,
                Vec2::new(60.0, 30.0),
                1.0 / 60.0,
            )
            .unwrap();
            b = s.ball;
            let o = b.orientation;
            out.extend([o.x, o.y, o.z, o.w, b.position.x].map(|v| u64::from(v.to_bits())));
        }
        out
    }

    #[test]
    fn libm_math_is_num() {
        assert_eq!(workload(&mut LibmMath), workload(&mut Recorder::default()));
    }

    #[test]
    fn tape_replays_libm_bit_identically() {
        let mut rec = Recorder::default();
        let expected = workload(&mut rec);
        // Both widths, every fn id, and the locomotion (atan2/cos/sin) and ball (sinf/cosf) sites.
        for func in [MathFn::Atan2, MathFn::Cos, MathFn::Sin] {
            assert!(
                rec.0
                    .iter()
                    .any(|e| e.call.func == func && e.call.width == Width::F64)
            );
        }
        let spins = rec.0.iter().filter(|e| e.call.width == Width::F32).count();
        assert!(spins > 6 * 9, "ball rotate calls missing from the tape");

        let mut tape = TapeMath::new(&rec.0);
        assert_eq!(workload(&mut tape), expected);
        assert_eq!(tape.divergence(), None);
        assert_eq!(tape.cursor(), rec.0.len());
    }

    #[test]
    fn corrupted_arg_is_reported_at_its_index() {
        let mut rec = Recorder::default();
        workload(&mut rec);
        let index = rec.0.len() / 2;
        let original = rec.0[index];
        let mut corrupt = rec.0.clone();
        corrupt[index].call.args[0] ^= 1;

        let mut tape = TapeMath::new(&corrupt);
        workload(&mut tape);
        assert_eq!(
            tape.divergence(),
            Some(Divergence {
                index,
                expected: Some(corrupt[index]),
                actual: original.call,
            })
        );
        assert_eq!(tape.cursor(), corrupt.len());
    }

    #[test]
    fn exhausted_tape_and_wrong_fn_are_divergences() {
        let tape = [TapeEntry {
            call: call(MathFn::Sin, &[1.0f64]),
            result: 7,
        }];
        let mut t = TapeMath::new(&tape);
        assert_eq!(t.cos(1.0), f64::from_bits(7));
        assert_eq!(t.sin(1.0), num::sin(1.0));
        let d = t.divergence().unwrap();
        assert_eq!((d.index, d.actual.func), (0, MathFn::Cos));

        let mut t = TapeMath::new(&tape[1..]);
        assert_eq!(t.sinf(0.5), num::sinf(0.5));
        assert_eq!(
            t.divergence(),
            Some(Divergence {
                index: 0,
                expected: None,
                actual: call(MathFn::Sin, &[0.5f32]),
            })
        );
    }
}
