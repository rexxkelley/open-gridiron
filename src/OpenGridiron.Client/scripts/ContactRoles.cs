// SPDX-License-Identifier: GPL-3.0-only

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Client;

/// <summary>One human-driven authority participant in a contact drill.</summary>
internal sealed record ContactBinding(ControllerId Controller, PlayerId Player, string Role)
{
    public string Label => $"{Role} P{Player.Value}";
}

/// <summary>
/// Presentation-side roster knowledge for the four frozen ContactDrill scenarios. The role tables mirror
/// ContactDrill's public roster layout and the resolved ContactOptions attributes. They never modify authority
/// state; they select a model, a collision-ring radius and the controller bindings the client may drive.
/// </summary>
internal static class ContactRoles
{
    // ContactProfiles default collision radii from Simulation/Contact/ContactTypes.cs. ContactDrill.Resolve
    // publishes the same values through ContactOptions.Carrier/Defender/Blocker; the check verifies these pins.
    public const float QuarterbackRadius = 0.36f;
    public const float RunningBackRadius = 0.35f;
    public const float WideReceiverRadius = 0.34f;
    public const float LinebackerRadius = 0.40f;
    public const float OffensiveLinemanRadius = 0.44f;
    public const float DefensiveLinemanRadius = 0.43f;

    public static ContactAttributes AttributesFor(ContactOptions resolved, PlayerId player)
    {
        ArgumentNullException.ThrowIfNull(resolved);
        int slot = player.Value - 1;
        if (slot == 0)
        {
            return resolved.Carrier ?? ContactAttributes.Reference;
        }

        int blockers = resolved.Drill is ContactDrillKind.LineBattle or ContactDrillKind.CarrierContact
            ? resolved.Blockers
            : 0;
        return slot <= blockers
            ? resolved.Blocker ?? ContactAttributes.Reference
            : resolved.Defender ?? ContactAttributes.Reference;
    }

    public static float CollisionRadius(ContactOptions resolved, PlayerId player) =>
        AttributesFor(resolved, player).CollisionRadiusMeters;

    public static PlayerPhysicalProperties PhysicalFor(ContactOptions resolved, PlayerId playerId)
    {
        int slot = playerId.Value - 1;
        int firstDefenderSlot = 1 + (resolved.Drill is ContactDrillKind.LineBattle or ContactDrillKind.CarrierContact
            ? resolved.Blockers
            : 0);
        return resolved.Drill switch
        {
            ContactDrillKind.OpenFieldTackle => slot == 0 ? LocomotionProfiles.RunningBack : LocomotionProfiles.Linebacker,
            ContactDrillKind.LineBattle => slot == 0
                ? LocomotionProfiles.Quarterback
                : LocomotionProfiles.OffensiveLineman,
            ContactDrillKind.ContestedPassing => slot switch
            {
                0 => LocomotionProfiles.Quarterback,
                1 => LocomotionProfiles.WideReceiver,
                _ => LocomotionProfiles.Linebacker
            },
            ContactDrillKind.CarrierContact => slot == 0
                ? LocomotionProfiles.RunningBack
                : slot < firstDefenderSlot
                    ? LocomotionProfiles.OffensiveLineman
                    : (slot - firstDefenderSlot) % 3 == 2
                        ? LocomotionProfiles.OffensiveLineman
                        : LocomotionProfiles.Linebacker,
            _ => LocomotionProfiles.Linebacker
        };
    }

    public static string RoleFor(ContactOptions resolved, PlayerId playerId)
    {
        int slot = playerId.Value - 1;
        int blockers = resolved.Drill is ContactDrillKind.LineBattle or ContactDrillKind.CarrierContact
            ? resolved.Blockers
            : 0;
        return resolved.Drill switch
        {
            ContactDrillKind.OpenFieldTackle => slot == 0 ? "RB" : "LB",
            ContactDrillKind.LineBattle => slot == 0 ? "QB" : slot <= blockers ? "OL" : "DL",
            ContactDrillKind.ContestedPassing => slot switch
            {
                0 => "QB",
                1 => "WR",
                _ => "LB"
            },
            ContactDrillKind.CarrierContact => slot == 0 ? "RB" : slot <= blockers ? "OL" : "LB",
            _ => "P"
        };
    }

    public static bool IsLineBattleBlocker(ContactOptions resolved, PlayerId player) =>
        resolved.Drill == ContactDrillKind.LineBattle && player.Value is >= 2 &&
        player.Value <= resolved.Blockers + 1;

    public static bool IsLineBattleRusher(ContactOptions resolved, PlayerId player) =>
        resolved.Drill == ContactDrillKind.LineBattle && player.Value > resolved.Blockers + 1;

    /// <summary>Controller bindings published by ContactDrill's fixed scenario rosters.</summary>
    public static IReadOnlyList<ContactBinding> Bindings(ContactOptions resolved, MatchSnapshot initial)
    {
        ArgumentNullException.ThrowIfNull(resolved);
        ArgumentNullException.ThrowIfNull(initial);
        var bindings = new List<ContactBinding>(3);
        Add(ContactDrill.CarrierController, new PlayerId(1));
        switch (resolved.Drill)
        {
            case ContactDrillKind.OpenFieldTackle:
                Add(ContactDrill.SecondController, new PlayerId(2));
                break;
            case ContactDrillKind.LineBattle:
                Add(ContactDrill.SecondController, new PlayerId(2));
                Add(ContactDrill.ThirdController, new PlayerId(resolved.Blockers + 2));
                break;
            default:
                break;
        }

        return bindings;

        void Add(ControllerId controller, PlayerId player)
        {
            if (bindings.Any(binding => binding.Controller == controller || binding.Player == player) ||
                initial.Players.All(candidate => candidate.PlayerId != player))
            {
                return;
            }

            bindings.Add(new ContactBinding(controller, player, RoleFor(resolved, player)));
        }
    }

    public static IReadOnlyList<PlayerId> Opponents(MatchSnapshot snapshot, PlayerId player)
    {
        PlayerSnapshot? self = snapshot.Players.FirstOrDefault(candidate => candidate.PlayerId == player);
        if (self is null)
        {
            return Array.Empty<PlayerId>();
        }

        return snapshot.Players
            .Where(candidate => candidate.TeamId != self.TeamId)
            .Select(candidate => candidate.PlayerId)
            .OrderBy(candidate => candidate.Value)
            .ToArray();
    }

    /// <summary>Pinned client table used by the headless check and the README.</summary>
    public static float PinnedRadius(string role) => role switch
    {
        "QB" => QuarterbackRadius,
        "RB" => RunningBackRadius,
        "WR" => WideReceiverRadius,
        "LB" => LinebackerRadius,
        "OL" => OffensiveLinemanRadius,
        "DL" => DefensiveLinemanRadius,
        _ => throw new ArgumentOutOfRangeException(nameof(role))
    };
}
