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
}
