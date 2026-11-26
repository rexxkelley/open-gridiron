// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Passing;
using Xunit;

namespace OpenGridiron.Tests.PassingPhysics;

/// <summary>Finite ranges, bounded predictions and rejected invalid inputs.</summary>
public sealed class FootballPhysicsValidationTests
{
    private static readonly FootballProperties Properties = FootballProperties.Reference;
    private static readonly Vector2 HalfExtents = new(100, 100);
    private static readonly BallSnapshot ValidBall = PhysicsCases.InFlight(
        new Vector3(0, 0, 5), new Vector3(5, 0, 2));

    [Fact]
    public void ReferenceProperties_AreCompatibleWithTheQuarterbackCap()
    {
        FootballProperties.Reference.Validate();
        Assert.True(
            FootballPhysics.MaximumBallSpeedMetersPerSecond
            > QuarterbackAttributes.Reference.MaximumThrowMetersPerSecond);
        Assert.True(FootballPhysics.MaximumPredictionSeconds > 0);
        Assert.True(FootballPhysics.MaximumStepSeconds >= 1f / 60f);
    }

    [Fact]
    public void Step_RejectsInvalidProperties()
    {
        FootballProperties invalid = Properties with { QuadraticDrag = 0.5f };
        Assert.Throws<ArgumentOutOfRangeException>(
            () => FootballPhysics.Step(ValidBall, invalid, HalfExtents, PhysicsCases.TickSeconds));
        Assert.Throws<ArgumentNullException>(
            () => FootballPhysics.Step(ValidBall, null!, HalfExtents, PhysicsCases.TickSeconds));
    }

    [Fact]
    public void Step_RejectsNonFiniteBallState()
    {
        BallAssertThrows(ValidBall with { PositionMeters = new Vector3(float.NaN, 0, 1) });
        BallAssertThrows(ValidBall with { PositionMeters = new Vector3(0, 0, float.PositiveInfinity) });
        BallAssertThrows(ValidBall with { VelocityMetersPerSecond = new Vector3(0, float.NaN, 0) });
        BallAssertThrows(ValidBall with { AngularVelocityRadiansPerSecond = new Vector3(0, 0, float.NaN) });
        BallAssertThrows(ValidBall with { Orientation = new Quaternion(float.NaN, 0, 0, 1) });
        BallAssertThrows(ValidBall with { Orientation = Quaternion.Zero });
    }

    [Fact]
    public void Step_RejectsOutOfRangeBallState()
    {
        BallAssertThrows(ValidBall with
        {
            VelocityMetersPerSecond = new Vector3(
                FootballPhysics.MaximumBallStepSpeedMetersPerSecond + 1, 0, 0)
        });
        BallAssertThrows(ValidBall with
        {
            AngularVelocityRadiansPerSecond = new Vector3(
                0, 0, FootballPhysics.MaximumAngularSpeedRadiansPerSecond + 1)
        });
        BallAssertThrows(ValidBall with { PositionMeters = new Vector3(0, 0, 251) });
        BallAssertThrows(ValidBall with { PositionMeters = new Vector3(10000, 0, 1) });
    }

    [Fact]
    public void Step_RejectsInvalidIntervalsAndBounds()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => FootballPhysics.Step(ValidBall, Properties, HalfExtents, 0));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => FootballPhysics.Step(ValidBall, Properties, HalfExtents, -0.01f));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => FootballPhysics.Step(ValidBall, Properties, HalfExtents, float.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => FootballPhysics.Step(ValidBall, Properties, HalfExtents,
                FootballPhysics.MaximumStepSeconds + 0.01f));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => FootballPhysics.Step(ValidBall, Properties, Vector2.Zero, PhysicsCases.TickSeconds));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => FootballPhysics.Step(ValidBall, Properties, new Vector2(-1, 10), PhysicsCases.TickSeconds));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => FootballPhysics.Step(ValidBall, Properties, new Vector2(float.NaN, 10), PhysicsCases.TickSeconds));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => FootballPhysics.Step(ValidBall, Properties,
                new Vector2(FootballPhysics.MaximumHalfExtentMeters + 1, 10), PhysicsCases.TickSeconds));
    }

    [Fact]
    public void PredictPosition_RejectsInvalidHorizonsAndInputs()
    {
        var origin = new Vector3(0, 0, 3);
        var velocity = new Vector3(10, 0, 5);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => FootballPhysics.PredictPosition(origin, velocity, Properties, 0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => FootballPhysics.PredictPosition(origin, velocity, Properties,
                PhysicsCases.TickSeconds, -1));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => FootballPhysics.PredictPosition(origin, velocity, Properties,
                PhysicsCases.TickSeconds, float.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => FootballPhysics.PredictPosition(origin, velocity, Properties,
                PhysicsCases.TickSeconds, FootballPhysics.MaximumPredictionSeconds + 0.1f));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => FootballPhysics.PredictPosition(new Vector3(float.NaN, 0, 3), velocity,
                Properties, PhysicsCases.TickSeconds, 1));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => FootballPhysics.PredictPosition(origin,
                new Vector3(0, 0, FootballPhysics.MaximumBallSpeedMetersPerSecond + 1),
                Properties, PhysicsCases.TickSeconds, 1));
    }

    [Fact]
    public void PredictLanding_RejectsInvalidBoundsAndHorizons()
    {
        var origin = new Vector3(0, 0, 3);
        var velocity = new Vector3(10, 0, 5);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => FootballPhysics.PredictLanding(origin, velocity, Properties, Vector2.Zero,
                PhysicsCases.TickSeconds));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => FootballPhysics.PredictLanding(origin, velocity, Properties, HalfExtents, 0));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => FootballPhysics.PredictLanding(
                new Vector3(10000, 0, 3), velocity, Properties, HalfExtents, PhysicsCases.TickSeconds));
    }

    [Fact]
    public void PredictLanding_IsBoundedWhenNoContactExists()
    {
        FootballProperties floating = Properties with
        {
            GravityMetersPerSecondSquared = 0,
            QuadraticDrag = 0
        };
        var origin = new Vector3(0, 0, 5);
        var velocity = new Vector3(1, 0, 0);

        Vector3 landing = FootballPhysics.PredictLanding(
            origin, velocity, floating, new Vector2(1000, 1000), PhysicsCases.TickSeconds);

        PhysicsCases.AssertNear(
            origin + velocity * FootballPhysics.MaximumPredictionSeconds, landing, 0.001f);
        Assert.True(float.IsFinite(landing.X) && float.IsFinite(landing.Y) && float.IsFinite(landing.Z));
    }

    [Fact]
    public void PredictLanding_TerminatesForAnExtremeButValidUpwardThrow()
    {
        var origin = new Vector3(0, 0, 2);
        var velocity = new Vector3(0, 0, FootballPhysics.MaximumBallSpeedMetersPerSecond);

        Vector3 landing = FootballPhysics.PredictLanding(
            origin, velocity, FootballProperties.Reference, HalfExtents, PhysicsCases.TickSeconds);

        PhysicsCases.AssertNear(Properties.RadiusMeters, landing.Z, 0.0001f);
        Assert.InRange(landing.X, -HalfExtents.X, HalfExtents.X);
        Assert.InRange(landing.Y, -HalfExtents.Y, HalfExtents.Y);
        Assert.True(float.IsFinite(landing.X) && float.IsFinite(landing.Y));
    }

    [Fact]
    public void PredictPosition_IsFiniteAcrossTheBoundedHorizon()
    {
        var origin = new Vector3(0, 0, 50);
        var velocity = new Vector3(20, 0, 40);

        Vector3 position = FootballPhysics.PredictPosition(
            origin, velocity, FootballProperties.Reference,
            PhysicsCases.TickSeconds, FootballPhysics.MaximumPredictionSeconds);

        Assert.True(float.IsFinite(position.X) && float.IsFinite(position.Y) && float.IsFinite(position.Z));
    }

    [Fact]
    public void Step_RejectsUndefinedPhase()
    {
        BallSnapshot undefined = ValidBall with { Phase = (BallPhase)99 };
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            FootballPhysics.Step(undefined, Properties, HalfExtents, PhysicsCases.TickSeconds));
    }

    private static void BallAssertThrows(BallSnapshot ball)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            FootballPhysics.Step(ball, Properties, HalfExtents, PhysicsCases.TickSeconds));
    }
}
