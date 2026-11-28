// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Rules;
using Xunit;

namespace OpenGridiron.Tests.Rules;

public sealed class RulesTests
{
    [Fact]
    public void CatalogPinsTheReferenceAndRoundTripsCustomRules()
    {
        RulesetDefinition reference = RulesetCatalog.Pro2025;
        Assert.Equal("pro-2025-v1", reference.Id);
        Assert.Equal("2025 NFL Official Playing Rules", reference.ReferenceRulebookEdition);
        Assert.Equal((20, 35, 20, 40), (reference.KickoffLandingZoneEndYards, reference.FlyTouchbackYards,
            reference.BouncedTouchbackYards, reference.ShortKickoffSpotYards));
        Assert.Equal((5.6388f, 3.048f), (reference.WidthMeters, reference.CrossbarHeightMeters));
        Assert.True(reference.OvertimeBothTeamsPossess);
        Assert.Equal(reference, RulesetCatalog.Load(RulesetCatalog.Save(reference)));
        RulesetDefinition custom = reference with { Id = "test-v1", QuarterLengthSeconds = 180, TimeoutsPerHalf = 2 };
        Assert.Equal(custom, RulesetCatalog.Load(RulesetCatalog.Save(custom)));
    }

    [Theory]
    [InlineData("{\"schemaVersion\":2}")]
    [InlineData("{\"id\":\"test\",\"quarterLengthSeconds\":119}")]
    [InlineData("{\"name\":\"\",\"schemaVersion\":1}")]
    [InlineData("{\"quarterLengthSeconds\":120}")]
    [InlineData("{\"id\":\"test\",\"script\":\"invalid\"}")]
    [InlineData("{\"id\":\"a\",\"id\":\"b\"}")]
    public void CatalogRejectsInvalidOrUnversionedOverrides(string json) =>
        Assert.Throws<InvalidDataException>(() => RulesetCatalog.Load(System.Text.Encoding.UTF8.GetBytes(json)));

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void AlignmentUsesCommittedCentersAndTeamDirection(int sign)
    {
        PlayDefinition offense = RulesFixture.Offense;
        MatchSnapshot legal = RulesFixture.Alignment(sign);
        Assert.Empty(AlignmentValidator.Inspect(legal, offense, 0, sign, TeamSide.Home, new SimulationTick(2)));

        MatchSnapshot illegal = RulesFixture.Alignment(sign, offside: true, invalidFormation: true);
        ImmutableArray<PenaltyFlag> flags = AlignmentValidator.Inspect(illegal, offense, 0, sign, TeamSide.Home, new SimulationTick(2));
        Assert.Collection(flags, flag =>
        {
            Assert.Equal(PenaltyKind.IllegalFormation, flag.Kind);
            Assert.Equal(TeamSide.Home, flag.OffendingTeam);
        }, flag =>
        {
            Assert.Equal(PenaltyKind.Offside, flag.Kind);
            Assert.Equal(TeamSide.Away, flag.OffendingTeam);
            Assert.Equal(new PlayerId(12), flag.OffendingPlayer);
        });
        PenaltyFlag falseStart = Assert.IsType<PenaltyFlag>(PenaltyDetector.CheckFalseStart(legal, illegal, offense,
            new SimulationTick(2), TeamSide.Home, 0));
        Assert.Equal(PenaltyKind.FalseStart, falseStart.Kind);
        Assert.True(falseStart.DeadBallFoul);
    }

    [Fact]
    public void DelayRequiresRunningClockAtZero()
    {
        var tick = new SimulationTick(30);
        Assert.Null(PenaltyDetector.CheckDelayOfGame(new PlayClockState(1, true, 25), tick, TeamSide.Home, 0));
        Assert.Null(PenaltyDetector.CheckDelayOfGame(new PlayClockState(0, false, 25), tick, TeamSide.Home, 0));
        PenaltyFlag flag = Assert.IsType<PenaltyFlag>(
            PenaltyDetector.CheckDelayOfGame(new PlayClockState(0, true, 25), tick, TeamSide.Home, 0));
        Assert.Equal(PenaltyKind.DelayOfGame, flag.Kind);
        Assert.True(flag.DeadBallFoul);
    }

    [Fact]
    public void HoldingRequiresSustainedRestrainingEngagementAfterDefenderBeatsFrame()
    {
        PlayerSnapshot blocker = RulesFixture.Player(1, 1, 0, 0);
        PlayerSnapshot defender = RulesFixture.Player(12, 2, 0, 0.7f);
        var engagement = new EngagementSnapshot(blocker.PlayerId, defender.PlayerId,
            EngagementLeverage.DefenderAdvantage, new SimulationTick(5))
        { Restrained = true };
        MatchSnapshot before = RulesFixture.Frame(95, [blocker, defender], blocker.PlayerId, blocker.PositionMeters,
            engagements: [engagement]);
        MatchSnapshot after = RulesFixture.Frame(96, [blocker, defender], blocker.PlayerId, blocker.PositionMeters,
            engagements: [engagement]);

        Assert.Empty(PenaltyDetector.InspectLivePlay([before], [], RulesFixture.Offense, RulesFixture.Down(), TeamSide.Home));
        PenaltyFlag flag = Assert.Single(PenaltyDetector.InspectLivePlay([before, after], [], RulesFixture.Offense,
            RulesFixture.Down(), TeamSide.Home));
        Assert.Equal(PenaltyKind.OffensiveHolding, flag.Kind);
        Assert.Equal(10f, flag.Yardage);
        MatchSnapshot noRestraint = RulesFixture.Frame(96, [blocker, defender], blocker.PlayerId, blocker.PositionMeters,
            engagements: [engagement with { Restrained = false }]);
        Assert.Empty(PenaltyDetector.InspectLivePlay([noRestraint], [], RulesFixture.Offense, RulesFixture.Down(), TeamSide.Home));

        MatchSnapshot facing = RulesFixture.Frame(96, [blocker, RulesFixture.Player(12, 2, 0.7f, 0)],
            blocker.PlayerId, blocker.PositionMeters, engagements: [engagement]);
        Assert.Empty(PenaltyDetector.InspectLivePlay([facing], [], RulesFixture.Offense, RulesFixture.Down(), TeamSide.Home));
    }

    [Theory]
    [InlineData(true, 0, true)]
    [InlineData(false, 0, false)]
    [InlineData(true, 8.9f, false)]
    public void PassInterferenceRequiresAReachablePassAndContactBeforeArrival(bool reachable, float ballX, bool flagExpected)
    {
        PlayerSnapshot receiver = RulesFixture.Player(3, 1, 9, 0);
        PlayerSnapshot defender = RulesFixture.Player(12, 2, 9, 0.6f);
        PassDiagnostics pass = RulesFixture.Pass(new PlayerId(3), reachable: reachable) with
        {
            ReleaseVelocityMetersPerSecond = new Vector3(15, 0, 3)
        };
        var engagement = new EngagementSnapshot(defender.PlayerId, receiver.PlayerId,
            EngagementLeverage.Neutral, new SimulationTick(101))
        { Restrained = true };
        MatchSnapshot before = RulesFixture.Frame(100, [receiver, defender], null, new Vector3(ballX, 0, 1.5f),
            phase: BallPhase.InFlight, pass: pass);
        MatchSnapshot after = RulesFixture.Frame(101, [receiver, defender], null, new Vector3(ballX, 0, 1.5f),
            phase: BallPhase.InFlight, pass: pass, engagements: [engagement]);
        ImmutableArray<PenaltyFlag> flags = PenaltyDetector.InspectLivePlay([before, after], [], RulesFixture.Offense,
            RulesFixture.Down(), TeamSide.Home);
        if (flagExpected)
        {
            PenaltyFlag flag = Assert.Single(flags);
            Assert.Equal(PenaltyKind.DefensivePassInterference, flag.Kind);
            Assert.True(flag.AutomaticFirstDown);
            Assert.Equal(9f, flag.SpotXMeters);
        }
        else
        {
            Assert.Empty(flags);
        }
    }

    [Theory]
    [InlineData(1, 1, true)]
    [InlineData(-1, -1, true)]
    [InlineData(1, -1, false)]
    [InlineData(-1, 1, false)]
    public void IllegalForwardPassUsesReleaseTickAndDirection(int attackSign, int velocitySign, bool expected)
    {
        MatchSnapshot release = RulesFixture.Frame(100, [RulesFixture.Player(1, 1, attackSign * 0.4f, 0)],
            null, new Vector3(attackSign * 0.4f, 0, 1), phase: BallPhase.InFlight,
            pass: RulesFixture.Pass(null, velocitySign));
        ImmutableArray<PenaltyFlag> flags = PenaltyDetector.InspectLivePlay([release],
            [RulesFixture.Event(100, SimulationEventKind.PassReleased, 1)], RulesFixture.Offense,
            RulesFixture.Down(sign: attackSign), TeamSide.Home);
        if (expected)
        {
            PenaltyFlag flag = Assert.Single(flags);
            Assert.Equal(PenaltyKind.IllegalForwardPass, flag.Kind);
            Assert.True(flag.LossOfDown);
        }
        else
        {
            Assert.Empty(flags);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void AcceptDeclineAutomaticFirstAndHalfDistance(int sign)
    {
        DownDistanceState down = RulesFixture.Down(yards: 98, sign: sign, target: 100);
        float los = ScrimmageSpots.WorldX(98, sign);
        var foul = new PenaltyFlag(new SimulationTick(8), PenaltyKind.DefensiveHolding, TeamSide.Away, null, 5,
            true, false, false, PenaltyEnforcementSpot.PreviousSpot, los, "Holding");
        PlayRuling original = RulesFixture.Ruling(foul);
        GameClockState expired = RulesFixture.Clock(quarter: 2, ticks: 0);
        PlayRuling accepted = PenaltyEnforcer.Resolve(original, PenaltyDecisionKind.Accept, down,
            TeamSide.Home, expired, RulesetCatalog.Pro2025);
        Assert.Equal(99f, ScrimmageSpots.OwnYards(accepted.SpotMeters.X, sign), 3);
        Assert.True(accepted.FirstDownEarned);
        Assert.True(accepted.UntimedDown);
        Assert.Same(original, PenaltyEnforcer.Resolve(original, PenaltyDecisionKind.Decline, down,
            TeamSide.Home, expired, RulesetCatalog.Pro2025));
    }

    [Fact]
    public void OffsettingAndLossOfDownResetTheOfficialOutcome()
    {
        DownDistanceState down = RulesFixture.Down(number: 4);
        var illegal = new PenaltyFlag(new SimulationTick(8), PenaltyKind.IllegalForwardPass, TeamSide.Home,
            new PlayerId(1), 5, false, true, false, PenaltyEnforcementSpot.SpotOfFoul, 4, "Illegal pass");
        var offside = new PenaltyFlag(new SimulationTick(2), PenaltyKind.Offside, TeamSide.Away, new PlayerId(12),
            5, false, false, false, PenaltyEnforcementSpot.PreviousSpot, 0, "Offside");
        PlayRuling original = RulesFixture.Ruling(offside, illegal);
        PlayRuling offset = PenaltyEnforcer.Resolve(original, PenaltyDecisionKind.Offsetting, down,
            TeamSide.Home, RulesFixture.Clock(), RulesetCatalog.Pro2025);
        Assert.True(offset.ReplayDown);
        Assert.Equal(0, offset.SpotMeters.X);
        Assert.Equal(0, offset.PointsAwarded);

        PlayRuling loss = PenaltyEnforcer.Resolve(RulesFixture.Ruling(illegal), PenaltyDecisionKind.Accept, down,
            TeamSide.Home, RulesFixture.Clock(), RulesetCatalog.Pro2025);
        Assert.Equal(PlayOutcomeKind.TurnoverOnDowns, loss.OutcomeKind);
        Assert.Equal(TeamSide.Away, loss.NextPossessionTeam);
        Assert.False(loss.ReplayDown);
    }
}

internal static class RulesFixture
{
    internal static PlayDefinition Offense { get; } = Load("shotgun-slants.offense.json");
    internal static PlayDefinition Defense { get; } = Load("cover3.defense.json");
    internal static PlayDefinition Kneel { get; } = Load("qb-kneel.offense.json");

    internal static MatchSnapshot Alignment(int sign, bool offside = false, bool invalidFormation = false)
    {
        PlayerSnapshot[] players = Offense.Slots.Concat(Defense.Slots).Select((slot, i) =>
        {
            float x = (i == 11 && offside) ? -0.2f : invalidFormation && i is >= 6 and <= 8 ? -2f : slot.AlignmentMeters.X;
            return Player(i + 1, i < 11 ? 1 : 2, sign * x, sign * slot.AlignmentMeters.Y);
        }).ToArray();
        return new MatchSnapshot(new MatchId(1), default, players);
    }

    internal static PlayerSnapshot Player(int id, int team, float x, float y) => new(new EntityId(id),
        new PlayerId(id), new TeamId(team), new Vector3(x, y, 0), Vector3.Zero, 0);

    internal static MatchSnapshot Frame(long tick, IReadOnlyList<PlayerSnapshot> players, PlayerId? owner, Vector3 spot,
        ContactStatus? status = null, BallPhase phase = BallPhase.Dead, PassDiagnostics pass = default,
        IReadOnlyList<EngagementSnapshot>? engagements = null)
    {
        var time = new SimulationTick(tick);
        var ball = new BallSnapshot(new FootballId(1), owner.HasValue ? BallPhase.Possessed : phase, owner,
            spot, pass.ReleaseVelocityMetersPerSecond, Quaternion.Identity, Vector3.Zero);
        var passing = new PassingSnapshot(ball, time, pass);
        ContactSnapshot? contact = null;
        if (status.HasValue || engagements is not null)
        {
            ContactRepState ended = status == ContactStatus.Downed ? ContactRepState.Ended : ContactRepState.Live;
            contact = new ContactSnapshot([.. players.Select(player =>
                new PlayerContactSnapshot(player.PlayerId, player.PlayerId == owner ? status ?? ContactStatus.Open : ContactStatus.Open, 1))],
                engagements ?? [])
            {
                Diagnostics = new ContactDiagnostics(ended, null, default, default, 0, null, default, null, null, default)
            };
        }

        return new MatchSnapshot(new MatchId(1), time, players, passing, contact);
    }

    internal static PassDiagnostics Pass(PlayerId? target, int sign = 1, bool reachable = true, PassOutcome result = PassOutcome.None) =>
        new(target, PassStyle.Touch, new Vector3(9, 0, 1.5f), new Vector3(-3, 0, 2),
            new Vector3(15 * sign, 0, 0), new Vector3(9, 0, 0), 0.8f, 12f, 0, result, default, default, reachable);

    internal static DownDistanceState Down(int number = 1, float yards = 50, int sign = 1, float target = 60,
        bool tryAttempt = false) =>
        new(number, target - yards, yards, target, target == 100, sign, tryAttempt, false);

    internal static GameClockState Clock(int quarter = 1, int ticks = 20000) =>
        new(quarter, false, 0, ticks, ticks > 0, false, 54000);

    internal static SimulationEvent Event(long tick, SimulationEventKind kind, int player, int ordinal = 0) =>
        new(new SimulationTick(tick), ordinal, kind, new PlayerId(player));

    internal static PlayRuling Ruling(params PenaltyFlag[] flags) =>
        new(PlayOutcomeKind.Touchdown, ScoringKind.Touchdown, TeamSide.Home, 6, DeadBallReason.GoalLine,
            new Vector3(45.72f, 0, 0), 45.72f, 50f, false, TeamSide.Home, false, true, false, true, 40, false,
            [.. flags], "Touchdown");

    private static PlayDefinition Load(string name)
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            string path = Path.Combine(directory.FullName, "content", "base", "plays", name);
            if (File.Exists(path))
            {
                return PlaybookLoader.LoadFile(path);
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException("Base play fixture was not found.", name);
    }
}
