// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using Xunit;
using Xunit.Abstractions;

namespace OpenGridiron.Tests.Locomotion;

/// <summary>Deterministic synthetic movement measurements. Wall-clock numbers live in the benchmark test.</summary>
public sealed class LocomotionMeasurementsTests(ITestOutputHelper output)
{
    private const double FortyYardsMeters = 40 * FootballUnits.MetersPerYard;

    [Fact]
    public void RecordSyntheticSpeedCurveAndMovementMetrics()
    {
        PlayerPhysicalProperties physical = LocomotionProfiles.WideReceiver;
        double step = LocomotionScenario.StepSeconds;

        using MatchRunner curveRunner = LocomotionScenario.Runner(physical);
        PlayerSnapshot curve = curveRunner.Snapshot.Players[0];
        float previous = 0;
        output.WriteLine("Speed curve (wide receiver, held forward sprint from rest)");
        output.WriteLine("Tick | Seconds | Speed m/s");
        for (int tick = 1; tick <= 300; tick++)
        {
            curve = LocomotionScenario.Commit(curveRunner, 1f, 0f, sprint: true);
            Assert.True(LocomotionScenario.Speed(curve) >= previous - 1e-5f);
            previous = LocomotionScenario.Speed(curve);
            if (tick % 15 == 0)
            {
                output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"{tick} | {tick * step:F2} | {LocomotionScenario.Speed(curve):F3}"));
            }
        }

        LocomotionScenario.AssertClose(
            physical.MaxSprintSpeedMetersPerSecond, LocomotionScenario.Speed(curve), 1e-3);

        using MatchRunner fortyRunner = LocomotionScenario.Runner(
            physical, position: new Vector3(-20, 0, 0));
        int fortyTicks = TicksToDisplacement(
            fortyRunner, -20f + (float)FortyYardsMeters, sprint: true);
        double fortySeconds = fortyTicks * step;
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"40-yard sprint time: {fortySeconds:F3} s ({fortyTicks} ticks)"));
        Assert.InRange(fortySeconds, 3, 8);

        using MatchRunner stopRunner = LocomotionScenario.Runner(physical);
        PlayerSnapshot cruise = LocomotionScenario.Run(stopRunner, 400, 1f, 0f, sprint: true);
        double stopDistance = LocomotionScenario.StopDistance(stopRunner, cruise);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Stop from {LocomotionScenario.Speed(cruise):F3} m/s: {stopDistance:F3} m"));
        Assert.InRange(stopDistance, 2, 15);

        using MatchRunner ninetyRunner = LocomotionScenario.Runner(physical);
        LocomotionScenario.Run(ninetyRunner, 360, 1f, 0f);
        int ninetyTicks = TicksToHeading(ninetyRunner, Math.PI / 2, 0f, 1f);
        double ninetySeconds = ninetyTicks * step;
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"90 degree change to heading tolerance 0.05 rad: {ninetySeconds:F3} s ({ninetyTicks} ticks)"));
        Assert.InRange(ninetySeconds, 0.2, 4);

        using MatchRunner oneEightyRunner = LocomotionScenario.Runner(physical);
        LocomotionScenario.Run(oneEightyRunner, 360, 1f, 0f);
        int oneEightyTicks = TicksToHeading(oneEightyRunner, Math.PI, -1f, 0f);
        double oneEightySeconds = oneEightyTicks * step;
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"180 degree change to heading tolerance 0.05 rad: {oneEightySeconds:F3} s ({oneEightyTicks} ticks)"));
        Assert.InRange(oneEightySeconds, 0.5, 8);

        using MatchRunner runCapRunner = LocomotionScenario.Runner(physical);
        int toRunCap = TicksToSpeed(runCapRunner, physical.MaxSpeedMetersPerSecond * 0.99f, sprint: false);
        using MatchRunner sprintCapRunner = LocomotionScenario.Runner(physical);
        int toSprintCap = TicksToSpeed(
            sprintCapRunner, physical.MaxSprintSpeedMetersPerSecond * 0.99f, sprint: true);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Acceleration to 99% run cap: {toRunCap * step:F3} s; to 99% sprint cap: {toSprintCap * step:F3} s"));
        Assert.True(toRunCap < toSprintCap);
    }

    private static int TicksToDisplacement(MatchRunner runner, float displacementX, bool sprint)
    {
        for (int tick = 1; tick <= 1_000; tick++)
        {
            PlayerSnapshot player = LocomotionScenario.Commit(runner, 1f, 0f, sprint);
            if (player.PositionMeters.X >= displacementX)
            {
                return tick;
            }
        }

        return int.MaxValue;
    }

    private static int TicksToHeading(MatchRunner runner, double heading, float longitudinal, float lateral)
    {
        for (int tick = 1; tick <= 1_000; tick++)
        {
            PlayerSnapshot player = LocomotionScenario.Commit(runner, longitudinal, lateral);
            if (LocomotionScenario.HeadingError(player.HeadingRadians, heading) <= 0.05)
            {
                return tick;
            }
        }

        return int.MaxValue;
    }

    private static int TicksToSpeed(MatchRunner runner, float target, bool sprint)
    {
        for (int tick = 1; tick <= 1_000; tick++)
        {
            PlayerSnapshot player = LocomotionScenario.Commit(runner, 1f, 0f, sprint);
            if (LocomotionScenario.Speed(player) >= target)
            {
                return tick;
            }
        }

        return int.MaxValue;
    }
}
