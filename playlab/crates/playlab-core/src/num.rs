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
/// A NaN `value` is returned unchanged, as in C#.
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
/// numerics.json by `playlab-cli`'s `vec2_clamp_matches_numerics_vectors` test.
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
