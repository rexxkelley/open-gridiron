// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using Xunit;

namespace OpenGridiron.Tests.Contact;

/// <summary>Bodies, manifolds and assertions shared by the M3 passive-contact tests.</summary>
internal static class ContactScenario
{
    internal const float StepSeconds = ContactGeometry.TickSeconds;

    internal static readonly Vector2 HalfExtents = new(60f, 30f);

    internal static ContactAttributes Attributes(float stability = 0.75f) =>
        ContactAttributes.Reference with { ContactStability = stability };

    /// <summary>A body whose position is used exactly as supplied.</summary>
    internal static ContactBody Body(
        int slot,
        float x,
        float y,
        float velocityX = 0,
        float velocityY = 0,
        float mass = 90f,
        float radius = 0.35f,
        float traction = 1f,
        float stability = 0.75f,
        ContactStatus status = ContactStatus.Open,
        float balance = 1f) => new(
        slot,
        new PlayerId(slot + 1),
        new Vector3(x, y, 0),
        new Vector3(velocityX, velocityY, 0),
        0,
        mass,
        radius,
        traction,
        1.85f,
        Attributes(stability),
        status,
        balance);

    /// <summary>
    /// Builds the locomotion-proposed end pose for a body that started this tick at
    /// (<paramref name="startX"/>, <paramref name="startY"/>).
    /// </summary>
    internal static ContactBody EndBody(
        int slot,
        float startX,
        float startY,
        float velocityX,
        float velocityY,
        float mass = 90f,
        float radius = 0.35f,
        float traction = 1f,
        float stability = 0.75f,
        ContactStatus status = ContactStatus.Open,
        float balance = 1f) => Body(
        slot,
        startX + velocityX * StepSeconds,
        startY + velocityY * StepSeconds,
        velocityX,
        velocityY,
        mass,
        radius,
        traction,
        stability,
        status,
        balance);

    internal static (ContactManifold[] Candidates, int Count) Detect(params ContactBody[] bodies) =>
        Detect(HalfExtents, bodies);

    internal static (ContactManifold[] Candidates, int Count) Detect(Vector2 halfExtents, params ContactBody[] bodies)
    {
        var candidates = new ContactManifold[bodies.Length * (bodies.Length - 1) / 2];
        int count = ContactGeometry.Detect(bodies, candidates, halfExtents);
        return (candidates, count);
    }

    internal static ContactAdjustment[] Solve(
        ReadOnlySpan<ContactBody> bodies,
        ReadOnlySpan<ContactManifold> manifolds,
        ContactTuning? tuning = null)
    {
        var solver = new ContactSolver(tuning ?? ContactTuning.Reference);
        var adjustments = new ContactAdjustment[bodies.Length];
        solver.Solve(bodies, manifolds, adjustments, StepSeconds);
        return adjustments;
    }

    internal static ContactBody[] Apply(
        ReadOnlySpan<ContactBody> bodies, ReadOnlySpan<ContactAdjustment> adjustments)
    {
        var applied = new ContactBody[bodies.Length];
        for (int index = 0; index < bodies.Length; index++)
        {
            ContactBody body = bodies[index];
            applied[index] = body with
            {
                PositionMeters = body.PositionMeters + adjustments[index].PositionCorrectionMeters,
                VelocityMetersPerSecond = body.VelocityMetersPerSecond +
                    adjustments[index].VelocityAdjustmentMetersPerSecond
            };
        }

        return applied;
    }

    internal static float Speed(in ContactBody body) =>
        new Vector2(body.VelocityMetersPerSecond.X, body.VelocityMetersPerSecond.Y).Length();

    internal static Vector2 PlanarVelocity(in ContactBody body) =>
        new(body.VelocityMetersPerSecond.X, body.VelocityMetersPerSecond.Y);

    internal static double KineticEnergy(ReadOnlySpan<ContactBody> bodies)
    {
        double energy = 0;
        foreach (ContactBody body in bodies)
        {
            Vector2 velocity = PlanarVelocity(body);
            energy += 0.5 * body.MassKilograms * velocity.LengthSquared();
        }

        return energy;
    }

    internal static Vector2 Momentum(ReadOnlySpan<ContactBody> bodies)
    {
        Vector2 momentum = Vector2.Zero;
        foreach (ContactBody body in bodies)
        {
            momentum += PlanarVelocity(body) * body.MassKilograms;
        }

        return momentum;
    }

    internal static float Distance(in ContactBody first, in ContactBody second)
    {
        Vector2 delta = new(
            second.PositionMeters.X - first.PositionMeters.X,
            second.PositionMeters.Y - first.PositionMeters.Y);
        return delta.Length();
    }

    internal static void AssertFinite(ContactAdjustment adjustment)
    {
        Assert.True(float.IsFinite(adjustment.PositionCorrectionMeters.X) &&
            float.IsFinite(adjustment.PositionCorrectionMeters.Y) &&
            float.IsFinite(adjustment.PositionCorrectionMeters.Z));
        Assert.True(float.IsFinite(adjustment.VelocityAdjustmentMetersPerSecond.X) &&
            float.IsFinite(adjustment.VelocityAdjustmentMetersPerSecond.Y) &&
            float.IsFinite(adjustment.VelocityAdjustmentMetersPerSecond.Z));
        Assert.True(float.IsFinite(adjustment.BalanceDelta));
        Assert.InRange(adjustment.BalanceDelta, -0.5f, 0f);
    }

    internal static void AssertClose(float expected, float actual, float tolerance = 1e-4f) =>
        Assert.True(
            MathF.Abs(expected - actual) <= tolerance,
            $"Expected {expected} but found {actual} within tolerance {tolerance}.");
}
