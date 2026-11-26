// SPDX-License-Identifier: GPL-3.0-only

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Client;

/// <summary>
/// Presentation-side profile for one M4 play participant. Heights mirror PlayDrill's locomotion choices and
/// collision radii mirror the resolved contact attributes the authority publishes; no gameplay reads these.
/// </summary>
internal sealed record PlayVisual(
    PositionRole Role, string RoleLabel, PlayerPhysicalProperties Physical, float CollisionRadiusMeters);

internal static class PlayVisuals
{
    public static IReadOnlyDictionary<PlayerId, PlayVisual> Build(PlayOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var visuals = new Dictionary<PlayerId, PlayVisual>(options.Offense.Slots.Count + options.Defense.Slots.Count);
        Add(options.Offense, offense: true);
        Add(options.Defense, offense: false);
        return visuals;

        void Add(PlayDefinition definition, bool offense)
        {
            for (int local = 0; local < definition.Slots.Count; local++)
            {
                PlaySlot slot = definition.Slots[local];
                var id = new PlayerId((offense ? 0 : options.Offense.Slots.Count) + local + 1);
                visuals[id] = new PlayVisual(slot.Role, RoleLabel(slot.Role), PhysicalFor(slot.Role, offense),
                    RadiusFor(slot.Role, offense));
            }
        }
    }

    public static PlayerPhysicalProperties PhysicalFor(PositionRole role, bool offense) => role switch
    {
        PositionRole.Quarterback => LocomotionProfiles.Quarterback,
        PositionRole.RunningBack or PositionRole.Fullback => LocomotionProfiles.RunningBack,
        PositionRole.Receiver or PositionRole.TightEnd when offense => LocomotionProfiles.WideReceiver,
        PositionRole.Cornerback or PositionRole.Safety => LocomotionProfiles.WideReceiver,
        PositionRole.Linebacker => LocomotionProfiles.Linebacker,
        PositionRole.End or PositionRole.DefensiveTackle => LocomotionProfiles.OffensiveLineman,
        PositionRole.Center or PositionRole.Guard or PositionRole.Tackle => LocomotionProfiles.OffensiveLineman,
        _ => LocomotionProfiles.WideReceiver
    };

    /// <summary>Mirrors PlayRuntime's role-to-contact-profile mapping for the visual ring and capsule.</summary>
    public static float RadiusFor(PositionRole role, bool offense) => role switch
    {
        PositionRole.Quarterback => 0.36f,
        PositionRole.RunningBack or PositionRole.Fullback => 0.35f,
        PositionRole.Receiver or PositionRole.TightEnd when offense => 0.34f,
        PositionRole.Cornerback or PositionRole.Safety => 0.34f,
        PositionRole.Linebacker => 0.40f,
        PositionRole.End or PositionRole.DefensiveTackle => 0.43f,
        _ => 0.44f
    };

    public static string RoleLabel(PositionRole role) => role switch
    {
        PositionRole.Quarterback => "QB",
        PositionRole.RunningBack => "RB",
        PositionRole.Fullback => "FB",
        PositionRole.Receiver => "WR",
        PositionRole.TightEnd => "TE",
        PositionRole.Center => "C",
        PositionRole.Guard => "G",
        PositionRole.Tackle => "T",
        PositionRole.End => "DE",
        PositionRole.DefensiveTackle => "DT",
        PositionRole.Linebacker => "LB",
        PositionRole.Cornerback => "CB",
        PositionRole.Safety => "S",
        _ => "P"
    };
}
