// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Stats;
using Xunit;
using Xunit.Abstractions;

namespace OpenGridiron.Tests.Exhibition;

/// <summary>
/// Fixed regression and holdout seed cohorts. Seeds are frozen before the assertions are written; holdout
/// results are not used to tune the simulation. The cohort uses twenty-minute configured games to keep the
/// suite bounded while still exercising multiple possessions, scoring and special teams per game.
/// </summary>
[Collection(ExhibitionHarnessGroup.Name)]
public sealed class ExhibitionCalibrationTests(ITestOutputHelper output)
{
    private const int QuarterSeconds = 300;
    private const int RegressionGames = 16;
    private const int HoldoutGames = 8;
    private const ulong RegressionSeedStart = 710_000;
    private const ulong HoldoutSeedStart = 990_000;
    private const int MaximumGameTicks = 120_000;

    private static readonly string[] Teams =
    [
        "ironworks-forge",
        "cascadia-timber",
        "sunbelt-zephyrs",
        "harbor-sentinels"
    ];

    private static readonly (string Home, string Away)[] Rotation =
    [
        ("ironworks-forge", "cascadia-timber"),
        ("sunbelt-zephyrs", "harbor-sentinels"),
        ("ironworks-forge", "sunbelt-zephyrs"),
        ("cascadia-timber", "harbor-sentinels"),
        ("ironworks-forge", "harbor-sentinels"),
        ("cascadia-timber", "sunbelt-zephyrs"),
        ("cascadia-timber", "ironworks-forge"),
        ("harbor-sentinels", "sunbelt-zephyrs"),
        ("sunbelt-zephyrs", "ironworks-forge"),
        ("harbor-sentinels", "cascadia-timber"),
        ("harbor-sentinels", "ironworks-forge"),
        ("sunbelt-zephyrs", "cascadia-timber")
    ];

    private static readonly Lazy<Cohort> Regression =
        new(() => RunCohort(RegressionSeedStart, RegressionGames), LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<Cohort> Holdout =
        new(() => RunCohort(HoldoutSeedStart, HoldoutGames), LazyThreadSafetyMode.ExecutionAndPublication);

    [Fact]
    public void RegressionSeedsTerminateWithSoundInvariantsAndNonDegenerateProduction()
    {
        Cohort cohort = Regression.Value;
        Write(cohort, "regression");
        AssertCohort(cohort);
        Assert.Equal(RegressionGames, cohort.Games.Length);
        Assert.Equal(RegressionGames * 2, cohort.TeamGames);
    }

    [Fact]
    public void HoldoutSeedsRepeatTheLifecycleAndDistributionInvariants()
    {
        Cohort cohort = Holdout.Value;
        Write(cohort, "holdout");
        AssertCohort(cohort);
        Assert.Equal(HoldoutGames, cohort.Games.Length);
        Assert.Equal(HoldoutGames * 2, cohort.TeamGames);
    }

    private static void AssertCohort(Cohort cohort)
    {
        Assert.All(cohort.Games, static game =>
        {
            Assert.True(game.Completed, $"Game {game.Index} did not reach Final.");
            Assert.False(game.InvalidDown, $"Game {game.Index} observed an invalid down.");
            Assert.False(game.NegativeClock, $"Game {game.Index} observed a negative clock.");
            Assert.False(game.ScoreMismatch, $"Game {game.Index} score did not reconcile with its events.");
            Assert.False(game.YardMismatch, $"Game {game.Index} total yards did not equal passing plus rushing.");
            Assert.InRange(game.HomeStats.Penalties, 0, 30);
            Assert.InRange(game.AwayStats.Penalties, 0, 30);
            Assert.True(game.HomeStats.Plays + game.AwayStats.Plays > 20);
            Assert.True(game.HomeScore + game.AwayScore > 0);
        });

        Assert.True(cohort.TotalPassAttempts > 0);
        Assert.True(cohort.TotalPassCompletions > 0);
        Assert.True(cohort.TotalRushAttempts > 0);
        Assert.True(cohort.TotalRushingYards > 0);
        Assert.True(cohort.TotalNetPassingYards > 0);
        Assert.True(cohort.TotalHomePoints > 0);
        Assert.True(cohort.TotalAwayPoints > 0);
        Assert.True(cohort.TotalKickoffs >= cohort.Games.Length);
        Assert.InRange(cohort.CompletionRate, 0.10, 0.99);
        Assert.InRange(cohort.YardsPerRush, 0.1, 30.0);
        Assert.InRange(cohort.SackRate, 0.0, 0.60);
        Assert.InRange(cohort.TurnoversPerTeamGame, 0.0, 10.0);
        Assert.InRange(cohort.PenaltiesPerTeamGame, 0.0, 25.0);
        Assert.True(DistinctCount(cohort.TeamWins.Values) > 1,
            "All four teams finished the cohort with identical win counts; no identity differentiation.");
        Assert.True(DistinctCount(cohort.TeamDifferentials.Values.Select(
            static value => Math.Round(value, 2, MidpointRounding.AwayFromZero))) > 1,
            "All four teams finished with identical point differentials.");
        Assert.Equal(Teams.Length, cohort.TeamGamesByName.Values.Count(static value => value > 0));
    }

    private static int DistinctCount<T>(IEnumerable<T> values) => values.Distinct().Count();

    private void Write(Cohort cohort, string label)
    {
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{label}: games={cohort.Games.Length} completed={cohort.Completed} ticks={cohort.TotalTicks} " +
            $"ppg={cohort.PointsPerTeamGame:F2} points_home={cohort.TotalHomePoints} points_away={cohort.TotalAwayPoints} " +
            $"completion={cohort.CompletionRate * 100:F1}% yards_rush={cohort.YardsPerRush:F2} " +
            $"sack={cohort.SackRate * 100:F1}% ypp={(cohort.TotalRushingYards + cohort.TotalNetPassingYards) / Math.Max(1, cohort.TotalRushAttempts + cohort.TotalPassAttempts + (long)Math.Round(cohort.SackRate * cohort.TotalPassAttempts / Math.Max(1e-9, 1 - cohort.SackRate))):F2} turnovers={cohort.TurnoversPerTeamGame:F2} " +
            $"penalties={cohort.PenaltiesPerTeamGame:F2} plays={cohort.PlaysPerTeamGame:F1} " +
            $"kickoffs={cohort.TotalKickoffs} punts={cohort.TotalPunts}"));
        foreach (string team in Teams)
        {
            output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{label}: team={team} games={cohort.TeamGamesByName[team]} wins={cohort.TeamWins[team]} " +
                $"diff={cohort.TeamDifferentials[team]:F2}"));
        }
    }

    private static Cohort RunCohort(ulong seedStart, int games)
    {
        var results = new GameObservation[games];
        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Min(Environment.ProcessorCount, 8)
        };
        Parallel.For(0, games, options, index =>
        {
            (string home, string away) = Rotation[index % Rotation.Length];
            results[index] = RunGame(index, home, away, seedStart + (ulong)index);
        });

        long totalTicks = 0;
        int completed = 0;
        int totalPassAttempts = 0;
        int totalPassCompletions = 0;
        int totalRushAttempts = 0;
        float totalRushingYards = 0;
        float totalNetPassingYards = 0;
        int totalPointsHome = 0;
        int totalPointsAway = 0;
        int totalSacks = 0;
        int totalTurnovers = 0;
        int totalPenalties = 0;
        int totalPlays = 0;
        int totalKickoffs = 0;
        int totalPunts = 0;
        var teamWins = Teams.ToDictionary(static team => team, static _ => 0, StringComparer.Ordinal);
        var teamGames = Teams.ToDictionary(static team => team, static _ => 0, StringComparer.Ordinal);
        var teamDifferentials = Teams.ToDictionary(static team => team, static _ => 0.0, StringComparer.Ordinal);
        foreach (GameObservation game in results)
        {
            if (game.Completed)
            {
                completed++;
            }

            totalTicks += game.Ticks;
            totalPassAttempts += game.HomeStats.PassAttempts + game.AwayStats.PassAttempts;
            totalPassCompletions += game.HomeStats.PassCompletions + game.AwayStats.PassCompletions;
            totalRushAttempts += game.HomeStats.RushAttempts + game.AwayStats.RushAttempts;
            totalRushingYards += game.HomeStats.RushingYards + game.AwayStats.RushingYards;
            totalNetPassingYards += game.HomeStats.NetPassingYards + game.AwayStats.NetPassingYards;
            totalPointsHome += game.HomeScore;
            totalPointsAway += game.AwayScore;
            totalSacks += game.HomeStats.Sacks + game.AwayStats.Sacks;
            totalTurnovers += game.HomeStats.Turnovers + game.AwayStats.Turnovers;
            totalPenalties += game.HomeStats.Penalties + game.AwayStats.Penalties;
            totalPlays += game.HomeStats.Plays + game.AwayStats.Plays;
            totalKickoffs += game.HomeKickoffs + game.AwayKickoffs;
            totalPunts += game.HomeStats.Punts + game.AwayStats.Punts;
            teamGames[game.Home]++;
            teamGames[game.Away]++;
            teamDifferentials[game.Home] += game.HomeScore - game.AwayScore;
            teamDifferentials[game.Away] += game.AwayScore - game.HomeScore;
            if (game.HomeScore > game.AwayScore)
            {
                teamWins[game.Home]++;
            }
            else if (game.AwayScore > game.HomeScore)
            {
                teamWins[game.Away]++;
            }
        }

        int teamGamesCount = games * 2;
        return new Cohort
        {
            Games = results,
            Completed = completed,
            TotalTicks = totalTicks,
            TotalPassAttempts = totalPassAttempts,
            TotalPassCompletions = totalPassCompletions,
            TotalRushAttempts = totalRushAttempts,
            TotalRushingYards = totalRushingYards,
            TotalNetPassingYards = totalNetPassingYards,
            TotalHomePoints = totalPointsHome,
            TotalAwayPoints = totalPointsAway,
            TeamGames = teamGamesCount,
            TeamGamesByName = teamGames,
            TeamWins = teamWins,
            TeamDifferentials = teamDifferentials,
            CompletionRate = totalPassAttempts == 0 ? 0 : (double)totalPassCompletions / totalPassAttempts,
            YardsPerRush = totalRushAttempts == 0 ? 0 : totalRushingYards / totalRushAttempts,
            SackRate = totalPassAttempts + totalSacks == 0
                ? 0
                : (double)totalSacks / (totalPassAttempts + totalSacks),
            TurnoversPerTeamGame = teamGamesCount == 0 ? 0 : (double)totalTurnovers / teamGamesCount,
            PenaltiesPerTeamGame = teamGamesCount == 0 ? 0 : (double)totalPenalties / teamGamesCount,
            PlaysPerTeamGame = teamGamesCount == 0 ? 0 : (double)totalPlays / teamGamesCount,
            PointsPerTeamGame = teamGamesCount == 0 ? 0 : (double)(totalPointsHome + totalPointsAway) / teamGamesCount,
            TotalKickoffs = totalKickoffs,
            TotalPunts = totalPunts
        };
    }

    private static GameObservation RunGame(int index, string home, string away, ulong seed)
    {
        var config = new ExhibitionConfig(home, away, ControlMode.Ai, ControlMode.Ai,
            RulesetCatalog.Pro2025, seed, QuarterSeconds, OvertimeEnabled: true);
        using ExhibitionSessionBundle bundle = ExhibitionFactory.Create(config);
        bool invalidDown = false;
        bool negativeClock = false;
        bool completed = false;
        for (int tick = 0; tick < MaximumGameTicks; tick++)
        {
            ExhibitionCommit commit = bundle.Match.AdvanceOneTick();
            ExhibitionSnapshot after = commit.After;
            invalidDown |= after.DownDistance.Down is < 1 or > 4;
            negativeClock |= after.GameClock.RemainingTicks < 0;
            if (after.Phase == ExhibitionPhase.Final)
            {
                completed = true;
                break;
            }
        }

        ExhibitionSnapshot final = bundle.Match.Snapshot;
        ExhibitionBoxScore box = bundle.Stats.BuildBoxScore();
        int homeEventPoints = bundle.Match.Events
            .Where(fact => fact.Kind == ExhibitionEventKind.PlayRuled && fact.Ruling?.ScoringTeam == TeamSide.Home)
            .Sum(static fact => fact.Ruling!.PointsAwarded);
        int awayEventPoints = bundle.Match.Events
            .Where(fact => fact.Kind == ExhibitionEventKind.PlayRuled && fact.Ruling?.ScoringTeam == TeamSide.Away)
            .Sum(static fact => fact.Ruling!.PointsAwarded);
        bool scoreMismatch = homeEventPoints != box.Score.HomeScore || awayEventPoints != box.Score.AwayScore ||
            box.ScoringPlays.Sum(static play => play.Points) != box.Score.HomeScore + box.Score.AwayScore;
        bool yardMismatch = MathF.Abs(box.Home.TotalYards - (box.Home.NetPassingYards + box.Home.RushingYards)) > 0.01f ||
            MathF.Abs(box.Away.TotalYards - (box.Away.NetPassingYards + box.Away.RushingYards)) > 0.01f;
        TeamSpecialTeamsStats homeSpecial = bundle.Stats.GetSpecialTeams(TeamSide.Home);
        TeamSpecialTeamsStats awaySpecial = bundle.Stats.GetSpecialTeams(TeamSide.Away);
        return new GameObservation(
            index,
            home,
            away,
            seed,
            completed,
            final.Score.HomeScore,
            final.Score.AwayScore,
            (int)final.GameTick.Value,
            box.Home,
            box.Away,
            homeSpecial.Kickoffs,
            awaySpecial.Kickoffs,
            invalidDown,
            negativeClock,
            scoreMismatch,
            yardMismatch);
    }

    private sealed record GameObservation(
        int Index,
        string Home,
        string Away,
        ulong Seed,
        bool Completed,
        int HomeScore,
        int AwayScore,
        int Ticks,
        TeamGameStats HomeStats,
        TeamGameStats AwayStats,
        int HomeKickoffs,
        int AwayKickoffs,
        bool InvalidDown,
        bool NegativeClock,
        bool ScoreMismatch,
        bool YardMismatch);

    private sealed record Cohort
    {
        public required GameObservation[] Games { get; init; }
        public required int Completed { get; init; }
        public required long TotalTicks { get; init; }
        public required int TotalPassAttempts { get; init; }
        public required int TotalPassCompletions { get; init; }
        public required int TotalRushAttempts { get; init; }
        public required float TotalRushingYards { get; init; }
        public required float TotalNetPassingYards { get; init; }
        public required int TotalHomePoints { get; init; }
        public required int TotalAwayPoints { get; init; }
        public required int TeamGames { get; init; }
        public required Dictionary<string, int> TeamGamesByName { get; init; }
        public required Dictionary<string, int> TeamWins { get; init; }
        public required Dictionary<string, double> TeamDifferentials { get; init; }
        public required double CompletionRate { get; init; }
        public required double YardsPerRush { get; init; }
        public required double SackRate { get; init; }
        public required double TurnoversPerTeamGame { get; init; }
        public required double PenaltiesPerTeamGame { get; init; }
        public required double PlaysPerTeamGame { get; init; }
        public required double PointsPerTeamGame { get; init; }
        public required int TotalKickoffs { get; init; }
        public required int TotalPunts { get; init; }
    }
}
