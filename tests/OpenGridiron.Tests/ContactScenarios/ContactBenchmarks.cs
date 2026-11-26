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
/// Advisory Release benchmark for the integrated contact slice. Drill rows measure live-tick windows of fresh
/// repetitions so no sample is an ended-rep idle tick; pile and recovery rows measure the modules directly.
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

        using (MatchRunner engagements = ContactDrillAdapter.Create(
            ContactScenario.Options(ContactDrillKind.LineBattle, seed: 9_920, defenders: 3, blockers: 3)))
        {
            // The line battle stays live for the full repetition, so every measured tick is live contact.
            Measure("multiple simultaneous engagements, live tick", TickSamples,
                () => engagements.AdvanceOneTick());
        }

        // Drill rows whose repetitions end quickly are measured over live-tick windows of fresh runners:
        // each operation advances one live tick inside a window that the runtime has not ended yet.
        MeasureLiveContact("22 players with collisions, live contact tick",
            ContactScenario.Options(ContactDrillKind.CarrierContact, seed: 9_910, defenders: 21),
            skipTicks: 24, measuredTicks: 8, reps: 120);
        MeasureLiveContact("multi-player tackle pressure, live contact tick",
            ContactScenario.Options(ContactDrillKind.CarrierContact, seed: 9_930, defenders: 5),
            skipTicks: 24, measuredTicks: 8, reps: 120);
        MeasureLiveContact("contested passing, live flight tick",
            ContactScenario.Options(ContactDrillKind.ContestedPassing, seed: 9_940, defenders: 3),
            skipTicks: 60, measuredTicks: 60, reps: 16);

        MeasureSolverPile();
        MeasureLooseBallRecovery();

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
            ContactDrillKind.LineBattle, seed: 9_980, defenders: 3, blockers: 3);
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
        "22 players with collisions, live contact tick",
        "dense 22-body pile, passive solver tick",
        "multiple simultaneous engagements, live tick",
        "multi-player tackle pressure, live contact tick",
        "contested passing, live flight tick",
        "loose-ball recovery evaluation",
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

    /// <summary>
    /// Measures live contact ticks: every repetition runs on a fresh runner, each sample is one tick inside a
    /// window the runtime has not ended, and a dedicated pass accounts allocation without rep-construction
    /// pollution. Fails if fewer than three quarters of the planned ticks were live.
    /// </summary>
    private void MeasureLiveContact(string name, ContactOptions options, int skipTicks, int measuredTicks, int reps)
    {
        var samples = new List<long>(reps * measuredTicks);
        var wallStart = Stopwatch.GetTimestamp();
        for (int rep = 0; rep < reps; rep++)
        {
            using MatchRunner runner = ContactDrillAdapter.Create(options);
            for (int tick = 0; tick < skipTicks + measuredTicks; tick++)
            {
                long start = Stopwatch.GetTimestamp();
                runner.AdvanceOneTick();
                long elapsed = Stopwatch.GetTimestamp() - start;
                if (tick >= skipTicks &&
                    runner.Snapshot.Contact!.Diagnostics!.Value.RepState == ContactRepState.Live)
                {
                    samples.Add(elapsed);
                }
            }
        }

        Assert.True(samples.Count >= reps * measuredTicks * 3 / 4,
            $"{name} lost too many live ticks: {samples.Count} of {reps * measuredTicks}.");
        long allocated = 0;
        int liveTicks = 0;
        for (int rep = 0; rep < reps; rep++)
        {
            using MatchRunner runner = ContactDrillAdapter.Create(options);
            for (int tick = 0; tick < skipTicks; tick++)
            {
                runner.AdvanceOneTick();
            }

            // Account only the measured window so rep construction stays outside the allocation figure.
            long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
            for (int tick = 0; tick < measuredTicks; tick++)
            {
                runner.AdvanceOneTick();
                if (runner.Snapshot.Contact!.Diagnostics!.Value.RepState == ContactRepState.Live)
                {
                    liveTicks++;
                }
            }

            allocated += GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        }
        long[] sorted = [.. samples];
        Array.Sort(sorted);
        TimeSpan wall = Stopwatch.GetElapsedTime(wallStart);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{name} | {sorted.Length} | {wall.TotalMilliseconds:F2} | {Percentile(sorted, 0.50):F2} | " +
            $"{Percentile(sorted, 0.95):F2} | {Percentile(sorted, 0.99):F2} | {allocated} | " +
            $"{allocated / (double)liveTicks:F2}"));
    }

    /// <summary>Direct passive-solver row: the worst-case dense 22-body pile resolves in one tick per op.</summary>
    private void MeasureSolverPile()
    {
        var bodies = new ContactBody[22];
        for (int i = 0; i < bodies.Length; i++)
        {
            // A deliberately dense pile: 22 bodies within a 1.6 m radius circle around the origin.
            double angle = i * Math.PI * 2 / bodies.Length;
            bodies[i] = new ContactBody(
                i, new PlayerId(i + 1), new System.Numerics.Vector3(
                    (float)(0.35 * Math.Cos(angle)), (float)(0.35 * Math.Sin(angle)), 0),
                System.Numerics.Vector3.Zero, 0, 100 + i, 0.36f, 1, 1.85f,
                ContactProfiles.Linebacker, ContactStatus.Open, 1);
        }

        var solver = new ContactSolver(ContactTuning.Reference);
        var manifolds = new ContactManifold[bodies.Length * (bodies.Length - 1) / 2];
        var adjustments = new ContactAdjustment[bodies.Length];
        Measure("dense 22-body pile, passive solver tick", TickSamples, () =>
        {
            int count = ContactGeometry.Detect(bodies, manifolds, new System.Numerics.Vector2(50, 30));
            solver.Solve(bodies, manifolds.AsSpan(0, count), adjustments, 1f / 60);
        });
        Assert.True(Array.TrueForAll(adjustments, static adjustment =>
            float.IsFinite(adjustment.PositionCorrectionMeters.X) &&
            float.IsFinite(adjustment.PositionCorrectionMeters.Y) &&
            float.IsFinite(adjustment.PositionCorrectionMeters.Z)));
    }

    /// <summary>Direct recovery row: a fixed ten-candidate loose-ball window arbitrates in one op.</summary>
    private void MeasureLooseBallRecovery()
    {
        var candidates = new RecoveryCandidate[10];
        var skills = new ContactAttributes[10];
        for (int i = 0; i < candidates.Length; i++)
        {
            candidates[i] = new RecoveryCandidate(i, new PlayerId(i + 1), i * 0.05f, 0.4f + i * 0.1f,
                ContactStatus.Open, 1);
            skills[i] = ContactProfiles.Linebacker;
        }

        ulong state = 9_960;
        Measure("loose-ball recovery evaluation", TickSamples, () =>
        {
            var random = new SplitMix64(state);
            Fumbles.Recovery(candidates, skills, 1f / 60, ref random);
        });
    }

    private static double Percentile(long[] samples, double percentile) =>
        samples[(int)Math.Ceiling(samples.Length * percentile) - 1] * (1_000_000.0 / Stopwatch.Frequency);
}
