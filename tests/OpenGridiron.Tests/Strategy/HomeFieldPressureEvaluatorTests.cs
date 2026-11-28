// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Strategy;
using Xunit;

namespace OpenGridiron.Tests.Strategy;

/// <summary>
/// Issue #24 (OGR-FILM-24): the shared home-field pressure evaluator is deterministic, bounded and
/// limited to the visiting offense in a loud late-game context.
/// </summary>
public sealed class HomeFieldPressureEvaluatorTests
{
    [Fact]
    public void VisitingOffensePaysTheFixedCadenceAndHomeOffenseDoesNot()
    {
        ExhibitionSnapshot visitor = Snapshot(TeamSide.Away, quarter: 4, homeScore: 17, awayScore: 20,
            down: 3, yardsToGain: 8f);
        ExhibitionSnapshot home = visitor with { Possession = TeamSide.Home };

        HomeFieldPressureAssessment road = HomeFieldPressureEvaluator.Evaluate(visitor);
        HomeFieldPressureAssessment homeAssessment = HomeFieldPressureEvaluator.Evaluate(home);

        Assert.True(road.Applies);
        Assert.Equal(HomeFieldPressureEvaluator.MaxHeat, road.Heat);
        Assert.Equal(HomeFieldPressureEvaluator.MaxCadenceTicks, road.CadenceTicks);
        Assert.Equal(0.4f, road.CadenceSeconds, 3);
        Assert.Equal("late-one-score-pressure-down-long-yardage", road.Reason);

        Assert.False(homeAssessment.Applies);
        Assert.Equal(0, homeAssessment.Heat);
        Assert.Equal(0, homeAssessment.CadenceTicks);
        Assert.Equal(0f, homeAssessment.CadenceSeconds);
        Assert.Equal("none", homeAssessment.Reason);
    }

    [Fact]
    public void NeutralSiteRemovesTheHomeFieldEdge()
    {
        ExhibitionSnapshot visitor = Snapshot(TeamSide.Away, quarter: 4, homeScore: 17, awayScore: 20,
            down: 3, yardsToGain: 8f);

        HomeFieldPressureAssessment neutral = HomeFieldPressureEvaluator.Evaluate(visitor, neutralSite: true);
        HomeFieldPressureAssessment configuredNeutral = HomeFieldPressureEvaluator.Evaluate(
            visitor with { Config = visitor.Config with { NeutralSite = true } });

        Assert.False(neutral.Applies);
        Assert.Equal(0, neutral.Heat);
        Assert.Equal(0, neutral.CadenceTicks);
        Assert.False(configuredNeutral.Applies);
        Assert.Equal(0, configuredNeutral.CadenceTicks);
    }

    [Theory]
    [InlineData(1, 0, 1, 10f, 0)]
    [InlineData(2, 0, 3, 8f, 0)]
    [InlineData(3, 14, 1, 10f, 6)]
    [InlineData(4, 14, 1, 10f, 12)]
    public void QuarterDrivesPressureOnlyFromTheSecondHalf(
        int quarter, int deficit, int down, float yardsToGain, int expectedCadence)
    {
        ExhibitionSnapshot snapshot = Snapshot(TeamSide.Away, quarter, homeScore: deficit, awayScore: 0,
            down, yardsToGain);

        Assert.Equal(expectedCadence, HomeFieldPressureEvaluator.Evaluate(snapshot).CadenceTicks);
    }

    [Theory]
    [InlineData(14, 6)]
    [InlineData(9, 6)]
    [InlineData(8, 12)]
    [InlineData(3, 12)]
    [InlineData(0, 12)]
    public void OneScoreMarginRaisesTheCadenceTier(int margin, int expectedCadence)
    {
        ExhibitionSnapshot snapshot = Snapshot(TeamSide.Away, quarter: 3, homeScore: margin, awayScore: 0,
            down: 1, yardsToGain: 10f);

        Assert.Equal(expectedCadence, HomeFieldPressureEvaluator.Evaluate(snapshot).CadenceTicks);
    }

    [Theory]
    [InlineData(1, 10f, 6)]
    [InlineData(2, 10f, 6)]
    [InlineData(3, 2f, 12)]
    [InlineData(4, 2f, 12)]
    [InlineData(3, 7f, 24)]
    [InlineData(4, 12f, 24)]
    public void DownAndDistanceAddThePressureAndLongYardageTiers(int down, float yardsToGain, int expectedCadence)
    {
        ExhibitionSnapshot snapshot = Snapshot(TeamSide.Away, quarter: 3, homeScore: 14, awayScore: 0,
            down, yardsToGain);

        Assert.Equal(expectedCadence, HomeFieldPressureEvaluator.Evaluate(snapshot).CadenceTicks);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void KickoffsAndTriesAreExempt(bool isKickoff, bool isTry)
    {
        ExhibitionSnapshot snapshot = Snapshot(TeamSide.Away, quarter: 4, homeScore: 17, awayScore: 20,
            down: 3, yardsToGain: 8f, isKickoff: isKickoff, isTry: isTry);

        Assert.False(HomeFieldPressureEvaluator.Evaluate(snapshot).Applies);
    }

    [Fact]
    public void NonPreSnapPhasesAreExempt()
    {
        ExhibitionSnapshot snapshot = Snapshot(TeamSide.Away, quarter: 4, homeScore: 17, awayScore: 20,
            down: 3, yardsToGain: 8f, phase: ExhibitionPhase.LivePlay);

        Assert.False(HomeFieldPressureEvaluator.Evaluate(snapshot).Applies);
    }

    [Fact]
    public void CadenceIsBoundedAndDeterministic()
    {
        ExhibitionSnapshot snapshot = Snapshot(TeamSide.Away, quarter: 4, homeScore: 17, awayScore: 20,
            down: 3, yardsToGain: 8f);

        HomeFieldPressureAssessment first = HomeFieldPressureEvaluator.Evaluate(snapshot);
        HomeFieldPressureAssessment second = HomeFieldPressureEvaluator.Evaluate(snapshot);
        Assert.Equal(first, second);
        Assert.InRange(first.CadenceTicks, 0, HomeFieldPressureEvaluator.MaxCadenceTicks);
        Assert.InRange(first.Heat, 0, HomeFieldPressureEvaluator.MaxHeat);
    }

    private static ExhibitionSnapshot Snapshot(
        TeamSide possession,
        int quarter,
        int homeScore,
        int awayScore,
        int down,
        float yardsToGain,
        bool isKickoff = false,
        bool isTry = false,
        ExhibitionPhase phase = ExhibitionPhase.PreSnap)
    {
        var config = new ExhibitionConfig("cascadia-timber", "harbor-sentinels",
            ControlMode.Ai, ControlMode.Ai, RulesetCatalog.Pro2025, Seed: 24,
            QuarterLengthSeconds: 900, OvertimeEnabled: false);
        int quarterLengthTicks = config.Ruleset.QuarterLengthSeconds * ExhibitionMatch.TickRateHz;
        var clock = new GameClockState(quarter, IsOvertime: false, OvertimePeriod: 0,
            RemainingTicks: 300 * ExhibitionMatch.TickRateHz, Running: true,
            TwoMinuteWarningTriggered: false, QuarterLengthTicks: quarterLengthTicks);
        var playClock = new PlayClockState(25 * ExhibitionMatch.TickRateHz, Running: true, ResetSeconds: 40);
        float lineToGain = MathF.Min(100f, 35f + yardsToGain);
        var downState = new DownDistanceState(down, yardsToGain, LineOfScrimmageYardsFromOwnGoal: 35f,
            LineToGainYardsFromOwnGoal: lineToGain, IsGoalToGo: false, AttackSign: 1,
            IsTryAttempt: isTry, IsKickoff: isKickoff);
        var score = new ScoreState(homeScore, awayScore, [0, 0, 0, 0], [0, 0, 0, 0], 3, 3);

        return new ExhibitionSnapshot(
            new MatchId(24),
            new SimulationTick(240),
            phase,
            config,
            possession,
            KickingTeam: null,
            score,
            clock,
            playClock,
            downState,
            ActivePlaySnapshot: null,
            SelectedOffensePlayId: "shotgun-slants",
            SelectedDefensePlayId: "cover2",
            PendingPenalties: [],
            LastRuling: null,
            PlayNumber: 8,
            DriveNumber: 2,
            Winner: null,
            IsTie: false,
            StateHash: "home-field-pressure-test");
    }
}
