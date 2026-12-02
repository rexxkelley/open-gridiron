// SPDX-License-Identifier: Apache-2.0
//! The only float math entry point for the sim (D-006). Naming follows `libm`:
//! unsuffixed = f64 (`Math`), `f` suffix = f32 (`MathF`).
//!
//! Transcendentals use the pinned `libm` crate, so results are identical on every target.
//! They are NOT guaranteed bit-identical to .NET, which calls the platform C runtime;
//! Tier-1 vectors (`libm.json`) measure that gap.

macro_rules! libm_wrappers {
    ($($name:ident($($arg:ident),+): $t:ty;)+) => {
        $(#[inline] pub fn $name($($arg: $t),+) -> $t { libm::$name($($arg),+) })+
    };
}

libm_wrappers! {
    sin(x): f64; sinf(x): f32;
    cos(x): f64; cosf(x): f32;
    tan(x): f64; tanf(x): f32;
    atan2(y, x): f64; atan2f(y, x): f32;
    acos(x): f64; acosf(x): f32;
    asin(x): f64; asinf(x): f32;
    exp(x): f64; expf(x): f32;
    pow(x, y): f64; powf(x, y): f32;
    log(x): f64; logf(x): f32;
    sqrt(x): f64; sqrtf(x): f32;
    fmod(x, y): f64;
}

/// `Math.Round(x)` (default `MidpointRounding.ToEven`).
#[inline]
pub fn round_ties_even(x: f64) -> f64 {
    libm::roundeven(x)
}

/// `MathF.Round(x)` (default `MidpointRounding.ToEven`).
#[inline]
pub fn round_ties_evenf(x: f32) -> f32 {
    libm::roundevenf(x)
}

/// `MathF.Round(x, MidpointRounding.AwayFromZero)`.
#[inline]
pub fn round_away_from_zerof(x: f32) -> f32 {
    libm::roundf(x)
}

/// Maps -0.0 to +0.0; everything else (including NaN) unchanged.
#[inline]
pub fn canon_zero(x: f64) -> f64 {
    if x == 0.0 { 0.0 } else { x }
}

/// f32 [`canon_zero`].
#[inline]
pub fn canon_zerof(x: f32) -> f32 {
    if x == 0.0 { 0.0 } else { x }
}

// .NET 10 definition: dotnet/runtime branch release/10.0,
// src/libraries/System.Private.CoreLib/src/System/Math.cs, `Math.Max/Min(double|float, ..)`
// (`MathF.Max/Min` just call these). Documented in-source as matching IEEE 754:2019
// `maximum`/`minimum`:
//   Max: if (a != b) { return !IsNaN(a) ? (b < a ? a : b) : a; } return IsNegative(b) ? a : b;
//   Min: if (a != b) { return !IsNaN(a) ? (a < b ? a : b) : a; } return IsNegative(a) ? a : b;
// So a NaN operand propagates (`a` if `a` is NaN, else `b`, payload untouched) and -0 < +0.
// Also verified on .NET 10.0.103 x64; the observed bit patterns are the test vectors below.
macro_rules! min_max_cs {
    ($min:ident, $max:ident, $t:ty) => {
        /// .NET `Min`: IEEE 754:2019 `minimum` (NaN propagates, -0 < +0).
        #[inline]
        pub fn $min(x: $t, y: $t) -> $t {
            if x != y {
                if x.is_nan() || x < y { x } else { y }
            } else if x.is_sign_negative() {
                x
            } else {
                y
            }
        }

        /// .NET `Max`: IEEE 754:2019 `maximum` (NaN propagates, -0 < +0).
        #[inline]
        pub fn $max(x: $t, y: $t) -> $t {
            if x != y {
                if x.is_nan() || y < x { x } else { y }
            } else if y.is_sign_negative() {
                x
            } else {
                y
            }
        }
    };
}

min_max_cs!(min_cs, max_cs, f64);
min_max_cs!(min_csf, max_csf, f32);

/// `Math.Clamp`: panics if `min > max` (C# throws `ArgumentException`).
/// A NaN `value` is returned unchanged and a NaN bound is never selected nor rejected, as in C#
/// (see `min_max_clamp_match_dotnet_nan_and_infinity`).
#[inline]
pub fn clamp_cs<T: PartialOrd + Copy + core::fmt::Debug>(value: T, min: T, max: T) -> T {
    if min > max {
        panic!("clamp_cs: min {min:?} > max {max:?}");
    }
    if value < min {
        min
    } else if value > max {
        max
    } else {
        value
    }
}

use crate::math::Math;

/// `System.Numerics.Vector2` subset (scalar f32).
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct Vec2 {
    pub x: f32,
    pub y: f32,
}

/// `System.Numerics.Vector3` subset (scalar f32).
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct Vec3 {
    pub x: f32,
    pub y: f32,
    pub z: f32,
}

// Association order checked against .NET 10.0.103 x64 over 50k random vectors (bit-exact):
// Dot = (x*x' + y*y') + z*z', Length = sqrt(LengthSquared), Normalize = v / Length.
// Confirmed bit-exact on all 87 rows of numerics.json (`playlab-cli numerics-vectors`), which
// also showed that .NET Dot never returns -0: x64 `dpps` adds the zeroed padding lanes, so the
// sum gets `+ 0.0` (-0 -> +0, every other value unchanged). See `dot` below.
impl Vec2 {
    pub const fn new(x: f32, y: f32) -> Self {
        Self { x, y }
    }
    /// `+ 0.0` reproduces .NET's padded-lane add: a -0 sum becomes +0 (numerics.json).
    pub fn dot(self, o: Self) -> f32 {
        (self.x * o.x + self.y * o.y) + 0.0
    }
    pub fn length_squared(self) -> f32 {
        self.dot(self)
    }
    pub fn length(self) -> f32 {
        sqrtf(self.length_squared())
    }
    /// Zero vector yields NaN components, as in .NET.
    pub fn normalize(self) -> Self {
        let l = self.length();
        Self::new(self.x / l, self.y / l)
    }
    pub fn distance(self, o: Self) -> f32 {
        Self::new(self.x - o.x, self.y - o.y).length()
    }
    pub fn lerp(self, o: Self, t: f32) -> Self {
        Self::new(lerp1(self.x, o.x, t), lerp1(self.y, o.y, t))
    }
}

/// .NET 10 `Vector2.Clamp`: dotnet/runtime release/10.0, `System/Numerics/Vector2.cs` delegates to
/// `Vector128.Clamp` (`System/Runtime/Intrinsics/Vector128.cs`), whose body is
/// `return Min(Max(value, min), max);` ("We must follow HLSL behavior in the case user specified min
/// value is bigger than max value"). So no min <= max check, and per-component `Max`/`Min` with the
/// IEEE 754:2019 semantics of [`max_csf`]/[`min_csf`]. Checked bit-exact against the `clamp` rows of
/// numerics.json by `playlab-cli numerics-vectors`.
impl Vec2 {
    pub const ZERO: Self = Self::new(0.0, 0.0);

    pub fn clamp(self, min: Self, max: Self) -> Self {
        Self::new(
            min_csf(max_csf(self.x, min.x), max.x),
            min_csf(max_csf(self.y, min.y), max.y),
        )
    }
}

// Component-wise `System.Numerics.Vector2` operators (no fusing: `a + b * s` rounds twice).
impl core::ops::Add for Vec2 {
    type Output = Self;
    fn add(self, o: Self) -> Self {
        Self::new(self.x + o.x, self.y + o.y)
    }
}

impl core::ops::Sub for Vec2 {
    type Output = Self;
    fn sub(self, o: Self) -> Self {
        Self::new(self.x - o.x, self.y - o.y)
    }
}

impl core::ops::Neg for Vec2 {
    type Output = Self;
    fn neg(self) -> Self {
        Self::new(-self.x, -self.y)
    }
}

impl core::ops::Mul<f32> for Vec2 {
    type Output = Self;
    fn mul(self, s: f32) -> Self {
        Self::new(self.x * s, self.y * s)
    }
}

/// Component-wise division, as .NET 10 `Vector2 / float` (not a multiply by the reciprocal;
/// `normalize` relies on the same shape and is bit-exact on numerics.json).
impl core::ops::Div<f32> for Vec2 {
    type Output = Self;
    fn div(self, s: f32) -> Self {
        Self::new(self.x / s, self.y / s)
    }
}

impl Vec3 {
    pub const fn new(x: f32, y: f32, z: f32) -> Self {
        Self { x, y, z }
    }
    /// `+ 0.0` reproduces .NET's padded-lane add: a -0 sum becomes +0 (numerics.json).
    pub fn dot(self, o: Self) -> f32 {
        ((self.x * o.x + self.y * o.y) + self.z * o.z) + 0.0
    }
    pub fn length_squared(self) -> f32 {
        self.dot(self)
    }
    pub fn length(self) -> f32 {
        sqrtf(self.length_squared())
    }
    /// Zero vector yields NaN components, as in .NET.
    pub fn normalize(self) -> Self {
        let l = self.length();
        Self::new(self.x / l, self.y / l, self.z / l)
    }
    pub fn distance(self, o: Self) -> f32 {
        Self::new(self.x - o.x, self.y - o.y, self.z - o.z).length()
    }
    pub fn lerp(self, o: Self, t: f32) -> Self {
        Self::new(
            lerp1(self.x, o.x, t),
            lerp1(self.y, o.y, t),
            lerp1(self.z, o.z, t),
        )
    }
}

impl Vec3 {
    pub const ZERO: Self = Self::new(0.0, 0.0, 0.0);
    pub const UNIT_X: Self = Self::new(1.0, 0.0, 0.0);
    pub const UNIT_Y: Self = Self::new(0.0, 1.0, 0.0);
    pub const UNIT_Z: Self = Self::new(0.0, 0.0, 1.0);

    pub fn is_finite(self) -> bool {
        self.x.is_finite() && self.y.is_finite() && self.z.is_finite()
    }

    /// .NET 10 `Vector3.Cross` (dotnet/runtime release/10.0, `System/Numerics/Vector3.cs`):
    /// `Shuffle(v1, 1,2,0) * Shuffle(v2, 2,0,1) - Shuffle(v1, 2,0,1) * Shuffle(v2, 1,2,0)`,
    /// two rounded products and a subtraction per lane (no fused op).
    pub fn cross(self, o: Self) -> Self {
        Self::new(
            self.y * o.z - self.z * o.y,
            self.z * o.x - self.x * o.z,
            self.x * o.y - self.y * o.x,
        )
    }
}

// Component-wise `System.Numerics.Vector3` operators, as for `Vec2` (no fusing; `/` is a true
// division). .NET 10 implements them as plain `Vector128` lane ops.
impl core::ops::Add for Vec3 {
    type Output = Self;
    fn add(self, o: Self) -> Self {
        Self::new(self.x + o.x, self.y + o.y, self.z + o.z)
    }
}

impl core::ops::AddAssign for Vec3 {
    fn add_assign(&mut self, o: Self) {
        *self = *self + o;
    }
}

impl core::ops::Sub for Vec3 {
    type Output = Self;
    fn sub(self, o: Self) -> Self {
        Self::new(self.x - o.x, self.y - o.y, self.z - o.z)
    }
}

impl core::ops::Neg for Vec3 {
    type Output = Self;
    fn neg(self) -> Self {
        Self::new(-self.x, -self.y, -self.z)
    }
}

impl core::ops::Mul<f32> for Vec3 {
    type Output = Self;
    fn mul(self, s: f32) -> Self {
        Self::new(self.x * s, self.y * s, self.z * s)
    }
}

impl core::ops::MulAssign<f32> for Vec3 {
    fn mul_assign(&mut self, s: f32) {
        *self = *self * s;
    }
}

impl core::ops::Div<f32> for Vec3 {
    type Output = Self;
    fn div(self, s: f32) -> Self {
        Self::new(self.x / s, self.y / s, self.z / s)
    }
}

/// `System.Numerics.Quaternion` subset (scalar f32), following the .NET 10 source
/// (dotnet/runtime release/10.0, `System/Numerics/Quaternion.cs`). Bit-exact on every
/// quaternion and rotation row of numerics.json (`playlab-cli numerics-vectors`).
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Quaternion {
    pub x: f32,
    pub y: f32,
    pub z: f32,
    pub w: f32,
}

impl Quaternion {
    pub const IDENTITY: Self = Self::new(0.0, 0.0, 0.0, 1.0);

    pub const fn new(x: f32, y: f32, z: f32, w: f32) -> Self {
        Self { x, y, z, w }
    }

    pub fn is_finite(self) -> bool {
        self.x.is_finite() && self.y.is_finite() && self.z.is_finite() && self.w.is_finite()
    }

    /// `LengthSquared` = `Vector128.Dot(q, q)` = `Sum(q * q)`, and `Vector128.Sum` is
    /// `Sum(lower) + Sum(upper)` ("equivalent to the dpps instruction", `Vector128.cs`):
    /// `(x*x + y*y) + (z*z + w*w)`. All four lanes are live, so no padding-lane `+ 0.0`.
    pub fn length_squared(self) -> f32 {
        (self.x * self.x + self.y * self.y) + (self.z * self.z + self.w * self.w)
    }

    pub fn length(self) -> f32 {
        sqrtf(self.length_squared())
    }

    /// `Normalize`: `q.AsVector128() / q.Length()`, a true per-lane division.
    pub fn normalize(self) -> Self {
        let l = self.length();
        Self::new(self.x / l, self.y / l, self.z / l, self.w / l)
    }

    /// `CreateFromAxisAngle`: `(s, c) = float.SinCos(angle * 0.5f)`, then
    /// `Vector4(axis, 1) * Vector4(s, s, s, c)`. `float.SinCos` is `MathF.Sin`/`MathF.Cos`, which
    /// D-050 measured bit-exact against `libm::sinf`/`cosf`. Tape order: `sinf`, then `cosf`.
    pub fn from_axis_angle<M: Math>(math: &mut M, axis: Vec3, angle: f32) -> Self {
        let half = angle * 0.5;
        let s = math.sinf(half);
        let c = math.cosf(half);
        // W lane is `1 * c`, which is exactly `c`.
        Self::new(axis.x * s, axis.y * s, axis.z * s, c)
    }

    /// `CreateFromRotationMatrix` (scalar code in .NET 10). `m[r][c]` is `M{r+1}{c+1}`; the
    /// fourth row and column are unused.
    pub fn from_rotation_matrix(m: [[f32; 3]; 3]) -> Self {
        let [[m11, m12, m13], [m21, m22, m23], [m31, m32, m33]] = m;
        let trace = m11 + m22 + m33;
        if trace > 0.0 {
            let s = sqrtf(trace + 1.0);
            let w = s * 0.5;
            let s = 0.5 / s;
            return Self::new((m23 - m32) * s, (m31 - m13) * s, (m12 - m21) * s, w);
        }
        if m11 >= m22 && m11 >= m33 {
            let s = sqrtf(1.0 + m11 - m22 - m33);
            let inv_s = 0.5 / s;
            Self::new(
                0.5 * s,
                (m12 + m21) * inv_s,
                (m13 + m31) * inv_s,
                (m23 - m32) * inv_s,
            )
        } else if m22 > m33 {
            let s = sqrtf(1.0 + m22 - m11 - m33);
            let inv_s = 0.5 / s;
            Self::new(
                (m21 + m12) * inv_s,
                0.5 * s,
                (m32 + m23) * inv_s,
                (m31 - m13) * inv_s,
            )
        } else {
            let s = sqrtf(1.0 + m33 - m11 - m22);
            let inv_s = 0.5 / s;
            Self::new(
                (m31 + m13) * inv_s,
                (m32 + m23) * inv_s,
                0.5 * s,
                (m12 - m21) * inv_s,
            )
        }
    }

    /// `Conjugate`: `q * Vector128(-1, -1, -1, 1)` (exact sign flips).
    pub fn conjugate(self) -> Self {
        Self::new(-self.x, -self.y, -self.z, self.w)
    }

    /// `Vector3.Transform(v, q)` = `Vector4.Transform(Vector4(v, 1), q).AsVector3()`, which is
    /// `Concatenate(Concatenate(Conjugate(q), v), q)` = `q * (v * Conjugate(q))`
    /// (`Concatenate(a, b)` is `b * a`).
    pub fn transform(self, v: Vec3) -> Vec3 {
        let r = self * (Self::new(v.x, v.y, v.z, 1.0) * self.conjugate());
        Vec3::new(r.x, r.y, r.z)
    }
}

/// `Quaternion.Multiply(left, right)` = `operator *` (Hamilton product `left * right`). .NET 10
/// starts from `right * left.W` and adds three `Vector128.MultiplyAddEstimate(shuffled(right) *
/// left.K, sign, acc)` terms, where `sign` is a constant +-1 vector. MultiplyAddEstimate may fuse
/// (it does on FMA x64), but `p * +-1` is exact, so `fma(p, +-1, acc)` == `acc +- p` bit for bit
/// (signed zeros included). The product `shuffled(right) * left.K` is rounded first in both
/// paths. So no `fmaf` here, unlike `lerp` (D-033). Lane order below follows the source.
impl core::ops::Mul for Quaternion {
    type Output = Self;
    fn mul(self, r: Self) -> Self {
        let l = self;
        let (mut x, mut y, mut z, mut w) = (r.x * l.w, r.y * l.w, r.z * l.w, r.w * l.w);
        // Shuffle(right, 3, 2, 1, 0) * left.X * (+1, -1, +1, -1)
        x += r.w * l.x;
        y -= r.z * l.x;
        z += r.y * l.x;
        w -= r.x * l.x;
        // Shuffle(right, 2, 3, 0, 1) * left.Y * (+1, +1, -1, -1)
        x += r.z * l.y;
        y += r.w * l.y;
        z -= r.x * l.y;
        w -= r.y * l.y;
        // Shuffle(right, 1, 0, 3, 2) * left.Z * (-1, +1, +1, -1)
        x -= r.y * l.z;
        y += r.x * l.z;
        z += r.w * l.z;
        w -= r.z * l.z;
        Self::new(x, y, z, w)
    }
}

// On .NET 10.0.103 x64, `Vector3.Lerp` matched fma(a, 1 - t, b * t) bit-exactly on 20k random
// cases (plain a*(1-t)+b*t matched only ~54-76%). `libm::fmaf` is a correctly rounded software
// FMA, so this is identical on every target. numerics.json confirms it for Vector2 and Vector3
// (87/87 each). Whether .NET fuses on ARM64 / non-FMA x64 is open (D-033).
#[inline]
fn lerp1(a: f32, b: f32, t: f32) -> f32 {
    libm::fmaf(a, 1.0 - t, b * t)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn round_ties_even_midpoints() {
        for (x, want) in [
            (0.5, 0.0),
            (1.5, 2.0),
            (2.5, 2.0),
            (-0.5, -0.0),
            (-1.5, -2.0),
        ] {
            assert_eq!(round_ties_even(x).to_bits(), f64::to_bits(want), "{x}");
            assert_eq!(
                round_ties_evenf(x as f32).to_bits(),
                f32::to_bits(want as f32),
                "{x}"
            );
        }
        assert_eq!(round_ties_even(2.4999999999999996), 2.0);
        assert_eq!(round_ties_even(-2.5000000000000004), -3.0);
    }

    #[test]
    fn canon_zero_maps_only_negative_zero() {
        assert_eq!(canon_zero(-0.0).to_bits(), 0);
        assert_eq!(canon_zero(0.0).to_bits(), 0);
        assert_eq!(canon_zerof(-0.0).to_bits(), 0);
        assert_eq!(canon_zero(-1e-300), -1e-300);
        assert_eq!(canon_zerof(-1.0), -1.0);
        assert!(canon_zero(f64::NAN).is_nan());
    }

    // Bit patterns observed from MathF.Min/Max on .NET 10.0.103 x64 (`float.NaN` is 0xffc00000).
    #[test]
    fn min_max_cs_match_dotnet_f32() {
        let f = f32::from_bits;
        let (nz, pz, nan, nan2) = (f(0x8000_0000), 0.0f32, f(0xffc0_0000), f(0xffc0_0001));
        let cases: [(f32, f32, u32, u32); 8] = [
            (nz, pz, 0x8000_0000, 0x0000_0000),
            (pz, nz, 0x8000_0000, 0x0000_0000),
            (nan, 1.0, 0xffc0_0000, 0xffc0_0000),
            (1.0, nan, 0xffc0_0000, 0xffc0_0000),
            (nan2, nan, 0xffc0_0001, 0xffc0_0001),
            (nan, nan2, 0xffc0_0000, 0xffc0_0000),
            (1.0, 2.0, 0x3f80_0000, 0x4000_0000),
            (f32::NEG_INFINITY, f32::INFINITY, 0xff80_0000, 0x7f80_0000),
        ];
        for (x, y, min, max) in cases {
            assert_eq!(min_csf(x, y).to_bits(), min, "min({x}, {y})");
            assert_eq!(max_csf(x, y).to_bits(), max, "max({x}, {y})");
        }
    }

    #[test]
    fn min_max_cs_match_dotnet_f64() {
        let nan = f64::from_bits(0xfff8_0000_0000_0000);
        assert_eq!(min_cs(-0.0, 0.0).to_bits(), 0x8000_0000_0000_0000);
        assert_eq!(min_cs(0.0, -0.0).to_bits(), 0x8000_0000_0000_0000);
        assert_eq!(max_cs(-0.0, 0.0).to_bits(), 0);
        assert_eq!(max_cs(0.0, -0.0).to_bits(), 0);
        assert_eq!(min_cs(nan, 1.0).to_bits(), nan.to_bits());
        assert_eq!(max_cs(1.0, nan).to_bits(), nan.to_bits());
        assert_eq!(min_cs(-3.0, 2.0), -3.0);
        assert_eq!(max_cs(-3.0, 2.0), 2.0);
    }

    #[test]
    fn clamp_cs_matches_math_clamp() {
        assert_eq!(clamp_cs(5.0f32, 0.0, 1.0), 1.0);
        assert_eq!(clamp_cs(-5.0f32, 0.0, 1.0), 0.0);
        assert_eq!(clamp_cs(0.25f32, 0.0, 1.0), 0.25);
        assert_eq!(clamp_cs(3, 3, 3), 3);
        assert!(clamp_cs(f32::NAN, 0.0, 1.0).is_nan());
    }

    // `Math.Min/Max/Clamp` and `MathF.Min/Max`/`Math.Clamp(float)` with NaN and ±Inf operands,
    // observed on .NET 10.0.3 x64 (all 36 min/max pairs and 42 clamp rows of a probe over
    // {NaN, +Inf, -Inf, 1, -0, 0}). `N` is `double.NaN` (0xfff8000000000000), whose f32 cast is
    // `float.NaN` (0xffc00000); the f32 results were the casts of the f64 results in every row.
    // Math.Clamp (Math.cs, release/10.0) is `if (min > max) throw; if (value < min) return min;
    // else if (value > max) return max; return value;`, so a NaN bound never throws and never
    // wins a comparison.
    #[test]
    fn min_max_clamp_match_dotnet_nan_and_infinity() {
        const N: f64 = f64::from_bits(0xfff8_0000_0000_0000);
        const P: f64 = f64::INFINITY;
        const M: f64 = f64::NEG_INFINITY;
        let same64 = |got: f64, want: f64| got.to_bits() == want.to_bits();
        let same32 = |got: f32, want: f64| got.to_bits() == (want as f32).to_bits();
        #[rustfmt::skip]
        let min_max: [(f64, f64, f64, f64); 36] = [
            (N, N, N, N), (N, P, N, N), (N, M, N, N), (N, 1.0, N, N), (N, -0.0, N, N),
            (N, 0.0, N, N), (P, N, N, N), (P, P, P, P), (P, M, M, P), (P, 1.0, 1.0, P),
            (P, -0.0, -0.0, P), (P, 0.0, 0.0, P), (M, N, N, N), (M, P, M, P), (M, M, M, M),
            (M, 1.0, M, 1.0), (M, -0.0, M, -0.0), (M, 0.0, M, 0.0), (1.0, N, N, N),
            (1.0, P, 1.0, P), (1.0, M, M, 1.0), (1.0, 1.0, 1.0, 1.0), (1.0, -0.0, -0.0, 1.0),
            (1.0, 0.0, 0.0, 1.0), (-0.0, N, N, N), (-0.0, P, -0.0, P), (-0.0, M, M, -0.0),
            (-0.0, 1.0, -0.0, 1.0), (-0.0, -0.0, -0.0, -0.0), (-0.0, 0.0, -0.0, 0.0),
            (0.0, N, N, N), (0.0, P, 0.0, P), (0.0, M, M, 0.0), (0.0, 1.0, 0.0, 1.0),
            (0.0, -0.0, -0.0, 0.0), (0.0, 0.0, 0.0, 0.0),
        ];
        for (a, b, min, max) in min_max {
            assert!(
                same64(min_cs(a, b), min) && same64(max_cs(a, b), max),
                "{a} {b}"
            );
            let (x, y) = (a as f32, b as f32);
            assert!(
                same32(min_csf(x, y), min) && same32(max_csf(x, y), max),
                "{a} {b}"
            );
        }
        #[rustfmt::skip]
        let clamp: [(f64, f64, f64, f64); 42] = [
            (N, M, P, N), (N, N, 1.0, N), (N, -1.0, N, N), (N, N, N, N), (N, P, P, N),
            (N, M, M, N), (N, -1.0, 1.0, N), (P, M, P, P), (P, N, 1.0, 1.0), (P, -1.0, N, P),
            (P, N, N, P), (P, P, P, P), (P, M, M, M), (P, -1.0, 1.0, 1.0), (M, M, P, M),
            (M, N, 1.0, M), (M, -1.0, N, -1.0), (M, N, N, M), (M, P, P, P), (M, M, M, M),
            (M, -1.0, 1.0, -1.0), (1.0, M, P, 1.0), (1.0, N, 1.0, 1.0), (1.0, -1.0, N, 1.0),
            (1.0, N, N, 1.0), (1.0, P, P, P), (1.0, M, M, M), (1.0, -1.0, 1.0, 1.0),
            (-0.0, M, P, -0.0), (-0.0, N, 1.0, -0.0), (-0.0, -1.0, N, -0.0), (-0.0, N, N, -0.0),
            (-0.0, P, P, P), (-0.0, M, M, M), (-0.0, -1.0, 1.0, -0.0), (0.0, M, P, 0.0),
            (0.0, N, 1.0, 0.0), (0.0, -1.0, N, 0.0), (0.0, N, N, 0.0), (0.0, P, P, P),
            (0.0, M, M, M), (0.0, -1.0, 1.0, 0.0),
        ];
        for (x, lo, hi, want) in clamp {
            assert!(same64(clamp_cs(x, lo, hi), want), "clamp({x}, {lo}, {hi})");
            let got = clamp_cs(x as f32, lo as f32, hi as f32);
            assert!(same32(got, want), "clamp({x}, {lo}, {hi}) f32");
        }
    }

    #[test]
    #[should_panic(expected = "min 2.0 > max 1.0")]
    fn clamp_cs_panics_when_min_exceeds_max() {
        clamp_cs(0.0f64, 2.0, 1.0);
    }

    #[test]
    fn vec_basics() {
        let a = Vec3::new(3.0, 4.0, 12.0);
        assert_eq!(a.length_squared(), 169.0);
        assert_eq!(a.length(), 13.0);
        assert_eq!(a.dot(Vec3::new(1.0, 0.0, -1.0)), -9.0);
        assert_eq!(a.distance(Vec3::default()), 13.0);
        assert_eq!(
            a.normalize(),
            Vec3::new(3.0 / 13.0, 4.0 / 13.0, 12.0 / 13.0)
        );
        assert!(Vec3::default().normalize().x.is_nan());
        assert_eq!(a.lerp(Vec3::default(), 1.0), Vec3::default());
        assert_eq!(a.lerp(Vec3::default(), 0.0), a);
        let b = Vec2::new(6.0, 8.0);
        assert_eq!(b.length(), 10.0);
        assert_eq!(b.distance(Vec2::new(6.0, 0.0)), 8.0);
        assert_eq!(b.lerp(Vec2::default(), 0.5), Vec2::new(3.0, 4.0));
    }

    // numerics.json case 1 (signed-zero): .NET returns +0 where the plain scalar sum is -0.
    #[test]
    fn dot_never_returns_negative_zero() {
        let (a, b) = (Vec3::new(-0.0, 0.0, -0.0), Vec3::new(0.0, -0.0, 0.0));
        assert_eq!(a.dot(b).to_bits(), 0);
        assert_eq!(Vec2::new(a.x, a.y).dot(Vec2::new(b.x, b.y)).to_bits(), 0);
        assert_eq!(Vec2::new(-1.5, 2.0).dot(Vec2::new(2.0, -0.5)), -4.0);
    }
}
