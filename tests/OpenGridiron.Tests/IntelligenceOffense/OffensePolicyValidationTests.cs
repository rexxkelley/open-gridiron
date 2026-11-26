// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using Xunit;

namespace OpenGridiron.Tests.IntelligenceOffense;

/// <summary>Argument and definition validation for the offense policy surface.</summary>
public sealed class OffensePolicyValidationTests
{
    [Fact]
    public void Plan_RejectsInvalidInputs()
    {
        var assignment = new PlayAssignment(2, AssignmentKind.PassRoute, RouteKind.Streak);
        PlaySlot slot = OffensePolicyScenario.RouteSlot(2);
        MatchSnapshot snapshot = OffensePolicyScenario.Snapshot();

        Assert.Throws<ArgumentNullException>(
            () => OffensePolicy.Plan(null!, slot, snapshot, 2, 0));
        Assert.Throws<ArgumentNullException>(
            () => OffensePolicy.Plan(assignment, null!, snapshot, 2, 0));
        Assert.Throws<ArgumentNullException>(
            () => OffensePolicy.Plan(assignment, slot, null!, 2, 0));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => OffensePolicy.Plan(assignment, slot, snapshot, 2, -1));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => OffensePolicy.Plan(assignment, slot, snapshot, 22, 0));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => OffensePolicy.Plan(assignment, slot, snapshot, 11, 0));
        Assert.Throws<ArgumentException>(
            () => OffensePolicy.Plan(assignment, slot, snapshot, 0, 0));
        Assert.Throws<ArgumentException>(
            () => OffensePolicy.Plan(assignment, slot, snapshot, 1, 0));
        Assert.Throws<ArgumentException>(
            () => OffensePolicy.Plan(
                new PlayAssignment(2, (AssignmentKind)999), slot, snapshot, 2, 0));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => OffensePolicy.Plan(
                new PlayAssignment(2, AssignmentKind.PassRoute, (RouteKind)999), slot, snapshot, 2, 0));
        Assert.Throws<ArgumentException>(
            () => OffensePolicy.Plan(
                new PlayAssignment(2, AssignmentKind.ManCover, RouteKind.Slant, 3), slot, snapshot, 2, 0));
        Assert.Throws<ArgumentException>(
            () => OffensePolicy.Plan(
                assignment, new PlaySlot(2, (PositionRole)999, new Vector2(0f, 12f), true), snapshot, 2, 0));
        Assert.Throws<ArgumentException>(
            () => OffensePolicy.Plan(
                assignment, new PlaySlot(2, PositionRole.Receiver, new Vector2(float.NaN, 0f), true),
                snapshot, 2, 0));
    }

    [Fact]
    public void PlanQuarterback_RejectsInvalidInputs()
    {
        PlayOptions options = OffensePolicyScenario.Options();
        MatchSnapshot snapshot = OffensePolicyScenario.Snapshot();

        Assert.Throws<ArgumentNullException>(
            () => OffensePolicy.PlanQuarterback(null!, snapshot, 0, out _));
        Assert.Throws<ArgumentNullException>(
            () => OffensePolicy.PlanQuarterback(options, null!, 0, out _));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => OffensePolicy.PlanQuarterback(options, snapshot, -1, out _));

        var badShell = new PlayOptions(
            OffensePolicyScenario.OffenseDefinition(),
            OffensePolicyScenario.DefenseDefinition(),
            (CoverageShell)99);
        Assert.Throws<ArgumentOutOfRangeException>(
            () => OffensePolicy.PlanQuarterback(badShell, snapshot, 45, out _));

        var noOffense = new PlayOptions(null!, OffensePolicyScenario.DefenseDefinition());
        Assert.Throws<ArgumentException>(
            () => OffensePolicy.PlanQuarterback(noOffense, snapshot, 45, out _));

        var wrongRole = new PlayOptions(
            OffensePolicyScenario.OffenseDefinition(PositionRole.Receiver),
            OffensePolicyScenario.DefenseDefinition());
        Assert.Throws<ArgumentException>(
            () => OffensePolicy.PlanQuarterback(wrongRole, snapshot, 45, out _));

        var missingQuarterback = new MatchSnapshot(
            new MatchId(1), new SimulationTick(0), snapshot.Players.Skip(1).ToList());
        Assert.Throws<ArgumentException>(
            () => OffensePolicy.PlanQuarterback(options, missingQuarterback, 45, out _));
    }
}
