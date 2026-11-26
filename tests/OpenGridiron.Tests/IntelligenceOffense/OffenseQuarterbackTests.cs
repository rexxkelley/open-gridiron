// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using Xunit;

namespace OpenGridiron.Tests.IntelligenceOffense;

/// <summary>Dropback, read, throw, check-down, scramble and bounded-perception quarterback behavior.</summary>
public sealed class OffenseQuarterbackTests
{
    [Fact]
    public void Dropback_UsesBoundaryTicksAndDepth()
    {
        PlayOptions options = OffensePolicyScenario.Options();
        PlayIntent early = OffensePolicy.PlanQuarterback(
            options, OffensePolicyScenario.Snapshot(tick: 0), 0, out DecisionTrace earlyDecision);
        Assert.Equal(DecisionTrace.Dropback, earlyDecision);
        Assert.Equal(-0.7f, early.Move.Longitudinal, 3);
        Assert.Equal(0f, early.Move.Lateral);
        Assert.False(early.Move.Sprint);
        OffensePolicyScenario.AssertBounded(early);

        PlayIntent lastDropback = OffensePolicy.PlanQuarterback(
            options, OffensePolicyScenario.Snapshot(tick: 24), 24, out DecisionTrace lastDecision);
        Assert.Equal(DecisionTrace.Dropback, lastDecision);
        Assert.Equal(-0.7f, lastDropback.Move.Longitudinal, 3);

        PlayIntent afterWindow = OffensePolicy.PlanQuarterback(
            options, OffensePolicyScenario.Snapshot(tick: 25), 25, out DecisionTrace afterDecision);
        Assert.NotEqual(DecisionTrace.Dropback, afterDecision);
        Assert.Equal(0f, afterWindow.Move.Longitudinal);

        var deep = new Dictionary<int, Vector3> { [0] = new Vector3(-7f, 0f, 0f) };
        PlayIntent atDepth = OffensePolicy.PlanQuarterback(
            options, OffensePolicyScenario.Snapshot(offense: deep, tick: 10), 10, out DecisionTrace depthDecision);
        Assert.Equal(DecisionTrace.Read, depthDecision);
        Assert.Equal(0f, atDepth.Move.Longitudinal);
    }

    [Fact]
    public void Readiness_WaitsUntilTick45OrImmediatePressure()
    {
        PlayOptions options = OffensePolicyScenario.Options();
        PlayIntent beforeReady = OffensePolicy.PlanQuarterback(
            options, OffensePolicyScenario.Snapshot(tick: 44), 44, out DecisionTrace before);
        Assert.Equal(DecisionTrace.Read, before);
        Assert.Equal(BallActionKind.None, beforeReady.Ball.Kind);

        PlayIntent ready = OffensePolicy.PlanQuarterback(
            options, OffensePolicyScenario.Snapshot(tick: 45), 45, out DecisionTrace atTick);
        Assert.Equal(DecisionTrace.Throw, atTick);
        Assert.Equal(BallActionKind.Pass, ready.Ball.Kind);

        var pressure = new Dictionary<int, Vector3> { [11] = new Vector3(-4.5f, 0f, 0f) };
        PlayIntent immediate = OffensePolicy.PlanQuarterback(
            options, OffensePolicyScenario.Snapshot(defense: pressure, tick: 0), 0, out DecisionTrace immediateDecision);
        Assert.Equal(DecisionTrace.Throw, immediateDecision);
        Assert.Equal(BallActionKind.Pass, immediate.Ball.Kind);
        Assert.Equal(PassStyle.Touch, immediate.Ball.Style);
    }

    [Fact]
    public void Read_ThrowsToHighestUtilityReceiver()
    {
        PlayOptions options = OffensePolicyScenario.Options();
        var offense = new Dictionary<int, Vector3>
        {
            [2] = new Vector3(10f, 12f, 0f),
            [3] = new Vector3(6f, -12f, 0f),
            [4] = new Vector3(4f, 5f, 0f),
            [10] = new Vector3(2f, -6f, 0f)
        };
        var defense = new Dictionary<int, Vector3>
        {
            [11] = new Vector3(0f, 0f, 0f),
            [12] = new Vector3(-5f, -7f, 0f),
            [13] = new Vector3(10f, 16f, 0f),
            [14] = new Vector3(6f, -15f, 0f),
            [15] = new Vector3(4f, 7f, 0f),
            [21] = new Vector3(2f, -8f, 0f)
        };

        PlayIntent intent = OffensePolicy.PlanQuarterback(
            options, OffensePolicyScenario.Snapshot(offense, defense, tick: 45), 45, out DecisionTrace decision);

        Assert.Equal(DecisionTrace.Throw, decision);
        Assert.Equal(BallActionKind.Pass, intent.Ball.Kind);
        Assert.Equal(PassStyle.Touch, intent.Ball.Style);
        Assert.True(intent.Ball.Receiver == new PlayerId(3), "Roster slot 2 has the highest read utility.");
        OffensePolicyScenario.AssertBounded(intent);
    }

    [Fact]
    public void Read_RespectsSeparationFloor()
    {
        PlayOptions options = OffensePolicyScenario.Options();
        var offense = new Dictionary<int, Vector3>
        {
            [2] = new Vector3(15f, 10f, 0f),
            [3] = new Vector3(5f, -10f, 0f),
            [4] = new Vector3(8f, 5f, 0f)
        };
        var defense = new Dictionary<int, Vector3>
        {
            [11] = new Vector3(0f, 0f, 0f),
            [12] = new Vector3(-5f, -6f, 0f),
            [13] = new Vector3(15f, 11f, 0f),
            [14] = new Vector3(5f, -12f, 0f),
            [15] = new Vector3(8f, 7f, 0f),
            [21] = new Vector3(0f, -8f, 0f)
        };

        PlayIntent intent = OffensePolicy.PlanQuarterback(
            options, OffensePolicyScenario.Snapshot(offense, defense, tick: 45), 45, out DecisionTrace decision);

        Assert.Equal(DecisionTrace.Throw, decision);
        Assert.True(
            intent.Ball.Receiver == new PlayerId(5),
            "The deepest receiver is covered below 1.2 m and must be skipped.");
        OffensePolicyScenario.AssertBounded(intent);
    }

    [Fact]
    public void Read_TiesResolveBySlot()
    {
        PlayOptions options = OffensePolicyScenario.Options();
        var offense = new Dictionary<int, Vector3>
        {
            [2] = new Vector3(5f, 10f, 0f),
            [3] = new Vector3(5f, -10f, 0f),
            [4] = new Vector3(3f, 5f, 0f)
        };
        var defense = new Dictionary<int, Vector3>
        {
            [11] = new Vector3(0f, 0f, 0f),
            [12] = new Vector3(-5f, -6f, 0f),
            [13] = new Vector3(5f, 12f, 0f),
            [14] = new Vector3(5f, -12f, 0f),
            [15] = new Vector3(3f, 7f, 0f),
            [21] = new Vector3(0f, -8f, 0f)
        };

        PlayIntent intent = OffensePolicy.PlanQuarterback(
            options, OffensePolicyScenario.Snapshot(offense, defense, tick: 45), 45, out DecisionTrace decision);

        Assert.Equal(DecisionTrace.Throw, decision);
        Assert.True(intent.Ball.Receiver == new PlayerId(3), "Equal utilities must resolve to the lower slot.");
    }

    [Fact]
    public void Read_HoldsWhenNobodyIsOpen()
    {
        PlayOptions options = OffensePolicyScenario.Options();
        MatchSnapshot snapshot = OffensePolicyScenario.Snapshot(defense: TightCoverage(), tick: 45);

        PlayIntent intent = OffensePolicy.PlanQuarterback(options, snapshot, 45, out DecisionTrace decision);

        Assert.Equal(DecisionTrace.Read, decision);
        Assert.Equal(BallActionKind.None, intent.Ball.Kind);
        Assert.Equal(0f, intent.Move.Longitudinal);
        Assert.InRange(MathF.Abs(intent.Move.Lateral), 0f, 0.25f);
        Assert.False(intent.Move.Sprint);
        OffensePolicyScenario.AssertBounded(intent);
    }

    [Fact]
    public void Read_ScramblesUnderImmediatePressure()
    {
        PlayOptions options = OffensePolicyScenario.Options();
        Dictionary<int, Vector3> defense = TightCoverage();
        defense[11] = new Vector3(-4f, 1f, 0f);
        MatchSnapshot snapshot = OffensePolicyScenario.Snapshot(defense: defense, tick: 45);

        PlayIntent intent = OffensePolicy.PlanQuarterback(options, snapshot, 45, out DecisionTrace decision);

        Assert.Equal(DecisionTrace.Scramble, decision);
        Assert.Equal(BallActionKind.None, intent.Ball.Kind);
        Assert.Equal(0f, intent.Move.Longitudinal);
        Assert.Equal(-0.9f, intent.Move.Lateral, 3);
        Assert.False(intent.Move.Sprint);
        OffensePolicyScenario.AssertBounded(intent);
    }

    [Fact]
    public void Read_ChecksDownToTheBack()
    {
        PlayOptions options = OffensePolicyScenario.Options();
        Dictionary<int, Vector3> defense = TightCoverage();
        defense[12] = new Vector3(-5f, -4.9f, 0f);
        MatchSnapshot snapshot = OffensePolicyScenario.Snapshot(defense: defense, tick: 45);

        PlayIntent intent = OffensePolicy.PlanQuarterback(options, snapshot, 45, out DecisionTrace decision);

        Assert.Equal(DecisionTrace.CheckDown, decision);
        Assert.Equal(BallActionKind.Pass, intent.Ball.Kind);
        Assert.True(intent.Ball.Receiver == new PlayerId(2), "The check-down goes to the eligible back.");
        Assert.Equal(PassStyle.Touch, intent.Ball.Style);
        OffensePolicyScenario.AssertBounded(intent);
    }

    [Fact]
    public void Policy_IsDeterministic()
    {
        PlayOptions options = OffensePolicyScenario.Options();
        MatchSnapshot snapshot = OffensePolicyScenario.Snapshot(tick: 45);
        PlayIntent first = OffensePolicy.PlanQuarterback(options, snapshot, 45, out DecisionTrace firstDecision);

        for (int iteration = 0; iteration < 50; iteration++)
        {
            PlayIntent next = OffensePolicy.PlanQuarterback(options, snapshot, 45, out DecisionTrace decision);
            Assert.Equal(firstDecision, decision);
            Assert.Equal(first, next);
        }

        var assignment = new PlayAssignment(2, AssignmentKind.PassRoute, RouteKind.Streak);
        PlaySlot slot = OffensePolicyScenario.RouteSlot(2);
        PlayIntent route = OffensePolicy.Plan(assignment, slot, snapshot, 2, 45);
        for (int iteration = 0; iteration < 50; iteration++)
        {
            Assert.Equal(route, OffensePolicy.Plan(assignment, slot, snapshot, 2, 45));
        }
    }

    [Fact]
    public void Policy_IgnoresDefensiveIdentityAndAssignmentMetadata()
    {
        PlayOptions firstOptions = OffensePolicyScenario.Options(
            defense: OffensePolicyScenario.DefenseDefinition());
        PlayOptions secondOptions = OffensePolicyScenario.Options(
            defense: OffensePolicyScenario.DefenseDefinition(zoneOffset: 12f));
        Assert.NotEqual(
            firstOptions.Defense.Assignments[0].ZoneCenter,
            secondOptions.Defense.Assignments[0].ZoneCenter);

        var offense = new Dictionary<int, Vector3> { [2] = new Vector3(5f, 10f, 0f) };
        Dictionary<int, Vector3> firstDefense = BlindnessCoverage(
            slot13: new Vector3(5f, 14f, 0f), slot21: new Vector3(0f, -7f, 0f));
        Dictionary<int, Vector3> secondDefense = BlindnessCoverage(
            slot13: new Vector3(0f, -7f, 0f), slot21: new Vector3(5f, 14f, 0f));

        PlayIntent first = OffensePolicy.PlanQuarterback(
            firstOptions,
            OffensePolicyScenario.Snapshot(offense, firstDefense, tick: 45),
            45,
            out DecisionTrace firstDecision);
        PlayIntent second = OffensePolicy.PlanQuarterback(
            secondOptions,
            OffensePolicyScenario.Snapshot(offense, secondDefense, tick: 45),
            45,
            out DecisionTrace secondDecision);
        var shellOnly = new PlayOptions(
            OffensePolicyScenario.OffenseDefinition(),
            OffensePolicyScenario.DefenseDefinition(),
            CoverageShell.Cover3);
        PlayIntent third = OffensePolicy.PlanQuarterback(
            shellOnly,
            OffensePolicyScenario.Snapshot(offense, firstDefense, tick: 45),
            45,
            out DecisionTrace thirdDecision);

        Assert.Equal(DecisionTrace.Throw, firstDecision);
        Assert.Equal(firstDecision, secondDecision);
        Assert.Equal(firstDecision, thirdDecision);
        Assert.True(first.Ball.Receiver == new PlayerId(3), "The geometrically open receiver is roster slot 2.");
        Assert.Equal(first, second);
        Assert.Equal(first, third);
    }

    private static Dictionary<int, Vector3> TightCoverage() => new()
    {
        [11] = new Vector3(0f, 0f, 0f),
        [12] = new Vector3(-5f, -4.5f, 0f),
        [13] = new Vector3(0f, 12.5f, 0f),
        [14] = new Vector3(0f, -12.5f, 0f),
        [15] = new Vector3(0f, 6.5f, 0f),
        [21] = new Vector3(0f, -6.5f, 0f)
    };

    private static Dictionary<int, Vector3> BlindnessCoverage(Vector3 slot13, Vector3 slot21) => new()
    {
        [11] = new Vector3(0f, 0f, 0f),
        [12] = new Vector3(-5f, -6f, 0f),
        [13] = slot13,
        [14] = new Vector3(0f, -12.5f, 0f),
        [15] = new Vector3(0f, 6.5f, 0f),
        [21] = slot21
    };
}
