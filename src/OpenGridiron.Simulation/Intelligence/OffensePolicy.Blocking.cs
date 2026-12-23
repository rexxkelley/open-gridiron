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
    private const int ScreenTackleSellTicks = 42;
    private const int ScreenInteriorFreeReleaseTicks = 22;
    private const float ScreenLeadReachMeters = 13.0f;
    private const float ScreenAlleyHalfWidthMeters = 9.0f;
    private const float ScreenLeadSideClampMeters = 21.5f;
    internal const int CheckReleaseTicks = 42;

    // How long after the check window a back who has not released still picks up a delayed rusher.
    private const int LateBlitzPickupTicks = 48;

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
        int readKey = BallExchange.ReadKey(offense, previous);
        ScreenContext screen = ResolveScreen(offense, previous, quarterback);

        Span<int> opponents = stackalloc int[OpponentCount];
        Span<Vector2> opponentPositions = stackalloc Vector2[OpponentCount];
        Span<Vector2> opponentVelocities = stackalloc Vector2[OpponentCount];
        int count = 0;
        foreach (PlayerSnapshot player in previous.Players)
        {
            // An option leaves the man it reads alone.
            if (player.TeamId != quarterback.TeamId && player.PlayerId.Value - 1 != readKey)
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
        Span<bool> screenLead = stackalloc bool[OffenseSlotCount];
        screenLead.Clear();

        foreach (PlayAssignment assignment in offense.Assignments)
        {
            if (assignment.Kind is not (AssignmentKind.PassProtect or AssignmentKind.RunBlock))
            {
                continue;
            }

            int slot = assignment.Slot;
            PlaySlot slotDef = FindSlot(offense, slot)!;
            if (IsScreenStagingLineman(screen, slotDef, assignment.Kind, previous, previous.Tick.Value))
            {
                // Designed screen OL release: slip off the rush after the brief sell and stage behind the line.
                continue;
            }

            bool isScreenLead = IsScreenLeadBlocker(screen, slotDef, assignment.Kind);
            bool isPreReleaseSkillScreen = IsPreReleaseSkillScreenBlocker(screen, slotDef, assignment.Kind);
            blockers[slot] = true;
            kinds[slot] = isScreenLead ? AssignmentKind.RunBlock : assignment.Kind;
            screenLead[slot] = isScreenLead;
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

                if (isScreenLead)
                {
                    float alleyDist = MathF.Abs(opponent.Y - screen.AlleyY);
                    if (distance <= ScreenLeadReachMeters &&
                        opponent.X >= screen.TargetPosition.X - 1.5f &&
                        opponent.X <= MathF.Max(screen.TargetPosition.X + 18f, 14f) &&
                        alleyDist <= ScreenAlleyHalfWidthMeters)
                    {
                        float carrierDist = Vector2.Distance(screen.TargetPosition, opponent);
                        float laneBias = MathF.Abs(ScreenLeadLaneY(screen, slotDef) - opponent.Y) * 0.35f;
                        costs[slot * OpponentCount + defender] =
                            distance + 0.45f * alleyDist + 0.35f * carrierDist + laneBias;
                    }
                }
                else if (isPreReleaseSkillScreen)
                {
                    float alleyDist = MathF.Abs(opponent.Y - screen.AlleyY);
                    if (distance <= 6.0f && opponent.X is >= -2.5f and <= 1.2f && alleyDist <= 3.5f)
                    {
                        costs[slot * OpponentCount + defender] = distance + 0.50f * alleyDist;
                    }
                }
                else if (assignment.Kind == AssignmentKind.PassProtect)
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
                    defender >= 0 && !claimed[defender] && targets[slot] == 0 &&
                    (!screenLead[slot] || float.IsFinite(costs[slot * OpponentCount + defender])))
                {
                    targets[slot] = engagement.Defender.Value;
                    claimed[defender] = true;
                    if (!reasons.IsEmpty)
                    {
                        reasons[slot] = screenLead[slot]
                            ? DecisionReason.RunPullLead
                            : kinds[slot] == AssignmentKind.PassProtect
                                ? DecisionReason.PassSetAnchor
                                : isOutsideRun ? DecisionReason.RunReachSeal : DecisionReason.RunDriveBlock;
                    }
                }
            }
        }

        // Pass protection is assigned as a unit: the minimum total-cost matching of free protectors to rushers,
        // so a tackle takes the edge rusher when the guard inside him can take the end instead of both
        // linemen chasing the nearest man and leaving the widest rusher free.
        AssignProtection(offense, previous, blockers, kinds, targets, claimed, costs, opponents, opponentPositions,
            opponentVelocities, count, quarterbackPosition, reasons);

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
                reasons[bestSlot] = screenLead[bestSlot]
                    ? DecisionReason.RunPullLead
                    : kinds[bestSlot] == AssignmentKind.PassProtect
                        ? DecisionReason.PassSetAnchor
                        : isOutsideRun ? DecisionReason.RunReachSeal : DecisionReason.RunDriveBlock;
            }
        }

        // Intentional Double-Team / Help Pass-Slide (or Run Combo):
        // When an interior OL (C/G) is uncovered (e.g., 5 OL vs 4 DL), slide to help double-team the most
        // dangerous interior defender instead of standing idle!
        for (int slot = 1; slot < OffenseSlotCount; slot++)
        {
            if (!blockers[slot] || targets[slot] != 0 || screenLead[slot])
            {
                continue;
            }

            PlaySlot slotDef = FindSlot(offense, slot)!;
            // A spare pass protector of any position helps; in the run game only linemen double.
            if (slotDef.Role is not (PositionRole.Center or PositionRole.Guard or PositionRole.Tackle) &&
                kinds[slot] != AssignmentKind.PassProtect ||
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
                // In protection, the rusher nobody has locked up yet is the one winning: help there first.
                if (kinds[slot] == AssignmentKind.PassProtect && !IsEngagedDefender(previous, opponents[defender]))
                {
                    score -= UnblockedHelpBonus;
                }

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
            if (targets[rbSlot] != 0)
            {
                continue;
            }

            int heldTarget = ExistingPickup(previous, rbSlot, opponents[..count], claimed);
            if (heldTarget > 0)
            {
                targets[rbSlot] = heldTarget;
                continue;
            }

            Vector2 rbPos = Planar(RequirePlayer(previous, rbSlot + 1));
            bool checkWindowEnded = previous.Tick.Value >= CheckReleaseTicks - 1;
            // A back still in the backfield stays responsible for a late, delayed rusher; once released past the
            // line, or well after the check window, the route belongs to the play again.
            if (previous.Passing?.Ball.Phase is BallPhase.InFlight or BallPhase.Loose ||
                checkWindowEnded && (rbPos.X > 0.25f || previous.Tick.Value > CheckReleaseTicks + LateBlitzPickupTicks))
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
                if (claimed[defender] && !HasBeatenProtector(previous, targets, opponents[defender], opp, qbDist,
                        quarterbackPosition, closing))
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
                    checkWindowEnded && (rbDist > 4.5f && qbDist > 5.5f || closing < 0.75f))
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

    // Cost of leaving a protector without a rusher. Definite rushers carry a priority far larger than any
    // pairing cost, so the matching blocks every man it can reach on the line or already rushing first; a spare
    // protector then takes a possible rusher only when he is close enough to matter.
    private const float UnassignedProtectorCost = 12f;
    private const float BackPickupReachMeters = 9.5f;
    private const float BackPickupPremium = 2f;
    private const float DefiniteRusherDepthMeters = 2.2f;
    private const float DefiniteRusherPriority = 30f;
    private const int LineRusherTier = 0;
    private const int DepthRusherTier = 1;
    private const int PossibleRusherTier = 2;
    // A defender off the line counts as rushing only while he runs within about 25 degrees of the quarterback.
    private const float DefiniteRushHeadingCosine = 0.9f;
    private const float BigOnBigPremium = 1f;
    private const float UnblockedHelpBonus = 1f;

    private static void AssignProtection(
        PlayDefinition offense,
        MatchSnapshot previous,
        ReadOnlySpan<bool> blockers,
        ReadOnlySpan<AssignmentKind> kinds,
        Span<int> targets,
        Span<bool> claimed,
        ReadOnlySpan<float> costs,
        ReadOnlySpan<int> opponents,
        ReadOnlySpan<Vector2> opponentPositions,
        ReadOnlySpan<Vector2> opponentVelocities,
        int count,
        Vector2 quarterback,
        Span<DecisionReason> reasons)
    {
        Span<int> rows = stackalloc int[OffenseSlotCount];
        int rowCount = 0;
        for (int slot = 1; slot < OffenseSlotCount; slot++)
        {
            if (blockers[slot] && targets[slot] == 0 && kinds[slot] == AssignmentKind.PassProtect)
            {
                rows[rowCount++] = slot;
            }
        }

        if (rowCount == 0)
        {
            return;
        }

        // During the check window a back who is not yet blocking joins the count, so the line slides away from
        // the side he can reach and he takes the rusher nearest him. The premium keeps linemen first.
        int backSlot = 0;
        if (previous.Tick.Value < CheckReleaseTicks - 1 && previous.Passing?.Ball.Phase is not
                (BallPhase.InFlight or BallPhase.Loose))
        {
            foreach (PlayAssignment assignment in offense.Assignments)
            {
                if (assignment.Kind == AssignmentKind.CheckRelease && !IsEngagedBlocker(previous, assignment.Slot))
                {
                    backSlot = assignment.Slot;
                    break;
                }
            }
        }

        Span<int> threats = stackalloc int[OpponentCount];
        int threatCount = 0;
        for (int defender = 0; defender < count; defender++)
        {
            if (claimed[defender])
            {
                continue;
            }

            for (int row = 0; row < rowCount; row++)
            {
                if (float.IsFinite(costs[rows[row] * OpponentCount + defender]))
                {
                    threats[threatCount++] = defender;
                    break;
                }
            }
        }

        if (threatCount == 0)
        {
            return;
        }

        int lineRows = rowCount;
        Vector2 back = default;
        if (backSlot > 0)
        {
            back = Planar(RequirePlayer(previous, backSlot + 1));
            rows[rowCount++] = backSlot;
        }

        // Men on the line are counted first, as a unit; then men already rushing from depth take only the
        // protectors the line count leaves free, so a blitzer still several metres off can never pull a lineman off
        // the down man he fits best. Linebackers at depth who may still drop come last.
        Span<int> tier = stackalloc int[OpponentCount];
        for (int column = 0; column < threatCount; column++)
        {
            Vector2 threat = opponentPositions[threats[column]];
            Vector2 velocity = opponentVelocities[threats[column]];
            Vector2 toQuarterback = quarterback - threat;
            float closing = toQuarterback.LengthSquared() > 0.01f
                ? Vector2.Dot(velocity, Vector2.Normalize(toQuarterback))
                : 0f;
            // Off the line, only a man running at the quarterback is already rushing. A cover defender trailing a
            // shallow route also closes on the quarterback, but across the field.
            tier[column] = threat.X <= DefiniteRusherDepthMeters ? LineRusherTier
                : closing > 1.5f && closing >= DefiniteRushHeadingCosine * velocity.Length() ? DepthRusherTier
                : PossibleRusherTier;
        }

        Span<bool> rowFree = stackalloc bool[OffenseSlotCount];
        rowFree[..rowCount].Fill(true);
        Span<int> stageRows = stackalloc int[OffenseSlotCount];
        Span<int> stageThreats = stackalloc int[OpponentCount];
        Span<float> matrix = stackalloc float[OffenseSlotCount * (OpponentCount + OffenseSlotCount)];
        Span<int> match = stackalloc int[OffenseSlotCount];
        for (int stage = LineRusherTier; stage <= PossibleRusherTier; stage++)
        {
            bool countingRushers = stage != PossibleRusherTier;
            int stageRowCount = 0;
            for (int row = 0; row < rowCount; row++)
            {
                if (rowFree[row])
                {
                    stageRows[stageRowCount++] = row;
                }
            }

            int stageThreatCount = 0;
            for (int column = 0; column < threatCount; column++)
            {
                if (tier[column] == stage)
                {
                    stageThreats[stageThreatCount++] = column;
                }
            }

            if (stageRowCount == 0 || stageThreatCount == 0)
            {
                continue;
            }

            // Columns are the stage's threats followed by one "unassigned" column per protector. Every reachable
            // definite rusher is worth a protector; a possible rusher only when he is close enough to matter.
            float priority = countingRushers ? DefiniteRusherPriority : 0f;
            int columns = stageThreatCount + stageRowCount;
            for (int stageRow = 0; stageRow < stageRowCount; stageRow++)
            {
                int row = stageRows[stageRow];
                for (int column = 0; column < columns; column++)
                {
                    if (column >= stageThreatCount)
                    {
                        matrix[stageRow * columns + column] = UnassignedProtectorCost;
                        continue;
                    }

                    int threat = threats[stageThreats[column]];
                    float cost;
                    if (row < lineRows)
                    {
                        cost = costs[rows[row] * OpponentCount + threat];
                        // Big on big: when a lineman and a tight end can reach the same down rusher about equally,
                        // the lineman takes him, so a near tie cannot flip the plan from one tick to the next.
                        if (countingRushers && !IsLineman(offense, rows[row]))
                        {
                            cost += BigOnBigPremium;
                        }
                    }
                    else
                    {
                        float reach = Vector2.Distance(back, opponentPositions[threat]);
                        cost = reach <= BackPickupReachMeters
                            ? reach + 0.30f * Vector2.Distance(quarterback, opponentPositions[threat]) + BackPickupPremium
                            : float.PositiveInfinity;
                    }

                    matrix[stageRow * columns + column] = float.IsFinite(cost)
                        ? MathF.Min(cost, UnassignedProtectorCost) - priority
                        : 2f * UnassignedProtectorCost;
                }
            }

            MinimumCostMatching(matrix, stageRowCount, columns, match);
            for (int stageRow = 0; stageRow < stageRowCount; stageRow++)
            {
                int column = match[stageRow];
                if (column < 0 || column >= stageThreatCount ||
                    matrix[stageRow * columns + column] >= UnassignedProtectorCost)
                {
                    continue;
                }

                int row = stageRows[stageRow];
                int slot = rows[row];
                int defender = threats[stageThreats[column]];
                rowFree[row] = false;
                targets[slot] = opponents[defender];
                claimed[defender] = true;
                if (!reasons.IsEmpty)
                {
                    reasons[slot] = row < lineRows ? DecisionReason.PassSetAnchor : DecisionReason.BlitzPickup;
                }
            }
        }
    }

    private static bool IsLineman(PlayDefinition offense, int slot)
    {
        foreach (PlaySlot slotDef in offense.Slots)
        {
            if (slotDef.Slot == slot)
            {
                return slotDef.Role is PositionRole.Center or PositionRole.Guard or PositionRole.Tackle;
            }
        }

        return false;
    }

    private static bool IsEngagedDefender(MatchSnapshot previous, int defenderId)
    {
        if (previous.Contact is { } contact)
        {
            foreach (EngagementSnapshot engagement in contact.Engagements)
            {
                if (engagement.Defender.Value == defenderId)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsEngagedBlocker(MatchSnapshot previous, int slot)
    {
        if (previous.Contact is { } contact)
        {
            foreach (EngagementSnapshot engagement in contact.Engagements)
            {
                if (engagement.Blocker.Value == slot + 1)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Hungarian minimum-cost assignment of every row to a distinct column (rows &lt;= columns). Iteration order is
    /// fixed, so equal-cost ties always resolve to the same lower row and column indices.
    /// </summary>
    private static void MinimumCostMatching(ReadOnlySpan<float> cost, int rows, int columns, Span<int> rowMatch)
    {
        const int MaximumColumns = OpponentCount + OffenseSlotCount + 1;
        Span<float> u = stackalloc float[OffenseSlotCount + 1];
        Span<float> v = stackalloc float[MaximumColumns];
        Span<int> columnRow = stackalloc int[MaximumColumns];
        Span<int> way = stackalloc int[MaximumColumns];
        Span<float> minimum = stackalloc float[MaximumColumns];
        Span<bool> used = stackalloc bool[MaximumColumns];
        u.Clear();
        v.Clear();
        columnRow.Clear();
        way.Clear();
        for (int row = 1; row <= rows; row++)
        {
            columnRow[0] = row;
            int column0 = 0;
            minimum[..(columns + 1)].Fill(float.PositiveInfinity);
            used[..(columns + 1)].Clear();
            do
            {
                used[column0] = true;
                int row0 = columnRow[column0];
                float delta = float.PositiveInfinity;
                int column1 = 0;
                for (int column = 1; column <= columns; column++)
                {
                    if (used[column])
                    {
                        continue;
                    }

                    float reduced = cost[(row0 - 1) * columns + column - 1] - u[row0] - v[column];
                    if (reduced < minimum[column])
                    {
                        minimum[column] = reduced;
                        way[column] = column0;
                    }

                    if (minimum[column] < delta)
                    {
                        delta = minimum[column];
                        column1 = column;
                    }
                }

                for (int column = 0; column <= columns; column++)
                {
                    if (used[column])
                    {
                        u[columnRow[column]] += delta;
                        v[column] -= delta;
                    }
                    else
                    {
                        minimum[column] -= delta;
                    }
                }

                column0 = column1;
            }
            while (columnRow[column0] != 0);

            do
            {
                int column1 = way[column0];
                columnRow[column0] = columnRow[column1];
                column0 = column1;
            }
            while (column0 != 0);
        }

        rowMatch[..rows].Fill(-1);
        for (int column = 1; column <= columns; column++)
        {
            if (columnRow[column] > 0)
            {
                rowMatch[columnRow[column] - 1] = column - 1;
            }
        }
    }

    /// <summary>
    /// A rusher claimed by a lineman has beaten that block when nobody is engaged with him, he is past the line,
    /// closing on the quarterback, and nearer the quarterback than his assigned blocker.
    /// </summary>
    private static bool HasBeatenProtector(MatchSnapshot previous, ReadOnlySpan<int> targets, int defenderId,
        Vector2 opponent, float quarterbackDistance, Vector2 quarterback, float closing)
    {
        if (opponent.X > -0.5f || closing < 1.5f)
        {
            return false;
        }

        if (previous.Contact is { } contact)
        {
            foreach (EngagementSnapshot engagement in contact.Engagements)
            {
                if (engagement.Defender.Value == defenderId)
                {
                    return false;
                }
            }
        }

        for (int slot = 1; slot < OffenseSlotCount; slot++)
        {
            if (targets[slot] == defenderId &&
                Vector2.Distance(Planar(RequirePlayer(previous, slot + 1)), quarterback) < quarterbackDistance + 0.5f)
            {
                return false;
            }
        }

        return true;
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
        PlayerSnapshot quarterback = RequirePlayer(previous, 1);
        Vector2 qbPos = Planar(quarterback);
        Vector2 carrierPos = Planar(Carrier(previous));
        Vector2 runLane = RunLane(offense);
        bool handoffRun = OffenseCoordination.HandoffSlot(offense) > 0;
        bool hasLead = HasLeadBack(offense);
        bool isOutsideRun = offense.Kind == PlayKind.Run && !hasLead && MathF.Abs(runLane.Y) > 2.5f;
        bool isQbDraw = OffenseCoordination.IsQuarterbackDraw(offense, runLane);
        bool pull = IsPullGuard(slotDef, runLane, hasLead);
        bool lead = slotDef.Role == PositionRole.Fullback && hasLead;

        PlayerSnapshot? defender = targetId > 0 ? FindPlayer(previous, targetId) : null;
        ScreenContext screen = ResolveScreen(offense, previous, quarterback);
        if (screen.Active)
        {
            if (IsScreenStagingLineman(screen, slotDef, kind, previous, tick))
            {
                // Stage laterally toward the screen alley behind the line of scrimmage so the OL stays within
                // pro ineligible-downfield tolerance until the pass is released.
                aimPoint = ScreenStagePoint(screen, slotDef);
                reason = DecisionReason.RunPullLead;
                MoveIntent stageMove = Seek(position, aimPoint);
                return new PlayIntent(stageMove with { Sprint = false, KeepFacing = false }, default);
            }

            if (IsPreReleaseSkillScreenBlocker(screen, slotDef, kind))
            {
                if (defender is null)
                {
                    aimPoint = ScreenStagePoint(screen, slotDef);
                    reason = DecisionReason.RunPullLead;
                    MoveIntent stageMove = Seek(position, aimPoint);
                    return new PlayIntent(stageMove with { Sprint = false, KeepFacing = false }, default);
                }

                Vector2 preOpponent = Planar(defender);
                aimPoint = new Vector2(MathF.Min(preOpponent.X - 0.45f, 0.50f),
                    preOpponent.Y - screen.Side * 0.35f);
                reason = DecisionReason.RunPullLead;
                MoveIntent preMove = Seek(position, aimPoint);
                ContactIntent preContact = Vector2.DistanceSquared(position, preOpponent) <= BlockContactMeters * BlockContactMeters
                    ? ContactIntent.Block(defender.PlayerId, RunDriveEffort)
                    : default;
                return new PlayIntent(preMove with { Sprint = false, KeepFacing = false }, preContact);
            }

            if (IsScreenLeadBlocker(screen, slotDef, kind))
            {
                float laneY = Math.Clamp(ScreenLeadLaneY(screen, slotDef), -ScreenLeadSideClampMeters, ScreenLeadSideClampMeters);
                if (defender is null)
                {
                    aimPoint = new Vector2(MathF.Max(screen.TargetPosition.X + 4.5f, 2.5f), laneY);
                    reason = DecisionReason.RunPullLead;
                    MoveIntent climb = Seek(position, aimPoint);
                    return new PlayIntent(climb with { KeepFacing = false }, default);
                }

                Vector2 leadOpponent = Planar(defender);
                Vector2 leadOppVel = new(defender.VelocityMetersPerSecond.X, defender.VelocityMetersPerSecond.Y);
                Vector2 intercept = leadOpponent + leadOppVel * 0.14f;
                Vector2 fromCarrier = intercept - screen.TargetPosition;
                Vector2 shieldDir = fromCarrier.LengthSquared() > 0.01f
                    ? -Vector2.Normalize(fromCarrier)
                    : -Vector2.UnitX;
                aimPoint = intercept + shieldDir * 0.45f;
                reason = DecisionReason.RunPullLead;
                MoveIntent leadMove = Seek(position, aimPoint);
                ContactIntent leadContact = Vector2.DistanceSquared(position, leadOpponent) <= BlockContactMeters * BlockContactMeters
                    ? ContactIntent.Block(defender.PlayerId, RunDriveEffort)
                    : default;
                return new PlayIntent(leadMove with { KeepFacing = false }, leadContact);
            }
        }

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
        bool draw = offense.Concept == PlayConcept.Draw;
        if (!isPassBlock && (isQbDraw && tick < DrawPassSetTicks || draw && tick < BallExchange.DrawSellTicks) &&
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
                // RB steps into the blitzer's path to the quarterback rather than chasing where he is now.
                float pathDepth = Math.Clamp(Vector2.Distance(position, opponent) * 0.6f, 0.55f,
                    MathF.Max(0.55f, Vector2.Distance(qbPos, opponent) - 1.2f));
                desiredPoint = opponent + oppVel * 0.14f + leverageDir * pathDepth;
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

    private readonly record struct ScreenContext(
        bool Active,
        int TargetSlot,
        float Side,
        Vector2 TargetPosition,
        float AlleyY,
        bool BallPreparing,
        bool BallReleased,
        bool LeadPhaseActive);

    private static ScreenContext ResolveScreen(
        PlayDefinition offense, MatchSnapshot previous, PlayerSnapshot quarterback)
    {
        if (!OffenseCoordination.TryGetDesignedScreenTarget(offense, out int targetSlot, out float side))
        {
            return default;
        }

        var targetId = new PlayerId(targetSlot + 1);
        PlayerSnapshot? targetPlayer = FindPlayer(previous, targetId.Value);
        if (targetPlayer is null)
        {
            return default;
        }

        Vector2 targetPos = Planar(targetPlayer);
        BallPhase phase = previous.Passing?.Ball.Phase ?? BallPhase.Possessed;
        PlayerId? owner = previous.Passing?.Ball.Owner;
        bool ballPreparing = phase == BallPhase.Preparing && owner == quarterback.PlayerId;
        bool ballReleased = phase is BallPhase.InFlight or BallPhase.Loose or BallPhase.Grounded ||
            (owner is { } holder && holder != quarterback.PlayerId);
        bool leadPhaseActive = (phase == BallPhase.InFlight &&
            (previous.Passing?.Diagnostics.Target is null || previous.Passing.Diagnostics.Target == targetId)) ||
            owner == targetId;
        float alleyY = targetPos.Y * side > 1.5f ? targetPos.Y : side * 5.2f;
        return new ScreenContext(true, targetSlot, side, targetPos, alleyY, ballPreparing, ballReleased, leadPhaseActive);
    }

    private static bool IsScreenLeadLineman(PlaySlot slotDef, float screenSide) =>
        slotDef.Role == PositionRole.Center ||
        (slotDef.Role is PositionRole.Guard or PositionRole.Tackle && slotDef.AlignmentMeters.Y * screenSide > 0f);

    private static bool IsScreenStagingLineman(
        in ScreenContext screen, PlaySlot slotDef, AssignmentKind kind, MatchSnapshot previous, long tick)
    {
        if (!screen.Active || screen.BallReleased || kind != AssignmentKind.PassProtect ||
            !IsScreenLeadLineman(slotDef, screen.Side))
        {
            return false;
        }

        if (screen.BallPreparing)
        {
            return true;
        }

        if (slotDef.Role == PositionRole.Tackle)
        {
            return tick >= ScreenTackleSellTicks;
        }

        if (tick < ScreenInteriorFreeReleaseTicks || IsEngagedBlocker(previous, slotDef.Slot))
        {
            return false;
        }

        Vector2 pos = Planar(RequirePlayer(previous, slotDef.Slot + 1));
        PlayerSnapshot quarterback = RequirePlayer(previous, 1);
        foreach (PlayerSnapshot defender in previous.Players)
        {
            if (defender.TeamId == quarterback.TeamId)
            {
                continue;
            }

            Vector2 opp = Planar(defender);
            if (opp.X <= 2.5f && MathF.Abs(opp.Y - pos.Y) <= 1.35f && Vector2.Distance(pos, opp) <= 3.0f)
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsPreReleaseSkillScreenBlocker(
        in ScreenContext screen, PlaySlot slotDef, AssignmentKind kind) =>
        screen.Active && !screen.BallReleased && kind == AssignmentKind.RunBlock && slotDef.Eligible;

    private static bool IsScreenLeadBlocker(in ScreenContext screen, PlaySlot slotDef, AssignmentKind kind) =>
        screen.Active && screen.LeadPhaseActive &&
        ((kind == AssignmentKind.RunBlock && slotDef.Eligible) ||
         (kind == AssignmentKind.PassProtect && IsScreenLeadLineman(slotDef, screen.Side)));

    private static Vector2 ScreenStagePoint(in ScreenContext screen, PlaySlot slotDef) => slotDef.Role switch
    {
        PositionRole.Tackle => new Vector2(-0.55f, screen.Side * 5.8f),
        PositionRole.Guard => new Vector2(-0.85f, screen.Side * 4.2f),
        PositionRole.Center => new Vector2(-1.10f, screen.Side * 2.5f),
        _ => new Vector2(-0.25f, screen.Side * MathF.Max(MathF.Abs(slotDef.AlignmentMeters.Y) + 0.8f, 5.8f))
    };

    private static float ScreenLeadLaneY(in ScreenContext screen, PlaySlot slotDef) => slotDef.Role switch
    {
        PositionRole.Tackle => screen.AlleyY + screen.Side * 0.7f,
        PositionRole.Guard => screen.AlleyY - screen.Side * 0.5f,
        PositionRole.Center => screen.AlleyY - screen.Side * 1.8f,
        _ => screen.AlleyY + screen.Side * 1.8f
    };
}
