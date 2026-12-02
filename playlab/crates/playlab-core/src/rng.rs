// SPDX-License-Identifier: Apache-2.0
//! SplitMix64, bit-exact to `src/OpenGridiron.Simulation/Kernel/SplitMix64.cs` (`splitmix64-v1`).

/// Stable named RNG draw site (D-030). The golden harness maps C# `file:line` sites onto these.
/// Values are part of the draw-log format: never renumber, only append.
#[derive(Clone, Copy, Debug, PartialEq, Eq, PartialOrd, Ord)]
#[repr(u16)]
pub enum DrawSite {
    /// Placeholder for draws not yet mapped to a C# site.
    Unassigned = 0,
    /// The native/wasm determinism workload.
    Detcheck = 1,
    /// Tier-1 vector verification (`playlab-cli rng-vectors`).
    VectorCheck = 2,
}

/// Optional per-draw observer, supplied by the caller. No global or thread-local state.
pub type DrawRecorder<'a> = Option<&'a mut dyn FnMut(DrawSite, u64)>;

const INCREMENT: u64 = 0x9E37_79B9_7F4A_7C15;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct SplitMix64 {
    state: u64,
}

impl SplitMix64 {
    pub const fn new(seed: u64) -> Self {
        Self { state: seed }
    }

    pub const fn state(&self) -> u64 {
        self.state
    }

    /// State after `draws` calls to `next_u64` from `seed` (C# `StateAfter`).
    pub const fn state_after(seed: u64, draws: u64) -> u64 {
        seed.wrapping_add(INCREMENT.wrapping_mul(draws))
    }

    /// C# `Next()`. Reports `(site, value)` to `recorder` if present.
    pub fn next_u64(&mut self, site: DrawSite, recorder: DrawRecorder<'_>) -> u64 {
        let value = self.step();
        if let Some(record) = recorder {
            record(site, value);
        }
        value
    }

    /// C# `NextUnitInterval()`: `(Next() >> 11) * 2^-53`, in [0, 1).
    /// Logs exactly one entry (the raw u64 draw) under the caller's `site`.
    pub fn next_unit_interval(&mut self, site: DrawSite, recorder: DrawRecorder<'_>) -> f64 {
        let raw = self.next_u64(site, recorder);
        (raw >> 11) as f64 * (1.0 / (1u64 << 53) as f64)
    }

    fn step(&mut self) -> u64 {
        self.state = self.state.wrapping_add(INCREMENT);
        let mut z = self.state;
        z = (z ^ (z >> 30)).wrapping_mul(0xBF58_476D_1CE4_E5B9);
        z = (z ^ (z >> 27)).wrapping_mul(0x94D0_49BB_1331_11EB);
        z ^ (z >> 31)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use alloc::vec::Vec;

    // Expected values computed independently (Node BigInt reimplementation of the algorithm).
    #[test]
    fn known_values() {
        let cases: [(u64, [u64; 3]); 3] = [
            (
                0,
                [0xE220A8397B1DCDAF, 0x6E789E6AA1B965F4, 0x06C45D188009454F],
            ),
            (
                u64::MAX,
                [0xE4D971771B652C20, 0xE99FF867DBF682C9, 0x382FF84CB27281E9],
            ),
            (
                42,
                [0xBDD732262FEB6E95, 0x28EFE333B266F103, 0x47526757130F9F52],
            ),
        ];
        for (seed, expected) in cases {
            let mut rng = SplitMix64::new(seed);
            for want in expected {
                assert_eq!(
                    rng.next_u64(DrawSite::Unassigned, None),
                    want,
                    "seed {seed:#x}"
                );
            }
            assert_eq!(rng.state(), SplitMix64::state_after(seed, 3));
        }
    }

    #[test]
    fn unit_interval_bits() {
        let mut rng = SplitMix64::new(0);
        let u = rng.next_unit_interval(DrawSite::Unassigned, None);
        assert_eq!(u.to_bits(), 0x3fec4415072f63b9);
        let mut rng = SplitMix64::new(u64::MAX);
        let u = rng.next_unit_interval(DrawSite::Unassigned, None);
        assert_eq!(u.to_bits(), 0x3fec9b2e2ee36ca5);
    }

    #[test]
    fn recorder_sees_each_draw_once_and_does_not_change_stream() {
        let mut log: Vec<(DrawSite, u64)> = Vec::new();
        let mut record = |site, value| log.push((site, value));
        let mut a = SplitMix64::new(7);
        let mut b = SplitMix64::new(7);
        let x = a.next_u64(DrawSite::Detcheck, Some(&mut record));
        let u = a.next_unit_interval(DrawSite::VectorCheck, Some(&mut record));
        assert_eq!(x, b.next_u64(DrawSite::Unassigned, None));
        assert_eq!(u, b.next_unit_interval(DrawSite::Unassigned, None));
        assert_eq!(a, b);
        assert_eq!(log.len(), 2);
        assert_eq!(log[0], (DrawSite::Detcheck, x));
        assert_eq!(log[1].0, DrawSite::VectorCheck);
        assert_eq!((log[1].1 >> 11) as f64 * (1.0 / (1u64 << 53) as f64), u);
    }
}
