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
    private const int ZoneClimbTick = 19;
    internal const int CheckReleaseTicks = 42;

    /// <summary>
    /// Assigns each eligible blocker a coordinated opponent (unique threat first, then intentional interior
    /// double-team/help on the highest-threat rusher, plus RB blitz pickup when an unblocked rusher threatens).
    /// </summary>
    public static void AssignBlocks(PlayDefinition offense, MatchSnapshot previous, Span<int> targets) =>
        AssignBlocks(offense, previous, targets, Span<bool>.Empty, Span<DecisionReason>.Empty, ProtectionSlide.None);

    internal static void AssignBlocks(
        PlayDefinition offense,
        MatchSnapshot previous,
        Span<int> targets,
        Span<bool> isDoubleTeamHelp,
        Span<DecisionReason> reasons,
        ProtectionSlide slide = ProtectionSlide.None)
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
        bool handoffRun = OffenseCoordination.HandoffSlot(offense) > 0;
        bool hasLead = HasLeadBack(offense);
        bool isOutsideRun = offense.Kind == PlayKind.Run && !hasLead && MathF.Abs(runLane.Y) > 2.5f;
        bool isQbDraw = OffenseCoordination.IsQuarterbackDraw(offense, runLane);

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
            bool lead = slotDef.Role == PositionRole.Fullback && hasLead;
            bool pull = IsPullGuard(slotDef, runLane, hasLead);
            if (pull && !HasClearedPull(position, runLane))
            {
                continue;
            }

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
                        pressureDistance <= RusherRadiusMeters && closing > 1.2f && opponent.X <= 6.5f ||
                        pressureDistance <= ReadinessPressureMeters + 1.5f;

                    if (isPocketThreat && distance <= 7.5f &&
                        (laneOffset <= PassLaneWidthMeters || pressureDistance <= 4.5f))
                    {
                        float roleBias = slotDef.Role == PositionRole.Tackle && MathF.Sign(anchor.Y) == MathF.Sign(opponent.Y) &&
                            MathF.Abs(opponent.Y) >= 2.0f
                            ? -0.65f
                            : slotDef.Role is PositionRole.Center or PositionRole.Guard && MathF.Abs(opponent.Y) <= 2.2f
                                ? -0.45f : 0f;
                        float slideBias = slide switch
                        {
                            ProtectionSlide.Left => -0.60f * (opponent.Y - anchor.Y),
                            ProtectionSlide.Right => 0.60f * (opponent.Y - anchor.Y),
                            ProtectionSlide.Center => 0.35f * MathF.Abs(opponent.Y - anchor.Y),
                            _ => 0f
                        };
                        costs[slot * OpponentCount + defender] =
                            distance + 0.55f * laneOffset + 0.30f * pressureDistance - MathF.Max(0f, closing) * 0.25f +
                            roleBias + slideBias;
                    }
                }
                else
                {
                    // Run blocking: prioritize defenders threatening the run lane and second-level LBs
                    float laneDist = MathF.Abs(opponent.Y - runLane.Y);
                    bool relevant = distance <= RunReachMeters && opponent.X >= carrierPosition.X - 1.5f &&
                        opponent.X <= MathF.Max(carrierPosition.X + 12f, 10f);
                    bool lineRole = slotDef.Role is PositionRole.Center or PositionRole.Guard or PositionRole.Tackle;
                    bool initialCombo = handoffRun && lineRole && !pull && previous.Tick.Value < ZoneClimbTick;
                    if (relevant && (!initialCombo || opponent.X <= 2.65f) &&
                        (!(lead || pull) || laneDist <= 3.1f))
                    {
                        float outsideBias = isOutsideRun && MathF.Sign(opponent.Y) == MathF.Sign(runLane.Y) ? -0.55f : 0f;
                        float rbLeadBias = isQbDraw && slotDef.Role == PositionRole.RunningBack &&
                            opponent.X >= 1.5f && MathF.Abs(opponent.Y - runLane.Y) <= 4.5f
                            ? -1.4f
                            : 0f;
                        float leadBias = lead && opponent.X >= 1.8f ? -1.4f : 0f;
                        costs[slot * OpponentCount + defender] = distance + 0.22f * laneOffset +
                            (lead || pull ? 0.95f : 0.28f) * laneDist + outsideBias + rbLeadBias + leadBias;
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
            if (slotDef.Role is not (PositionRole.Center or PositionRole.Guard or PositionRole.Tackle) ||
                IsPullGuard(slotDef, runLane, hasLead) ||
                handoffRun && kinds[slot] == AssignmentKind.RunBlock && previous.Tick.Value >= ZoneClimbTick)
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
            int heldTarget = ExistingPickup(previous, rbSlot, opponents[..count], claimed);
            if (heldTarget > 0)
            {
                targets[rbSlot] = heldTarget;
                continue;
            }

            Vector2 rbPos = Planar(RequirePlayer(previous, rbSlot + 1));
            bool checkWindowEnded = previous.Tick.Value >= CheckReleaseTicks - 1;
            if (previous.Passing?.Ball.Phase is BallPhase.InFlight or BallPhase.Loose ||
                checkWindowEnded && (rbPos.X > 0.25f || previous.Tick.Value > CheckReleaseTicks + 17))
            {
                continue;
            }

            int blitzerIndex = -1;
            int chipIndex = -1;
            float bestBlitzerScore = float.PositiveInfinity;
            float chipDistance = 2.4f;

            for (int defender = 0; defender < count; defender++)
            {
                Vector2 opp = opponentPositions[defender];
                Vector2 oppVel = opponentVelocities[defender];
                float qbDist = Vector2.Distance(quarterbackPosition, opp);
                Vector2 toQb = quarterbackPosition - opp;
                float closing = qbDist > 0.1f ? Vector2.Dot(oppVel, toQb / qbDist) : 0f;

                float rbDist = Vector2.Distance(rbPos, opp);
                if (claimed[defender])
                {
                    if (previous.Tick.Value < 28 && rbPos.Y * opp.Y > 0f && MathF.Abs(opp.Y) >= 2.6f &&
                        rbDist < chipDistance && closing > 0.8f)
                    {
                        chipDistance = rbDist;
                        chipIndex = defender;
                    }

                    continue;
                }

                if (!IsPocketThreat(opp, qbDist, closing) || qbDist > 9.5f || rbDist > 9.5f ||
                    checkWindowEnded && (rbDist > 3.2f || oppVel.X > -0.75f))
                {
                    continue;
                }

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
            else if (chipIndex >= 0 && !isDoubleTeamHelp.IsEmpty)
            {
                targets[rbSlot] = opponents[chipIndex];
                isDoubleTeamHelp[rbSlot] = true;
            }
        }
    }

    private static int ExistingPickup(MatchSnapshot previous, int slot, ReadOnlySpan<int> opponents,
        Span<bool> claimed)
    {
        if (previous.Contact is { } contact)
        {
            foreach (EngagementSnapshot engagement in contact.Engagements)
            {
                int defender = opponents.IndexOf(engagement.Defender.Value);
                if (engagement.Blocker.Value == slot + 1 && defender >= 0 && !claimed[defender])
                {
                    claimed[defender] = true;
                    return engagement.Defender.Value;
                }
            }
        }

        return 0;
    }

    private static bool IsPocketThreat(Vector2 opponent, float distance, float closing) =>
        MathF.Abs(opponent.Y) <= 8f &&
        (opponent.X <= 2.2f || opponent.X <= 6.5f && closing > 1.2f && distance <= RusherRadiusMeters || distance <= 3.5f);

    private static bool HasLeadBack(PlayDefinition offense)
    {
        if (offense.Kind == PlayKind.Run)
        {
            foreach (PlaySlot slot in offense.Slots)
            {
                if (slot.Role == PositionRole.Fullback && FindAssignment(offense, slot.Slot)?.Kind == AssignmentKind.RunBlock)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsPullGuard(PlaySlot slot, Vector2 lane, bool hasLead) =>
        hasLead && MathF.Abs(lane.Y) is > 2.5f and <= 5f && slot.Role == PositionRole.Guard &&
        slot.AlignmentMeters.Y * lane.Y < 0f;

    private static bool HasClearedPull(Vector2 position, Vector2 lane) =>
        position.Y * MathF.Sign(lane.Y) >= MathF.Abs(lane.Y) - 1.15f;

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
        ProtectionSlide slide,
        out DecisionReason reason,
        out Vector2 aimPoint)
    {
        bool protection = kind == AssignmentKind.PassProtect;
        bool blitzPickup = kind == AssignmentKind.CheckRelease;
        bool isPassBlock = protection || blitzPickup;
        Vector2 qbPos = Planar(RequirePlayer(previous, 1));
        Vector2 carrierPos = Planar(Carrier(previous));
        Vector2 runLane = RunLane(offense);
        bool handoffRun = OffenseCoordination.HandoffSlot(offense) > 0;
        bool hasLead = HasLeadBack(offense);
        bool isOutsideRun = offense.Kind == PlayKind.Run && !hasLead && MathF.Abs(runLane.Y) > 2.5f;
        bool isQbDraw = OffenseCoordination.IsQuarterbackDraw(offense, runLane);
        bool pull = IsPullGuard(slotDef, runLane, hasLead);
        bool lead = slotDef.Role == PositionRole.Fullback && hasLead;

        PlayerSnapshot? defender = targetId > 0 ? FindPlayer(previous, targetId) : null;

        // Parabolic pocket set depth by OL position (creates authentic half-moon pocket!) adjusted for the slide.
        Vector2 pocketLandmark = PocketSetLandmark(slotDef, anchor);
        if (protection)
        {
            pocketLandmark = slide switch
            {
                ProtectionSlide.Left => pocketLandmark with { Y = pocketLandmark.Y + 0.35f },
                ProtectionSlide.Right => pocketLandmark with { Y = pocketLandmark.Y - 0.35f },
                ProtectionSlide.Center => pocketLandmark with { Y = pocketLandmark.Y * 0.80f },
                _ => pocketLandmark
            };
        }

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

        if (pull && !HasClearedPull(position, runLane) && tick <= 60)
        {
            // Clear the heels of the down blocks before turning up into the play-side gap.
            aimPoint = position.X > -0.75f && position.Y * MathF.Sign(runLane.Y) < 0f
                ? new Vector2(-1.45f, anchor.Y + MathF.Sign(runLane.Y) * 0.45f)
                : new Vector2(-1.20f, runLane.Y - MathF.Sign(runLane.Y) * 0.45f);
            reason = DecisionReason.RunPullLead;
            return new PlayIntent(Seek(position, aimPoint), default);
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
            Vector2 climbTarget = lead || pull || slotDef.Role == PositionRole.RunningBack && isQbDraw
                ? new Vector2(MathF.Max(carrierPos.X + 3.5f, 2.5f), runLane.Y)
                : new Vector2(MathF.Max(anchor.X + 3.0f, carrierPos.X + 3.5f),
                    isOutsideRun ? anchor.Y + MathF.Sign(runLane.Y) * 1.45f : anchor.Y);
            aimPoint = climbTarget;
            reason = lead || pull || slotDef.Role == PositionRole.RunningBack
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
                blockEffort = blitzPickup ? -0.35f : DoubleTeamHelpEffort;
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
                Vector2 leadOpp = opponent + oppVel * 0.10f;
                bool edgeSet = !offense.Shotgun && slotDef.Role == PositionRole.Tackle && anchor.Y * opponent.Y > 0f;
                Vector2 mirror = leadOpp + leverageDir * 0.65f;
                if (edgeSet)
                {
                    mirror.Y -= MathF.Sign(anchor.Y) * 0.18f;
                }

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
            if (lead || pull)
            {
                float side = MathF.Sign(runLane.Y);
                float leverage = pull ? side : (opponent.Y >= runLane.Y ? -1f : 1f);
                desiredPoint = opponent + new Vector2(-0.50f, leverage * 0.40f);
                reason = DecisionReason.RunPullLead;
            }
            else if (isOutsideRun)
            {
                float outsideSign = MathF.Sign(runLane.Y);
                desiredPoint = opponent + new Vector2(-0.35f, outsideSign * 0.55f);
                reason = DecisionReason.RunReachSeal;
            }
            else
            {
                float awayFromLane = opponent.Y >= runLane.Y ? 1f : -1f;
                float shoulder = handoffRun && isDoubleTeamHelp ? MathF.CopySign(0.62f, position.Y - opponent.Y) : -awayFromLane * 0.22f;
                desiredPoint = opponent + new Vector2(handoffRun ? -0.35f : -0.20f, shoulder);
                reason = slotDef.Role == PositionRole.RunningBack
                    ? DecisionReason.RunPullLead
                    : handoffRun && isDoubleTeamHelp ? DecisionReason.DoubleTeamCombo : DecisionReason.RunDriveBlock;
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
                Sprint = (!isPassBlock || blitzPickup && !isDoubleTeamHelp) && move.Sprint,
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
        int handoffSlot = OffenseCoordination.HandoffSlot(offense);
        // Pass concepts can use the back's carry landmark to sell the same exchange.
        PlayAssignment? rbCarry = FindAssignment(offense, handoffSlot > 0 ? handoffSlot : 1);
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
