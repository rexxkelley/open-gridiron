// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Passing;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Simulation.Rules;

/// <summary>Converts observed play clock, alignment and physical contact facts into flags.</summary>
public static class PenaltyDetector
{
    private const float SeparationAdvanceToleranceMeters = 0.15f;
    private const float SeparationForwardSpeedThresholdMetersPerSecond = 0.5f;
    private const float SeparationForwardAdvanceEpsilonMeters = 0.05f;
    public static PenaltyFlag? CheckDelayOfGame(PlayClockState clock, SimulationTick tick, TeamSide offense, float los) =>
        clock.Running && clock.RemainingTicks <= 0
            ? Flag(tick, PenaltyKind.DelayOfGame, offense, null, 5, los, "Play clock expired before snap.", dead: true)
            : null;

    public static PenaltyFlag? CheckFalseStart(MatchSnapshot set, MatchSnapshot beforeSnap, PlayDefinition offense,
        SimulationTick tick, TeamSide possessingTeam, float los)
    {
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(beforeSnap);
        ArgumentNullException.ThrowIfNull(offense);
        PlaySlot[] slots = offense.Slots.OrderBy(static slot => slot.Slot).ToArray();
        for (int slot = 0; slot < Math.Min(slots.Length, beforeSnap.Players.Count); slot++)
        {
            PlayerSnapshot player = beforeSnap.Players[slot];
            if (slot < set.Players.Count && AlignmentValidator.IsLineman(slots[slot].Role) &&
                player.PlayerId == set.Players[slot].PlayerId &&
                Vector3.DistanceSquared(player.PositionMeters, set.Players[slot].PositionMeters) > 0.35f * 0.35f)
            {
                return Flag(tick, PenaltyKind.FalseStart, possessingTeam, player.PlayerId, 5, los,
                    "Offensive lineman moved more than 0.35 m from the set position before snap.", dead: true);
            }
        }

        return null;
    }

    /// <summary>Inspects tick-ordered play history. Flag ticks use the exhibition clock when an offset is supplied.</summary>
    public static ImmutableArray<PenaltyFlag> InspectLivePlay(IReadOnlyList<MatchSnapshot> history,
        IReadOnlyList<SimulationEvent> events, PlayDefinition offense, DownDistanceState down, TeamSide possessingTeam,
        long tickOffset = 0, RulesetDefinition? rules = null)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(offense);
        RulesetDefinition activeRules = rules ?? RulesetCatalog.Pro2025;
        activeRules.Validate();
        PlayDefinition effectiveOffense = PreSnapMotion.CommitAuthoredMotion(offense);
        PlaySlot[] offenseSlots = effectiveOffense.Slots.OrderBy(static slot => slot.Slot).ToArray();
        var flags = ImmutableArray.CreateBuilder<PenaltyFlag>();
        var seen = new HashSet<(PenaltyKind Kind, PlayerId Player)>();
        float los = ScrimmageSpots.WorldX(down.LineOfScrimmageYardsFromOwnGoal, down.AttackSign);
        int eventIndex = 0;
        bool passTouched = false;
        for (int index = 0; index < history.Count; index++)
        {
            MatchSnapshot frame = history[index];
            var tick = new SimulationTick(tickOffset + frame.Tick.Value);
            while (eventIndex < events.Count && events[eventIndex].Tick.Value <= frame.Tick.Value)
            {
                SimulationEvent fact = events[eventIndex++];
                if (fact.Kind == SimulationEventKind.PassReleased)
                {
                    passTouched = false;
                }
                else if (fact.Kind is SimulationEventKind.PassDefended or SimulationEventKind.CatchCompleted or
                         SimulationEventKind.SimultaneousCatch or SimulationEventKind.Interception or
                         SimulationEventKind.CatchFailed or SimulationEventKind.BallGrounded or SimulationEventKind.BallOut)
                {
                    // A contact in the same commit as a ball touch cannot prove that it preceded the touch.
                    passTouched = true;
                }

                if (fact.Tick == frame.Tick && fact.Kind == SimulationEventKind.PassReleased &&
                    frame.Passing is { Diagnostics: var pass } && pass.ReleaseVelocityMetersPerSecond.X * down.AttackSign > 0)
                {
                    PlayerSnapshot? passer = Find(frame, fact.PlayerId);
                    bool illegalBeyondLine = passer is not null &&
                        (passer.PositionMeters.X - los) * down.AttackSign > 0.3f;
                    if (illegalBeyondLine)
                    {
                        if (seen.Add((PenaltyKind.IllegalForwardPass, fact.PlayerId)))
                        {
                            flags.Add(Flag(tick, PenaltyKind.IllegalForwardPass,
                                possessingTeam, fact.PlayerId, 5, passer!.PositionMeters.X,
                                "Passer released a forward pass more than 0.3 m across the line.", loss: true,
                                spot: PenaltyEnforcementSpot.SpotOfFoul));
                        }
                    }
                    else
                    {
                        InspectIneligibleReceiverDownfield(history, events, index, effectiveOffense, offenseSlots,
                            down.AttackSign, los, possessingTeam, fact.PlayerId, pass, activeRules, tick, seen, flags);
                    }
                }
            }

            if (!passTouched && index > 0 && frame.Contact is not null)
            {
                InspectPassRestriction(history[index - 1], frame, effectiveOffense, offenseSlots, down.AttackSign, los,
                    possessingTeam, tick, seen, flags);
            }

            if (frame.Intelligence?.Press is { } presses && frame.Passing?.Ball.Phase is BallPhase.Possessed or BallPhase.Preparing)
            {
                InspectPress(presses, frame, activeRules, down.AttackSign, los, possessingTeam, tick, seen, flags);
            }

            if (frame.Contact is not { Engagements.Count: > 0 } contact)
            {
                continue;
            }

            foreach (EngagementSnapshot engagement in contact.Engagements)
            {
                PlayerSnapshot? blocker = Find(frame, engagement.Blocker);
                PlayerSnapshot? defender = Find(frame, engagement.Defender);
                if (blocker is null || defender is null || blocker.TeamId == defender.TeamId)
                {
                    continue;
                }

                if (blocker.TeamId.Value == 1 && engagement.Restrained &&
                    engagement.Leverage == EngagementLeverage.DefenderAdvantage &&
                    frame.Tick.Value - engagement.StartedTick.Value > 90 &&
                    IsRestrainedOutsideFrame(blocker, defender) &&
                    seen.Add((PenaltyKind.OffensiveHolding, blocker.PlayerId)))
                {
                    flags.Add(Flag(tick, PenaltyKind.OffensiveHolding, possessingTeam, blocker.PlayerId, 10,
                        blocker.PositionMeters.X, "Sustained engagement restrained a defender who beat the blocker's frame.",
                        spot: PenaltyEnforcementSpot.SpotOfFoul));
                }
            }
        }

        return flags.ToImmutable();
    }

    /// <summary>Hands on a receiver who has beaten them, or still on him past the limit, while the quarterback has the ball.</summary>
    private static void InspectPress(IReadOnlyList<PressSnapshot> presses, MatchSnapshot frame, RulesetDefinition rules, int attackSign, float los,
        TeamSide possessingTeam, SimulationTick tick, HashSet<(PenaltyKind Kind, PlayerId Player)> seen, ImmutableArray<PenaltyFlag>.Builder flags)
    {
        const int heldTicks = 9;
        const float toleranceMeters = 0.3f;
        for (int i = 0; i < presses.Count; i++)
        {
            PressSnapshot press = presses[i];
            if (press.Phase != PressPhase.Fight || Find(frame, press.Receiver) is not { } receiver)
            {
                continue;
            }

            float depth = (receiver.PositionMeters.X - los) * attackSign;
            float limit = rules.DefensiveContactLimitYards * ScrimmageSpots.Yard;
            bool held = press.Holding && frame.Tick.Value - press.PhaseStartedTick.Value >= heldTicks;
            PenaltyKind kind = held ? PenaltyKind.DefensiveHolding : PenaltyKind.IllegalContact;
            if (!held && (limit <= 0f || depth <= limit + toleranceMeters) ||
                seen.Contains((PenaltyKind.DefensiveHolding, press.Defender)) || !seen.Add((kind, press.Defender)))
            {
                continue;
            }

            flags.Add(Flag(tick, kind, ScrimmageSpots.Other(possessingTeam), press.Defender,
                held ? rules.DefensiveHoldingPenaltyYards : 5, los,
                held ? "Defender held a receiver who had beaten him." : "Defender kept his hands on a receiver beyond the contact limit.",
                automatic: true));
        }
    }

    private static bool IsRestrainedOutsideFrame(PlayerSnapshot blocker, PlayerSnapshot defender)
    {
        Vector3 relative = defender.PositionMeters - blocker.PositionMeters;
        float separation = relative.Length();
        if (separation is < 0.35f or > 1.25f)
        {
            return false;
        }

        Vector3 facing = new((float)SimMath.Cos(blocker.HeadingRadians), (float)SimMath.Sin(blocker.HeadingRadians), 0);
        float forward = Vector3.Dot(facing, relative / separation);
        float separatingSpeed = Vector3.Dot(defender.VelocityMetersPerSecond - blocker.VelocityMetersPerSecond,
            relative / separation);
        return forward < 0.35f && separatingSpeed < 0.4f;
    }

    private static void InspectPassRestriction(MatchSnapshot prior, MatchSnapshot frame, PlayDefinition offense,
        PlaySlot[] slots, int attackSign, float los, TeamSide possessingTeam, SimulationTick tick,
        HashSet<(PenaltyKind Kind, PlayerId Player)> seen, ImmutableArray<PenaltyFlag>.Builder flags)
    {
        if (prior.Passing is not { Ball.Phase: BallPhase.InFlight, Diagnostics.Target: { } target } flight ||
            frame.Passing?.Ball.Phase != BallPhase.InFlight ||
            Find(prior, target) is not { } before || Find(frame, target) is not { TeamId.Value: 1 } receiver ||
            (receiver.PositionMeters.X - los) * attackSign <= 0)
        {
            return;
        }

        PassDiagnostics pass = flight.Diagnostics;
        int slot = target.Value - 1;
        if (pass.ReleaseVelocityMetersPerSecond.X * attackSign <= 0 || !pass.AimReachable ||
            slot < 0 || slot >= slots.Length || !AlignmentValidator.IsEligibleReceiver(offense, slots[slot]))
        {
            return;
        }

        ContactSnapshot contact = frame.Contact!;
        Vector2 beforeVelocity = Planar(before.VelocityMetersPerSecond);
        Vector2 lostVelocity = beforeVelocity - Planar(receiver.VelocityMetersPerSecond);
        float balanceLost = BalanceOf(prior, target) - BalanceOf(frame, target);
        if (balanceLost < 0.045f && contact.Engagements.Count == 0)
        {
            return;
        }

        bool lostRouteSpeed = Vector2.Dot(lostVelocity, beforeVelocity) > 1.2f * beforeVelocity.Length();
        bool? earlyAndCatchable = null;
        for (int i = 0; i < frame.Players.Count; i++)
        {
            PlayerSnapshot defender = frame.Players[i];
            if (defender.TeamId == receiver.TeamId || seen.Contains((PenaltyKind.DefensivePassInterference, defender.PlayerId)))
            {
                continue;
            }

            bool restricting = RestrictiveEngagement(contact.Engagements, defender.PlayerId, target, lostRouteSpeed);
            if (!restricting && (balanceLost < 0.045f || Find(prior, defender.PlayerId) is not { } priorDefender ||
                !CausedRestrictiveCollision(before, receiver, priorDefender, defender, lostVelocity)))
            {
                continue;
            }

            earlyAndCatchable ??= IsEarlyCatchablePass(flight, before);
            if (!earlyAndCatchable.Value)
            {
                return;
            }

            seen.Add((PenaltyKind.DefensivePassInterference, defender.PlayerId));
            flags.Add(Flag(tick, PenaltyKind.DefensivePassInterference, ScrimmageSpots.Other(possessingTeam),
                defender.PlayerId, 0, receiver.PositionMeters.X,
                "Defender restricted the eligible target before a catchable forward pass arrived.",
                automatic: true, spot: PenaltyEnforcementSpot.SpotOfFoul));
        }
    }

    private static bool RestrictiveEngagement(IReadOnlyList<EngagementSnapshot> engagements, PlayerId blocker,
        PlayerId receiver, bool lostRouteSpeed)
    {
        for (int i = 0; i < engagements.Count; i++)
        {
            EngagementSnapshot engagement = engagements[i];
            if (engagement.Blocker == blocker && engagement.Defender == receiver &&
                (engagement.Restrained || engagement.Leverage == EngagementLeverage.BlockerAdvantage && lostRouteSpeed))
            {
                return true;
            }
        }

        return false;
    }

    private static bool CausedRestrictiveCollision(PlayerSnapshot before, PlayerSnapshot receiver,
        PlayerSnapshot priorDefender, PlayerSnapshot defender, Vector2 receiverVelocityLost)
    {
        // A committed near pair must exchange a substantial impulse, and the defender must be driving the contact.
        Vector2 offset = Planar(before.PositionMeters - priorDefender.PositionMeters);
        float distance = offset.Length();
        if (distance is < 0.0001f or > 1.05f ||
            Vector2.DistanceSquared(Planar(receiver.PositionMeters), Planar(defender.PositionMeters)) > 0.85f * 0.85f)
        {
            return false;
        }

        Vector2 normal = offset / distance;
        Vector2 approach = Planar(priorDefender.VelocityMetersPerSecond);
        Vector2 routeVelocity = Planar(before.VelocityMetersPerSecond);
        Vector2 defenderVelocityLost = approach - Planar(defender.VelocityMetersPerSecond);
        return Vector2.Dot(approach, normal) >= 1.5f && Vector2.Dot(approach - routeVelocity, normal) >= 2.5f &&
            Vector2.Dot(defenderVelocityLost, normal) >= 0.75f &&
            Vector2.Dot(-receiverVelocityLost, normal) >= 1.5f &&
            Vector2.Dot(normal, routeVelocity) <= 0.5f * routeVelocity.Length();
    }

    private static bool IsEarlyCatchablePass(PassingSnapshot flight, PlayerSnapshot receiver)
    {
        Vector3 ball = flight.Ball.PositionMeters;
        Vector3 velocity = flight.Ball.VelocityMetersPerSecond;
        Vector2 planarVelocity = Planar(velocity);
        float speedSquared = planarVelocity.LengthSquared();
        float arrival = Vector2.Dot(Planar(flight.Diagnostics.AimMeters - ball), planarVelocity) / speedSquared;
        Vector3 catchPoint = receiver.PositionMeters + 1.5f * Vector3.UnitZ;
        if (speedSquared < 1 || arrival is not (> 0.12f and <= 3f) ||
            Vector3.DistanceSquared(catchPoint, ball) <= 0.65f * 0.65f)
        {
            return false;
        }

        // Use the committed throw, including dispersion, and the receiver's pre-contact motion.
        Vector3 arrivingBall = FootballPhysics.PredictPosition(ball, velocity, FootballProperties.Reference,
            Contact.ContactGeometry.TickSeconds, arrival);
        Vector2 predicted = Planar(receiver.PositionMeters + receiver.VelocityMetersPerSecond * arrival);
        float reach = 1.2f + Math.Min(2f, 2f * arrival);
        return Vector2.DistanceSquared(predicted, Planar(arrivingBall)) <= reach * reach &&
            arrivingBall.Z is >= 0.18f and <= 2.8f && MathF.Abs(arrivingBall.Y) < ScrimmageSpots.Sideline &&
            MathF.Abs(arrivingBall.X) < (float)FieldDimensions.Reference.EndLineXMeters;
    }

    private static void InspectIneligibleReceiverDownfield(
        IReadOnlyList<MatchSnapshot> history,
        IReadOnlyList<SimulationEvent> events,
        int releaseFrameIndex,
        PlayDefinition offense,
        PlaySlot[] slots,
        int attackSign,
        float los,
        TeamSide possessingTeam,
        PlayerId passerId,
        PassDiagnostics pass,
        RulesetDefinition rules,
        SimulationTick tick,
        HashSet<(PenaltyKind Kind, PlayerId Player)> seen,
        ImmutableArray<PenaltyFlag>.Builder flags)
    {
        if (rules.IneligibleDownfieldRequiresCrossingLineOfScrimmage &&
            !DidForwardPassCrossLineOfScrimmage(history, events, releaseFrameIndex, los, attackSign, pass))
        {
            return;
        }

        if (rules.IneligibleDownfieldExemptsSidelineThrowaway &&
            IsLegalSidelineThrowaway(history, events, releaseFrameIndex, los, attackSign, pass))
        {
            return;
        }

        MatchSnapshot releaseFrame = history[releaseFrameIndex];
        float limitMeters = rules.IneligibleDownfieldLimitYards * ScrimmageSpots.Yard;
        PlayerId? deepestOffender = null;
        float deepestAdvance = float.NegativeInfinity;

        for (int i = 0; i < slots.Length; i++)
        {
            PlaySlot slot = slots[i];
            var playerId = new PlayerId(slot.Slot + 1);
            // Check interior linemen and explicitly ineligible slots (excluding the passer). Legacy base plays
            // author 8-on-the-line formations with an eligible-flagged TE running a route; covered-TE enforcement
            // stays out of downfield checks until those base formations move the outside receiver off the line.
            if (playerId == passerId || (slot.Eligible && !AlignmentValidator.IsLineman(slot.Role)))
            {
                continue;
            }

            PlayerSnapshot? atRelease = Find(releaseFrame, playerId);
            if (atRelease is null || atRelease.TeamId.Value != 1)
            {
                continue;
            }

            float releaseAdvance = (atRelease.PositionMeters.X - los) * attackSign;
            if (releaseAdvance <= limitMeters)
            {
                continue;
            }

            if (IsIneligibleDownfieldExempt(history, releaseFrameIndex, playerId, los, attackSign, limitMeters, rules))
            {
                continue;
            }

            if (releaseAdvance > deepestAdvance)
            {
                deepestAdvance = releaseAdvance;
                deepestOffender = playerId;
            }
        }

        if (deepestOffender is { } offender && seen.Add((PenaltyKind.IneligibleReceiverDownfield, offender)))
        {
            string reason = string.Create(CultureInfo.InvariantCulture,
                $"Ineligible receiver was more than {rules.IneligibleDownfieldLimitYards:0.##} yd downfield when a legal forward pass was released.");
            flags.Add(Flag(tick, PenaltyKind.IneligibleReceiverDownfield, possessingTeam, offender,
                rules.IneligibleDownfieldPenaltyYards, los, reason, spot: PenaltyEnforcementSpot.PreviousSpot));
        }
    }

    private static bool DidForwardPassCrossLineOfScrimmage(
        IReadOnlyList<MatchSnapshot> history,
        IReadOnlyList<SimulationEvent> events,
        int releaseFrameIndex,
        float los,
        int attackSign,
        PassDiagnostics pass)
    {
        long releaseTick = history[releaseFrameIndex].Tick.Value;
        bool flightResolved = false;

        for (int i = releaseFrameIndex; i < history.Count; i++)
        {
            MatchSnapshot frame = history[i];
            if (frame.Passing is not { } passing)
            {
                break;
            }

            if ((passing.Ball.PositionMeters.X - los) * attackSign > 0f)
            {
                return true;
            }

            bool terminated = HasPassTerminationEvent(events, frame.Tick.Value);
            if (i > releaseFrameIndex && (passing.Ball.Phase != BallPhase.InFlight || terminated))
            {
                flightResolved = true;
                break;
            }

            if (i == releaseFrameIndex && terminated && frame.Tick.Value == releaseTick)
            {
                flightResolved = true;
                break;
            }
        }

        return !flightResolved && (pass.AimMeters.X - los) * attackSign > 0f;
    }

    private static bool IsLegalSidelineThrowaway(
        IReadOnlyList<MatchSnapshot> history,
        IReadOnlyList<SimulationEvent> events,
        int releaseFrameIndex,
        float los,
        int attackSign,
        PassDiagnostics pass)
    {
        if (pass.Target.HasValue || MathF.Abs(pass.AimMeters.Y) < ScrimmageSpots.Sideline ||
            (pass.AimMeters.X - los) * attackSign < 0f)
        {
            return false;
        }

        long releaseTick = history[releaseFrameIndex].Tick.Value;
        bool flightResolved = false;
        for (int i = releaseFrameIndex; i < history.Count; i++)
        {
            MatchSnapshot frame = history[i];
            if (frame.Passing is not { } passing)
            {
                break;
            }

            for (int e = 0; e < events.Count; e++)
            {
                SimulationEvent ev = events[e];
                if (ev.Tick.Value != frame.Tick.Value || ev.Tick.Value < releaseTick)
                {
                    continue;
                }

                if (ev.Kind == SimulationEventKind.BallOut)
                {
                    return true;
                }

                if (ev.Kind is SimulationEventKind.PassDefended or SimulationEventKind.CatchCompleted or
                    SimulationEventKind.SimultaneousCatch or SimulationEventKind.Interception or
                    SimulationEventKind.CatchFailed or SimulationEventKind.BallGrounded)
                {
                    return false;
                }
            }

            if (passing.Diagnostics.Outcome == PassOutcome.OutOfBounds)
            {
                return true;
            }

            if (i > releaseFrameIndex && passing.Ball.Phase != BallPhase.InFlight)
            {
                flightResolved = true;
                break;
            }
        }

        return !flightResolved;
    }

    private static bool HasPassTerminationEvent(IReadOnlyList<SimulationEvent> events, long tick)
    {
        for (int i = 0; i < events.Count; i++)
        {
            SimulationEvent ev = events[i];
            if (ev.Tick.Value == tick &&
                ev.Kind is SimulationEventKind.PassDefended or SimulationEventKind.CatchCompleted or
                    SimulationEventKind.SimultaneousCatch or SimulationEventKind.Interception or
                    SimulationEventKind.CatchFailed or SimulationEventKind.BallGrounded or
                    SimulationEventKind.BallOut)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsIneligibleDownfieldExempt(
        IReadOnlyList<MatchSnapshot> history,
        int releaseFrameIndex,
        PlayerId playerId,
        float los,
        int attackSign,
        float limitMeters,
        RulesetDefinition rules)
    {
        if (!rules.IneligibleDownfieldAllowsContinuousBlock)
        {
            return false;
        }

        var legalBlockDefenders = new HashSet<PlayerId>();
        var currentDefenders = new HashSet<PlayerId>();
        bool legallyAdvancedViaBlock = false;
        bool separatedBeyondLimit = false;
        bool continuedDownfieldAfterSeparation = false;
        float separationAdvance = 0f;

        for (int i = 0; i <= releaseFrameIndex; i++)
        {
            MatchSnapshot frame = history[i];
            PlayerSnapshot? player = Find(frame, playerId);
            if (player is null)
            {
                continue;
            }

            float advance = (player.PositionMeters.X - los) * attackSign;
            float forwardSpeed = player.VelocityMetersPerSecond.X * attackSign;
            CollectEngagedOpponents(frame, player, currentDefenders);

            if (advance <= limitMeters)
            {
                legallyAdvancedViaBlock = false;
                separatedBeyondLimit = false;
                continuedDownfieldAfterSeparation = false;
                legalBlockDefenders.Clear();
                foreach (PlayerId opponent in currentDefenders)
                {
                    legalBlockDefenders.Add(opponent);
                }

                continue;
            }

            legalBlockDefenders.IntersectWith(currentDefenders);
            if (legalBlockDefenders.Count > 0)
            {
                legallyAdvancedViaBlock = true;
                separatedBeyondLimit = false;
                continue;
            }

            if (!legallyAdvancedViaBlock)
            {
                continue;
            }

            if (!separatedBeyondLimit)
            {
                separatedBeyondLimit = true;
                separationAdvance = advance;
            }
            else if (!continuedDownfieldAfterSeparation)
            {
                if (advance < separationAdvance)
                {
                    separationAdvance = advance;
                }
                else if (advance > separationAdvance + SeparationAdvanceToleranceMeters ||
                    (forwardSpeed > SeparationForwardSpeedThresholdMetersPerSecond &&
                     advance > separationAdvance + SeparationForwardAdvanceEpsilonMeters))
                {
                    continuedDownfieldAfterSeparation = true;
                }
            }
        }

        if (legalBlockDefenders.Count > 0)
        {
            return true;
        }

        return rules.IneligibleDownfieldAllowsStopAfterSeparation &&
            legallyAdvancedViaBlock &&
            separatedBeyondLimit &&
            !continuedDownfieldAfterSeparation;
    }

    private static void CollectEngagedOpponents(MatchSnapshot frame, PlayerSnapshot player, HashSet<PlayerId> opponents)
    {
        opponents.Clear();
        if (frame.Contact is not { Engagements.Count: > 0 } contact)
        {
            return;
        }

        for (int i = 0; i < contact.Engagements.Count; i++)
        {
            EngagementSnapshot engagement = contact.Engagements[i];
            if (engagement.Blocker == player.PlayerId &&
                Find(frame, engagement.Defender) is { } defender &&
                defender.TeamId != player.TeamId)
            {
                opponents.Add(defender.PlayerId);
            }
            else if (engagement.Defender == player.PlayerId &&
                Find(frame, engagement.Blocker) is { } blocker &&
                blocker.TeamId != player.TeamId)
            {
                opponents.Add(blocker.PlayerId);
            }
        }
    }

    private static Vector2 Planar(Vector3 value) => new(value.X, value.Y);

    private static float BalanceOf(MatchSnapshot frame, PlayerId id)
    {
        if (frame.Contact is not { } contact)
        {
            return 1f;
        }

        for (int i = 0; i < contact.Players.Count; i++)
        {
            if (contact.Players[i].Player == id)
            {
                return contact.Players[i].Balance;
            }
        }

        return 1f;
    }

    private static PlayerSnapshot? Find(MatchSnapshot snapshot, PlayerId id) =>
        id.Value is > 0 && id.Value <= snapshot.Players.Count && snapshot.Players[id.Value - 1].PlayerId == id
            ? snapshot.Players[id.Value - 1]
            : snapshot.Players.FirstOrDefault(player => player.PlayerId == id);

    private static PenaltyFlag Flag(SimulationTick tick, PenaltyKind kind, TeamSide team, PlayerId? player,
        float yards, float x, string reason, bool dead = false, bool automatic = false, bool loss = false,
        PenaltyEnforcementSpot spot = PenaltyEnforcementSpot.PreviousSpot) =>
        new(tick, kind, team, player, yards, automatic, loss, dead, spot, x, reason);
}
