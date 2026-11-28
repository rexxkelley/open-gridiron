// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Strategy;
using OpenGridiron.Simulation.Teams;
using Xunit;

namespace OpenGridiron.Tests.Strategy;

/// <summary>
/// Deterministic acceptance tests for Issue #48 (OGR-FILM-48):
/// late-trailing hurry-up/4th-down/timeout decisions, safe victory-formation kneels,
/// half-ending FG/spike logic, timeout conservation before 2MW, and reproducible decision traces.
/// </summary>
public sealed class LateGameAiDecisionTests
{
    private const int Hz = ExhibitionMatch.TickRateHz;

    [Fact]
    public void LateTrailingFixture_UsesHurryUpTimeoutConservationAndFourthDownAggression()
    {
        LateFixture f = LateFixture.Create("sunbelt-zephyrs", "ironworks-forge", recordTraces: true);

        // 1. Trailing by 5 with 1:45 left in Q4, 1st down, clock running, 2 timeouts:
        //    Conserves timeout and runs hurry-up!
        ExhibitionSnapshot trailTwoMin = f.Snapshot(
            quarter: 4, remainingSeconds: 105, down: 1, yardsToGain: 10f, ownYards: 38f,
            homeScore: 16, awayScore: 21, possession: TeamSide.Home, clockRunning: true,
            homeTimeouts: 2, awayTimeouts: 2, twoMinTriggered: true, phase: ExhibitionPhase.BetweenPlays);
        GameSituationAssessment a1 = f.Coach.EvaluateSituation(trailTwoMin, TeamSide.Home);
        Assert.False(f.Coach.ShouldCallTimeout(trailTwoMin, TeamSide.Home));
        Assert.True(f.Coach.ShouldUseHurryUp(trailTwoMin, TeamSide.Home));
        Assert.Equal("offense-conserve-timeout-for-hurry-up", a1.TimeoutReason);
        Assert.Equal("two-minute-drill-hurry-up", a1.TempoReason);

        // 2. Trailing by 3 with 3:05 left (185s), 4th-and-4 at own 42:
        //    With 0 timeouts -> Go for it! With 3 timeouts backed up on 4th-and-9 at own 22 -> Punt!
        ExhibitionSnapshot trailZeroTo = f.Snapshot(
            quarter: 4, remainingSeconds: 185, down: 4, yardsToGain: 4f, ownYards: 42f,
            homeScore: 17, awayScore: 20, possession: TeamSide.Home, clockRunning: false,
            homeTimeouts: 0, awayTimeouts: 2, phase: ExhibitionPhase.PreSnap);
        GameSituationAssessment aZeroTo = f.Coach.EvaluateSituation(trailZeroTo, TeamSide.Home);
        Assert.Equal(FourthDownDecision.Go, aZeroTo.FourthDownDecision);
        Assert.Equal("late-trailing-go-out-of-fg-range", aZeroTo.FourthDownReason);
        Assert.Null(f.Coach.SelectKick(trailZeroTo, TeamSide.Home, seed: 48));

        ExhibitionSnapshot trailThreeToDeep = f.Snapshot(
            quarter: 4, remainingSeconds: 185, down: 4, yardsToGain: 9f, ownYards: 22f,
            homeScore: 17, awayScore: 20, possession: TeamSide.Home, clockRunning: false,
            homeTimeouts: 3, awayTimeouts: 2, phase: ExhibitionPhase.PreSnap);
        GameSituationAssessment aThreeTo = f.Coach.EvaluateSituation(trailThreeToDeep, TeamSide.Home);
        Assert.Equal(FourthDownDecision.Punt, aThreeTo.FourthDownDecision);
        Assert.Equal("ev-punt", aThreeTo.FourthDownReason);
        Assert.Equal(KickKind.Punt, f.Coach.SelectKick(trailThreeToDeep, TeamSide.Home, seed: 48)!.Value.Kind);

        // 3. Defense trailing by 4 in Q4:
        //    At 2:15 (135s) before 2MW -> CONSERVE timeout (2MW is free stoppage!).
        ExhibitionSnapshot before2Mw = f.Snapshot(
            quarter: 4, remainingSeconds: 135, down: 2, yardsToGain: 6f, ownYards: 50f,
            homeScore: 24, awayScore: 20, possession: TeamSide.Home, clockRunning: true,
            homeTimeouts: 2, awayTimeouts: 2, twoMinTriggered: false, phase: ExhibitionPhase.BetweenPlays);
        Assert.False(f.Coach.ShouldCallTimeout(before2Mw, TeamSide.Away));
        Assert.Equal("conserve-before-two-minute-warning", f.Coach.EvaluateSituation(before2Mw, TeamSide.Away).TimeoutReason);

        //    At 1:40 (100s) after 2MW -> EXPEND defensive timeout in BetweenPlays!
        ExhibitionSnapshot after2Mw = before2Mw with
        {
            GameClock = before2Mw.GameClock with { RemainingTicks = 100 * Hz, TwoMinuteWarningTriggered = true }
        };
        Assert.True(f.Coach.ShouldCallTimeout(after2Mw, TeamSide.Away));
        Assert.Equal("defense-stop-clock-late-trailing", f.Coach.EvaluateSituation(after2Mw, TeamSide.Away).TimeoutReason);

        // 4. Verify decision traces were recorded cleanly with non-empty reasons.
        Assert.NotEmpty(f.Coach.DecisionTraces);
        Assert.All(f.Coach.DecisionTraces, static trace =>
        {
            Assert.False(string.IsNullOrWhiteSpace(trace.Category));
            Assert.False(string.IsNullOrWhiteSpace(trace.Decision));
            Assert.False(string.IsNullOrWhiteSpace(trace.Reason));
        });
    }

    [Fact]
    public void LateLeadingVictoryKneelFixture_KneelsSafelyAndProtectsAgainstStoppagesAndSafeties()
    {
        LateFixture f = LateFixture.Create("ironworks-forge", "cascadia-timber", recordTraces: true);

        // 1. Leading by 4, 0:35 left in Q4, 1st down, opponent has 0 timeouts, clock STOPPED (after opponent's last TO):
        //    MUST kneel safely instead of risking a fumble!
        ExhibitionSnapshot stoppedKneel = f.Snapshot(
            quarter: 4, remainingSeconds: 35, down: 1, yardsToGain: 10f, ownYards: 48f,
            homeScore: 24, awayScore: 20, possession: TeamSide.Home, clockRunning: false,
            homeTimeouts: 1, awayTimeouts: 0, twoMinTriggered: true, phase: ExhibitionPhase.PlaySelection);
        GameSituationAssessment aKneel = f.Coach.EvaluateSituation(stoppedKneel, TeamSide.Home);
        Assert.True(aKneel.ShouldKneel);
        Assert.Equal(SituationalMode.VictoryKneel, aKneel.Mode);
        Assert.Equal("victory-kneel-clinch", aKneel.ClockPlayReason);
        Assert.False(aKneel.ShouldUseHurryUp);
        Assert.Equal("qb-kneel", f.Coach.SelectPlay(stoppedKneel, TeamSide.Home, true, f.OffenseIds, seed: 12));

        // 2. Opponent still has 1 timeout on 2nd down with 75s left -> cannot kneel out (only 1 burnable kneel = 38s < 75s).
        ExhibitionSnapshot oppCanStop = f.Snapshot(
            quarter: 4, remainingSeconds: 75, down: 2, yardsToGain: 8f, ownYards: 48f,
            homeScore: 24, awayScore: 20, possession: TeamSide.Home, clockRunning: false,
            homeTimeouts: 1, awayTimeouts: 1, twoMinTriggered: true, phase: ExhibitionPhase.PlaySelection);
        Assert.False(f.Coach.EvaluateSituation(oppCanStop, TeamSide.Home).ShouldKneel);

        // 3. Backed up at own 2-yard line -> NEVER kneel into own end zone for a safety!
        ExhibitionSnapshot ownTwo = stoppedKneel with
        {
            DownDistance = stoppedKneel.DownDistance with { LineOfScrimmageYardsFromOwnGoal = 2f }
        };
        Assert.False(f.Coach.EvaluateSituation(ownTwo, TeamSide.Home).ShouldKneel);

        // 4. Before un-triggered two-minute warning (2:05 left) -> do not kneel across free 2MW stoppage!
        ExhibitionSnapshot pre2Mw = f.Snapshot(
            quarter: 4, remainingSeconds: 125, down: 1, yardsToGain: 10f, ownYards: 48f,
            homeScore: 24, awayScore: 20, possession: TeamSide.Home, clockRunning: true,
            homeTimeouts: 1, awayTimeouts: 0, twoMinTriggered: false, phase: ExhibitionPhase.PlaySelection);
        Assert.False(f.Coach.EvaluateSituation(pre2Mw, TeamSide.Home).ShouldKneel);

        // 5. Leading by 3, 1:10 left, 4th-and-1 at opp 35, opponent 0 timeouts -> Go for it to ice the win!
        ExhibitionSnapshot sealWin = f.Snapshot(
            quarter: 4, remainingSeconds: 70, down: 4, yardsToGain: 1f, ownYards: 65f,
            homeScore: 23, awayScore: 20, possession: TeamSide.Home, clockRunning: false,
            homeTimeouts: 1, awayTimeouts: 0, twoMinTriggered: true, phase: ExhibitionPhase.PreSnap);
        GameSituationAssessment aSeal = f.Coach.EvaluateSituation(sealWin, TeamSide.Home);
        Assert.Equal(FourthDownDecision.Go, aSeal.FourthDownDecision);
        Assert.Equal("late-leading-seal-win-go", aSeal.FourthDownReason);
    }

    [Fact]
    public void HalfEndingFixture_SetsUpFieldGoalOrHurriesToSpikeWithZeroTimeouts()
    {
        LateFixture f = LateFixture.Create("cascadia-timber", "harbor-sentinels", recordTraces: true);

        // 1. Q2 0:12 left, LEADING 7-0, 3rd down at opp 24 (41yd FG), clock running, 1 timeout:
        //    Offense calls timeout to set up half-ending FG!
        ExhibitionSnapshot q2FgTimeout = f.Snapshot(
            quarter: 2, remainingSeconds: 12, down: 3, yardsToGain: 6f, ownYards: 76f,
            homeScore: 7, awayScore: 0, possession: TeamSide.Home, clockRunning: true,
            homeTimeouts: 1, awayTimeouts: 2, twoMinTriggered: true, phase: ExhibitionPhase.BetweenPlays);
        GameSituationAssessment aFgTo = f.Coach.EvaluateSituation(q2FgTimeout, TeamSide.Home);
        Assert.True(f.Coach.ShouldCallTimeout(q2FgTimeout, TeamSide.Home));
        Assert.Equal("offense-fg-setup", aFgTo.TimeoutReason);
        Assert.False(f.Coach.ShouldUseHurryUp(q2FgTimeout, TeamSide.Home));

        // 2. Q2 0:04 left, LEADING 7-0, 2nd down at opp 24 -> kicks half-ending FG even on 2nd down!
        ExhibitionSnapshot q2LastPlayFg = f.Snapshot(
            quarter: 2, remainingSeconds: 4, down: 2, yardsToGain: 8f, ownYards: 76f,
            homeScore: 7, awayScore: 0, possession: TeamSide.Home, clockRunning: false,
            homeTimeouts: 0, awayTimeouts: 2, twoMinTriggered: true, phase: ExhibitionPhase.PreSnap);
        KickIntent? fgKick = f.Coach.SelectKick(q2LastPlayFg, TeamSide.Home, seed: 99);
        Assert.NotNull(fgKick);
        Assert.Equal(KickKind.FieldGoal, fgKick.Value.Kind);

        // 3. Q2 0:18 left, 0 timeouts, 1st down at opp 30, clock running -> hurry-up AND qb-spike!
        ExhibitionSnapshot q2Spike = f.Snapshot(
            quarter: 2, remainingSeconds: 18, down: 1, yardsToGain: 10f, ownYards: 70f,
            homeScore: 10, awayScore: 10, possession: TeamSide.Home, clockRunning: true,
            homeTimeouts: 0, awayTimeouts: 1, twoMinTriggered: true, phase: ExhibitionPhase.BetweenPlays);
        GameSituationAssessment aSpike = f.Coach.EvaluateSituation(q2Spike, TeamSide.Home);
        Assert.True(aSpike.ShouldSpike);
        Assert.True(f.Coach.ShouldUseHurryUp(q2Spike, TeamSide.Home));
        Assert.Equal("clock-spike-hurry-up", aSpike.TempoReason);
        Assert.Equal("qb-spike", f.Coach.SelectPlay(q2Spike, TeamSide.Home, true, f.OffenseIds, seed: 101));
    }

    [Fact]
    public void SeededFullExhibition_ProducesCredibleTimeoutsHurryUpAndDeterministicDecisionTraces()
    {
        (ExhibitionSnapshot Final, ImmutableArray<SituationalDecisionTrace> Traces, int TimeoutsCalled, int HurryUps) RunSeed(ulong seed)
        {
            string contentBase = ExhibitionFactory.FindDefaultContentBaseDirectory();
            TeamCatalog catalog = TeamCatalog.LoadDirectory(Path.Combine(contentBase, "teams"));
            TeamDefinition home = catalog.Get("sunbelt-zephyrs");
            TeamDefinition away = catalog.Get("ironworks-forge");
            (ImmutableArray<PlayDefinition> offense, ImmutableArray<PlayDefinition> defense) =
                ExhibitionFactory.LoadScrimmagePlaybooks(Path.Combine(contentBase, "plays"));

            var offenseMap = offense.ToDictionary(static p => p.Id, StringComparer.Ordinal);
            var defenseMap = defense.ToDictionary(static p => p.Id, StringComparer.Ordinal);
            var coach = new SituationalCoach(
                home, away, offense, defense,
                new OpponentAdaptationTracker(offenseMap, defenseMap),
                recordDecisionTraces: true);

            var config = new ExhibitionConfig(
                home.Id, away.Id, ControlMode.Ai, ControlMode.Ai,
                RulesetCatalog.Pro2025, Seed: seed, QuarterLengthSeconds: 240, OvertimeEnabled: false)
            {
                AcceleratedClockFloorSeconds = 20
            };

            using ExhibitionSessionBundle bundle = ExhibitionFactory.Create(config, coach: coach, contentBaseDirectory: contentBase);
            for (int tick = 0; tick < 150_000 && bundle.Match.Snapshot.Phase != ExhibitionPhase.Final; tick++)
            {
                bundle.Match.AdvanceOneTick();
            }

            Assert.Equal(ExhibitionPhase.Final, bundle.Match.Snapshot.Phase);
            int timeouts = bundle.Match.Events.Count(static e => e.Kind == ExhibitionEventKind.TimeoutCalled);
            int hurryUps = bundle.Match.Events.Count(static e => e.Kind == ExhibitionEventKind.HurryUpStarted);
            return (bundle.Match.Snapshot, [.. coach.DecisionTraces], timeouts, hurryUps);
        }

        var runA = RunSeed(48001);
        var runB = RunSeed(48001);

        Assert.Equal(runA.Final.StateHash, runB.Final.StateHash);
        Assert.Equal(runA.Traces.AsEnumerable(), runB.Traces.AsEnumerable());
        Assert.NotEmpty(runA.Traces);

        // Across a small deterministic cohort of close-clock seeds, verify timeouts AND hurry-up actually trigger in real games!
        int totalTimeouts = runA.TimeoutsCalled;
        int totalHurryUps = runA.HurryUps;
        for (ulong seed = 48002; seed <= 48004 && (totalTimeouts == 0 || totalHurryUps == 0); seed++)
        {
            var r = RunSeed(seed);
            totalTimeouts += r.TimeoutsCalled;
            totalHurryUps += r.HurryUps;
        }

        Assert.True(totalTimeouts > 0, "Expected AI coaches to expend late-game timeouts in live ExhibitionMatch games.");
        Assert.True(totalHurryUps > 0, "Expected AI coaches to invoke hurry-up in live ExhibitionMatch games.");
    }

    [Fact]
    public void LiveExhibitionVictoryKneel_LeadingAiMilksClockAndClosesOutGameCleanly()
    {
        string contentBase = ExhibitionFactory.FindDefaultContentBaseDirectory();
        TeamCatalog catalog = TeamCatalog.LoadDirectory(Path.Combine(contentBase, "teams"));
        TeamDefinition home = catalog.Get("ironworks-forge");
        TeamDefinition away = catalog.Get("cascadia-timber");
        (ImmutableArray<PlayDefinition> offense, ImmutableArray<PlayDefinition> defense) =
            ExhibitionFactory.LoadScrimmagePlaybooks(Path.Combine(contentBase, "plays"));
        var offenseMap = offense.ToDictionary(static p => p.Id, StringComparer.Ordinal);
        var defenseMap = defense.ToDictionary(static p => p.Id, StringComparer.Ordinal);

        var coach = new SituationalCoach(
            home, away, offense, defense,
            new OpponentAdaptationTracker(offenseMap, defenseMap),
            recordDecisionTraces: true);

        // Configure a short 4-quarter match where the Q3 kickoff receiver scores a TD (7-0)
        // or the Q1 kickoff receiver scores a TD and holds possession into late Q4 with 0 opponent timeouts.
        RulesetDefinition rules = RulesetCatalog.Pro2025 with
        {
            Id = "test-kneel-finish",
            TimeoutsPerHalf = 0
        };
        var config = new ExhibitionConfig(
            home.Id, away.Id, ControlMode.Ai, ControlMode.Ai,
            rules, Seed: 4848, QuarterLengthSeconds: 180, OvertimeEnabled: false)
        {
            AcceleratedClockFloorSeconds = 20
        };

        using var match = new ExhibitionMatch(
            config,
            offense,
            defense,
            progression: new FastForwardToLateQ4Progression(),
            specialTeams: new InstantScoreSpecialTeams(),
            coach: coach,
            homeTeam: home,
            awayTeam: away);

        bool sawKneelCall = false;
        int kneelPlayTicksMilked = 0;
        var kneelPhases = new List<string>();
        for (int tick = 0; tick < 80_000 && match.Snapshot.Phase != ExhibitionPhase.Final; tick++)
        {
            ExhibitionCommit commit = match.AdvanceOneTick();
            if (commit.After.SelectedOffensePlayId == "qb-kneel")
            {
                sawKneelCall = true;
                if (commit.Before.Phase != commit.After.Phase)
                {
                    kneelPhases.Add($"{commit.After.Phase} down {commit.After.DownDistance.Down}, " +
                        $"clock {commit.After.GameClock.RemainingTicks}, running={commit.After.GameClock.Running}");
                }
                if (commit.After.Phase == ExhibitionPhase.PreSnap && commit.After.GameClock.Running)
                {
                    kneelPlayTicksMilked++;
                }
            }
        }

        Assert.Equal(ExhibitionPhase.Final, match.Snapshot.Phase);
        Assert.NotNull(match.Snapshot.Winner);
        Assert.True(sawKneelCall, "Expected leading AI offense to enter victory-formation qb-kneel in late Q4.");
        Assert.True(kneelPlayTicksMilked > 15 * Hz, $"Expected AI kneel to milk play clock down to ~2s; " +
            $"milked {kneelPlayTicksMilked} ticks. {string.Join(", ", kneelPhases)}");
        Assert.Contains(coach.DecisionTraces, static t =>
            t.Category == "PlayOffense" && t.Decision == "qb-kneel" && t.Reason == "victory-kneel-clinch");
    }

    private sealed class FastForwardToLateQ4Progression : IGameProgression
    {
        private readonly ExhibitionGameProgression _inner = new(RulesetCatalog.Pro2025);
        private bool _q4Trimmed;

        public GameClockState TickClock(GameClockState clock)
        {
            if (clock.Running && clock.Quarter < 4)
            {
                return clock with { RemainingTicks = 0, Running = false };
            }

            if (clock.Running && clock.Quarter == 4 && !_q4Trimmed)
            {
                _q4Trimmed = true;
                // Leave a legal third-down kneel even if the opening play stops the clock.
                return clock with { RemainingTicks = 42 * Hz, Running = true, TwoMinuteWarningTriggered = true };
            }

            return _inner.TickClock(clock);
        }

        public DownDistanceState StartSeries(float yardsFromOwnGoal, int attackSign) =>
            _inner.StartSeries(50f, attackSign);

        public DownDistanceState NextDown(DownDistanceState previous, PlayRuling ruling) =>
            _inner.NextDown(previous, ruling);
    }

    private sealed class InstantScoreSpecialTeams : ISpecialTeamsResolver
    {
        private int _kickoffs;

        public KickOutcomeSnapshot Resolve(KickResolutionContext context)
        {
            if (context.Intent.Kind == KickKind.Kickoff)
            {
                _kickoffs++;
                // Kickoff 1 (Q1): Team A returns TD + good XP (7-0) and kicks off Kickoff 2 to Team B.
                // Kickoff 3 (Q3 halftime): Team B returns TD + missed XP (7-6) and kicks off Kickoff 4 to Team A,
                // so Team A enters Q4 leading 7-6 on 1st down with opponent out of timeouts.
                if (_kickoffs is 1 or 3)
                {
                    float tdSpot = -context.KickingAttackSign * (float)(FieldDimensions.Reference.GoalLineXMeters + 1);
                    return new KickOutcomeSnapshot(KickKind.Kickoff, 30, 0.7f, 2f, 4f, Vector3.Zero, null, null,
                        KickResultKind.Returned, 100f, tdSpot);
                }

                return new KickOutcomeSnapshot(KickKind.Kickoff, 30, 0.7f, 2f, 4f, Vector3.Zero, null, null,
                    KickResultKind.Touchback35, 0, ScrimmageSpots.WorldX(35, -context.KickingAttackSign));
            }

            if (context.Intent.Kind == KickKind.ExtraPoint)
            {
                bool good = _kickoffs == 1;
                return new KickOutcomeSnapshot(KickKind.ExtraPoint, 30, 0.7f, 2f, 4f, Vector3.Zero, null, null,
                    good ? KickResultKind.Good : KickResultKind.MissedWideLeft, 0, 0);
            }

            if (context.Intent.Kind == KickKind.OnsideKick)
            {
                return new KickOutcomeSnapshot(KickKind.OnsideKick, 12, 0.25f, 1.2f, 1.5f, Vector3.Zero, null, null,
                    KickResultKind.OnsideRecoveredReceiving, 0, ScrimmageSpots.WorldX(50, -context.KickingAttackSign));
            }

            if (context.Intent.Kind == KickKind.FieldGoal)
            {
                return new KickOutcomeSnapshot(KickKind.FieldGoal, 30, 0.7f, 2f, 4f, Vector3.Zero, null, null,
                    KickResultKind.Good, 0, 0);
            }

            return new KickOutcomeSnapshot(context.Intent.Kind, 30, 0.7f, 2f, 4f, Vector3.Zero, null, null,
                KickResultKind.Downed, 0, ScrimmageSpots.WorldX(50, -context.KickingAttackSign));
        }
    }

    private sealed class LateFixture
    {
        public required TeamDefinition HomeTeam { get; init; }
        public required TeamDefinition AwayTeam { get; init; }
        public required ImmutableArray<string> OffenseIds { get; init; }
        public required ImmutableArray<string> DefenseIds { get; init; }
        public required SituationalCoach Coach { get; init; }
        public required ExhibitionConfig Config { get; init; }

        public static LateFixture Create(string homeId, string awayId, bool recordTraces)
        {
            string contentBase = ExhibitionFactory.FindDefaultContentBaseDirectory();
            TeamCatalog catalog = TeamCatalog.LoadDirectory(Path.Combine(contentBase, "teams"));
            TeamDefinition home = catalog.Get(homeId);
            TeamDefinition away = catalog.Get(awayId);
            (ImmutableArray<PlayDefinition> offense, ImmutableArray<PlayDefinition> defense) =
                ExhibitionFactory.LoadScrimmagePlaybooks(Path.Combine(contentBase, "plays"));
            var offenseMap = offense.ToDictionary(static p => p.Id, StringComparer.Ordinal);
            var defenseMap = defense.ToDictionary(static p => p.Id, StringComparer.Ordinal);
            var coach = new SituationalCoach(
                home, away, offense, defense,
                new OpponentAdaptationTracker(offenseMap, defenseMap),
                recordDecisionTraces: recordTraces);
            var config = new ExhibitionConfig(home.Id, away.Id, ControlMode.Ai, ControlMode.Ai, RulesetCatalog.Pro2025, Seed: 48);
            return new LateFixture
            {
                HomeTeam = home,
                AwayTeam = away,
                OffenseIds = [.. offenseMap.Keys.Order(StringComparer.Ordinal)],
                DefenseIds = [.. defenseMap.Keys.Order(StringComparer.Ordinal)],
                Coach = coach,
                Config = config
            };
        }

        public ExhibitionSnapshot Snapshot(
            int quarter,
            int remainingSeconds,
            int down,
            float yardsToGain,
            float ownYards,
            int homeScore,
            int awayScore,
            TeamSide possession,
            bool clockRunning,
            int homeTimeouts = 3,
            int awayTimeouts = 3,
            bool twoMinTriggered = false,
            ExhibitionPhase phase = ExhibitionPhase.PlaySelection)
        {
            int quarterLengthTicks = Config.Ruleset.QuarterLengthSeconds * Hz;
            return new ExhibitionSnapshot(
                new MatchId(1),
                new SimulationTick(100),
                phase,
                Config,
                possession,
                null,
                new ScoreState(homeScore, awayScore, [homeScore, 0, 0, 0], [awayScore, 0, 0, 0], homeTimeouts, awayTimeouts),
                new GameClockState(quarter, false, 0, remainingSeconds * Hz, clockRunning, twoMinTriggered, quarterLengthTicks),
                new PlayClockState(40 * Hz, true, 40),
                new DownDistanceState(down, yardsToGain, ownYards, MathF.Min(100f, ownYards + yardsToGain),
                    ownYards + yardsToGain >= 100f, 1, false, false),
                null, null, null, [], null, 12, 3, null, false, string.Empty);
        }
    }
}
