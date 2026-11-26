// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Passing;
using Xunit;

namespace OpenGridiron.Tests.PassingPhysics;

/// <summary>Shared ball fixtures and numeric assertions for the independent physics tests.</summary>
internal static class PhysicsCases
{
    internal const float TickSeconds = 1f / 60f;
    internal const float Radius = 0.086f;

    internal static FootballProperties Vacuum =>
        FootballProperties.Reference with { QuadraticDrag = 0 };

    internal static BallSnapshot InFlight(
        Vector3 position, Vector3 velocity, Vector3? angularVelocity = null,
        Quaternion? orientation = null) =>
        Ball(BallPhase.InFlight, position, velocity, angularVelocity, orientation);

    internal static BallSnapshot Ball(
        BallPhase phase, Vector3 position, Vector3 velocity, Vector3? angularVelocity = null,
        Quaternion? orientation = null) =>
        new(
            new FootballId(1),
            phase,
            phase is BallPhase.Possessed or BallPhase.Preparing ? new PlayerId(1) : null,
            position,
            velocity,
            orientation ?? FootballPhysics.Align(velocity),
            angularVelocity ?? Vector3.Zero);

    internal static void AssertNear(Vector3 expected, Vector3 actual, float tolerance)
    {
        Assert.True(
            Vector3.Distance(expected, actual) <= tolerance,
            $"Expected {expected} but got {actual} (distance {Vector3.Distance(expected, actual)} > {tolerance}).");
    }

    internal static void AssertNear(float expected, float actual, float tolerance)
    {
        Assert.True(
            MathF.Abs(expected - actual) <= tolerance,
            $"Expected {expected} but got {actual} (difference {MathF.Abs(expected - actual)} > {tolerance}).");
    }
}
