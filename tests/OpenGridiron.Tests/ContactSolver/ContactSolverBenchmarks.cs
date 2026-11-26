// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using Xunit;
using Xunit.Abstractions;

namespace OpenGridiron.Tests.Contact;

/// <summary>
/// Allocation-free pairwise detect-plus-solve measurements for the M3 22-player ceiling. Timing is reported
/// for the record only; the assertions are correctness invariants, never wall time.
/// </summary>
public sealed class ContactSolverBenchmarks(ITestOutputHelper output)
{
    private const int WarmupOperations = 20_000;
    private const int SampleOperations = 20_000;

    [Fact]
    public void RecordBaseline()
    {
        var solver = new ContactSolver(ContactTuning.Reference);
        output.WriteLine(
            "Scenario | Bodies | Manifolds | Operations | Wall ms | p50 us | p95 us | Allocated bytes | Bytes/op");

        Measure("2 bodies head-on", TwoBodies(), solver);
        Measure("5 bodies cluster", FiveBodyCluster(), solver);
        Measure("10 bodies grid", MovingGrid(2, 5), solver);
        Measure("22 bodies in motion", MovingGrid(5, 5, 22), solver);
        Measure("12-body dense pileup", DensePile(12), solver);
    }

    private void Measure(string name, Scenario scenario, ContactSolver solver)
    {
        int manifoldCount = Run(scenario, solver);
        AssertScenario(name, scenario, manifoldCount);

        for (int iteration = 0; iteration < WarmupOperations; iteration++)
        {
            _ = Run(scenario, solver);
        }

        var samples = new long[SampleOperations];
        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        long wallStart = Stopwatch.GetTimestamp();
        for (int iteration = 0; iteration < samples.Length; iteration++)
        {
            long start = Stopwatch.GetTimestamp();
            _ = Run(scenario, solver);
            samples[iteration] = Stopwatch.GetTimestamp() - start;
        }

        TimeSpan wall = Stopwatch.GetElapsedTime(wallStart);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        Array.Sort(samples);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{name} | {scenario.Bodies.Length} | {manifoldCount} | {SampleOperations} | " +
            $"{wall.TotalMilliseconds:F2} | {Percentile(samples, 0.50):F2} | {Percentile(samples, 0.95):F2} | " +
            $"{allocated} | {allocated / (double)SampleOperations:F2}"));
    }

    private static int Run(Scenario scenario, ContactSolver solver)
    {
        int count = ContactGeometry.Detect(
            scenario.Bodies, scenario.Candidates, ContactScenario.HalfExtents);
        solver.Solve(
            scenario.Bodies, scenario.Candidates.AsSpan(0, count), scenario.Adjustments,
            ContactScenario.StepSeconds);
        return count;
    }

    private static void AssertScenario(string name, Scenario scenario, int manifoldCount)
    {
        Assert.InRange(manifoldCount, 1, scenario.Candidates.Length);
        ContactBody[] applied = ContactScenario.Apply(scenario.Bodies, scenario.Adjustments);
        Assert.True(ContactScenario.KineticEnergy(applied) <= ContactScenario.KineticEnergy(scenario.Bodies) + 1e-6,
            $"{name} gained kinetic energy.");
        foreach (ContactAdjustment adjustment in scenario.Adjustments)
        {
            ContactScenario.AssertFinite(adjustment);
            Assert.True(adjustment.PositionCorrectionMeters.Length() <=
                ContactTuning.Reference.MaximumPositionCorrectionMeters + 1e-5f,
                $"{name} exceeded the position-correction budget.");
        }
    }

    private static Scenario TwoBodies() => new(
    [
        ContactScenario.EndBody(0, -0.25f, 0, 9.5f, 0, radius: 0.2f),
        ContactScenario.EndBody(1, 0.25f, 0, -9.5f, 0, radius: 0.2f)
    ]);

    private static Scenario FiveBodyCluster() => new(
    [
        ContactScenario.Body(0, 0, 0, 0.2f, -0.1f),
        ContactScenario.Body(1, 0.25f, 0.1f, -0.5f, 0.2f),
        ContactScenario.Body(2, -0.2f, 0.3f, 0.4f, -0.5f),
        ContactScenario.Body(3, 0.28f, -0.18f, -0.3f, 0.4f),
        ContactScenario.Body(4, -0.35f, -0.25f, 0.6f, 0.3f)
    ]);

    private static Scenario MovingGrid(int columns, int rows, int limit = int.MaxValue)
    {
        int bodyCount = Math.Min(columns * rows, limit);
        var bodies = new ContactBody[bodyCount];
        for (int index = 0; index < bodyCount; index++)
        {
            float x = (index % columns) * 0.55f - 0.55f * (columns - 1) / 2;
            float y = (index / columns) * 0.55f - 0.55f * (rows - 1) / 2;
            float velocityX = index % 2 == 0 ? 0.7f : -0.7f;
            float velocityY = index % 3 == 0 ? -0.5f : 0.5f;
            bodies[index] = ContactScenario.EndBody(index, x, y, velocityX, velocityY);
        }

        return new Scenario(bodies);
    }

    private static Scenario DensePile(int bodyCount)
    {
        var bodies = new ContactBody[bodyCount];
        for (int index = 0; index < bodyCount; index++)
        {
            float angle = index * MathF.Tau / bodyCount;
            float radius = 0.02f * (index % 3);
            float x = radius * MathF.Cos(angle);
            float y = radius * MathF.Sin(angle);
            float velocityX = 0.4f * MathF.Cos(angle + 0.5f);
            float velocityY = 0.4f * MathF.Sin(angle + 0.5f);
            bodies[index] = ContactScenario.Body(index, x, y, velocityX, velocityY);
        }

        return new Scenario(bodies);
    }

    private static double Percentile(long[] samples, double percentile) =>
        samples[(int)Math.Ceiling(samples.Length * percentile) - 1] * (1_000_000.0 / Stopwatch.Frequency);

    private sealed class Scenario
    {
        internal Scenario(ContactBody[] bodies)
        {
            Bodies = bodies;
            Candidates = new ContactManifold[bodies.Length * (bodies.Length - 1) / 2];
            Adjustments = new ContactAdjustment[bodies.Length];
        }

        internal ContactBody[] Bodies { get; }

        internal ContactManifold[] Candidates { get; }

        internal ContactAdjustment[] Adjustments { get; }
    }
}
