// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Strategy;
using OpenGridiron.Simulation.Teams;
using OpenGridiron.Tests.Rules;
using Xunit;

namespace OpenGridiron.Tests.Exhibition;

/// <summary>
/// Acceptance scenarios for Issue #31 (OGR-FILM-31): a credible victory formation whose quarterback gives
/// himself up promptly after the snap, with the ball spotted where his knee touches, and correct
/// down/clock/turnover behavior in a late winning drive, on fourth down and at the half boundary.
/// </summary>
public sealed class VictoryKneelTests
{
    private const int Hz = ExhibitionMatch.TickRateHz;

    [Fact]
    public void VictoryKneel_StopsPromptlyAndSpotsTheBallWhereTheQuarterbackGivesHimselfUp()
    {
        using var scenario = new LiveKneelScenario();
        scenario.EnterScrimmage();
        ExhibitionCommit snap = scenario.SnapKneel();
        MatchSnapshot atSnap = snap.After.ActivePlaySnapshot!;

        ExhibitionCommit whistle = scenario.ToWhistle();
        Assert.Equal(ExhibitionPhase.DeadBall, whistle.After.Phase);
        ExhibitionCommit rulingCommit = scenario.Match.AdvanceOneTick();
        ExhibitionPlayCommit play = Assert.IsType<ExhibitionPlayCommit>(rulingCommit.Play);
        PlayRuling ruling = play.Ruling;
        MatchSnapshot atRuling = play.History[^1];

        // The kneel is a dead-ball running play that ends once the snap is secured, not a 45-tick scramble.
        Assert.Equal(PlayOutcomeKind.Run, ruling.OutcomeKind);
        Assert.Equal(DeadBallReason.DownByContact, ruling.DeadBallReason);
        Assert.Contains("kneel", ruling.Summary, StringComparison.OrdinalIgnoreCase);
        long playTicks = atRuling.Tick.Value;
        Assert.InRange(playTicks, 15, 40);

        // The quarterback gives himself up where he took the snap instead of running into the line.
        Vector3 qbAtSnap = atSnap.Players[0].PositionMeters;
        Vector3 qbAtKneel = atRuling.Players[0].PositionMeters;
        Assert.True(Vector3.Distance(qbAtSnap, qbAtKneel) <= 0.5f,
            $"Quarterback moved {Vector3.Distance(qbAtSnap, qbAtKneel):F2} m during the kneel " +
            $"(snap {qbAtSnap}, kneel {qbAtKneel}).");
        Assert.True((qbAtKneel.X - qbAtSnap.X) * play.StartingSituation.AttackSign <= 0.5f,
            "The quarterback gained ground during a kneel.");

        // The deep recovery player holds instead of charging downfield.
        Vector3 recoveryAtSnap = atSnap.Players[3].PositionMeters;
        Vector3 recoveryAtKneel = atRuling.Players[3].PositionMeters;
        Assert.True(Vector3.Distance(recoveryAtSnap, recoveryAtKneel) <= 1.5f,
            $"The deep recovery player moved {Vector3.Distance(recoveryAtSnap, recoveryAtKneel):F2} m.");

        // The ball is spotted where the knee touched, a legal one-yard loss behind the snap spot.
        Assert.True(MathF.Abs(ruling.SpotMeters.X - qbAtKneel.X) <= 0.1f,
            $"Ball spotted at X={ruling.SpotMeters.X:F2} but the quarterback kneeled at X={qbAtKneel.X:F2}.");
        Assert.InRange(ruling.YardsGained, -1.5f, -0.5f);

        // Credible protection: the interior line sets and engages rather than the quarterback meeting a free rusher.
        Assert.NotNull(atRuling.Contact);
        Assert.NotEmpty(atRuling.Contact!.Engagements);
        Assert.Contains(atRuling.Contact.Engagements,
            static engagement => engagement.Blocker.Value is >= 7 and <= 11);
        Assert.DoesNotContain(atRuling.Contact.Engagements, static engagement =>
            engagement.Blocker == new PlayerId(1) || engagement.Defender == new PlayerId(1));

        // A normal kneel keeps the clock running into the next play.
        Assert.False(ruling.ClockStops);
        Assert.False(ruling.ClockRestartsOnSnap);
        Assert.True(rulingCommit.After.DownDistance.Down == play.StartingSituation.Down + 1,
            $"next down {rulingCommit.After.DownDistance.Down}, starting down {play.StartingSituation.Down}");
    }

    [Fact]
    public void VictoryKneel_OnFourthDownTurnsOverOnDownsWithLegalSpotting()
    {
        using var scenario = new LiveKneelScenario(control: ControlMode.Human);
        scenario.EnterScrimmage();

        // The pre-target quarters can leave the series mid-progress; kneel through to fourth down.
        int down = scenario.Match.Snapshot.DownDistance.Down;
        while (down < 4)
        {
            KneelOutcome outcome = scenario.PlayKneel();
            Assert.Equal(down, outcome.StartingDown);
            Assert.Equal(down + 1, outcome.NextDown);
            Assert.Equal(scenario.Match.Snapshot.Possession, outcome.NextPossession);
            down++;
        }

        TeamSide offense = scenario.Match.Snapshot.Possession;
        KneelOutcome fourth = scenario.PlayKneel();
        Assert.Equal(4, fourth.StartingDown);
        Assert.Equal(PlayOutcomeKind.TurnoverOnDowns, fourth.Ruling.OutcomeKind);
        Assert.True(fourth.Ruling.PossessionChanged);
        Assert.Equal(ScrimmageSpots.Other(offense), fourth.Ruling.NextPossessionTeam);
        Assert.Equal(1, fourth.NextDown);
        Assert.Equal(ScrimmageSpots.Other(offense), scenario.Match.Snapshot.Possession);
        Assert.Equal(25, fourth.NextPlayClockResetSeconds);
        Assert.True(fourth.Ruling.ClockStops);
        Assert.Equal(fourth.Ruling.SpotMeters.X, scenario.Match.Snapshot.LastRuling!.SpotMeters.X);
        Assert.False(scenario.Match.Snapshot.DownDistance.IsKickoff);
    }

    [Fact]
    public void VictoryKneel_AtTheHalfBoundaryEndsThePeriodAfterTheWhistle()
    {
        using var scenario = new LiveKneelScenario(control: ControlMode.Human, quarter: 2, clockTicks: 12);
        scenario.EnterScrimmage();

        ExhibitionCommit snap = scenario.SnapKneel();
        Assert.Equal(ExhibitionPhase.LivePlay, snap.After.Phase);
        Assert.Equal(12, snap.After.GameClock.RemainingTicks);

        // The kneel resolves before the half may expire on its own; no play action after the whistle.
        KneelOutcome outcome = scenario.PlayKneel(snap, advanceToSelection: false);
        Assert.Equal(ExhibitionPhase.BetweenPlays, outcome.RulingCommit.After.Phase);
        Assert.Equal(0, outcome.RulingCommit.After.GameClock.RemainingTicks);
        Assert.False(outcome.RulingCommit.After.GameClock.Running);

        ExhibitionCommit end = scenario.Match.AdvanceOneTick();
        Assert.Equal(ExhibitionPhase.Halftime, end.After.Phase);
        Assert.Equal(ExhibitionPhase.Halftime, scenario.Match.Snapshot.Phase);
        Assert.Equal(0, scenario.Match.Snapshot.GameClock.RemainingTicks);
        Assert.Contains(scenario.Match.Events, static fact => fact.Kind == ExhibitionEventKind.Halftime);
        Assert.Single(scenario.Match.Events, static fact => fact.Kind == ExhibitionEventKind.Halftime);
    }

    [Fact]
    public void LateWinningDrive_WithoutOpponentTimeouts_KneelsOutTheGame()
    {
        LiveLateGame game = LiveLateGame.Run(opponentTimeouts: 0);
        Assert.Equal(ExhibitionPhase.Final, game.Final.Phase);
        Assert.Equal(game.Leader, game.Final.Winner);
        Assert.Equal(0, game.OpponentTimeoutsAtQ4);
        Assert.True(game.KneelPlays > 0, "Expected the leading AI to kneel out the game.");
        Assert.All(game.KneelOutcomes, static outcome =>
        {
            Assert.Equal(PlayOutcomeKind.Run, outcome.Ruling.OutcomeKind);
            Assert.InRange(outcome.Ruling.YardsGained, -1.5f, -0.5f);
        });
        Assert.Contains(game.KneelOutcomes, static outcome => outcome.SnapPlayClockTicks <= 5 * Hz);
        Assert.Equal(0, game.Final.GameClock.RemainingTicks);
    }

    [Fact]
    public void LateWinningDrive_WithOpponentTimeouts_ConsumesThemAndOnlyKneelsWhenTheClockIsClinched()
    {
        LiveLateGame game = LiveLateGame.Run(opponentTimeouts: 2);
        Assert.Equal(ExhibitionPhase.Final, game.Final.Phase);
        Assert.Equal(game.Leader, game.Final.Winner);

        // The opponent holds real timeouts and spends them to stop the clock on the winning drive.
        Assert.Equal(2, game.OpponentTimeoutsAtQ4);
        Assert.Equal(2, game.OpponentTimeoutsUsed);

        // Every kneel call must still run the opponent out of time; the AI may not hand the ball back cheaply.
        Assert.NotEmpty(game.KneelCalls);
        Assert.All(game.KneelCalls, static call =>
        {
            int availableKneels = 4 - call.Down;
            int burnable = availableKneels - call.OpponentTimeouts;
            Assert.True(burnable > 0,
                $"Kneeled on down {call.Down} with {call.OpponentTimeouts} opponent timeouts.");
            int safeTicks = burnable * call.PlayClockSeconds * Hz;
            Assert.True(call.RemainingTicks <= safeTicks,
                $"Kneeled with {call.RemainingTicks / (float)Hz:F0}s left, but only {burnable} burnable kneel(s) " +
                $"(safe {safeTicks / (float)Hz:F0}s).");
        });
    }

    [Fact]
    public void VictoryFormation_ContentKeepsTightProtectedPocketWithDeepRecoveryPlayer()
    {
        PlayDefinition kneel = LoadKneel();

        Assert.Equal(PlayKind.Run, kneel.Kind);
        Assert.False(kneel.Shotgun);
        Assert.Equal(5, kneel.Slots.Count(static slot => AlignmentValidator.IsLineman(slot.Role)));
        Assert.Equal(2, kneel.Slots.Count(static slot => slot.Role == PositionRole.TightEnd));
        Assert.Equal(2, kneel.Slots.Count(static slot => slot.Role == PositionRole.Fullback));

        // Structural kneel marker shared with play classification: the quarterback carries from behind the line.
        PlayAssignment carry = Assert.Single(kneel.Assignments, static assignment =>
            assignment.Slot == 0 && assignment.Kind == AssignmentKind.Carry);
        Assert.True(carry.DepthMeters < 0f);

        // The deep recovery player lines up several yards behind the quarterback and holds in the backfield.
        PlaySlot quarterback = kneel.Slots.Single(static slot => slot.Slot == 0);
        PlaySlot recovery = kneel.Slots.Single(static slot => slot.Slot == 3);
        Assert.True(recovery.AlignmentMeters.X <= quarterback.AlignmentMeters.X - 4f);
        Assert.Equal(AssignmentKind.CheckRelease, kneel.Assignments.Single(static a => a.Slot == 3).Kind);

        // The interior and tight ends pass-set instead of firing out of the victory formation.
        foreach (int slot in new[] { 1, 2, 4, 5, 6, 7, 8, 9, 10 })
        {
            Assert.Equal(AssignmentKind.PassProtect, kneel.Assignments.Single(a => a.Slot == slot).Kind);
        }

        string path = Path.Combine(ContentPlaysDirectory(), "qb-kneel.offense.json");
        PlayDefinition reloaded = PlaybookLoader.LoadOffenseFile(path);
        Assert.Equal(PlaybookLoader.ComputeDigest(kneel), PlaybookLoader.ComputeDigest(reloaded));
        Assert.Equal(11, kneel.Slots.Select(static slot => slot.AlignmentMeters).Distinct().Count());
    }

    internal static string ContentPlaysDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "OpenGridiron.sln")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return Path.Combine(directory!.FullName, "content", "base", "plays");
    }

    internal static PlayDefinition LoadKneel() =>
        PlaybookLoader.LoadOffenseFile(Path.Combine(ContentPlaysDirectory(), "qb-kneel.offense.json"));

    /// <summary>One live kneel in a directly constructed exhibition, with AI or human offense control.</summary>
    private sealed class LiveKneelScenario : IDisposable
    {
        private readonly Mode _mode;
        private readonly ControlMode _control;
        private readonly int _targetQuarter;
        private long _sequence;

        internal LiveKneelScenario(ControlMode control = ControlMode.Ai, int quarter = 4, int secondsLeft = 40,
            int? clockTicks = null)
        {
            _mode = new Mode(quarter, clockTicks ?? secondsLeft * Hz);
            _control = control;
            _targetQuarter = quarter;
            var config = new ExhibitionConfig("home", "away", control, ControlMode.Ai,
                RulesetCatalog.Pro2025 with { Id = "test-victory-kneel" }, Seed: 31,
                QuarterLengthSeconds: 900, OvertimeEnabled: false);
            Match = new ExhibitionMatch(config, [LoadKneel()], [RulesFixture.Defense],
                progression: _mode, coach: new KneelCoach());
        }

        internal ExhibitionMatch Match { get; }

        internal void EnterScrimmage()
        {
            for (int tick = 0; tick < 60_000; tick++)
            {
                ExhibitionSnapshot snapshot = Match.Snapshot;
                bool scrimmageReady = snapshot.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap &&
                    !snapshot.DownDistance.IsKickoff && !snapshot.DownDistance.IsTryAttempt;
                if (scrimmageReady && snapshot.GameClock.Quarter >= _targetQuarter)
                {
                    return;
                }

                if (scrimmageReady && _control == ControlMode.Human &&
                    snapshot.Phase == ExhibitionPhase.PlaySelection)
                {
                    // Run one victory kneel to expire the shortened clock before the target quarter.
                    SnapKneel();
                    continue;
                }

                Match.AdvanceOneTick();
            }

            throw new InvalidOperationException(
                $"Did not reach the scrimmage; phase={Match.Snapshot.Phase} " +
                $"quarter={Match.Snapshot.GameClock.Quarter}.");
        }

        internal ExhibitionCommit SnapKneel()
        {
            if (Match.Snapshot.Phase == ExhibitionPhase.PlaySelection)
            {
                Submit(Match.Snapshot.Possession, ExhibitionCommandKind.SelectOffensePlay, "qb-kneel");
                Submit(ScrimmageSpots.Other(Match.Snapshot.Possession),
                    ExhibitionCommandKind.SelectDefensePlay, RulesFixture.Defense.Id);
            }

            Assert.Equal(ExhibitionPhase.PreSnap, Match.Snapshot.Phase);
            Assert.Equal("qb-kneel", Match.Snapshot.SelectedOffensePlayId);
            return Submit(Match.Snapshot.Possession, ExhibitionCommandKind.Snap);
        }

        internal ExhibitionCommit ToWhistle()
        {
            Assert.Equal(ExhibitionPhase.LivePlay, Match.Snapshot.Phase);
            for (int tick = 0; tick < 1_600; tick++)
            {
                ExhibitionCommit commit = Match.AdvanceOneTick();
                if (commit.After.Phase == ExhibitionPhase.DeadBall)
                {
                    return commit;
                }
            }

            throw new InvalidOperationException("Live kneel did not reach the whistle.");
        }

        /// <summary>Selects, snaps and rules one kneel from the current play-selection state.</summary>
        internal KneelOutcome PlayKneel(ExhibitionCommit? snapCommit = null, bool advanceToSelection = true)
        {
            ExhibitionCommit snap = snapCommit ?? SnapKneel();
            DownDistanceState starting = snap.After.DownDistance;
            ToWhistle();
            ExhibitionCommit ruling = Match.AdvanceOneTick();
            ExhibitionPlayCommit play = Assert.IsType<ExhibitionPlayCommit>(ruling.Play);

            if (advanceToSelection)
            {
                // Advance through administration so the next play-selection state is authoritative.
                for (int tick = 0; tick < 20_000 && Match.Snapshot.Phase != ExhibitionPhase.PlaySelection; tick++)
                {
                    Match.AdvanceOneTick();
                }
            }

            return new KneelOutcome(starting, play.Ruling, ruling, Match.Snapshot.DownDistance.Down,
                Match.Snapshot.Possession, Match.Snapshot.PlayClock.ResetSeconds,
                snap.After.PlayClock.RemainingTicks);
        }

        internal ExhibitionCommit Submit(TeamSide team, ExhibitionCommandKind kind, string? play = null)
        {
            ExhibitionSnapshot before = Match.Snapshot;
            var command = new ExhibitionCommand(ContractVersion.Current, before.MatchId, ++_sequence,
                new SimulationTick(before.GameTick.Value + 1), team, kind, play);
            Assert.True(Match.Submit(team, command), $"{kind} rejected in {before.Phase}.");
            return Match.AdvanceOneTick();
        }

        public void Dispose() => Match.Dispose();
    }

    internal sealed record KneelOutcome(
        DownDistanceState Starting, PlayRuling Ruling, ExhibitionCommit RulingCommit, int NextDown,
        TeamSide NextPossession, int NextPlayClockResetSeconds, int SnapPlayClockTicks)
    {
        internal int StartingDown => Starting.Down;
    }

    /// <summary>Common start for the victory-formation AI and human scenarios.</summary>
    private sealed class Mode : IGameProgression
    {
        private readonly BaselineGameProgression _inner = new();
        private readonly int _quarter;
        private readonly int _clockTicks;
        private bool _trimmed;

        internal Mode(int quarter, int clockTicks)
        {
            _quarter = quarter;
            _clockTicks = clockTicks;
        }

        public GameClockState TickClock(GameClockState clock)
        {
            if (clock.Running && clock.Quarter < _quarter)
            {
                return clock with { RemainingTicks = 0, Running = false };
            }

            if (clock.Running && clock.Quarter == _quarter && !_trimmed)
            {
                _trimmed = true;
                return clock with
                {
                    RemainingTicks = _clockTicks,
                    Running = true,
                    TwoMinuteWarningTriggered = true
                };
            }

            return _inner.TickClock(clock);
        }

        public DownDistanceState StartSeries(float yardsFromOwnGoal, int attackSign) =>
            _inner.StartSeries(yardsFromOwnGoal, attackSign);

        public DownDistanceState NextDown(DownDistanceState previous, PlayRuling ruling) =>
            _inner.NextDown(previous, ruling);
    }

    private sealed class KneelCoach : ISituationalAiCoach
    {
        public string SelectPlay(ExhibitionSnapshot snapshot, TeamSide team, bool isOffense,
            ImmutableArray<string> choices, ulong seed) => isOffense ? "qb-kneel" : RulesFixture.Defense.Id;
    }

    /// <summary>
    /// A deterministic late fourth quarter where a real <see cref="SituationalCoach"/> owns a winning drive.
    /// The opponent either has no timeouts or two timeouts, and spends them when it can.
    /// </summary>
    internal sealed class LiveLateGame
    {
        internal required ExhibitionSnapshot Final { get; init; }
        internal required TeamSide Leader { get; init; }
        internal required int OpponentTimeoutsAtQ4 { get; init; }
        internal required int OpponentTimeoutsUsed { get; init; }
        internal required int KneelPlays { get; init; }
        internal required ImmutableArray<KneelCall> KneelCalls { get; init; }
        internal required ImmutableArray<KneelOutcome> KneelOutcomes { get; init; }

        internal static LiveLateGame Run(int opponentTimeouts)
        {
            string contentBase = ExhibitionFactory.FindDefaultContentBaseDirectory();
            TeamCatalog catalog = TeamCatalog.LoadDirectory(Path.Combine(contentBase, "teams"));
            TeamDefinition home = catalog.Get("ironworks-forge");
            TeamDefinition away = catalog.Get("cascadia-timber");
            (ImmutableArray<PlayDefinition> offense, ImmutableArray<PlayDefinition> defense) =
                ExhibitionFactory.LoadScrimmagePlaybooks(Path.Combine(contentBase, "plays"));
            var offenseMap = offense.ToDictionary(static p => p.Id, StringComparer.Ordinal);
            var defenseMap = defense.ToDictionary(static p => p.Id, StringComparer.Ordinal);
            var coach = new SituationalCoach(home, away, offense, defense,
                new OpponentAdaptationTracker(offenseMap, defenseMap));

            RulesetDefinition rules = RulesetCatalog.Pro2025 with
            {
                Id = "test-victory-kneel-live",
                TimeoutsPerHalf = opponentTimeouts
            };
            var config = new ExhibitionConfig(home.Id, away.Id, ControlMode.Ai, ControlMode.Ai,
                rules, Seed: 4848, QuarterLengthSeconds: 180, OvertimeEnabled: false)
            {
                AcceleratedClockFloorSeconds = 20
            };

            using var match = new ExhibitionMatch(config, offense, defense,
                progression: new LateFourthQuarterProgression(), specialTeams: new InstantScoreSpecialTeams(),
                coach: coach, homeTeam: home, awayTeam: away);

            var calls = ImmutableArray.CreateBuilder<KneelCall>();
            var outcomes = ImmutableArray.CreateBuilder<KneelOutcome>();
            TeamSide? leader = null;
            int q4OpponentTimeouts = -1;
            int opponentTimeoutsUsed = 0;
            int snapPlayClock = -1;
            string? previousOffenseId = null;
            for (int tick = 0; tick < 120_000 && match.Snapshot.Phase != ExhibitionPhase.Final; tick++)
            {
                ExhibitionCommit commit = match.AdvanceOneTick();
                ExhibitionSnapshot after = commit.After;
                if (leader is null && after.GameClock.Quarter >= 4)
                {
                    leader = after.Score.HomeScore == after.Score.AwayScore
                        ? after.Possession
                        : after.Score.HomeScore > after.Score.AwayScore ? TeamSide.Home : TeamSide.Away;
                    q4OpponentTimeouts = OpponentTimeouts(after);
                }

                if (leader is { } leading)
                {
                    opponentTimeoutsUsed += commit.Events.Count(fact =>
                        fact.Kind == ExhibitionEventKind.TimeoutCalled && fact.Team == ScrimmageSpots.Other(leading));
                }

                if (after.SelectedOffensePlayId == "qb-kneel" && previousOffenseId != "qb-kneel")
                {
                    calls.Add(new KneelCall(after.DownDistance.Down, OpponentTimeouts(after),
                        after.GameClock.RemainingTicks, rules.StandardPlayClockSeconds));
                }

                previousOffenseId = after.SelectedOffensePlayId;

                if (commit.Before.Phase == ExhibitionPhase.PreSnap &&
                    after.Phase == ExhibitionPhase.LivePlay &&
                    after.SelectedOffensePlayId == "qb-kneel")
                {
                    snapPlayClock = commit.Before.PlayClock.RemainingTicks;
                }

                if (commit.Play is { Ruling.OutcomeKind: PlayOutcomeKind.Run } play &&
                    play.Ruling.Summary.Contains("kneel", StringComparison.OrdinalIgnoreCase))
                {
                    outcomes.Add(new KneelOutcome(play.StartingSituation, play.Ruling, commit,
                        commit.After.DownDistance.Down, commit.After.Possession,
                        commit.After.PlayClock.ResetSeconds, snapPlayClock));
                    previousOffenseId = null;
                    snapPlayClock = -1;
                }
            }

            Assert.NotNull(leader);
            return new LiveLateGame
            {
                Final = match.Snapshot,
                Leader = leader.Value,
                OpponentTimeoutsAtQ4 = q4OpponentTimeouts,
                OpponentTimeoutsUsed = opponentTimeoutsUsed,
                KneelPlays = outcomes.Count,
                KneelCalls = calls.ToImmutable(),
                KneelOutcomes = outcomes.ToImmutable()
            };
        }

        private static int OpponentTimeouts(ExhibitionSnapshot snapshot) =>
            snapshot.Possession == TeamSide.Home ? snapshot.Score.AwayTimeouts : snapshot.Score.HomeTimeouts;
    }

    internal sealed record KneelCall(int Down, int OpponentTimeouts, int RemainingTicks, int PlayClockSeconds);

    /// <summary>Fast-forwards to a 55-second fourth quarter so the leading AI must milk and kneel out the clock.</summary>
    private sealed class LateFourthQuarterProgression : IGameProgression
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
                return clock with { RemainingTicks = 55 * Hz, Running = true, TwoMinuteWarningTriggered = true };
            }

            return _inner.TickClock(clock);
        }

        public DownDistanceState StartSeries(float yardsFromOwnGoal, int attackSign) =>
            _inner.StartSeries(50f, attackSign);

        public DownDistanceState NextDown(DownDistanceState previous, PlayRuling ruling) =>
            _inner.NextDown(previous, ruling);
    }

    /// <summary>Kickoffs 1 and 3 are returned for a touchdown (only the first try is good), later kicks are touchbacks.</summary>
    private sealed class InstantScoreSpecialTeams : ISpecialTeamsResolver
    {
        private int _kickoffs;

        public KickOutcomeSnapshot Resolve(KickResolutionContext context)
        {
            if (context.Intent.Kind == KickKind.OnsideKick)
            {
                return new KickOutcomeSnapshot(KickKind.OnsideKick, 30, 0.7f, 2f, 4f, Vector3.Zero, null, null,
                    KickResultKind.OnsideRecoveredReceiving, 0,
                    ScrimmageSpots.WorldX(35, -context.KickingAttackSign));
            }

            if (context.Intent.Kind == KickKind.Kickoff)
            {
                _kickoffs++;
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
                return new KickOutcomeSnapshot(KickKind.ExtraPoint, 30, 0.7f, 2f, 4f, Vector3.Zero, null, null,
                    _kickoffs == 1 ? KickResultKind.Good : KickResultKind.MissedWideLeft, 0, 0);
            }

            if (context.Intent.Kind == KickKind.FieldGoal)
            {
                return new KickOutcomeSnapshot(KickKind.FieldGoal, 30, 0.7f, 2f, 4f, Vector3.Zero, null, null,
                    KickResultKind.MissedWideLeft, 0, 0);
            }

            return new KickOutcomeSnapshot(KickKind.Punt, 30, 0.7f, 4f, 0f, Vector3.Zero, null, null,
                KickResultKind.Downed, 0, ScrimmageSpots.WorldX(35, context.KickingAttackSign));
        }
    }
}
