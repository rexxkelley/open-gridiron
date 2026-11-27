// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Rules;
using Xunit;
using Xunit.Abstractions;

namespace OpenGridiron.Tests.Exhibition;

/// <summary>Marks the heavy harness evidence as a sequential collection so timings and memory are meaningful.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ExhibitionHarnessGroup
{
    public const string Name = "ExhibitionHarness";
}

[Collection(ExhibitionHarnessGroup.Name)]
public sealed class ExhibitionPerformanceTests(ITestOutputHelper output)
{
    private const int MaximumTicks = 400_000;

    [Fact]
    public void FullRegulationGameMeasuresLiveTickPercentilesAndThroughput()
    {
        var config = new ExhibitionConfig("ironworks-forge", "cascadia-timber", ControlMode.Ai,
            ControlMode.Ai, RulesetCatalog.Pro2025, Seed: 9001, QuarterLengthSeconds: 900,
            OvertimeEnabled: true);
        using ExhibitionSessionBundle bundle = ExhibitionFactory.Create(config);
        var liveTicks = new List<double>(capacity: 60_000);
        long start = Stopwatch.GetTimestamp();
        int ticks = 0;
        for (; ticks < MaximumTicks && bundle.Match.Snapshot.Phase != ExhibitionPhase.Final; ticks++)
        {
            long tickStart = Stopwatch.GetTimestamp();
            ExhibitionCommit commit = bundle.Match.AdvanceOneTick();
            if (commit.Before.Phase == ExhibitionPhase.LivePlay)
            {
                liveTicks.Add(Stopwatch.GetElapsedTime(tickStart).TotalMilliseconds);
            }
        }

        TimeSpan wall = Stopwatch.GetElapsedTime(start);
        Assert.Equal(ExhibitionPhase.Final, bundle.Match.Snapshot.Phase);
        liveTicks.Sort();
        double p50 = Percentile(liveTicks, 0.50);
        double p95 = Percentile(liveTicks, 0.95);
        double p99 = Percentile(liveTicks, 0.99);
        double ticksPerSecond = ticks / wall.TotalSeconds;
        double gamesPerSecond = 1 / wall.TotalSeconds;
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"full_game: ticks={ticks} plays={bundle.Match.Snapshot.PlayNumber} wall_seconds={wall.TotalSeconds:F3} " +
            $"ticks_sec={ticksPerSecond:F0} games_sec={gamesPerSecond:F4} live_ticks={liveTicks.Count} " +
            $"p50_ms={p50:F3} p95_ms={p95:F3} p99_ms={p99:F3}"));
        Assert.True(liveTicks.Count > 1000);
        Assert.InRange(p50, 0.0, 20.0);
        Assert.InRange(p95, 0.0, 100.0);
        Assert.InRange(p99, 0.0, 250.0);
        Assert.True(ticksPerSecond > 500);
        Assert.True(gamesPerSecond > 0.005);
    }

    [Fact]
    public void ConsecutiveFullGamesKeepManagedMemoryBounded()
    {
        ResetMemory();
        long baseline = GC.GetTotalMemory(forceFullCollection: true);
        var samples = new List<long>();
        for (int game = 0; game < 3; game++)
        {
            var config = new ExhibitionConfig("cascadia-timber", "harbor-sentinels", ControlMode.Ai,
                ControlMode.Ai, RulesetCatalog.Pro2025, Seed: 9100UL + (ulong)game, QuarterLengthSeconds: 120,
                OvertimeEnabled: true);
            using (ExhibitionSessionBundle bundle = ExhibitionFactory.Create(config))
            {
                RunToFinal(bundle.Match);
                Assert.Equal(ExhibitionPhase.Final, bundle.Match.Snapshot.Phase);
                _ = bundle.Stats.BuildBoxScore();
            }

            ResetMemory();
            long after = GC.GetTotalMemory(forceFullCollection: true);
            samples.Add(after);
            output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"consecutive game={game} managed_bytes={after} delta={after - baseline}"));
        }

        long growth = samples.Max() - baseline;
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"consecutive growth_bytes={growth} baseline_bytes={baseline}"));
        Assert.InRange(growth, -64L * 1024 * 1024, 96L * 1024 * 1024);
    }

    [Fact]
    public void RematchesResetWithoutUnboundedMemoryGrowth()
    {
        var config = new ExhibitionConfig("sunbelt-zephyrs", "ironworks-forge", ControlMode.Ai,
            ControlMode.Ai, RulesetCatalog.Pro2025, Seed: 9200, QuarterLengthSeconds: 120,
            OvertimeEnabled: false);
        using ExhibitionSessionBundle bundle = ExhibitionFactory.Create(config);
        RunToFinal(bundle.Match);
        ResetMemory();
        long baseline = GC.GetTotalMemory(forceFullCollection: true);
        var samples = new List<long>();
        for (int rematch = 0; rematch < 2; rematch++)
        {
            ExhibitionSnapshot final = bundle.Match.Snapshot;
            Assert.True(bundle.Match.Submit(TeamSide.Home, new ExhibitionCommand(1, final.MatchId,
                1, new SimulationTick(final.GameTick.Value + 1), TeamSide.Home,
                ExhibitionCommandKind.Rematch)));
            Assert.Equal(ExhibitionPhase.Setup, bundle.Match.AdvanceOneTick().After.Phase);
            RunToFinal(bundle.Match);
            Assert.Equal(ExhibitionPhase.Final, bundle.Match.Snapshot.Phase);
            Assert.True(bundle.Stats.BuildBoxScore().Home.Plays + bundle.Stats.BuildBoxScore().Away.Plays > 0);
            ResetMemory();
            long after = GC.GetTotalMemory(forceFullCollection: true);
            samples.Add(after);
            output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"rematch={rematch} managed_bytes={after} delta={after - baseline} match={bundle.Match.Snapshot.MatchId.Value}"));
        }

        long growth = samples.Max() - baseline;
        Assert.InRange(growth, -64L * 1024 * 1024, 96L * 1024 * 1024);
        Assert.Equal(3, bundle.Match.Snapshot.MatchId.Value);
    }

    private static void RunToFinal(ExhibitionMatch match)
    {
        for (int tick = 0; tick < MaximumTicks && match.Snapshot.Phase != ExhibitionPhase.Final; tick++)
        {
            match.AdvanceOneTick();
        }
    }

    private static void ResetMemory()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    private static double Percentile(List<double> sorted, double percentile)
    {
        if (sorted.Count == 0)
        {
            return 0;
        }

        int index = (int)Math.Ceiling(percentile * (sorted.Count - 1));
        return sorted[Math.Clamp(index, 0, sorted.Count - 1)];
    }
}
