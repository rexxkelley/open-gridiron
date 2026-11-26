// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using Xunit;

namespace OpenGridiron.Tests.IntelligenceDefense;

/// <summary>Man leverage geometry, contest reaction and the covered-carrier exception.</summary>
public sealed class ManCoverageTests
{
    private static readonly PlaySlot LinebackerSlot =
        DefenseScenario.Slot(11, PositionRole.Linebacker);

    [Fact]
    public void ManCover_TrailsAtTheFarShoulderFromTheBall()
    {
        DefenseScenario scenario = DefenseScenario.Create()
            .At(0, 6, 2)
            .At(3, 10, 5)
            .At(11, 10, 5)
            .Ball(BallPhase.Possessed, ownerSlot: 0, x: 6, y: 2);
        DefenseIntent intent = DefenseScenario.Plan(
            scenario, DefenseScenario.Man(11, 3), LinebackerSlot, 11);

        // away = (4, 3) / 5, so the leverage point is (10.72, 5.54) and the defender at the
        // receiver's feet must move 0.9 m on that shoulder.
        Assert.InRange(intent.Move.Longitudinal, 0.27f, 0.29f);
        Assert.InRange(intent.Move.Lateral, 0.20f, 0.22f);
        Assert.InRange(intent.Move.Lateral / intent.Move.Longitudinal, 0.74f, 0.76f);
        Assert.Equal(ContactActionKind.None, intent.Contact.Kind);
        DefenseScenario.AssertCanonical(intent);
    }

    [Fact]
    public void ManCover_ArrivesAtTheNineTenthsLeveragePoint()
    {
        Vector2 away = new(0.8f, 0.6f);
        Vector2 receiver = new(10f, 5f);
        Vector2 leverage = receiver + away * 0.9f;
        DefenseScenario scenario = DefenseScenario.Create()
            .At(0, 6, 2)
            .At(3, receiver.X, receiver.Y)
            .At(11, leverage.X, leverage.Y)
            .Ball(BallPhase.Possessed, ownerSlot: 0, x: 6, y: 2);
        DefenseIntent atLeverage = DefenseScenario.Plan(
            scenario, DefenseScenario.Man(11, 3), LinebackerSlot, 11);
        Assert.Equal(default(MoveIntent), atLeverage.Move);

        DefenseScenario outside = DefenseScenario.Create()
            .At(0, 6, 2)
            .At(3, receiver.X, receiver.Y)
            .At(11, receiver.X + away.X * 1.5f, receiver.Y + away.Y * 1.5f)
            .Ball(BallPhase.Possessed, ownerSlot: 0, x: 6, y: 2);
        DefenseIntent outsideIntent = DefenseScenario.Plan(
            outside, DefenseScenario.Man(11, 3), LinebackerSlot, 11);
        float outward = outsideIntent.Move.Longitudinal * away.X + outsideIntent.Move.Lateral * away.Y;
        Assert.True(outward < 0f, $"A defender beyond the leverage point must close inward; dot was {outward}.");
        DefenseScenario.AssertCanonical(outsideIntent);
    }

    [Fact]
    public void ManCover_StaysOnTheDeepSideWhenTheBallIsDownfield()
    {
        DefenseScenario downfieldBall = DefenseScenario.Create()
            .At(0, 15, 5)
            .At(3, 10, 5)
            .At(11, 10, 5)
            .Ball(BallPhase.Possessed, ownerSlot: 0, x: 15, y: 5);
        DefenseIntent withBall = DefenseScenario.Plan(
            downfieldBall, DefenseScenario.Man(11, 3), LinebackerSlot, 11);
        Assert.True(withBall.Move.Longitudinal > 0.3f,
            $"Deep leverage must override an away-from-ball direction that points underneath; " +
            $"got ({withBall.Move.Longitudinal}, {withBall.Move.Lateral}).");
        Assert.InRange(withBall.Move.Lateral, -0.001f, 0.001f);

        DefenseScenario noBall = DefenseScenario.Create()
            .At(3, 10, 5)
            .At(11, 10, 5);
        DefenseIntent withoutBall = DefenseScenario.Plan(
            noBall, DefenseScenario.Man(11, 3), LinebackerSlot, 11);
        Assert.True(withoutBall.Move.Longitudinal > 0.3f,
            "Without a published ball the defender defaults to over-the-top leverage.");
    }

    [Fact]
    public void ManCover_DrivesAtTheReceiverWhenTheBallArrives()
    {
        DefenseScenario arriving = DefenseScenario.Create()
            .At(3, 10, 5)
            .At(11, 10.9f, 5)
            .Ball(BallPhase.InFlight, x: 10, y: 4);
        DefenseIntent contest = DefenseScenario.Plan(
            arriving, DefenseScenario.Man(11, 3), LinebackerSlot, 11);
        Assert.Equal(-1f, contest.Move.Longitudinal, 3);
        Assert.Equal(0f, contest.Move.Lateral, 3);
        Assert.True(contest.Move.Sprint);
        Assert.Equal(ContactActionKind.None, contest.Contact.Kind);
        DefenseScenario.AssertCanonical(contest);

        DefenseScenario farBall = DefenseScenario.Create()
            .At(3, 10, 5)
            .At(11, 10.9f, 5)
            .Ball(BallPhase.InFlight, x: 10, y: 20);
        DefenseIntent coverage = DefenseScenario.Plan(
            farBall, DefenseScenario.Man(11, 3), LinebackerSlot, 11);
        Assert.True(coverage.Move.Lateral < -0.2f,
            $"Outside the six-meter ball window the defender should keep leverage, not contest; " +
            $"got ({coverage.Move.Longitudinal}, {coverage.Move.Lateral}).");
    }

    [Fact]
    public void ManCover_UsesTheAssignedTargetOverTheNearestOpponent()
    {
        DefenseScenario scenario = DefenseScenario.Create()
            .At(1, 1, 0)
            .At(3, 5, 0)
            .At(11, 0, 0)
            .Ball(BallPhase.InFlight, x: 0, y: -5);
        DefenseIntent intent = DefenseScenario.Plan(
            scenario, DefenseScenario.Man(11, 3), LinebackerSlot, 11);

        // Against the assigned receiver at (5, 0) the far shoulder is (0.707, 0.707); the
        // decoy at (1, 0) would have produced a mostly lateral move.
        Assert.True(intent.Move.Longitudinal > 0.9f,
            $"Expected leverage toward the assigned target; got ({intent.Move.Longitudinal}, {intent.Move.Lateral}).");
        Assert.InRange(MathF.Abs(intent.Move.Lateral), 0f, 0.2f);
    }

    [Fact]
    public void ManCover_FallsBackToTheNearestOpponentWhenNoTargetIsSet()
    {
        DefenseScenario scenario = DefenseScenario.Create()
            .At(2, 0, 5)
            .At(11, 0, 0);
        DefenseIntent intent = DefenseScenario.Plan(
            scenario, DefenseScenario.Man(11, targetSlot: -1), LinebackerSlot, 11);
        Assert.True(intent.Move.Lateral > 0.3f,
            $"The documented fallback covers the nearest opponent; got {intent.Move.Lateral}.");
        Assert.InRange(intent.Move.Longitudinal, -0.001f, 0.3f);
    }

    [Fact]
    public void ManShell_TreatsAZoneAssignmentAsManCoverage()
    {
        DefenseScenario scenario = DefenseScenario.Create()
            .At(2, 0, 5)
            .At(11, 0, 0);
        DefenseIntent intent = DefenseScenario.Plan(
            scenario, DefenseScenario.Zone(11, 10, 0), LinebackerSlot, 11, CoverageShell.Man);

        Assert.True(intent.Move.Lateral > 0.3f,
            $"A zone assignment under the man shell must cover the nearest receiver; got " +
            $"({intent.Move.Longitudinal}, {intent.Move.Lateral}).");
        Assert.InRange(intent.Move.Longitudinal, -0.001f, 0.3f);
    }

    [Fact]
    public void Coverage_TacklesACoveredCarrierInsideFourMeters()
    {
        DefenseScenario scenario = DefenseScenario.Create()
            .At(0, 12, 5)
            .At(3, 10, 7)
            .At(11, 10, 5)
            .Ball(BallPhase.Possessed, ownerSlot: 0, x: 12, y: 5);
        DefenseIntent intent = DefenseScenario.Plan(
            scenario, DefenseScenario.Man(11, 3), LinebackerSlot, 11);

        Assert.Equal(ContactActionKind.Tackle, intent.Contact.Kind);
        Assert.True(intent.Move.Longitudinal > 0.9f,
            $"The defender should drive at the carrier; got ({intent.Move.Longitudinal}, {intent.Move.Lateral}).");
        DefenseScenario.AssertCanonical(intent);
    }

    [Fact]
    public void Coverage_StaysWithAnOpenTargetWhenTheCarrierIsNear()
    {
        DefenseScenario scenario = DefenseScenario.Create()
            .At(0, 12, 5)
            .At(3, 10, 10)
            .At(11, 10, 5)
            .Ball(BallPhase.Possessed, ownerSlot: 0, x: 12, y: 5);
        DefenseIntent intent = DefenseScenario.Plan(
            scenario, DefenseScenario.Man(11, 3), LinebackerSlot, 11);

        Assert.Equal(ContactActionKind.None, intent.Contact.Kind);
        Assert.True(intent.Move.Lateral > 0.9f,
            $"With a five-meter cushion the target is open and coverage continues; got " +
            $"({intent.Move.Longitudinal}, {intent.Move.Lateral}).");
    }

    [Fact]
    public void Coverage_DoesNotAbandonCoverageForACarrierOutsideFourMeters()
    {
        DefenseScenario scenario = DefenseScenario.Create()
            .At(0, 16, 5)
            .At(3, 10, 7)
            .At(11, 10, 5)
            .Ball(BallPhase.Possessed, ownerSlot: 0, x: 16, y: 5);
        DefenseIntent intent = DefenseScenario.Plan(
            scenario, DefenseScenario.Man(11, 3), LinebackerSlot, 11);

        Assert.Equal(ContactActionKind.None, intent.Contact.Kind);
    }

    [Fact]
    public void Coverage_NeverTacklesANonCarrier()
    {
        DefenseScenario scenario = DefenseScenario.Create()
            .At(3, 10, 5)
            .At(11, 10.9f, 5)
            .Ball(BallPhase.InFlight, x: 10, y: 4);
        DefenseIntent intent = DefenseScenario.Plan(
            scenario, DefenseScenario.Man(11, 3), LinebackerSlot, 11);

        Assert.Equal(ContactActionKind.None, intent.Contact.Kind);
        Assert.NotEqual(ContactActionKind.Tackle, intent.Contact.Kind);
    }
}
