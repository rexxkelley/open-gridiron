// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Passing;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Simulation.Rules;

/// <summary>Converts observed play clock, alignment and physical contact facts into flags.</summary>
public static class PenaltyDetector
{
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
        long tickOffset = 0)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(offense);
        PlaySlot[] offenseSlots = offense.Slots.OrderBy(static slot => slot.Slot).ToArray();
        var flags = ImmutableArray.CreateBuilder<PenaltyFlag>();
        var seen = new HashSet<(PenaltyKind Kind, PlayerId Player)>();
        float los = ScrimmageSpots.WorldX(down.LineOfScrimmageYardsFromOwnGoal, down.AttackSign);
        int eventIndex = 0;
        bool passTouched = false;
        for (int index = 0; index < history.Count; index++)
        {
            MatchSnapshot frame = history[index];
            while (eventIndex < events.Count && events[eventIndex].Tick.Value <= frame.Tick.Value)
            {
                SimulationEvent fact = events[eventIndex++];
                if (fact.Kind == SimulationEventKind.PassReleased)
                {
                    passTouched = false;
                }
                else if (fact.Kind is SimulationEventKind.PassDefended or SimulationEventKind.CatchCompleted or
                         SimulationEventKind.Interception or SimulationEventKind.CatchFailed or
                         SimulationEventKind.BallGrounded or SimulationEventKind.BallOut)
                {
                    // A contact in the same commit as a ball touch cannot prove that it preceded the touch.
                    passTouched = true;
                }

                if (fact.Tick == frame.Tick && fact.Kind == SimulationEventKind.PassReleased &&
                    frame.Passing is { Diagnostics: var pass } && pass.ReleaseVelocityMetersPerSecond.X * down.AttackSign > 0 &&
                    Find(frame, fact.PlayerId) is { } passer &&
                    (passer.PositionMeters.X - los) * down.AttackSign > 0.3f &&
                    seen.Add((PenaltyKind.IllegalForwardPass, fact.PlayerId)))
                {
                    flags.Add(Flag(new SimulationTick(tickOffset + frame.Tick.Value), PenaltyKind.IllegalForwardPass,
                        possessingTeam, fact.PlayerId, 5, passer.PositionMeters.X,
                        "Passer released a forward pass more than 0.3 m across the line.", loss: true,
                        spot: PenaltyEnforcementSpot.SpotOfFoul));
                }
            }

            var tick = new SimulationTick(tickOffset + frame.Tick.Value);
            if (!passTouched && index > 0 && frame.Contact is not null)
            {
                InspectPassRestriction(history[index - 1], frame, offense, offenseSlots, down.AttackSign, los,
                    possessingTeam, tick, seen, flags);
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
