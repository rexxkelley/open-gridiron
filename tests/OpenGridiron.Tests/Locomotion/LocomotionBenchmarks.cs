// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using Xunit;
using Xunit.Abstractions;

namespace OpenGridiron.Tests.Locomotion;

/// <summary>Advisory Release benchmark for one and 22 moving players, stops, turns, extended runs and snapshots.</summary>
public sealed class LocomotionBenchmarks(ITestOutputHelper output)
{
    private const int WarmupOperations = 500;
    private const int FastSamples = 5_000;
    private const int RosterSamples = 2_000;
    private const int ExtendedTicks = 20_000;

    [Fact]
    public void RecordLocomotionBaseline()
    {
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Runtime {Environment.Version}; architecture {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}; " +
            $"stopwatch frequency {Stopwatch.Frequency} Hz."));
        output.WriteLine("Scenario | Ops | Wall ms | p50 us | p95 us | p99 us | Allocated bytes | Bytes/op");

        SimulationConfiguration configuration = LocomotionScenario.Configuration(20f);
        PlayerPhysicalProperties physical = LocomotionProfiles.WideReceiver;

        using MatchRunner single = LocomotionScenario.Runner(physical, configuration);
        Measure("1 moving, direction cycle", FastSamples, () =>
        {
            long tick = single.Snapshot.Tick.Value + 1;
            MoveIntent intent = CycleIntent(tick, 0);
            Submit(single, 1, tick, intent);
            single.AdvanceOneTick();
        });
        Assert.Equal(WarmupOperations + FastSamples, (int)single.GetDiagnostics().Tick.Value);

        using MatchRunner roster = LocomotionScenario.Roster(BuildRoster(), configuration);
        Measure("22 moving, direction cycle", RosterSamples, () =>
        {
            long tick = roster.Snapshot.Tick.Value + 1;
            for (int player = 1; player <= 22; player++)
            {
                Submit(roster, player, tick, CycleIntent(tick, player % 4));
            }

            roster.AdvanceOneTick();
        });
        Assert.Equal(WarmupOperations + RosterSamples, (int)roster.GetDiagnostics().Tick.Value);
        Assert.Equal(0L, roster.GetDiagnostics().StateValidationFailures);

        using MatchRunner stopStart = LocomotionScenario.Runner(physical, configuration);
        Measure("Stop/start, 30-tick phases", FastSamples, () =>
        {
            long tick = stopStart.Snapshot.Tick.Value + 1;
            bool moving = (tick / 30) % 2 == 0;
            float direction = ((tick / 120) % 2 == 0) ? 1f : -1f;
            Submit(stopStart, 1, tick, new MoveIntent(moving ? direction : 0f, 0f, true, false));
            stopStart.AdvanceOneTick();
        });

        using MatchRunner changes = LocomotionScenario.Runner(physical, configuration);
        Measure("Direction changes, 45-tick phases", FastSamples, () =>
        {
            long tick = changes.Snapshot.Tick.Value + 1;
            Submit(changes, 1, tick, CycleIntent(tick, 0));
            changes.AdvanceOneTick();
        });

        using MatchRunner extended = LocomotionScenario.Roster(BuildRoster(), configuration);
        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        long started = Stopwatch.GetTimestamp();
        for (int tick = 1; tick <= ExtendedTicks; tick++)
        {
            for (int player = 1; player <= 22; player++)
            {
                Submit(extended, player, tick, CycleIntent(tick, player % 4));
            }

            extended.AdvanceOneTick();
        }

        TimeSpan extendedWall = Stopwatch.GetElapsedTime(started);
        long extendedAllocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Extended 22 moving | {ExtendedTicks} ticks | {extendedWall.TotalMilliseconds:F2} ms | " +
            $"{ExtendedTicks / extendedWall.TotalSeconds:F0} ticks/s | {extendedAllocated} bytes | " +
            $"{extendedAllocated / (double)ExtendedTicks:F2} bytes/tick"));
        Assert.Equal(ExtendedTicks, (int)extended.GetDiagnostics().Tick.Value);
        Assert.Equal(22L * ExtendedTicks, extended.GetDiagnostics().AppliedCommands);
        Assert.Equal(0L, extended.GetDiagnostics().StateValidationFailures);
        foreach (PlayerSnapshot player in extended.Snapshot.Players)
        {
            LocomotionScenario.AssertFinitePlayer(player, physical.MaxSprintSpeedMetersPerSecond);
            LocomotionScenario.AssertInsidePracticeBounds(player, configuration);
        }

        MatchSnapshot state = extended.Snapshot;
        PlayerSnapshot[] poses = state.Players.ToArray();
        Measure("22-player snapshot construction", FastSamples,
            () => GC.KeepAlive(new MatchSnapshot(state.MatchId, state.Tick, poses)));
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
    }

    private static double Percentile(long[] samples, double percentile) =>
        samples[(int)Math.Ceiling(samples.Length * percentile) - 1] * (1_000_000.0 / Stopwatch.Frequency);

    private static MoveIntent CycleIntent(long tick, int offset)
    {
        int phase = (int)((tick / 45 + offset) % 4);
        return phase switch
        {
            0 => new MoveIntent(1f, 0f, false, false),
            1 => new MoveIntent(0f, 1f, false, false),
            2 => new MoveIntent(-1f, 0f, false, false),
            _ => new MoveIntent(0f, -1f, false, false)
        };
    }

    private static PlayerInitialization[] BuildRoster()
    {
        var roster = new PlayerInitialization[22];
        for (int i = 0; i < roster.Length; i++)
        {
            roster[i] = LocomotionScenario.Player(
                i + 1,
                LocomotionProfiles.WideReceiver,
                -20 + (i % 6) * 8,
                -16 + (i / 6) * 6);
        }

        return roster;
    }

    private static void Submit(MatchRunner runner, int player, long tick, MoveIntent intent)
    {
        CommandReceipt receipt = runner.Submit(
            new ControllerId(player),
            new CommandEnvelope(
                ContractVersion.Current,
                LocomotionScenario.Match,
                new ControllerId(player),
                tick,
                new SimulationTick(tick),
                new PlayerId(player),
                intent));
        if (!receipt.IsScheduled)
        {
            throw new InvalidOperationException($"Benchmark input was rejected: {receipt.Rejection}.");
        }
    }
}
