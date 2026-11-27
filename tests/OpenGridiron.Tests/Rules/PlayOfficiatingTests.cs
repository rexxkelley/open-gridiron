// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Rules;
using Xunit;

namespace OpenGridiron.Tests.Rules;

public sealed class PlayOfficiatingTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void RulesTouchdownSafetyAndTryFromEitherDirection(int sign)
    {
        MatchSnapshot across = Held(1, 1, 46 * sign);
        PlayRuling touchdown = Rule([across], [], RulesFixture.Down(sign: sign));
        Assert.Equal(PlayOutcomeKind.Touchdown, touchdown.OutcomeKind);
        Assert.Equal(TeamSide.Home, touchdown.ScoringTeam);
        Assert.Equal(6, touchdown.PointsAwarded);
        Assert.Equal(45.72f * sign, touchdown.SpotMeters.X, 3);

        MatchSnapshot downed = Held(1, 1, -46 * sign, status: ContactStatus.Downed);
        PlayRuling safety = Rule([downed], [RulesFixture.Event(1, SimulationEventKind.CarrierDowned, 1)],
            RulesFixture.Down(sign: sign));
        Assert.Equal(PlayOutcomeKind.Safety, safety.OutcomeKind);
        Assert.Equal(TeamSide.Away, safety.ScoringTeam);
        Assert.Equal(2, safety.PointsAwarded);

        PlayRuling twoPoint = Rule([across], [], RulesFixture.Down(sign: sign, tryAttempt: true));
        Assert.Equal(ScoringKind.TwoPoint, twoPoint.ScoringKind);
        Assert.Equal(2, twoPoint.PointsAwarded);
        Assert.Equal(PlayOutcomeKind.Try, twoPoint.OutcomeKind);
    }

    [Fact]
    public void PreservesForwardProgressWhileWrappedButIgnoresEarlierVoluntaryRetreat()
    {
        MatchSnapshot far = Held(1, 1, 13);
        MatchSnapshot before = Held(2, 1, 11);
        MatchSnapshot wrapped = Held(3, 1, 10, status: ContactStatus.Wrapped);
        MatchSnapshot down = Held(4, 1, 8, status: ContactStatus.Downed);
        PlayRuling result = Rule([far, before, wrapped, down], [RulesFixture.Event(4, SimulationEventKind.CarrierDowned, 1)]);
        Assert.Equal(11f, result.ForwardProgressXMeters);
        Assert.Equal(DeadBallReason.DownByContact, result.DeadBallReason);
        Assert.True(result.FirstDownEarned);
        Assert.False(result.ClockStops);
    }

    [Theory]
    [InlineData(1, 160, true)]
    [InlineData(2, 121, true)]
    [InlineData(2, 120, false)]
    [InlineData(4, 301, true)]
    [InlineData(4, 300, false)]
    public void OutOfBoundsUsesCrossingSpotAndClockWindow(int quarter, int seconds, bool onReady)
    {
        MatchSnapshot before = Held(1, 1, 2, y: 23);
        MatchSnapshot after = Held(2, 1, 4, y: 25);
        PlayRuling result = Rule([before, after], [RulesFixture.Event(2, SimulationEventKind.BallOut, 1)],
            clock: RulesFixture.Clock(quarter, seconds * 60));
        Assert.Equal(DeadBallReason.OutOfBounds, result.DeadBallReason);
        Assert.InRange(result.SpotMeters.X, 3.37f, 3.40f);
        Assert.True(result.ClockStops);
        Assert.Equal(onReady, result.ClockRestartsOnReady);
        Assert.Equal(!onReady, result.ClockRestartsOnSnap);
    }

    [Theory]
    [InlineData(34, PlayOutcomeKind.Interception)]
    [InlineData(47, PlayOutcomeKind.Touchback)]
    public void InterceptionAndTouchbackUseDefensePossession(float x, PlayOutcomeKind expected)
    {
        var release = RulesFixture.Event(1, SimulationEventKind.PassReleased, 1);
        MatchSnapshot taken = Held(2, 2, x, pass: RulesFixture.Pass(null));
        MatchSnapshot downed = Held(3, 2, x, status: ContactStatus.Downed, pass: RulesFixture.Pass(null));
        PlayRuling result = Rule([taken, downed],
            [release, RulesFixture.Event(2, SimulationEventKind.Interception, 12),
                RulesFixture.Event(3, SimulationEventKind.CarrierDowned, 12)]);
        Assert.Equal(expected, result.OutcomeKind);
        Assert.Equal(TeamSide.Away, result.NextPossessionTeam);
        Assert.True(result.PossessionChanged);
        if (expected == PlayOutcomeKind.Touchback)
        {
            Assert.Equal(20, ScrimmageSpots.OwnYards(result.SpotMeters.X, -1), 3);
        }
    }

    [Fact]
    public void FumbleRecoveryAndFourthDownCanChangePossession()
    {
        PlayRuling fumble = Rule([Held(2, 2, 3), Held(3, 2, 2, status: ContactStatus.Downed)],
            [RulesFixture.Event(1, SimulationEventKind.FumbleForced, 1),
                RulesFixture.Event(2, SimulationEventKind.BallRecovered, 12),
                RulesFixture.Event(3, SimulationEventKind.CarrierDowned, 12)]);
        Assert.Equal(PlayOutcomeKind.Fumble, fumble.OutcomeKind);
        Assert.Equal(TeamSide.Away, fumble.NextPossessionTeam);

        PlayRuling fourth = Rule([Held(2, 1, 5, status: ContactStatus.Downed)],
            [RulesFixture.Event(2, SimulationEventKind.CarrierDowned, 1)], RulesFixture.Down(4));
        Assert.Equal(PlayOutcomeKind.TurnoverOnDowns, fourth.OutcomeKind);
        Assert.Equal(TeamSide.Away, fourth.NextPossessionTeam);
    }

    [Fact]
    public void SimultaneousCatchStaysWithOffenseAndIncompleteStaysAtPreviousSpot()
    {
        var release = RulesFixture.Event(1, SimulationEventKind.PassReleased, 1);
        PlayRuling simultaneous = Rule([Held(2, 1, 5, pass: RulesFixture.Pass(new PlayerId(1)))],
            [release, RulesFixture.Event(2, SimulationEventKind.SimultaneousCatch, 1),
                RulesFixture.Event(2, SimulationEventKind.CatchCompleted, 1, 1)]);
        Assert.Equal(PlayOutcomeKind.CompletedPass, simultaneous.OutcomeKind);
        Assert.Equal(TeamSide.Home, simultaneous.NextPossessionTeam);
        Assert.True(simultaneous.Completion);

        MatchSnapshot ground = RulesFixture.Frame(2, [RulesFixture.Player(1, 1, -3, 0)],
            null, new Vector3(9, 0, 0), pass: RulesFixture.Pass(null, result: PassOutcome.Incomplete));
        PlayRuling incomplete = Rule([ground], [release, RulesFixture.Event(2, SimulationEventKind.BallGrounded, 1)]);
        Assert.Equal(PlayOutcomeKind.IncompletePass, incomplete.OutcomeKind);
        Assert.Equal(0, incomplete.SpotMeters.X);
        Assert.True(incomplete.ClockRestartsOnSnap);
    }

    [Fact]
    public void BackwardPassThatHitsTheGroundRemainsAPlayableLooseBall()
    {
        MatchSnapshot recovered = Held(3, 2, -7, pass: RulesFixture.Pass(null, sign: -1));
        PlayRuling ruling = Rule([recovered],
            [RulesFixture.Event(1, SimulationEventKind.PassReleased, 1),
                RulesFixture.Event(2, SimulationEventKind.BallGrounded, 1),
                RulesFixture.Event(3, SimulationEventKind.BallRecovered, 12)]);
        Assert.Equal(PlayOutcomeKind.Fumble, ruling.OutcomeKind);
        Assert.False(ruling.Completion);
        Assert.Equal(TeamSide.Away, ruling.NextPossessionTeam);
    }

    [Fact]
    public void ForwardFumbleOutOfBoundsSpotsAtTheFumble()
    {
        PlayerSnapshot runner = RulesFixture.Player(1, 1, 6, 21);
        MatchSnapshot fumble = RulesFixture.Frame(1, [runner], null, runner.PositionMeters, phase: BallPhase.Loose);
        MatchSnapshot boundary = RulesFixture.Frame(2, [runner], null, new Vector3(9, ScrimmageSpots.Sideline, 0));
        PlayRuling ruling = Rule([fumble, boundary],
            [RulesFixture.Event(1, SimulationEventKind.FumbleForced, 1),
                RulesFixture.Event(2, SimulationEventKind.BallOut, 1)]);
        Assert.Equal(PlayOutcomeKind.Fumble, ruling.OutcomeKind);
        Assert.Equal(6, ruling.SpotMeters.X);
        Assert.Equal(TeamSide.Home, ruling.NextPossessionTeam);
    }

    private static MatchSnapshot Held(int tick, int team, float x, float y = 0, ContactStatus? status = null,
        PassDiagnostics pass = default)
    {
        PlayerSnapshot player = RulesFixture.Player(team == 1 ? 1 : 12, team, x, y);
        return RulesFixture.Frame(tick, [player], player.PlayerId, player.PositionMeters, status: status, pass: pass);
    }

    private static PlayRuling Rule(IReadOnlyList<MatchSnapshot> frames, IReadOnlyList<SimulationEvent> events,
        DownDistanceState? down = null, GameClockState? clock = null) =>
        PlayOfficiating.Rule(frames, events, RulesetCatalog.Pro2025, down ?? RulesFixture.Down(), TeamSide.Home,
            clock ?? RulesFixture.Clock());
}
