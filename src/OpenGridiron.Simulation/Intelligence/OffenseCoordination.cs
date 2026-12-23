// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;
using OpenGridiron.Simulation.Strategy;

namespace OpenGridiron.Simulation.Intelligence;

/// <summary>
/// Coordinated offensive decision-making for 11v11 play execution: quarterback progressions, throwing window
/// evaluation, pocket climb/slide, pressure response, committed scrambles, RB handoffs, and ball-carrier vision.
/// Strictly bounded to committed snapshot geometry and the offensive play definition (never reads defensive
/// assignments or coverage shell metadata).
/// </summary>
internal static class OffenseCoordination
{
    private const float SidelineAvoidanceMeters = 22.2f;
    private const int DrawSellTicks = 14;
    private const double PlayFakeReadMaxHeadingRadians = Math.PI / 3;
    private const float PlayFakeResetThrottle = 0.05f;
    private const float BasePressureAlertMeters = 2.85f;
    private const float HeavyPressureMeters = 1.75f;
    private const float FreeRusherScanMeters = 9f;
    private const float FreeRusherClosingSpeed = 2f;
    private const float FreeRusherLaneMeters = 1.1f;
    private const float FreeRusherBaseMeters = 0.5f;
    private const float FreeRusherAwarenessMeters = 2.75f;
    // The recognition distances above hold for a free rusher closing at this speed; a faster one is seen earlier,
    // so the warning is the same time before he arrives.
    private const float FreeRusherReferenceSpeed = 6.8f;
    private const float CriticalSackTrapMeters = 1.50f;
    private const float ThrowingLaneHalfWidthMeters = 1.35f;
    // Boot read and keep timing are measured from the end of the play-action sell, so a longer mesh delays the
    // roll's read by the same amount instead of shortening it.
    private const int BootlegReadAfterSellTicks = 42;
    private const int BootlegKeepAfterSellTicks = 102;
    private const int RunPassOptionReadTick = 18;
    private const float RunPassOptionThrowThreshold = 1.10f;
    private const float RunPassOptionGiveThreshold = 0.90f;
    private const float RunPassOptionKeepFallbackMeters = 2.4f;
    private const float ScreenReadKey = -1000f;
    private const float BackfieldOutletReadKey = 1000f;
    private const float ScrambleThrowMinWindowScore = 2.45f;
    private const float ScrambleThrowMinSeparationMeters = 2.60f;
    private const float ScrambleThrowMinPressureDistanceMeters = 2.40f;

    /// <summary>Resolves the authored non-QB carrier for a designed handoff.</summary>
    internal static int HandoffSlot(PlayDefinition offense)
    {
        if (offense.Kind != PlayKind.Run)
        {
            return -1;
        }

        for (int assignmentIndex = 0; assignmentIndex < offense.Assignments.Count; assignmentIndex++)
        {
            PlayAssignment assignment = offense.Assignments[assignmentIndex];
            if (assignment.Kind == AssignmentKind.Carry && assignment.Slot > 0)
            {
                return assignment.Slot;
            }
        }

        return -1;
    }

    // Schema v1 uses a single non-quarterback Carry assignment to identify the exchange recipient.
    internal static void ValidateHandoffRecipient(PlayDefinition offense)
    {
        int slot = HandoffSlot(offense);
        if (slot < 1)
        {
            if (offense.Concept == PlayConcept.RunPassOption)
            {
                throw new ArgumentException("A run-pass option needs a handoff recipient.");
            }

            return;
        }

        if (FindSlot(offense, slot) is not { Eligible: true } player || !PlayMotion.IsMovableRole(player.Role) ||
            offense.Assignments.Any(a => a.Kind == AssignmentKind.Carry && a.Slot > 0 && a.Slot != slot))
        {
            throw new ArgumentException("A designed handoff needs exactly one eligible back, receiver or tight end.");
        }
    }

    /// <summary>
    /// True when the play is a quarterback kneel: a designed run that gives the ball to the quarterback behind
    /// the line so he can immediately give himself up. The structural marker is shared with play classification
    /// so authored victory-formation data, not a hardcoded play id, decides the behavior.
    /// </summary>
    internal static bool IsKneelPlay(PlayDefinition offense) =>
        offense.Kind == PlayKind.Run &&
        offense.Assignments.Any(static assignment =>
            assignment.Slot == 0 && assignment.Kind == AssignmentKind.Carry && assignment.DepthMeters < 0f);

    internal static bool IsQuarterbackDraw(PlayDefinition offense, Vector2 lane) =>
        offense.Kind == PlayKind.Run && offense.Shotgun && MathF.Abs(lane.Y) <= 2.5f &&
        HandoffSlot(offense) < 0;

    /// <summary>
    /// Full 11v11 quarterback decision engine: handles RB handoffs, QB draw/sweep, dropback rhythm, sequential
    /// read progressions, throwing-window and lane evaluation, pass-style selection, pocket climb/slide,
    /// checkdowns, and committed scramble escapes. Produces structured <see cref="PlayerDecisionDiagnostic"/>.
    /// </summary>
    internal static PlayIntent PlanQuarterbackPlay(
        PlayDefinition offense,
        MatchSnapshot previous,
        int tick,
        ulong seed,
        PlayerIntelligenceProfile qbProfile,
        PlayerPhysicalProperties[] physicals,
        int[] routeCursors,
        bool scrambleCommitted,
        out DecisionTrace decision,
        out PlayerDecisionDiagnostic diagnostic,
        out bool nextScrambleCommitted,
        bool fullField = false,
        CatchAttributes[]? catches = null,
        bool crossedLineOfScrimmage = false)
    {
        nextScrambleCommitted = scrambleCommitted;
        PlayerSnapshot qb = RequirePlayer(previous, 1);
        Vector2 qbPos = Planar(qb);
        Vector2 qbVel = PlanarVel(qb);

        // Authored play-action, bootleg and run-pass option concepts layer on the base run/pass kind.
        // Each concept reads only committed geometry and the offensive play definition.
        if (offense.Kind == PlayKind.Run && offense.Concept == PlayConcept.RunPassOption)
        {
            PlayIntent runPassOption = PlanRunPassOption(
                offense, previous, qb, tick, seed, qbProfile, physicals, routeCursors,
                scrambleCommitted || crossedLineOfScrimmage,
                out decision, out diagnostic);
            nextScrambleCommitted = scrambleCommitted || crossedLineOfScrimmage || decision == DecisionTrace.Carry;
            return runPassOption;
        }

        if (offense.Kind == PlayKind.Pass && offense.Concept == PlayConcept.Bootleg)
        {
            PlayIntent bootleg = PlanBootleg(
                offense, previous, qb, tick, qbProfile, physicals, routeCursors,
                scrambleCommitted || crossedLineOfScrimmage,
                out decision, out diagnostic);
            nextScrambleCommitted = scrambleCommitted || crossedLineOfScrimmage || decision == DecisionTrace.Carry;
            return bootleg;
        }

        if (offense.Kind == PlayKind.Pass && offense.Concept == PlayConcept.PlayAction &&
            !crossedLineOfScrimmage && tick < PlayActionSellTicks(offense))
        {
            decision = DecisionTrace.Read;
            diagnostic = new PlayerDecisionDiagnostic(
                qb.PlayerId, DecisionReason.PlayActionFake, null, qbPos);
            return new PlayIntent(QuarterbackExchangeMove(offense, qbPos), default, default);
        }

        // 1. Designed Run Plays: QB Kneel, RB Handoff, QB Draw or QB Sweep
        if (offense.Kind == PlayKind.Run)
        {
            if (IsKneelPlay(offense))
            {
                // The snap is already secured; the quarterback takes no forward step and gives himself up
                // where he received it. The authority ends the down once he is on the ground.
                decision = DecisionTrace.Carry;
                diagnostic = new PlayerDecisionDiagnostic(qb.PlayerId, DecisionReason.None, null, qbPos);
                return new PlayIntent(default, default, default);
            }

            int handoffSlot = HandoffSlot(offense);
            if (handoffSlot > 0)
            {
                return PlanHandoff(offense, previous, qb, handoffSlot, tick, out decision, out diagnostic);
            }

            return PlanDesignedQuarterbackRun(offense, previous, qb, tick, qbProfile, out decision, out diagnostic);
        }

        // 2. Analyze live pocket pressure (interior vs left edge vs right edge)
        AnalyzePocketPressure(previous, qb, out PlayerSnapshot? nearestRusher, out float pressureDist,
            out float effectivePressure, out float leftEdgeThreat, out float rightEdgeThreat,
            out float interiorThreat, out bool trapped);

        // 3. Committed Scramble continuation (or once QB has crossed past -2.5m running forward, or already crossed
        //    the line of scrimmage). The escape commitment is not a line crossing: while still behind the line he
        //    only pulls up to throw on the run if a clearly open window qualifies and he has room before the rush
        //    and the line; otherwise he keeps running (D-058c).
        bool scrambling = crossedLineOfScrimmage || scrambleCommitted || (qbPos.X >= -2.5f && qbVel.X > 1.5f);
        MoveIntent scrambleMove = default;
        PlayerDecisionDiagnostic scrambleDiagnostic = default;
        if (scrambling)
        {
            nextScrambleCommitted = true;
            Vector2 scrambleTarget = qbPos.X < 0f &&
                TryFindEscapeLane(previous, qbPos, out Vector2 laneTarget, out _)
                ? laneTarget
                : new Vector2(qbPos.X + 8f, qbPos.Y);
            scrambleMove = PlanBallCarrier(
                offense, previous, qb, scrambleTarget, qbProfile,
                out DecisionReason carryReason, out Vector2 carryAim);
            scrambleDiagnostic = new PlayerDecisionDiagnostic(
                qb.PlayerId, carryReason, null, carryAim, 1f, pressureDist, 0f);
            bool projectedPastLine = qbPos.X + MathF.Max(0f, qbVel.X) * 0.25f >
                ForwardPassEligibility.LineOfScrimmageCrossingEpsilonMeters;
            bool committedToCrossLine = qbPos.X >= -2.5f && qbVel.X >= 3.5f;
            if (crossedLineOfScrimmage ||
                qbPos.X > ForwardPassEligibility.LineOfScrimmageCrossingEpsilonMeters ||
                projectedPastLine ||
                committedToCrossLine ||
                pressureDist < ScrambleThrowMinPressureDistanceMeters)
            {
                decision = DecisionTrace.Scramble;
                diagnostic = scrambleDiagnostic;
                return new PlayIntent(scrambleMove, default, default);
            }
        }

        // 4. Concept-aware dropback depth and rhythm timing
        ComputeConceptTiming(offense, qbProfile, out int dropTicks, out float dropDepth, out int firstReadTick);
        if (fullField)
        {
            firstReadTick += 8;
        }
        // A rusher coming clean is a hot read: an aware quarterback sees him early and gets the ball out before he
        // arrives. Recognition distance grows with awareness, so a slow read still ends in a sack.
        float freeRusherSeconds = FreeRusherArrivalSeconds(previous, qb);
        float hotAwareness = fullField ? ScrimmageCalibration.HotReadAwarenessMeters : FreeRusherAwarenessMeters;
        bool hotRusher = freeRusherSeconds <
            (FreeRusherBaseMeters + hotAwareness * qbProfile.Awareness) / FreeRusherReferenceSpeed;
        bool urgentPressure = effectivePressure < HeavyPressureMeters ||
            (pressureDist < BasePressureAlertMeters && interiorThreat > 0.65f) || hotRusher;

        MoveIntent drop = DropbackMove(offense, qbPos, tick, dropTicks, dropDepth);
        if (!scrambling && drop != default && (!urgentPressure || !offense.Shotgun &&
            tick <= 16 && nearestRusher is not null && nearestRusher.PositionMeters.X >= 0.25f))
        {
            decision = DecisionTrace.Dropback;
            diagnostic = new PlayerDecisionDiagnostic(
                qb.PlayerId, DecisionReason.DropbackTiming, null, new Vector2(-dropDepth, qbPos.Y),
                0f, pressureDist, 0f);
            return new PlayIntent(drop, default, default);
        }

        if (!scrambling && offense.Concept == PlayConcept.PlayAction && NeedsPlayFakeReset(qb))
        {
            return PlanPlayFakeReset(qb, out decision, out diagnostic);
        }

        // Compute pocket presence step (climb up vs slide away from interior/edge pressure)
        MoveIntent pocketMove = PocketPresence(
            qbPos, nearestRusher, leftEdgeThreat, rightEdgeThreat, interiorThreat,
            out DecisionReason pocketReason, out Vector2 pocketAim);

        if (!scrambling && tick < firstReadTick && (!urgentPressure || tick < 38))
        {
            decision = DecisionTrace.Read;
            diagnostic = new PlayerDecisionDiagnostic(
                qb.PlayerId, pocketReason, null, pocketAim, 0f, pressureDist, 0f);
            return new PlayIntent(pocketMove, default, default);
        }

        // 5. Sequential progression read: evaluate primary routes in concept progression order
        //    Number of reads unlocked scales smoothly with elapsed ticks after firstReadTick, up to every primary.
        Span<int> progressionSlots = stackalloc int[5];
        int primaryCount = BuildProgressionOrder(offense, seed, progressionSlots);
        int readCap = Math.Max(1, primaryCount);
        int progressionDwell = Math.Clamp((int)MathF.Round(24f - 10f * qbProfile.ReactionSpeed), 12, 24);
        int elapsedReadTicks = Math.Max(0, tick - firstReadTick);
        int unlockedReads = urgentPressure || scrambling
            ? readCap
            : Math.Clamp(1 + elapsedReadTicks / progressionDwell, 1, readCap);

        // Post-snap safety read: with no deep safety the ball must come out now, so every
        // read is live at once; otherwise the shell shows where the coverage is thin.
        SafetyRead safeties = ReadSafeties(previous, qb);
        if (safeties == SafetyRead.Zero)
        {
            unlockedReads = readCap;
        }

        int evaluateCount = Math.Min(primaryCount, unlockedReads);
        float meanQuality = MeanReceiverQuality(catches, progressionSlots[..primaryCount]);

        float riskAdjust = (qbProfile.RiskTolerance - 0.5f) * 0.55f;
        float lateRelax = Math.Clamp((elapsedReadTicks - 24) / 48f, 0f, 0.55f);
        bool throwUrgentPressure = !scrambling && urgentPressure;
        float minWindowScore = scrambling
            ? ScrambleThrowMinWindowScore - riskAdjust
            : throwUrgentPressure
                ? 0.68f - riskAdjust
                : MathF.Max(0.78f, 1.48f - riskAdjust - lateRelax);

        PlayerSnapshot? bestTarget = null;
        PlayAssignment? bestAssignment = null;
        int bestReadNumber = 0;
        float bestScore = float.NegativeInfinity;
        float bestRank = float.NegativeInfinity;
        float bestSeparation = 0f;
        PassStyle bestStyle = PassStyle.Touch;
        DecisionReason bestReason = DecisionReason.ProgressionOpen;

        for (int readIdx = 0; readIdx < evaluateCount; readIdx++)
        {
            int slotIndex = progressionSlots[readIdx];
            PlayAssignment? assignment = FindAssignment(offense, slotIndex);
            PlaySlot? slotDef = FindSlot(offense, slotIndex);
            if (assignment is null || slotDef is null || !slotDef.Eligible)
            {
                continue;
            }

            PlayerSnapshot? receiver = FindPlayer(previous, slotIndex + 1);
            if (receiver is null)
            {
                continue;
            }

            // Skip receivers who haven't cleared the LOS yet on deep routes unless urgent pressure. A designed
            // screen (authored screen concept with a behind-the-line flat) is in its window once the receiver
            // reaches its own route depth, within the route arrival radius (D-058g).
            Vector2 recPos = Planar(receiver);
            float routeDepth = assignment.DepthMeters > 0.5f ? assignment.DepthMeters : 8f;
            float minReleaseX = MathF.Min(routeDepth * 0.38f, 4.5f);
            float designedCatchX = DesignedCatchX(slotDef, assignment);
            if (IsDesignedScreenTarget(offense, slotDef, assignment))
            {
                minReleaseX = designedCatchX - ReceiverRoutes.ArrivalRadiusMeters;
            }
            if (!throwUrgentPressure && tick < firstReadTick + 28)
            {
                PredicateMargins.ObserveScaled(MarginSite.OffenseWindowRouteRelease, qb.PlayerId.Value,
                    recPos.X, minReleaseX, routeDepth);
            }
            if (!throwUrgentPressure && recPos.X < minReleaseX && tick < firstReadTick + 28)
            {
                continue;
            }

            // Evaluate throwing window (projected separation + closing speed + lane clearance + anticipation)
            float score = EvaluateThrowingWindow(
                previous, qb, receiver, slotDef, assignment, physicals[slotIndex], routeCursors[slotIndex],
                qbProfile, readIdx, throwUrgentPressure, out float separation, out PassStyle style, out bool anticipation);

            // The window decides whether a throw is safe; the coverage read and the trust in a receiver only decide
            // which open receiver to choose, so neither ever puts a ball into a window the quarterback would refuse.
            float rank = score + qbProfile.Awareness * ShellReadBonus(safeties, assignment, slotDef) +
                ReceiverTrust(catches, slotIndex, meanQuality);
            if (PredicateMargins.Observer is not null && float.IsFinite(score))
            {
                PredicateMargins.Observe(MarginSite.OffenseWindowScore, qb.PlayerId.Value, score, minWindowScore);
                if (score >= minWindowScore)
                {
                    if (float.IsFinite(bestRank))
                    {
                        double rankScale = Math.Max(Math.Max(Math.Abs(rank), Math.Abs(bestRank)), 1.0);
                        PredicateMargins.ObserveScaled(MarginSite.OffenseWindowRank, qb.PlayerId.Value,
                            rank, bestRank, rankScale);
                    }

                    if (scrambling)
                    {
                        PredicateMargins.Observe(MarginSite.OffenseScrambleThrowSeparation, qb.PlayerId.Value,
                            separation, ScrambleThrowMinSeparationMeters);
                    }
                }
            }
            if (rank > bestRank && score >= minWindowScore &&
                (!scrambling || separation >= ScrambleThrowMinSeparationMeters))
            {
                bestReadNumber = readIdx + 1;
                bestRank = rank;
                bestScore = score;
                bestTarget = receiver;
                bestAssignment = assignment;
                bestSeparation = separation;
                bestStyle = style;
                bestReason = throwUrgentPressure
                    ? DecisionReason.PressureHotRead
                    : anticipation
                        ? DecisionReason.AnticipationWindow
                        : DecisionReason.ProgressionOpen;
            }
        }

        if (bestTarget is not null && bestAssignment is not null)
        {
            DiagnosticRead.Observer?.Invoke(new DiagnosticRead(tick, bestTarget.PlayerId, bestReadNumber));
            decision = DecisionTrace.Throw;
            diagnostic = new PlayerDecisionDiagnostic(
                qb.PlayerId, bestReason, bestTarget.PlayerId, Planar(bestTarget),
                bestScore, pressureDist, bestSeparation);
            // Set feet when throwing from a clean pocket so release accuracy reflects planted mechanics
            MoveIntent releaseMove = scrambling ? scrambleMove : urgentPressure ? pocketMove : default;
            return new PlayIntent(
                releaseMove, default,
                new BallIntent(BallActionKind.Pass, bestTarget.PlayerId, bestStyle));
        }

        if (scrambling)
        {
            decision = DecisionTrace.Scramble;
            diagnostic = scrambleDiagnostic;
            return new PlayIntent(scrambleMove, default, default);
        }

        // 6. Checkdown evaluation (after progressing through primary reads OR under urgent pressure)
        bool checkdownReady = urgentPressure || elapsedReadTicks >= progressionDwell * Math.Max(2, primaryCount - 1);
        if (checkdownReady)
        {
            PlayerSnapshot? checkDown = FindBestCheckdown(
                offense, previous, qb, urgentPressure, out float checkSep, out float checkScore);
            if (checkDown is not null)
            {
                decision = DecisionTrace.CheckDown;
                diagnostic = new PlayerDecisionDiagnostic(
                    qb.PlayerId, DecisionReason.CheckDownSafe, checkDown.PlayerId, Planar(checkDown),
                    checkScore, pressureDist, checkSep);
                PassStyle checkStyle = urgentPressure ? PassStyle.Bullet : PassStyle.Touch;
                MoveIntent checkMove = urgentPressure ? pocketMove : default;
                return new PlayIntent(
                    checkMove, default,
                    new BallIntent(BallActionKind.Pass, checkDown.PlayerId, checkStyle));
            }
        }

        // 7. Escape / Scramble evaluation under heavy pressure or late progression
        bool wantsEscape = (effectivePressure < 2.35f && tick >= 72 && !trapped) ||
            (tick >= 165 && !trapped);
        if (wantsEscape && TryFindEscapeLane(previous, qbPos, out Vector2 escapeTarget, out float escapeClearance))
        {
            // Mobile / lower-pocket-patience QBs commit to scramble when lane is open; trapped QBs cannot teleport
            float escapeThreshold = effectivePressure < HeavyPressureMeters ? 1.65f : 2.35f;
            if (escapeClearance >= escapeThreshold)
            {
                nextScrambleCommitted = true;
                decision = DecisionTrace.Scramble;
                Vector2 dir = Vector2.Normalize(escapeTarget - qbPos);
                diagnostic = new PlayerDecisionDiagnostic(
                    qb.PlayerId, DecisionReason.ScrambleLaneOpen, null, escapeTarget,
                    escapeClearance, pressureDist, 0f);
                return new PlayIntent(
                    new MoveIntent(Axis(dir.X), Axis(dir.Y), Sprint: dir.X > 0.25f),
                    default, default);
            }
        }

        // 7b. Emergency hot release under imminent sack pressure when no clean primary/checkdown opened:
        // get the ball out to the shallowest reachable eligible receiver rather than standing frozen for a sack.
        if (urgentPressure && tick >= 66 && pressureDist < HeavyPressureMeters + 0.45f)
        {
            PlayerSnapshot? hotTarget = null;
            float bestHotDist = float.MaxValue;
            float bestHotSep = 0f;
            for (int readIdx = 0; readIdx < primaryCount; readIdx++)
            {
                int slotIndex = progressionSlots[readIdx];
                PlayerSnapshot? receiver = FindPlayer(previous, slotIndex + 1);
                if (receiver is null)
                {
                    continue;
                }

                Vector2 recPos = Planar(receiver);
                float range = Vector2.Distance(qbPos, recPos);
                if (range > 18f)
                {
                    continue;
                }

                float sep = NearestOpponentDistance(previous, receiver, recPos);
                if (sep >= 0.75f && range < bestHotDist)
                {
                    hotTarget = receiver;
                    bestHotDist = range;
                    bestHotSep = sep;
                }
            }

            if (hotTarget is not null)
            {
                decision = DecisionTrace.Throw;
                diagnostic = new PlayerDecisionDiagnostic(
                    qb.PlayerId, DecisionReason.PressureHotRead, hotTarget.PlayerId, Planar(hotTarget),
                    bestHotSep, pressureDist, bestHotSep);
                return new PlayIntent(
                    pocketMove, default,
                    new BallIntent(BallActionKind.Pass, hotTarget.PlayerId, PassStyle.Bullet));
            }
        }

        // 8. Hold in pocket and work pocket presence (if trapped, may absorb a sack realistically)
        decision = DecisionTrace.Read;
        DecisionReason holdReason = trapped || pressureDist < CriticalSackTrapMeters
            ? DecisionReason.CoverageTightHold
            : pocketReason;
        diagnostic = new PlayerDecisionDiagnostic(
            qb.PlayerId, holdReason, null, pocketAim, 0f, pressureDist, 0f);
        return new PlayIntent(pocketMove, default, default);
    }

    /// <summary>
    /// Plans ball-carrier running vision for designed runs, RB inside/outside zone, QB scrambles, and WR YAC.
    /// Samples candidate steering angles and chooses the highest-utility lane based on defender leverage,
    /// closing velocity, blocker shields ahead, designed run lane, and field boundaries.
    /// </summary>
    internal static MoveIntent PlanBallCarrier(
        PlayDefinition offense,
        MatchSnapshot previous,
        PlayerSnapshot carrier,
        Vector2 designedTarget,
        PlayerIntelligenceProfile profile,
        out DecisionReason reason,
        out Vector2 bestAim)
    {
        Vector2 pos = Planar(carrier);
        Vector2 toDesigned = designedTarget - pos;
        float designedDist = toDesigned.Length();
        bool beforeLine = pos.X < 1.0f;

        Vector2 baseDir = beforeLine && designedDist > 0.5f
            ? Vector2.Normalize(new Vector2(MathF.Max(0.25f, toDesigned.X), toDesigned.Y))
            : Vector2.UnitX;
        float baseAngle = SimMath.Atan2(baseDir.Y, baseDir.X);

        // Evaluate 7 candidate headings from -60 deg to +60 deg relative to base direction
        ReadOnlySpan<float> offsets = [-1.05f, -0.70f, -0.35f, 0f, 0.35f, 0.70f, 1.05f];
        float bestUtility = float.NegativeInfinity;
        Vector2 bestDir = baseDir;
        int bestIndex = 3;
        float visionWeight = 0.75f + 0.50f * profile.Vision;

        for (int i = 0; i < offsets.Length; i++)
        {
            float angle = baseAngle + offsets[i];
            Vector2 dir = new(SimMath.Cos(angle), SimMath.Sin(angle));
            // Keep ball carriers attacking forward (never retreating backward behind the LOS on sweeps)
            if ((!beforeLine && dir.X < 0.25f) || (beforeLine && dir.X < 0.12f))
            {
                continue;
            }

            Vector2 probeNear = pos + dir * 2.2f;
            Vector2 probeMid = pos + dir * 4.5f;

            // Sideline boundary penalty (never block forward progress toward the end zone)
            if (MathF.Abs(probeNear.Y) > SidelineAvoidanceMeters)
            {
                continue;
            }

            float sidelinePenalty = MathF.Max(0f, MathF.Abs(probeMid.Y) - (SidelineAvoidanceMeters - 2.5f)) * 1.4f;

            // Keep inside runs attacking downhill with burst instead of drifting sideways behind the LOS
            bool isQbDrawCarry = carrier.PlayerId.Value == 1 && offense.Kind == PlayKind.Run &&
                MathF.Abs(designedTarget.Y) <= 2.5f;
            bool isInsideRun = offense.Kind == PlayKind.Run && MathF.Abs(designedTarget.Y) <= 2.5f;
            if (isQbDrawCarry && beforeLine && MathF.Abs(offsets[i]) > 0.40f)
            {
                continue;
            }

            if (isInsideRun && beforeLine && dir.X < 0.35f)
            {
                continue;
            }

            // Forward progress + scheme alignment (QB draw stays disciplined in A-gap; RBs one-cut into open creases)
            float alignmentPenalty = beforeLine ? (isQbDrawCarry ? 1.85f : 0.45f) : 0.42f;
            float utility = dir.X * (isInsideRun && beforeLine ? 3.1f : 2.6f) - MathF.Abs(offsets[i]) * alignmentPenalty - sidelinePenalty;

            // Evaluate defenders and blockers along this lane
            foreach (PlayerSnapshot other in previous.Players)
            {
                if (other.PlayerId == carrier.PlayerId)
                {
                    continue;
                }

                Vector2 oPos = Planar(other);
                Vector2 rel = oPos - pos;
                float dist = rel.Length();
                if (dist > 9.5f || dist < 0.05f)
                {
                    continue;
                }

                float along = Vector2.Dot(rel, dir);
                if (along < -0.5f)
                {
                    continue;
                }

                float lateral = MathF.Abs(rel.X * dir.Y - rel.Y * dir.X);
                if (other.TeamId != carrier.TeamId)
                {
                    // Account for defender velocity converging into this lane
                    Vector2 futureDef = oPos + PlanarVel(other) * 0.35f;
                    Vector2 fRel = futureDef - pos;
                    float fAlong = Vector2.Dot(fRel, dir);
                    float fLat = MathF.Abs(fRel.X * dir.Y - fRel.Y * dir.X);
                    float effectiveLat = MathF.Min(lateral, fLat);
                    float effectiveAlong = MathF.Max(0.4f, MathF.Min(along, fAlong));
                    if (effectiveAlong < 6.5f && effectiveLat < 2.8f)
                    {
                        float threat = (2.8f - effectiveLat) / 2.8f * (6.5f - effectiveAlong) / 6.5f;
                        utility -= threat * 5.2f * visionWeight;
                    }
                }
                else if (beforeLine && along is > 0.6f and < 5.5f && lateral < 1.6f)
                {
                    // Mild bonus for running behind a lead blocker moving upfield
                    Vector2 bVel = PlanarVel(other);
                    if (Vector2.Dot(bVel, dir) > 0.5f)
                    {
                        utility += 0.55f * visionWeight;
                    }
                }
            }

            if (utility > bestUtility)
            {
                bestUtility = utility;
                bestDir = dir;
                bestIndex = i;
            }
        }

        bestAim = pos + bestDir * 5.0f;
        bool isYac = offense.Kind == PlayKind.Pass && carrier.PlayerId.Value != 1;
        reason = isYac
            ? DecisionReason.YacOpenField
            : bestIndex is 0 or 1 or 5 or 6
                ? DecisionReason.RunCutback
                : beforeLine && MathF.Abs(designedTarget.Y) > 3f
                    ? DecisionReason.RunFollowLead
                    : DecisionReason.RunLaneCommit;

        bool sprint = bestDir.X >= 0.35f || (beforeLine && MathF.Abs(designedTarget.Y) > 3f);
        return new MoveIntent(Axis(bestDir.X), Axis(bestDir.Y), Sprint: sprint);
    }

    /// <summary>Plans the designated carrier's approach to the exchange.</summary>
    internal static PlayIntent PlanPreHandoff(
        PlayDefinition offense,
        MatchSnapshot previous,
        PlayerSnapshot back,
        int tick,
        out DecisionReason reason,
        out Vector2 aimPoint)
    {
        PlayerSnapshot qb = RequirePlayer(previous, 1);
        Vector2 backPos = Planar(back);
        Vector2 lane = OffensePolicy.GetRunLane(offense);
        Vector2 qbPos = Planar(qb);
        float side = RunSide(offense, lane);
        bool meshLive = previous.Passing?.Ball.Owner == qb.PlayerId && tick <= ExchangeEnd(offense);
        bool receiverExchange = back.PlayerId.Value != 2;
        Vector2 meshPoint = meshLive
            ? new Vector2(qbPos.X - (offense.Shotgun ? 0.20f : 0.45f),
                qbPos.Y + side * (receiverExchange ? 0.85f : -0.25f))
            : new Vector2(MathF.Max(lane.X, qbPos.X + 2f), lane.Y);
        aimPoint = meshPoint;
        reason = meshLive ? DecisionReason.HandoffMesh : DecisionReason.RunLaneCommit;

        Vector2 delta = meshPoint - backPos;
        float dist = delta.Length();
        if (dist <= 0.30f)
        {
            return default;
        }

        Vector2 dir = delta / dist;
        float throttle = Math.Clamp(dist / 1.25f, 0.55f, 1.0f);
        return new PlayIntent(new MoveIntent(Axis(dir.X * throttle), Axis(dir.Y * throttle), Sprint: receiverExchange || !offense.Shotgun), default);
    }

    /// <summary>
    /// The designed path for a back who has just taken the handoff: toward the authored carry landmark while still
    /// behind the line, then straight upfield, at no less than the pace he took the ball with (or a full burst when
    /// sprint is held). Unlike <see cref="PlanBallCarrier"/> it reads no defenders; it only carries the design.
    /// </summary>
    internal static MoveIntent DesignedCarryMove(PlayDefinition offense, PlayerSnapshot carrier,
        PlayerPhysicalProperties physical, bool sprintHeld, out Vector2 aimPoint)
    {
        const float minimumPace = 0.6f;
        Vector2 position = Planar(carrier);
        Vector2 toLane = OffensePolicy.GetRunLane(offense) - position;
        Vector2 direction = position.X < 1f && toLane.Length() > 0.5f
            ? Vector2.Normalize(new Vector2(MathF.Max(0.25f, toLane.X), toLane.Y))
            : Vector2.UnitX;
        aimPoint = position + direction * 5f;

        float pace = sprintHeld
            ? physical.MaxSprintSpeedMetersPerSecond
            : MathF.Max(PlanarVel(carrier).Length(), minimumPace * physical.MaxSpeedMetersPerSecond);
        bool sprint = pace > physical.MaxSpeedMetersPerSecond;
        float throttle = Math.Clamp(pace / (sprint
            ? physical.MaxSprintSpeedMetersPerSecond
            : physical.MaxSpeedMetersPerSecond), 0f, 1f);
        return new MoveIntent(Axis(direction.X * throttle), Axis(direction.Y * throttle), Sprint: sprint);
    }

    internal static bool IsExchangeOpen(PlayDefinition offense, long tick) =>
        tick >= offense.Concept switch
        {
            PlayConcept.Toss => 21,
            PlayConcept.Draw => BallExchange.DrawSellTicks,
            PlayConcept.SpeedOption => 20,
            _ => offense.Shotgun ? 12 : 23
        } && tick <= ExchangeEnd(offense);

    internal static int ExchangeEnd(PlayDefinition offense) => offense.Concept switch
    {
        PlayConcept.Toss => 60,
        PlayConcept.Draw => 78,
        PlayConcept.SpeedOption => 130,
        PlayConcept.ReadOption => 56,
        _ => offense.Shotgun ? HandoffSlot(offense) > 1 ? 60 : 48 : HandoffSlot(offense) > 1 ? 78 : 58
    };

    internal const float HandoffReachMeters = 1.45f;

    private static float RunSide(PlayDefinition offense, Vector2 lane) => lane.Y == 0f
        ? MathF.CopySign(1f, -(FindSlot(offense, 1)?.AlignmentMeters.Y ?? 0f))
        : MathF.Sign(lane.Y);

    internal static MoveIntent QuarterbackExchangeMove(PlayDefinition offense, Vector2 position)
    {
        Vector2 delta = (QuarterbackExchangeLandmark(offense) - position) * 1.2f;
        return new MoveIntent(Axis(delta.X), Axis(delta.Y), Sprint: false, KeepFacing: offense.Shotgun);
    }

    internal static Vector2 QuarterbackExchangeLandmark(PlayDefinition offense)
    {
        Vector2 start = FindSlot(offense, 0)!.AlignmentMeters;
        Vector2 lane = OffensePolicy.GetRunLane(offense);
        float side = RunSide(offense, lane);
        return start + (offense.Shotgun
            ? new Vector2(-0.12f, -side * 0.38f)
            : new Vector2(-1.72f, HandoffSlot(offense) > 1 ? -side * 0.50f : side * 0.38f));
    }

    private static PlayIntent PlanHandoff(
        PlayDefinition offense,
        MatchSnapshot previous,
        PlayerSnapshot qb,
        int handoffSlot,
        int tick,
        out DecisionTrace decision,
        out PlayerDecisionDiagnostic diagnostic)
    {
        PlayerSnapshot? back = FindPlayer(previous, handoffSlot + 1);
        Vector2 qbPos = Planar(qb);
        if (back is null || tick > ExchangeEnd(offense))
        {
            decision = DecisionTrace.Carry;
            MoveIntent fallback = PlanBallCarrier(
                offense, previous, qb, OffensePolicy.GetRunLane(offense), PlayerIntelligenceProfile.Reference,
                out DecisionReason reason, out Vector2 aim);
            diagnostic = new PlayerDecisionDiagnostic(qb.PlayerId, reason, null, aim);
            return new PlayIntent(fallback, default, default);
        }

        Vector2 backPos = Planar(back);
        float dist = Vector2.Distance(qbPos, backPos);
        MoveIntent move = QuarterbackExchangeMove(offense, qbPos);

        decision = DecisionTrace.Handoff;
        diagnostic = new PlayerDecisionDiagnostic(
            qb.PlayerId, DecisionReason.HandoffMesh, back.PlayerId, backPos, 1f, dist, 0f);

        if (IsExchangeOpen(offense, tick) && dist <= HandoffReachMeters)
        {
            return new PlayIntent(move, default, BallIntent.Handoff(back.PlayerId));
        }

        return new PlayIntent(move, default, default);
    }

    private static PlayIntent PlanDesignedQuarterbackRun(
        PlayDefinition offense,
        MatchSnapshot previous,
        PlayerSnapshot qb,
        int tick,
        PlayerIntelligenceProfile qbProfile,
        out DecisionTrace decision,
        out PlayerDecisionDiagnostic diagnostic)
    {
        Vector2 lane = OffensePolicy.GetRunLane(offense);
        if (IsQuarterbackDraw(offense, lane) && tick < DrawSellTicks)
        {
            // Authentic shotgun QB draw: brief pass-set sell so DL rush upfield and LBs drop into hooks
            decision = DecisionTrace.Carry;
            diagnostic = new PlayerDecisionDiagnostic(
                qb.PlayerId, DecisionReason.DropbackTiming, null, Planar(qb) - new Vector2(0.8f, 0f));
            return new PlayIntent(new MoveIntent(-0.45f, 0f, Sprint: false, KeepFacing: true), default, default);
        }

        MoveIntent move = PlanBallCarrier(
            offense, previous, qb, lane, qbProfile, out DecisionReason reason, out Vector2 aim);
        decision = DecisionTrace.Carry;
        diagnostic = new PlayerDecisionDiagnostic(qb.PlayerId, reason, null, aim);
        return new PlayIntent(move, default, default);
    }

    private static int PlayActionSellTicks(PlayDefinition offense) => PlayActionFake.SellTicks(offense);

    /// <summary>
    /// Run-pass option: the quarterback meshes with the back, reads the conflict defender, and commits to a
    /// handoff, a pull-and-run or a throw to the authored read target. The branch is a deterministic function of
    /// committed geometry and the match seed, never of defensive assignment metadata.
    /// </summary>
    private static PlayIntent PlanRunPassOption(
        PlayDefinition offense,
        MatchSnapshot previous,
        PlayerSnapshot qb,
        int tick,
        ulong seed,
        PlayerIntelligenceProfile qbProfile,
        PlayerPhysicalProperties[] physicals,
        int[] routeCursors,
        bool keepCommitted,
        out DecisionTrace decision,
        out PlayerDecisionDiagnostic diagnostic)
    {
        Vector2 qbPos = Planar(qb);
        int handoffSlot = HandoffSlot(offense);
        PlayerSnapshot? back = handoffSlot > 0 ? FindPlayer(previous, handoffSlot + 1) : null;
        Vector2 lane = OffensePolicy.GetRunLane(offense);
        Vector2 meshAim = back is null ? qbPos : Planar(back);

        if (keepCommitted)
        {
            return PlanRunPassOptionKeep(
                offense, previous, qb, qbPos, lane, qbProfile, 0f, 0f, out decision, out diagnostic);
        }

        if (tick < RunPassOptionReadTick || back is null)
        {
            decision = DecisionTrace.Read;
            diagnostic = new PlayerDecisionDiagnostic(
                qb.PlayerId, DecisionReason.RunPassOptionRead, back?.PlayerId, meshAim);
            return new PlayIntent(QuarterbackExchangeMove(offense, qbPos), default, default);
        }

        bool crossedLine = qbPos.X >= -0.35f;
        float throwScore = float.NegativeInfinity;
        PlayerSnapshot? readReceiver = null;
        PlayAssignment? readAssignment = null;
        PassStyle throwStyle = PassStyle.Touch;
        float readSeparation = 0f;
        int readSlot = ResolveReadTargetSlot(offense);
        if (!crossedLine && readSlot >= 1)
        {
            PlaySlot? readDefinition = FindSlot(offense, readSlot);
            readAssignment = FindAssignment(offense, readSlot);
            readReceiver = FindPlayer(previous, readSlot + 1);
            if (readDefinition is { Eligible: true } && readAssignment is { Kind: AssignmentKind.PassRoute } &&
                readReceiver is not null)
            {
                throwScore = EvaluateThrowingWindow(
                    previous, qb, readReceiver, readDefinition, readAssignment, physicals[readSlot],
                    routeCursors[readSlot], qbProfile, 0, urgentPressure: false,
                    out readSeparation, out throwStyle, out _);
            }
        }

        float runScore = RunPassOptionRunScore(previous, qb, lane);
        if (PredicateMargins.Observer is not null)
        {
            if (float.IsFinite(throwScore))
            {
                PredicateMargins.Observe(MarginSite.OffenseWindowScore, qb.PlayerId.Value,
                    throwScore, RunPassOptionThrowThreshold);
            }

            PredicateMargins.Observe(MarginSite.OffenseRpoRunScore, qb.PlayerId.Value,
                runScore, RunPassOptionGiveThreshold);
        }
        bool throwOpen = throwScore >= RunPassOptionThrowThreshold;
        bool giveOpen = runScore >= RunPassOptionGiveThreshold;
        if (!throwOpen && !giveOpen)
        {
            return PlanRunPassOptionKeep(
                offense, previous, qb, qbPos, lane, qbProfile, runScore, readSeparation,
                out decision, out diagnostic);
        }

        bool chooseThrow = throwOpen &&
            (!giveOpen || ((seed ^ (ulong)(readSlot * 17)) & 1UL) == 0UL);
        if (chooseThrow && readReceiver is not null)
        {
            decision = DecisionTrace.Throw;
            diagnostic = new PlayerDecisionDiagnostic(
                qb.PlayerId, DecisionReason.ProgressionOpen, readReceiver.PlayerId, Planar(readReceiver),
                throwScore, 0f, readSeparation);
            return new PlayIntent(
                default, default, new BallIntent(BallActionKind.Pass, readReceiver.PlayerId, throwStyle));
        }

        if (giveOpen && back is not null && tick <= ExchangeEnd(offense))
        {
            Vector2 backPos = Planar(back);
            MoveIntent exchange = QuarterbackExchangeMove(offense, qbPos);
            decision = DecisionTrace.Handoff;
            diagnostic = new PlayerDecisionDiagnostic(
                qb.PlayerId, DecisionReason.HandoffMesh, back.PlayerId, backPos, runScore,
                Vector2.Distance(qbPos, backPos), 0f);
            return IsExchangeOpen(offense, tick) &&
                Vector2.Distance(qbPos, backPos) <= HandoffReachMeters
                ? new PlayIntent(exchange, default, BallIntent.Handoff(back.PlayerId))
                : new PlayIntent(exchange, default, default);
        }

        return PlanRunPassOptionKeep(
            offense, previous, qb, qbPos, lane, qbProfile, runScore, readSeparation,
            out decision, out diagnostic);
    }

    private static PlayIntent PlanRunPassOptionKeep(
        PlayDefinition offense,
        MatchSnapshot previous,
        PlayerSnapshot qb,
        Vector2 qbPos,
        Vector2 lane,
        PlayerIntelligenceProfile qbProfile,
        float runScore,
        float readSeparation,
        out DecisionTrace decision,
        out PlayerDecisionDiagnostic diagnostic)
    {
        float keepSide = lane.Y >= 0f ? -1f : 1f;
        Vector2 keepTarget = new(qbPos.X + 9.5f, qbPos.Y + keepSide * 3.4f);
        MoveIntent keepMove = PlanBallCarrier(
            offense, previous, qb, keepTarget, qbProfile, out _, out Vector2 keepAim);
        decision = DecisionTrace.Carry;
        diagnostic = new PlayerDecisionDiagnostic(
            qb.PlayerId, DecisionReason.RunPassOptionRead, null, keepAim,
            runScore, 0f, readSeparation);
        return new PlayIntent(keepMove, default, default);
    }

    /// <summary>
    /// Bootleg: sell the fake handoff, roll away from the back, work the boot-side flood in shallow-to-deep
    /// order, and keep the ball only when the read window never opens.
    /// </summary>
    internal static PlayIntent PlanBootleg(
        PlayDefinition offense,
        MatchSnapshot previous,
        PlayerSnapshot qb,
        int tick,
        PlayerIntelligenceProfile qbProfile,
        PlayerPhysicalProperties[] physicals,
        int[] routeCursors,
        bool keepCommitted,
        out DecisionTrace decision,
        out PlayerDecisionDiagnostic diagnostic)
    {
        Vector2 qbPos = Planar(qb);
        float bootSide = BootSide(offense);
        Vector2 landmark = BootLandmark(offense, bootSide);
        if (keepCommitted)
        {
            return PlanBootlegKeep(offense, previous, qb, qbPos, bootSide, qbProfile,
                out decision, out diagnostic);
        }

        int bootSell = PlayActionSellTicks(offense);
        if (tick < bootSell)
        {
            decision = DecisionTrace.Read;
            diagnostic = new PlayerDecisionDiagnostic(
                qb.PlayerId, DecisionReason.BootlegFake, null, qbPos);
            return new PlayIntent(QuarterbackExchangeMove(offense, qbPos), default, default);
        }

        if (NeedsPlayFakeReset(qb))
        {
            return PlanPlayFakeReset(qb, out decision, out diagnostic);
        }

        Vector2 rollDelta = landmark - qbPos;
        if (rollDelta.Length() > 0.6f && qbPos.X < 0.2f)
        {
            decision = DecisionTrace.Read;
            diagnostic = new PlayerDecisionDiagnostic(
                qb.PlayerId, DecisionReason.BootlegFake, null, landmark);
            return new PlayIntent(BootMove(rollDelta), default, default);
        }

        if (tick >= bootSell + BootlegReadAfterSellTicks)
        {
            PlayerSnapshot? target = FindBestBootTarget(
                offense, previous, qb, bootSide, qbProfile, physicals, routeCursors,
                out PlayAssignment? assignment, out float score, out PassStyle style, out float separation);
            if (target is not null)
            {
                decision = DecisionTrace.Throw;
                int readDepth = assignment is null ? 0 : (int)assignment.DepthMeters;
                diagnostic = new PlayerDecisionDiagnostic(
                    qb.PlayerId,
                    readDepth <= 6 ? DecisionReason.CheckReleaseFlat : DecisionReason.ProgressionOpen,
                    target.PlayerId, Planar(target), score, 0f, separation);
                return new PlayIntent(
                    default, default, new BallIntent(BallActionKind.Pass, target.PlayerId, style));
            }
        }

        if (tick >= bootSell + BootlegKeepAfterSellTicks && qbPos.X < 0.3f)
        {
            return PlanBootlegKeep(offense, previous, qb, qbPos, bootSide, qbProfile,
                out decision, out diagnostic);
        }

        decision = DecisionTrace.Read;
        diagnostic = new PlayerDecisionDiagnostic(
            qb.PlayerId, DecisionReason.BootlegFake, null, landmark);
        return new PlayIntent(
            new MoveIntent(0.05f, Axis(bootSide * 0.2f), Sprint: false, KeepFacing: true), default, default);
    }

    private static PlayIntent PlanBootlegKeep(
        PlayDefinition offense,
        MatchSnapshot previous,
        PlayerSnapshot qb,
        Vector2 qbPos,
        float bootSide,
        PlayerIntelligenceProfile qbProfile,
        out DecisionTrace decision,
        out PlayerDecisionDiagnostic diagnostic)
    {
        Vector2 keepTarget = new(qbPos.X + 11f, qbPos.Y + bootSide * 3.2f);
        MoveIntent keep = PlanBallCarrier(
            offense, previous, qb, keepTarget, qbProfile, out _, out Vector2 keepAim);
        decision = DecisionTrace.Carry;
        diagnostic = new PlayerDecisionDiagnostic(
            qb.PlayerId, DecisionReason.BootKeep, null, keepAim);
        return new PlayIntent(keep, default, default);
    }

    private static PlayerSnapshot? FindBestBootTarget(
        PlayDefinition offense,
        MatchSnapshot previous,
        PlayerSnapshot qb,
        float bootSide,
        PlayerIntelligenceProfile qbProfile,
        PlayerPhysicalProperties[] physicals,
        int[] routeCursors,
        out PlayAssignment? bestAssignment,
        out float bestScore,
        out PassStyle bestStyle,
        out float bestSeparation)
    {
        bestAssignment = null;
        bestScore = float.NegativeInfinity;
        bestStyle = PassStyle.Touch;
        bestSeparation = 0f;
        PlayerSnapshot? best = null;
        foreach (PlayAssignment assignment in offense.Assignments)
        {
            if (assignment.Kind != AssignmentKind.PassRoute || assignment.Slot == 0)
            {
                continue;
            }

            PlaySlot? slot = FindSlot(offense, assignment.Slot);
            if (slot is null || !slot.Eligible ||
                (MathF.Abs(slot.AlignmentMeters.Y) > 3f &&
                 MathF.Sign(slot.AlignmentMeters.Y) != bootSide))
            {
                continue;
            }

            PlayerSnapshot? receiver = FindPlayer(previous, assignment.Slot + 1);
            if (receiver is null)
            {
                continue;
            }

            // Flood progressions read shallow to deep; the depth tier only adjusts the small progression
            // preference, while the throwing-window score still decides the open receiver.
            float depth = assignment.DepthMeters > 0.5f ? assignment.DepthMeters : 8f;
            int readOrder = depth <= 6f ? 0 : depth <= 12f ? 1 : 2;
            float score = EvaluateThrowingWindow(
                previous, qb, receiver, slot, assignment, physicals[assignment.Slot],
                routeCursors[assignment.Slot], qbProfile, readOrder, urgentPressure: false,
                out float separation, out PassStyle style, out _);
            if (PredicateMargins.Observer is not null && float.IsFinite(score) && float.IsFinite(bestScore))
            {
                double rankScale = Math.Max(Math.Max(Math.Abs(score), Math.Abs(bestScore)), 1.0);
                PredicateMargins.ObserveScaled(MarginSite.OffenseWindowRank, qb.PlayerId.Value,
                    score, bestScore, rankScale);
            }
            if (score > bestScore)
            {
                bestScore = score;
                best = receiver;
                bestAssignment = assignment;
                bestStyle = style;
                bestSeparation = separation;
            }
        }

        if (PredicateMargins.Observer is not null && float.IsFinite(bestScore))
        {
            PredicateMargins.Observe(MarginSite.OffenseWindowScore, qb.PlayerId.Value,
                bestScore, RunPassOptionThrowThreshold);
        }

        return bestScore >= RunPassOptionThrowThreshold ? best : null;
    }

    private static float RunPassOptionRunScore(
        MatchSnapshot previous, PlayerSnapshot qb, Vector2 lane)
    {
        Vector2 probe = new(MathF.Max(lane.X, 1.4f), lane.Y);
        float nearest = 100f;
        int defenders = 0;
        int blockers = 0;
        foreach (PlayerSnapshot player in previous.Players)
        {
            if (player.PlayerId == qb.PlayerId)
            {
                continue;
            }

            Vector2 position = Planar(player);
            if (player.TeamId != qb.TeamId)
            {
                if (position.X > 1.2f)
                {
                    nearest = MathF.Min(nearest, Vector2.Distance(position, probe));
                }

                if (position.X is > -2f and < 5f && MathF.Abs(position.Y - lane.Y) < 2.8f)
                {
                    defenders++;
                }
            }
            else if (position.X is > -1.5f and < 3.5f && MathF.Abs(position.Y - lane.Y) < 2.8f)
            {
                blockers++;
            }
        }

        return (nearest - 2.2f) * 0.60f + blockers * 0.45f - defenders * 0.30f;
    }

    private static int ResolveReadTargetSlot(PlayDefinition offense)
    {
        if (offense.ReadTargetSlot >= 1)
        {
            return offense.ReadTargetSlot;
        }

        foreach (PlayAssignment assignment in offense.Assignments)
        {
            if (assignment.Slot >= 1 && assignment.Kind == AssignmentKind.PassRoute &&
                FindSlot(offense, assignment.Slot) is { Eligible: true })
            {
                return assignment.Slot;
            }
        }

        return -1;
    }

    // Under-center exchange footwork turns the QB toward the back. Dropbacks and boot rolls lock heading,
    // so take a short reset step toward the field before reading. The movement kernel owns the turn rate.
    private static bool NeedsPlayFakeReset(PlayerSnapshot quarterback) =>
        Math.Abs(quarterback.HeadingRadians) > PlayFakeReadMaxHeadingRadians;

    private static PlayIntent PlanPlayFakeReset(
        PlayerSnapshot quarterback, out DecisionTrace decision, out PlayerDecisionDiagnostic diagnostic)
    {
        decision = DecisionTrace.Read;
        diagnostic = new PlayerDecisionDiagnostic(
            quarterback.PlayerId, DecisionReason.PocketClimb, null, Planar(quarterback) + Vector2.UnitX);
        return new PlayIntent(new MoveIntent(PlayFakeResetThrottle, 0f, Sprint: false), default);
    }

    private static float BootSide(PlayDefinition offense)
    {
        float backY = FindSlot(offense, 1)?.AlignmentMeters.Y ?? 0f;
        return backY > 0.5f ? -1f : backY < -0.5f ? 1f : -1f;
    }

    private static void ComputeConceptTiming(
        PlayDefinition offense,
        PlayerIntelligenceProfile qbProfile,
        out int dropTicks,
        out float dropDepth,
        out int firstReadTick)
    {
        float shallowest = float.MaxValue;
        float deepest = 0f;
        foreach (PlayAssignment assignment in offense.Assignments)
        {
            if (assignment.Kind == AssignmentKind.PassRoute && assignment.Slot != 0)
            {
                float d = assignment.DepthMeters > 0.5f ? assignment.DepthMeters : 8f;
                shallowest = MathF.Min(shallowest, d);
                deepest = MathF.Max(deepest, d);
            }
        }

        if (shallowest == float.MaxValue)
        {
            shallowest = 8f;
            deepest = 12f;
        }

        int reactionBonus = (int)MathF.Round((qbProfile.ReactionSpeed - 0.75f) * 18f);
        float alignmentDepth = -FindSlot(offense, 0)!.AlignmentMeters.X;
        bool deepAlignment = offense.Shotgun || alignmentDepth >= 2f;
        if (shallowest <= 6.5f)
        {
            dropTicks = deepAlignment ? 20 : 48;
            dropDepth = offense.Shotgun ? 5.9f : deepAlignment ? alignmentDepth + 0.40f : 3.3f;
            firstReadTick = Math.Clamp(88 - reactionBonus, 74, 100);
        }
        else if (deepest >= 17f)
        {
            dropTicks = deepAlignment ? 34 : 86;
            dropDepth = offense.Shotgun ? 6.7f : deepAlignment ? alignmentDepth + 1.20f : 5.45f;
            firstReadTick = Math.Clamp(136 - reactionBonus, 120, 150);
        }
        else
        {
            dropTicks = deepAlignment ? 28 : 68;
            dropDepth = offense.Shotgun ? 6.3f : deepAlignment ? alignmentDepth + 0.80f : 4.45f;
            firstReadTick = Math.Clamp(124 - reactionBonus, 108, 138);
        }
    }

    internal static MoveIntent AssistedDropback(PlayDefinition offense, Vector2 position, int tick)
    {
        if (offense.Concept == PlayConcept.Bootleg)
        {
            if (tick < PlayActionSellTicks(offense))
            {
                return QuarterbackExchangeMove(offense, position);
            }

            Vector2 delta = BootLandmark(offense, BootSide(offense)) - position;
            return delta.Length() > 0.6f && position.X < 0.2f ? BootMove(delta) : default;
        }

        if (offense.Concept == PlayConcept.PlayAction && tick < PlayActionSellTicks(offense))
        {
            return QuarterbackExchangeMove(offense, position);
        }

        ComputeConceptTiming(offense, PlayerIntelligenceProfile.Reference, out int ticks, out float depth, out _);
        return DropbackMove(offense, position, tick, ticks, depth);
    }

    private static Vector2 BootLandmark(PlayDefinition offense, float side) =>
        FindSlot(offense, 0)!.AlignmentMeters + new Vector2(-0.55f, side * 7.2f);

    private static MoveIntent BootMove(Vector2 delta)
    {
        Vector2 direction = Vector2.Normalize(delta);
        return new MoveIntent(Axis(direction.X * 0.55f), Axis(direction.Y * 0.85f),
            Sprint: false, KeepFacing: true);
    }

    private static MoveIntent DropbackMove(PlayDefinition offense, Vector2 position, int tick, int ticks, float depth)
    {
        float remaining = position.X + depth;
        if (tick >= ticks || remaining <= (offense.Shotgun ? 0f : 0.12f))
        {
            return default;
        }

        float tempo = offense.Shotgun ? 0.78f : Math.Clamp(remaining * 1.5f, 0.28f, 1f);
        return new MoveIntent(-tempo, 0, Sprint: false, KeepFacing: true);
    }

    /// <summary>
    /// Play-frame X of the deepest point of the authored route.
    /// </summary>
    private static float DesignedCatchX(PlaySlot slot, PlayAssignment assignment)
    {
        Span<Vector2> points = stackalloc Vector2[8];
        int count = ReceiverRoutes.ScaledWaypoints(assignment.Route, assignment.DepthMeters, points, assignment.Move);
        float depth = 0f;
        for (int i = 0; i < count; i++)
        {
            depth = MathF.Max(depth, points[i].X);
        }

        return slot.AlignmentMeters.X + depth;
    }

    /// <summary>
    /// True only for an authored screen play: a standard pass play classified as <see cref="OffenseConcepts.Screen"/>
    /// that also commits an eligible skill-position blocker to <see cref="AssignmentKind.RunBlock"/>. Narrowing
    /// beyond <c>DesignedCatchX &lt;= 0</c> prevents custom backfield checkdown flats from being promoted to Read #1
    /// (D-058g).
    /// </summary>
    internal static bool IsDesignedScreenPlay(PlayDefinition offense)
    {
        if (offense.Kind != PlayKind.Pass || offense.Concept != PlayConcept.Standard)
        {
            return false;
        }

        bool hasSkillScreenBlocker = false;
        for (int i = 0; i < offense.Assignments.Count; i++)
        {
            PlayAssignment assignment = offense.Assignments[i];
            if (assignment.Kind == AssignmentKind.RunBlock &&
                FindSlot(offense, assignment.Slot) is { Eligible: true })
            {
                hasSkillScreenBlocker = true;
                break;
            }
        }

        return hasSkillScreenBlocker &&
            (CallConcepts.ClassifyOffense(offense).Concepts & OffenseConcepts.Screen) != 0;
    }

    internal static bool TryGetDesignedScreenTarget(PlayDefinition offense, out int targetSlot, out float screenSide)
    {
        targetSlot = -1;
        screenSide = 0f;
        if (!IsDesignedScreenPlay(offense))
        {
            return false;
        }

        PlaySlot? bestSlot = null;
        for (int i = 0; i < offense.Assignments.Count; i++)
        {
            PlayAssignment assignment = offense.Assignments[i];
            if (assignment.Slot <= 0 || assignment.Kind != AssignmentKind.PassRoute ||
                assignment.Route != RouteKind.Flat)
            {
                continue;
            }

            PlaySlot? slot = FindSlot(offense, assignment.Slot);
            if (slot is null || !slot.Eligible || DesignedCatchX(slot, assignment) > 0f)
            {
                continue;
            }

            if (bestSlot is null || slot.Slot < bestSlot.Slot)
            {
                bestSlot = slot;
            }
        }

        if (bestSlot is null)
        {
            return false;
        }

        targetSlot = bestSlot.Slot;
        if (MathF.Abs(bestSlot.AlignmentMeters.Y) > 0.1f)
        {
            screenSide = MathF.Sign(bestSlot.AlignmentMeters.Y);
            return true;
        }

        for (int i = 0; i < offense.Assignments.Count; i++)
        {
            PlayAssignment assignment = offense.Assignments[i];
            if (assignment.Kind == AssignmentKind.RunBlock &&
                FindSlot(offense, assignment.Slot) is { Eligible: true } blocker &&
                MathF.Abs(blocker.AlignmentMeters.Y) > 0.1f)
            {
                screenSide = MathF.Sign(blocker.AlignmentMeters.Y);
                return true;
            }
        }

        screenSide = 1f;
        return true;
    }

    private static bool IsDesignedScreenTarget(PlayDefinition offense, PlaySlot slot, PlayAssignment assignment) =>
        assignment.Route == RouteKind.Flat &&
        DesignedCatchX(slot, assignment) <= 0f &&
        IsDesignedScreenPlay(offense);

    private static int BuildProgressionOrder(PlayDefinition offense, ulong seed, Span<int> slots)
    {
        // Sort primary PassRoute receivers by authored depth (shallow/rhythm first, with seed tie-variation
        // on deep concepts so vertical concepts read deep-to-short ~50% of the time and high-low naturally).
        Span<int> candidates = stackalloc int[5];
        Span<float> keys = stackalloc float[5];
        int count = 0;
        bool deepFirst = (seed & 1UL) == 1UL;
        bool screenPlay = IsDesignedScreenPlay(offense);

        foreach (PlayAssignment assignment in offense.Assignments)
        {
            if (assignment.Kind != AssignmentKind.PassRoute || assignment.Slot == 0)
            {
                continue;
            }

            PlaySlot? slotDef = FindSlot(offense, assignment.Slot);
            if (slotDef is null || !slotDef.Eligible)
            {
                continue;
            }

            float depth = assignment.DepthMeters > 0.5f ? assignment.DepthMeters : 8f;
            float catchX = DesignedCatchX(slotDef, assignment);
            bool screenTarget = screenPlay && assignment.Route == RouteKind.Flat && catchX <= 0f;
            // Quick game reads short-to-deep; verticals/levels alternate high-low by seed. Only a true designed
            // screen is promoted to Read #1; non-screen backfield flats caught behind the line stay late outlets
            // after primary downfield routes (D-058g).
            float key = screenTarget ? ScreenReadKey + depth
                : catchX <= 0f ? BackfieldOutletReadKey + depth
                : deepFirst && depth >= 10f ? -depth : depth;
            candidates[count] = assignment.Slot;
            keys[count] = key;
            count++;
            if (count == slots.Length)
            {
                break;
            }
        }

        // Insertion sort by key ascending, tie-break by ascending slot
        for (int i = 1; i < count; i++)
        {
            int c = candidates[i];
            float k = keys[i];
            int j = i - 1;
            while (j >= 0 && (keys[j] > k || (keys[j] == k && candidates[j] > c)))
            {
                candidates[j + 1] = candidates[j];
                keys[j + 1] = keys[j];
                j--;
            }

            candidates[j + 1] = c;
            keys[j + 1] = k;
        }

        for (int i = 0; i < count; i++)
        {
            slots[i] = candidates[i];
        }

        return count;
    }

    private static float EvaluateThrowingWindow(
        MatchSnapshot previous,
        PlayerSnapshot qb,
        PlayerSnapshot receiver,
        PlaySlot receiverSlot,
        PlayAssignment assignment,
        PlayerPhysicalProperties receiverPhysical,
        int routeCursor,
        PlayerIntelligenceProfile qbProfile,
        int readOrder,
        bool urgentPressure,
        out float projectedSeparation,
        out PassStyle chosenStyle,
        out bool anticipationWindow)
    {
        if (assignment.Move != RouteMove.None && !urgentPressure && routeCursor < (assignment.Move == RouteMove.Comeback ? 2 : 3))
        {
            // He knows what is coming and does not throw into the fake.
            (projectedSeparation, chosenStyle, anticipationWindow) = (0f, PassStyle.Touch, false);
            return float.NegativeInfinity;
        }

        Vector2 qbPos = Planar(qb);
        Vector2 recPos = Planar(receiver);
        float range = Vector2.Distance(qbPos, recPos);

        // Estimate flight horizon for projected arrival window
        float targetDepth = assignment.DepthMeters > 0.5f ? assignment.DepthMeters : 8f;
        bool isDeepRoute = assignment.Route is RouteKind.Streak or RouteKind.Post or RouteKind.Corner &&
            (recPos.X >= 10f || targetDepth >= 16f);
        float estSpeed = isDeepRoute ? 18f : range < 15f ? 21f : 18.5f;
        float horizon = Math.Clamp(range / estSpeed + 0.20f, 0.35f, 1.35f);

        Vector3 projected3 = ReceiverRoutes.PredictForPlay(
            assignment.Route,
            new Vector3(receiverSlot.AlignmentMeters.X, receiverSlot.AlignmentMeters.Y, 0f),
            receiver, routeCursor, horizon, receiverPhysical, targetDepth, assignment.Move);
        Vector2 projected = new(projected3.X, projected3.Y);

        float currentNearest = float.MaxValue;
        float projectedNearest = float.MaxValue;
        float laneRisk = 0f;

        Vector2 throwVec = projected - qbPos;
        float throwLen = MathF.Max(0.1f, throwVec.Length());
        Vector2 throwDir = throwVec / throwLen;

        foreach (PlayerSnapshot def in previous.Players)
        {
            if (def.TeamId == qb.TeamId)
            {
                continue;
            }

            Vector2 defPos = Planar(def);
            Vector2 defVel = PlanarVel(def);
            float dNow = Vector2.Distance(recPos, defPos);
            if (dNow < currentNearest)
            {
                currentNearest = dNow;
            }

            // Project defender closing toward the arrival point (bounded by realistic defender speed)
            Vector2 toArrival = projected - defPos;
            float toArrivalDist = toArrival.Length();
            Vector2 defFuture = defPos + defVel * (horizon * 0.65f);
            float dProj = Vector2.Distance(projected, defFuture);
            // If defender is facing/closing directly toward receiver, tighten perceived window
            if (toArrivalDist > 0.1f)
            {
                float closing = Vector2.Dot(defVel, toArrival / toArrivalDist);
                if (closing > 2.0f)
                {
                    dProj -= MathF.Min(1.1f, (closing - 2.0f) * 0.22f);
                }
            }

            if (dProj < projectedNearest)
            {
                projectedNearest = dProj;
            }

            // Throwing lane congestion: check underneath defenders between QB and target (not pass rushers right at LOS)
            Vector2 qbToDef = defPos - qbPos;
            float along = Vector2.Dot(qbToDef, throwDir);
            if (along > 3.0f && along < throwLen - 1.2f)
            {
                float perp = MathF.Abs(qbToDef.X * throwDir.Y - qbToDef.Y * throwDir.X);
                // Projected position of lurking zone/robber defender along the lane
                Vector2 qbToDefFuture = defFuture - qbPos;
                float perpFuture = MathF.Abs(qbToDefFuture.X * throwDir.Y - qbToDefFuture.Y * throwDir.X);
                float minPerp = MathF.Min(perp, perpFuture);
                if (minPerp < ThrowingLaneHalfWidthMeters)
                {
                    float severity = (ThrowingLaneHalfWidthMeters - minPerp) / ThrowingLaneHalfWidthMeters;
                    laneRisk += severity * (isDeepRoute ? 0.85f : 2.1f);
                }
            }
        }

        projectedSeparation = MathF.Max(0f, MathF.Min(currentNearest, projectedNearest));

        // Choose throw style authentically: crisp Bullet on quick/intermediate timing routes up to 22m,
        // layered Touch on deeper windows, and high-arc Lob only on true deep bombs (>= 30m).
        if (PredicateMargins.Observer is not null)
        {
            if (isDeepRoute)
            {
                PredicateMargins.Observe(MarginSite.OffenseWindowPassRange, qb.PlayerId.Value, range, 30.0f);
            }

            bool fixedBullet = urgentPressure ||
                assignment.Route is RouteKind.Slant or RouteKind.Drag or RouteKind.Out or RouteKind.Dig or RouteKind.Curl;
            if (fixedBullet || projectedSeparation < 3.6f)
            {
                PredicateMargins.Observe(MarginSite.OffenseWindowPassRange, qb.PlayerId.Value, range, 22.0f);
            }
            if (!fixedBullet && range <= 22.0f)
            {
                PredicateMargins.Observe(MarginSite.OffenseWindowBulletSeparation, qb.PlayerId.Value,
                    projectedSeparation, 3.6f);
            }
        }
        if (isDeepRoute && range >= 30.0f)
        {
            chosenStyle = PassStyle.Lob;
        }
        else if (range <= 22.0f && (projectedSeparation < 3.6f || urgentPressure ||
            assignment.Route is RouteKind.Slant or RouteKind.Drag or RouteKind.Out or RouteKind.Dig or RouteKind.Curl))
        {
            chosenStyle = PassStyle.Bullet;
        }
        else
        {
            chosenStyle = PassStyle.Touch;
        }

        // Minimum separation floor (tighter for urgent pressure / higher risk tolerance)
        float separationFloor = urgentPressure ? 0.90f : (1.58f - 0.28f * qbProfile.RiskTolerance);
        if (PredicateMargins.Observer is not null)
        {
            if (currentNearest < separationFloor + 0.35f)
            {
                PredicateMargins.Observe(MarginSite.OffenseWindowSeparation, qb.PlayerId.Value,
                    projectedSeparation, separationFloor);
            }

            if (projectedSeparation < separationFloor)
            {
                PredicateMargins.Observe(MarginSite.OffenseWindowSeparation, qb.PlayerId.Value,
                    currentNearest, separationFloor + 0.35f);
            }
        }
        if (projectedSeparation < separationFloor && currentNearest < separationFloor + 0.35f)
        {
            anticipationWindow = false;
            return float.NegativeInfinity;
        }

        // Anticipation bonus: receiver is moving fast out of break with growing separation
        if (PredicateMargins.Observer is not null)
        {
            float speed = PlanarVel(receiver).Length();
            if (speed > 4.5f)
            {
                PredicateMargins.Observe(MarginSite.OffenseWindowAnticipationGap, qb.PlayerId.Value,
                    projectedNearest - currentNearest, 0.35f);
            }
            if (projectedNearest > currentNearest + 0.35f)
            {
                PredicateMargins.Observe(MarginSite.OffenseWindowAnticipationSpeed, qb.PlayerId.Value, speed, 4.5f);
            }
        }
        anticipationWindow = projectedNearest > currentNearest + 0.35f && PlanarVel(receiver).Length() > 4.5f;
        float anticipationBonus = anticipationWindow ? 0.55f * qbProfile.Awareness : 0f;

        // Depth reward (modest so QB reads shell-opened underneath/intermediate routes instead of forcing streaks)
        float depthReward = Math.Clamp(recPos.X, 0f, 18f) * 0.045f;
        float progressionBonus = MathF.Max(0f, 0.45f - readOrder * 0.14f);
        float distancePenalty = MathF.Max(0f, range - 26f) * 0.12f;

        // Awareness amplifies lane-risk avoidance (low-awareness QBs throw into underneath robbers!)
        float awarenessLaneFactor = 0.55f + 0.75f * qbProfile.Awareness;
        return MathF.Min(projectedSeparation, 5.5f) * 0.85f +
            depthReward +
            anticipationBonus +
            progressionBonus -
            laneRisk * awarenessLaneFactor -
            distancePenalty;
    }

    /// <summary>
    /// The quarterback's post-snap read of the safeties from committed positions: no defender deep (zero), a
    /// defender deep in the middle of the field (middle closed) or deep defenders only outside it (middle open).
    /// </summary>
    internal static SafetyRead ReadSafeties(MatchSnapshot previous, PlayerSnapshot qb)
    {
        bool deep = false;
        foreach (PlayerSnapshot player in previous.Players)
        {
            if (player.TeamId == qb.TeamId || player.PositionMeters.X < 11f)
            {
                continue;
            }

            if (player.PositionMeters.X >= 12f && MathF.Abs(player.PositionMeters.Y) <= 6.5f)
            {
                return SafetyRead.MiddleClosed;
            }

            deep = true;
        }

        return deep ? SafetyRead.MiddleOpen : SafetyRead.Zero;
    }

    /// <summary>
    /// How well a route attacks the shell the quarterback has read: hot throws against zero, the middle of the
    /// field and the smash corner against two-high, and isolated outside routes against a single-high safety.
    /// </summary>
    internal static float ShellReadBonus(SafetyRead safeties, PlayAssignment assignment, PlaySlot slot)
    {
        float depth = assignment.DepthMeters > 0.5f ? assignment.DepthMeters : 8f;
        bool inside = MathF.Abs(slot.AlignmentMeters.Y) <= 10f;
        return safeties switch
        {
            SafetyRead.Zero => assignment.Route is RouteKind.Slant or RouteKind.Drag or RouteKind.Flat or
                RouteKind.Curl or RouteKind.Out && depth <= 8f ? 0.35f
                : assignment.Route == RouteKind.Streak && !inside ? 0.15f : 0f,
            SafetyRead.MiddleOpen => (assignment.Route is RouteKind.Post or RouteKind.Dig && depth >= 10f) ||
                (assignment.Route == RouteKind.Streak && inside && depth >= 15f) ? 0.3f
                : assignment.Route == RouteKind.Corner && depth >= 10f ? 0.2f : 0f,
            _ => assignment.Route is RouteKind.Streak or RouteKind.Corner or RouteKind.Out && !inside && depth >= 9f ? 0.25f
                : assignment.Route == RouteKind.Dig && depth >= 10f ? 0.15f
                : assignment.Route == RouteKind.Post && inside ? -0.1f : 0f
        };
    }

    /// <summary>Hands and tracking of a receiver, the measure a quarterback trusts.</summary>
    private static float ReceiverQuality(CatchAttributes catchSkill) => catchSkill.Hands + 0.5f * catchSkill.Tracking;

    private static float MeanReceiverQuality(CatchAttributes[]? catches, ReadOnlySpan<int> slots)
    {
        if (catches is null || slots.IsEmpty)
        {
            return 0f;
        }

        float sum = 0f;
        int count = 0;
        foreach (int slot in slots)
        {
            if ((uint)slot < (uint)catches.Length)
            {
                sum += ReceiverQuality(catches[slot]);
                count++;
            }
        }

        return count == 0 ? 0f : sum / count;
    }

    /// <summary>
    /// Leans toward the surer hands among this play's receivers. Centered on the play's own average, so it moves
    /// targets between receivers without making the quarterback throw more or less overall.
    /// </summary>
    private static float ReceiverTrust(CatchAttributes[]? catches, int slot, float meanQuality) =>
        catches is not null && (uint)slot < (uint)catches.Length
            ? Math.Clamp(1.6f * (ReceiverQuality(catches[slot]) - meanQuality), -0.2f, 0.2f)
            : 0f;

    internal enum SafetyRead { Zero, MiddleOpen, MiddleClosed }

    private static PlayerSnapshot? FindBestCheckdown(
        PlayDefinition offense,
        MatchSnapshot previous,
        PlayerSnapshot qb,
        bool urgentPressure,
        out float bestSeparation,
        out float bestScore)
    {
        bestSeparation = 0f;
        bestScore = float.NegativeInfinity;
        PlayerSnapshot? chosen = null;
        Vector2 qbPos = Planar(qb);

        foreach (PlayAssignment assignment in offense.Assignments)
        {
            // A play-action back who has carried out his fake and found nobody to block is an outlet too.
            bool releasedFake = PlayActionFake.IsFakeCarry(offense, assignment) &&
                PlayActionFake.IsReleasedOutlet(offense, (int)previous.Tick.Value);
            if (assignment.Kind != AssignmentKind.CheckRelease && !releasedFake)
            {
                continue;
            }

            PlaySlot? slotDef = FindSlot(offense, assignment.Slot);
            if (slotDef is null || !slotDef.Eligible)
            {
                continue;
            }

            PlayerSnapshot? back = FindPlayer(previous, assignment.Slot + 1);
            if (back is null)
            {
                continue;
            }

            Vector2 backPos = Planar(back);
            // Back must have separated slightly from the pocket/protection area to be a valid checkdown, and a back
            // still locked on a blitzer is not an outlet at all.
            if (!urgentPressure && Vector2.Distance(qbPos, backPos) < 2.2f || IsEngagedBlocker(previous, back.PlayerId))
            {
                continue;
            }

            float sep = NearestOpponentDistance(previous, back, backPos);
            float floor = urgentPressure ? 0.9f : 1.35f;
            PredicateMargins.Observe(MarginSite.OffenseCheckdownSeparation, qb.PlayerId.Value, sep, floor);
            if (sep < floor)
            {
                continue;
            }

            float score = sep + (backPos.X - qbPos.X) * 0.15f;
            if (PredicateMargins.Observer is not null && float.IsFinite(bestScore))
            {
                double rankScale = Math.Max(Math.Max(Math.Abs(score), Math.Abs(bestScore)), 1.0);
                PredicateMargins.ObserveScaled(MarginSite.OffenseWindowRank, qb.PlayerId.Value,
                    score, bestScore, rankScale);
            }
            if (score > bestScore)
            {
                bestScore = score;
                bestSeparation = sep;
                chosen = back;
            }
        }

        return chosen;
    }

    private static void AnalyzePocketPressure(
        MatchSnapshot previous,
        PlayerSnapshot qb,
        out PlayerSnapshot? nearestRusher,
        out float nearestDistance,
        out float effectivePressure,
        out float leftEdgeThreat,
        out float rightEdgeThreat,
        out float interiorThreat,
        out bool trapped)
    {
        Vector2 qbPos = Planar(qb);
        nearestRusher = null;
        nearestDistance = 100f;
        effectivePressure = 100f;
        leftEdgeThreat = 0f;
        rightEdgeThreat = 0f;
        interiorThreat = 0f;
        int closeRushers = 0;
        bool leftBlocked = false;
        bool rightBlocked = false;

        foreach (PlayerSnapshot def in previous.Players)
        {
            if (def.TeamId == qb.TeamId)
            {
                continue;
            }

            Vector2 dPos = Planar(def);
            Vector2 toQb = qbPos - dPos;
            float dist = toQb.Length();
            if (dist < nearestDistance)
            {
                nearestDistance = dist;
                nearestRusher = def;
            }

            if (dist > 8.5f)
            {
                continue;
            }

            Vector2 dVel = PlanarVel(def);
            float closing = dist > 0.05f ? MathF.Max(0f, Vector2.Dot(dVel, toQb / dist)) : 0f;
            // Time-adjusted effective pressure distance (scaled realistically so rushers genuinely enter the
            // 2.5m pocket pressure zone before/during release rather than triggering early checkdowns at 3.8m)
            float eff = dist - closing * 0.12f;
            if (eff < effectivePressure)
            {
                effectivePressure = eff;
            }

            float threat = Math.Clamp((6.0f - eff) / 6.0f, 0f, 1f);
            float dy = dPos.Y - qbPos.Y;
            if (MathF.Abs(dy) <= 1.85f)
            {
                interiorThreat = MathF.Max(interiorThreat, threat);
            }
            else if (dy > 1.85f)
            {
                leftEdgeThreat = MathF.Max(leftEdgeThreat, threat);
                if (dist < 3.0f)
                {
                    leftBlocked = true;
                }
            }
            else
            {
                rightEdgeThreat = MathF.Max(rightEdgeThreat, threat);
                if (dist < 3.0f)
                {
                    rightBlocked = true;
                }
            }

            if (dist < 2.2f)
            {
                closeRushers++;
            }
        }

        trapped = closeRushers >= 2 || (leftBlocked && rightBlocked && interiorThreat > 0.55f);
    }

    /// <summary>
    /// Seconds until the soonest defender who is closing on the quarterback with no blocker engaged on him and no
    /// offensive player in his lane arrives at his closing speed; 100 s when there is none. Reads only committed
    /// positions and engagements.
    /// </summary>
    private static float FreeRusherArrivalSeconds(MatchSnapshot previous, PlayerSnapshot qb)
    {
        Vector2 qbPos = Planar(qb);
        float soonest = 100f;
        foreach (PlayerSnapshot defender in previous.Players)
        {
            if (defender.TeamId == qb.TeamId)
            {
                continue;
            }

            Vector2 position = Planar(defender);
            Vector2 toQb = qbPos - position;
            float distance = toQb.Length();
            if (distance > FreeRusherScanMeters || distance < 0.05f)
            {
                continue;
            }

            float closing = Vector2.Dot(PlanarVel(defender), toQb / distance);
            if (closing < FreeRusherClosingSpeed || distance / closing >= soonest ||
                IsEngagedDefender(previous, defender.PlayerId) || HasBlockerInLane(previous, qb, position, qbPos))
            {
                continue;
            }

            soonest = distance / closing;
        }

        return soonest;
    }

    private static bool IsEngagedDefender(MatchSnapshot previous, PlayerId defender)
    {
        if (previous.Contact is { } contact)
        {
            foreach (EngagementSnapshot engagement in contact.Engagements)
            {
                if (engagement.Defender == defender)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsEngagedBlocker(MatchSnapshot previous, PlayerId blocker)
    {
        if (previous.Contact is { } contact)
        {
            foreach (EngagementSnapshot engagement in contact.Engagements)
            {
                if (engagement.Blocker == blocker)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool HasBlockerInLane(MatchSnapshot previous, PlayerSnapshot qb, Vector2 rusher, Vector2 qbPos)
    {
        Vector2 lane = qbPos - rusher;
        float lengthSquared = lane.LengthSquared();
        foreach (PlayerSnapshot teammate in previous.Players)
        {
            if (teammate.TeamId != qb.TeamId || teammate.PlayerId == qb.PlayerId)
            {
                continue;
            }

            Vector2 offset = Planar(teammate) - rusher;
            float along = Math.Clamp(Vector2.Dot(offset, lane) / lengthSquared, 0f, 1f);
            if (Vector2.DistanceSquared(Planar(teammate), rusher + lane * along) <= FreeRusherLaneMeters * FreeRusherLaneMeters &&
                along < 0.9f)
            {
                return true;
            }
        }

        return false;
    }

    private static MoveIntent PocketPresence(
        Vector2 qbPos,
        PlayerSnapshot? nearestRusher,
        float leftEdgeThreat,
        float rightEdgeThreat,
        float interiorThreat,
        out DecisionReason reason,
        out Vector2 aimPoint)
    {
        float moveX = 0f;
        float moveY = 0f;
        reason = DecisionReason.PocketSlide;

        // Climb UP into a clean pocket when edge rushers are squeezing outside but interior is clear!
        if ((leftEdgeThreat > 0.45f || rightEdgeThreat > 0.45f) && interiorThreat < 0.45f && qbPos.X < -4.2f)
        {
            moveX = 0.42f;
            moveY = (rightEdgeThreat - leftEdgeThreat) * 0.32f;
            reason = DecisionReason.PocketClimb;
        }
        else if (interiorThreat > 0.40f && nearestRusher is not null)
        {
            // Slide laterally away from interior rusher while keeping eyes downfield
            float offset = qbPos.Y - Planar(nearestRusher).Y;
            float side = offset >= 0f ? 1f : -1f;
            // Bias slightly back if interior rusher is right in QB's face
            moveX = interiorThreat > 0.70f && qbPos.X > -9.0f ? -0.35f : 0f;
            moveY = side * 0.42f;
            reason = DecisionReason.PocketSlide;
        }
        else if (MathF.Abs(leftEdgeThreat - rightEdgeThreat) > 0.20f)
        {
            moveY = (rightEdgeThreat - leftEdgeThreat) * 0.28f;
            reason = DecisionReason.PocketSlide;
        }

        aimPoint = qbPos + new Vector2(moveX * 2f, moveY * 2f);
        return new MoveIntent(Axis(moveX), Axis(moveY), Sprint: false, KeepFacing: true);
    }

    private static bool TryFindEscapeLane(
        MatchSnapshot previous,
        Vector2 qbPos,
        out Vector2 bestEscape,
        out float bestClearance)
    {
        ReadOnlySpan<Vector2> candidates =
        [
            new Vector2(qbPos.X + 5.0f, qbPos.Y + 4.5f),
            new Vector2(qbPos.X + 5.0f, qbPos.Y - 4.5f),
            new Vector2(qbPos.X + 6.0f, qbPos.Y),
            new Vector2(qbPos.X + 1.5f, qbPos.Y + 6.5f),
            new Vector2(qbPos.X + 1.5f, qbPos.Y - 6.5f)
        ];

        bestEscape = qbPos + Vector2.UnitX * 5f;
        bestClearance = 0f;
        bool found = false;

        foreach (Vector2 target in candidates)
        {
            if (MathF.Abs(target.Y) > SidelineAvoidanceMeters)
            {
                continue;
            }

            Vector2 dir = Vector2.Normalize(target - qbPos);
            float minClearance = 12f;
            foreach (PlayerSnapshot def in previous.Players)
            {
                if (def.TeamId.Value == 1)
                {
                    continue;
                }

                Vector2 rel = Planar(def) - qbPos;
                float along = Vector2.Dot(rel, dir);
                if (along < -0.5f || along > 7.0f)
                {
                    continue;
                }

                float perp = MathF.Abs(rel.X * dir.Y - rel.Y * dir.X);
                if (perp < minClearance)
                {
                    minClearance = perp;
                }
            }

            if (minClearance > bestClearance)
            {
                bestClearance = minClearance;
                bestEscape = target;
                found = true;
            }
        }

        return found;
    }

    private static float NearestOpponentDistance(MatchSnapshot previous, PlayerSnapshot self, Vector2 position)
    {
        float best = 100f;
        foreach (PlayerSnapshot candidate in previous.Players)
        {
            if (candidate.TeamId == self.TeamId)
            {
                continue;
            }

            float d = Vector2.Distance(position, Planar(candidate));
            if (d < best)
            {
                best = d;
            }
        }

        return best;
    }

    private static PlayAssignment? FindAssignment(PlayDefinition definition, int slot)
    {
        foreach (PlayAssignment assignment in definition.Assignments)
        {
            if (assignment.Slot == slot)
            {
                return assignment;
            }
        }

        return null;
    }

    private static PlaySlot? FindSlot(PlayDefinition definition, int slot)
    {
        foreach (PlaySlot candidate in definition.Slots)
        {
            if (candidate.Slot == slot)
            {
                return candidate;
            }
        }

        return null;
    }

    private static PlayerSnapshot RequirePlayer(MatchSnapshot previous, int playerId) =>
        FindPlayer(previous, playerId) ??
        throw new ArgumentException("The committed snapshot does not contain the planned player.", nameof(previous));

    private static PlayerSnapshot? FindPlayer(MatchSnapshot previous, int playerId)
    {
        foreach (PlayerSnapshot player in previous.Players)
        {
            if (player.PlayerId.Value == playerId)
            {
                return player;
            }
        }

        return null;
    }

    private static Vector2 Planar(PlayerSnapshot player) =>
        new(player.PositionMeters.X, player.PositionMeters.Y);

    private static Vector2 PlanarVel(PlayerSnapshot player) =>
        new(player.VelocityMetersPerSecond.X, player.VelocityMetersPerSecond.Y);

    private static float Axis(float value) => value == 0f ? 0f : Math.Clamp(value, -1f, 1f);
}
