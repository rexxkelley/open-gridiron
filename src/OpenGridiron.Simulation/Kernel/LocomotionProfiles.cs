// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Kernel;

/// <summary>Fictional reference athletes for the Simulation locomotion profile.</summary>
public static class LocomotionProfiles
{
    public static PlayerPhysicalProperties WideReceiver { get; } = new(86, 6.8f, 9.5f, 6.2f, 7.5f, 7.2f, 1.86f);
    public static PlayerPhysicalProperties RunningBack { get; } = new(96, 6.5f, 9, 7, 8.5f, 8.2f, 1.78f, 1.08f);
    public static PlayerPhysicalProperties Quarterback { get; } = new(101, 6, 8.1f, 5.4f, 6.8f, 6.7f, 1.91f);
    public static PlayerPhysicalProperties Linebacker { get; } = new(111, 6.2f, 8.4f, 5.9f, 7.5f, 7.1f, 1.88f, 1.04f);
    public static PlayerPhysicalProperties OffensiveLineman { get; } = new(145, 4.8f, 6.4f, 4, 5.8f, 4.8f, 1.96f, 0.94f);
    public static PlayerPhysicalProperties EdgeRusher { get; } = new(118, 6.2f, 8.45f, 6.1f, 7.2f, 6.9f, 1.93f, 1.04f);
    public static PlayerPhysicalProperties DefensiveTackle { get; } = new(138, 5.2f, 7.1f, 4.8f, 6.4f, 5.4f, 1.93f, 1.00f);
    public static PlayerPhysicalProperties Cornerback { get; } = new(88, 6.9f, 9.45f, 6.5f, 8.2f, 8.0f, 1.83f, 1.06f);
    public static PlayerPhysicalProperties Safety { get; } = new(95, 6.7f, 9.15f, 6.2f, 7.8f, 7.5f, 1.86f, 1.04f);
    public static PlayerPhysicalProperties TightEnd { get; } = new(114, 6.2f, 8.45f, 5.6f, 7.0f, 6.4f, 1.96f, 1.02f);

    /// <summary>
    /// The largest horizontal acceleration (m/s²) the authoritative locomotion can give this athlete: a fully planted
    /// cut. Presentation reads it to classify committed motion; it never feeds back into the Simulation.
    /// </summary>
    public static float MaximumPlantAcceleration(PlayerPhysicalProperties physical)
    {
        ArgumentNullException.ThrowIfNull(physical);
        return PlayerLocomotion.MaximumPlantMetersPerSecondSquared(physical);
    }
}
