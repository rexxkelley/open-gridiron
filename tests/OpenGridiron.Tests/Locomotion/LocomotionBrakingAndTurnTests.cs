// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.Locomotion;

/// <summary>Release, braking, cut, sprint-cancel and facing-relative movement scenarios.</summary>
public sealed class LocomotionBrakingAndTurnTests
{
    [Fact]
    public void Release_BrakesWithinBudgetAndStopsWithoutReversing()
    {
        PlayerPhysicalProperties physical = LocomotionScenario.Physical();
        using MatchRunner runner = LocomotionScenario.Runner(physical);
        PlayerSnapshot moving = LocomotionScenario.Run(runner, 400, 1f, 0f, sprint: true);
        float releaseSpeed = LocomotionScenario.Speed(moving);
        Assert.True(releaseSpeed > physical.MaxSpeedMetersPerSecond);

        double maximumStep = physical.BrakingMetersPerSecondSquared *
            runner.Configuration.StepSeconds * (1 + 1e-4);
        Vector3 releasePosition = moving.PositionMeters;
        Vector3 releaseVelocity = moving.VelocityMetersPerSecond;
        PlayerSnapshot player = moving;
        int stopTick = 0;
        for (int tick = 1; tick <= 600; tick++)
        {
            float previous = LocomotionScenario.Speed(player);
            player = LocomotionScenario.CommitIdle(runner);
            float speed = LocomotionScenario.Speed(player);

            Assert.True(previous - speed <= maximumStep + 1e-4,
                $"Speed fell by {previous - speed} in one tick, above the braking budget {maximumStep}.");
            Assert.True(Vector3.Dot(player.VelocityMetersPerSecond, releaseVelocity) >= -1e-5f,
                "Braking must not reverse travel.");
            if (speed <= 1e-4f)
            {
                stopTick = tick;
                break;
            }
        }

        Assert.True(stopTick > 0, "The player did not stop after releasing input.");
        int expectedTicks = (int)Math.Ceiling(
            releaseSpeed / (physical.BrakingMetersPerSecondSquared * runner.Configuration.StepSeconds));
        Assert.True(stopTick <= expectedTicks + 5,
            $"Stopped after {stopTick} ticks; braking budget allows {expectedTicks}.");

        double distance = Vector3.Distance(
            new Vector3(player.PositionMeters.X, player.PositionMeters.Y, 0),
            new Vector3(releasePosition.X, releasePosition.Y, 0));
        double theoretical = releaseSpeed * releaseSpeed /
            (2 * physical.BrakingMetersPerSecondSquared);
        Assert.True(distance <= theoretical * 1.25 + releaseSpeed * LocomotionScenario.StepSeconds + 0.25,
            $"Stop distance {distance} exceeded the braking budget bound {theoretical}.");
        Assert.True(distance >= theoretical * 0.5,
            $"Stop distance {distance} is implausibly short for braking {physical.BrakingMetersPerSecondSquared}.");

        Vector3 stopped = player.PositionMeters;
        for (int tick = 0; tick < 30; tick++)
        {
            player = LocomotionScenario.CommitIdle(runner);
            Assert.Equal(stopped, player.PositionMeters);
            Assert.Equal(Vector3.Zero, player.VelocityMetersPerSecond);
        }
    }

    [Fact]
    public void FortyFiveDegreeCut_ReorientsTravelAndKeepsTheSpeedCap()
    {
        PlayerPhysicalProperties physical = LocomotionScenario.Physical();
        using MatchRunner runner = LocomotionScenario.Runner(physical, position: new Vector3(-40, 0, 0));
        PlayerSnapshot moving = LocomotionScenario.Run(runner, 360, 1f, 0f, sprint: true);
        PlayerSnapshot player = moving;

        for (int tick = 1; tick <= 300; tick++)
        {
            player = LocomotionScenario.Commit(runner, 1f, 1f, sprint: true);
            Assert.True(LocomotionScenario.Speed(player) <= physical.MaxSprintSpeedMetersPerSecond + 1e-4f);
        }

        LocomotionScenario.AssertClose(Math.PI / 4, player.HeadingRadians, 0.06);
        LocomotionScenario.AssertClose(
            player.VelocityMetersPerSecond.X, player.VelocityMetersPerSecond.Y, 0.1 * LocomotionScenario.Speed(player) + 0.02);
        Assert.True(player.VelocityMetersPerSecond.X > 0);
        Assert.True(player.VelocityMetersPerSecond.Y > 0);
        LocomotionScenario.AssertClose(
            physical.MaxSprintSpeedMetersPerSecond, LocomotionScenario.Speed(player), 0.05);
    }

    [Fact]
    public void NinetyDegreeCut_ReorientsTravelWithinTheTurnBudget()
    {
        PlayerPhysicalProperties physical = LocomotionScenario.Physical();
        using MatchRunner runner = LocomotionScenario.Runner(physical, position: new Vector3(-30, 0, 0));
        PlayerSnapshot moving = LocomotionScenario.Run(runner, 400, 1f, 0f, sprint: true);
        float initialSpeed = LocomotionScenario.Speed(moving);
        double maximumTurn = physical.TurnRateRadiansPerSecond * runner.Configuration.StepSeconds * (1 + 1e-4);

        PlayerSnapshot player = moving;
        float minimumSpeed = initialSpeed;
        for (int tick = 1; tick <= 300; tick++)
        {
            double previousHeading = player.HeadingRadians;
            player = LocomotionScenario.Commit(runner, 0f, 1f);
            Assert.True(LocomotionScenario.ShortestHeadingDelta(previousHeading, player.HeadingRadians) <= maximumTurn + 1e-4,
                "A single tick turned further than the configured angular rate.");
            minimumSpeed = Math.Min(minimumSpeed, LocomotionScenario.Speed(player));
        }

        LocomotionScenario.AssertClose(Math.PI / 2, player.HeadingRadians, 0.08);
        Assert.True(player.VelocityMetersPerSecond.Y > 0.5f * LocomotionScenario.Speed(player));
        Assert.True(LocomotionScenario.Speed(player) <= physical.MaxSpeedMetersPerSecond + 1e-4f);
        Assert.True(minimumSpeed < initialSpeed,
            "A 90 degree cut should trade some of the original travel into the new direction.");
    }

    [Fact]
    public void OneHundredEightyDegreeCut_BrakesBeforeReversing()
    {
        PlayerPhysicalProperties physical = LocomotionScenario.Physical();
        using MatchRunner runner = LocomotionScenario.Runner(physical, position: new Vector3(20, 0, 0));
        PlayerSnapshot moving = LocomotionScenario.Run(runner, 400, 1f, 0f, sprint: true);
        float initialSpeed = LocomotionScenario.Speed(moving);
        Assert.True(initialSpeed > physical.MaxSpeedMetersPerSecond);
        double maximumTurn = physical.TurnRateRadiansPerSecond * runner.Configuration.StepSeconds * (1 + 1e-4);

        PlayerSnapshot player = moving;
        float minimumSpeed = initialSpeed;
        for (int tick = 1; tick <= 400; tick++)
        {
            double previousHeading = player.HeadingRadians;
            player = LocomotionScenario.Commit(runner, -1f, 0f);
            minimumSpeed = Math.Min(minimumSpeed, LocomotionScenario.Speed(player));
            Assert.True(LocomotionScenario.ShortestHeadingDelta(previousHeading, player.HeadingRadians) <= maximumTurn + 1e-4,
                "A single tick turned further than the configured angular rate.");
        }

        Assert.True(player.VelocityMetersPerSecond.X < -0.5f,
            "The player never committed backwards travel after a 180 degree cut.");
        Assert.True(minimumSpeed < initialSpeed * 0.75f,
            $"A 180 degree cut should brake before reversing; minimum speed was {minimumSpeed} of {initialSpeed}.");
        Assert.True(LocomotionScenario.HeadingError(player.HeadingRadians, Math.PI) <= 0.12,
            $"Final heading {player.HeadingRadians} is not opposite the original heading.");
        Assert.True(Math.Abs(player.HeadingRadians) <= Math.PI);
        LocomotionScenario.AssertInsidePracticeBounds(player, runner.Configuration);
    }

    [Fact]
    public void SprintCancel_ReturnsToTheRunCapWithinTheBrakingBudget()
    {
        PlayerPhysicalProperties physical = LocomotionScenario.Physical();
        using MatchRunner runner = LocomotionScenario.Runner(physical);
        PlayerSnapshot sprinting = LocomotionScenario.Run(runner, 400, 1f, 0f, sprint: true);
        Assert.True(LocomotionScenario.Speed(sprinting) > physical.MaxSpeedMetersPerSecond);
        double maximumStep = physical.BrakingMetersPerSecondSquared *
            runner.Configuration.StepSeconds * (1 + 1e-4);

        PlayerSnapshot player = sprinting;
        for (int tick = 1; tick <= 120; tick++)
        {
            float previous = LocomotionScenario.Speed(player);
            player = LocomotionScenario.Commit(runner, 1f, 0f, sprint: false);
            Assert.True(previous - LocomotionScenario.Speed(player) <= maximumStep + 1e-4);
            Assert.True(LocomotionScenario.Speed(player) <=
                physical.MaxSprintSpeedMetersPerSecond + 1e-4f);
        }

        LocomotionScenario.AssertClose(physical.MaxSpeedMetersPerSecond, LocomotionScenario.Speed(player), 1e-3);
        Assert.True(player.VelocityMetersPerSecond.X > 0);
    }

    [Fact]
    public void SprintRequest_IsIgnoredForNonForwardTravel()
    {
        PlayerPhysicalProperties physical = LocomotionScenario.Physical();
        using MatchRunner runner = LocomotionScenario.Runner(physical);

        PlayerSnapshot player = LocomotionScenario.Run(runner, 300, 0f, 1f, sprint: true, keepFacing: true);

        Assert.True(LocomotionScenario.Speed(player) <= physical.MaxSpeedMetersPerSecond + 1e-4f);
        Assert.Equal(0d, player.HeadingRadians);
        Assert.True(player.VelocityMetersPerSecond.Y > 0.5f);
    }

    [Fact]
    public void Strafe_KeepFacingRetainsHeadingAndMovesLaterally()
    {
        using MatchRunner runner = LocomotionScenario.Runner(position: new Vector3(5, 0, 0));
        double heading = runner.Snapshot.Players[0].HeadingRadians;

        PlayerSnapshot player = runner.Snapshot.Players[0];
        for (int tick = 1; tick <= 240; tick++)
        {
            player = LocomotionScenario.Commit(runner, 0f, 1f, keepFacing: true);
            Assert.Equal(heading, player.HeadingRadians);
        }

        Assert.True(player.PositionMeters.Y > 2f, "KeepFacing strafe should travel along +Y.");
        Assert.True(Math.Abs(player.PositionMeters.X - 5f) < 1e-3f,
            "KeepFacing strafe should not change the initial +X position.");
        Assert.True(player.VelocityMetersPerSecond.Y > 0.5f);
        Assert.True(Math.Abs(player.VelocityMetersPerSecond.X) < 1e-3f);
    }

    [Fact]
    public void Backpedal_KeepFacingRetainsHeadingAndMovesBackwards()
    {
        using MatchRunner runner = LocomotionScenario.Runner(position: new Vector3(5, 0, 0));
        double heading = runner.Snapshot.Players[0].HeadingRadians;

        PlayerSnapshot player = runner.Snapshot.Players[0];
        for (int tick = 1; tick <= 240; tick++)
        {
            player = LocomotionScenario.Commit(runner, -1f, 0f, keepFacing: true);
            Assert.Equal(heading, player.HeadingRadians);
        }

        Assert.True(player.PositionMeters.X < 4f, "KeepFacing backpedal should travel along -X.");
        Assert.True(player.VelocityMetersPerSecond.X < -0.5f);
        Assert.True(Math.Abs(player.VelocityMetersPerSecond.Y) < 1e-3f);
    }

    [Fact]
    public void KeepFacing_UsesAWorldRelativeDirectionOnlyWhenItIsFalse()
    {
        using MatchRunner facing = LocomotionScenario.Runner();
        using MatchRunner turning = LocomotionScenario.Runner();

        PlayerSnapshot held = LocomotionScenario.Run(turning, 180, 0f, 1f);
        PlayerSnapshot retained = LocomotionScenario.Run(facing, 180, 0f, 1f, keepFacing: true);

        LocomotionScenario.AssertClose(Math.PI / 2, held.HeadingRadians, 0.08);
        Assert.Equal(0d, retained.HeadingRadians);
        Assert.True(held.VelocityMetersPerSecond.Y > 0.5f);
        Assert.True(retained.VelocityMetersPerSecond.Y > 0.5f);
    }
}
