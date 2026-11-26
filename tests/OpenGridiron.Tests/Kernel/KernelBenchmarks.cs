// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using Xunit;
using Xunit.Abstractions;

namespace OpenGridiron.Tests.Kernel;

public sealed class KernelBenchmarks(ITestOutputHelper output)
{
    private const int WarmupOperations = 10_000;
    private const int SampleOperations = 20_000;
    private const int ExtendedOperations = 100_000;

    [Fact]
    public void RecordBaseline()
    {
        ReplayMetadata metadata = KernelFixture.Metadata();
        output.WriteLine("Scenario | Operations | Wall ms | p50 us | p95 us | p99 us | Allocated bytes | Bytes/op");
        foreach (int entityCount in new[] { 0, 1, 22 })
        {
            using MatchRunner idle = MatchRunner.CreateDrill(metadata, entityCount);
            Measure($"Idle ({entityCount} players)", SampleOperations, () => idle.AdvanceOneTick());
        }

        using MatchRunner continuous = MatchRunner.CreateDrill(metadata, 22);
        Measure("22 submissions plus tick", SampleOperations, () =>
        {
            long tick = continuous.Snapshot.Tick.Value + 1;
            for (int player = 1; player <= 22; player++)
            {
                Submit(continuous, player, tick, tick);
            }

            continuous.AdvanceOneTick();
        });

        MatchSnapshot state = continuous.Snapshot;
        PlayerSnapshot[] poses = state.Players.ToArray();
        Measure("22-player snapshot construction", SampleOperations,
            () => GC.KeepAlive(new MatchSnapshot(state.MatchId, state.Tick, poses)));

        using MatchRunner extended = MatchRunner.CreateDrill(metadata, 22);
        Measure("22-player headless, rolling lead-8 input", ExtendedOperations, () =>
        {
            long next = extended.Snapshot.Tick.Value + 1;
            Submit(extended, (int)((next - 1) % 22) + 1, next, next + CommandValidation.MaximumInputLeadTicks - 1);
            extended.AdvanceOneTick();
        });

        KernelDiagnostics diagnostics = extended.GetDiagnostics();
        Assert.Equal(WarmupOperations + ExtendedOperations, diagnostics.Tick.Value);
        Assert.Equal(CommandValidation.MaximumInputLeadTicks - 1, diagnostics.PendingCommands);
        Assert.Equal(22 * CommandValidation.MaximumInputLeadTicks, diagnostics.CommandBufferCapacity);
        Assert.Equal(diagnostics.Tick.Value - diagnostics.PendingCommands, diagnostics.AppliedCommands);
        Assert.Equal(0, diagnostics.StateValidationFailures);
        extended.AdvanceTicks(CommandValidation.MaximumInputLeadTicks);
        Assert.Equal(0, extended.GetDiagnostics().PendingCommands);
    }

    private void Measure(string name, int sampleCount, Action operation)
    {
        for (int i = 0; i < WarmupOperations; i++)
        {
            operation();
        }

        var samples = new long[sampleCount];
        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        long wallStart = Stopwatch.GetTimestamp();
        for (int i = 0; i < samples.Length; i++)
        {
            long start = Stopwatch.GetTimestamp();
            operation();
            samples[i] = Stopwatch.GetTimestamp() - start;
        }

        TimeSpan wall = Stopwatch.GetElapsedTime(wallStart);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        Array.Sort(samples);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{name} | {sampleCount} | {wall.TotalMilliseconds:F2} | {Percentile(samples, 0.50):F2} | {Percentile(samples, 0.95):F2} | {Percentile(samples, 0.99):F2} | {allocated} | {allocated / (double)sampleCount:F2}"));
    }

    private static double Percentile(long[] samples, double percentile) =>
        samples[(int)Math.Ceiling(samples.Length * percentile) - 1] * (1_000_000.0 / Stopwatch.Frequency);

    private static void Submit(MatchRunner runner, int player, long sequence, long tick)
    {
        var controller = new ControllerId(player);
        CommandReceipt receipt = runner.Submit(controller, KernelFixture.Move(player, sequence, tick, 1, 0.5f));
        if (!receipt.IsScheduled)
        {
            throw new InvalidOperationException($"Benchmark produced invalid input: {receipt.Rejection}.");
        }
    }
}
