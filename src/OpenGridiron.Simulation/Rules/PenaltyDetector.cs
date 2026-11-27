// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using OpenGridiron.Contracts;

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
        for (int index = 0; index < history.Count; index++)
        {
            MatchSnapshot frame = history[index];
            while (eventIndex < events.Count && events[eventIndex].Tick.Value <= frame.Tick.Value)
            {
                SimulationEvent fact = events[eventIndex++];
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
            PassingSnapshot? priorFlight = (index == 0 ? frame : history[index - 1]).Passing;
            if (priorFlight is { Ball.Phase: BallPhase.InFlight, Diagnostics.Target: { } targetId } &&
                Find(frame, targetId) is { } targetReceiver &&
                (targetReceiver.PositionMeters.X - los) * down.AttackSign > 0.9144f &&
                IsEarlyContact(priorFlight, targetReceiver, offense, offenseSlots, down.AttackSign))
            {
                float receiverBalance = BalanceOf(frame, targetId);
                for (int p = 0; p < frame.Players.Count; p++)
                {
                    PlayerSnapshot candidate = frame.Players[p];
                    if (candidate.TeamId == targetReceiver.TeamId)
                    {
                        continue;
                    }

                    Vector2 toReceiver = new(
                        targetReceiver.PositionMeters.X - candidate.PositionMeters.X,
                        targetReceiver.PositionMeters.Y - candidate.PositionMeters.Y);
                    float dist = toReceiver.Length();
                    if (dist > 0.72f || dist < 1e-4f)
                    {
                        continue;
                    }

                    Vector2 relVel = new(
                        candidate.VelocityMetersPerSecond.X - targetReceiver.VelocityMetersPerSecond.X,
                        candidate.VelocityMetersPerSecond.Y - targetReceiver.VelocityMetersPerSecond.Y);
                    float closingIntoReceiver = Vector2.Dot(relVel, toReceiver / dist);
                    if ((receiverBalance < 0.96f || closingIntoReceiver > 1.8f) &&
                        seen.Add((PenaltyKind.DefensivePassInterference, candidate.PlayerId)))
                    {
                        flags.Add(Flag(tick, PenaltyKind.DefensivePassInterference, ScrimmageSpots.Other(possessingTeam),
                            candidate.PlayerId, 0, targetReceiver.PositionMeters.X,
                            "Defender initiated restrictive contact with the eligible target before a catchable pass arrived.",
                            automatic: true, spot: PenaltyEnforcementSpot.SpotOfFoul));
                    }
                }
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

                if (blocker.TeamId.Value == 2 && engagement.StartedTick == frame.Tick &&
                    (defender.PositionMeters.X - los) * down.AttackSign > 0 &&
                    (index == 0 ? frame : history[index - 1]).Passing is { } flight &&
                    IsEarlyContact(flight, defender, offense, offenseSlots, down.AttackSign) &&
                    seen.Add((PenaltyKind.DefensivePassInterference, blocker.PlayerId)))
                {
                    flags.Add(Flag(tick, PenaltyKind.DefensivePassInterference, ScrimmageSpots.Other(possessingTeam),
                        blocker.PlayerId, 0, defender.PositionMeters.X,
                        "Defender initiated restrictive contact with the eligible target before a catchable pass arrived.",
                        automatic: true, spot: PenaltyEnforcementSpot.SpotOfFoul));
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

        Vector3 facing = new((float)Math.Cos(blocker.HeadingRadians), (float)Math.Sin(blocker.HeadingRadians), 0);
        float forward = Vector3.Dot(facing, relative / separation);
        float separatingSpeed = Vector3.Dot(defender.VelocityMetersPerSecond - blocker.VelocityMetersPerSecond,
            relative / separation);
        return forward < 0.35f && separatingSpeed < 0.4f;
    }

    private static bool IsEarlyContact(PassingSnapshot flight, PlayerSnapshot receiver, PlayDefinition offense,
        PlaySlot[] slots, int attackSign)
    {
        PassDiagnostics pass = flight.Diagnostics;
        int slot = receiver.PlayerId.Value - 1;
        if (flight.Ball.Phase != BallPhase.InFlight || pass.Target != receiver.PlayerId ||
            pass.ReleaseVelocityMetersPerSecond.X * attackSign <= 0 || !pass.AimReachable ||
            slot < 0 || slot >= slots.Length || !AlignmentValidator.IsEligibleReceiver(offense, slots[slot]))
        {
            return false;
        }

        Vector3 ball = flight.Ball.PositionMeters;
        Vector2 remaining = new(pass.AimMeters.X - ball.X, pass.AimMeters.Y - ball.Y);
        Vector2 velocity = new(flight.Ball.VelocityMetersPerSecond.X, flight.Ball.VelocityMetersPerSecond.Y);
        float speedSquared = velocity.LengthSquared();
        if (speedSquared < 1 || Vector2.Dot(remaining, velocity) <= 0)
        {
            return false;
        }

        float arrival = Vector2.Dot(remaining, velocity) / speedSquared;
        Vector3 predicted = receiver.PositionMeters + receiver.VelocityMetersPerSecond * arrival;
        float reach = 1.2f + Math.Min(2f, 2f * arrival);
        float planarError = new Vector2(predicted.X - pass.AimMeters.X, predicted.Y - pass.AimMeters.Y).Length();
        Vector3 catchPoint = receiver.PositionMeters + 1.5f * Vector3.UnitZ;
        return arrival > 0.12f && planarError <= reach && pass.AimMeters.Z is >= 0.2f and <= 3.5f &&
            MathF.Abs(pass.AimMeters.Y) < ScrimmageSpots.Sideline &&
            Vector3.DistanceSquared(catchPoint, ball) > 0.65f * 0.65f;
    }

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
