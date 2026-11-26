// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Passing;
using Xunit;

namespace OpenGridiron.Tests.PassingPhysics;

/// <summary>Swept ground and boundary contacts, first-hit ordering, bounce, roll and settling.</summary>
public sealed class FootballPhysicsContactTests
{
    [Fact]
    public void PredictLanding_MatchesVacuumAnalyticGroundContact()
    {
        FootballProperties properties = PhysicsCases.Vacuum;
        var origin = new Vector3(0, 0, 5);
        var velocity = new Vector3(10, 0, 0);
        var halfExtents = new Vector2(100, 100);
        float fallSeconds = MathF.Sqrt(
            2 * (origin.Z - properties.RadiusMeters) / properties.GravityMetersPerSecondSquared);

        Vector3 landing = FootballPhysics.PredictLanding(
            origin, velocity, properties, halfExtents, PhysicsCases.TickSeconds);
        var expected = new Vector3(10 * fallSeconds, 0, properties.RadiusMeters);

        PhysicsCases.AssertNear(expected, landing, 0.001f);
    }

    [Fact]
    public void PredictLanding_AgreesWithTheFirstSweptGroundContact()
    {
        FootballProperties properties = FootballProperties.Reference;
        var origin = new Vector3(0, 0, 3);
        var velocity = new Vector3(8, 0, 6);
        var halfExtents = new Vector2(100, 100);
        Vector3 predicted = FootballPhysics.PredictLanding(
            origin, velocity, properties, halfExtents, PhysicsCases.TickSeconds);

        BallStep step = FlyUntilContact(
            PhysicsCases.InFlight(origin, velocity), properties, halfExtents, 600, out _);

        Assert.True(step.GroundContact);
        Assert.False(step.OutOfBounds);
        PhysicsCases.AssertNear(predicted, step.SweepEnd, 0.0001f);
        PhysicsCases.AssertNear(properties.RadiusMeters, step.SweepEnd.Z, 0.00001f);
    }

    [Fact]
    public void Step_FirstGroundContactBouncesAndReportsTheContactPoint()
    {
        FootballProperties properties = PhysicsCases.Vacuum;
        var halfExtents = new Vector2(100, 100);
        var ball = PhysicsCases.InFlight(new Vector3(0, 0, 5), new Vector3(4, 0, 0));

        BallStep step = FlyUntilContact(ball, properties, halfExtents, 300, out _);
        float impactSpeed = MathF.Sqrt(
            2 * properties.GravityMetersPerSecondSquared * (5 - properties.RadiusMeters));

        Assert.True(step.GroundContact);
        Assert.False(step.OutOfBounds);
        Assert.Equal(step.SweepEnd, step.Ball.PositionMeters);
        PhysicsCases.AssertNear(properties.RadiusMeters, step.SweepEnd.Z, 0.00001f);
        PhysicsCases.AssertNear(
            impactSpeed * properties.Restitution, step.Ball.VelocityMetersPerSecond.Z, 0.01f);
        Assert.True(step.Ball.VelocityMetersPerSecond.X >= 0);
        Assert.True(step.Ball.VelocityMetersPerSecond.X <= 4);
    }

    [Fact]
    public void Step_BoundaryContactCanBeatGroundContact()
    {
        FootballProperties properties = FootballProperties.Reference;
        var halfExtents = new Vector2(5, 100);
        var ball = PhysicsCases.InFlight(new Vector3(0, 0, 3), new Vector3(10, 0, 2));

        BallStep step = FlyUntilContact(ball, properties, halfExtents, 120, out int ticks);

        Assert.True(step.OutOfBounds);
        Assert.False(step.GroundContact);
        Assert.InRange(ticks, 1, 119);
        PhysicsCases.AssertNear(5, step.SweepEnd.X, 0.00001f);
        Assert.True(step.SweepEnd.Z > properties.RadiusMeters);
        Assert.Equal(Vector3.Zero, step.Ball.VelocityMetersPerSecond);
        Assert.Equal(step.SweepEnd, step.Ball.PositionMeters);

        Vector3 predicted = FootballPhysics.PredictLanding(
            new Vector3(0, 0, 3), new Vector3(10, 0, 2), properties, halfExtents,
            PhysicsCases.TickSeconds);
        PhysicsCases.AssertNear(step.SweepEnd, predicted, 0.0001f);
    }

    [Fact]
    public void Step_GroundContactCanBeatBoundaryContact()
    {
        FootballProperties properties = FootballProperties.Reference;
        var halfExtents = new Vector2(100, 100);
        var ball = PhysicsCases.InFlight(new Vector3(0, 0, 1), new Vector3(2, 0, -1));

        BallStep step = FlyUntilContact(ball, properties, halfExtents, 300, out _);

        Assert.True(step.GroundContact);
        Assert.False(step.OutOfBounds);
        Assert.True(MathF.Abs(step.SweepEnd.X) < 100);
    }

    [Fact]
    public void Step_CornerContactChoosesTheEarliestHitDeterministically()
    {
        FootballProperties properties = PhysicsCases.Vacuum;
        var halfExtents = new Vector2(5, 5);
        var ball = PhysicsCases.InFlight(new Vector3(0, 0, 2), new Vector3(10, 10, 0));

        BallStep first = FlyUntilContact(ball, properties, halfExtents, 120, out _);
        BallStep second = FlyUntilContact(ball, properties, halfExtents, 120, out _);

        Assert.True(first.OutOfBounds);
        Assert.False(first.GroundContact);
        PhysicsCases.AssertNear(5, first.SweepEnd.X, 0.00001f);
        PhysicsCases.AssertNear(5, first.SweepEnd.Y, 0.00001f);
        Assert.True(first.SweepEnd.Z > properties.RadiusMeters);
        Assert.Equal(first, second);
    }

    [Fact]
    public void Step_StartingOnTheBoundaryMovingOutIsImmediateOutOfBounds()
    {
        FootballProperties properties = FootballProperties.Reference;
        var halfExtents = new Vector2(5, 5);
        var ball = PhysicsCases.InFlight(new Vector3(5, 0, 1), new Vector3(1, 0, 0));

        BallStep step = FootballPhysics.Step(
            ball, properties, halfExtents, PhysicsCases.TickSeconds);

        Assert.True(step.OutOfBounds);
        Assert.False(step.GroundContact);
        Assert.Equal(ball.PositionMeters, step.SweepStart);
        PhysicsCases.AssertNear(5, step.SweepEnd.X, 0.00001f);
        Assert.Equal(Vector3.Zero, step.Ball.VelocityMetersPerSecond);
        Assert.Equal(Vector3.Zero, step.Ball.AngularVelocityRadiansPerSecond);
    }

    [Fact]
    public void Step_HighSpeedGroundImpactDoesNotTunnel()
    {
        FootballProperties properties = PhysicsCases.Vacuum;
        var halfExtents = new Vector2(100, 100);
        var ball = PhysicsCases.InFlight(
            new Vector3(0, 0, properties.RadiusMeters + 0.05f), new Vector3(0, 0, -50));

        BallStep step = FootballPhysics.Step(
            ball, properties, halfExtents, PhysicsCases.TickSeconds);

        Assert.True(step.GroundContact);
        Assert.False(step.OutOfBounds);
        PhysicsCases.AssertNear(properties.RadiusMeters, step.SweepEnd.Z, 0.00001f);
        Assert.Equal(step.SweepEnd, step.Ball.PositionMeters);
    }

    [Fact]
    public void Step_HighSpeedBoundaryImpactDoesNotTunnel()
    {
        FootballProperties properties = PhysicsCases.Vacuum;
        var halfExtents = new Vector2(10, 10);
        var ball = PhysicsCases.InFlight(
            new Vector3(9.9f, 0, 2), new Vector3(50, 0, 0));

        BallStep step = FootballPhysics.Step(
            ball, properties, halfExtents, PhysicsCases.TickSeconds);

        Assert.True(step.OutOfBounds);
        Assert.False(step.GroundContact);
        PhysicsCases.AssertNear(10, step.SweepEnd.X, 0.00001f);
        Assert.Equal(step.SweepEnd, step.Ball.PositionMeters);
    }

    [Fact]
    public void Step_BouncesAndSettlesOnTheGroundWithinThePracticeBounds()
    {
        FootballProperties properties = FootballProperties.Reference;
        var halfExtents = new Vector2(100, 100);
        var ball = PhysicsCases.InFlight(new Vector3(0, 0, 3), new Vector3(4, 0, 1));
        int bounces = 0;

        for (int tick = 0; tick < 600; tick++)
        {
            BallStep step = FootballPhysics.Step(
                ball, properties, halfExtents, PhysicsCases.TickSeconds);
            if (step.GroundContact)
            {
                bounces++;
                Assert.False(step.OutOfBounds);
            }

            ball = step.Ball;
            Assert.True(Vector3.Distance(ball.PositionMeters, Vector3.Zero) < 200);
            Assert.True(float.IsFinite(ball.Orientation.X) && float.IsFinite(ball.Orientation.W));
        }

        Assert.True(bounces >= 2, $"Expected repeated bounces, observed {bounces}.");
        Assert.Equal(Vector3.Zero, ball.VelocityMetersPerSecond);
        Assert.Equal(Vector3.Zero, ball.AngularVelocityRadiansPerSecond);
        PhysicsCases.AssertNear(properties.RadiusMeters, ball.PositionMeters.Z, 0.00001f);
        Assert.True(float.IsFinite(ball.PositionMeters.X) && float.IsFinite(ball.PositionMeters.Y));

        BallStep resting = FootballPhysics.Step(
            ball, properties, halfExtents, PhysicsCases.TickSeconds);
        Assert.False(resting.GroundContact);
        Assert.False(resting.OutOfBounds);
        Assert.Equal(ball.PositionMeters, resting.Ball.PositionMeters);
    }

    [Fact]
    public void Step_LooseRollingBallDeceleratesAndStops()
    {
        FootballProperties properties = FootballProperties.Reference;
        var halfExtents = new Vector2(100, 100);
        var ball = PhysicsCases.Ball(
            BallPhase.Loose,
            new Vector3(0, 0, properties.RadiusMeters),
            new Vector3(4, 0, 0));

        float previousSpeed = 4;
        for (int tick = 0; tick < 180; tick++)
        {
            BallStep step = FootballPhysics.Step(
                ball, properties, halfExtents, PhysicsCases.TickSeconds);
            Assert.False(step.OutOfBounds);
            ball = step.Ball;
            float speed = new Vector2(
                ball.VelocityMetersPerSecond.X, ball.VelocityMetersPerSecond.Y).Length();
            Assert.True(speed <= previousSpeed + 0.0001f);
            previousSpeed = speed;
        }

        Assert.Equal(Vector3.Zero, ball.VelocityMetersPerSecond);
        PhysicsCases.AssertNear(properties.RadiusMeters, ball.PositionMeters.Z, 0.00001f);
        Assert.True(ball.PositionMeters.X > 0 && ball.PositionMeters.X < 4 * 3);
    }

    [Fact]
    public void Step_RollingBallCrossesTheBoundaryWithoutTunneling()
    {
        FootballProperties properties = FootballProperties.Reference;
        var halfExtents = new Vector2(2, 10);
        var ball = PhysicsCases.Ball(
            BallPhase.Loose,
            new Vector3(1, 0, properties.RadiusMeters),
            new Vector3(5, 0, 0));

        BallStep step = default;
        int ticks = 0;
        for (; ticks < 120; ticks++)
        {
            step = FootballPhysics.Step(
                ball, properties, halfExtents, PhysicsCases.TickSeconds);
            ball = step.Ball;
            if (step.OutOfBounds)
            {
                break;
            }
        }

        Assert.True(step.OutOfBounds);
        Assert.InRange(ticks, 1, 119);
        PhysicsCases.AssertNear(2, step.SweepEnd.X, 0.00001f);
        Assert.Equal(Vector3.Zero, step.Ball.VelocityMetersPerSecond);
    }

    private static BallStep FlyUntilContact(
        BallSnapshot ball, FootballProperties properties, Vector2 halfExtents, int maximumTicks,
        out int ticks)
    {
        for (ticks = 0; ticks < maximumTicks; ticks++)
        {
            BallStep step = FootballPhysics.Step(
                ball, properties, halfExtents, PhysicsCases.TickSeconds);
            if (step.GroundContact || step.OutOfBounds)
            {
                return step;
            }

            ball = step.Ball;
        }

        throw new Xunit.Sdk.XunitException(
            $"The ball did not contact the ground or boundary within {maximumTicks} ticks.");
    }
}
