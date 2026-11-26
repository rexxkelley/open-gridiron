// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Cli;

internal sealed record BenchmarkMeasurement(
    int PlayerCount,
    int Ticks,
    int WarmupTicks,
    RecordingSeeds Seeds,
    double WallMilliseconds,
    double TicksPerSecond,
    double P50Microseconds,
    double P95Microseconds,
    double P99Microseconds,
    long AllocatedBytes,
    double BytesPerTick,
    long FinalTick,
    string FinalHash);

internal static class DrillBenchmark
{
    internal static BenchmarkMeasurement Run(
        int playerCount,
        int ticks,
        int warmupTicks,
        ulong outcomesSeed,
        ulong intelligenceSeed,
        ulong worldSeed)
    {
        var metadata = new ReplayMetadata(
            ContractVersion.Current,
            new MatchId(17),
            SimulationConfiguration.Default,
            ScenarioLoader.DrillContentSha256,
            MatchRunner.RulesId,
            MatchRunner.BackendId,
            CliIdentity.DefaultBuildId,
            CliIdentity.DefaultEnvironmentId,
            MatchRunner.RandomAlgorithmId,
            new DeterministicSeeds(outcomesSeed, intelligenceSeed, worldSeed));

        using var runner = MatchRunner.CreateDrill(metadata, playerCount);
        for (int i = 0; i < warmupTicks; i++)
        {
            ApplyRollingInput(runner, playerCount);
            runner.AdvanceOneTick();
        }

        var samples = new long[ticks];
        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        long wallStart = Stopwatch.GetTimestamp();
        for (int i = 0; i < ticks; i++)
        {
            long start = Stopwatch.GetTimestamp();
            ApplyRollingInput(runner, playerCount);
            runner.AdvanceOneTick();
            samples[i] = Stopwatch.GetTimestamp() - start;
        }

        TimeSpan wall = Stopwatch.GetElapsedTime(wallStart);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        Array.Sort(samples);
        double ticksPerSecond = wall.TotalSeconds <= 0 ? 0 : ticks / wall.TotalSeconds;

        return new BenchmarkMeasurement(
            playerCount,
            ticks,
            warmupTicks,
            new RecordingSeeds
            {
                Outcomes = outcomesSeed,
                Intelligence = intelligenceSeed,
                WorldGeneration = worldSeed
            },
            wall.TotalMilliseconds,
            ticksPerSecond,
            Percentile(samples, 0.50),
            Percentile(samples, 0.95),
            Percentile(samples, 0.99),
            allocated,
            ticks == 0 ? 0 : allocated / (double)ticks,
            runner.Snapshot.Tick.Value,
            runner.ComputeStateHash());
    }

    private static void ApplyRollingInput(MatchRunner runner, int playerCount)
    {
        long nextTick = runner.Snapshot.Tick.Value + 1;
        int player = (int)((nextTick - 1) % playerCount) + 1;
        var controller = new ControllerId(player);
        var command = new CommandEnvelope(
            ContractVersion.Current,
            runner.Metadata.MatchId,
            controller,
            nextTick,
            new SimulationTick(nextTick),
            new PlayerId(player),
            new MoveIntent(1f, 0.5f, false));
        CommandReceipt receipt = runner.Submit(controller, command);
        if (!receipt.IsScheduled)
        {
            throw new CliUsageException($"Benchmark input was rejected at tick {nextTick}: {receipt.Rejection}.");
        }
    }

    private static double Percentile(long[] samples, double percentile) =>
        samples.Length == 0
            ? 0
            : samples[(int)Math.Ceiling(samples.Length * percentile) - 1] * (1_000_000.0 / Stopwatch.Frequency);

    internal static string FormatHuman(BenchmarkMeasurement measurement) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"BENCHMARK players={measurement.PlayerCount} ticks={measurement.Ticks} " +
            $"warmup={measurement.WarmupTicks} wallMs={measurement.WallMilliseconds:F2} " +
            $"ticksPerSec={measurement.TicksPerSecond:F0} p50us={measurement.P50Microseconds:F2} " +
            $"p95us={measurement.P95Microseconds:F2} p99us={measurement.P99Microseconds:F2} " +
            $"allocated={measurement.AllocatedBytes} finalHash={measurement.FinalHash}");
}
