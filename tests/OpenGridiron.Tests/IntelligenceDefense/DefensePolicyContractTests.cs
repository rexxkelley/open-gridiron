// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using Xunit;

namespace OpenGridiron.Tests.IntelligenceDefense;

/// <summary>Assignment blindness, deterministic replay and defensive input validation.</summary>
public sealed class DefensePolicyContractTests
{
    private static readonly PlaySlot DefenderSlot =
        DefenseScenario.Slot(11, PositionRole.Linebacker, x: 0, y: 5);

    [Fact]
    public void Plan_IgnoresThePublishedIntelligenceProjection()
    {
        PlayAssignment assignment = DefenseScenario.Man(11, 3);
        DefenseScenario geometry = DefenseScenario.Create()
            .At(0, 6, 2)
            .At(3, 10, 7)
            .At(11, 10, 5)
            .Ball(BallPhase.Possessed, ownerSlot: 0, x: 6, y: 2);
        DefenseIntent baseline = DefensePolicy.Plan(
            assignment, DefenderSlot, geometry.Build(), 11, CoverageShell.Man, DefenseScenario.Tick);

        DefenseScenario slantProjection = DefenseScenario.Create()
            .At(0, 6, 2)
            .At(3, 10, 7)
            .At(11, 10, 5)
            .Ball(BallPhase.Possessed, ownerSlot: 0, x: 6, y: 2)
            .WithIntelligence(RouteKind.Slant);
        DefenseIntent withSlant = DefensePolicy.Plan(
            assignment, DefenderSlot, slantProjection.Build(), 11, CoverageShell.Man, DefenseScenario.Tick);

        DefenseScenario postProjection = DefenseScenario.Create()
            .At(0, 6, 2)
            .At(3, 10, 7)
            .At(11, 10, 5)
            .Ball(BallPhase.Possessed, ownerSlot: 0, x: 6, y: 2)
            .WithIntelligence(RouteKind.Post);
        DefenseIntent withPost = DefensePolicy.Plan(
            assignment, DefenderSlot, postProjection.Build(), 11, CoverageShell.Man, DefenseScenario.Tick);

        // The policy signature exposes no opposing play definition; the only published assignment
        // source is the intelligence projection, and changing it must not move the defender.
        Assert.Equal(baseline, withSlant);
        Assert.Equal(baseline, withPost);
        Assert.NotEqual(default, baseline);
    }

    [Fact]
    public void Plan_IsDeterministicForIdenticalInputs()
    {
        PlayAssignment assignment = DefenseScenario.Zone(11, 8, 4, depth: 12);
        DefenseScenario scenario = DefenseScenario.Create()
            .At(2, 6, 4)
            .At(11, 3, 4);
        MatchSnapshot first = scenario.Build();
        MatchSnapshot second = scenario.Build();

        DefenseIntent expected = DefensePolicy.Plan(
            assignment, DefenderSlot, first, 11, CoverageShell.Cover2, DefenseScenario.Tick);
        for (int i = 0; i < 8; i++)
        {
            Assert.Equal(expected, DefensePolicy.Plan(
                assignment, DefenderSlot, first, 11, CoverageShell.Cover2, DefenseScenario.Tick));
            Assert.Equal(expected, DefensePolicy.Plan(
                assignment, DefenderSlot, second, 11, CoverageShell.Cover2, DefenseScenario.Tick));
        }

        Assert.NotEqual(default, expected);
        DefenseScenario.AssertCanonical(expected);
    }

    [Fact]
    public void Plan_RejectsNullInputs()
    {
        MatchSnapshot snapshot = DefenseScenario.Create().At(11, 0, 0).Build();
        PlaySlot slot = DefenseScenario.Slot(11, PositionRole.Linebacker);
        PlayAssignment assignment = DefenseScenario.Man(11, 3);

        Assert.Throws<ArgumentNullException>(() =>
            DefensePolicy.Plan(null!, slot, snapshot, 11, CoverageShell.Man, 1));
        Assert.Throws<ArgumentNullException>(() =>
            DefensePolicy.Plan(assignment, null!, snapshot, 11, CoverageShell.Man, 1));
        Assert.Throws<ArgumentNullException>(() =>
            DefensePolicy.Plan(assignment, slot, null!, 11, CoverageShell.Man, 1));
    }

    [Fact]
    public void Plan_RejectsAnUndefinedShell()
    {
        MatchSnapshot snapshot = DefenseScenario.Create().At(11, 0, 0).Build();
        PlaySlot slot = DefenseScenario.Slot(11, PositionRole.Linebacker);
        PlayAssignment assignment = DefenseScenario.Man(11, 3);

        Assert.Throws<ArgumentException>(() =>
            DefensePolicy.Plan(assignment, slot, snapshot, 11, (CoverageShell)99, 1));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(22)]
    public void Plan_RejectsAnOutOfRangePlayerSlot(int playerSlot)
    {
        MatchSnapshot snapshot = DefenseScenario.Create().At(11, 0, 0).Build();
        PlaySlot slot = DefenseScenario.Slot(11, PositionRole.Linebacker);
        PlayAssignment assignment = DefenseScenario.Man(11, 3);

        Assert.Throws<ArgumentException>(() =>
            DefensePolicy.Plan(assignment, slot, snapshot, playerSlot, CoverageShell.Man, 1));
    }

    [Fact]
    public void Plan_RejectsANegativeTick()
    {
        MatchSnapshot snapshot = DefenseScenario.Create().At(11, 0, 0).Build();
        PlaySlot slot = DefenseScenario.Slot(11, PositionRole.Linebacker);
        PlayAssignment assignment = DefenseScenario.Man(11, 3);

        Assert.Throws<ArgumentException>(() =>
            DefensePolicy.Plan(assignment, slot, snapshot, 11, CoverageShell.Man, -1));
    }

    [Theory]
    [InlineData(-2)]
    [InlineData(22)]
    public void Plan_RejectsAnOutOfRangeTargetSlot(int targetSlot)
    {
        MatchSnapshot snapshot = DefenseScenario.Create().At(11, 0, 0).Build();
        PlaySlot slot = DefenseScenario.Slot(11, PositionRole.Linebacker);
        PlayAssignment assignment = DefenseScenario.Man(11, targetSlot);

        Assert.Throws<ArgumentException>(() =>
            DefensePolicy.Plan(assignment, slot, snapshot, 11, CoverageShell.Man, 1));
    }

    [Fact]
    public void Plan_RejectsNonDefensiveAndUndefinedAssignments()
    {
        MatchSnapshot snapshot = DefenseScenario.Create().At(11, 0, 0).Build();
        PlaySlot slot = DefenseScenario.Slot(11, PositionRole.Linebacker);

        var route = new PlayAssignment(11, AssignmentKind.PassRoute, Route: RouteKind.Slant);
        Assert.Throws<ArgumentException>(() =>
            DefensePolicy.Plan(route, slot, snapshot, 11, CoverageShell.Man, 1));

        var undefined = new PlayAssignment(11, (AssignmentKind)99);
        Assert.Throws<ArgumentException>(() =>
            DefensePolicy.Plan(undefined, slot, snapshot, 11, CoverageShell.Man, 1));
    }

    [Fact]
    public void Plan_RejectsAnUndefinedRoleAndNonFiniteGeometry()
    {
        MatchSnapshot snapshot = DefenseScenario.Create().At(11, 0, 0).Build();
        PlayAssignment assignment = DefenseScenario.Zone(11, 4, 0);

        var undefinedRole = new PlaySlot(11, (PositionRole)99, Vector2.Zero, Eligible: false);
        Assert.Throws<ArgumentException>(() =>
            DefensePolicy.Plan(assignment, undefinedRole, snapshot, 11, CoverageShell.Cover2, 1));

        var badAlignment = new PlaySlot(
            11, PositionRole.Linebacker, new Vector2(float.PositiveInfinity, 0), Eligible: false);
        Assert.Throws<ArgumentException>(() =>
            DefensePolicy.Plan(assignment, badAlignment, snapshot, 11, CoverageShell.Cover2, 1));

        var badZone = new PlayAssignment(
            11, AssignmentKind.ZoneCover, ZoneCenter: new Vector2(float.NaN, 0));
        Assert.Throws<ArgumentException>(() =>
            DefensePolicy.Plan(badZone, DefenderSlot, snapshot, 11, CoverageShell.Cover2, 1));

        var badDepth = new PlayAssignment(
            11, AssignmentKind.ZoneCover, ZoneCenter: Vector2.Zero, DepthMeters: float.NaN);
        Assert.Throws<ArgumentException>(() =>
            DefensePolicy.Plan(badDepth, DefenderSlot, snapshot, 11, CoverageShell.Cover2, 1));
    }

    [Fact]
    public void Plan_RejectsMismatchedSlots()
    {
        MatchSnapshot snapshot = DefenseScenario.Create().At(11, 0, 0).Build();
        PlaySlot slot = DefenseScenario.Slot(11, PositionRole.Linebacker);

        var wrongAssignment = DefenseScenario.Man(12, 3);
        Assert.Throws<ArgumentException>(() =>
            DefensePolicy.Plan(wrongAssignment, slot, snapshot, 11, CoverageShell.Man, 1));

        PlaySlot wrongSlot = DefenseScenario.Slot(12, PositionRole.Linebacker);
        PlayAssignment assignment = DefenseScenario.Man(11, 3);
        Assert.Throws<ArgumentException>(() =>
            DefensePolicy.Plan(assignment, wrongSlot, snapshot, 11, CoverageShell.Man, 1));
    }

    [Fact]
    public void Plan_RejectsAMissingRosterSlot()
    {
        var players = new List<PlayerSnapshot>(11);
        for (int rosterSlot = 0; rosterSlot < 11; rosterSlot++)
        {
            players.Add(DefenseScenario.Player(rosterSlot, new Vector2(rosterSlot, 0), Vector2.Zero));
        }

        var partial = new MatchSnapshot(new MatchId(1), new SimulationTick(1), players);
        PlaySlot slot = DefenseScenario.Slot(11, PositionRole.Linebacker);
        PlayAssignment assignment = DefenseScenario.Man(11, 3);

        Assert.Throws<ArgumentException>(() =>
            DefensePolicy.Plan(assignment, slot, partial, 11, CoverageShell.Man, 1));
    }
}
