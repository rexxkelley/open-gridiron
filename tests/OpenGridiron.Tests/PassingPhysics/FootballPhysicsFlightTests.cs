// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Passing;
using Xunit;

namespace OpenGridiron.Tests.PassingPhysics;

/// <summary>Analytical vacuum flight, bounded drag, orientation and prediction consistency.</summary>
public sealed class FootballPhysicsFlightTests
{
    [Fact]
    public void PredictPosition_MatchesVacuumAnalytics()
    {
        FootballProperties properties = PhysicsCases.Vacuum;
        var origin = new Vector3(0, 0, 2);
        var velocity = new Vector3(18, 0, 11);
        const float seconds = 1.5f;

        Vector3 actual = FootballPhysics.PredictPosition(
            origin, velocity, properties, PhysicsCases.TickSeconds, seconds);
        Vector3 expected = origin + velocity * seconds
            + new Vector3(0, 0, -0.5f * properties.GravityMetersPerSecondSquared * seconds * seconds);

        PhysicsCases.AssertNear(expected, actual, 0.0001f);
    }

    [Fact]
    public void PredictPosition_VacuumTrajectoryIsSymmetricAboutTheApex()
    {
        FootballProperties properties = PhysicsCases.Vacuum;
        var origin = new Vector3(0, 0, 1.7f);
        var velocity = new Vector3(12, 0, 10);
        float apexSeconds = velocity.Z / properties.GravityMetersPerSecondSquared;

        Vector3 before = FootballPhysics.PredictPosition(
            origin, velocity, properties, PhysicsCases.TickSeconds, apexSeconds - 0.25f);
        Vector3 after = FootballPhysics.PredictPosition(
            origin, velocity, properties, PhysicsCases.TickSeconds, apexSeconds + 0.25f);

        PhysicsCases.AssertNear(before.Z, after.Z, 0.0001f);
        PhysicsCases.AssertNear(12 * 0.5f, after.X - before.X, 0.001f);
    }

    [Fact]
    public void PredictPosition_DragShortensRangeAndDecaysHorizontalTravel()
    {
        FootballProperties vacuum = PhysicsCases.Vacuum;
        FootballProperties drag = FootballProperties.Reference;
        var origin = new Vector3(0, 0, 2);
        var velocity = new Vector3(30, 0, 10);

        Vector3 free = FootballPhysics.PredictPosition(
            origin, velocity, vacuum, PhysicsCases.TickSeconds, 2);
        Vector3 resisted = FootballPhysics.PredictPosition(
            origin, velocity, drag, PhysicsCases.TickSeconds, 2);
        Assert.True(resisted.X < free.X - 1, $"Drag should shorten range: {resisted.X} vs {free.X}.");
        Assert.True(resisted.Z < free.Z, $"Drag should lower the trajectory: {resisted.Z} vs {free.Z}.");

        Vector3 first = FootballPhysics.PredictPosition(
            origin, velocity, drag, PhysicsCases.TickSeconds, 0.5f);
        Vector3 second = FootballPhysics.PredictPosition(
            origin, velocity, drag, PhysicsCases.TickSeconds, 1.0f);
        Vector3 third = FootballPhysics.PredictPosition(
            origin, velocity, drag, PhysicsCases.TickSeconds, 1.5f);
        float firstTravel = new Vector2(first.X - origin.X, first.Y - origin.Y).Length();
        float secondTravel = new Vector2(second.X - first.X, second.Y - first.Y).Length();
        float thirdTravel = new Vector2(third.X - second.X, third.Y - second.Y).Length();
        Assert.True(firstTravel > secondTravel && secondTravel > thirdTravel,
            $"Horizontal drag should decay travel: {firstTravel}, {secondTravel}, {thirdTravel}.");
    }

    [Fact]
    public void PredictPosition_WithZeroGravityAndDragNeverReverses()
    {
        FootballProperties properties = PhysicsCases.Vacuum with { GravityMetersPerSecondSquared = 0 };
        var origin = Vector3.Zero;
        var velocity = new Vector3(20, 0, 0);

        Vector3 previous = origin;
        for (int i = 1; i <= 20; i++)
        {
            Vector3 current = FootballPhysics.PredictPosition(
                origin, velocity, properties, PhysicsCases.TickSeconds, i * 0.1f);
            Assert.True(current.X >= previous.X);
            previous = current;
        }
    }

    [Fact]
    public void PredictPosition_IsIndependentOfTheCallerTickPartitioning()
    {
        Vector3 origin = new(0, 0, 20);
        Vector3 velocity = new(15, 0, 9);
        Vector3 atSixty = FootballPhysics.PredictPosition(
            origin, velocity, FootballProperties.Reference, 1f / 60f, 2);
        Vector3 atThirty = FootballPhysics.PredictPosition(
            origin, velocity, FootballProperties.Reference, 1f / 30f, 2);
        Vector3 atOneTwenty = FootballPhysics.PredictPosition(
            origin, velocity, FootballProperties.Reference, 1f / 120f, 2);

        PhysicsCases.AssertNear(atSixty, atThirty, 0.0001f);
        PhysicsCases.AssertNear(atSixty, atOneTwenty, 0.0001f);
    }

    [Fact]
    public void PredictPosition_MatchesRepeatedFlightSteps()
    {
        FootballProperties properties = FootballProperties.Reference;
        var origin = new Vector3(-5, 3, 40);
        var velocity = new Vector3(14, -3, 12);
        var halfExtents = new Vector2(100, 100);
        var ball = PhysicsCases.InFlight(origin, velocity, new Vector3(0, 0, 49));

        for (int tick = 0; tick < 120; tick++)
        {
            BallStep step = FootballPhysics.Step(
                ball, properties, halfExtents, PhysicsCases.TickSeconds);
            Assert.False(step.GroundContact);
            Assert.False(step.OutOfBounds);
            ball = step.Ball;
        }

        Vector3 predicted = FootballPhysics.PredictPosition(
            origin, velocity, properties, PhysicsCases.TickSeconds, 120 * PhysicsCases.TickSeconds);
        PhysicsCases.AssertNear(predicted, ball.PositionMeters, 0.0001f);
    }

    [Theory]
    [InlineData(BallPhase.Dead)]
    [InlineData(BallPhase.Ready)]
    [InlineData(BallPhase.Snapping)]
    [InlineData(BallPhase.Possessed)]
    [InlineData(BallPhase.Preparing)]
    [InlineData(BallPhase.Grounded)]
    public void Step_HeldAndGroundedPhasesDoNotMove(BallPhase phase)
    {
        var ball = PhysicsCases.Ball(
            phase, new Vector3(1, 2, PhysicsCases.Radius), new Vector3(4, 5, 6),
            new Vector3(0, 0, 20));

        BallStep step = FootballPhysics.Step(
            ball, FootballProperties.Reference, new Vector2(50, 25), PhysicsCases.TickSeconds);

        Assert.Equal(ball, step.Ball);
        Assert.Equal(ball.PositionMeters, step.SweepStart);
        Assert.Equal(ball.PositionMeters, step.SweepEnd);
        Assert.False(step.GroundContact);
        Assert.False(step.OutOfBounds);
    }

    [Fact]
    public void Step_InFlightWithoutSpinStartsTheReferenceSpiral()
    {
        var velocity = new Vector3(12, 0, 6);
        var ball = PhysicsCases.InFlight(
            new Vector3(0, 0, 20), velocity, Vector3.Zero, FootballPhysics.Align(velocity));

        BallStep step = FootballPhysics.Step(
            ball, FootballProperties.Reference, new Vector2(100, 100), PhysicsCases.TickSeconds);

        Vector3 longAxis = Vector3.Transform(Vector3.UnitX, step.Ball.Orientation);
        PhysicsCases.AssertNear(
            FootballProperties.Reference.SpiralRadiansPerSecond, step.Ball.AngularVelocityRadiansPerSecond.Length(),
            0.01f);
        PhysicsCases.AssertNear(longAxis, Vector3.Normalize(step.Ball.AngularVelocityRadiansPerSecond), 0.0001f);
    }

    [Fact]
    public void Step_SpiralKeepsLongAxisAndTumbleRotatesIt()
    {
        var velocity = new Vector3(10, 0, 0);
        var halfExtents = new Vector2(100, 100);
        var spiral = PhysicsCases.InFlight(
            new Vector3(0, 0, 40), velocity, new Vector3(49, 0, 0), Quaternion.Identity);
        var tumble = PhysicsCases.InFlight(
            new Vector3(0, 0, 40), velocity, new Vector3(0, 20, 0), Quaternion.Identity);

        for (int tick = 0; tick < 60; tick++)
        {
            spiral = FootballPhysics.Step(
                spiral, FootballProperties.Reference, halfExtents, PhysicsCases.TickSeconds).Ball;
            tumble = FootballPhysics.Step(
                tumble, FootballProperties.Reference, halfExtents, PhysicsCases.TickSeconds).Ball;
        }

        Vector3 spiralAxis = Vector3.Transform(Vector3.UnitX, spiral.Orientation);
        PhysicsCases.AssertNear(Vector3.UnitX, spiralAxis, 0.0001f);
        PhysicsCases.AssertNear(1, spiral.Orientation.Length(), 0.00001f);

        Vector3 tumbleAxis = Vector3.Transform(Vector3.UnitX, tumble.Orientation);
        Vector3 expectedTumbleAxis = Vector3.Transform(
            Vector3.UnitX, Quaternion.CreateFromAxisAngle(Vector3.UnitY, 20));
        PhysicsCases.AssertNear(expectedTumbleAxis, tumbleAxis, 0.001f);
        Assert.True(MathF.Abs(tumbleAxis.Z) > 0.5f, $"A tumble must rotate the long axis: {tumbleAxis}.");
        PhysicsCases.AssertNear(1, tumbleAxis.Length(), 0.0001f);
        PhysicsCases.AssertNear(1, tumble.Orientation.Length(), 0.00001f);
    }

    [Fact]
    public void Step_ExtremeVacuumApexStaysWithinTheBoundedHeightRange()
    {
        FootballProperties properties = PhysicsCases.Vacuum;
        var halfExtents = new Vector2(1000, 1000);
        BallSnapshot ball = PhysicsCases.InFlight(
            new Vector3(0, 0, 2), new Vector3(0, 0, FootballPhysics.MaximumBallSpeedMetersPerSecond));
        bool contacted = false;

        for (int tick = 0; tick < 900 && !contacted; tick++)
        {
            BallStep step = FootballPhysics.Step(
                ball, properties, halfExtents, PhysicsCases.TickSeconds);
            contacted = step.GroundContact;
            ball = step.Ball;
            Assert.True(float.IsFinite(ball.PositionMeters.Z));
            Assert.InRange(ball.PositionMeters.Z, -1, 250);
        }

        Assert.True(contacted);
    }

    [Fact]
    public void Step_DefaultSpiralIsDeterministic()
    {
        var ball = PhysicsCases.InFlight(
            new Vector3(0, 0, 20), new Vector3(9, -4, 3), Vector3.Zero);
        BallStep first = FootballPhysics.Step(
            ball, FootballProperties.Reference, new Vector2(50, 25), PhysicsCases.TickSeconds);
        BallStep second = FootballPhysics.Step(
            ball, FootballProperties.Reference, new Vector2(50, 25), PhysicsCases.TickSeconds);

        Assert.Equal(first, second);
        Assert.Equal(first.Ball.AngularVelocityRadiansPerSecond, second.Ball.AngularVelocityRadiansPerSecond);
    }
}
