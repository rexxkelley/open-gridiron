// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Intelligence;

internal static partial class OffensePolicy
{
    private const int OffenseSlotCount = 11;
    private const int OpponentCount = 11;
    private const float PassLaneWidthMeters = 5.2f;
    private const float RunReachMeters = 9.5f;
    private const float PassAnchorEffort = -0.85f;
    private const float DoubleTeamHelpEffort = -0.80f;
    private const float BlitzPickupEffort = -0.75f;
    private const float RunDriveEffort = 0.85f;
    private const int DrawPassSetTicks = 14;

    /// <summary>
    /// Assigns each eligible blocker a coordinated opponent (unique threat first, then intentional interior
    /// double-team/help on the highest-threat rusher, plus RB blitz pickup when an unblocked rusher threatens).
    /// </summary>
    public static void AssignBlocks(PlayDefinition offense, MatchSnapshot previous, Span<int> targets) =>
        AssignBlocks(offense, previous, targets, Span<bool>.Empty, Span<DecisionReason>.Empty);

    internal static void AssignBlocks(
        PlayDefinition offense,
        MatchSnapshot previous,
        Span<int> targets,
        Span<bool> isDoubleTeamHelp,
        Span<DecisionReason> reasons)
    {
        targets.Clear();
        if (!isDoubleTeamHelp.IsEmpty)
        {
            isDoubleTeamHelp.Clear();
        }

        if (!reasons.IsEmpty)
        {
            reasons.Clear();
        }

        PlayerSnapshot quarterback = RequirePlayer(previous, 1);
        PlayerSnapshot carrier = Carrier(previous);
        Vector2 quarterbackPosition = Planar(quarterback);
        Vector2 carrierPosition = Planar(carrier);
        Vector2 runLane = RunLane(offense);
        bool isOutsideRun = offense.Kind == PlayKind.Run && MathF.Abs(runLane.Y) > 2.5f;
        bool isQbDraw = offense.Kind == PlayKind.Run && !OffenseCoordination.IsRunningBackHandoffPlay(offense) &&
            MathF.Abs(runLane.Y) <= 2.5f;

        Span<int> opponents = stackalloc int[OpponentCount];
        Span<Vector2> opponentPositions = stackalloc Vector2[OpponentCount];
        Span<Vector2> opponentVelocities = stackalloc Vector2[OpponentCount];
        int count = 0;
        foreach (PlayerSnapshot player in previous.Players)
        {
            if (player.TeamId != quarterback.TeamId)
            {
                opponents[count] = player.PlayerId.Value;
                opponentPositions[count] = Planar(player);
                opponentVelocities[count] = new Vector2(player.VelocityMetersPerSecond.X, player.VelocityMetersPerSecond.Y);
                count++;
            }
        }

        Span<float> costs = stackalloc float[OffenseSlotCount * OpponentCount];
        costs.Fill(float.PositiveInfinity);
        Span<bool> blockers = stackalloc bool[OffenseSlotCount];
        blockers.Clear();
        Span<AssignmentKind> kinds = stackalloc AssignmentKind[OffenseSlotCount];
        kinds.Clear();

        foreach (PlayAssignment assignment in offense.Assignments)
        {
            if (assignment.Kind is not (AssignmentKind.PassProtect or AssignmentKind.RunBlock))
            {
                continue;
            }

            int slot = assignment.Slot;
            blockers[slot] = true;
            kinds[slot] = assignment.Kind;
            PlaySlot slotDef = FindSlot(offense, slot)!;
            Vector2 anchor = slotDef.AlignmentMeters;
            Vector2 position = Planar(RequirePlayer(previous, slot + 1));

            for (int defender = 0; defender < count; defender++)
            {
                Vector2 opponent = opponentPositions[defender];
                Vector2 oppVel = opponentVelocities[defender];
                float distance = Vector2.Distance(position, opponent);
                float laneOffset = MathF.Abs(anchor.Y - opponent.Y);

                if (assignment.Kind == AssignmentKind.PassProtect)
                {
                    float pressureDistance = Vector2.Distance(quarterbackPosition, opponent);
                    Vector2 toQb = quarterbackPosition - opponent;
                    float closing = pressureDistance > 0.1f ? Vector2.Dot(oppVel, toQb / pressureDistance) : 0f;
                    bool isPocketThreat = opponent.X <= 4.5f && MathF.Abs(opponent.Y) <= 7.5f ||
                        (pressureDistance <= RusherRadiusMeters && closing > 1.2f && opponent.X <= 6.5f) ||
                        pressureDistance <= ReadinessPressureMeters + 1.5f;

                    if (isPocketThreat && distance <= 7.5f &&
                        (laneOffset <= PassLaneWidthMeters || pressureDistance <= 4.5f))
                    {
                        // Tackles strongly prefer outside/edge threats; interior OL prefer interior A/B gaps.
                        float roleBias = slotDef.Role == PositionRole.Tackle && MathF.Sign(anchor.Y) == MathF.Sign(opponent.Y) &&
                            MathF.Abs(opponent.Y) >= 2.0f
                            ? -0.65f
                            : slotDef.Role is PositionRole.Center or PositionRole.Guard && MathF.Abs(opponent.Y) <= 2.2f
                                ? -0.45f
                                : 0f;
                        costs[slot * OpponentCount + defender] =
                            distance + 0.55f * laneOffset + 0.30f * pressureDistance - MathF.Max(0f, closing) * 0.25f + roleBias;
                    }
                }
                else
                {
                    // Run blocking: prioritize defenders threatening the run lane and second-level LBs
                    float laneDist = MathF.Abs(opponent.Y - runLane.Y);
                    bool relevant = distance <= RunReachMeters && opponent.X >= carrierPosition.X - 1.5f &&
                        opponent.X <= MathF.Max(carrierPosition.X + 12f, 10f);
                    if (relevant)
                    {
                        float outsideBias = isOutsideRun && MathF.Sign(opponent.Y) == MathF.Sign(runLane.Y) ? -0.55f : 0f;
                        float rbLeadBias = isQbDraw && slotDef.Role == PositionRole.RunningBack &&
                            opponent.X >= 1.5f && MathF.Abs(opponent.Y - runLane.Y) <= 4.5f
                            ? -1.4f
                            : 0f;
                        costs[slot * OpponentCount + defender] =
                            distance + 0.22f * laneOffset + 0.28f * laneDist + outsideBias + rbLeadBias;
                    }
                }
            }
        }

        // Preserve existing active engagements first so linemen don't inexplicably abandon locked blocks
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
                    if (!reasons.IsEmpty)
                    {
                        reasons[slot] = kinds[slot] == AssignmentKind.PassProtect
                            ? DecisionReason.PassSetAnchor
                            : isOutsideRun ? DecisionReason.RunReachSeal : DecisionReason.RunDriveBlock;
                    }
                }
            }
        }

        // Greedy best-pair assignment for all remaining unique threats (ascending slot & player ID break ties)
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
            if (!reasons.IsEmpty)
            {
                reasons[bestSlot] = kinds[bestSlot] == AssignmentKind.PassProtect
                    ? DecisionReason.PassSetAnchor
                    : isOutsideRun ? DecisionReason.RunReachSeal : DecisionReason.RunDriveBlock;
            }
        }

        // Intentional Double-Team / Help Pass-Slide (or Run Combo):
        // When an interior OL (C/G) is uncovered (e.g., 5 OL vs 4 DL), slide to help double-team the most
        // dangerous interior defender instead of standing idle!
        for (int slot = 1; slot < OffenseSlotCount; slot++)
        {
            if (!blockers[slot] || targets[slot] != 0)
            {
                continue;
            }

            PlaySlot slotDef = FindSlot(offense, slot)!;
            if (slotDef.Role is not (PositionRole.Center or PositionRole.Guard or PositionRole.Tackle))
            {
                continue;
            }

            Vector2 pos = Planar(RequirePlayer(previous, slot + 1));
            int helpDefender = -1;
            float helpCost = float.PositiveInfinity;
            for (int defender = 0; defender < count; defender++)
            {
                if (!claimed[defender])
                {
                    continue;
                }

                Vector2 opp = opponentPositions[defender];
                float dist = Vector2.Distance(pos, opp);
                // Help only on nearby interior/pocket threats (never chase a cornerback!)
                if (dist > 3.6f || opp.X > 3.5f || MathF.Abs(opp.Y - pos.Y) > 3.2f)
                {
                    continue;
                }

                float pressureDist = Vector2.Distance(quarterbackPosition, opp);
                float score = dist + 0.45f * pressureDist;
                if (score < helpCost)
                {
                    helpCost = score;
                    helpDefender = defender;
                }
            }

            if (helpDefender >= 0)
            {
                targets[slot] = opponents[helpDefender];
                if (!isDoubleTeamHelp.IsEmpty)
                {
                    isDoubleTeamHelp[slot] = true;
                }

                if (!reasons.IsEmpty)
                {
                    reasons[slot] = kinds[slot] == AssignmentKind.PassProtect
                        ? DecisionReason.DoubleTeamCombo
                        : DecisionReason.RunDriveBlock;
                }
            }
        }

        // Check-Release RB Blitz Pickup: if any legitimate pocket threat remains unclaimed after all 5 OL have
        // claimed their men (e.g., 5-man blitz!), assign that unblocked blitzer to the CheckRelease RB!
        for (int i = 0; i < offense.Assignments.Count; i++)
        {
            PlayAssignment assignment = offense.Assignments[i];
            if (assignment.Kind != AssignmentKind.CheckRelease)
            {
                continue;
            }

            int rbSlot = assignment.Slot;
            Vector2 rbPos = Planar(RequirePlayer(previous, rbSlot + 1));
            int blitzerIndex = -1;
            float bestBlitzerScore = float.PositiveInfinity;

            for (int defender = 0; defender < count; defender++)
            {
                if (claimed[defender])
                {
                    continue;
                }

                Vector2 opp = opponentPositions[defender];
                Vector2 oppVel = opponentVelocities[defender];
                float qbDist = Vector2.Distance(quarterbackPosition, opp);
                Vector2 toQb = quarterbackPosition - opp;
                float closing = qbDist > 0.1f ? Vector2.Dot(oppVel, toQb / qbDist) : 0f;

                bool isBlitzer = opp.X <= 4.5f && MathF.Abs(opp.Y) <= 6.5f &&
                    (qbDist <= 8.5f && closing > 1.0f || qbDist <= 5.5f);
                if (!isBlitzer)
                {
                    continue;
                }

                float rbDist = Vector2.Distance(rbPos, opp);
                float score = qbDist + 0.4f * rbDist - closing * 0.35f;
                if (score < bestBlitzerScore)
                {
                    bestBlitzerScore = score;
                    blitzerIndex = defender;
                }
            }

            if (blitzerIndex >= 0)
            {
                targets[rbSlot] = opponents[blitzerIndex];
                claimed[blitzerIndex] = true;
                if (!reasons.IsEmpty)
                {
                    reasons[rbSlot] = DecisionReason.BlitzPickup;
                }
            }
        }
    }

    internal static PlayIntent PlanAssignedBlock(
        PlayDefinition offense,
        AssignmentKind kind,
        PlaySlot slotDef,
        MatchSnapshot previous,
        Vector2 position,
        Vector2 anchor,
        int targetId,
        int tick,
        bool isDoubleTeamHelp,
        out DecisionReason reason,
        out Vector2 aimPoint)
    {
        bool protection = kind == AssignmentKind.PassProtect;
        bool blitzPickup = kind == AssignmentKind.CheckRelease;
        bool isPassBlock = protection || blitzPickup;
        Vector2 qbPos = Planar(RequirePlayer(previous, 1));
        Vector2 carrierPos = Planar(Carrier(previous));
        Vector2 runLane = RunLane(offense);
        bool isOutsideRun = offense.Kind == PlayKind.Run && MathF.Abs(runLane.Y) > 2.5f;
        bool isQbDraw = offense.Kind == PlayKind.Run && !OffenseCoordination.IsRunningBackHandoffPlay(offense) &&
            MathF.Abs(runLane.Y) <= 2.5f;

        PlayerSnapshot? defender = targetId > 0 ? FindPlayer(previous, targetId) : null;

        // Parabolic pocket set depth by OL position (creates authentic half-moon pocket!)
        Vector2 pocketLandmark = PocketSetLandmark(slotDef, anchor);

        // On QB Draw, OL sells a brief pass set for DrawPassSetTicks before driving
        if (!isPassBlock && isQbDraw && tick < DrawPassSetTicks &&
            slotDef.Role is PositionRole.Center or PositionRole.Guard or PositionRole.Tackle)
        {
            Vector2 drawSet = anchor - new Vector2(0.55f, 0f);
            aimPoint = drawSet;
            reason = DecisionReason.PassSetAnchor;
            MoveIntent setMove = Seek(position, drawSet);
            ContactIntent setContact = defender is not null &&
                Vector2.DistanceSquared(position, Planar(defender)) <= BlockContactMeters * BlockContactMeters
                ? ContactIntent.Block(defender.PlayerId, PassAnchorEffort)
                : default;
            return new PlayIntent(setMove with { Sprint = false, KeepFacing = true }, setContact);
        }

        if (defender is null)
        {
            if (isPassBlock)
            {
                aimPoint = pocketLandmark;
                reason = DecisionReason.PassSlideHelp;
                MoveIntent hold = Seek(position, pocketLandmark);
                return new PlayIntent(hold with { Sprint = false, KeepFacing = true }, default);
            }

            // Run blocker with no immediate assigned defender climbs toward second level along the run lane
            Vector2 climbTarget = slotDef.Role == PositionRole.RunningBack && isQbDraw
                ? new Vector2(MathF.Max(carrierPos.X + 3.5f, 2.5f), runLane.Y)
                : new Vector2(MathF.Max(anchor.X + 3.0f, carrierPos.X + 3.5f),
                    isOutsideRun ? MathF.Sign(runLane.Y) * MathF.Min(MathF.Abs(anchor.Y) + 2.5f, 12f) : anchor.Y);
            aimPoint = climbTarget;
            reason = slotDef.Role == PositionRole.RunningBack
                ? DecisionReason.RunPullLead
                : DecisionReason.SecondLevelClimb;
            MoveIntent climb = Seek(position, climbTarget);
            return new PlayIntent(climb, default);
        }

        Vector2 opponent = Planar(defender);
        Vector2 oppVel = new(defender.VelocityMetersPerSecond.X, defender.VelocityMetersPerSecond.Y);
        Vector2 desiredPoint;
        float blockEffort;

        if (isPassBlock)
        {
            // Meet the rusher on the quarterback's inside-shoulder leverage line, keeping the pocket intact!
            Vector2 toQb = qbPos - opponent;
            Vector2 leverageDir = toQb.LengthSquared() > 0.001f ? Vector2.Normalize(toQb) : -Vector2.UnitX;

            if (isDoubleTeamHelp)
            {
                // Help blocker shades to the open hip toward QB so both blockers don't collide head-on
                float sideSign = position.Y >= opponent.Y ? 1f : -1f;
                Vector2 perp = new(-leverageDir.Y, leverageDir.X);
                desiredPoint = opponent + leverageDir * 0.65f + perp * (sideSign * 0.55f);
                blockEffort = DoubleTeamHelpEffort;
                reason = DecisionReason.DoubleTeamCombo;
            }
            else if (blitzPickup)
            {
                // RB steps up aggressively to meet the unblocked blitzer before he reaches QB
                desiredPoint = opponent + oppVel * 0.14f + leverageDir * 0.55f;
                blockEffort = BlitzPickupEffort;
                reason = DecisionReason.BlitzPickup;
            }
            else
            {
                // Standard pass set: don't chase past the LOS; mirror rusher into the parabolic pocket arc!
                Vector2 leadOpp = opponent + oppVel * 0.10f;
                Vector2 mirror = leadOpp + leverageDir * 0.65f;
                // Keep pass protectors from lunging way past the LOS on early ticks
                if (tick < 20 && mirror.X > pocketLandmark.X + 0.8f)
                {
                    mirror.X = MathF.Min(mirror.X, anchor.X - 0.15f);
                }

                desiredPoint = mirror;
                blockEffort = PassAnchorEffort;
                reason = DecisionReason.PassSetAnchor;
            }
        }
        else
        {
            // Run blocking: drive/seal leverage based on inside vs outside run scheme
            if (isOutsideRun)
            {
                // Outside reach/seal: get outside shoulder on defender to turn him inside away from sideline!
                float outsideSign = MathF.Sign(runLane.Y == 0f ? 1f : runLane.Y);
                desiredPoint = opponent + new Vector2(-0.35f, outsideSign * 0.55f);
                reason = slotDef.Role is PositionRole.RunningBack or PositionRole.Guard
                    ? DecisionReason.RunPullLead
                    : DecisionReason.RunReachSeal;
            }
            else
            {
                // Inside run: drive through the defender's frame and seal him away from the run lane!
                float awayFromLane = opponent.Y >= runLane.Y ? 1f : -1f;
                desiredPoint = opponent + new Vector2(-0.20f, -awayFromLane * 0.22f);
                reason = slotDef.Role == PositionRole.RunningBack
                    ? DecisionReason.RunPullLead
                    : DecisionReason.RunDriveBlock;
            }

            blockEffort = RunDriveEffort;
        }

        aimPoint = desiredPoint;
        MoveIntent move = Seek(position, desiredPoint);
        bool inContactRange = Vector2.DistanceSquared(position, opponent) <= BlockContactMeters * BlockContactMeters;
        ContactIntent contact = inContactRange
            ? ContactIntent.Block(defender.PlayerId, blockEffort)
            : default;

        return new PlayIntent(
            move with
            {
                Sprint = !isPassBlock && move.Sprint,
                KeepFacing = isPassBlock && !blitzPickup
            },
            contact);
    }

    private static PlayIntent PlanAssignedBlock(
        AssignmentKind kind, MatchSnapshot previous, Vector2 position, Vector2 anchor, int targetId)
    {
        var dummySlot = new PlaySlot(6, PositionRole.Guard, anchor, false);
        bool protection = kind == AssignmentKind.PassProtect;
        Vector2 carrier = Planar(Carrier(previous));
        PlayerSnapshot? defender = targetId > 0 ? FindPlayer(previous, targetId) : null;
        if (defender is null)
        {
            Vector2 landmark = protection
                ? anchor - new Vector2(0.9f, 0f)
                : new Vector2(MathF.Max(anchor.X + 2f, carrier.X + 3f), anchor.Y);
            MoveIntent hold = Seek(position, landmark);
            return new PlayIntent(hold with { Sprint = false, KeepFacing = protection }, default);
        }

        Vector2 opponent = Planar(defender);
        Vector2 inside = protection ? carrier - opponent : new Vector2(-1f, (carrier.Y - opponent.Y) * 0.4f);
        Vector2 leverage = inside.LengthSquared() > 0.001f ? Vector2.Normalize(inside) * 0.50f : Vector2.Zero;
        MoveIntent move = Seek(position, opponent + leverage);
        float effort = protection ? PassAnchorEffort : RunDriveEffort;
        ContactIntent contact = Vector2.DistanceSquared(position, opponent) <= BlockContactMeters * BlockContactMeters
            ? ContactIntent.Block(defender.PlayerId, effort)
            : default;
        return new PlayIntent(move with { Sprint = !protection && move.Sprint, KeepFacing = protection }, contact);
    }

    private static Vector2 PocketSetLandmark(PlaySlot slotDef, Vector2 anchor) => slotDef.Role switch
    {
        PositionRole.Center => new Vector2(anchor.X - 0.90f, anchor.Y),
        PositionRole.Guard => new Vector2(anchor.X - 1.35f, anchor.Y * 1.05f),
        PositionRole.Tackle => new Vector2(anchor.X - 2.15f, anchor.Y + MathF.Sign(anchor.Y) * 0.65f),
        _ => new Vector2(anchor.X - 0.90f, anchor.Y)
    };

    internal static Vector2 GetRunLane(PlayDefinition offense) => RunLane(offense);

    private static Vector2 RunLane(PlayDefinition offense)
    {
        // Prefer RB Carry landmark on RB handoff runs, otherwise QB Carry landmark
        PlayAssignment? rbCarry = FindAssignment(offense, 1);
        if (rbCarry is { Kind: AssignmentKind.Carry } && rbCarry.ZoneCenter != Vector2.Zero)
        {
            return rbCarry.ZoneCenter;
        }

        Vector2 alignment = FindSlot(offense, 0)!.AlignmentMeters;
        PlayAssignment? carry = FindAssignment(offense, 0);
        if (carry is { Kind: AssignmentKind.Carry } && carry.ZoneCenter != Vector2.Zero)
        {
            return carry.ZoneCenter;
        }

        return new Vector2(0f, alignment.Y);
    }
}
