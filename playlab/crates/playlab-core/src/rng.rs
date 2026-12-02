// SPDX-License-Identifier: Apache-2.0
//! SplitMix64, bit-exact to `src/OpenGridiron.Simulation/Kernel/SplitMix64.cs` (`splitmix64-v1`).

macro_rules! draw_sites {
    ($($name:ident = $n:literal,)+) => {
        /// Semantic RNG draw site (D-039, D-060): one-to-one with the C# `DrawSite` enum in
        /// `src/OpenGridiron.Simulation/Kernel/SplitMix64.cs`, same names and discriminants.
        /// Golden traces log the name. Never renumber: append in the same order as C#.
        #[derive(Clone, Copy, Debug, PartialEq, Eq, PartialOrd, Ord)]
        #[repr(u16)]
        pub enum DrawSite {
            $($name = $n,)+
        }

        impl DrawSite {
            /// Every site in discriminant order.
            pub const ALL: &[Self] = &[$(Self::$name),+];

            /// The C# enum name, as written in golden traces.
            pub const fn name(self) -> &'static str {
                match self {
                    $(Self::$name => stringify!($name),)+
                }
            }
        }
    };
}

draw_sites! {
    QbDispersionYaw = 0,
    QbDispersionPitch = 1,
    QbDispersionSpeed = 2,
    CatchExecution = 3,
    ContestedCatchExecution = 4,
    TackleAttempt = 5,
    SustainWrap = 6,
    CarrierMoveCounter = 7,
    ContactStrip = 8,
    ThrowHitStrip = 9,
    FumbleRecovery = 10,
    WorldGenerationX = 11,
    WorldGenerationY = 12,
    RosterGeneration = 13,
    ExhibitionProgression = 14,
    ExhibitionKicking = 15,
    ExhibitionMatch = 16,
    KickingPhysics = 17,
    LiveKickPlay = 18,
    LiveKickoff = 19,
    LivePlaceKick = 20,
    KickReturnSimulation = 21,
    SituationalCoach = 22,
}

impl DrawSite {
    /// The site with C# enum name `name`, if any.
    pub fn from_name(name: &str) -> Option<Self> {
        Self::ALL.iter().copied().find(|site| site.name() == name)
    }
}

/// Actor of a draw that has none (C# passes -1).
pub const NO_ACTOR: i32 = -1;

/// Optional per-draw observer of `(site, actor, value)`, supplied by the caller. No global or
/// thread-local state.
pub type DrawRecorder<'a> = Option<&'a mut dyn FnMut(DrawSite, i32, u64)>;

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

    /// C# `Next(site, actor)`. Reports `(site, actor, value)` to `recorder` if present.
    pub fn next_u64(&mut self, site: DrawSite, actor: i32, recorder: DrawRecorder<'_>) -> u64 {
        let value = self.next_raw();
        if let Some(record) = recorder {
            record(site, actor, value);
        }
        value
    }

    /// C# `NextUnitInterval(site, actor)`: `(Next() >> 11) * 2^-53`, in [0, 1).
    /// Logs exactly one entry (the raw u64 draw) under the caller's `site` and `actor`.
    pub fn next_unit_interval(
        &mut self,
        site: DrawSite,
        actor: i32,
        recorder: DrawRecorder<'_>,
    ) -> f64 {
        to_unit_interval(self.next_u64(site, actor, recorder))
    }

    /// C# `NextUnitInterval()` without a site: for fixtures that exercise the generator itself.
    pub fn next_unit_interval_raw(&mut self) -> f64 {
        to_unit_interval(self.next_raw())
    }

    /// C# `Next()` without a site: for fixtures that exercise the generator itself (the
    /// determinism workload and the Tier-1 vector check), never for simulation draws.
    pub fn next_raw(&mut self) -> u64 {
        self.state = self.state.wrapping_add(INCREMENT);
        let mut z = self.state;
        z = (z ^ (z >> 30)).wrapping_mul(0xBF58_476D_1CE4_E5B9);
        z = (z ^ (z >> 27)).wrapping_mul(0x94D0_49BB_1331_11EB);
        z ^ (z >> 31)
    }
}

fn to_unit_interval(raw: u64) -> f64 {
    (raw >> 11) as f64 * (1.0 / (1u64 << 53) as f64)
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
                assert_eq!(rng.next_raw(), want, "seed {seed:#x}");
            }
            assert_eq!(rng.state(), SplitMix64::state_after(seed, 3));
        }
    }

    #[test]
    fn unit_interval_bits() {
        let mut rng = SplitMix64::new(0);
        let u = rng.next_unit_interval_raw();
        assert_eq!(u.to_bits(), 0x3fec4415072f63b9);
        let mut rng = SplitMix64::new(u64::MAX);
        let u = rng.next_unit_interval_raw();
        assert_eq!(u.to_bits(), 0x3fec9b2e2ee36ca5);
    }

    #[test]
    fn recorder_sees_each_draw_once_and_does_not_change_stream() {
        let mut log: Vec<(DrawSite, i32, u64)> = Vec::new();
        let mut record = |site, actor, value| log.push((site, actor, value));
        let mut a = SplitMix64::new(7);
        let mut b = SplitMix64::new(7);
        let x = a.next_u64(DrawSite::TackleAttempt, 12, Some(&mut record));
        let u = a.next_unit_interval(DrawSite::KickingPhysics, NO_ACTOR, Some(&mut record));
        assert_eq!(x, b.next_raw());
        assert_eq!(u, b.next_unit_interval_raw());
        assert_eq!(a, b);
        assert_eq!(log.len(), 2);
        assert_eq!(log[0], (DrawSite::TackleAttempt, 12, x));
        assert_eq!((log[1].0, log[1].1), (DrawSite::KickingPhysics, NO_ACTOR));
        assert_eq!(to_unit_interval(log[1].2), u);
    }

    #[test]
    fn sites_are_contiguous_and_names_round_trip() {
        for (i, &site) in DrawSite::ALL.iter().enumerate() {
            assert_eq!(site as usize, i);
            assert_eq!(DrawSite::from_name(site.name()), Some(site));
        }
        assert_eq!(DrawSite::ALL.len(), 23);
        assert_eq!(DrawSite::from_name("Detcheck"), None);
    }
}
