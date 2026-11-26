// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.ContactBlocking;

/// <summary>Shared fixtures and invariant checks for the M3-04 blocking tests.</summary>
internal static class BlockingTestHarness
{
    internal const float TickSeconds = 1f / 60f;

    internal static ContactBody Body(
        int slot,
        int playerId,
        Vector2 position,
        Vector2 velocity,
        double headingRadians,
        ContactAttributes? attributes = null,
        float massKilograms = 100,
        float groundTraction = 1,
        float balance = 1,
        ContactStatus status = ContactStatus.Open,
        float collisionRadius = 0.4f,
        float heightMeters = 1.9f)
    {
        return new ContactBody(
            slot,
            new PlayerId(playerId),
            new Vector3(position.X, position.Y, 0),
            new Vector3(velocity.X, velocity.Y, 0),
            headingRadians,
            massKilograms,
            collisionRadius,
            groundTraction,
            heightMeters,
            attributes ?? ContactAttributes.Reference,
            status,
            balance);
    }

    internal static ContactAttributes Attributes(
        float strength = 0.7f,
        float blockTechnique = 0.7f,
        float shedTechnique = 0.6f,
        float contactStability = 0.75f,
        float balance = 0.75f,
        float grip = 0.7f,
        float anticipation = 0.7f,
        float momentumRetention = 0.7f,
        float collisionRadius = 0.4f)
    {
        return ContactAttributes.Reference with
        {
            Strength = strength,
            BlockTechnique = blockTechnique,
            ShedTechnique = shedTechnique,
            ContactStability = contactStability,
            Balance = balance,
            Grip = grip,
            Anticipation = anticipation,
            MomentumRetention = momentumRetention,
            CollisionRadiusMeters = collisionRadius
        };
    }

    internal static ContactManifold Manifold(
        in ContactBody first,
        in ContactBody second,
        Vector2? normal = null,
        float fraction = 0,
        float overlapMeters = 0.02f,
        float closingSpeed = 0)
    {
        Vector2 resolvedNormal = normal ?? Unit(
            new Vector2(
                second.PositionMeters.X - first.PositionMeters.X,
                second.PositionMeters.Y - first.PositionMeters.Y));
        return new ContactManifold(
            first.Slot, second.Slot, fraction, resolvedNormal, overlapMeters, closingSpeed);
    }

    internal static EngagementState Engagement(
        in ContactBody blocker,
        in ContactBody defender,
        EngagementLeverage leverage = EngagementLeverage.Neutral,
        long startedTick = 0)
    {
        return new EngagementState(blocker.Slot, defender.Slot, new SimulationTick(startedTick), leverage);
    }

    internal static BlockResult Engage(
        in ContactBody blocker,
        in ContactBody defender,
        ContactIntent intent,
        in ContactManifold manifold,
        ref SplitMix64 random,
        float dt = TickSeconds)
    {
        ulong before = random.State;
        BlockResult result = Blocking.Engage(blocker, defender, intent, manifold, dt, ref random);
        Assert.Equal(before, random.State);
        AssertFinite(result, dt);
        return result;
    }

    internal static BlockResult Sustain(
        in ContactBody blocker,
        in ContactBody defender,
        in EngagementState engagement,
        ContactIntent blockerIntent,
        ContactIntent defenderIntent,
        ref SplitMix64 random,
        float dt = TickSeconds)
    {
        ulong before = random.State;
        BlockResult result = Blocking.Sustain(
            blocker, defender, engagement, blockerIntent, defenderIntent, dt, ref random);
        Assert.Equal(before, random.State);
        AssertFinite(result, dt);
        return result;
    }

    internal static void AssertFinite(in BlockResult result, float dt)
    {
        Assert.True(Enum.IsDefined(result.Leverage));
        Assert.True(Enum.IsDefined(result.BlockerStatus));
        Assert.True(Enum.IsDefined(result.DefenderStatus));
        float limit = MathF.Min(
            Blocking.MaximumDisplacementMetersPerTick,
            Blocking.MaximumEngagementSpeedMetersPerSecond * dt) + 0.00001f;
        AssertBounded(result.BlockerDisplacementMeters, limit);
        AssertBounded(result.DefenderDisplacementMeters, limit);
        Assert.True(float.IsFinite(result.BlockerBalanceDelta));
        Assert.True(float.IsFinite(result.DefenderBalanceDelta));
        Assert.True(MathF.Abs(result.BlockerBalanceDelta) <= Blocking.MaximumBalanceDeltaPerTick + 0.00001f);
        Assert.True(MathF.Abs(result.DefenderBalanceDelta) <= Blocking.MaximumBalanceDeltaPerTick + 0.00001f);
    }

    internal static void AssertBounded(Vector3 displacement, float limit)
    {
        Assert.True(float.IsFinite(displacement.X));
        Assert.True(float.IsFinite(displacement.Y));
        Assert.True(float.IsFinite(displacement.Z));
        Assert.True(displacement.Length() <= limit,
            $"Displacement {displacement.Length()} exceeded {limit}.");
    }

    private static Vector2 Unit(Vector2 vector)
    {
        float length = vector.Length();
        return length > 0.0001f ? vector / length : Vector2.UnitX;
    }
}
