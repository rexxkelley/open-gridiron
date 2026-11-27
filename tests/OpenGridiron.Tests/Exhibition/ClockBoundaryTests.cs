// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Rules;
using Xunit;

namespace OpenGridiron.Tests.Exhibition;

public sealed class ClockBoundaryTests
{
    private readonly ClockPolicy _policy = new(RulesetCatalog.Pro2025);

    [Fact]
    public void TwoMinuteWarningAppliesOnlyToTheSecondFourthAndOvertimePeriods()
    {
        Assert.True(_policy.ShouldTriggerTwoMinuteWarning(ExhibitionPolicyFixture.Clock(2, 7200)));
        Assert.True(_policy.ShouldTriggerTwoMinuteWarning(ExhibitionPolicyFixture.Clock(4, 7200)));
        Assert.True(_policy.ShouldTriggerTwoMinuteWarning(ExhibitionPolicyFixture.Clock(5, 7200,
            overtime: true, overtimePeriod: 1, quarterLengthTicks: 36000)));
        Assert.False(_policy.ShouldTriggerTwoMinuteWarning(ExhibitionPolicyFixture.Clock(1, 7200)));
        Assert.False(_policy.ShouldTriggerTwoMinuteWarning(ExhibitionPolicyFixture.Clock(3, 7200)));
        Assert.False(_policy.ShouldTriggerTwoMinuteWarning(ExhibitionPolicyFixture.Clock(2, 0)));
        Assert.False(_policy.ShouldTriggerTwoMinuteWarning(ExhibitionPolicyFixture.Clock(2, 7200,
            quarterLengthTicks: 7200)));
    }

    [Fact]
    public void LiveCrossingMarksTheWarningOnceAndPolicySeesTheWindow()
    {
        var progression = new ExhibitionGameProgression(RulesetCatalog.Pro2025);
        GameClockState clock = ExhibitionPolicyFixture.Clock(2, 7201);
        ExhibitionGameProgression.ClockTick tick = progression.Tick(clock);
        Assert.True(tick.TwoMinuteWarningStarted);
        Assert.True(_policy.IsWithinTwoMinuteWarningWindow(tick.Clock));
        Assert.False(_policy.ShouldTriggerTwoMinuteWarning(tick.Clock));
        Assert.False(progression.Tick(tick.Clock).TwoMinuteWarningStarted);
    }

    [Fact]
    public void OutOfBoundsWindowUsesTheRulesetHalfBoundaries()
    {
        Assert.True(_policy.IsOutOfBoundsStoppageWindow(ExhibitionPolicyFixture.Clock(2, 120 * 60)));
        Assert.False(_policy.IsOutOfBoundsStoppageWindow(ExhibitionPolicyFixture.Clock(2, 121 * 60)));
        Assert.True(_policy.IsOutOfBoundsStoppageWindow(ExhibitionPolicyFixture.Clock(4, 300 * 60)));
        Assert.False(_policy.IsOutOfBoundsStoppageWindow(ExhibitionPolicyFixture.Clock(4, 301 * 60)));
        Assert.True(_policy.IsOutOfBoundsStoppageWindow(ExhibitionPolicyFixture.Clock(5, 300 * 60,
            overtime: true, overtimePeriod: 1, quarterLengthTicks: 36000)));
        Assert.False(_policy.IsOutOfBoundsStoppageWindow(ExhibitionPolicyFixture.Clock(5, 301 * 60,
            overtime: true, overtimePeriod: 1, quarterLengthTicks: 36000)));
        Assert.False(_policy.IsOutOfBoundsStoppageWindow(ExhibitionPolicyFixture.Clock(1, 60)));
        Assert.False(_policy.IsOutOfBoundsStoppageWindow(ExhibitionPolicyFixture.Clock(3, 60)));
    }

    [Fact]
    public void OutOfBoundsWindowHonorsCustomHalfLengths()
    {
        var policy = new ClockPolicy(RulesetCatalog.Pro2025 with
        {
            FirstHalfOutOfBoundsSeconds = 60,
            SecondHalfOutOfBoundsSeconds = 180
        });
        Assert.True(policy.IsOutOfBoundsStoppageWindow(ExhibitionPolicyFixture.Clock(2, 60 * 60)));
        Assert.False(policy.IsOutOfBoundsStoppageWindow(ExhibitionPolicyFixture.Clock(2, 61 * 60)));
        Assert.True(policy.IsOutOfBoundsStoppageWindow(ExhibitionPolicyFixture.Clock(4, 180 * 60)));
        Assert.False(policy.IsOutOfBoundsStoppageWindow(ExhibitionPolicyFixture.Clock(4, 181 * 60)));
    }

    [Fact]
    public void OutOfBoundsRestartsOnReadyOutsideTheWindowAndOnSnapInside()
    {
        ClockStoppage inside = _policy.Describe(ClockStopReason.OutOfBounds,
            ExhibitionPolicyFixture.Clock(2, 100 * 60));
        Assert.True(inside.StopsGameClock);
        Assert.False(inside.RestartsOnReady);
        Assert.True(inside.RestartsOnSnap);
        Assert.Equal(40, inside.PlayClockSeconds);
        Assert.False(inside.AdministrativePlayClock);

        ClockStoppage outside = _policy.Describe(ClockStopReason.OutOfBounds,
            ExhibitionPolicyFixture.Clock(2, 121 * 60));
        Assert.True(outside.StopsGameClock);
        Assert.True(outside.RestartsOnReady);
        Assert.False(outside.RestartsOnSnap);
    }

    [Theory]
    [InlineData(ClockStopReason.None, 40, false)]
    [InlineData(ClockStopReason.IncompletePass, 40, false)]
    [InlineData(ClockStopReason.OutOfBounds, 40, false)]
    [InlineData(ClockStopReason.Spike, 40, false)]
    [InlineData(ClockStopReason.ScoringPlay, 25, true)]
    [InlineData(ClockStopReason.ChangeOfPossession, 25, true)]
    [InlineData(ClockStopReason.Penalty, 25, true)]
    [InlineData(ClockStopReason.Timeout, 25, true)]
    [InlineData(ClockStopReason.TwoMinuteWarning, 25, true)]
    [InlineData(ClockStopReason.PeriodStart, 25, true)]
    public void PlayClockResetsUseStandardOrAdministrativeTime(ClockStopReason reason, int seconds,
        bool administrative)
    {
        ClockStoppage stoppage = _policy.Describe(reason, ExhibitionPolicyFixture.Clock(1, 600));
        Assert.Equal(seconds, stoppage.PlayClockSeconds);
        Assert.Equal(administrative, stoppage.AdministrativePlayClock);
        PlayClockState playClock = _policy.ResetPlayClock(reason);
        Assert.Equal(seconds * 60, playClock.RemainingTicks);
        Assert.Equal(seconds, playClock.ResetSeconds);
        Assert.True(playClock.Running);
    }

    [Fact]
    public void IncompletePassStopsClockUntilTheSnap()
    {
        PlayRuling incomplete = ExhibitionPolicyFixture.Ruling(outcome: PlayOutcomeKind.IncompletePass,
            reason: DeadBallReason.IncompletePass, clockStops: true, restartsOnSnap: true);
        ClockApplication application = _policy.Apply(incomplete, ExhibitionPolicyFixture.Clock(1, 600));
        Assert.False(application.GameClock.Running);
        Assert.False(application.RestartsOnReady);
        Assert.True(application.RestartsOnSnap);
        Assert.Equal(2400, application.PlayClock.RemainingTicks);
        Assert.Equal(40, application.PlayClock.ResetSeconds);
    }

    [Fact]
    public void ScoringChangeOfPossessionAndPenaltiesUseAdministrativeClockRules()
    {
        PlayRuling scoring = ExhibitionPolicyFixture.Ruling(outcome: PlayOutcomeKind.Touchdown,
            scoring: ScoringKind.Touchdown, scoringTeam: TeamSide.Home, points: 6, clockStops: true);
        ClockApplication score = _policy.Apply(scoring, ExhibitionPolicyFixture.Clock(1, 600));
        Assert.False(score.GameClock.Running);
        Assert.Equal(25, score.PlayClock.ResetSeconds);

        PlayRuling turnover = ExhibitionPolicyFixture.Ruling(outcome: PlayOutcomeKind.Interception,
            possessionChanged: true, clockStops: true, restartsOnSnap: true);
        ClockApplication change = _policy.Apply(turnover, ExhibitionPolicyFixture.Clock(1, 600));
        Assert.False(change.GameClock.Running);
        Assert.Equal(25, change.PlayClock.ResetSeconds);

        PlayRuling penalty = ExhibitionPolicyFixture.Ruling(outcome: PlayOutcomeKind.NoPlay,
            reason: DeadBallReason.DeadBallPenalty, clockStops: true, replayDown: true,
            penalties: [ExhibitionPolicyFixture.Penalty(TeamSide.Away)]);
        ClockApplication flag = _policy.Apply(penalty, ExhibitionPolicyFixture.Clock(1, 600));
        Assert.False(flag.GameClock.Running);
        Assert.Equal(25, flag.PlayClock.ResetSeconds);
    }

    [Fact]
    public void NormalRunLeavesTheRunningClockRunning()
    {
        PlayRuling run = ExhibitionPolicyFixture.Ruling(worldX: 1.5f);
        ClockApplication application = _policy.Apply(run, ExhibitionPolicyFixture.Clock(1, 600));
        Assert.True(application.GameClock.Running);
        Assert.False(application.UntimedDown);
        Assert.Equal(2400, application.PlayClock.RemainingTicks);
    }

    [Theory]
    [InlineData(2, 100, true)]
    [InlineData(2, 121, false)]
    [InlineData(4, 300, true)]
    [InlineData(4, 301, false)]
    public void OutOfBoundsRulingUsesTheCorrectRestart(int quarter, int remainingSeconds, bool untilSnap)
    {
        PlayRuling outOfBounds = ExhibitionPolicyFixture.Ruling(reason: DeadBallReason.OutOfBounds,
            clockStops: true);
        ClockApplication application = _policy.Apply(outOfBounds,
            ExhibitionPolicyFixture.Clock(quarter, remainingSeconds * 60));
        Assert.False(application.GameClock.Running);
        Assert.Equal(untilSnap, application.RestartsOnSnap);
        Assert.Equal(!untilSnap, application.RestartsOnReady);
        Assert.Equal(40, application.PlayClock.ResetSeconds);
    }

    [Fact]
    public void TimeoutAndTwoMinuteWarningStopTheClockAndResetAdministrativeTime()
    {
        ClockApplication timeout = _policy.Apply(ClockStopReason.Timeout,
            ExhibitionPolicyFixture.Clock(1, 600));
        Assert.False(timeout.GameClock.Running);
        Assert.False(timeout.GameClock.TwoMinuteWarningTriggered);
        Assert.Equal(25, timeout.PlayClock.ResetSeconds);

        ClockApplication warning = _policy.Apply(ClockStopReason.TwoMinuteWarning,
            ExhibitionPolicyFixture.Clock(2, 7200));
        Assert.False(warning.GameClock.Running);
        Assert.True(warning.GameClock.TwoMinuteWarningTriggered);
        Assert.Equal(25, warning.PlayClock.ResetSeconds);
    }

    [Fact]
    public void PlayThatStartedBeforeZeroMayFinish()
    {
        GameClockState expired = ExhibitionPolicyFixture.Clock(2, 0, running: false);
        Assert.False(ClockPolicy.ShouldEndPeriod(expired, playInProgress: true, untimedDown: false));
        Assert.True(ClockPolicy.ShouldEndPeriod(expired, playInProgress: false, untimedDown: false));
        Assert.False(ClockPolicy.ShouldEndPeriod(expired, playInProgress: false, untimedDown: true));
        Assert.False(ClockPolicy.ShouldEndPeriod(ExhibitionPolicyFixture.Clock(2, 1),
            playInProgress: false, untimedDown: false));
    }

    [Fact]
    public void AcceptedDefensivePenaltyAtZeroAwardsAnUntimedDown()
    {
        GameClockState expired = ExhibitionPolicyFixture.Clock(2, 0, running: false);
        PenaltyFlag defensive = ExhibitionPolicyFixture.Penalty(TeamSide.Away);
        Assert.True(ClockPolicy.IsUntimedDown(expired, TeamSide.Home, defensive, accepted: true));
        Assert.False(ClockPolicy.IsUntimedDown(expired, TeamSide.Home,
            ExhibitionPolicyFixture.Penalty(TeamSide.Away, deadBall: true), accepted: true));
        Assert.False(ClockPolicy.IsUntimedDown(expired, TeamSide.Home, defensive, accepted: false));
        Assert.False(ClockPolicy.IsUntimedDown(expired, TeamSide.Away, defensive, accepted: true));
        Assert.False(ClockPolicy.IsUntimedDown(ExhibitionPolicyFixture.Clock(2, 60), TeamSide.Home,
            defensive, accepted: true));
    }

    [Fact]
    public void RegulationQuarterTransitionsFlipEndsAndHalftimeResetsTheGame()
    {
        PeriodTransition second = _policy.AdvanceQuarter(ExhibitionPolicyFixture.Clock(1, 0, running: false));
        Assert.Equal(2, second.Clock.Quarter);
        Assert.Equal(54000, second.Clock.RemainingTicks);
        Assert.True(second.FlipsEnds);
        Assert.False(second.IsHalftime);
        Assert.False(second.KicksOff);
        Assert.False(second.ResetsTimeouts);
        Assert.Equal(3, second.TimeoutsPerSide);
        Assert.False(second.Clock.Running);
        Assert.False(second.Clock.TwoMinuteWarningTriggered);

        PeriodTransition third = _policy.AdvanceQuarter(second.Clock);
        Assert.Equal(3, third.Clock.Quarter);
        Assert.False(third.FlipsEnds);
        Assert.True(third.IsHalftime);
        Assert.True(third.KicksOff);
        Assert.True(third.ResetsTimeouts);
        Assert.Equal(3, third.TimeoutsPerSide);

        PeriodTransition fourth = _policy.AdvanceQuarter(third.Clock);
        Assert.Equal(4, fourth.Clock.Quarter);
        Assert.True(fourth.FlipsEnds);
        Assert.False(fourth.KicksOff);
        Assert.False(fourth.ResetsTimeouts);
    }

    [Fact]
    public void FourthQuarterAdvancesToOvertimeAndOvertimeAdvancesToAnotherPeriod()
    {
        PeriodTransition overtime = _policy.AdvanceQuarter(ExhibitionPolicyFixture.Clock(4, 0, running: false));
        Assert.Equal(5, overtime.Clock.Quarter);
        Assert.True(overtime.Clock.IsOvertime);
        Assert.Equal(1, overtime.Clock.OvertimePeriod);
        Assert.Equal(36000, overtime.Clock.RemainingTicks);
        Assert.Equal(36000, overtime.Clock.QuarterLengthTicks);
        Assert.True(overtime.KicksOff);
        Assert.True(overtime.ResetsTimeouts);
        Assert.Equal(2, overtime.TimeoutsPerSide);

        PeriodTransition secondOvertime = _policy.AdvanceQuarter(overtime.Clock);
        Assert.Equal(6, secondOvertime.Clock.Quarter);
        Assert.True(secondOvertime.Clock.IsOvertime);
        Assert.Equal(2, secondOvertime.Clock.OvertimePeriod);
        Assert.Equal(36000, secondOvertime.Clock.RemainingTicks);
        Assert.True(secondOvertime.KicksOff);
        Assert.Equal(2, secondOvertime.TimeoutsPerSide);
    }

    [Fact]
    public void QuarterTransitionsPreserveCustomQuarterLengths()
    {
        PeriodTransition second = _policy.AdvanceQuarter(ExhibitionPolicyFixture.Clock(1, 0,
            running: false, quarterLengthTicks: 7200));
        Assert.Equal(7200, second.Clock.QuarterLengthTicks);
        Assert.Equal(7200, second.Clock.RemainingTicks);
        PeriodTransition third = _policy.AdvanceQuarter(second.Clock);
        Assert.Equal(7200, third.Clock.QuarterLengthTicks);
        Assert.Equal(7200, third.Clock.RemainingTicks);
    }

    [Fact]
    public void DirectionsFlipAfterTheFirstAndThirdQuartersOnly()
    {
        Assert.True(ClockPolicy.FlipsAttackDirection(1));
        Assert.False(ClockPolicy.FlipsAttackDirection(2));
        Assert.True(ClockPolicy.FlipsAttackDirection(3));
        Assert.False(ClockPolicy.FlipsAttackDirection(4));
    }

    [Fact]
    public void InvalidClockConfigurationAndTransitionsAreRejected()
    {
        Assert.Throws<ArgumentNullException>(() => new ClockPolicy(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ClockPolicy(RulesetCatalog.Pro2025, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => _policy.Describe((ClockStopReason)99,
            ExhibitionPolicyFixture.Clock()));
        Assert.Throws<ArgumentOutOfRangeException>(() => _policy.AdvanceQuarter(
            ExhibitionPolicyFixture.Clock(0)));
        Assert.Throws<ArgumentException>(() => _policy.StartOvertime(
            ExhibitionPolicyFixture.Clock(5, overtime: true, overtimePeriod: 1)));
    }

    [Fact]
    public void TimeoutAllotmentUsesRegulationAndOvertimeRules()
    {
        Assert.Equal(3, _policy.TimeoutAllotment(overtime: false));
        Assert.Equal(2, _policy.TimeoutAllotment(overtime: true));
    }
}
