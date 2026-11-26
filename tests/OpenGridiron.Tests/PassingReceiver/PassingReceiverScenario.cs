// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;
using Xunit;

namespace OpenGridiron.Tests.PassingReceiver;

/// <summary>Shared poses, M1 stepping and bounded-value assertions for the passing receiver tests.</summary>
internal static class PassingReceiverScenario
{
    internal const int TickRateHz = 60;
    internal const float StepSeconds = 1f / TickRateHz;
    internal static readonly Vector2 PracticeHalfExtents = new(60f, 40f);

    internal static PlayerPhysicalProperties Physical => LocomotionProfiles.WideReceiver;

    internal static PlayerSnapshot PlayerAt(Vector3 position, double headingRadians = 0, Vector3? velocity = null) =>
        new(
            new EntityId(1),
            new PlayerId(1),
            new TeamId(1),
            new Vector3(position.X, position.Y, 0),
            velocity ?? Vector3.Zero,
            headingRadians);

    internal static PlayerSnapshot Move(PlayerSnapshot player, in MoveIntent intent) =>
        PlayerLocomotion.Advance(player, intent, Physical, StepSeconds, PracticeHalfExtents);

    internal static float PlanarSpeed(PlayerSnapshot player) =>
        new Vector2(player.VelocityMetersPerSecond.X, player.VelocityMetersPerSecond.Y).Length();

    internal static void AssertFiniteIntent(MoveIntent intent)
    {
        Assert.True(float.IsFinite(intent.Longitudinal), "Longitudinal intent must be finite.");
        Assert.True(float.IsFinite(intent.Lateral), "Lateral intent must be finite.");
        Assert.InRange(intent.Longitudinal, -1f, 1f);
        Assert.InRange(intent.Lateral, -1f, 1f);
    }

    internal static void AssertFiniteOpportunity(CatchOpportunity opportunity)
    {
        Assert.True(float.IsFinite(opportunity.Fraction), "Catch fraction must be finite.");
        Assert.True(float.IsFinite(opportunity.Quality), "Catch quality must be finite.");
        Assert.True(float.IsFinite(opportunity.Distance), "Catch distance must be finite.");
        Assert.InRange(opportunity.Fraction, 0f, 1f);
        Assert.InRange(opportunity.Quality, 0f, 1f);
        Assert.True(opportunity.Distance >= 0f, "Catch distance cannot be negative.");
    }
}
