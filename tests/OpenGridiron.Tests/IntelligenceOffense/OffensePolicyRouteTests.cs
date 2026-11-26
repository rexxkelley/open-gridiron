// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.IntelligenceOffense;

/// <summary>Route running, protection, check-release and run-block execution for non-quarterbacks.</summary>
public sealed class OffensePolicyRouteTests
{
    [Fact]
    public void RouteRunner_AdvancesAlongAuthoredWaypointsAndStaysBounded()
    {
        var assignment = new PlayAssignment(2, AssignmentKind.PassRoute, RouteKind.Streak);
        PlaySlot slot = OffensePolicyScenario.RouteSlot(2);
        var offense = new Dictionary<int, Vector3> { [2] = new Vector3(0f, 12f, 0f) };
        bool crossedFirst = false;
        bool crossedSecond = false;
        float maximumX = float.MinValue;
        PlayerSnapshot receiver = OffensePolicyScenario.Snapshot(offense: offense).Players[2];

        for (int tick = 0; tick < 400; tick++)
        {
            MatchSnapshot snapshot = OffensePolicyScenario.Snapshot(offense: offense, tick: tick);
            PlayIntent intent = OffensePolicy.Plan(assignment, slot, snapshot, 2, tick);
            OffensePolicyScenario.AssertBounded(intent);

            receiver = PlayerLocomotion.Advance(
                receiver, intent.Move, LocomotionProfiles.WideReceiver,
                OffensePolicyScenario.StepSeconds, OffensePolicyScenario.FieldHalfExtents);
            offense[2] = receiver.PositionMeters;
            maximumX = MathF.Max(maximumX, receiver.PositionMeters.X);
            crossedFirst |= receiver.PositionMeters.X >= 4.6f;
            crossedSecond |= receiver.PositionMeters.X >= 9.1f;
            Assert.Equal(0f, receiver.PositionMeters.Z);
        }

        Assert.True(crossedFirst, $"The receiver never crossed the first authored streak waypoint; max {maximumX}.");
        Assert.True(
            crossedSecond,
            $"The receiver never crossed the second authored streak waypoint; max {maximumX}.");
        Assert.True(receiver.PositionMeters.X > 12.5f, $"The receiver stopped at {receiver.PositionMeters.X} m.");
        Assert.InRange(MathF.Abs(receiver.PositionMeters.Y - 12f), 0f, 0.5f);
        var finalWaypoint = new Vector2(13.7f, 12f);
        Assert.True(
            Vector2.Distance(new Vector2(receiver.PositionMeters.X, receiver.PositionMeters.Y), finalWaypoint) <= 1.5f,
            "The receiver should settle near the final streak waypoint.");
    }

    [Fact]
    public void PassProtect_AcquiresNearestRusherAndBlocksInContactRange()
    {
        var assignment = new PlayAssignment(5, AssignmentKind.PassProtect);
        var slot = new PlaySlot(5, PositionRole.Center, new Vector2(0f, 0f), false);
        MatchSnapshot snapshot = OffensePolicyScenario.Snapshot();

        PlayIntent intent = OffensePolicy.Plan(assignment, slot, snapshot, 5, 0);

        OffensePolicyScenario.AssertBounded(intent);
        Assert.Equal(ContactActionKind.Block, intent.Contact.Kind);
        Assert.True(intent.Contact.Target == new PlayerId(12), "The nearest rusher is roster slot 11.");
        Assert.True(intent.Move.Longitudinal < 0f, "The blocker should drive toward the rusher.");
    }

    [Fact]
    public void PassProtect_ClosesOnTargetWithoutContactUntilRange()
    {
        var assignment = new PlayAssignment(5, AssignmentKind.PassProtect);
        var slot = new PlaySlot(5, PositionRole.Center, new Vector2(0f, 0f), false);
        var offense = new Dictionary<int, Vector3> { [5] = new Vector3(0f, 5f, 0f) };
        MatchSnapshot snapshot = OffensePolicyScenario.Snapshot(offense: offense);

        PlayIntent intent = OffensePolicy.Plan(assignment, slot, snapshot, 5, 0);

        OffensePolicyScenario.AssertBounded(intent);
        Assert.Equal(ContactActionKind.None, intent.Contact.Kind);
        Assert.True(intent.Move.Longitudinal < 0f, "The blocker should close from outside contact range.");
        Assert.True(intent.Move.Lateral < 0f, "The blocker should close toward the rusher's side.");
    }

    [Fact]
    public void CheckRelease_HoldsNearBackfieldUntilThrowOrPressure()
    {
        var assignment = new PlayAssignment(1, AssignmentKind.CheckRelease);
        PlaySlot slot = OffensePolicyScenario.RouteSlot(1);
        MatchSnapshot holding = OffensePolicyScenario.Snapshot(tick: 0);

        PlayIntent early = OffensePolicy.Plan(assignment, slot, holding, 1, 0);
        OffensePolicyScenario.AssertBounded(early);
        Assert.Equal(0f, early.Move.Longitudinal);
        Assert.InRange(early.Move.Lateral, 0.1f, 0.35f);
        Assert.False(early.Move.Sprint);
        Assert.Equal(ContactActionKind.None, early.Contact.Kind);
        Assert.Equal(BallActionKind.None, early.Ball.Kind);

        MatchSnapshot later = OffensePolicyScenario.Snapshot(tick: 60);
        PlayIntent stillHolding = OffensePolicy.Plan(assignment, slot, later, 1, 60);
        Assert.Equal(0f, stillHolding.Move.Longitudinal);
        Assert.InRange(stillHolding.Move.Lateral, 0.1f, 0.35f);
    }

    [Fact]
    public void CheckRelease_RunsFlatAfterThrowOrPressure()
    {
        var assignment = new PlayAssignment(1, AssignmentKind.CheckRelease);
        PlaySlot slot = OffensePolicyScenario.RouteSlot(1);
        MatchSnapshot thrown = OffensePolicyScenario.Snapshot(tick: 61, passing: OffensePolicyScenario.InFlight(0));

        PlayIntent afterThrow = OffensePolicy.Plan(assignment, slot, thrown, 1, 61);
        OffensePolicyScenario.AssertBounded(afterThrow);
        Assert.True(afterThrow.Move.Longitudinal > 0.3f, "The back should release into the flat route.");
        Assert.Equal(ContactActionKind.None, afterThrow.Contact.Kind);

        var defense = new Dictionary<int, Vector3> { [11] = new Vector3(-4.5f, 0f, 0f) };
        MatchSnapshot pressured = OffensePolicyScenario.Snapshot(defense: defense, tick: 61);
        PlayIntent afterPressure = OffensePolicy.Plan(assignment, slot, pressured, 1, 61);
        OffensePolicyScenario.AssertBounded(afterPressure);
        Assert.True(afterPressure.Move.Longitudinal > 0.3f, "Sub-two-meter pressure should release the back.");
    }

    [Fact]
    public void RunBlock_SeeksNearestOpponentToTheBallCarrier()
    {
        var assignment = new PlayAssignment(5, AssignmentKind.RunBlock);
        var slot = new PlaySlot(5, PositionRole.Center, new Vector2(0f, 0f), false);
        MatchSnapshot quarterbackCarrying = OffensePolicyScenario.Snapshot();

        PlayIntent onQuarterback = OffensePolicy.Plan(assignment, slot, quarterbackCarrying, 5, 0);
        OffensePolicyScenario.AssertBounded(onQuarterback);
        Assert.Equal(ContactActionKind.Block, onQuarterback.Contact.Kind);
        Assert.True(onQuarterback.Contact.Target == new PlayerId(12));
        Assert.True(onQuarterback.Move.Longitudinal < 0f);

        var ball = new BallSnapshot(
            new FootballId(1), BallPhase.Possessed, new PlayerId(2), new Vector3(-5f, -4f, 0.9f),
            Vector3.Zero, Quaternion.Identity, Vector3.Zero);
        var passing = new PassingSnapshot(ball, new SimulationTick(0), default);
        MatchSnapshot backCarrying = OffensePolicyScenario.Snapshot(passing: passing);

        PlayIntent onBack = OffensePolicy.Plan(assignment, slot, backCarrying, 5, 0);
        OffensePolicyScenario.AssertBounded(onBack);
        Assert.Equal(ContactActionKind.Block, onBack.Contact.Kind);
        Assert.True(onBack.Contact.Target == new PlayerId(13), "The back's nearest opponent is roster slot 12.");
    }
}
