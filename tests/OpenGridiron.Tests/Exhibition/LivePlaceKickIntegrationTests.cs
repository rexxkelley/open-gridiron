// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Kicking;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Teams;
using Xunit;
using Xunit.Abstractions;

namespace OpenGridiron.Tests.Exhibition;

/// <summary>
/// Live field goals and tries inside the exhibition: dead-ball ruling, possession, committed spot,
/// clock and the next phase (#42, #43).
/// </summary>
public sealed class LivePlaceKickIntegrationTests(ITestOutputHelper output)
{
    private const int MaximumTicks = 20_000;
    private static readonly RulesetDefinition Rules = RulesetCatalog.Pro2025;

    [Fact]
    public void GoodFieldGoalIsPlayedLiveScoresAndKicksOff()
    {
        using ExhibitionMatch match = CreateMatch(new DownDistanceState(4, 10, 80, 90, false, 0, false, false),
            new KickIntent(KickKind.FieldGoal, 0.9f, 0, 0.56f), seed: 4211);
        (ExhibitionSnapshot before, ImmutableArray<KickLiveSnapshot> live, ExhibitionCommit ruled) =
            PlayKick(match, KickKind.FieldGoal);
        TeamSide kicking = before.Possession;

        Assert.Equal(22, live[0].Players.Players.Count);
        Assert.Contains(live, snapshot => snapshot.Phase == KickLivePhase.Setup);
        Assert.Contains(live, snapshot => snapshot.Phase == KickLivePhase.Flight);
        Assert.All(live, snapshot => Assert.Equal(KickKind.FieldGoal, snapshot.Kind));
        Assert.NotNull(live[0].ControlledPlayer);

        KickOutcomeSnapshot kick = Assert.IsType<KickOutcomeSnapshot>(ruled.After.LastKick);
        output.WriteLine($"field goal {kick}");
        Assert.Equal(KickResultKind.Good, kick.ResultKind);
        Assert.Equal(ScoringKind.FieldGoal, ruled.After.LastRuling!.ScoringKind);
        Assert.Equal(3, Score(ruled.After, kicking) - Score(before, kicking));
        Assert.Contains(ruled.Events, fact => fact.Kind == ExhibitionEventKind.FieldGoalGood);
        Assert.Equal(ExhibitionPhase.DeadBall, ruled.Before.Phase);
        Assert.Equal(live[^1], ruled.Before.KickLive);
        Assert.Equal(kick, live[^1].Outcome);
        Assert.True(live[^1].Ball.PositionMeters.Z > Rules.CrossbarHeightMeters);
        Assert.False(ruled.Before.GameClock.Running);
        Assert.Equal(ruled.Before.GameClock.RemainingTicks, ruled.After.GameClock.RemainingTicks);
        Assert.True(ruled.After.DownDistance.IsKickoff);
        Assert.Equal(kicking, ruled.After.KickingTeam);

        // A scrimmage kick starts the clock on the snap.
        Assert.True(live[^1].ElapsedTicks > 60);
        Assert.True(before.GameClock.RemainingTicks - ruled.After.GameClock.RemainingTicks >= live[^1].ElapsedTicks - 2,
            "The game clock must run from the snap through the kick.");
    }

    [Fact]
    public void ExtraPointIsPlayedLiveUntimedAndFollowedByTheKickoff()
    {
        using ExhibitionMatch match = CreateMatch(
            new DownDistanceState(1, 2, 98, 100, true, 0, true, false),
            new KickIntent(KickKind.FieldGoal, 0.9f, 0, 0.56f), seed: 4212);
        (ExhibitionSnapshot before, ImmutableArray<KickLiveSnapshot> live, ExhibitionCommit ruled) =
            PlayKick(match, KickKind.ExtraPoint);
        TeamSide kicking = before.Possession;

        Assert.True(before.DownDistance.IsTryAttempt);
        Assert.All(live, snapshot => Assert.Equal(KickKind.ExtraPoint, snapshot.Kind));
        Assert.Contains(live, snapshot => snapshot.Phase == KickLivePhase.Flight);
        // The try is untimed: at most the snap tick itself can still come off a running clock.
        Assert.InRange(before.GameClock.RemainingTicks - ruled.After.GameClock.RemainingTicks, 0, 1);

        KickOutcomeSnapshot kick = Assert.IsType<KickOutcomeSnapshot>(ruled.After.LastKick);
        output.WriteLine($"extra point {kick}");
        Assert.Equal(PlayOutcomeKind.Try, ruled.After.LastRuling!.OutcomeKind);
        int points = kick.ResultKind == KickResultKind.Good ? 1 : 0;
        Assert.Equal(points, Score(ruled.After, kicking) - Score(before, kicking));
        Assert.True(ruled.After.DownDistance.IsKickoff);
        Assert.Equal(kicking, ruled.After.KickingTeam);
    }

    [Fact]
    public void LongMissFromTheOpponent37GivesTheDefenseItsOwn44()
    {
        using ExhibitionMatch match = CreateMatch(new DownDistanceState(4, 10, 63, 73, false, 0, false, false),
            new KickIntent(KickKind.FieldGoal, 1f, 0.12f, 0.56f), seed: 4311);
        (ExhibitionSnapshot before, _, ExhibitionCommit ruled) = PlayKick(match, KickKind.FieldGoal);
        AssertMissCommitted(before, ruled, expectedOwnYards: 44);
    }

    [Fact]
    public void CloseMissFromTheOpponent8GivesTheDefenseItsOwn20()
    {
        using ExhibitionMatch match = CreateMatch(new DownDistanceState(4, 8, 92, 100, true, 0, false, false),
            new KickIntent(KickKind.FieldGoal, 0.9f, 0.40f, 0.56f), seed: 4312);
        (ExhibitionSnapshot before, _, ExhibitionCommit ruled) = PlayKick(match, KickKind.FieldGoal);
        AssertMissCommitted(before, ruled, expectedOwnYards: 20);
    }

    [Fact]
    public void ReturnedShortMissIsSpottedWhereTheReturnEnds()
    {
        for (ulong seed = 4313; seed < 4325; seed++)
        {
            using ExhibitionMatch match = CreateMatch(new DownDistanceState(4, 10, 63, 73, false, 0, false, false),
                new KickIntent(KickKind.FieldGoal, 0.5f, 0, 0.56f), seed);
            (ExhibitionSnapshot before, _, ExhibitionCommit ruled) = PlayKick(match, KickKind.FieldGoal);
            KickOutcomeSnapshot kick = ruled.After.LastKick!;
            output.WriteLine($"seed {seed}: {kick.ResultKind} landing={kick.LandingSpotMeters} final={kick.FinalSpotXMeters:F2}");
            if (kick.ResultKind != KickResultKind.Returned)
            {
                continue;
            }

            output.WriteLine($"seed {seed}: returned miss {kick}");
            TeamSide defense = before.Possession == TeamSide.Home ? TeamSide.Away : TeamSide.Home;
            PlayRuling ruling = ruled.After.LastRuling!;
            Assert.Equal(kick.FinalSpotXMeters, ruling.SpotMeters.X, 3);
            if (ruling.ScoringKind == ScoringKind.Touchdown)
            {
                Assert.Equal(defense, ruling.ScoringTeam);
                return;
            }

            Assert.Equal(defense, ruled.After.Possession);
            Assert.Equal(1, ruled.After.DownDistance.Down);
            float expected = ScrimmageSpots.OwnYards(kick.FinalSpotXMeters, ruled.After.DownDistance.AttackSign);
            Assert.Equal(Math.Clamp(expected, 1, 99), ruled.After.DownDistance.LineOfScrimmageYardsFromOwnGoal, 1);
            Assert.NotEqual(44, ruled.After.DownDistance.LineOfScrimmageYardsFromOwnGoal, 1);
            return;
        }

        Assert.Fail("No seed produced a returned short miss.");
    }

    [Theory]
    [InlineData("cover1-blitz", 7)]
    [InlineData("cover3", 5)]
    [InlineData("field-goal-block", 7)]
    [InlineData("field-goal-safe", 5)]
    [InlineData(null, 7)]
    public void DefensiveCallMadeDuringTheTryRunsItsPlaceKickLook(string? call, int defendersOnTheBall)
    {
        // Both sides human: the defense calls its play after the offense switches to the kicked try,
        // which used to discard the call and leave the defenders standing.
        using ExhibitionMatch match = CreateMatch(new DownDistanceState(1, 2, 98, 100, true, 0, true, false),
            new KickIntent(KickKind.FieldGoal, 0.9f, 0, 0.56f), seed: 4213, human: true);
        var sequences = new long[2];
        match.AdvanceOneTick();
        Submit(match, sequences, TeamSide.Away, ExhibitionCommandKind.ChooseCoinToss,
            tossCall: CoinTossCall.Heads, tossChoice: CoinTossChoice.Receive);
        RunUntil(match, static snapshot => snapshot.DownDistance.IsKickoff && snapshot.KickingTeam is not null &&
            snapshot.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap);
        Submit(match, sequences, match.Snapshot.KickingTeam!.Value, ExhibitionCommandKind.KickIntent,
            kick: new KickIntent(KickKind.Kickoff, 1f, 0f, MathF.PI / 4));
        RunUntil(match, static snapshot => snapshot.DownDistance.IsTryAttempt &&
            snapshot.Phase == ExhibitionPhase.PlaySelection);

        TeamSide offense = match.Snapshot.Possession;
        TeamSide defense = offense == TeamSide.Home ? TeamSide.Away : TeamSide.Home;
        Submit(match, sequences, offense, ExhibitionCommandKind.ChooseTryOption, tryOption: TryOption.ExtraPoint);
        if (call is not null)
        {
            Submit(match, sequences, defense, ExhibitionCommandKind.SelectDefensePlay, playId: call);
            Assert.Equal(call, match.Snapshot.SelectedDefensePlayId);
        }

        Submit(match, sequences, offense, ExhibitionCommandKind.KickIntent,
            kick: new KickIntent(KickKind.ExtraPoint, 0.88f, 0, 0.68f));
        KickLiveSnapshot live = Assert.IsType<KickLiveSnapshot>(match.Snapshot.KickLive);
        Assert.Equal(KickKind.ExtraPoint, live.Kind);
        float line = ScrimmageSpots.WorldX(match.Snapshot.DownDistance.LineOfScrimmageYardsFromOwnGoal,
            match.Snapshot.DownDistance.AttackSign);
        var defenseTeam = new TeamId(defense == TeamSide.Home ? 1 : 2);
        int onTheBall = live.Players.Players.Count(player => player.TeamId == defenseTeam &&
            MathF.Abs(player.PositionMeters.X - line) < 1.4f);
        output.WriteLine($"call={call ?? "none"} defenders on the ball={onTheBall}");
        Assert.Equal(defendersOnTheBall, onTheBall);

        // The human defender starts on a rusher and the AI rushers attack the kick.
        PlayerSnapshot controlled = live.Players.Players.Single(player => player.EntityId == live.ControlledPlayer);
        Assert.Equal(defenseTeam, controlled.TeamId);
    }

    private static void RunUntil(ExhibitionMatch match, Func<ExhibitionSnapshot, bool> done)
    {
        for (int tick = 0; tick < MaximumTicks && !done(match.Snapshot); tick++)
        {
            match.AdvanceOneTick();
        }

        Assert.True(done(match.Snapshot), $"Condition not reached; phase={match.Snapshot.Phase}.");
    }

    private static void Submit(ExhibitionMatch match, long[] sequences, TeamSide team,
        ExhibitionCommandKind kind, CoinTossCall? tossCall = null, CoinTossChoice? tossChoice = null,
        KickIntent? kick = null, string? playId = null, TryOption? tryOption = null)
    {
        long sequence = ++sequences[(int)team];
        long tick = match.Snapshot.GameTick.Value + 1;
        bool accepted = match.Submit(team, new ExhibitionCommand(
            1, match.Snapshot.MatchId, sequence, new SimulationTick(tick), team, kind,
            PlayId: playId, TossCall: tossCall, TossChoice: tossChoice, Kick: kick, Try: tryOption));
        Assert.True(accepted, $"Rejected {kind} for {team}.");
        match.AdvanceOneTick();
    }

    private void AssertMissCommitted(ExhibitionSnapshot before, ExhibitionCommit ruled, int expectedOwnYards)
    {
        KickOutcomeSnapshot kick = Assert.IsType<KickOutcomeSnapshot>(ruled.After.LastKick);
        output.WriteLine($"miss {kick} next={ruled.After.DownDistance}");
        Assert.Contains(kick.ResultKind, new[]
        {
            KickResultKind.MissedWideLeft, KickResultKind.MissedWideRight, KickResultKind.Short
        });
        Assert.Contains(ruled.Events, fact => fact.Kind == ExhibitionEventKind.FieldGoalMissed);

        // Clock: the field goal ran the clock from the snap; the change of possession stops it.
        Assert.True(before.GameClock.RemainingTicks > ruled.After.GameClock.RemainingTicks);
        Assert.False(ruled.After.GameClock.Running);
        TeamSide defense = before.Possession == TeamSide.Home ? TeamSide.Away : TeamSide.Home;
        PlayRuling ruling = ruled.After.LastRuling!;
        Assert.True(ruling.PossessionChanged);
        Assert.Equal(defense, ruling.NextPossessionTeam);
        Assert.Equal(kick.FinalSpotXMeters, ruling.SpotMeters.X, 3);

        // The committed state, which the HUD, line markers and next play read, is the enforced spot.
        Assert.Equal(defense, ruled.After.Possession);
        Assert.Equal(1, ruled.After.DownDistance.Down);
        Assert.False(ruled.After.DownDistance.IsKickoff);
        Assert.Equal(-before.DownDistance.AttackSign, ruled.After.DownDistance.AttackSign);
        Assert.Equal(expectedOwnYards, ruled.After.DownDistance.LineOfScrimmageYardsFromOwnGoal, 2);
        Assert.Equal(expectedOwnYards + 10, ruled.After.DownDistance.LineToGainYardsFromOwnGoal, 2);
    }

    private static (ExhibitionSnapshot Before, ImmutableArray<KickLiveSnapshot> Live, ExhibitionCommit Ruled)
        PlayKick(ExhibitionMatch match, KickKind kind)
    {
        ExhibitionSnapshot? before = null;
        var live = ImmutableArray.CreateBuilder<KickLiveSnapshot>();
        for (int tick = 0; tick < MaximumTicks; tick++)
        {
            ExhibitionSnapshot previous = match.Snapshot;
            ExhibitionCommit commit = match.AdvanceOneTick();
            if (commit.After.KickLive is { } snapshot && snapshot.Kind == kind)
            {
                before ??= previous;
                snapshot.Validate();
                live.Add(snapshot);
            }

            if (before is not null && commit.Play is { } play && play.Kick?.Kind == kind)
            {
                return (before, live.ToImmutable(), commit);
            }
        }

        throw new InvalidOperationException($"No live {kind} was ruled within {MaximumTicks} ticks.");
    }

    private static int Score(ExhibitionSnapshot snapshot, TeamSide team) =>
        team == TeamSide.Home ? snapshot.Score.HomeScore : snapshot.Score.AwayScore;

    private static ExhibitionMatch CreateMatch(DownDistanceState forced, KickIntent fieldGoal, ulong seed,
        bool human = false)
    {
        string baseDirectory = ExhibitionFactory.FindDefaultContentBaseDirectory();
        string plays = Path.Combine(baseDirectory, "plays");
        TeamCatalog catalog = TeamCatalog.LoadDirectory(Path.Combine(baseDirectory, "teams"));
        TeamDefinition home = catalog.Get("ironworks-forge");
        TeamDefinition away = catalog.Get("sunbelt-zephyrs");
        (ImmutableArray<PlayDefinition> offense, ImmutableArray<PlayDefinition> defense) =
            ExhibitionFactory.LoadScrimmagePlaybooks(plays);
        ImmutableArray<PlayDefinition> special = SpecialTeamsPlaybooks.Load(plays);
        PlayDefinition block = special.Single(static play => play.Id == "field-goal-block");
        PlayDefinition safe = special.Single(static play => play.Id == "field-goal-safe");
        var resolver = new SpecialTeamsResolver(Rules,
            team => DepthChartResolver.SelectKickerPlayer(team == TeamSide.Home ? home : away).Kicker!,
            team => DepthChartResolver.SelectPunterPlayer(team == TeamSide.Home ? home : away).Kicker!,
            block,
            safe);
        var config = new ExhibitionConfig(
            HomeTeamId: "ironworks-forge",
            AwayTeamId: "sunbelt-zephyrs",
            HomeControl: human ? ControlMode.Human : ControlMode.Ai,
            AwayControl: human ? ControlMode.Human : ControlMode.Ai,
            Ruleset: Rules,
            Seed: seed,
            QuarterLengthSeconds: 600,
            OvertimeEnabled: false);
        return new ExhibitionMatch(config, offense, defense,
            progression: new ForcedFirstSeries(forced),
            specialTeams: resolver,
            coach: new PlaceKickCoach(fieldGoal),
            homeTeam: home,
            awayTeam: away,
            kickDefense: [block, safe]);
    }

    [Fact]
    public void KickDefenseLookIsRejectedOutsideAKickedTry()
    {
        using ExhibitionMatch match = CreateMatch(new DownDistanceState(4, 10, 63, 73, false, 0, false, false),
            new KickIntent(KickKind.FieldGoal, 0.9f, 0, 0.56f), seed: 4214, human: true);
        var sequences = new long[2];
        match.AdvanceOneTick();
        Submit(match, sequences, TeamSide.Away, ExhibitionCommandKind.ChooseCoinToss,
            tossCall: CoinTossCall.Heads, tossChoice: CoinTossChoice.Receive);
        RunUntil(match, static snapshot => snapshot.DownDistance.IsKickoff && snapshot.KickingTeam is not null &&
            snapshot.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap);
        Submit(match, sequences, match.Snapshot.KickingTeam!.Value, ExhibitionCommandKind.KickIntent,
            kick: new KickIntent(KickKind.Kickoff, 1f, 0f, MathF.PI / 4));
        RunUntil(match, static snapshot => !snapshot.DownDistance.IsKickoff &&
            snapshot.Phase == ExhibitionPhase.PlaySelection);

        TeamSide defense = Other(match.Snapshot.Possession);
        long sequence = ++sequences[(int)defense];
        bool accepted = match.Submit(defense, new ExhibitionCommand(
            1, match.Snapshot.MatchId, sequence, new SimulationTick(match.Snapshot.GameTick.Value + 1),
            defense, ExhibitionCommandKind.SelectDefensePlay, PlayId: "field-goal-block"));
        Assert.False(accepted, "A place-kick look must not be selectable on a scrimmage down.");
    }

    private static TeamSide Other(TeamSide team) => team == TeamSide.Home ? TeamSide.Away : TeamSide.Home;

    /// <summary>
    /// Baseline progression, except that the first drive after the opening kickoff starts in the
    /// forced field-goal or try situation, in the receiving team's attack direction.
    /// </summary>
    private sealed class ForcedFirstSeries(DownDistanceState forced) : IGameProgression
    {
        private readonly ExhibitionGameProgression _baseline = new(Rules, ExhibitionMatch.TickRateHz);
        private int _calls;

        public GameClockState TickClock(GameClockState clock) => _baseline.TickClock(clock);

        public DownDistanceState StartSeries(float yardsFromOwnGoal, int attackSign)
        {
            DownDistanceState series = _baseline.StartSeries(yardsFromOwnGoal, attackSign);
            // Calls: match reset, opening kickoff setup, then the first drive.
            return ++_calls == 3 ? forced with { AttackSign = attackSign } : series;
        }

        public DownDistanceState NextDown(DownDistanceState previous, PlayRuling ruling) =>
            _baseline.NextDown(previous, ruling);
    }

    private sealed class PlaceKickCoach(KickIntent fieldGoal) : ISituationalAiCoach
    {
        public string SelectPlay(ExhibitionSnapshot snapshot, TeamSide team, bool isOffense,
            ImmutableArray<string> choices, ulong seed) => choices[0];

        public KickIntent? SelectKick(ExhibitionSnapshot snapshot, TeamSide team, ulong seed)
        {
            if (snapshot.DownDistance.IsKickoff)
            {
                return new KickIntent(KickKind.Kickoff, 1, 0, MathF.PI / 4);
            }

            return snapshot.DownDistance.IsTryAttempt
                ? new KickIntent(KickKind.ExtraPoint, 0.88f, 0, 0.68f)
                : fieldGoal;
        }

        public TryOption SelectTry(ExhibitionSnapshot snapshot, TeamSide team, ulong seed) => TryOption.ExtraPoint;
    }
}
