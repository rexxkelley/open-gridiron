// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using Xunit;

namespace OpenGridiron.Tests.Exhibition;

/// <summary>
/// Issue #11: the timeout control and the authority share one availability rule. Timeouts exist only in the three
/// live administrative phases, only with a timeout remaining, and never on a kickoff or try.
/// </summary>
public sealed class TimeoutAvailabilityTests
{
    [Theory]
    [InlineData(ExhibitionPhase.BetweenPlays)]
    [InlineData(ExhibitionPhase.PlaySelection)]
    [InlineData(ExhibitionPhase.PreSnap)]
    public void LegalAdministrativePhasesAllowATimeoutWithTimeRemaining(ExhibitionPhase phase)
    {
        Assert.True(ExhibitionTimeouts.IsAvailable(phase, Scrimmage(), Score(homeTimeouts: 3, awayTimeouts: 2), TeamSide.Home));
        Assert.True(ExhibitionTimeouts.IsAvailable(phase, Scrimmage(), Score(homeTimeouts: 3, awayTimeouts: 2), TeamSide.Away));
    }

    [Theory]
    [InlineData(ExhibitionPhase.Setup)]
    [InlineData(ExhibitionPhase.CoinToss)]
    [InlineData(ExhibitionPhase.Pregame)]
    [InlineData(ExhibitionPhase.LivePlay)]
    [InlineData(ExhibitionPhase.DeadBall)]
    [InlineData(ExhibitionPhase.PenaltyEnforcement)]
    [InlineData(ExhibitionPhase.QuarterBreak)]
    [InlineData(ExhibitionPhase.Halftime)]
    [InlineData(ExhibitionPhase.Final)]
    public void NonAdministrativePhasesRejectTimeouts(ExhibitionPhase phase)
    {
        Assert.False(ExhibitionTimeouts.IsAvailable(phase, Scrimmage(), Score(homeTimeouts: 3, awayTimeouts: 3), TeamSide.Home));
        Assert.False(ExhibitionTimeouts.IsAvailable(phase, Scrimmage(), Score(homeTimeouts: 3, awayTimeouts: 3), TeamSide.Away));
    }

    [Fact]
    public void ExhaustedTimeoutsKickoffsAndTriesRejectTimeouts()
    {
        Assert.False(ExhibitionTimeouts.IsAvailable(ExhibitionPhase.PreSnap, Scrimmage(), Score(homeTimeouts: 0, awayTimeouts: 3),
            TeamSide.Home));
        Assert.True(ExhibitionTimeouts.IsAvailable(ExhibitionPhase.PreSnap, Scrimmage(), Score(homeTimeouts: 0, awayTimeouts: 3),
            TeamSide.Away));

        DownDistanceState kickoff = Scrimmage() with { IsKickoff = true };
        DownDistanceState tryAttempt = Scrimmage() with { IsTryAttempt = true };
        Assert.False(ExhibitionTimeouts.IsAvailable(ExhibitionPhase.PlaySelection, kickoff, Score(3, 3), TeamSide.Home));
        Assert.False(ExhibitionTimeouts.IsAvailable(ExhibitionPhase.PreSnap, tryAttempt, Score(3, 3), TeamSide.Home));
    }

    private static DownDistanceState Scrimmage() => new(
        Down: 2, YardsToGain: 7.5f, LineOfScrimmageYardsFromOwnGoal: 32f, LineToGainYardsFromOwnGoal: 39.5f,
        IsGoalToGo: false, AttackSign: 1, IsTryAttempt: false, IsKickoff: false);

    private static ScoreState Score(int homeTimeouts, int awayTimeouts) =>
        new(HomeScore: 0, AwayScore: 0, [0, 0, 0, 0], [0, 0, 0, 0],
            HomeTimeouts: homeTimeouts, AwayTimeouts: awayTimeouts);
}
