// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using Xunit;
using Xunit.Abstractions;

namespace OpenGridiron.Tests.PassingScenarios;

/// <summary>Advisory Release benchmark for the 22-player passing drill, full repetitions and snapshots.</summary>
public sealed class PassingBenchmarks(ITestOutputHelper output)
{
    private const int WarmupOperations = 200;
    private const int TickSamples = 2_000;
    private const int RepSamples = 100;
    private const int SnapshotSamples = 2_000;

    [Fact]
    public void RecordPassingBaseline()
    {
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Runtime {Environment.Version}; architecture " +
            $"{System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}; " +
            $"stopwatch frequency {Stopwatch.Frequency} Hz."));
        output.WriteLine("Scenario | Ops | Wall ms | p50 us | p95 us | p99 us | Allocated bytes | Bytes/op");

        PassingOptions roster = PassingScenario.Options(seed: 600, playerCount: 22);
        var pass = new BallIntent(BallActionKind.Pass, PassingScenario.SecondReceiver, PassStyle.Touch);

        using MatchRunner runner = PassingScenario.Create(roster);
        PassingScenario.AssertReady(runner.Snapshot);
        PassingScenario.Snap(runner);
        Measure("22 players, route and possession tick", TickSamples, () => runner.AdvanceOneTick());
        Assert.True(runner.Snapshot.Tick.Value >= WarmupOperations + TickSamples);
        Assert.Equal(PassingScenario.Quarterback, PassingScenario.Passing(runner).Ball.Owner);
        foreach (PlayerSnapshot player in runner.Snapshot.Players)
        {
            PassingScenario.AssertPlayerFinite(player);
        }

        MatchSnapshot state = runner.Snapshot;
        PlayerSnapshot[] players = state.Players.ToArray();
        Measure("22-player snapshot construction with ball", SnapshotSamples,
            () => GC.KeepAlive(new MatchSnapshot(state.MatchId, state.Tick, players, state.Passing)));

        PassingObservation? last = null;
        Measure("22-player full rep, snap-pass-resolve", RepSamples, () =>
        {
            last = PassingScenario.RunRep(
                roster, pass, holdTicks: 8, captureHashes: false, verify: false);
        });
        Assert.NotNull(last);
        Assert.NotEqual(PassOutcome.None, last!.Final.Passing!.Diagnostics.Outcome);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Last 22-player rep outcome {last.Final.Passing.Diagnostics.Outcome} at tick " +
            $"{last.Final.Tick.Value}."));

        PassingObservation? lastFive = null;
        Measure("5-player full rep, snap-pass-resolve", RepSamples, () =>
        {
            lastFive = PassingScenario.RunRep(
                PassingScenario.Options(seed: 601), pass, holdTicks: 8, captureHashes: false, verify: false);
        });
        Assert.NotNull(lastFive);
        Assert.NotEqual(PassOutcome.None, lastFive!.Final.Passing!.Diagnostics.Outcome);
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
            $"{name} | {sampleCount} | {wall.TotalMilliseconds:F2} | {Percentile(samples, 0.50):F2} | " +
            $"{Percentile(samples, 0.95):F2} | {Percentile(samples, 0.99):F2} | {allocated} | " +
            $"{allocated / (double)sampleCount:F2}"));
        Assert.True(allocated >= 0);
        Assert.True(wall >= TimeSpan.Zero);
    }

    private static double Percentile(long[] samples, double percentile) =>
        samples[(int)Math.Ceiling(samples.Length * percentile) - 1] * (1_000_000.0 / Stopwatch.Frequency);
}
