// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Rules;
using Xunit;

namespace OpenGridiron.Tests.Exhibition;

public sealed class OvertimeTests
{
    [Fact]
    public void OpeningTouchdownDoesNotEndWhenBothTeamsMustPossess()
    {
        var policy = new OvertimePolicy(RulesetCatalog.Pro2025);
        policy.StartPeriod(TeamSide.Home);
        OvertimeState state = policy.ResolvePlay(TeamSide.Home, Touchdown(TeamSide.Home),
            ExhibitionPolicyFixture.Score(home: 6));
        Assert.False(state.Ended);
        Assert.True(state.OpeningTouchdown);
        Assert.False(state.BothTeamsPossessed);
        Assert.True(state.AnsweringPossessionPending);

        state = policy.ResolvePlay(TeamSide.Home, Try(TeamSide.Home, ScoringKind.ExtraPoint, 1),
            ExhibitionPolicyFixture.Score(home: 7));
        Assert.False(state.Ended);
        Assert.False(state.BothTeamsPossessed);

        state = policy.RegisterPossession(TeamSide.Away);
        Assert.True(state.BothTeamsPossessed);
        Assert.False(state.AnsweringPossessionPending);
    }

    [Fact]
    public void AnsweringTouchdownTiesAndContinuesIntoSuddenDeath()
    {
        var policy = new OvertimePolicy(RulesetCatalog.Pro2025);
        policy.StartPeriod(TeamSide.Home);
        policy.ResolvePlay(TeamSide.Home, Touchdown(TeamSide.Home), ExhibitionPolicyFixture.Score(home: 6));
        policy.ResolvePlay(TeamSide.Home, Try(TeamSide.Home, ScoringKind.ExtraPoint, 1),
            ExhibitionPolicyFixture.Score(home: 7));
        policy.RegisterPossession(TeamSide.Away);

        OvertimeState state = policy.ResolvePlay(TeamSide.Away, Touchdown(TeamSide.Away),
            ExhibitionPolicyFixture.Score(home: 7, away: 6));
        Assert.False(state.Ended);

        state = policy.ResolvePlay(TeamSide.Away, Try(TeamSide.Away, ScoringKind.ExtraPoint, 1),
            ExhibitionPolicyFixture.Score(home: 7, away: 7));
        Assert.False(state.Ended);
        Assert.True(state.SuddenDeath);

        state = policy.ResolvePlay(TeamSide.Home, FieldGoal(TeamSide.Home),
            ExhibitionPolicyFixture.Score(home: 10, away: 7));
        Assert.True(state.Ended);
        Assert.Equal(TeamSide.Home, state.Winner);
        Assert.False(state.IsTie);
    }

    [Fact]
    public void AnsweringFieldGoalAfterAnOpeningTouchdownLosesTheGame()
    {
        var policy = new OvertimePolicy(RulesetCatalog.Pro2025);
        policy.StartPeriod(TeamSide.Home);
        policy.ResolvePlay(TeamSide.Home, Touchdown(TeamSide.Home), ExhibitionPolicyFixture.Score(home: 6));
        policy.ResolvePlay(TeamSide.Home, Try(TeamSide.Home, ScoringKind.ExtraPoint, 1),
            ExhibitionPolicyFixture.Score(home: 7));
        policy.RegisterPossession(TeamSide.Away);

        OvertimeState state = policy.ResolvePlay(TeamSide.Away, FieldGoal(TeamSide.Away),
            ExhibitionPolicyFixture.Score(home: 7, away: 3));
        Assert.True(state.Ended);
        Assert.Equal(TeamSide.Home, state.Winner);
        Assert.False(state.SuddenDeath);
    }

    [Fact]
    public void OpeningFieldGoalAllowsAnAnsweringPossession()
    {
        var policy = new OvertimePolicy(RulesetCatalog.Pro2025);
        policy.StartPeriod(TeamSide.Home);
        OvertimeState state = policy.ResolvePlay(TeamSide.Home, FieldGoal(TeamSide.Home),
            ExhibitionPolicyFixture.Score(home: 3));
        Assert.False(state.Ended);

        policy.RegisterPossession(TeamSide.Away);
        state = policy.ResolvePlay(TeamSide.Away, Touchdown(TeamSide.Away),
            ExhibitionPolicyFixture.Score(home: 3, away: 6));
        Assert.True(state.Ended);
        Assert.Equal(TeamSide.Away, state.Winner);
    }

    [Fact]
    public void AnsweringFieldGoalTiesAndBeginsSuddenDeath()
    {
        var policy = new OvertimePolicy(RulesetCatalog.Pro2025);
        policy.StartPeriod(TeamSide.Home);
        policy.ResolvePlay(TeamSide.Home, FieldGoal(TeamSide.Home), ExhibitionPolicyFixture.Score(home: 3));
        policy.RegisterPossession(TeamSide.Away);

        OvertimeState state = policy.ResolvePlay(TeamSide.Away, FieldGoal(TeamSide.Away),
            ExhibitionPolicyFixture.Score(home: 3, away: 3));
        Assert.False(state.Ended);
        Assert.True(state.SuddenDeath);

        state = policy.ResolvePlay(TeamSide.Home, Touchdown(TeamSide.Home),
            ExhibitionPolicyFixture.Score(home: 9, away: 3));
        Assert.True(state.Ended);
        Assert.Equal(TeamSide.Home, state.Winner);
    }

    [Theory]
    [InlineData(ScoringKind.Safety, 2)]
    [InlineData(ScoringKind.Touchdown, 6)]
    public void OpeningPossessionDefensiveScoreWinsImmediately(ScoringKind scoring, int points)
    {
        var policy = new OvertimePolicy(RulesetCatalog.Pro2025);
        policy.StartPeriod(TeamSide.Home);
        PlayRuling ruling = scoring == ScoringKind.Safety
            ? Safety(TeamSide.Away)
            : Touchdown(TeamSide.Away);
        OvertimeState state = policy.ResolvePlay(TeamSide.Home, ruling,
            ExhibitionPolicyFixture.Score(away: points));
        Assert.True(state.Ended);
        Assert.Equal(TeamSide.Away, state.Winner);
        Assert.False(state.IsTie);
    }

    [Fact]
    public void OpeningTouchdownWinsWhenTheRulesetDoesNotRequireBothPossessions()
    {
        var policy = new OvertimePolicy(RulesetCatalog.Pro2025 with { OvertimeBothTeamsPossess = false });
        policy.StartPeriod(TeamSide.Home);
        OvertimeState state = policy.ResolvePlay(TeamSide.Home, Touchdown(TeamSide.Home),
            ExhibitionPolicyFixture.Score(home: 6));
        Assert.True(state.Ended);
        Assert.Equal(TeamSide.Home, state.Winner);
    }

    [Fact]
    public void OpeningFieldGoalStillGetsAnAnswerWhenBothPossessionsAreNotRequired()
    {
        var policy = new OvertimePolicy(RulesetCatalog.Pro2025 with { OvertimeBothTeamsPossess = false });
        policy.StartPeriod(TeamSide.Home);
        OvertimeState state = policy.ResolvePlay(TeamSide.Home, FieldGoal(TeamSide.Home),
            ExhibitionPolicyFixture.Score(home: 3));
        Assert.False(state.Ended);

        policy.RegisterPossession(TeamSide.Away);
        state = policy.ResolvePlay(TeamSide.Away, Touchdown(TeamSide.Away),
            ExhibitionPolicyFixture.Score(home: 3, away: 6));
        Assert.True(state.Ended);
        Assert.Equal(TeamSide.Away, state.Winner);
    }

    [Fact]
    public void TwoPointTryAfterAnsweringTouchdownWinsTheGame()
    {
        var policy = new OvertimePolicy(RulesetCatalog.Pro2025);
        policy.StartPeriod(TeamSide.Home);
        policy.ResolvePlay(TeamSide.Home, Touchdown(TeamSide.Home), ExhibitionPolicyFixture.Score(home: 6));
        policy.ResolvePlay(TeamSide.Home, Try(TeamSide.Home, ScoringKind.ExtraPoint, 1),
            ExhibitionPolicyFixture.Score(home: 7));
        policy.RegisterPossession(TeamSide.Away);
        OvertimeState state = policy.ResolvePlay(TeamSide.Away, Touchdown(TeamSide.Away),
            ExhibitionPolicyFixture.Score(home: 7, away: 6));
        Assert.False(state.Ended);

        state = policy.ResolvePlay(TeamSide.Away, Try(TeamSide.Away, ScoringKind.TwoPoint, 2),
            ExhibitionPolicyFixture.Score(home: 7, away: 8));
        Assert.True(state.Ended);
        Assert.Equal(TeamSide.Away, state.Winner);
    }

    [Fact]
    public void MissedTryAfterAnsweringTouchdownLosesTheGame()
    {
        var policy = new OvertimePolicy(RulesetCatalog.Pro2025);
        policy.StartPeriod(TeamSide.Home);
        policy.ResolvePlay(TeamSide.Home, Touchdown(TeamSide.Home), ExhibitionPolicyFixture.Score(home: 6));
        policy.ResolvePlay(TeamSide.Home, Try(TeamSide.Home, ScoringKind.ExtraPoint, 1),
            ExhibitionPolicyFixture.Score(home: 7));
        policy.RegisterPossession(TeamSide.Away);
        OvertimeState state = policy.ResolvePlay(TeamSide.Away, Touchdown(TeamSide.Away),
            ExhibitionPolicyFixture.Score(home: 7, away: 6));
        Assert.False(state.Ended);

        state = policy.ResolvePlay(TeamSide.Away,
            ExhibitionPolicyFixture.Ruling(outcome: PlayOutcomeKind.Try, points: 0),
            ExhibitionPolicyFixture.Score(home: 7, away: 6));
        Assert.True(state.Ended);
        Assert.Equal(TeamSide.Home, state.Winner);
    }

    [Fact]
    public void PossessionEndingInATieAfterBothTeamsHavePossessedBeginsSuddenDeath()
    {
        var policy = new OvertimePolicy(RulesetCatalog.Pro2025);
        policy.StartPeriod(TeamSide.Home);
        policy.ResolvePlay(TeamSide.Home,
            ExhibitionPolicyFixture.Ruling(outcome: PlayOutcomeKind.TurnoverOnDowns, possessionChanged: true),
            ExhibitionPolicyFixture.Score());
        policy.RegisterPossession(TeamSide.Away);
        OvertimeState state = policy.ResolvePossessionEnd(TeamSide.Away, ExhibitionPolicyFixture.Score());
        Assert.False(state.Ended);
        Assert.True(state.SuddenDeath);

        state = policy.ResolvePlay(TeamSide.Home, FieldGoal(TeamSide.Home),
            ExhibitionPolicyFixture.Score(home: 3));
        Assert.True(state.Ended);
        Assert.Equal(TeamSide.Home, state.Winner);
    }

    [Fact]
    public void OpeningDefensiveScoreDuringTheAnswerPossessionAlsoWins()
    {
        var policy = new OvertimePolicy(RulesetCatalog.Pro2025);
        policy.StartPeriod(TeamSide.Home);
        policy.ResolvePlay(TeamSide.Home, FieldGoal(TeamSide.Home), ExhibitionPolicyFixture.Score(home: 3));
        policy.RegisterPossession(TeamSide.Away);
        OvertimeState state = policy.ResolvePlay(TeamSide.Away, Touchdown(TeamSide.Home),
            ExhibitionPolicyFixture.Score(home: 9));
        Assert.True(state.Ended);
        Assert.Equal(TeamSide.Home, state.Winner);
    }

    [Fact]
    public void ClockExpiryWithATieEndsInATieWhenAllowed()
    {
        var policy = new OvertimePolicy(RulesetCatalog.Pro2025);
        policy.StartPeriod(TeamSide.Home);
        policy.RegisterPossession(TeamSide.Away);
        OvertimeState state = policy.ExpireClock(ExhibitionPolicyFixture.Score(home: 3, away: 3));
        Assert.True(state.Ended);
        Assert.True(state.IsTie);
        Assert.Null(state.Winner);
    }

    [Fact]
    public void ClockExpiryWithATieRequiresAnotherPeriodWhenTiesAreForbidden()
    {
        var policy = new OvertimePolicy(RulesetCatalog.Pro2025 with { OvertimeAllowTies = false });
        policy.StartPeriod(TeamSide.Home);
        policy.RegisterPossession(TeamSide.Away);
        OvertimeState state = policy.ExpireClock(ExhibitionPolicyFixture.Score(home: 3, away: 3));
        Assert.False(state.Ended);
        Assert.True(state.RequiresAnotherPeriod);

        state = policy.StartPeriod(TeamSide.Away);
        Assert.Equal(2, state.Period);
        Assert.False(state.RequiresAnotherPeriod);
        Assert.False(state.Ended);
        Assert.Equal(TeamSide.Away, state.FirstPossessionTeam);
        Assert.True(state.AwayPossessed);
        Assert.False(state.HomePossessed);
        Assert.False(state.BothTeamsPossessed);
    }

    [Fact]
    public void ClockExpiryWithALeaderEndsTheGame()
    {
        var policy = new OvertimePolicy(RulesetCatalog.Pro2025);
        policy.StartPeriod(TeamSide.Home);
        OvertimeState state = policy.ExpireClock(ExhibitionPolicyFixture.Score(home: 6, away: 3));
        Assert.True(state.Ended);
        Assert.Equal(TeamSide.Home, state.Winner);
    }

    [Fact]
    public void OvertimeTimeoutAllotmentComesFromTheRuleset()
    {
        var policy = new OvertimePolicy(RulesetCatalog.Pro2025);
        Assert.Equal(2, policy.TimeoutAllotment);
        Assert.Equal(2, policy.TimeoutsFor(TeamSide.Home));
        Assert.Equal(2, policy.TimeoutsFor(TeamSide.Away));

        var custom = new OvertimePolicy(RulesetCatalog.Pro2025 with { OvertimeTimeouts = 4 });
        Assert.Equal(4, custom.TimeoutsFor(TeamSide.Home));
    }

    [Fact]
    public void StartPeriodTracksPeriodsAndClearsPriorResults()
    {
        var policy = new OvertimePolicy(RulesetCatalog.Pro2025);
        OvertimeState first = policy.StartPeriod(TeamSide.Home);
        Assert.Equal(1, first.Period);
        Assert.True(first.HomePossessed);
        Assert.False(first.AwayPossessed);
        Assert.False(first.BothTeamsPossessed);

        policy.RegisterPossession(TeamSide.Away);
        OvertimeState second = policy.StartPeriod(TeamSide.Away);
        Assert.Equal(2, second.Period);
        Assert.True(second.AwayPossessed);
        Assert.False(second.HomePossessed);
        Assert.False(second.BothTeamsPossessed);
        Assert.False(second.OpeningTouchdown);
        Assert.False(second.SuddenDeath);
        Assert.False(second.Ended);
    }

    [Fact]
    public void InvalidOvertimeInputsAreRejected()
    {
        var policy = new OvertimePolicy(RulesetCatalog.Pro2025);
        Assert.Throws<ArgumentNullException>(() => new OvertimePolicy(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => new OvertimePolicy(RulesetCatalog.Pro2025, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => policy.StartPeriod((TeamSide)99));
        Assert.Throws<ArgumentNullException>(() => policy.ResolvePlay(TeamSide.Home, null!,
            ExhibitionPolicyFixture.Score()));
        Assert.Throws<ArgumentOutOfRangeException>(() => policy.TimeoutsFor((TeamSide)99));
    }

    private static PlayRuling Touchdown(TeamSide team) =>
        ExhibitionPolicyFixture.Ruling(outcome: PlayOutcomeKind.Touchdown, scoring: ScoringKind.Touchdown,
            scoringTeam: team, points: 6, reason: DeadBallReason.GoalLine, possessionChanged: true,
            clockStops: true, restartsOnSnap: true);

    private static PlayRuling FieldGoal(TeamSide team) =>
        ExhibitionPolicyFixture.Ruling(outcome: PlayOutcomeKind.Kick, scoring: ScoringKind.FieldGoal,
            scoringTeam: team, points: 3, reason: DeadBallReason.KickEnded, clockStops: true,
            restartsOnSnap: true);

    private static PlayRuling Safety(TeamSide team) =>
        ExhibitionPolicyFixture.Ruling(outcome: PlayOutcomeKind.Safety, scoring: ScoringKind.Safety,
            scoringTeam: team, points: 2, reason: DeadBallReason.Safety, possessionChanged: true,
            clockStops: true, restartsOnSnap: true);

    private static PlayRuling Try(TeamSide team, ScoringKind scoring, int points) =>
        ExhibitionPolicyFixture.Ruling(outcome: PlayOutcomeKind.Try, scoring: scoring, scoringTeam: team,
            points: points, reason: DeadBallReason.GoalLine, clockStops: true, restartsOnSnap: true);
}
