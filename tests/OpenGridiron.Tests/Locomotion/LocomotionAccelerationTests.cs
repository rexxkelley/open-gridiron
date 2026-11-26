// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.Locomotion;

/// <summary>Neutral, acceleration, speed and analog-intensity scenarios for the M1 locomotion backend.</summary>
public sealed class LocomotionAccelerationTests
{
    [Fact]
    public void Neutral_KeepsPositionVelocityAndHeadingAcrossTicks()
    {
        using MatchRunner runner = LocomotionScenario.Runner(
            position: new Vector3(3.5f, -4.25f, 0),
            headingRadians: 0.75);
        PlayerSnapshot start = Assert.Single(runner.Snapshot.Players);

        PlayerSnapshot player = start;
        for (int tick = 0; tick < 120; tick++)
        {
            player = LocomotionScenario.CommitIdle(runner);
            Assert.Equal(start.PositionMeters, player.PositionMeters);
            Assert.Equal(Vector3.Zero, player.VelocityMetersPerSecond);
            Assert.Equal(start.HeadingRadians, player.HeadingRadians);
        }

        Assert.Equal(120L, runner.Snapshot.Tick.Value);
        Assert.Equal(0L, runner.GetDiagnostics().AppliedCommands);
    }

    [Fact]
    public void ExplicitZeroIntent_MatchesAbsentInput()
    {
        using MatchRunner explicitZero = LocomotionScenario.Runner();
        using MatchRunner absent = LocomotionScenario.Runner();

        for (int tick = 1; tick <= 90; tick++)
        {
            bool moving = tick <= 30;
            PlayerSnapshot first = moving
                ? LocomotionScenario.Commit(explicitZero, 1f, 0f, sprint: true)
                : LocomotionScenario.Commit(explicitZero, 0f, 0f);
            PlayerSnapshot second = moving
                ? LocomotionScenario.Commit(absent, 1f, 0f, sprint: true)
                : LocomotionScenario.CommitIdle(absent);

            Assert.Equal(second.PositionMeters, first.PositionMeters);
            Assert.Equal(second.VelocityMetersPerSecond, first.VelocityMetersPerSecond);
            Assert.Equal(second.HeadingRadians, first.HeadingRadians);
        }

        Assert.Equal(explicitZero.ComputeStateHash(), absent.ComputeStateHash());
    }

    [Fact]
    public void ForwardAcceleration_IsMonotonicAndBoundedByTheAccelerationBudget()
    {
        PlayerPhysicalProperties physical = LocomotionScenario.Physical();
        using MatchRunner runner = LocomotionScenario.Runner(physical);
        double maximumStep = physical.AccelerationMetersPerSecondSquared *
            runner.Configuration.StepSeconds * (1 + 1e-4);

        float previous = 0;
        int ticksToNinetyNinePercent = 0;
        for (int tick = 1; tick <= 600; tick++)
        {
            PlayerSnapshot player = LocomotionScenario.Commit(runner, 1f, 0f);
            float speed = LocomotionScenario.Speed(player);

            Assert.True(speed >= previous - 1e-5f, "Forward acceleration must not slow the player.");
            Assert.True(speed - previous <= maximumStep + 1e-4,
                $"Speed rose by {speed - previous} in one tick, above the acceleration budget {maximumStep}.");
            Assert.True(speed <= physical.MaxSpeedMetersPerSecond + 1e-4f,
                $"Non-sprint speed {speed} exceeded the run cap {physical.MaxSpeedMetersPerSecond}.");

            previous = speed;
            if (ticksToNinetyNinePercent == 0 && speed >= physical.MaxSpeedMetersPerSecond * 0.99f)
            {
                ticksToNinetyNinePercent = tick;
            }
        }

        int expectedTicks = (int)Math.Ceiling(
            physical.MaxSpeedMetersPerSecond / (physical.AccelerationMetersPerSecondSquared *
                runner.Configuration.StepSeconds));
        Assert.True(ticksToNinetyNinePercent > 0);
        Assert.True(ticksToNinetyNinePercent <= expectedTicks + 5,
            $"Reached the run cap after {ticksToNinetyNinePercent} ticks; budget allows {expectedTicks}.");
        LocomotionScenario.AssertClose(physical.MaxSpeedMetersPerSecond, previous, 1e-3);
    }

    [Fact]
    public void Sprint_SettlesAtTheSprintCapAndNeverExceedsIt()
    {
        PlayerPhysicalProperties physical = LocomotionScenario.Physical();
        using MatchRunner runner = LocomotionScenario.Runner(physical);

        PlayerSnapshot player = LocomotionScenario.Run(runner, 400, 1f, 0f, sprint: true);
        float speed = LocomotionScenario.Speed(player);

        Assert.True(speed > physical.MaxSpeedMetersPerSecond + 0.5f,
            "Held forward sprint must exceed the run cap.");
        LocomotionScenario.AssertClose(physical.MaxSprintSpeedMetersPerSecond, speed, 1e-3);
        Assert.True(speed <= physical.MaxSprintSpeedMetersPerSecond + 1e-4f);
    }

    [Fact]
    public void DiagonalIntent_HasNoSpeedBonus()
    {
        PlayerPhysicalProperties physical = LocomotionScenario.Physical();
        using MatchRunner forward = LocomotionScenario.Runner(physical);
        using MatchRunner diagonal = LocomotionScenario.Runner(physical);

        PlayerSnapshot straight = LocomotionScenario.Run(forward, 300, 1f, 0f);
        PlayerSnapshot angled = LocomotionScenario.Run(diagonal, 300, 1f, 1f);

        LocomotionScenario.AssertClose(LocomotionScenario.Speed(straight), physical.MaxSpeedMetersPerSecond, 1e-3);
        LocomotionScenario.AssertClose(LocomotionScenario.Speed(straight), LocomotionScenario.Speed(angled), 1e-2);
        LocomotionScenario.AssertClose(Math.PI / 4, angled.HeadingRadians, 0.05);
        LocomotionScenario.AssertClose(angled.VelocityMetersPerSecond.X, angled.VelocityMetersPerSecond.Y, 1e-2);
        Assert.True(angled.VelocityMetersPerSecond.X > 0);
        Assert.True(angled.VelocityMetersPerSecond.Y > 0);
    }

    [Theory]
    [InlineData(0.25f)]
    [InlineData(0.5f)]
    [InlineData(0.75f)]
    public void AnalogIntensity_ScalesTheSteadySpeed(float intensity)
    {
        PlayerPhysicalProperties physical = LocomotionScenario.Physical();
        using MatchRunner runner = LocomotionScenario.Runner(physical);

        PlayerSnapshot player = LocomotionScenario.Run(runner, 300, intensity, 0f);

        LocomotionScenario.AssertClose(
            physical.MaxSpeedMetersPerSecond * intensity, LocomotionScenario.Speed(player), 0.02 * physical.MaxSpeedMetersPerSecond);
    }

    [Fact]
    public void AnalogDirection_DoesNotChangeSpeedMagnitude()
    {
        using MatchRunner cardinal = LocomotionScenario.Runner();
        using MatchRunner diagonal = LocomotionScenario.Runner();
        const float axis = 0.5f / 1.41421356f;

        PlayerSnapshot first = LocomotionScenario.Run(diagonal, 300, axis, axis);
        PlayerSnapshot second = LocomotionScenario.Run(cardinal, 300, 0.5f, 0f);

        LocomotionScenario.AssertClose(LocomotionScenario.Speed(second), LocomotionScenario.Speed(first), 1e-2);
        LocomotionScenario.AssertClose(Math.PI / 4, first.HeadingRadians, 0.05);
    }

    [Fact]
    public void LowIntensity_StaysSlowerThanHighIntensity()
    {
        using MatchRunner low = LocomotionScenario.Runner();
        using MatchRunner high = LocomotionScenario.Runner();

        PlayerSnapshot slow = LocomotionScenario.Run(low, 300, 0.25f, 0f);
        PlayerSnapshot fast = LocomotionScenario.Run(high, 300, 0.75f, 0f);

        Assert.True(LocomotionScenario.Speed(slow) < LocomotionScenario.Speed(fast) - 1f);
        Assert.True(LocomotionScenario.Speed(slow) > 0);
    }

    [Fact]
    public void PhysicalProperties_AreTheMovementSource_NotTheM0UnitScale()
    {
        PlayerPhysicalProperties physical = LocomotionScenario.Physical(
            maxSpeed: 4.5f, maxSprintSpeed: 6f, acceleration: 3f);
        using MatchRunner runner = LocomotionScenario.Runner(physical);

        PlayerSnapshot first = LocomotionScenario.Commit(runner, 1f, 0f);
        Assert.True(LocomotionScenario.Speed(first) <=
            physical.AccelerationMetersPerSecondSquared * LocomotionScenario.StepSeconds + 1e-4f);

        PlayerSnapshot settled = LocomotionScenario.Run(runner, 400, 1f, 0f, sprint: true);
        LocomotionScenario.AssertClose(physical.MaxSprintSpeedMetersPerSecond, LocomotionScenario.Speed(settled), 1e-3);
    }
}
