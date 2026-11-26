// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Kernel;
using Xunit;
using Xunit.Abstractions;

namespace OpenGridiron.Tests.ContactScenarios;

/// <summary>
/// Advisory Release benchmark for the contact slice. The 22-player M1 locomotion baseline executes today; each
/// contact row is scaffolded and clearly marked <c>pending integrated runtime</c> until M3-10 wires the drill.
/// No test fails on elapsed time or allocator noise.
/// </summary>
public sealed class ContactBenchmarks(ITestOutputHelper output)
{
    private const int TickSamples = 1_000;
    private const int SnapshotSamples = 1_000;
    private const int RepSamples = ContactScenario.BenchmarkRepetitions;
    private const int ReplayTicks = 600;

    [Fact]
    public void RecordContactBaseline()
    {
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Runtime {Environment.Version}; architecture " +
            $"{System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}; " +
            $"stopwatch frequency {Stopwatch.Frequency} Hz."));
        output.WriteLine("Scenario | Ops | Wall ms | p50 us | p95 us | p99 us | Allocated bytes | Bytes/op");

        using MatchRunner locomotion = MatchRunner.CreateDrill(ContactScenario.Metadata(9_900), 22);
        Measure("22 moving players, locomotion baseline", TickSamples, () =>
        {
            long tick = locomotion.Snapshot.Tick.Value + 1;
            for (int player = 1; player <= 22; player++)
            {
                ContactScenario.SubmitMove(
                    locomotion,
                    new PlayerId(player),
                    ContactScenario.CycleIntent(tick, player % 4));
            }

            locomotion.AdvanceOneTick();
        });
        Assert.Equal(100 + TickSamples, (int)locomotion.GetDiagnostics().Tick.Value);
        Assert.Equal(0L, locomotion.GetDiagnostics().StateValidationFailures);

        MatchSnapshot state = locomotion.Snapshot;
        PlayerSnapshot[] poses = state.Players.ToArray();
        Measure("22-player snapshot construction", SnapshotSamples,
            () => GC.KeepAlive(new MatchSnapshot(state.MatchId, state.Tick, poses)), warmupOperations: 100);

        if (!ContactScenario.RuntimeAvailable)
        {
            output.WriteLine(string.Empty);
            output.WriteLine($"Contact rows: {ContactScenario.PendingRuntime}.");
            foreach (string scenario in ContactBenchmarkScenarios())
            {
                output.WriteLine($"{scenario} | {ContactScenario.PendingRuntime}");
            }

            return;
        }

        using (MatchRunner crowded = ContactDrillAdapter.Create(
            ContactScenario.Options(ContactDrillKind.CarrierContact, seed: 9_910, defenders: 21)))
        {
            Measure("22 players with collisions, contact tick", TickSamples,
                () => crowded.AdvanceOneTick());
            Assert.NotNull(crowded.Snapshot.Contact);
            Assert.True(crowded.Snapshot.Players.Count >= 2);
            foreach (PlayerSnapshot player in crowded.Snapshot.Players)
            {
                ContactScenario.AssertFinite(player.PositionMeters, "crowded contact position");
                ContactScenario.AssertFinite(player.VelocityMetersPerSecond, "crowded contact velocity");
            }
        }

        using (MatchRunner dense = ContactDrillAdapter.Create(
            ContactScenario.Options(ContactDrillKind.CarrierContact, seed: 9_911, defenders: 21,
                approachAngleDegrees: 35f, carrierStartSpeedFactor: 0.6f)))
        {
            Measure("dense contact, 22 players retry tick", TickSamples, () => dense.AdvanceOneTick());
        }

        using (MatchRunner engagements = ContactDrillAdapter.Create(
            ContactScenario.Options(ContactDrillKind.LineBattle, seed: 9_920, defenders: 3, blockers: 3)))
        {
            Measure("multiple simultaneous engagements, tick", TickSamples,
                () => engagements.AdvanceOneTick());
        }

        using (MatchRunner gang = ContactDrillAdapter.Create(
            ContactScenario.Options(ContactDrillKind.CarrierContact, seed: 9_930, defenders: 5)))
        {
            Measure("multi-player tackle pressure, tick", TickSamples, () => gang.AdvanceOneTick());
        }

        using (MatchRunner passing = ContactDrillAdapter.Create(
            ContactScenario.Options(ContactDrillKind.ContestedPassing, seed: 9_940, defenders: 3)))
        {
            Measure("active ball physics during contact, tick", TickSamples,
                () => passing.AdvanceOneTick());
        }

        using (MatchRunner contest = ContactDrillAdapter.Create(
            ContactScenario.Options(ContactDrillKind.ContestedPassing, seed: 9_950, defenders: 1)))
        {
            Measure("contested catch evaluation, tick", TickSamples, () => contest.AdvanceOneTick());
        }

        using (MatchRunner loose = ContactDrillAdapter.Create(
            ContactScenario.Options(
                ContactDrillKind.CarrierContact,
                seed: 9_960,
                defenders: 2,
                carrier: ContactProfiles.RunningBack with { BallSecurity = 0.3f, Grip = 0.3f })))
        {
            Measure("loose-ball recovery window, tick", TickSamples, () => loose.AdvanceOneTick());
        }

        ContactOptions extended = ContactScenario.Options(
            ContactDrillKind.CarrierContact, seed: 9_970, defenders: 4);
        ContactObservation? last = null;
        Measure("extended headless contact repetitions", RepSamples, () =>
        {
            last = ContactScenario.RunRep(extended, requireTerminal: true);
        }, warmupOperations: 2);
        Assert.NotNull(last);
        Assert.True(last!.Ended);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Last extended rep ended at tick {last.EndTick} after {last.Ticks} ticks."));
    }

    [Fact]
    public void ContactReplayVerification()
    {
        output.WriteLine("Contact replay verification: identical seed, identical hash and event sequence.");
        if (ContactScenario.ReportPendingRuntime(output, "Contact replay verification"))
        {
            return;
        }

        ContactOptions options = ContactScenario.Options(
            ContactDrillKind.CarrierContact, seed: 9_980, defenders: 4);
        using MatchRunner first = ContactDrillAdapter.Create(options);
        using MatchRunner second = ContactDrillAdapter.Create(options);
        Assert.Equal(first.ComputeStateHash(), second.ComputeStateHash());
        for (int tick = 0; tick < ReplayTicks; tick++)
        {
            StepResult firstStep = first.AdvanceOneTick();
            StepResult secondStep = second.AdvanceOneTick();
            Assert.Equal(first.ComputeStateHash(), second.ComputeStateHash());
            Assert.Equal<SimulationEvent>(firstStep.Events, secondStep.Events);
            Assert.Equal<PlayerSnapshot>(firstStep.Snapshot.Players, secondStep.Snapshot.Players);
            if (firstStep.Snapshot.Contact is { } firstContact)
            {
                ContactSnapshot secondContact = Assert.IsType<ContactSnapshot>(secondStep.Snapshot.Contact);
                Assert.Equal<PlayerContactSnapshot>(firstContact.Players, secondContact.Players);
                Assert.Equal<EngagementSnapshot>(firstContact.Engagements, secondContact.Engagements);
                Assert.Equal(firstContact.Diagnostics, secondContact.Diagnostics);
            }
        }

        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{ReplayTicks} ticks matched; final tick {first.Snapshot.Tick.Value}; " +
            $"final hash {first.ComputeStateHash()}."));
    }

    private static string[] ContactBenchmarkScenarios() =>
    [
        "22 players with collisions, contact tick",
        "dense contact, 22 players retry tick",
        "multiple simultaneous engagements, tick",
        "multi-player tackle pressure, tick",
        "active ball physics during contact, tick",
        "contested catch evaluation, tick",
        "loose-ball recovery window, tick",
        "extended headless contact repetitions",
        "contact replay verification"
    ];

    private void Measure(string name, int sampleCount, Action operation, int warmupOperations = 100)
    {
        for (int i = 0; i < warmupOperations; i++)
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
