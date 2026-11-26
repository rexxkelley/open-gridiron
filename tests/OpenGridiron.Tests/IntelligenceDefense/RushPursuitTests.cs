// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using Xunit;

namespace OpenGridiron.Tests.IntelligenceDefense;

/// <summary>Rush closing-time lead, loose-ball recovery, carrier pursuit and contain landmarks.</summary>
public sealed class RushPursuitTests
{
    private static readonly PlaySlot DefenderSlot = DefenseScenario.Slot(11, PositionRole.Linebacker);
    private static readonly PlaySlot PursuerSlot = DefenseScenario.Slot(12, PositionRole.Safety);

    [Fact]
    public void Rush_LeadsTheQuarterbackByTheClosingTime()
    {
        DefenseScenario scenario = DefenseScenario.Create()
            .At(0, 0, 0, velocityY: 5)
            .At(11, -6, 0)
            .Ball(BallPhase.Possessed, ownerSlot: 0, x: 0, y: 0);
        DefenseIntent intent = DefenseScenario.Plan(
            scenario, DefenseScenario.Rush(11), DefenderSlot, 11);

        // Distance 6 gives lead = clamp(6/7, 0.05, 0.4) = 0.4 s, so the intercept is (0, 2).
        Assert.True(intent.Move.Longitudinal > 0.9f,
            $"Expected a rush toward the led quarterback; got ({intent.Move.Longitudinal}, {intent.Move.Lateral}).");
        Assert.True(intent.Move.Lateral > 0.3f,
            $"The 0.4 s lead must carry the quarterback's lateral velocity; got {intent.Move.Lateral}.");
        Assert.InRange(intent.Move.Lateral / intent.Move.Longitudinal, 0.32f, 0.34f);
        Assert.True(intent.Move.Sprint);
        Assert.Equal(ContactActionKind.None, intent.Contact.Kind);
        DefenseScenario.AssertCanonical(intent);
    }

    [Fact]
    public void Rush_TacklesInsideTwoPointFiveMeters()
    {
        DefenseScenario scenario = DefenseScenario.Create()
            .At(0, 0, 0)
            .At(11, 2, 0)
            .Ball(BallPhase.Possessed, ownerSlot: 0, x: 0, y: 0);
        DefenseIntent intent = DefenseScenario.Plan(
            scenario, DefenseScenario.Rush(11), DefenderSlot, 11);

        Assert.Equal(ContactActionKind.Tackle, intent.Contact.Kind);
        Assert.Equal(-1f, intent.Move.Longitudinal, 3);
        Assert.Equal(0f, intent.Move.Lateral, 3);
        DefenseScenario.AssertCanonical(intent);
    }

    [Fact]
    public void Rush_DoesNotTackleOutsideTwoPointFiveMeters()
    {
        DefenseScenario scenario = DefenseScenario.Create()
            .At(0, 0, 0)
            .At(11, 2.6f, 0)
            .Ball(BallPhase.Possessed, ownerSlot: 0, x: 0, y: 0);
        DefenseIntent intent = DefenseScenario.Plan(
            scenario, DefenseScenario.Rush(11), DefenderSlot, 11);

        Assert.Equal(ContactActionKind.None, intent.Contact.Kind);
        Assert.True(intent.Move.Longitudinal < -0.8f,
            $"The rusher should keep closing; got {intent.Move.Longitudinal}.");
    }

    [Fact]
    public void Rush_DoesNotTackleAfterTheThrow()
    {
        DefenseScenario scenario = DefenseScenario.Create()
            .At(0, 0, 0)
            .At(11, 1, 0)
            .Ball(BallPhase.InFlight, x: 5, y: 0);
        DefenseIntent intent = DefenseScenario.Plan(
            scenario, DefenseScenario.Rush(11), DefenderSlot, 11);

        Assert.Equal(ContactActionKind.None, intent.Contact.Kind);
    }

    [Theory]
    [InlineData(BallPhase.Loose)]
    [InlineData(BallPhase.Grounded)]
    public void Pursue_RecoversALooseBall(BallPhase phase)
    {
        DefenseScenario scenario = DefenseScenario.Create()
            .At(12, 0, 0)
            .Ball(phase, x: 5, y: 5);
        DefenseIntent intent = DefenseScenario.Plan(
            scenario, DefenseScenario.Pursue(12), PursuerSlot, 12);

        Assert.Equal(ContactActionKind.Recover, intent.Contact.Kind);
        Assert.True(intent.Move.Longitudinal > 0.6f);
        Assert.True(intent.Move.Lateral > 0.6f);
        DefenseScenario.AssertCanonical(intent);
    }

    [Fact]
    public void Pursue_LeadsALiveCarrier()
    {
        DefenseScenario scenario = DefenseScenario.Create()
            .At(0, 0, 0, velocityY: 6)
            .At(12, 10, 0)
            .Ball(BallPhase.Possessed, ownerSlot: 0, x: 0, y: 0);
        DefenseIntent intent = DefenseScenario.Plan(
            scenario, DefenseScenario.Pursue(12), PursuerSlot, 12);

        // Distance 10 clamps the lead to 0.4 s, so the intercept is (0, 2.4).
        Assert.True(intent.Move.Longitudinal < -0.9f,
            $"Expected a downfield pursuit; got ({intent.Move.Longitudinal}, {intent.Move.Lateral}).");
        Assert.True(intent.Move.Lateral > 0.2f,
            $"The lead must carry the carrier's lateral velocity; got {intent.Move.Lateral}.");
        Assert.Equal(ContactActionKind.None, intent.Contact.Kind);
    }

    [Fact]
    public void Pursue_TacklesInsideTwoPointFiveMeters()
    {
        DefenseScenario scenario = DefenseScenario.Create()
            .At(0, 0, 0)
            .At(12, 2, 0)
            .Ball(BallPhase.Possessed, ownerSlot: 0, x: 0, y: 0);
        DefenseIntent intent = DefenseScenario.Plan(
            scenario, DefenseScenario.Pursue(12), PursuerSlot, 12);

        Assert.Equal(ContactActionKind.Tackle, intent.Contact.Kind);
        Assert.Equal(-1f, intent.Move.Longitudinal, 3);
        DefenseScenario.AssertCanonical(intent);
    }

    [Fact]
    public void Pursue_DoesNotTackleOutsideTwoPointFiveMeters()
    {
        DefenseScenario scenario = DefenseScenario.Create()
            .At(0, 0, 0)
            .At(12, 2.6f, 0)
            .Ball(BallPhase.Possessed, ownerSlot: 0, x: 0, y: 0);
        DefenseIntent intent = DefenseScenario.Plan(
            scenario, DefenseScenario.Pursue(12), PursuerSlot, 12);

        Assert.Equal(ContactActionKind.None, intent.Contact.Kind);
    }

    [Fact]
    public void Pursue_ChasesAnInFlightBallWithoutContact()
    {
        DefenseScenario scenario = DefenseScenario.Create()
            .At(12, 0, 0)
            .Ball(BallPhase.InFlight, x: 20, y: 5);
        DefenseIntent intent = DefenseScenario.Plan(
            scenario, DefenseScenario.Pursue(12), PursuerSlot, 12);

        Assert.True(intent.Move.Longitudinal > 0.9f,
            $"The pursuer should close on the flight; got ({intent.Move.Longitudinal}, {intent.Move.Lateral}).");
        Assert.Equal(ContactActionKind.None, intent.Contact.Kind);
    }

    [Fact]
    public void Contain_ClampsTheCarrierLateralLandmark()
    {
        DefenseScenario scenario = DefenseScenario.Create()
            .At(0, 0, 20)
            .At(13, 0, 10)
            .Ball(BallPhase.Possessed, ownerSlot: 0, x: 0, y: 20);
        PlaySlot contain = DefenseScenario.Slot(13, PositionRole.Cornerback, x: 0, y: 10);
        DefenseIntent intent = DefenseScenario.Plan(
            scenario, DefenseScenario.Contain(13, 0, 10), contain, 13);

        // Carrier Y 20 clamps to 3, so the landmark is (0, 13).
        Assert.Equal(0f, intent.Move.Longitudinal, 3);
        Assert.InRange(intent.Move.Lateral, 0.69f, 0.71f);
        Assert.False(intent.Move.Sprint);
        Assert.Equal(ContactActionKind.None, intent.Contact.Kind);
        DefenseScenario.AssertCanonical(intent);
    }

    [Fact]
    public void Contain_ClampsToTheNegativeSide()
    {
        DefenseScenario scenario = DefenseScenario.Create()
            .At(0, 0, -20)
            .At(13, 0, 10)
            .Ball(BallPhase.Possessed, ownerSlot: 0, x: 0, y: -20);
        PlaySlot contain = DefenseScenario.Slot(13, PositionRole.Cornerback, x: 0, y: 10);
        DefenseIntent intent = DefenseScenario.Plan(
            scenario, DefenseScenario.Contain(13, 0, 10), contain, 13);

        Assert.Equal(0f, intent.Move.Longitudinal, 3);
        Assert.InRange(intent.Move.Lateral, -0.71f, -0.69f);
    }

    [Fact]
    public void Contain_CapsTheApproachMagnitude()
    {
        DefenseScenario scenario = DefenseScenario.Create()
            .At(0, 0, 20)
            .At(13, 0, 12)
            .Ball(BallPhase.Possessed, ownerSlot: 0, x: 0, y: 20);
        PlaySlot contain = DefenseScenario.Slot(13, PositionRole.Cornerback, x: 0, y: 10);
        DefenseIntent intent = DefenseScenario.Plan(
            scenario, DefenseScenario.Contain(13, 0, 10), contain, 13);

        Assert.InRange(DefenseScenario.Magnitude(intent), 0.34f, 0.71f);
        Assert.False(intent.Move.Sprint);
    }

    [Fact]
    public void Contain_UsesTheBallPositionWhenThereIsNoCarrier()
    {
        DefenseScenario scenario = DefenseScenario.Create()
            .At(13, 0, 10)
            .Ball(BallPhase.Loose, x: 0, y: 20);
        PlaySlot contain = DefenseScenario.Slot(13, PositionRole.Cornerback, x: 0, y: 10);
        DefenseIntent intent = DefenseScenario.Plan(
            scenario, DefenseScenario.Contain(13, 0, 10), contain, 13);

        Assert.InRange(intent.Move.Lateral, 0.69f, 0.71f);
        Assert.Equal(ContactActionKind.None, intent.Contact.Kind);
    }
}
