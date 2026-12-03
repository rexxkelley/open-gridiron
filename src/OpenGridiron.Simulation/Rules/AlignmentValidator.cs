// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Rules;

/// <summary>Snap alignment uses committed player centers and the declared formation roles.</summary>
public static class AlignmentValidator
{
    internal const float LineToleranceMeters = 0.3f;
    internal const float NeutralZoneFrontMeters = 0.15f;

    public static ImmutableArray<PenaltyFlag> Inspect(MatchSnapshot alignment, PlayDefinition offense,
        float lineOfScrimmageXMeters, int attackSign, TeamSide possessingTeam, SimulationTick tick)
    {
        ArgumentNullException.ThrowIfNull(alignment);
        ArgumentNullException.ThrowIfNull(offense);
        if (attackSign is not (-1 or 1) || !float.IsFinite(lineOfScrimmageXMeters) || !Enum.IsDefined(possessingTeam))
        {
            throw new ArgumentException("Snap alignment requires a valid field spot and team direction.");
        }

        PlayerSnapshot[] players = alignment.Players.Where(static player => player.TeamId.Value == 1).ToArray();
        PlaySlot[] slots = offense.Slots.OrderBy(static slot => slot.Slot).ToArray();
        var line = new List<(PlayerSnapshot Player, PlaySlot Slot)>();
        bool legal = players.Length == 11 && slots.Length == 11;
        for (int index = 0; index < Math.Min(players.Length, slots.Length); index++)
        {
            PlayerSnapshot player = players[index];
            PlaySlot slot = slots[index];
            float depth = (player.PositionMeters.X - lineOfScrimmageXMeters) * attackSign;
            if (MathF.Abs(depth) <= LineToleranceMeters)
            {
                line.Add((player, slot));
            }

            legal &= depth <= LineToleranceMeters && (!slot.Eligible || IsReceiverRole(slot.Role));
        }

        legal &= line.Count >= 7 && players.Length - line.Count <= 4;
        if (line.Count >= 2)
        {
            line.Sort(static (left, right) =>
            {
                int order = left.Player.PositionMeters.Y.CompareTo(right.Player.PositionMeters.Y);
                return order != 0 ? order : left.Player.PlayerId.Value.CompareTo(right.Player.PlayerId.Value);
            });
            legal &= line[0].Slot.Eligible && line[^1].Slot.Eligible;
        }

        var flags = ImmutableArray.CreateBuilder<PenaltyFlag>();
        if (!legal)
        {
            flags.Add(new PenaltyFlag(tick, PenaltyKind.IllegalFormation, possessingTeam, null, 5,
                false, false, false, PenaltyEnforcementSpot.PreviousSpot, lineOfScrimmageXMeters,
                "Required eleven players, seven on the line and eligible ends."));
        }

        foreach (PlayerSnapshot defender in alignment.Players)
        {
            if (defender.TeamId.Value == 2 &&
                (defender.PositionMeters.X - lineOfScrimmageXMeters) * attackSign < NeutralZoneFrontMeters)
            {
                flags.Add(new PenaltyFlag(tick, PenaltyKind.Offside, ScrimmageSpots.Other(possessingTeam),
                    defender.PlayerId, 5, false, false, false, PenaltyEnforcementSpot.PreviousSpot,
                    defender.PositionMeters.X, "Defender in the neutral zone at the snap."));
                break;
            }
        }

        return flags.ToImmutable();
    }

    /// <summary>Eligible ends and eligible players in the backfield may receive a forward pass.</summary>
    internal static bool IsEligibleReceiver(PlayDefinition offense, PlaySlot slot)
    {
        if (!slot.Eligible || !IsReceiverRole(slot.Role))
        {
            return false;
        }

        if (slot.AlignmentMeters.X < -LineToleranceMeters)
        {
            return true;
        }

        bool left = true;
        bool right = true;
        foreach (PlaySlot other in offense.Slots)
        {
            if (other.Slot == slot.Slot || MathF.Abs(other.AlignmentMeters.X) > LineToleranceMeters)
            {
                continue;
            }

            left &= slot.AlignmentMeters.Y < other.AlignmentMeters.Y;
            right &= slot.AlignmentMeters.Y > other.AlignmentMeters.Y;
        }

        return left || right;
    }

    internal static bool IsLineman(PositionRole role) =>
        role is PositionRole.Center or PositionRole.Guard or PositionRole.Tackle;

    internal static bool HasLegalOffensiveLine(PlayDefinition offense)
    {
        PlaySlot[] line = [.. offense.Slots
            .Where(static slot => MathF.Abs(slot.AlignmentMeters.X) <= LineToleranceMeters)
            .OrderBy(static slot => slot.AlignmentMeters.Y).ThenBy(static slot => slot.Slot)];
        return line.Length >= 7 && line[0].Eligible && line[^1].Eligible;
    }

    private static bool IsReceiverRole(PositionRole role) =>
        role is PositionRole.Quarterback or PositionRole.RunningBack or PositionRole.Fullback or
            PositionRole.Receiver or PositionRole.TightEnd;
}
