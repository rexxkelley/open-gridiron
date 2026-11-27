// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Rules;
using Xunit;

namespace OpenGridiron.Tests.Exhibition;

public sealed class GameProgressionTests
{
    private readonly ExhibitionGameProgression _progression = new(RulesetCatalog.Pro2025);

    [Theory]
    [InlineData(-5f, 0.001f, 10.001f, 10f, false)]
    [InlineData(0.001f, 0.001f, 10.001f, 10f, false)]
    [InlineData(25f, 25f, 35f, 10f, false)]
    [InlineData(50f, 50f, 60f, 10f, false)]
    [InlineData(89.999f, 89.999f, 99.999f, 10f, false)]
    [InlineData(90f, 90f, 100f, 10f, true)]
    [InlineData(95f, 95f, 100f, 5f, true)]
    [InlineData(99.999f, 99.999f, 100f, 0.001f, true)]
    [InlineData(1000f, 99.999f, 100f, 0.001f, true)]
    public void StartSeriesClampsSpotsAndBuildsGoalToGo(float input, float spot, float lineToGain,
        float yardsToGain, bool goalToGo)
    {
        DownDistanceState down = _progression.StartSeries(input, 1);
        Assert.Equal(1, down.Down);
        Assert.Equal(spot, down.LineOfScrimmageYardsFromOwnGoal, 3);
        Assert.Equal(lineToGain, down.LineToGainYardsFromOwnGoal, 3);
        Assert.Equal(yardsToGain, down.YardsToGain, 3);
        Assert.Equal(goalToGo, down.IsGoalToGo);
        Assert.Equal(1, down.AttackSign);
        Assert.False(down.IsTryAttempt);
        Assert.False(down.IsKickoff);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(-2)]
    public void StartSeriesRejectsInvalidDirection(int sign)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => _progression.StartSeries(25, sign));
    }

    [Fact]
    public void StartSeriesRejectsNonFiniteSpot()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => _progression.StartSeries(float.NaN, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => _progression.StartSeries(float.PositiveInfinity, -1));
    }

    [Fact]
    public void TickClockCountsDownToZeroAndNeverGoesNegative()
    {
        GameClockState clock = ExhibitionPolicyFixture.Clock(1, remainingTicks: 2);
        GameClockState first = _progression.TickClock(clock);
        Assert.Equal(1, first.RemainingTicks);
        Assert.True(first.Running);
        GameClockState second = _progression.TickClock(first);
        Assert.Equal(0, second.RemainingTicks);
        Assert.False(second.Running);
        GameClockState third = _progression.TickClock(second);
        Assert.Equal(0, third.RemainingTicks);
        Assert.False(third.Running);
        GameClockState negative = _progression.TickClock(clock with { RemainingTicks = -10 });
        Assert.Equal(0, negative.RemainingTicks);
        Assert.False(negative.Running);
    }

    [Fact]
    public void StoppedClockDoesNotAdvance()
    {
        GameClockState clock = ExhibitionPolicyFixture.Clock(1, remainingTicks: 500, running: false);
        Assert.Equal(clock, _progression.TickClock(clock));
    }

    [Theory]
    [InlineData(2, false, 5)]
    [InlineData(4, false, 5)]
    [InlineData(5, true, 6)]
    public void TwoMinuteWarningCrossesExactlyOnce(int quarter, bool overtime, int overtimePeriod)
    {
        GameClockState clock = ExhibitionPolicyFixture.Clock(quarter, remainingTicks: 7201,
            overtime: overtime, overtimePeriod: overtimePeriod);
        ExhibitionGameProgression.ClockTick crossing = _progression.Tick(clock);
        Assert.True(crossing.TwoMinuteWarningStarted);
        Assert.Equal(7200, crossing.Clock.RemainingTicks);
        Assert.True(crossing.Clock.TwoMinuteWarningTriggered);

        ExhibitionGameProgression.ClockTick after = _progression.Tick(crossing.Clock);
        Assert.False(after.TwoMinuteWarningStarted);
        Assert.Equal(7199, after.Clock.RemainingTicks);
        Assert.True(after.Clock.TwoMinuteWarningTriggered);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void FirstAndThirdQuartersDoNotTriggerAWarning(int quarter)
    {
        ExhibitionGameProgression.ClockTick tick = _progression.Tick(
            ExhibitionPolicyFixture.Clock(quarter, remainingTicks: 7201));
        Assert.False(tick.TwoMinuteWarningStarted);
        Assert.False(tick.Clock.TwoMinuteWarningTriggered);
    }

    [Fact]
    public void QuarterNoLongerThanTheWarningWindowDoesNotTriggerAtTickZero()
    {
        var policy = new ClockPolicy(RulesetCatalog.Pro2025);
        GameClockState shortQuarter = ExhibitionPolicyFixture.Clock(2, remainingTicks: 7200,
            quarterLengthTicks: 7200);
        Assert.False(policy.TwoMinuteWarningApplies(shortQuarter));
        Assert.False(policy.ShouldTriggerTwoMinuteWarning(shortQuarter));
        Assert.False(policy.ShouldTriggerTwoMinuteWarning(shortQuarter with { RemainingTicks = 0 }));
        ExhibitionGameProgression.ClockTick tick = _progression.Tick(shortQuarter);
        Assert.False(tick.TwoMinuteWarningStarted);
        Assert.False(tick.Clock.TwoMinuteWarningTriggered);
        Assert.Equal(7199, tick.Clock.RemainingTicks);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void NormalGainAdvancesTheDownAndKeepsTheChain(int down)
    {
        DownDistanceState previous = ExhibitionPolicyFixture.Down(down, spot: 50, lineToGain: 60);
        DownDistanceState next = _progression.NextDown(previous,
            ExhibitionPolicyFixture.Ruling(worldX: ScrimmageSpots.WorldX(55, 1)));
        Assert.Equal(down + 1, next.Down);
        Assert.Equal(55f, next.LineOfScrimmageYardsFromOwnGoal, 3);
        Assert.Equal(60f, next.LineToGainYardsFromOwnGoal, 3);
        Assert.Equal(5f, next.YardsToGain, 3);
        Assert.False(next.IsGoalToGo);
    }

    [Fact]
    public void ExactChainLengthAndToleranceEarnAFirstDown()
    {
        DownDistanceState previous = ExhibitionPolicyFixture.Down(1, spot: 50, lineToGain: 60);
        DownDistanceState exact = _progression.NextDown(previous,
            ExhibitionPolicyFixture.Ruling(worldX: ScrimmageSpots.WorldX(60, 1)));
        Assert.Equal(1, exact.Down);
        Assert.Equal(60f, exact.LineOfScrimmageYardsFromOwnGoal, 3);
        Assert.Equal(70f, exact.LineToGainYardsFromOwnGoal, 3);

        DownDistanceState tolerance = _progression.NextDown(previous,
            ExhibitionPolicyFixture.Ruling(worldX: ScrimmageSpots.WorldX(59.99995f, 1)));
        Assert.Equal(1, tolerance.Down);
        Assert.Equal(59.99995f, tolerance.LineOfScrimmageYardsFromOwnGoal, 3);

        DownDistanceState shortOfTheStick = _progression.NextDown(previous,
            ExhibitionPolicyFixture.Ruling(worldX: ScrimmageSpots.WorldX(59.999f, 1)));
        Assert.Equal(2, shortOfTheStick.Down);
        Assert.False(shortOfTheStick.IsGoalToGo);
    }

    [Fact]
    public void FirstDownInsideTheTenBecomesGoalToGo()
    {
        DownDistanceState previous = ExhibitionPolicyFixture.Down(1, spot: 85, lineToGain: 95);
        DownDistanceState next = _progression.NextDown(previous,
            ExhibitionPolicyFixture.Ruling(worldX: ScrimmageSpots.WorldX(92, 1), firstDown: true));
        Assert.Equal(1, next.Down);
        Assert.Equal(92f, next.LineOfScrimmageYardsFromOwnGoal, 3);
        Assert.Equal(100f, next.LineToGainYardsFromOwnGoal, 3);
        Assert.Equal(8f, next.YardsToGain, 3);
        Assert.True(next.IsGoalToGo);
    }

    [Fact]
    public void GoalToGoRetainsTheGoalLineOnAnAdvance()
    {
        DownDistanceState previous = ExhibitionPolicyFixture.Down(2, spot: 90, lineToGain: 100);
        DownDistanceState next = _progression.NextDown(previous,
            ExhibitionPolicyFixture.Ruling(worldX: ScrimmageSpots.WorldX(95, 1)));
        Assert.Equal(3, next.Down);
        Assert.Equal(95f, next.LineOfScrimmageYardsFromOwnGoal, 3);
        Assert.Equal(100f, next.LineToGainYardsFromOwnGoal, 3);
        Assert.Equal(5f, next.YardsToGain, 3);
        Assert.True(next.IsGoalToGo);
    }

    [Fact]
    public void FourthDownWithoutAFirstDownTurnsTheBallOver()
    {
        DownDistanceState previous = ExhibitionPolicyFixture.Down(4, spot: 40, lineToGain: 50);
        DownDistanceState next = _progression.NextDown(previous, ExhibitionPolicyFixture.Ruling(
            worldX: ScrimmageSpots.WorldX(45, 1), outcome: PlayOutcomeKind.TurnoverOnDowns,
            possessionChanged: true, nextPossession: TeamSide.Away));
        Assert.Equal(1, next.Down);
        Assert.Equal(-1, next.AttackSign);
        Assert.Equal(55f, next.LineOfScrimmageYardsFromOwnGoal, 3);
        Assert.Equal(65f, next.LineToGainYardsFromOwnGoal, 3);
    }

    [Fact]
    public void TurnoverOnDownsFlipsDirectionEvenWhenTheFlagIsOmitted()
    {
        DownDistanceState previous = ExhibitionPolicyFixture.Down(4, spot: 45, lineToGain: 55);
        DownDistanceState next = _progression.NextDown(previous, ExhibitionPolicyFixture.Ruling(
            worldX: ScrimmageSpots.WorldX(45, 1), outcome: PlayOutcomeKind.TurnoverOnDowns));
        Assert.Equal(1, next.Down);
        Assert.Equal(-1, next.AttackSign);
        Assert.Equal(55f, next.LineOfScrimmageYardsFromOwnGoal, 3);
    }

    [Theory]
    [InlineData(1, -1)]
    [InlineData(-1, 1)]
    public void PossessionChangeFlipsTheAttackDirectionAndUsesTheReturnSpot(int previousSign, int newSign)
    {
        DownDistanceState previous = ExhibitionPolicyFixture.Down(3, spot: 30, lineToGain: 40, sign: previousSign);
        DownDistanceState next = _progression.NextDown(previous, ExhibitionPolicyFixture.Ruling(
            worldX: ScrimmageSpots.WorldX(42, newSign), outcome: PlayOutcomeKind.Interception,
            possessionChanged: true, nextPossession: newSign > 0 ? TeamSide.Home : TeamSide.Away));
        Assert.Equal(1, next.Down);
        Assert.Equal(newSign, next.AttackSign);
        Assert.Equal(42f, next.LineOfScrimmageYardsFromOwnGoal, 3);
        Assert.Equal(52f, next.LineToGainYardsFromOwnGoal, 3);
    }

    [Fact]
    public void ReplayDownKeepsTheDownAndMovesToThePenaltySpot()
    {
        DownDistanceState previous = ExhibitionPolicyFixture.Down(3, spot: 30, lineToGain: 40);
        DownDistanceState next = _progression.NextDown(previous, ExhibitionPolicyFixture.Ruling(
            worldX: ScrimmageSpots.WorldX(35, 1), outcome: PlayOutcomeKind.NoPlay,
            reason: DeadBallReason.DeadBallPenalty, replayDown: true));
        Assert.Equal(3, next.Down);
        Assert.Equal(35f, next.LineOfScrimmageYardsFromOwnGoal, 3);
        Assert.Equal(40f, next.LineToGainYardsFromOwnGoal, 3);
        Assert.Equal(5f, next.YardsToGain, 3);
    }

    [Fact]
    public void AutomaticFirstDownPenaltyRetainsDirectionAndMovesTheSticks()
    {
        DownDistanceState previous = ExhibitionPolicyFixture.Down(3, spot: 20, lineToGain: 30, sign: -1);
        DownDistanceState next = _progression.NextDown(previous, ExhibitionPolicyFixture.Ruling(
            worldX: ScrimmageSpots.WorldX(32, -1), outcome: PlayOutcomeKind.NoPlay,
            reason: DeadBallReason.DeadBallPenalty, firstDown: true, replayDown: false));
        Assert.Equal(1, next.Down);
        Assert.Equal(-1, next.AttackSign);
        Assert.Equal(32f, next.LineOfScrimmageYardsFromOwnGoal, 3);
        Assert.Equal(42f, next.LineToGainYardsFromOwnGoal, 3);
    }

    [Fact]
    public void TouchbackUsesTheConfiguredScrimmageSpot()
    {
        var progression = new ExhibitionGameProgression(RulesetCatalog.Pro2025 with
        {
            ScrimmageTouchbackYards = 25
        });
        DownDistanceState previous = ExhibitionPolicyFixture.Down(2, spot: 40, lineToGain: 50);
        DownDistanceState next = progression.NextDown(previous, ExhibitionPolicyFixture.Ruling(
            worldX: 40f, outcome: PlayOutcomeKind.Touchback, possessionChanged: true,
            nextPossession: TeamSide.Away));
        Assert.Equal(1, next.Down);
        Assert.Equal(-1, next.AttackSign);
        Assert.Equal(25f, next.LineOfScrimmageYardsFromOwnGoal, 3);
        Assert.Equal(35f, next.LineToGainYardsFromOwnGoal, 3);
        Assert.False(next.IsKickoff);
    }

    [Fact]
    public void SafetyAwardsAFreeKickToTheScoringTeam()
    {
        DownDistanceState previous = ExhibitionPolicyFixture.Down(1, spot: 5, lineToGain: 15);
        DownDistanceState next = _progression.NextDown(previous, ExhibitionPolicyFixture.Ruling(
            worldX: -ScrimmageSpots.Goal, outcome: PlayOutcomeKind.Safety, scoring: ScoringKind.Safety,
            scoringTeam: TeamSide.Away, points: 2, reason: DeadBallReason.Safety,
            possessionChanged: true, nextPossession: TeamSide.Away));
        Assert.Equal(1, next.Down);
        Assert.Equal(-1, next.AttackSign);
        Assert.True(next.IsKickoff);
        Assert.Equal(35f, next.LineOfScrimmageYardsFromOwnGoal, 3);
        Assert.Equal(45f, next.LineToGainYardsFromOwnGoal, 3);
    }

    [Fact]
    public void NextDownRejectsInvalidPreviousSituations()
    {
        PlayRuling ruling = ExhibitionPolicyFixture.Ruling();
        Assert.Throws<ArgumentNullException>(() => _progression.NextDown(ExhibitionPolicyFixture.Down(), null!));
        Assert.Throws<ArgumentException>(() => _progression.NextDown(
            ExhibitionPolicyFixture.Down(down: 0), ruling));
        Assert.Throws<ArgumentException>(() => _progression.NextDown(
            ExhibitionPolicyFixture.Down(down: 5), ruling));
        Assert.Throws<ArgumentException>(() => _progression.NextDown(
            ExhibitionPolicyFixture.Down(sign: 0), ruling));
        Assert.Throws<ArgumentException>(() => _progression.NextDown(
            ExhibitionPolicyFixture.Down(spot: float.NaN), ruling));
    }

    [Fact]
    public void EveryProducedSituationRemainsStructurallyValid()
    {
        float[] spots = [0.001f, 1f, 10f, 50f, 89.999f, 90f, 95f, 99.999f];
        foreach (int sign in new[] { 1, -1 })
        {
            foreach (int down in new[] { 1, 2, 3, 4 })
            {
                foreach (float spot in spots)
                {
                    DownDistanceState previous = ExhibitionPolicyFixture.Down(down, spot: spot, sign: sign);
                    PlayRuling[] rulings =
                    [
                        ExhibitionPolicyFixture.Ruling(worldX: ScrimmageSpots.WorldX(
                            MathF.Min(99.999f, spot + 3), sign)),
                        ExhibitionPolicyFixture.Ruling(worldX: ScrimmageSpots.WorldX(
                            MathF.Min(99f, spot + 12), sign), firstDown: true),
                        ExhibitionPolicyFixture.Ruling(worldX: ScrimmageSpots.WorldX(40, -sign),
                            outcome: PlayOutcomeKind.Interception, possessionChanged: true),
                        ExhibitionPolicyFixture.Ruling(worldX: 0, outcome: PlayOutcomeKind.Touchback,
                            possessionChanged: true),
                        ExhibitionPolicyFixture.Ruling(worldX: -ScrimmageSpots.Goal,
                            outcome: PlayOutcomeKind.Safety, scoring: ScoringKind.Safety,
                            scoringTeam: TeamSide.Away, points: 2, possessionChanged: true),
                        ExhibitionPolicyFixture.Ruling(worldX: ScrimmageSpots.WorldX(
                            MathF.Max(0.001f, spot - 2), sign), outcome: PlayOutcomeKind.TurnoverOnDowns),
                        ExhibitionPolicyFixture.Ruling(worldX: ScrimmageSpots.WorldX(
                            MathF.Max(0.001f, spot - 2), sign), outcome: PlayOutcomeKind.NoPlay,
                            reason: DeadBallReason.DeadBallPenalty, replayDown: true)
                    ];
                    foreach (PlayRuling ruling in rulings)
                    {
                        DownDistanceState next = _progression.NextDown(previous, ruling);
                        Assert.InRange(next.Down, 1, 4);
                        Assert.InRange(next.LineOfScrimmageYardsFromOwnGoal, 0.001f, 99.999f);
                        Assert.InRange(next.LineToGainYardsFromOwnGoal,
                            next.LineOfScrimmageYardsFromOwnGoal, 100f);
                        Assert.True(next.YardsToGain >= 0);
                        Assert.Equal(next.LineToGainYardsFromOwnGoal >= 100f, next.IsGoalToGo);
                        Assert.Contains(next.AttackSign, new[] { 1, -1 });
                    }
                }
            }
        }
    }
}

internal static class ExhibitionPolicyFixture
{
    internal static RulesetDefinition Rules => RulesetCatalog.Pro2025;

    internal static GameClockState Clock(int quarter = 1, int remainingTicks = 54000, bool running = true,
        bool overtime = false, int overtimePeriod = 0, int quarterLengthTicks = 54000,
        bool warningTriggered = false) =>
        new(quarter, overtime, overtimePeriod, remainingTicks, running, warningTriggered, quarterLengthTicks);

    internal static DownDistanceState Down(int down = 1, float spot = 25f, int sign = 1,
        float? lineToGain = null, bool tryAttempt = false, bool kickoff = false)
    {
        float target = lineToGain ?? MathF.Min(100f, spot + 10f);
        return new DownDistanceState(down, MathF.Max(0, target - spot), spot, target, target >= 100f,
            sign, tryAttempt, kickoff);
    }

    internal static PlayRuling Ruling(float worldX = 0f, PlayOutcomeKind outcome = PlayOutcomeKind.Run,
        ScoringKind scoring = ScoringKind.None, TeamSide? scoringTeam = null, int points = 0,
        DeadBallReason reason = DeadBallReason.DownByContact, float? forwardProgressX = null,
        bool possessionChanged = false, TeamSide nextPossession = TeamSide.Home, bool firstDown = false,
        bool clockStops = false, bool restartsOnReady = false, bool restartsOnSnap = false,
        int playClockSeconds = 40, bool untimedDown = false,
        ImmutableArray<PenaltyFlag> penalties = default, bool replayDown = false) =>
        new(outcome, scoring, scoringTeam, points, reason, new Vector3(worldX, 0, 0),
            forwardProgressX ?? worldX, 0, possessionChanged, nextPossession, firstDown, clockStops,
            restartsOnReady, restartsOnSnap, playClockSeconds, untimedDown,
            penalties.IsDefault ? [] : penalties, "test", replayDown);

    internal static PenaltyFlag Penalty(TeamSide offendingTeam,
        PenaltyKind kind = PenaltyKind.DefensiveHolding, bool deadBall = false) =>
        new(new SimulationTick(1), kind, offendingTeam, null, 5, false, false, deadBall,
            PenaltyEnforcementSpot.PreviousSpot, 0, "test");

    internal static ScoreState Score(int home = 0, int away = 0) =>
        new(home, away, [0, 0, 0, 0], [0, 0, 0, 0], 3, 3);
}
