// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Intelligence;

internal static partial class OffensePolicy
{
    private const int OffenseSlotCount = 11;
    private const int OpponentCount = 11;
    private const float PassSetDepthMeters = 0.9f;
    private const float PassLaneWidthMeters = 4.5f;
    private const float RunReachMeters = 8f;

    /// <summary>Assigns each eligible blocker a distinct opponent using committed positions and engagements.</summary>
    public static void AssignBlocks(PlayDefinition offense, MatchSnapshot previous, Span<int> targets)
    {
        targets.Clear();
        PlayerSnapshot quarterback = RequirePlayer(previous, 1);
        PlayerSnapshot carrier = Carrier(previous);
        Vector2 quarterbackPosition = Planar(quarterback);
        Vector2 carrierPosition = Planar(carrier);
        Vector2 runLane = offense.Kind == PlayKind.Run ? RunLane(offense) : carrierPosition;

        Span<int> opponents = stackalloc int[OpponentCount];
        Span<Vector2> opponentPositions = stackalloc Vector2[OpponentCount];
        int count = 0;
        foreach (PlayerSnapshot player in previous.Players)
        {
            if (player.TeamId != quarterback.TeamId)
            {
                opponents[count] = player.PlayerId.Value;
                opponentPositions[count++] = Planar(player);
            }
        }

        Span<float> costs = stackalloc float[OffenseSlotCount * OpponentCount];
        costs.Fill(float.PositiveInfinity);
        Span<bool> blockers = stackalloc bool[OffenseSlotCount];
        blockers.Clear();
        foreach (PlayAssignment assignment in offense.Assignments)
        {
            if (assignment.Kind is not (AssignmentKind.PassProtect or AssignmentKind.RunBlock))
            {
                continue;
            }

            int slot = assignment.Slot;
            blockers[slot] = true;
            Vector2 anchor = FindSlot(offense, slot)!.AlignmentMeters;
            Vector2 position = Planar(RequirePlayer(previous, slot + 1));
            for (int defender = 0; defender < count; defender++)
            {
                Vector2 opponent = opponentPositions[defender];
                float distance = Vector2.Distance(position, opponent);
                float laneOffset = MathF.Abs(anchor.Y - opponent.Y);
                if (assignment.Kind == AssignmentKind.PassProtect)
                {
                    float pressureDistance = Vector2.Distance(quarterbackPosition, opponent);
                    if (pressureDistance <= RusherRadiusMeters && distance <= 6f &&
                        (laneOffset <= PassLaneWidthMeters || pressureDistance <= ReadinessPressureMeters) &&
                        opponent.X <= anchor.X + 3.5f)
                    {
                        costs[slot * OpponentCount + defender] =
                            distance + 0.6f * laneOffset + 0.35f * pressureDistance;
                    }
                }
                else if (distance <= RunReachMeters && opponent.X >= carrierPosition.X - 1f)
                {
                    costs[slot * OpponentCount + defender] = distance + 0.2f * laneOffset +
                        0.2f * MathF.Abs(opponent.Y - runLane.Y);
                }
            }
        }

        Span<bool> claimed = stackalloc bool[OpponentCount];
        claimed.Clear();
        if (previous.Contact is { } contact)
        {
            foreach (EngagementSnapshot engagement in contact.Engagements)
            {
                int slot = engagement.Blocker.Value - 1;
                int defender = opponents[..count].IndexOf(engagement.Defender.Value);
                if (slot is > 0 and < OffenseSlotCount && blockers[slot] &&
                    defender >= 0 && !claimed[defender] && targets[slot] == 0)
                {
                    targets[slot] = engagement.Defender.Value;
                    claimed[defender] = true;
                }
            }
        }

        // Claim the best remaining pair first. Ascending slot and player ID break equal costs.
        for (int pass = 1; pass < OffenseSlotCount; pass++)
        {
            int bestSlot = 0;
            int bestDefender = 0;
            float bestCost = float.PositiveInfinity;
            for (int slot = 1; slot < OffenseSlotCount; slot++)
            {
                if (!blockers[slot] || targets[slot] != 0)
                {
                    continue;
                }

                for (int defender = 0; defender < count; defender++)
                {
                    float cost = costs[slot * OpponentCount + defender];
                    if (!claimed[defender] && cost < bestCost)
                    {
                        bestCost = cost;
                        bestSlot = slot;
                        bestDefender = defender;
                    }
                }
            }

            if (bestSlot == 0)
            {
                break;
            }

            targets[bestSlot] = opponents[bestDefender];
            claimed[bestDefender] = true;
        }
    }

    private static PlayIntent PlanAssignedBlock(
        AssignmentKind kind, MatchSnapshot previous, Vector2 position, Vector2 anchor, int targetId)
    {
        bool protection = kind == AssignmentKind.PassProtect;
        Vector2 carrier = Planar(Carrier(previous));
        PlayerSnapshot? defender = targetId > 0 ? FindPlayer(previous, targetId) : null;
        if (defender is null)
        {
            Vector2 landmark = protection
                ? anchor - new Vector2(PassSetDepthMeters, 0f)
                : new Vector2(MathF.Max(anchor.X + 2f, carrier.X + 3f), anchor.Y);
            MoveIntent hold = Seek(position, landmark);
            return new PlayIntent(hold with { Sprint = false, KeepFacing = protection }, default);
        }

        Vector2 opponent = Planar(defender);
        Vector2 inside = protection ? carrier - opponent : new Vector2(-1f, (carrier.Y - opponent.Y) * 0.4f);
        Vector2 leverage = inside.LengthSquared() > 0.001f ? Vector2.Normalize(inside) * 0.45f : Vector2.Zero;
        MoveIntent move = Seek(position, opponent + leverage);
        ContactIntent contact = Vector2.DistanceSquared(position, opponent) <= BlockContactMeters * BlockContactMeters
            ? ContactIntent.Block(defender.PlayerId)
            : default;
        return new PlayIntent(move with { Sprint = !protection && move.Sprint, KeepFacing = protection }, contact);
    }

    private static Vector2 RunLane(PlayDefinition offense)
    {
        Vector2 alignment = FindSlot(offense, 0)!.AlignmentMeters;
        PlayAssignment? carry = FindAssignment(offense, 0);
        if (carry is { Kind: AssignmentKind.Carry } && carry.ZoneCenter != Vector2.Zero)
        {
            return carry.ZoneCenter;
        }

        return new Vector2(0f, alignment.Y);
    }
}
