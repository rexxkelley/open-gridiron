// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using Xunit;

namespace OpenGridiron.Tests.ContactFumbles;

/// <summary>Shared contact-body, skill and assertion fixtures for the M3-06 fumble and recovery tests.</summary>
internal static class FumbleCases
{
    internal const float TickSeconds = 1f / 60f;
    internal const float DefaultHeightMeters = 1.85f;
    internal const float HandHeightMeters = DefaultHeightMeters * 0.58f;
    internal const float DiagonalBehindRight = 0.70710678f;

    internal static ContactAttributes LowSecurityCarrier =>
        ContactProfiles.RunningBack with { BallSecurity = 0.3f };

    internal static ContactAttributes EliteSecurityCarrier =>
        ContactProfiles.RunningBack with { BallSecurity = 0.95f };

    internal static ContactAttributes SecuredCarrier =>
        ContactProfiles.RunningBack with { BallSecurity = 0.8f };

    internal static ContactAttributes EliteRecoverySkills =>
        ContactProfiles.RunningBack with
        {
            Anticipation = 1f,
            ContactStability = 1f,
            TackleReachMeters = 1f
        };

    internal static ContactAttributes PoorRecoverySkills =>
        ContactProfiles.OffensiveLineman with
        {
            Anticipation = 0f,
            ContactStability = 0f,
            TackleReachMeters = 1f
        };

    internal static ContactBody Carrier(
        ContactAttributes? attributes = null,
        Vector3? position = null,
        Vector3? velocity = null,
        double headingRadians = 0,
        float balance = 0.75f,
        ContactStatus status = ContactStatus.Open,
        int slot = 0,
        int playerId = 1) =>
        Body(
            slot, playerId, position ?? Vector3.Zero, velocity ?? Vector3.Zero, headingRadians,
            attributes ?? ContactProfiles.RunningBack, status, balance);

    internal static ContactBody Quarterback(
        ContactAttributes? attributes = null,
        Vector3? position = null,
        Vector3? velocity = null,
        double headingRadians = 0,
        float balance = 0.68f,
        ContactStatus status = ContactStatus.Open,
        int slot = 0,
        int playerId = 1) =>
        Body(
            slot, playerId, position ?? Vector3.Zero, velocity ?? Vector3.Zero, headingRadians,
            attributes ?? ContactProfiles.Quarterback, status, balance);

    internal static ContactBody Defender(
        ContactAttributes? attributes = null,
        Vector3? position = null,
        Vector3? velocity = null,
        double headingRadians = Math.PI,
        float balance = 0.8f,
        ContactStatus status = ContactStatus.Open,
        int slot = 1,
        int playerId = 2) =>
        Body(
            slot, playerId, position ?? BehindRight(), velocity ?? Vector3.Zero, headingRadians,
            attributes ?? ContactProfiles.Linebacker, status, balance);

    internal static Vector3 BehindRight() =>
        new(-DiagonalBehindRight, -DiagonalBehindRight, 0);

    internal static RecoveryCandidate Candidate(
        int playerId,
        float fraction,
        float distanceMeters,
        ContactStatus status = ContactStatus.Open,
        float balance = 1f,
        int slot = 0) =>
        new(slot, new PlayerId(playerId), fraction, distanceMeters, status, balance);

    internal static void AssertFinite(Vector3 value)
    {
        Assert.True(
            float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z),
            $"Expected a finite vector but got {value}.");
    }

    internal static void AssertFinite(Quaternion value) =>
        Assert.True(
            float.IsFinite(value.X) && float.IsFinite(value.Y)
            && float.IsFinite(value.Z) && float.IsFinite(value.W),
            $"Expected a finite quaternion but got {value}.");

    internal static void AssertDecisionIsBounded(in FumbleDecision decision, in ContactBody carrier)
    {
        AssertFinite(decision.ReleasePositionMeters);
        AssertFinite(decision.ReleaseVelocityMetersPerSecond);
        AssertFinite(decision.ReleaseAngularVelocityRadiansPerSecond);
        Assert.InRange(
            decision.ReleaseVelocityMetersPerSecond.Length(),
            0.1f,
            Fumbles.MaximumFumbleReleaseSpeedMetersPerSecond + 0.0001f);
        Assert.InRange(
            decision.ReleaseAngularVelocityRadiansPerSecond.Length(),
            0f,
            Fumbles.MaximumTumbleAngularSpeedRadiansPerSecond + 0.0001f);
        Assert.Equal(
            carrier.HeightMeters * 0.58f, decision.ReleasePositionMeters.Z, 4);
    }

    private static ContactBody Body(
        int slot,
        int playerId,
        Vector3 position,
        Vector3 velocity,
        double headingRadians,
        ContactAttributes attributes,
        ContactStatus status,
        float balance) =>
        new(
            slot,
            new PlayerId(playerId),
            position,
            velocity,
            headingRadians,
            95f,
            attributes.CollisionRadiusMeters,
            1f,
            DefaultHeightMeters,
            attributes,
            status,
            balance);
}
