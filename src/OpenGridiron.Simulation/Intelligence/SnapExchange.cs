// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Simulation.Intelligence;

/// <summary>How one snap comes back, the tick it reaches the quarterback's hands and the tick he can do something with it.</summary>
public readonly record struct SnapResult(SnapKind Kind, int ArrivalTick, int ReadyTick);

/// <summary>
/// The snap of a scrimmage play. Possession is the quarterback's from the first tick, as it always was; this says how
/// long the ball takes to get to him, so nothing is thrown or handed off before it has. A pure function of the options.
/// </summary>
public static class SnapExchange
{
    public const int GunArrivalTicks = 20;
    public const int UnderCenterArrivalTicks = 8;

    public static SnapResult For(PlayOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        bool gun = options.Offense.Shotgun;
        int arrival = gun ? GunArrivalTicks : UnderCenterArrivalTicks;
        if (!options.SkilledMovement)
        {
            return new SnapResult(SnapKind.Clean, arrival, 0);
        }

        SnapKind kind = options.Snap ?? (OffenseCoordination.IsKneelPlay(options.Offense) ? SnapKind.Clean : Roll(options.Seed, gun));
        if (!gun && kind != SnapKind.Clean)
        {
            // Put straight into his hands it can only be mishandled.
            kind = SnapKind.Bobble;
        }

        return new SnapResult(kind, arrival, arrival + kind switch
        {
            SnapKind.Clean => 0,
            SnapKind.Low => 14,
            SnapKind.Bobble => 22,
            _ => 10
        });
    }

    // About one shotgun snap in twenty-five is off target, and one under-center exchange in two hundred is bobbled.
    private static SnapKind Roll(ulong seed, bool gun)
    {
        var rng = new SplitMix64(seed ^ 0x5A4D0E11B3C7UL);
        ulong roll = rng.Next() % 1000UL;
        return gun
            ? roll switch
            {
                < 10 => SnapKind.High,
                < 20 => SnapKind.Low,
                < 27 => SnapKind.WideLeft,
                < 34 => SnapKind.WideRight,
                < 40 => SnapKind.Bobble,
                _ => SnapKind.Clean
            }
            : roll < 5 ? SnapKind.Bobble : SnapKind.Clean;
    }
}
