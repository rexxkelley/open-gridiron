// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Tests.Rules;
using Xunit;
using Xunit.Abstractions;

namespace OpenGridiron.Tests.Exhibition;

public sealed class ExhibitionMatchTests(ITestOutputHelper output)
{
    [Fact]
    public void CompleteAiGameReplaysEveryTickAndReconcilesScore()
    {
        PlayDefinition defense = RulesFixture.Defense with
        {
            Slots = [.. RulesFixture.Defense.Slots.Select(slot => slot.Slot == 0
                ? slot with { AlignmentMeters = slot.AlignmentMeters with { X = -0.25f } } : slot)]
        };
        defense = defense with { Id = "cover3-offside" };
        var firstObserver = new Recorder();
        var playCaller = new FirstSnapOffside();
        using var first = new ExhibitionMatch(Config(), [RulesFixture.Offense], [RulesFixture.Defense, defense],
            coach: playCaller, stats: firstObserver);
        using var second = new ExhibitionMatch(Config(), [RulesFixture.Offense], [RulesFixture.Defense, defense],
            coach: playCaller);
        var seen = new HashSet<ExhibitionPhase> { first.Snapshot.Phase };
        Assert.Equal(ExhibitionPhase.Setup, first.Snapshot.Phase);
        var liveTimes = new List<double>();
        for (int i = 0; i < 150000 && first.Snapshot.Phase != ExhibitionPhase.Final; i++)
        {
            long start = Stopwatch.GetTimestamp();
            ExhibitionCommit a = first.AdvanceOneTick();
            if (a.Before.Phase == ExhibitionPhase.LivePlay)
            {
                liveTimes.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            }

            ExhibitionCommit b = second.AdvanceOneTick();
            seen.Add(a.After.Phase);
            Assert.Equal(a.After.StateHash, b.After.StateHash);
            Assert.Equal(a.Events.Select(fact => (fact.Kind, fact.Team, fact.Detail)),
                b.Events.Select(fact => (fact.Kind, fact.Team, fact.Detail)));
            Assert.InRange(a.After.DownDistance.Down, 1, 4);
            Assert.InRange(a.After.GameClock.RemainingTicks, 0, a.After.GameClock.QuarterLengthTicks);
        }

        Assert.True(first.Snapshot.Phase == ExhibitionPhase.Final,
            $"Stopped at game tick {first.Snapshot.GameTick.Value}, quarter {first.Snapshot.GameClock.Quarter}, " +
            $"{first.Snapshot.GameClock.RemainingTicks} clock ticks left, phase {first.Snapshot.Phase}.");
        liveTimes.Sort();
        double p95 = liveTimes[(int)(liveTimes.Count * 0.95)];
        double p99 = liveTimes[(int)(liveTimes.Count * 0.99)];
        output.WriteLine(FormattableString.Invariant(
            $"Game tick {first.Snapshot.GameTick.Value}, plays {first.Snapshot.PlayNumber}, measured live ticks {liveTimes.Count}, p95 {p95:F3} ms, p99 {p99:F3} ms."));

        foreach (ExhibitionPhase phase in new[]
        {
            ExhibitionPhase.CoinToss, ExhibitionPhase.Pregame, ExhibitionPhase.PlaySelection, ExhibitionPhase.PreSnap,
            ExhibitionPhase.LivePlay, ExhibitionPhase.DeadBall, ExhibitionPhase.PenaltyEnforcement,
            ExhibitionPhase.BetweenPlays, ExhibitionPhase.QuarterBreak, ExhibitionPhase.Halftime, ExhibitionPhase.Final
        })
        {
            Assert.Contains(phase, seen);
        }

        Assert.Equal(4, first.Events.Count(fact => fact.Kind == ExhibitionEventKind.QuarterEnded));
        Assert.DoesNotContain(first.Events, fact => fact.Kind == ExhibitionEventKind.TwoMinuteWarning);
        Assert.Single(first.Events, fact => fact.Kind == ExhibitionEventKind.GameFinal);
        Assert.Contains(first.Events, fact => fact.Kind == ExhibitionEventKind.PenaltyEnforced && fact.Penalty?.Kind == PenaltyKind.Offside);
        Assert.Equal(first.Snapshot.Score.HomeScore, first.Snapshot.Score.HomeQuarterScores.Sum());
        Assert.Equal(first.Snapshot.Score.AwayScore, first.Snapshot.Score.AwayQuarterScores.Sum());
        foreach (TeamSide team in Enum.GetValues<TeamSide>())
        {
            int points = first.Events.Where(fact => fact.Kind == ExhibitionEventKind.PlayRuled && fact.Ruling?.ScoringTeam == team)
                .Sum(fact => fact.Ruling!.PointsAwarded);
            Assert.Equal(team == TeamSide.Home ? first.Snapshot.Score.HomeScore : first.Snapshot.Score.AwayScore, points);
        }

        Assert.Equal(first.Events.Count(fact => fact.Kind == ExhibitionEventKind.PlayRuled), firstObserver.Plays);
        Assert.True(firstObserver.SawCommittedScrimmage);
        ExhibitionSnapshot final = first.Snapshot;
        Assert.Equal(final.StateHash, first.AdvanceOneTick().After.StateHash);
        Assert.True(first.Submit(TeamSide.Home, Command(final, TeamSide.Home, 1, ExhibitionCommandKind.Rematch)));
        ExhibitionSnapshot rematch = first.AdvanceOneTick().After;
        Assert.Equal(final.MatchId.Value + 1, rematch.MatchId.Value);
        Assert.Equal(ExhibitionPhase.Setup, rematch.Phase);
        Assert.Equal(0, rematch.PlayNumber);
        Assert.Empty(first.Events);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PreSnapTimeoutReturnsBothTeamsToPlaySelection(bool offenseCalls)
    {
        ExhibitionConfig config = Config() with { HomeControl = ControlMode.Human, AwayControl = ControlMode.Human };
        using var match = new ExhibitionMatch(config, [RulesFixture.Offense], [RulesFixture.Defense]);
        match.AdvanceOneTick();
        Assert.True(match.Submit(TeamSide.Away, Command(match.Snapshot, TeamSide.Away, 1, ExhibitionCommandKind.ChooseCoinToss) with
        {
            TossCall = CoinTossCall.Heads,
            TossChoice = CoinTossChoice.Defer
        }));
        match.AdvanceOneTick();
        AdvanceUntil(match, static snapshot => !snapshot.DownDistance.IsKickoff && snapshot.Phase == ExhibitionPhase.PlaySelection);
        TeamSide offense = match.Snapshot.Possession;
        TeamSide defense = ScrimmageSpots.Other(offense);
        Assert.True(match.Submit(offense, Command(match.Snapshot, offense, 2, ExhibitionCommandKind.SelectOffensePlay) with
            { PlayId = RulesFixture.Offense.Id }));
        match.AdvanceOneTick();
        Assert.True(match.Submit(defense, Command(match.Snapshot, defense, 2, ExhibitionCommandKind.SelectDefensePlay) with
            { PlayId = RulesFixture.Defense.Id }));
        match.AdvanceOneTick();
        Assert.Equal(ExhibitionPhase.PreSnap, match.Snapshot.Phase);
        Assert.NotNull(match.Snapshot.ActivePlaySnapshot);

        TeamSide caller = offenseCalls ? offense : defense;
        Assert.True(match.Submit(caller, Command(match.Snapshot, caller, 3, ExhibitionCommandKind.CallTimeout)));
        ExhibitionCommit timeout = match.AdvanceOneTick();
        Assert.Contains(timeout.Events, static ev => ev.Kind == ExhibitionEventKind.TimeoutCalled);
        Assert.Equal(ExhibitionPhase.PlaySelection, timeout.After.Phase);
        Assert.Null(timeout.After.SelectedOffensePlayId);
        Assert.Null(timeout.After.SelectedDefensePlayId);
        Assert.Null(timeout.After.ActivePlaySnapshot);
        Assert.False(timeout.After.GameClock.Running);
        Assert.Equal(2, caller == TeamSide.Home ? timeout.After.Score.HomeTimeouts : timeout.After.Score.AwayTimeouts);

        // Either side may now call a different play.
        Assert.True(match.Submit(offense, Command(timeout.After, offense, 4, ExhibitionCommandKind.SelectOffensePlay) with
            { PlayId = RulesFixture.Offense.Id }));
    }

    [Fact]
    public void AdmissionValidatesPhaseTeamPayloadAndClocks()
    {
        ExhibitionConfig config = Config() with
        {
            HomeControl = ControlMode.Human,
            AwayControl = ControlMode.Human,
            Ruleset = RulesetCatalog.Pro2025 with
            {
                Id = "test-delays",
                StandardPlayClockSeconds = 3,
                AdministrativePlayClockSeconds = 2
            }
        };
        using var match = new ExhibitionMatch(config, [RulesFixture.Offense], [RulesFixture.Defense]);
        Assert.False(match.Submit(TeamSide.Home, Command(match.Snapshot, TeamSide.Home, 1, ExhibitionCommandKind.Snap)));
        match.AdvanceOneTick();
        ExhibitionCommand toss = Command(match.Snapshot, TeamSide.Away, 1, ExhibitionCommandKind.ChooseCoinToss) with
        {
            TossCall = CoinTossCall.Heads,
            TossChoice = CoinTossChoice.Defer
        };
        Assert.False(match.Submit(TeamSide.Home, toss));
        Assert.False(match.Submit(TeamSide.Away, toss with { MatchId = new MatchId(20) }));
        Assert.False(match.Submit(TeamSide.Away, toss with { TossChoice = (CoinTossChoice)50 }));
        Assert.True(match.Submit(TeamSide.Away, toss));
        Assert.False(match.Submit(TeamSide.Away, toss));
        match.AdvanceOneTick();
        AdvanceUntil(match, static snapshot => !snapshot.DownDistance.IsKickoff && snapshot.Phase == ExhibitionPhase.PlaySelection);
        TeamSide possession = match.Snapshot.Possession;
        TeamSide defense = ScrimmageSpots.Other(possession);
        Assert.False(match.Submit(defense,
            Command(match.Snapshot, defense, 2, ExhibitionCommandKind.SelectOffensePlay) with { PlayId = RulesFixture.Offense.Id }));
        Assert.True(match.Submit(possession, Command(match.Snapshot, possession, 2, ExhibitionCommandKind.CallTimeout)));
        ExhibitionSnapshot timeout = match.AdvanceOneTick().After;
        int timeouts = possession == TeamSide.Home ? timeout.Score.HomeTimeouts : timeout.Score.AwayTimeouts;
        Assert.Equal(2, timeouts);
        Assert.False(match.Submit(possession, Command(timeout, possession, 2, ExhibitionCommandKind.CallTimeout)));

        AdvanceUntil(match, static snapshot => snapshot.Phase == ExhibitionPhase.PenaltyEnforcement);
        Assert.Equal(PenaltyKind.DelayOfGame, Assert.Single(match.Snapshot.PendingPenalties).Kind);
        Assert.Equal(0, match.Snapshot.PlayClock.RemainingTicks);
        Assert.Equal(0, match.Snapshot.GameClock.QuarterLengthTicks - match.Snapshot.GameClock.RemainingTicks);
        Assert.False(match.Submit(possession, Command(match.Snapshot, possession, 3, ExhibitionCommandKind.AcceptPenalty)));
        Assert.True(match.Submit(defense, Command(match.Snapshot, defense, 3, ExhibitionCommandKind.AcceptPenalty)));
        ExhibitionSnapshot penalized = match.AdvanceOneTick().After;
        Assert.Equal(1, penalized.DownDistance.Down);
        Assert.Equal(30f, penalized.DownDistance.LineOfScrimmageYardsFromOwnGoal, 3);
        Assert.Equal(ExhibitionPhase.BetweenPlays, penalized.Phase);
    }

    [Fact]
    public void SpecialTeamsAndCoachHooksReceiveAuthorityAndShortKickIsEnforced()
    {
        var resolver = new ShortKick();
        var coach = new Coach();
        using var match = new ExhibitionMatch(Config(), [RulesFixture.Offense], [RulesFixture.Defense],
            specialTeams: resolver, coach: coach);
        AdvanceUntil(match, static snapshot => snapshot.Phase == ExhibitionPhase.PreSnap && !snapshot.DownDistance.IsKickoff);
        Assert.True(resolver.Called);
        Assert.Equal(2, coach.Calls);
        Assert.Equal(40f, match.Snapshot.DownDistance.LineOfScrimmageYardsFromOwnGoal, 3);
        Assert.Contains(match.Events, fact => fact.Kind == ExhibitionEventKind.PenaltyEnforced &&
            fact.Penalty?.Kind == PenaltyKind.KickoffShortOfLandingZone);
    }

    [Fact]
    public void TiedRegulationReachesOvertimeCoinTossPeriodAndFinal()
    {
        ExhibitionConfig config = Config() with { OvertimeEnabled = true };
        using var match = new ExhibitionMatch(config, [RulesFixture.Offense], [RulesFixture.Defense],
            progression: new ShortPeriod());
        AdvanceUntil(match, static snapshot => snapshot.Phase == ExhibitionPhase.OvertimeCoinToss);
        Assert.Equal(5, match.Snapshot.GameClock.Quarter);
        Assert.Equal(36000, match.Snapshot.GameClock.RemainingTicks);
        AdvanceUntil(match, static snapshot => snapshot.Phase == ExhibitionPhase.Overtime);
        Assert.Equal(2, match.Snapshot.Score.HomeTimeouts);
        AdvanceUntil(match, static snapshot => snapshot.Phase == ExhibitionPhase.Final);
        Assert.Single(match.Events, fact => fact.Kind == ExhibitionEventKind.OvertimeStarted);
    }

    [Fact]
    public void OpeningOvertimeFieldGoalAllowsAnAnsweringPossession()
    {
        ExhibitionConfig config = Config() with { OvertimeEnabled = true };
        using var match = new ExhibitionMatch(config, [RulesFixture.Offense], [RulesFixture.Defense],
            progression: new ShortPeriod(), specialTeams: new OvertimeKicks(), coach: new OvertimeCoach());
        AdvanceUntil(match, static snapshot => snapshot.GameClock.IsOvertime &&
            snapshot.LastRuling?.ScoringKind == ScoringKind.FieldGoal);
        TeamSide scorer = match.Snapshot.LastRuling!.ScoringTeam!.Value;
        Assert.Equal(ExhibitionPhase.BetweenPlays, match.Snapshot.Phase);
        AdvanceUntil(match, static snapshot => snapshot.GameClock.IsOvertime &&
            snapshot.Phase == ExhibitionPhase.PreSnap && !snapshot.DownDistance.IsKickoff);
        Assert.Equal(ScrimmageSpots.Other(scorer), match.Snapshot.Possession);
        AdvanceUntil(match, static snapshot => snapshot.Phase == ExhibitionPhase.Final);
        Assert.Equal(scorer, match.Snapshot.Winner);
        Assert.Single(match.Events, fact => fact.Kind == ExhibitionEventKind.FieldGoalMissed);
    }

    private static ExhibitionConfig Config() =>
        new("home", "away", ControlMode.Ai, ControlMode.Ai, RulesetCatalog.Pro2025, Seed: 88,
            QuarterLengthSeconds: 120, OvertimeEnabled: false);

    private static ExhibitionCommand Command(ExhibitionSnapshot snapshot, TeamSide side, long sequence,
        ExhibitionCommandKind kind) =>
        new(1, snapshot.MatchId, sequence, new SimulationTick(snapshot.GameTick.Value + 1), side, kind);

    private static void AdvanceUntil(ExhibitionMatch match, Func<ExhibitionSnapshot, bool> ready)
    {
        for (int i = 0; i < 10000 && !ready(match.Snapshot); i++)
        {
            match.AdvanceOneTick();
        }

        Assert.True(ready(match.Snapshot), $"Unexpected phase {match.Snapshot.Phase} in quarter {match.Snapshot.GameClock.Quarter}.");
    }

    private sealed class Recorder : IExhibitionStatsRecorder
    {
        public int Plays { get; private set; }
        public bool SawCommittedScrimmage { get; private set; }

        public void Record(ExhibitionCommit commit)
        {
            if (commit.Play is { } play)
            {
                Plays++;
                SawCommittedScrimmage |= !play.StartingSituation.IsKickoff &&
                    !play.History.IsEmpty && !play.SimulationEvents.IsEmpty;
            }
        }
    }

    private sealed class ShortKick : ISpecialTeamsResolver
    {
        public bool Called { get; private set; }

        public KickOutcomeSnapshot Resolve(KickResolutionContext context)
        {
            Called = true;
            Assert.Equal(KickKind.Kickoff, context.Intent.Kind);
            Assert.Equal(context.KickingTeam, context.Snapshot.KickingTeam);
            return new KickOutcomeSnapshot(KickKind.Kickoff, 20, 0.6f, 5, 1.5f, Vector3.Zero, null, null,
                KickResultKind.ShortOfLandingZone, 0, ScrimmageSpots.WorldX(25, -context.KickingAttackSign));
        }
    }

    private sealed class Coach : ISituationalAiCoach
    {
        public int Calls { get; private set; }

        public string SelectPlay(ExhibitionSnapshot snapshot, TeamSide team, bool isOffense,
            System.Collections.Immutable.ImmutableArray<string> choices, ulong seed)
        {
            Calls++;
            Assert.Equal(ExhibitionPhase.PlaySelection, snapshot.Phase);
            Assert.Equal(isOffense, team == snapshot.Possession);
            return Assert.Single(choices);
        }
    }

    private sealed class FirstSnapOffside : ISituationalAiCoach
    {
        public string SelectPlay(ExhibitionSnapshot snapshot, TeamSide team, bool isOffense,
            System.Collections.Immutable.ImmutableArray<string> choices, ulong seed) =>
            isOffense ? choices[0] : snapshot.PlayNumber == 1 ? "cover3-offside" : RulesFixture.Defense.Id;
    }

    private sealed class OvertimeCoach : ISituationalAiCoach
    {
        public string SelectPlay(ExhibitionSnapshot snapshot, TeamSide team, bool isOffense,
            System.Collections.Immutable.ImmutableArray<string> choices, ulong seed) => choices[0];

        public KickIntent? SelectKick(ExhibitionSnapshot snapshot, TeamSide team, ulong seed) =>
            snapshot.GameClock.IsOvertime && !snapshot.DownDistance.IsKickoff
                ? new KickIntent(KickKind.FieldGoal, 1, 0, 0.6f) : null;
    }

    private sealed class OvertimeKicks : ISpecialTeamsResolver
    {
        public KickOutcomeSnapshot Resolve(KickResolutionContext context)
        {
            KickKind kind = context.Intent.Kind;
            KickResultKind result = kind == KickKind.Kickoff ? KickResultKind.Touchback35 :
                context.Snapshot.Score.HomeScore == context.Snapshot.Score.AwayScore
                    ? KickResultKind.Good : KickResultKind.MissedWideLeft;
            return new KickOutcomeSnapshot(kind, 30, 0.6f, 8, 2f, Vector3.Zero, null, null,
                result, 0, ScrimmageSpots.WorldX(35, -context.KickingAttackSign));
        }
    }

    private sealed class ShortPeriod : IGameProgression
    {
        private readonly BaselineGameProgression _baseline = new();

        public GameClockState TickClock(GameClockState clock) =>
            clock.Running ? clock with { RemainingTicks = 0, Running = false } : clock;

        public DownDistanceState StartSeries(float yardsFromOwnGoal, int attackSign) =>
            _baseline.StartSeries(yardsFromOwnGoal, attackSign);

        public DownDistanceState NextDown(DownDistanceState previous, PlayRuling ruling) =>
            _baseline.NextDown(previous, ruling);
    }
}
