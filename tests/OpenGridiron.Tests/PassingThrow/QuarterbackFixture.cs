// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;
using Xunit;

namespace OpenGridiron.Tests.PassingThrow;

internal static class QuarterbackFixture
{
    internal const float StepSeconds = 1f / 60f;
    internal static readonly Vector2 Bounds = new(60, 30);
    internal static readonly Vector3 ReleasePoint = new(0, 0, 1.9f);
    internal static readonly Vector3 ChestTarget = new(20, 0, 1.35f);

    internal static PlayerSnapshot Player(
        int id = 1,
        Vector3 position = default,
        Vector3 velocity = default,
        double headingRadians = 0) =>
        new(new EntityId(id), new PlayerId(id), new TeamId(1), position, velocity, headingRadians);

    internal static ThrowPlan Plan(
        Vector3 target,
        PassStyle style = PassStyle.Touch,
        float preference = 0,
        Vector2 placement = default,
        Vector3? origin = null,
        PlayerSnapshot? quarterback = null,
        PlayerSnapshot? receiver = null,
        QuarterbackAttributes? skill = null,
        FootballProperties? ball = null,
        Vector2? halfExtents = null,
        float dt = StepSeconds,
        ulong seed = 42)
    {
        var random = new SplitMix64(seed);
        return Quarterback.Plan(
            quarterback ?? Player(),
            origin ?? ReleasePoint,
            receiver,
            target,
            placement,
            style,
            preference,
            skill ?? QuarterbackAttributes.Reference,
            ball ?? FootballProperties.Reference,
            halfExtents ?? Bounds,
            dt,
            ref random);
    }

    internal static QuarterbackAttributes FullConfidence(
        float maximumSpeed = 30,
        float movingStrength = 1,
        float orientationSensitivity = 0) =>
        new(MaximumThrowMetersPerSecond: maximumSpeed, Accuracy: 1, ReleaseSpeed: 1, Footwork: 1,
            Mechanics: 1, MovingAccuracy: 1, MovingStrength: movingStrength,
            OrientationSensitivity: orientationSensitivity, Anticipation: 1);

    internal static float ElevationRadians(Vector3 velocity) =>
        MathF.Atan2(velocity.Z, MathF.Sqrt(velocity.X * velocity.X + velocity.Y * velocity.Y));

    internal static float ClosestApproach(
        Vector3 origin,
        ThrowPlan plan,
        Vector3 target,
        FootballProperties? ball = null,
        float seconds = 4)
    {
        FootballProperties properties = ball ?? FootballProperties.Reference;
        float best = Vector3.Distance(origin, target);
        int samples = Math.Max(1, (int)(seconds / (StepSeconds * 2)));
        for (int i = 1; i <= samples; i++)
        {
            Vector3 position = FootballPhysics.PredictPosition(
                origin, plan.Velocity, properties, StepSeconds, i * StepSeconds * 2);
            if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z))
            {
                break;
            }

            best = MathF.Min(best, Vector3.Distance(position, target));
        }

        return best;
    }
}
