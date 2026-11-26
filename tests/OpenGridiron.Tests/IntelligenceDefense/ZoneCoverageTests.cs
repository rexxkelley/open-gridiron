// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using Xunit;

namespace OpenGridiron.Tests.IntelligenceDefense;

/// <summary>Cover 2 halves, Cover 3 thirds, bounded underneath reactions and zone carrier pursuit.</summary>
public sealed class ZoneCoverageTests
{
    [Fact]
    public void Cover2_DeepHalfAnchorsAtSixtyPercentOfTheDrop()
    {
        DefenseScenario scenario = DefenseScenario.Create()
            .At(12, 9.5f, 10);
        PlaySlot safety = DefenseScenario.Slot(12, PositionRole.Safety, x: 0, y: 10);
        DefenseIntent inside = DefenseScenario.Plan(
            scenario, DefenseScenario.Zone(12, 12, 10, depth: 12), safety, 12, CoverageShell.Cover2);

        // The landmark is (0, 10) + 0.6 * ((12, 10) - (0, 10)) = (7.2, 10), so a safety at
        // 9.5 must retreat; a full drop to the zone center would move him forward.
        Assert.True(inside.Move.Longitudinal < -0.5f,
            $"Expected a retreat to the 60 percent landmark; got ({inside.Move.Longitudinal}, {inside.Move.Lateral}).");
        Assert.InRange(inside.Move.Lateral, -0.001f, 0.001f);
        Assert.False(inside.Move.Sprint);
        Assert.Equal(ContactActionKind.None, inside.Contact.Kind);
        DefenseScenario.AssertCanonical(inside);

        DefenseScenario shallow = DefenseScenario.Create()
            .At(12, 3, 10);
        DefenseIntent forward = DefenseScenario.Plan(
            shallow, DefenseScenario.Zone(12, 12, 10, depth: 12), safety, 12, CoverageShell.Cover2);
        Assert.True(forward.Move.Longitudinal > 0.9f,
            $"A safety short of the landmark must drop; got {forward.Move.Longitudinal}.");
    }

    [Fact]
    public void Cover2_UnderneathReactsHalfwayToTheNearestReceiver()
    {
        DefenseScenario scenario = DefenseScenario.Create()
            .At(2, 8, -5)
            .At(13, 5.5f, -5);
        PlaySlot linebacker = DefenseScenario.Slot(13, PositionRole.Linebacker, x: 0, y: -5);
        DefenseIntent intent = DefenseScenario.Plan(
            scenario, DefenseScenario.Zone(13, 4, -5), linebacker, 13, CoverageShell.Cover2);

        // The zone center is (4, -5), the receiver is (8, -5) and the reaction point is (6, -5).
        // Dropping only to the zone center would move the defender backward.
        Assert.True(intent.Move.Longitudinal > 0.3f,
            $"Expected the halfway reaction point; got ({intent.Move.Longitudinal}, {intent.Move.Lateral}).");
        Assert.InRange(intent.Move.Lateral, -0.001f, 0.001f);
        Assert.Equal(ContactActionKind.None, intent.Contact.Kind);
    }

    [Fact]
    public void Cover2_UnderneathIgnoresReceiversOutsideEightMeters()
    {
        DefenseScenario scenario = DefenseScenario.Create()
            .At(2, 14, -5)
            .At(13, 5.5f, -5);
        PlaySlot linebacker = DefenseScenario.Slot(13, PositionRole.Linebacker, x: 0, y: -5);
        DefenseIntent intent = DefenseScenario.Plan(
            scenario, DefenseScenario.Zone(13, 4, -5), linebacker, 13, CoverageShell.Cover2);

        Assert.True(intent.Move.Longitudinal < -0.3f,
            $"A receiver at 8.5 m is outside the reaction radius; got {intent.Move.Longitudinal}.");
    }

    [Fact]
    public void Cover2_ReactionIsBoundedToTheHalfwayPoint()
    {
        DefenseScenario scenario = DefenseScenario.Create()
            .At(2, 6, 0)
            .At(13, 4, 0);
        PlaySlot linebacker = DefenseScenario.Slot(13, PositionRole.Linebacker, x: 0, y: 0);
        DefenseIntent intent = DefenseScenario.Plan(
            scenario, DefenseScenario.Zone(13, 0, 0), linebacker, 13, CoverageShell.Cover2);

        // Halfway is (3, 0), so the defender at 4 retreats. Driving all the way to the receiver
        // at (6, 0) would move him forward.
        Assert.True(intent.Move.Longitudinal < -0.3f,
            $"Expected the bounded halfway point; got {intent.Move.Longitudinal}.");
    }

    [Fact]
    public void Cover3_MiddleSafetyPlaysEightMetersDeeperThanTheZoneCenter()
    {
        PlaySlot safety = DefenseScenario.Slot(12, PositionRole.Safety, x: 6, y: 0);
        DefenseScenario below = DefenseScenario.Create().At(12, 17, 0);
        DefenseIntent forward = DefenseScenario.Plan(
            below, DefenseScenario.Zone(12, 10, 0, depth: 15), safety, 12, CoverageShell.Cover3);
        Assert.True(forward.Move.Longitudinal > 0.3f,
            $"The middle landmark is (18, 0); got {forward.Move.Longitudinal}.");

        DefenseScenario beyond = DefenseScenario.Create().At(12, 19, 0);
        DefenseIntent back = DefenseScenario.Plan(
            beyond, DefenseScenario.Zone(12, 10, 0, depth: 15), safety, 12, CoverageShell.Cover3);
        Assert.True(back.Move.Longitudinal < -0.3f,
            $"A safety past the (18, 0) landmark must retreat; got {back.Move.Longitudinal}.");
    }

    [Fact]
    public void Cover3_CornerbackSinksIntoTheThird()
    {
        DefenseScenario scenario = DefenseScenario.Create().At(14, 10, 8);
        PlaySlot corner = DefenseScenario.Slot(14, PositionRole.Cornerback, x: 8, y: 8);
        DefenseIntent intent = DefenseScenario.Plan(
            scenario, DefenseScenario.Zone(14, 12, 8, depth: 12), corner, 14, CoverageShell.Cover3);

        Assert.True(intent.Move.Longitudinal > 0.6f,
            $"The corner should sink toward (12, 8); got ({intent.Move.Longitudinal}, {intent.Move.Lateral}).");
        Assert.InRange(intent.Move.Lateral, -0.001f, 0.001f);
    }

    [Fact]
    public void Cover3_CornerbackDrivesOnAReceiverEnteringSixMeters()
    {
        DefenseScenario scenario = DefenseScenario.Create()
            .At(2, 10, 12)
            .At(14, 10, 8);
        PlaySlot corner = DefenseScenario.Slot(14, PositionRole.Cornerback, x: 8, y: 8);
        DefenseIntent intent = DefenseScenario.Plan(
            scenario, DefenseScenario.Zone(14, 12, 8, depth: 12), corner, 14, CoverageShell.Cover3);

        Assert.True(intent.Move.Lateral > 0.99f,
            $"The corner should drive at the receiver at (10, 12); got " +
            $"({intent.Move.Longitudinal}, {intent.Move.Lateral}).");
        Assert.InRange(intent.Move.Longitudinal, -0.001f, 0.001f);
        Assert.True(intent.Move.Sprint);
        Assert.Equal(ContactActionKind.None, intent.Contact.Kind);
    }

    [Fact]
    public void Cover3_CornerbackDoesNotDriveOutsideSixMeters()
    {
        DefenseScenario scenario = DefenseScenario.Create()
            .At(2, 10, 15)
            .At(14, 10, 8);
        PlaySlot corner = DefenseScenario.Slot(14, PositionRole.Cornerback, x: 8, y: 8);
        DefenseIntent intent = DefenseScenario.Plan(
            scenario, DefenseScenario.Zone(14, 12, 8, depth: 12), corner, 14, CoverageShell.Cover3);

        Assert.True(intent.Move.Longitudinal > 0.6f,
            $"A receiver at 7 m is outside the corner drive radius; got " +
            $"({intent.Move.Longitudinal}, {intent.Move.Lateral}).");
    }

    [Fact]
    public void Cover3_UnderneathReactsHalfwayWithinEightMeters()
    {
        DefenseScenario scenario = DefenseScenario.Create()
            .At(2, 8, 0)
            .At(13, 5.5f, 0);
        PlaySlot linebacker = DefenseScenario.Slot(13, PositionRole.Linebacker, x: 0, y: 0);
        DefenseIntent intent = DefenseScenario.Plan(
            scenario, DefenseScenario.Zone(13, 4, 0), linebacker, 13, CoverageShell.Cover3);

        Assert.True(intent.Move.Longitudinal > 0.3f,
            $"Expected the (6, 0) halfway reaction; got {intent.Move.Longitudinal}.");
    }

    [Fact]
    public void ZoneCoverage_TacklesACoveredCarrierInsideFourMeters()
    {
        DefenseScenario scenario = DefenseScenario.Create()
            .At(0, 4, 0)
            .At(2, 2, 1.5f)
            .At(13, 2, 0)
            .Ball(BallPhase.Possessed, ownerSlot: 0, x: 4, y: 0);
        PlaySlot linebacker = DefenseScenario.Slot(13, PositionRole.Linebacker, x: 0, y: 0);
        DefenseIntent intent = DefenseScenario.Plan(
            scenario, DefenseScenario.Zone(13, 4, 0), linebacker, 13, CoverageShell.Cover2);

        Assert.Equal(ContactActionKind.Tackle, intent.Contact.Kind);
        Assert.True(intent.Move.Longitudinal > 0.9f,
            $"The zone defender should drive at the carrier; got " +
            $"({intent.Move.Longitudinal}, {intent.Move.Lateral}).");
    }
}
