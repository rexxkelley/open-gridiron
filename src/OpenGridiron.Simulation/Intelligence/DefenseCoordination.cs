// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;

namespace OpenGridiron.Simulation.Intelligence;

/// <summary>
/// Coordinated 11v11 defensive intelligence: help-relative man leverage and cut recovery, authentic Cover 1/2/3
/// zone landmarks and seam handoffs, coordinated pass-rush lanes/moves/stunts, gap-disciplined run fits with
/// edge force and backside contain, and bounded reaction-gated ball breaking. Strictly reads committed snapshot
/// geometry, observable pre-snap formation, and the defense's own slots/assignments (never opposing play data).
/// </summary>
internal static class DefenseCoordination
{
    private const float BreakReactionLagSeconds = 0.12f;
    // While the break lag runs, the defender carries only part of the receiver's new lateral speed.
    private const float BreakVelocityLagPerSecond = 4f;
    private const float ShadowClosingPerSecond = 2.2f;
    private const float ShadowStillMetersPerSecond = 0.15f;
    private const float ZoneDepthReach = 0.6f;
    private const float ManSpacingMeters = 0.9f;
    private const int OffenseCount = 11;
    private const int QuarterbackSlot = 0;
    private const float TackleCommitRadiusMeters = 2.45f;
    private const float FullFieldTackleCommitRadiusMeters = 2.75f;
    private const float LooseBallRecoverRadiusMeters = 10f;
    private const float FieldMaxX = 48.0f;
    private const float FullFieldMaxX = 112.0f;
    private const float FieldMaxY = 23.0f;
    private const float PlanarEpsilon = 0.0001f;
    // Run-action (play-action) read: when the backfield action starts to show and how long it holds a defender.
    private const int RunActionFirstTick = 6;
    private const int RunActionMinimumEndTick = 40;
    private const float RunActionAwarenessReadTicks = 60f;
    private const float RunActionQuarterbackDriftMeters = 2.6f;
    private const float RunActionBackfieldMeters = -2.5f;
    private const float RunActionMeshWidthMeters = 2.25f;
    private const float RunActionLinebackerFloorMeters = 1.6f;
    // A down lineman reading run holds no deeper into the backfield than this, just past the line.
    private const float RunActionLineHoldMeters = 0.3f;
    private const float RunActionSafetyFloorMeters = 5f;

    internal static DefenseIntent PlanForPlay(
        PlayAssignment assignment,
        PlaySlot slot,
        PlaySlot[] rosterSlots,
        PlayAssignment[] rosterAssignments,
        Vector2[] initialOffenseAlignments,
        MatchSnapshot previous,
        int playerSlot,
        CoverageShell shell,
        int tick,
        ulong seed,
        PlayerPhysicalProperties physical,
        PlayerIntelligenceProfile profile,
        float dt,
        out PlayerDecisionDiagnostic diagnostic,
        bool fullField = false,
        (float MinY, float MaxY)? deepZoneLane = null,
        bool tippedPass = false)
    {
        PlayerSnapshot self = previous.Players[playerSlot];
        Vector2 selfPos = Planar(self.PositionMeters);
        BallSnapshot ball = previous.Passing!.Ball;
        PlayerSnapshot? carrier = ball.Owner is { } owner ? FindPlayer(previous, owner.Value) : null;
        bool opponentHasBall = carrier is not null && carrier.TeamId != self.TeamId;

        // 1. Loose or Grounded Ball Recovery
        if (ball.Phase is BallPhase.Loose or BallPhase.Grounded)
        {
            Vector2 ballPos = Planar(ball.PositionMeters);
            float ballDist = Vector2.Distance(selfPos, ballPos);
            if (ballDist <= LooseBallRecoverRadiusMeters || assignment.Kind is AssignmentKind.Pursue or AssignmentKind.Rush)
            {
                diagnostic = new PlayerDecisionDiagnostic(
                    self.PlayerId, DecisionReason.LooseBallRecover, null, ballPos, 1f, ballDist, 0f);
                return new DefenseIntent(DriveToward(selfPos, ballPos), ContactIntent.Recover());
            }
        }

        // 2. Bounded In-Flight Pass Break (reaction-delay & proximity/vision gated)
        bool coverage = assignment.Kind is AssignmentKind.ManCover or AssignmentKind.ZoneCover or AssignmentKind.Pursue;
        if (ball.Phase == BallPhase.InFlight && (coverage || tippedPass))
        {
            long flightTicks = previous.Tick.Value - previous.Passing.PhaseStartedTick.Value;
            int reactionDelay = fullField
                ? Math.Clamp((int)MathF.Round(7f - 5f * profile.ReactionSpeed), 2, 7)
                : Math.Clamp((int)MathF.Round(10f - 6f * profile.ReactionSpeed), 3, 10);
            if (flightTicks >= reactionDelay)
            {
                float maxBreakRange = !coverage ? ReceiverRoutes.TippedPassPursuitRangeMeters : fullField
                    ? (slot.Role == PositionRole.Safety ? 15.0f : 11.5f)
                    : (slot.Role == PositionRole.Safety ? 11.5f : 8.5f);
                Vector2 ballPlanar = Planar(ball.PositionMeters);
                float distToBall = Vector2.Distance(selfPos, ballPlanar);
                if (distToBall <= maxBreakRange &&
                    ReceiverRoutes.InterceptWithTime(ball, self, physical, dt,
                        fallbackReachMeters: tippedPass ? 3.6f : 2.8f) is { } intercept)
                {
                    Vector2 intercept2 = Planar(intercept.Point);
                    float interceptDist = Vector2.Distance(selfPos, intercept2);
                    if (interceptDist <= maxBreakRange)
                    {
                        diagnostic = new PlayerDecisionDiagnostic(
                            self.PlayerId, DecisionReason.BreakOnBall, null, intercept2, 1f, interceptDist, 0f);
                        return new DefenseIntent(DriveToward(selfPos, intercept2), default);
                    }
                }
            }
        }

        // 3. Live Run / Scramble / YAC Recognition (strictly from observable ball-carrier & OL hat geometry!)
        if (opponentHasBall && IsLiveRunOrYac(previous, initialOffenseAlignments, carrier!, ball, tick))
        {
            return PlanRunFitAndPursuit(
                assignment, slot, rosterSlots, previous, self, carrier!, tick, seed, profile, fullField, out diagnostic);
        }

        // 4. Pass / Base Play Execution by Assignment
        if (assignment.Kind == AssignmentKind.Rush)
        {
            if (TryPlanLineRunActionRead(slot, initialOffenseAlignments, previous, self, ball, tick, profile, fullField,
                    out DefenseIntent lineRead, out diagnostic))
            {
                return lineRead;
            }

            return PlanPassRush(
                assignment, slot, rosterSlots, rosterAssignments, previous, self, carrier, tick, seed, profile, fullField,
                out diagnostic);
        }

        if (assignment.Kind == AssignmentKind.Contain)
        {
            return PlanContainSpy(assignment, slot, previous, self, carrier, ball, profile, out diagnostic);
        }

        if (assignment.Kind == AssignmentKind.Pursue)
        {
            return PlanPursueRead(assignment, slot, previous, self, carrier, ball, out diagnostic);
        }

        // Man vs Zone coverage: only convert ZoneCover to ManCover when shell == Man AND ZoneCenter is zero
        // (preserves Cover 1 deep post safety AND Cover 1 underneath hook/robber LBs with authored landmarks!)
        bool executeMan = assignment.Kind == AssignmentKind.ManCover ||
            (assignment.Kind == AssignmentKind.ZoneCover && shell == CoverageShell.Man &&
             slot.Role != PositionRole.Safety && assignment.ZoneCenter == Vector2.Zero);

        if (!executeMan && assignment.Kind == AssignmentKind.ZoneCover &&
            TryPlanRunActionRead(assignment, slot, initialOffenseAlignments, previous, self, ball, tick, profile,
                fullField, out DefenseIntent runActionRead, out diagnostic))
        {
            return runActionRead;
        }

        if (executeMan)
        {
            return PlanManCoverage(
                assignment, slot, rosterSlots, rosterAssignments, initialOffenseAlignments,
                previous, self, ball, shell, tick, seed, profile, physical, fullField, out diagnostic);
        }

        return PlanZoneCoverage(
            assignment, slot, initialOffenseAlignments, previous, self, ball, shell, tick, seed, profile, physical,
            fullField, out diagnostic, deepZoneLane);
    }

    internal static bool IsLiveRunOrYac(
        MatchSnapshot previous, Vector2[] initialOffenseAlignments, PlayerSnapshot carrier, BallSnapshot ball, int tick)
    {
        if (ball.Phase is not (BallPhase.Possessed or BallPhase.Preparing))
        {
            return false;
        }

        // Any non-QB offensive player holding the ball is a live RB run or post-catch YAC!
        if (carrier.PlayerId.Value != 1)
        {
            return true;
        }

        // Quarterback carrying downhill (draw/scramble burst) OR swinging outside on a sweep
        Vector2 pos = Planar(carrier.PositionMeters);
        Vector2 vel = Planar(carrier.VelocityMetersPerSecond);
        if (pos.X >= -4.2f && vel.X >= 2.2f)
        {
            return true;
        }

        if (pos.X >= -1.5f && vel.X >= 1.0f)
        {
            return true;
        }

        if (pos.X >= -0.5f)
        {
            return true;
        }

        if (MathF.Abs(pos.Y) >= 1.5f && MathF.Abs(vel.Y) >= 2.8f && vel.X >= 0.6f)
        {
            return true;
        }

        // Observable OL "low-hat" run-drive key: after ~0.33s read reaction, if >= 3 interior offensive linemen
        // fire forward past their pre-snap LOS alignment (unlike a pass set or QB draw sell), defense reads run!
        if (tick >= 20)
        {
            int forwardLinemen = 0;
            for (int slot = 1; slot < initialOffenseAlignments.Length && slot < previous.Players.Count; slot++)
            {
                Vector2 initial = initialOffenseAlignments[slot];
                if (MathF.Abs(initial.Y) > 3.4f || initial.X < -1.0f)
                {
                    continue;
                }

                PlayerSnapshot p = previous.Players[slot];
                if (p.PositionMeters.X > initial.X + 0.55f || p.VelocityMetersPerSecond.X > 1.5f)
                {
                    forwardLinemen++;
                }
            }

            if (forwardLinemen >= 3)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Second-level run-action read. An underneath zone linebacker or a box safety keys the backfield: while a back
    /// is visibly running the mesh or downhill with the quarterback still at the exchange, he steps downhill to fit
    /// the run before he trusts his drop. The read window shrinks with awareness (and so with AI difficulty), ends
    /// under two seconds after the snap or as soon as the quarterback leaves the exchange, and reads only committed
    /// geometry, so a play-action fake and a real handoff look identical until the ball is (or is not) handed off.
    /// </summary>
    private static bool TryPlanRunActionRead(
        PlayAssignment assignment,
        PlaySlot slot,
        Vector2[] initialOffenseAlignments,
        MatchSnapshot previous,
        PlayerSnapshot self,
        BallSnapshot ball,
        int tick,
        PlayerIntelligenceProfile profile,
        bool fullField,
        out DefenseIntent intent,
        out PlayerDecisionDiagnostic diagnostic)
    {
        intent = default;
        diagnostic = default;
        bool underneath = assignment.ZoneCenter.X < 10f && assignment.DepthMeters < 11f;
        bool keysBackfield = slot.Role == PositionRole.Linebacker ||
            (slot.Role == PositionRole.Safety && underneath);
        if (!keysBackfield || !underneath ||
            RunActionBack(initialOffenseAlignments, previous, ball, tick, profile) is not { } runner)
        {
            return false;
        }

        Vector2 selfPos = Planar(self.PositionMeters);
        Vector2 backPos = Planar(runner.PositionMeters);
        bool safety = slot.Role == PositionRole.Safety;
        float floor = safety ? RunActionSafetyFloorMeters : RunActionLinebackerFloorMeters;
        Vector2 aim = ClampField(new Vector2(
            MathF.Max(floor, selfPos.X - 2.5f),
            selfPos.Y + (backPos.Y - selfPos.Y) * 0.2f), fullField);
        diagnostic = new PlayerDecisionDiagnostic(
            self.PlayerId, DecisionReason.RunGapFit, runner.PlayerId, aim, 0.5f,
            Vector2.Distance(selfPos, backPos), 0f);
        intent = new DefenseIntent(Seek(selfPos, aim, safety ? 0.55f : 0.8f, allowSprint: false), default);
        return true;
    }

    /// <summary>
    /// A down lineman reads the same run action: while the back shows run and the quarterback is still at the
    /// exchange, he plays his gap at the line instead of rushing upfield, and starts his rush once he reads pass.
    /// This is the pass rush a play-action fake buys; a real handoff looks identical until the exchange.
    /// </summary>
    private static bool TryPlanLineRunActionRead(
        PlaySlot slot,
        Vector2[] initialOffenseAlignments,
        MatchSnapshot previous,
        PlayerSnapshot self,
        BallSnapshot ball,
        int tick,
        PlayerIntelligenceProfile profile,
        bool fullField,
        out DefenseIntent intent,
        out PlayerDecisionDiagnostic diagnostic)
    {
        intent = default;
        diagnostic = default;
        if (slot.Role is not (PositionRole.End or PositionRole.DefensiveTackle) ||
            RunActionBack(initialOffenseAlignments, previous, ball, tick, profile) is not { } runner)
        {
            return false;
        }

        Vector2 selfPos = Planar(self.PositionMeters);
        Vector2 backPos = Planar(runner.PositionMeters);
        Vector2 aim = ClampField(new Vector2(
            MathF.Min(selfPos.X, RunActionLineHoldMeters),
            selfPos.Y + (backPos.Y - selfPos.Y) * 0.2f), fullField);
        diagnostic = new PlayerDecisionDiagnostic(
            self.PlayerId, DecisionReason.RunGapFit, runner.PlayerId, aim, 0.5f,
            Vector2.Distance(selfPos, backPos), 0f);
        intent = new DefenseIntent(Seek(selfPos, aim, 0.8f, allowSprint: false), default);
        return true;
    }

    /// <summary>
    /// The back showing run while the quarterback is still at the exchange and the defender's read window is open;
    /// null once the ball leaves the quarterback, he drifts off the exchange, or the defender has read pass.
    /// </summary>
    private static PlayerSnapshot? RunActionBack(
        Vector2[] initialOffenseAlignments, MatchSnapshot previous, BallSnapshot ball, int tick,
        PlayerIntelligenceProfile profile)
    {
        if (tick < RunActionFirstTick || tick >= RunActionReadEndTick(profile) ||
            ball.Phase != BallPhase.Possessed || ball.Owner is not { Value: QuarterbackSlot + 1 } ||
            initialOffenseAlignments.Length <= QuarterbackSlot)
        {
            return null;
        }

        PlayerSnapshot? passer = FindPlayer(previous, QuarterbackSlot + 1);
        if (passer is null ||
            Vector2.Distance(Planar(passer.PositionMeters), initialOffenseAlignments[QuarterbackSlot]) >
            RunActionQuarterbackDriftMeters)
        {
            return null;
        }

        return FindRunActionBack(previous, initialOffenseAlignments, passer);
    }

    /// <summary>
    /// The tick after which a defender stops keying the run action: an aware defender reads pass quickly, a raw one
    /// keeps biting on the backfield flow.
    /// </summary>
    internal static int RunActionReadEndTick(PlayerIntelligenceProfile profile) =>
        RunActionMinimumEndTick + (int)MathF.Round(
            RunActionAwarenessReadTicks * (1f - Math.Clamp(profile.Awareness, 0f, 1f)));

    /// <summary>
    /// The back showing run: a backfield player behind the line, moving downhill near the mesh, or crossing the
    /// quarterback at the mesh. Ties resolve to the lowest roster slot.
    /// </summary>
    private static PlayerSnapshot? FindRunActionBack(
        MatchSnapshot previous, Vector2[] initialOffenseAlignments, PlayerSnapshot passer)
    {
        Vector2 passerPos = Planar(passer.PositionMeters);
        for (int slot = 1; slot < initialOffenseAlignments.Length && slot < OffenseCount; slot++)
        {
            if (initialOffenseAlignments[slot].X > RunActionBackfieldMeters)
            {
                continue;
            }

            PlayerSnapshot? back = FindPlayer(previous, slot + 1);
            if (back is null || back.TeamId != passer.TeamId)
            {
                continue;
            }

            Vector2 position = Planar(back.PositionMeters);
            Vector2 velocity = Planar(back.VelocityMetersPerSecond);
            if (position.X > 0.3f || velocity.Length() < 1.8f)
            {
                continue;
            }

            bool downhill = velocity.X >= 1.2f && MathF.Abs(position.Y - passerPos.Y) <= RunActionMeshWidthMeters;
            bool crossingMesh = Vector2.Distance(position, passerPos) <= 2f && MathF.Abs(velocity.Y) >= 1.8f;
            if (downhill || crossingMesh)
            {
                return back;
            }
        }

        return null;
    }

    private static DefenseIntent PlanRunFitAndPursuit(
        PlayAssignment assignment,
        PlaySlot slot,
        PlaySlot[] rosterSlots,
        MatchSnapshot previous,
        PlayerSnapshot self,
        PlayerSnapshot carrier,
        int tick,
        ulong seed,
        PlayerIntelligenceProfile profile,
        bool fullField,
        out PlayerDecisionDiagnostic diagnostic)
    {
        Vector2 selfPos = Planar(self.PositionMeters);
        Vector2 carrierPos = Planar(carrier.PositionMeters);
        Vector2 carrierVel = Planar(carrier.VelocityMetersPerSecond);
        float dist = Vector2.Distance(selfPos, carrierPos);
        bool engaged = IsEngaged(previous, self.PlayerId);
        // A QB keeper/scramble keeps the existing pocket-escape pursuit. Once another
        // player has the ball, the front fits the runner without treating them as a QB.
        bool fitRunner = carrier.PlayerId.Value != QuarterbackSlot + 1;
        float tackleRadius = fullField ? FullFieldTackleCommitRadiusMeters : TackleCommitRadiusMeters;

        // The fit remains the movement job until the defender has a real contact window.
        // An engaged defender must first clear the blocker, even if the runner is nearby.
        if ((!engaged || !fitRunner) && dist <= tackleRadius)
        {
            Vector2 offset = carrierPos - selfPos;
            float closing = Vector2.Dot(Planar(self.VelocityMetersPerSecond) - carrierVel,
                offset / MathF.Max(0.01f, dist));
            float effort = !fitRunner ? 0f : closing >= 5f && dist < 1.6f ? 0.75f : -0.75f;
            diagnostic = new PlayerDecisionDiagnostic(
                self.PlayerId, DecisionReason.TackleCommit, carrier.PlayerId, carrierPos, 1f, dist, 0f);
            return new DefenseIntent(DriveToward(selfPos, carrierPos), ContactIntent.Tackle(effort));
        }

        // If engaged with a run blocker, sustain initial contact before firing rhythmic shed bursts so
        // run blocking creates real seams while defenders still disengage to make plays.
        bool shedBurst = engaged && tick >= (fitRunner ? 18 : 22) && ((tick + slot.Slot * 5) % 24) < 12;
        ContactIntent shedContact = shedBurst
            ? ContactIntent.Shed(SelectShedTechnique(seed, slot.Slot, tick, isRunDefense: true))
            : default;

        float projectedY = carrierPos.Y + carrierVel.Y * 0.30f;
        bool carrierMovingOutside = MathF.Abs(fitRunner ? projectedY : carrierPos.Y) >
            (fitRunner ? 3.25f : 3.5f) || MathF.Abs(carrierVel.Y) > 1.8f;
        // Use the runner's planted lane until a cut actually changes their projected lane.
        float flowSign = fitRunner && MathF.Abs(projectedY) > 0.85f
            ? MathF.Sign(projectedY)
            : MathF.Abs(carrierVel.Y) > (fitRunner ? 1.8f : 1.2f)
                ? MathF.Sign(carrierVel.Y)
                : MathF.Abs(carrierPos.Y) > 0.8f ? MathF.Sign(carrierPos.Y) : 0f;
        float sideSign = slot.AlignmentMeters.Y >= 0f ? 1f : -1f;
        bool isPlaySide = flowSign == 0f || sideSign == flowSign;

        // Deterministic micro-variance in run fit leverage so run outcomes have authentic cross-seed spread
        float seedJitterY = (SeedUnit(seed, slot.Slot, 0x201) - 0.5f) * 0.45f;

        // A. Edge Force (Play-side DE, or play-side cloud CB/OLB on outside sweep when behind/near LOS)
        bool onEdge = slot.Role == PositionRole.End || (fitRunner && assignment.Kind == AssignmentKind.Contain);
        bool isEdgeForceRole = (onEdge && isPlaySide && carrierPos.X < 5f) ||
            (carrierMovingOutside && isPlaySide && carrierPos.X < 4f &&
             slot.Role is PositionRole.Cornerback or PositionRole.Linebacker &&
             MathF.Abs(slot.AlignmentMeters.Y) >= 4.5f && assignment.ZoneCenter.X < 10f);

        if (isEdgeForceRole && dist > 3.2f)
        {
            // Attack outside shoulder of carrier to turn outside runs/sweeps back inside toward LBs/S!
            float forceSign = flowSign != 0f ? flowSign : sideSign;
            float forceY = fitRunner
                ? forceSign * MathF.Max(MathF.Abs(slot.AlignmentMeters.Y) - 0.35f, projectedY * forceSign + 1.45f)
                : carrierPos.Y + carrierVel.Y * 0.28f + forceSign * 1.45f;
            Vector2 forceAim = ClampField(new Vector2(
                MathF.Max(carrierPos.X + carrierVel.X * 0.28f + 0.5f, -0.5f),
                forceY + seedJitterY), fullField);
            diagnostic = new PlayerDecisionDiagnostic(
                self.PlayerId, DecisionReason.RunForceEdge, carrier.PlayerId, forceAim, 0.9f, dist, 0f);
            return new DefenseIntent(DriveToward(selfPos, forceAim), shedContact);
        }

        // B. Backside Contain / Cutback Spy (Backside DE or backside LB before carrier is well past LOS)
        bool isBacksideContain = !isPlaySide && (fitRunner
            ? carrierPos.X < 3.5f && onEdge
            : carrierPos.X < 2.5f &&
              (onEdge || (slot.Role == PositionRole.Linebacker && MathF.Abs(slot.AlignmentMeters.Y) >= 2f)));

        if (isBacksideContain)
        {
            // Track slightly behind carrier's hip on backside so cutbacks get stonewalled
            float spyY = fitRunner
                ? sideSign * Math.Clamp(MathF.Abs(slot.AlignmentMeters.Y) - 0.6f, 2.1f, 8f) + seedJitterY
                : Math.Clamp(carrierPos.Y - flowSign * 2.2f + seedJitterY, -14f, 14f);
            Vector2 spyAim = ClampField(new Vector2(
                MathF.Max(carrierPos.X + 0.3f, 0.2f),
                spyY), fullField);
            diagnostic = new PlayerDecisionDiagnostic(
                self.PlayerId, DecisionReason.RunCutbackSpy, carrier.PlayerId, spyAim, 0.8f, dist, 0f);
            return new DefenseIntent(Seek(selfPos, spyAim, maximumMagnitude: 0.92f, allowSprint: dist > 4f), shedContact);
        }

        // Interior linemen stay in their assigned gap even during a shed. The linebackers
        // scrape over the front at a separate depth and trail by their original lane.
        if ((slot.Role == PositionRole.DefensiveTackle || (!fitRunner && slot.Role == PositionRole.Linebacker)) &&
            carrierPos.X < 4.5f)
        {
            float gapCenter = slot.AlignmentMeters.Y;
            float lead = Math.Clamp(dist / 8.0f, 0.08f, 0.34f);
            float gapBias = slot.Role == PositionRole.DefensiveTackle ? 0.22f : 0.14f;
            float gapX = fitRunner ? Math.Clamp(carrierPos.X + carrierVel.X * 0.20f, -1.4f, 4.5f)
                : MathF.Max(carrierPos.X + carrierVel.X * lead, selfPos.X - 3.5f);
            float gapY = fitRunner ? Math.Clamp(projectedY, gapCenter - 0.65f, gapCenter + 0.65f)
                : (carrierPos.Y + carrierVel.Y * lead) * (1f - gapBias) + gapCenter * gapBias;
            Vector2 gapAim = ClampField(new Vector2(gapX, gapY + seedJitterY), fullField);
            diagnostic = new PlayerDecisionDiagnostic(
                self.PlayerId, DecisionReason.RunGapFit, carrier.PlayerId, gapAim, 0.85f, dist, 0f);
            return new DefenseIntent(DriveToward(selfPos, gapAim), shedContact);
        }

        if (slot.Role == PositionRole.Linebacker && carrierPos.X < 4.5f)
        {
            float scrapeY = projectedY + Math.Clamp(slot.AlignmentMeters.Y * 0.46f, -2.3f, 2.3f);
            Vector2 scrapeAim = ClampField(new Vector2(
                MathF.Max(carrierPos.X + carrierVel.X * 0.3f + 0.65f, 1.65f),
                scrapeY + seedJitterY), fullField);
            diagnostic = new PlayerDecisionDiagnostic(
                self.PlayerId, DecisionReason.PursuitIntercept, carrier.PlayerId, scrapeAim, 0.85f, dist, 0f);
            return new DefenseIntent(DriveToward(selfPos, scrapeAim), shedContact);
        }

        // Leverage-aware pursuit (secondary and once the runner has cleared the front).
        // Use a realistic intercept lead proportional to closing time so safeties and play-side corners cut
        // off outside runs and interior creases instead of trailing behind the carrier.
        float pursuitLead = fullField
            ? Math.Clamp(dist / 8.2f, 0.08f, 1.35f) * (0.85f + 0.30f * profile.Vision)
            : Math.Clamp(dist / 7.2f, 0.10f, 0.58f) * (0.85f + 0.30f * profile.Vision);
        float angleBiasX = carrierVel.X > 1.5f && selfPos.X < carrierPos.X + 4f ? 1.35f : 0.45f;
        float outsideCapY = carrierMovingOutside && isPlaySide && slot.Role is PositionRole.Safety or PositionRole.Cornerback
            ? flowSign * 0.95f
            : 0f;
        Vector2 intercept = ClampField(
            carrierPos + carrierVel * pursuitLead + new Vector2(angleBiasX, outsideCapY + seedJitterY * 0.5f), fullField);
        diagnostic = new PlayerDecisionDiagnostic(
            self.PlayerId, DecisionReason.PursuitIntercept, carrier.PlayerId, intercept, 0.75f, dist, 0f);
        return new DefenseIntent(DriveToward(selfPos, intercept), shedContact);
    }

    private static DefenseIntent PlanPassRush(
        PlayAssignment assignment,
        PlaySlot slot,
        PlaySlot[] rosterSlots,
        PlayAssignment[] rosterAssignments,
        MatchSnapshot previous,
        PlayerSnapshot self,
        PlayerSnapshot? carrier,
        int tick,
        ulong seed,
        PlayerIntelligenceProfile profile,
        bool fullField,
        out PlayerDecisionDiagnostic diagnostic)
    {
        Vector2 selfPos = Planar(self.PositionMeters);
        PlayerSnapshot qb = carrier is not null && carrier.TeamId != self.TeamId
            ? carrier
            : previous.Players[QuarterbackSlot];
        Vector2 qbPos = Planar(qb.PositionMeters);
        Vector2 qbVel = Planar(qb.VelocityMetersPerSecond);
        float dist = Vector2.Distance(selfPos, qbPos);

        bool canTackle = carrier is not null && carrier.PlayerId == qb.PlayerId && carrier.TeamId != self.TeamId;
        float tackleRadius = fullField ? FullFieldTackleCommitRadiusMeters : TackleCommitRadiusMeters;
        if (canTackle && dist <= tackleRadius)
        {
            diagnostic = new PlayerDecisionDiagnostic(
                self.PlayerId, DecisionReason.TackleCommit, qb.PlayerId, qbPos, 1f, dist, 0f);
            return new DefenseIntent(DriveToward(selfPos, qbPos), ContactIntent.Tackle());
        }

        bool engaged = IsEngaged(previous, self.PlayerId);
        // Work hand-fighting leverage before firing rhythmic pass-rush moves (Bull/Rip/Speed) so pockets form
        // and collapse realistically over 1.8-3.0s instead of shedding on tick 1 or deadlocking forever.
        bool passShedBurst = engaged && (fullField
            ? tick >= 8 && ((tick + slot.Slot * 7) % 14) < 13
            : tick >= 14 && ((tick + slot.Slot * 7) % 18) < 15);
        ContactIntent rushContact = passShedBurst
            ? ContactIntent.Shed(SelectShedTechnique(seed, slot.Slot, tick, isRunDefense: false))
            : default;

        Vector2 entry = assignment.ZoneCenter;
        if (entry.X is >= -5f and < 0f && MathF.Abs(entry.Y) <= 15f &&
            selfPos.X > entry.X + 0.25f && tick <= 50)
        {
            diagnostic = new PlayerDecisionDiagnostic(
                self.PlayerId, DecisionReason.RushLaneTrack, qb.PlayerId, entry, 0.95f, dist, 0f);
            return new DefenseIntent(DriveToward(selfPos, entry), rushContact);
        }

        float sideSign = slot.AlignmentMeters.Y >= 0f ? 1f : -1f;
        float seedLaneOffset = (SeedUnit(seed, slot.Slot, 0x303) - 0.5f) * 0.55f;

        // Deterministic TE/ET stunt exchange on ~25% of seeds on one chosen side (ticks 4..34)
        bool stuntActive = ((SeedHash(seed, 0x5701) & 3UL) == 0UL) && tick is >= 4 and <= 34;
        float stuntSide = ((SeedHash(seed, 0x5702) & 1UL) == 0UL) ? 1f : -1f;
        if (stuntActive && MathF.Sign(slot.AlignmentMeters.Y) == stuntSide &&
            slot.Role is PositionRole.End or PositionRole.DefensiveTackle)
        {
            Vector2 stuntAim;
            if (slot.Role == PositionRole.End)
            {
                // End crashes inside through B/A gap to occupy guard and open outside loop
                stuntAim = new Vector2(qbPos.X + 1.5f, stuntSide * 0.9f);
            }
            else
            {
                // DT loops outside around the offensive tackle's hip toward the QB!
                stuntAim = selfPos.X > -1.2f
                    ? new Vector2(-1.6f, stuntSide * 4.4f)
                    : qbPos + qbVel * 0.16f;
            }

            diagnostic = new PlayerDecisionDiagnostic(
                self.PlayerId, DecisionReason.RushStuntExchange, qb.PlayerId, stuntAim, 0.95f, dist, 0f);
            return new DefenseIntent(DriveToward(selfPos, stuntAim), rushContact);
        }

        // Edge Rusher: tight speed/contain arc around offensive tackle before bending hard to QB depth
        if (slot.Role == PositionRole.End)
        {
            Vector2 aim;
            if (selfPos.X > -1.0f && dist > 3.2f)
            {
                float arcOffset = fullField ? 0.45f : 0.15f;
                float arcWidth = MathF.Max(MathF.Abs(slot.AlignmentMeters.Y) - arcOffset, 2.75f) + seedLaneOffset * 0.6f;
                aim = new Vector2(-1.6f, sideSign * arcWidth);
            }
            else
            {
                float lead = Math.Clamp(dist / 8.5f, 0.05f, 0.25f);
                aim = qbPos + qbVel * lead;
            }

            DecisionReason reason = engaged ? DecisionReason.RushShedMove : DecisionReason.RushEdgeContain;
            diagnostic = new PlayerDecisionDiagnostic(
                self.PlayerId, reason, qb.PlayerId, aim, 0.9f, dist, 0f);
            return new DefenseIntent(DriveToward(selfPos, aim), rushContact);
        }

        // Interior DL or Blitzing LB/DB: attack rush lane cleanly with closing lead
        float rushLead = Math.Clamp(dist / 8.0f, 0.05f, 0.30f);
        Vector2 target = qbPos + qbVel * rushLead;
        // Maintain gap lane early for DTs; blitzing LBs/DBs fire downhill directly toward QB!
        if (slot.Role == PositionRole.DefensiveTackle && tick < 20 && selfPos.X > -0.8f)
        {
            float gapY = slot.AlignmentMeters.Y * 0.85f + seedLaneOffset;
            target = new Vector2(qbPos.X + 0.5f, Math.Clamp(gapY, -5.5f, 5.5f));
        }

        DecisionReason interiorReason = engaged ? DecisionReason.RushShedMove : DecisionReason.RushLaneTrack;
        diagnostic = new PlayerDecisionDiagnostic(
            self.PlayerId, interiorReason, qb.PlayerId, target, 0.85f, dist, 0f);
        return new DefenseIntent(DriveToward(selfPos, target), rushContact);
    }

    private static DefenseIntent PlanManCoverage(
        PlayAssignment assignment,
        PlaySlot slot,
        PlaySlot[] rosterSlots,
        PlayAssignment[] rosterAssignments,
        Vector2[] initialOffenseAlignments,
        MatchSnapshot previous,
        PlayerSnapshot self,
        BallSnapshot ball,
        CoverageShell shell,
        int tick,
        ulong seed,
        PlayerIntelligenceProfile profile,
        PlayerPhysicalProperties physical,
        bool fullField,
        out PlayerDecisionDiagnostic diagnostic)
    {
        Vector2 selfPos = Planar(self.PositionMeters);
        PlayerSnapshot? receiver = ResolveManTarget(assignment, initialOffenseAlignments, previous, self);
        if (receiver is null)
        {
            diagnostic = new PlayerDecisionDiagnostic(self.PlayerId, DecisionReason.None, null, selfPos);
            return default;
        }

        Vector2 recPos = Planar(receiver.PositionMeters);
        Vector2 recVel = Planar(receiver.VelocityMetersPerSecond);
        float sep = Vector2.Distance(selfPos, recPos);

        // Determine whether defense has deep middle post help (e.g., Cover 1 FS)
        bool hasPostHelp = HasDeepMiddleSafety(rosterSlots, rosterAssignments, slot.Slot);

        // Help-relative leverage:
        // - With inside post safety help (Cover 1): shade slightly outside/over-the-top so inside breaks go to help
        // - Without middle help (Cover 0 / isolated): shade slightly inside/over-the-top to protect the middle
        float sidelineSign = recPos.Y >= 0f ? 1f : -1f;
        float lateralLeverage = hasPostHelp ? sidelineSign * 0.45f : -sidelineSign * 0.50f;

        // Vertical cushion: keep over-the-top cushion early so off-man CBs don't charge downhill at LOS!
        float baseCushionX = fullField
            ? (recPos.X < 4.5f ? 0.85f : 0.28f)
            : (recPos.X < 4.5f ? 1.55f : 0.85f);
        // Scale lead and cut recovery by defender ReactionSpeed (lower reaction => slightly more separation on cuts!)
        float reactionLead = 0.08f + 0.11f * profile.ReactionSpeed;
        float seedMicroY = (SeedUnit(seed, slot.Slot, 0x404) - 0.5f) * 0.25f;

        Vector2 projectedRec = recPos + recVel * reactionLead;
        Vector2 mirrorVelocity = recVel;
        // Detect sharp route cut (large lateral velocity relative to forward velocity)
        bool cutting = MathF.Abs(recVel.Y) > 3.2f && recPos.X > 2.5f;
        if (cutting)
        {
            // A man defender reacts to a break after it happens: across the field he chases where the receiver
            // was rather than where he is going, so crossers, slants and drags gain a step. Better reaction
            // speed shortens the lag.
            float breakLag = BreakReactionLagSeconds * (1.4f - profile.ReactionSpeed);
            projectedRec = recPos + new Vector2(recVel.X * reactionLead, -recVel.Y * breakLag);
            mirrorVelocity.Y *= Math.Clamp(1f - breakLag * BreakVelocityLagPerSecond, 0.3f, 1f);
        }

        Vector2 leverageTarget = ClampField(new Vector2(
            projectedRec.X + baseCushionX,
            projectedRec.Y + lateralLeverage + seedMicroY), fullField);

        // Tight man is about a yard off the receiver's frame, never on it: running through him is interference.
        Vector2 fromReceiver = leverageTarget - projectedRec;
        float spacing = fromReceiver.Length();
        if (spacing < ManSpacingMeters)
        {
            leverageTarget = projectedRec + (spacing > PlanarEpsilon
                ? fromReceiver / spacing
                : new Vector2(1f, 0f)) * ManSpacingMeters;
        }

        // Maintain trail/cushion early before receiver reaches defender depth so defender pedals instead of diving forward
        if (tick < 22 && selfPos.X > recPos.X + 2.5f && recPos.X < 3.5f)
        {
            leverageTarget = new Vector2(
                MathF.Max(selfPos.X + 0.35f, recPos.X + 2.8f),
                recPos.Y + lateralLeverage * 0.7f);
        }

        // If ball is in flight very near our man (after bounded reaction delay), close directly to contest catch
        long manFlightTicks = ball.Phase == BallPhase.InFlight
            ? previous.Tick.Value - previous.Passing!.PhaseStartedTick.Value
            : -1;
        int manReactionDelay = Math.Clamp((int)MathF.Round(10f - 6f * profile.ReactionSpeed), 3, 10);
        bool contestClose = ball.Phase == BallPhase.InFlight &&
            manFlightTicks >= manReactionDelay &&
            Vector2.Distance(Planar(ball.PositionMeters), recPos) <= 5.5f && sep <= 3.2f;
        MoveIntent move = contestClose
            ? DriveToward(selfPos, recPos)
            : Shadow(selfPos, leverageTarget, mirrorVelocity, physical);

        DecisionReason reason = contestClose
            ? DecisionReason.BreakOnBall
            : cutting
                ? DecisionReason.ManCutRecover
                : DecisionReason.ManLeverageTrail;

        diagnostic = new PlayerDecisionDiagnostic(
            self.PlayerId, reason, receiver.PlayerId, leverageTarget, 1f, 0f, sep);
        return new DefenseIntent(move, default);
    }

    private static DefenseIntent PlanZoneCoverage(
        PlayAssignment assignment,
        PlaySlot slot,
        Vector2[] initialOffenseAlignments,
        MatchSnapshot previous,
        PlayerSnapshot self,
        BallSnapshot ball,
        CoverageShell shell,
        int tick,
        ulong seed,
        PlayerIntelligenceProfile profile,
        PlayerPhysicalProperties physical,
        bool fullField,
        out PlayerDecisionDiagnostic diagnostic,
        (float MinY, float MaxY)? deepZoneLane)
    {
        Vector2 selfPos = Planar(self.PositionMeters);
        Vector2 zoneCenter = assignment.ZoneCenter;
        float seedMicroX = (SeedUnit(seed, slot.Slot, 0x505) - 0.5f) * 0.5f;
        float seedMicroY = (SeedUnit(seed, slot.Slot, 0x506) - 0.5f) * 0.5f;

        // Classify zone role strictly from the defender's own slot role, authored ZoneCenter, and CoverageShell
        bool isDeepZone = zoneCenter.X >= 10f || assignment.DepthMeters >= 11f;
        bool isMiddleZone = MathF.Abs(zoneCenter.Y) <= 4.5f;
        float deepCeiling = fullField ? FullFieldMaxX : 28.0f;
        float deepHalfCeiling = fullField ? FullFieldMaxX : 29.0f;

        if (deepZoneLane is { } lane)
        {
            PlayerSnapshot? threatInLane = FindDeepestThreatInCorridor(
                previous, initialOffenseAlignments, self.TeamId, lane.MinY, lane.MaxY, minX: 4.5f);
            float baseDepth = Math.Clamp(zoneCenter.X, 14.5f, deepHalfCeiling - 0.25f);
            Vector2 target = new(baseDepth + seedMicroX, zoneCenter.Y + seedMicroY);
            if (threatInLane is not null)
            {
                Vector2 receiver = Planar(threatInLane.PositionMeters);
                Vector2 velocity = Planar(threatInLane.VelocityMetersPerSecond);
                target.X = Math.Clamp(receiver.X + MathF.Max(0f, velocity.X) * 0.35f + 2f, baseDepth, deepHalfCeiling);
                target.Y = receiver.Y + velocity.Y * 0.2f + seedMicroY;
            }

            target.Y = Math.Clamp(target.Y, lane.MinY, lane.MaxY);
            diagnostic = new PlayerDecisionDiagnostic(self.PlayerId,
                threatInLane is null ? DecisionReason.ZoneDropLandmark : DecisionReason.ZoneMatchThreat,
                threatInLane?.PlayerId, target, 1f, 0f,
                threatInLane is null ? 0f : Vector2.Distance(selfPos, Planar(threatInLane.PositionMeters)));
            return new DefenseIntent(Seek(selfPos, target, 1f, allowSprint: Vector2.Distance(selfPos, target) > 3.5f), default);
        }

        // 1. Deep Middle Post / Cover 1 & Cover 3 Single-High Free Safety
        if (isDeepZone && isMiddleZone && slot.Role == PositionRole.Safety)
        {
            // Cap the deepest vertical threat in the middle corridor (|y| <= 11.5m), staying over the top
            // without blindly running to x=29m when no vertical is threatening!
            PlayerSnapshot? deepestThreat = FindDeepestThreatInCorridor(
                previous, initialOffenseAlignments, self.TeamId,
                minY: -11.5f, maxY: 11.5f, minX: 3.5f);

            float baseDepth = Math.Clamp(zoneCenter.X, 15.5f, 20.5f);
            Vector2 target;
            DecisionReason reason;
            PlayerId? targetId = null;
            float sep = 0f;

            if (deepestThreat is not null)
            {
                Vector2 tPos = Planar(deepestThreat.PositionMeters);
                Vector2 tVel = Planar(deepestThreat.VelocityMetersPerSecond);
                float targetX = Math.Clamp(MathF.Max(baseDepth, tPos.X + MathF.Max(0f, tVel.X) * 0.45f + 3.0f), 15.0f, deepCeiling);
                float targetY = Math.Clamp(tPos.Y * 0.65f + seedMicroY, -7.5f, 7.5f);
                target = new Vector2(targetX, targetY);
                reason = DecisionReason.ZoneMatchThreat;
                targetId = deepestThreat.PlayerId;
                sep = Vector2.Distance(selfPos, tPos);
            }
            else
            {
                target = new Vector2(baseDepth + seedMicroX, zoneCenter.Y + seedMicroY);
                reason = DecisionReason.ZoneDropLandmark;
            }

            diagnostic = new PlayerDecisionDiagnostic(self.PlayerId, reason, targetId, target, 1f, 0f, sep);
            return new DefenseIntent(Seek(selfPos, target, 1f, allowSprint: Vector2.Distance(selfPos, target) > 3.5f), default);
        }

        // 2. Cover 2 Deep-Half Safeties
        if (shell == CoverageShell.Cover2 && isDeepZone)
        {
            float halfSign = zoneCenter.Y >= 0f ? 1f : -1f;
            float minY = halfSign > 0f ? -1.5f : -23.0f;
            float maxY = halfSign > 0f ? 23.0f : 1.5f;
            PlayerSnapshot? deepestHalf = FindDeepestThreatInCorridor(
                previous, initialOffenseAlignments, self.TeamId, minY, maxY, minX: 4.5f);

            float baseDepth = Math.Clamp(zoneCenter.X, 14.5f, 18.5f);
            Vector2 target;
            DecisionReason reason;
            PlayerId? targetId = null;
            float sep = 0f;

            if (deepestHalf is not null)
            {
                Vector2 tPos = Planar(deepestHalf.PositionMeters);
                Vector2 tVel = Planar(deepestHalf.VelocityMetersPerSecond);
                float targetX = Math.Clamp(MathF.Max(baseDepth, tPos.X + MathF.Max(0f, tVel.X) * 0.35f + 1.5f), 14.0f, deepHalfCeiling);
                // Cap the deepest vertical threat in our half tightly rather than letting outside streaks walk free
                float targetY = Math.Clamp(
                    tPos.Y * 0.92f + zoneCenter.Y * 0.08f + seedMicroY,
                    halfSign > 0f ? 2.5f : -20.5f,
                    halfSign > 0f ? 20.5f : -2.5f);
                target = new Vector2(targetX, targetY);
                reason = DecisionReason.ZoneMatchThreat;
                targetId = deepestHalf.PlayerId;
                sep = Vector2.Distance(selfPos, tPos);
            }
            else
            {
                target = new Vector2(baseDepth + seedMicroX, zoneCenter.Y + seedMicroY);
                reason = DecisionReason.ZoneDropLandmark;
            }

            diagnostic = new PlayerDecisionDiagnostic(self.PlayerId, reason, targetId, target, 1f, 0f, sep);
            return new DefenseIntent(Seek(selfPos, target, 1f, allowSprint: Vector2.Distance(selfPos, target) > 3.5f), default);
        }

        // 3. Cover 3 Outside Deep-Third Corners (NEVER charge downhill at LOS/OL or vacate deep third!)
        if (shell == CoverageShell.Cover3 && isDeepZone && !isMiddleZone)
        {
            float sideSign = zoneCenter.Y >= 0f ? 1f : -1f;
            float minY = sideSign > 0f ? 5.5f : -23.0f;
            float maxY = sideSign > 0f ? 23.0f : -5.5f;
            PlayerSnapshot? deepestThird = FindDeepestThreatInCorridor(
                previous, initialOffenseAlignments, self.TeamId, minY, maxY, minX: 4.0f);

            float baseDepth = Math.Clamp(zoneCenter.X, 14.5f, 19.0f);
            Vector2 target;
            DecisionReason reason;
            PlayerId? targetId = null;
            float sep = 0f;

            if (deepestThird is not null)
            {
                Vector2 tPos = Planar(deepestThird.PositionMeters);
                Vector2 tVel = Planar(deepestThird.VelocityMetersPerSecond);
                float targetX = Math.Clamp(MathF.Max(baseDepth, tPos.X + MathF.Max(0f, tVel.X) * 0.35f + 1.5f), 13.5f, deepHalfCeiling);
                float targetY = Math.Clamp(
                    tPos.Y * 0.94f + zoneCenter.Y * 0.06f + seedMicroY,
                    sideSign > 0f ? 7.5f : -21.0f,
                    sideSign > 0f ? 21.0f : -7.5f);
                target = new Vector2(targetX, targetY);
                reason = DecisionReason.ZoneMatchThreat;
                targetId = deepestThird.PlayerId;
                sep = Vector2.Distance(selfPos, tPos);
            }
            else
            {
                target = new Vector2(baseDepth + seedMicroX, zoneCenter.Y + seedMicroY);
                reason = DecisionReason.ZoneDropLandmark;
            }

            diagnostic = new PlayerDecisionDiagnostic(self.PlayerId, reason, targetId, target, 1f, 0f, sep);
            return new DefenseIntent(Seek(selfPos, target, 1f, allowSprint: Vector2.Distance(selfPos, target) > 3.5f), default);
        }

        // 4. Underneath Zones (Cover 2 Cloud Flats & Mid-Read/Hooks, Cover 3 Curl/Flats & Hooks, Cover 1 Robber/Hook)
        // Find the most threatening eligible receiver inside this defender's zone radius (NEVER OL!)
        float zoneRadius = fullField
            ? (slot.Role == PositionRole.Cornerback ? 8.6f : 8.0f)
            : (slot.Role == PositionRole.Cornerback ? 7.2f : 6.8f);
        PlayerSnapshot? threat = FindBestZoneThreat(
            previous, initialOffenseAlignments, self.TeamId, zoneCenter, zoneRadius);

        Vector2 aim = new(zoneCenter.X + seedMicroX, zoneCenter.Y + seedMicroY);
        Vector2? aimVelocity = null;
        DecisionReason underReason = DecisionReason.ZoneDropLandmark;
        PlayerId? matchedId = null;
        float threatSep = 0f;

        if (threat is not null)
        {
            Vector2 tPos = Planar(threat.PositionMeters);
            Vector2 tVel = Planar(threat.VelocityMetersPerSecond);
            threatSep = Vector2.Distance(selfPos, tPos);
            matchedId = threat.PlayerId;

            // Seam Carry vs Handoff:
            // If an underneath defender sees a vertical seam entering their zone, carry it up to ~12m before
            // handing it off to the deep safety/third so underneath zones stay intact!
            bool verticalSeam = tVel.X > 4.2f && tPos.X > 4.5f;
            float maxCarryDepth = shell == CoverageShell.Cover2 && isMiddleZone ? 14.0f : 11.8f;
            if (verticalSeam && tPos.X <= maxCarryDepth)
            {
                aim = ClampField(new Vector2(
                    MathF.Min(maxCarryDepth, tPos.X + 1.4f),
                    Math.Clamp(tPos.Y, zoneCenter.Y - 4.0f, zoneCenter.Y + 4.0f)), fullField);
                underReason = DecisionReason.ZoneCarrySeam;
            }
            else if (verticalSeam && tPos.X > maxCarryDepth)
            {
                // Hand off vertical to deep help and settle back toward underneath zone landmark
                aim = new Vector2(MathF.Min(zoneCenter.X + 1.5f, 10.5f), zoneCenter.Y + seedMicroY);
                underReason = DecisionReason.ZoneHandoff;
            }
            else
            {
                // Match horizontal crosser / curl / flat inside zone while keeping zone discipline
                float matchWeight = fullField
                    ? 0.72f + 0.22f * profile.Awareness
                    : 0.55f + 0.25f * profile.Awareness;
                Vector2 leadPos = tPos + tVel * 0.16f;
                Vector2 blended = Vector2.Lerp(zoneCenter, leadPos, matchWeight);
                // Keep within disciplined leash of authored zone landmark so one receiver can't vacate the whole zone
                Vector2 offset = blended - zoneCenter;
                float maxLeash = fullField ? 5.8f : 4.6f;
                if (offset.Length() > maxLeash)
                {
                    offset = Vector2.Normalize(offset) * maxLeash;
                }

                aim = ClampField(zoneCenter + offset, fullField);
                // Stay on the zone side of the receiver, a yard off his frame.
                Vector2 offReceiver = aim - leadPos;
                if (offReceiver.Length() < ManSpacingMeters)
                {
                    Vector2 away = offReceiver.LengthSquared() > PlanarEpsilon ? offReceiver : zoneCenter - leadPos;
                    aim = ClampField(leadPos + (away.LengthSquared() > PlanarEpsilon
                        ? Vector2.Normalize(away)
                        : new Vector2(1f, 0f)) * ManSpacingMeters, fullField);
                }

                underReason = DecisionReason.ZoneMatchThreat;
                // Inside the leash the landmark moves with the receiver, so run with it rather than chase it.
                aimVelocity = offset.Length() < maxLeash ? tVel * matchWeight : Vector2.Zero;
            }
        }

        // Cover 2 cloud/flat corners widen smoothly on early ticks if no flat threat yet
        if (shell == CoverageShell.Cover2 && slot.Role == PositionRole.Cornerback && threat is null && tick < 25)
        {
            aim = new Vector2(MathF.Max(zoneCenter.X, 4.5f), zoneCenter.Y + MathF.Sign(zoneCenter.Y) * 0.8f);
        }

        diagnostic = new PlayerDecisionDiagnostic(self.PlayerId, underReason, matchedId, aim, 0.85f, 0f, threatSep);
        return new DefenseIntent(
            aimVelocity is { } aimMotion
                ? Shadow(selfPos, aim, aimMotion, physical)
                : Seek(selfPos, aim, maximumMagnitude: 0.96f, allowSprint: Vector2.Distance(selfPos, aim) > 3.8f),
            default);
    }

    private static DefenseIntent PlanContainSpy(
        PlayAssignment assignment,
        PlaySlot slot,
        MatchSnapshot previous,
        PlayerSnapshot self,
        PlayerSnapshot? carrier,
        BallSnapshot ball,
        PlayerIntelligenceProfile profile,
        out PlayerDecisionDiagnostic diagnostic)
    {
        Vector2 selfPos = Planar(self.PositionMeters);
        Vector2 anchor = carrier is not null && carrier.TeamId != self.TeamId
            ? Planar(carrier.PositionMeters)
            : Planar(ball.PositionMeters);
        float lateral = Math.Clamp(anchor.Y, -3.5f, 3.5f);
        Vector2 landmark = ClampField(new Vector2(assignment.ZoneCenter.X, assignment.ZoneCenter.Y + lateral * 0.65f));
        diagnostic = new PlayerDecisionDiagnostic(
            self.PlayerId, DecisionReason.RunCutbackSpy, carrier?.PlayerId, landmark, 0.7f,
            Vector2.Distance(selfPos, anchor), 0f);
        return new DefenseIntent(Seek(selfPos, landmark, maximumMagnitude: 0.78f, allowSprint: false), default);
    }

    private static DefenseIntent PlanPursueRead(
        PlayAssignment assignment,
        PlaySlot slot,
        MatchSnapshot previous,
        PlayerSnapshot self,
        PlayerSnapshot? carrier,
        BallSnapshot ball,
        out PlayerDecisionDiagnostic diagnostic)
    {
        Vector2 selfPos = Planar(self.PositionMeters);
        if (carrier is not null && carrier.TeamId != self.TeamId)
        {
            Vector2 cPos = Planar(carrier.PositionMeters);
            float dist = Vector2.Distance(selfPos, cPos);
            if (dist <= TackleCommitRadiusMeters)
            {
                diagnostic = new PlayerDecisionDiagnostic(
                    self.PlayerId, DecisionReason.TackleCommit, carrier.PlayerId, cPos, 1f, dist, 0f);
                return new DefenseIntent(DriveToward(selfPos, cPos), ContactIntent.Tackle());
            }

            Vector2 intercept = ClampField(cPos + Planar(carrier.VelocityMetersPerSecond) * Math.Clamp(dist / 7.5f, 0.06f, 0.36f));
            diagnostic = new PlayerDecisionDiagnostic(
                self.PlayerId, DecisionReason.PursuitIntercept, carrier.PlayerId, intercept, 0.8f, dist, 0f);
            return new DefenseIntent(DriveToward(selfPos, intercept), default);
        }

        Vector2 landmark = assignment.ZoneCenter != Vector2.Zero ? assignment.ZoneCenter : new Vector2(4.5f, slot.AlignmentMeters.Y);
        diagnostic = new PlayerDecisionDiagnostic(self.PlayerId, DecisionReason.ZoneDropLandmark, null, landmark);
        return new DefenseIntent(Seek(selfPos, landmark, 0.85f, allowSprint: false), default);
    }

    private static float SelectShedTechnique(ulong seed, int slot, int tick, bool isRunDefense)
    {
        // Deterministic pass-rush / run-shed technique cycling every ~22 ticks without touching outcome RNG.
        // Negative = Bull/Power (-0.80f), Zero = Rip (0.0f), Positive = Speed/Swim (+0.78f).
        ulong h = SeedHash(seed, (ulong)(slot * 31 + tick / 22 + (isRunDefense ? 1000 : 0)));
        return (h % 3UL) switch
        {
            0UL => -0.78f,
            1UL => 0.0f,
            _ => 0.78f
        };
    }

    private static bool IsEngaged(MatchSnapshot previous, PlayerId defenderId)
    {
        if (previous.Contact is not { } contact)
        {
            return false;
        }

        foreach (EngagementSnapshot engagement in contact.Engagements)
        {
            if (engagement.Defender == defenderId)
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasDeepMiddleSafety(PlaySlot[] rosterSlots, PlayAssignment[] rosterAssignments, int selfSlot)
    {
        for (int i = OffenseCount; i < rosterSlots.Length; i++)
        {
            if (i == selfSlot)
            {
                continue;
            }

            if (rosterSlots[i].Role == PositionRole.Safety &&
                rosterAssignments[i].Kind == AssignmentKind.ZoneCover &&
                rosterAssignments[i].ZoneCenter.X >= 10f &&
                MathF.Abs(rosterAssignments[i].ZoneCenter.Y) <= 4.5f)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Observable eligible-threat filter: uses ONLY the visible pre-snap formation (tick 0 positions) and live
    /// snapshot geometry. Interior offensive linemen aligned inside the tackle box who remain near the LOS are
    /// excluded so zone/man defenders never lock onto the Center or Guards!
    /// </summary>
    private static bool IsObservableEligibleThreat(
        PlayerSnapshot candidate, Vector2[] initialOffenseAlignments)
    {
        int slot = candidate.PlayerId.Value - 1;
        if (slot <= 0 || slot >= initialOffenseAlignments.Length)
        {
            return false;
        }

        Vector2 initial = initialOffenseAlignments[slot];
        Vector2 live = Planar(candidate.PositionMeters);
        // Backfield players (RB/FB) or receivers/TEs aligned outside the interior tackle box are eligible threats
        bool alignedOutsideInteriorBox = initial.X < -1.1f || MathF.Abs(initial.Y) > 3.35f;
        // Or any offensive player who actually releases past 2.4m downfield
        bool releasedDownfield = live.X > 2.4f;
        return alignedOutsideInteriorBox || releasedDownfield;
    }

    private static PlayerSnapshot? ResolveManTarget(
        PlayAssignment assignment,
        Vector2[] initialOffenseAlignments,
        MatchSnapshot previous,
        PlayerSnapshot self)
    {
        if (assignment.TargetSlot >= 0 && assignment.TargetSlot < OffenseCount)
        {
            PlayerSnapshot? target = FindPlayer(previous, assignment.TargetSlot + 1);
            if (target is not null && target.TeamId != self.TeamId)
            {
                return target;
            }
        }

        // Fallback: nearest observable eligible threat (never OL!)
        PlayerSnapshot? best = null;
        float bestDist = float.MaxValue;
        Vector2 selfPos = Planar(self.PositionMeters);
        foreach (PlayerSnapshot candidate in previous.Players)
        {
            if (candidate.TeamId == self.TeamId || !IsObservableEligibleThreat(candidate, initialOffenseAlignments))
            {
                continue;
            }

            float d = Vector2.Distance(selfPos, Planar(candidate.PositionMeters));
            if (d < bestDist)
            {
                bestDist = d;
                best = candidate;
            }
        }

        return best;
    }

    private static PlayerSnapshot? FindDeepestThreatInCorridor(
        MatchSnapshot previous,
        Vector2[] initialOffenseAlignments,
        TeamId defenseTeam,
        float minY,
        float maxY,
        float minX)
    {
        PlayerSnapshot? deepest = null;
        float deepestScore = float.NegativeInfinity;
        foreach (PlayerSnapshot candidate in previous.Players)
        {
            if (candidate.TeamId == defenseTeam || !IsObservableEligibleThreat(candidate, initialOffenseAlignments))
            {
                continue;
            }

            Vector2 pos = Planar(candidate.PositionMeters);
            Vector2 vel = Planar(candidate.VelocityMetersPerSecond);
            // Project 0.35s ahead so deep defenders react smoothly to routes breaking into their third/half
            Vector2 proj = pos + vel * 0.35f;
            if (proj.Y < minY || proj.Y > maxY || proj.X < minX)
            {
                continue;
            }

            float score = proj.X + MathF.Max(0f, vel.X) * 0.25f;
            if (score > deepestScore)
            {
                deepestScore = score;
                deepest = candidate;
            }
        }

        return deepest;
    }

    private static PlayerSnapshot? FindBestZoneThreat(
        MatchSnapshot previous,
        Vector2[] initialOffenseAlignments,
        TeamId defenseTeam,
        Vector2 zoneCenter,
        float radius)
    {
        PlayerSnapshot? best = null;
        float bestDist = radius;
        foreach (PlayerSnapshot candidate in previous.Players)
        {
            if (candidate.TeamId == defenseTeam || !IsObservableEligibleThreat(candidate, initialOffenseAlignments))
            {
                continue;
            }

            Vector2 pos = Planar(candidate.PositionMeters);
            if (pos.X < -0.5f)
            {
                continue;
            }

            Vector2 proj = pos + Planar(candidate.VelocityMetersPerSecond) * 0.22f;
            float dist = MathF.Min(ZoneWindowDistance(zoneCenter, pos), ZoneWindowDistance(zoneCenter, proj));
            if (dist < bestDist)
            {
                bestDist = dist;
                best = candidate;
            }
        }

        return best;
    }

    /// <summary>
    /// Distance from a zone landmark with depth beyond it compressed: an underneath defender sinks under a route
    /// that settles past his landmark, so an intermediate dig or curl still belongs to his window.
    /// </summary>
    private static float ZoneWindowDistance(Vector2 zoneCenter, Vector2 position)
    {
        float depth = position.X - zoneCenter.X;
        Vector2 offset = new(depth > 0f ? depth * ZoneDepthReach : depth, position.Y - zoneCenter.Y);
        return offset.Length();
    }

    private static PlayerSnapshot? FindPlayer(MatchSnapshot snapshot, int playerId)
    {
        int index = playerId - 1;
        if (index >= 0 && index < snapshot.Players.Count && snapshot.Players[index].PlayerId.Value == playerId)
        {
            return snapshot.Players[index];
        }

        foreach (PlayerSnapshot player in snapshot.Players)
        {
            if (player.PlayerId.Value == playerId)
            {
                return player;
            }
        }

        return null;
    }

    private static MoveIntent Seek(Vector2 from, Vector2 target, float maximumMagnitude, bool allowSprint)
    {
        Vector2 delta = target - from;
        float distance = delta.Length();
        if (distance <= 0.25f)
        {
            return default;
        }

        float magnitude = MathF.Min(Math.Clamp(distance / 2.8f, 0.35f, 1f), maximumMagnitude);
        Vector2 dir = delta / distance;
        return new MoveIntent(dir.X * magnitude, dir.Y * magnitude, allowSprint && distance > 3.6f);
    }

    /// <summary>
    /// Runs with a moving target: match its velocity and close the remaining gap at a fixed rate, sprinting only
    /// when that pace is beyond the player's run speed. A distance-scaled seek settles metres behind a target that
    /// keeps moving, which is how man defenders used to trail receivers they could physically stay with.
    /// </summary>
    private static MoveIntent Shadow(Vector2 from, Vector2 target, Vector2 targetVelocity,
        PlayerPhysicalProperties physical)
    {
        Vector2 desired = targetVelocity + (target - from) * ShadowClosingPerSecond;
        float speed = desired.Length();
        if (speed <= ShadowStillMetersPerSecond)
        {
            return default;
        }

        bool sprint = speed > physical.MaxSpeedMetersPerSecond;
        float cap = sprint ? physical.MaxSprintSpeedMetersPerSecond : physical.MaxSpeedMetersPerSecond;
        float throttle = MathF.Min(1f, speed / cap);
        Vector2 direction = desired / speed;
        return new MoveIntent(direction.X * throttle, direction.Y * throttle, sprint);
    }

    private static MoveIntent DriveToward(Vector2 from, Vector2 target)
    {
        Vector2 delta = target - from;
        float distance = delta.Length();
        if (distance <= PlanarEpsilon)
        {
            return default;
        }

        Vector2 dir = delta / distance;
        return new MoveIntent(dir.X, dir.Y, Sprint: true);
    }

    private static Vector2 ClampField(Vector2 point, bool fullField = false) => new(
        Math.Clamp(point.X, fullField ? -FullFieldMaxX : -15f, fullField ? FullFieldMaxX : FieldMaxX),
        Math.Clamp(point.Y, -FieldMaxY, FieldMaxY));

    private static Vector2 Planar(Vector3 v) => new(v.X, v.Y);

    private static ulong SeedHash(ulong seed, ulong salt)
    {
        ulong z = seed ^ (salt * 0x9E3779B97F4A7C15UL);
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    private static float SeedUnit(ulong seed, int slot, ulong salt) =>
        (SeedHash(seed, (ulong)slot ^ (salt << 8)) & 0xFFFFUL) / 65535f;
}
