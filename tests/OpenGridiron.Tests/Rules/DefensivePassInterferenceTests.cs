// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using System.Runtime.CompilerServices;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Rules;
using Xunit;

namespace OpenGridiron.Tests.Rules;

public sealed class DefensivePassInterferenceTests
{
    private static readonly RulesetDefinition Rules = RulesetCatalog.Pro2025;
    private readonly ExhibitionGameProgression _progression = new(Rules);

    [Fact]
    public void AcceptedDpiFromOwn32CommitsSevenYardsAndFirstAndTenAtOwn39()
    {
        DownDistanceState down = _progression.StartSeries(32, 1);
        PlayRuling original = PassWithDpi(down, foulYards: 39, deadBallYards: 39);
        Assert.False(original.FirstDownEarned);
        Assert.Equal(0f, Assert.Single(original.Penalties).Yardage);

        PlayRuling accepted = PenaltyEnforcer.Resolve(original, PenaltyDecisionKind.Accept,
            down, TeamSide.Home, RulesFixture.Clock(), Rules);
        DownDistanceState next = _progression.NextDown(down, accepted);

        Assert.True(accepted.FirstDownEarned);
        Assert.Equal(1, next.Down);
        Assert.Equal(39f, next.LineOfScrimmageYardsFromOwnGoal, 3);
        Assert.Equal(10f, next.YardsToGain, 3);
        Assert.Equal(7f, accepted.YardsGained, 3);
        Assert.Equal(7f, Assert.Single(accepted.Penalties).Yardage, 3);
    }

    [Theory]
    [InlineData(true, 1, 10, 7)]
    [InlineData(false, 2, 3, 0)]
    public void ExhibitionCommitsTheDpiDecisionAndPublishesTheEnforcedYards(bool accept,
        int expectedDown, float expectedDistance, float expectedEnforcement)
    {
        RulesetDefinition rules = Rules with { Id = "dpi-fixture", FlyTouchbackYards = 32 };
        var config = new ExhibitionConfig("home", "away", ControlMode.Human, ControlMode.Human, rules, Seed: 42);
        using var match = new ExhibitionMatch(config, [RulesFixture.Offense], [RulesFixture.Defense],
            progression: new ExhibitionGameProgression(rules));
        match.AdvanceOneTick();
        Submit(match, TeamSide.Away, 1, ExhibitionCommandKind.ChooseCoinToss,
            command => command with { TossCall = CoinTossCall.Heads, TossChoice = CoinTossChoice.Receive });
        AdvanceTo(match, ExhibitionPhase.PlaySelection);
        TeamSide kicking = Assert.IsType<TeamSide>(match.Snapshot.KickingTeam);
        Submit(match, kicking, 2, ExhibitionCommandKind.KickIntent,
            command => command with { Kick = new KickIntent(KickKind.Kickoff, 1, 0, MathF.PI / 4) });
        AdvanceTo(match, ExhibitionPhase.PlaySelection);

        ExhibitionSnapshot start = match.Snapshot;
        Assert.Equal(32f, start.DownDistance.LineOfScrimmageYardsFromOwnGoal, 3);
        PlayRuling original = PassWithDpi(start.DownDistance, foulYards: 39, deadBallYards: 39, offense: start.Possession);
        // Drive real decision admission and commit with fixed whistle facts so detection tuning cannot change this fixture.
        SetPendingRuling(match, original, 0);
        AdvanceTo(match, ExhibitionPhase.PenaltyEnforcement);
        Assert.Equal(0f, Assert.Single(match.Snapshot.PendingPenalties).Yardage);

        ExhibitionCommit commit = Submit(match, start.Possession, 3,
            accept ? ExhibitionCommandKind.AcceptPenalty : ExhibitionCommandKind.DeclinePenalty);
        PlayRuling committed = Assert.IsType<PlayRuling>(commit.After.LastRuling);
        Assert.Same(committed, commit.Play?.Ruling);
        Assert.Same(committed, Assert.Single(commit.Events, ev => ev.Kind == ExhibitionEventKind.PlayRuled).Ruling);
        Assert.Equal(expectedDown, commit.After.DownDistance.Down);
        Assert.Equal(39f, commit.After.DownDistance.LineOfScrimmageYardsFromOwnGoal, 3);
        Assert.Equal(expectedDistance, commit.After.DownDistance.YardsToGain, 3);
        Assert.Equal(accept, committed.FirstDownEarned);
        Assert.Equal(accept, commit.Events.Any(ev => ev.Kind == ExhibitionEventKind.FirstDown));
        ExhibitionEvent disposition = Assert.Single(commit.Events, ev =>
            ev.Kind is ExhibitionEventKind.PenaltyEnforced or ExhibitionEventKind.PenaltyDeclined);
        Assert.Equal(accept ? ExhibitionEventKind.PenaltyEnforced : ExhibitionEventKind.PenaltyDeclined, disposition.Kind);
        PenaltyFlag published = Assert.IsType<PenaltyFlag>(disposition.Penalty);
        Assert.Equal(expectedEnforcement, published.Yardage, 3);
        Assert.Same(published, Assert.Single(committed.Penalties));
        if (!accept)
        {
            Assert.Same(original, committed);
            Assert.Equal(PlayOutcomeKind.CompletedPass, committed.OutcomeKind);
            Assert.Equal(7f, committed.YardsGained, 3);
        }
    }

    [Fact]
    public void AcceptedDpiNullifiesAnInterceptionAndReturnsTheBallToTheOffense()
    {
        DownDistanceState down = _progression.StartSeries(32, -1) with { Down = 4 };
        PlayRuling original = PassWithDpi(down, foulYards: 39, deadBallYards: 23, intercepted: true);
        Assert.Equal(PlayOutcomeKind.Interception, original.OutcomeKind);
        Assert.True(original.PossessionChanged);
        Assert.Equal(TeamSide.Away, original.NextPossessionTeam);

        PlayRuling accepted = PenaltyEnforcer.Resolve(original, PenaltyDecisionKind.Accept,
            down, TeamSide.Home, RulesFixture.Clock(), Rules);
        DownDistanceState next = _progression.NextDown(down, accepted);

        Assert.Equal(PlayOutcomeKind.NoPlay, accepted.OutcomeKind);
        Assert.False(accepted.PossessionChanged);
        Assert.Equal(TeamSide.Home, accepted.NextPossessionTeam);
        Assert.True(accepted.FirstDownEarned);
        Assert.Equal(1, next.Down);
        Assert.Equal(down.AttackSign, next.AttackSign);
        Assert.Equal(39f, next.LineOfScrimmageYardsFromOwnGoal, 3);
        Assert.Equal(7f, Assert.Single(accepted.Penalties).Yardage, 3);
    }

    [Theory]
    [InlineData(1, 90, 103, 99)]
    [InlineData(-1, 98, 100, 99)]
    [InlineData(1, 98.5f, 103, 99.25f)]
    [InlineData(-1, 98.5f, 99.75f, 99.75f)]
    public void AcceptedDpiUsesTheSpotFoulOrEndZoneException(int sign, float previous, float foul, float expectedSpot)
    {
        DownDistanceState down = _progression.StartSeries(previous, sign);
        PlayRuling original = PassWithDpi(down, foul, deadBallYards: 101);
        Assert.Equal(ScoringKind.Touchdown, original.ScoringKind);

        PlayRuling accepted = PenaltyEnforcer.Resolve(original, PenaltyDecisionKind.Accept,
            down, TeamSide.Home, RulesFixture.Clock(), Rules);
        DownDistanceState next = _progression.NextDown(down, accepted);

        Assert.Equal(0, accepted.PointsAwarded);
        Assert.True(accepted.FirstDownEarned);
        Assert.Equal(1, next.Down);
        Assert.True(next.IsGoalToGo);
        Assert.Equal(expectedSpot, next.LineOfScrimmageYardsFromOwnGoal, 3);
        Assert.Equal(100f - expectedSpot, next.YardsToGain, 3);
        Assert.Equal(expectedSpot - previous, accepted.YardsGained, 3);
        Assert.Equal(accepted.YardsGained, Assert.Single(accepted.Penalties).Yardage);
    }

    private static PlayRuling PassWithDpi(DownDistanceState down, float foulYards, float deadBallYards,
        TeamSide offense = TeamSide.Home, bool intercepted = false)
    {
        float foulX = foulYards == 100f
            ? ScrimmageSpots.Goal * down.AttackSign
            : ScrimmageSpots.WorldX(foulYards, down.AttackSign);
        float deadBallX = ScrimmageSpots.WorldX(deadBallYards, down.AttackSign);
        var flag = new PenaltyFlag(new SimulationTick(2), PenaltyKind.DefensivePassInterference,
            ScrimmageSpots.Other(offense), new PlayerId(12), 0, true, false, false, PenaltyEnforcementSpot.SpotOfFoul,
            foulX, "Defensive pass interference.");
        PlayerSnapshot catcher = intercepted
            ? RulesFixture.Player(12, 2, deadBallX, 0)
            : RulesFixture.Player(3, 1, deadBallX, 0);
        PassDiagnostics pass = RulesFixture.Pass(new PlayerId(3), down.AttackSign);
        MatchSnapshot whistle = RulesFixture.Frame(3, [catcher], catcher.PlayerId,
            new Vector3(deadBallX, 0, 0), pass: pass);
        SimulationEventKind catchKind = intercepted ? SimulationEventKind.Interception : SimulationEventKind.CatchCompleted;
        return PlayOfficiating.Rule([whistle], [RulesFixture.Event(1, SimulationEventKind.PassReleased, 1),
            RulesFixture.Event(3, catchKind, catcher.PlayerId.Value)],
            Rules, down, offense, RulesFixture.Clock(), [flag]);
    }

    private static ExhibitionCommit Submit(ExhibitionMatch match, TeamSide team, long sequence, ExhibitionCommandKind kind,
        Func<ExhibitionCommand, ExhibitionCommand>? configure = null)
    {
        ExhibitionSnapshot snapshot = match.Snapshot;
        var command = new ExhibitionCommand(1, snapshot.MatchId, sequence,
            new SimulationTick(snapshot.GameTick.Value + 1), team, kind);
        Assert.True(match.Submit(team, configure?.Invoke(command) ?? command));
        return match.AdvanceOneTick();
    }

    private static void AdvanceTo(ExhibitionMatch match, ExhibitionPhase phase)
    {
        for (int i = 0; i < 10 && match.Snapshot.Phase != phase; i++)
        {
            match.AdvanceOneTick();
        }

        Assert.Equal(phase, match.Snapshot.Phase);
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "SetPendingRuling")]
    private static extern void SetPendingRuling(ExhibitionMatch match, PlayRuling ruling, int previouslyFlagged);
}
