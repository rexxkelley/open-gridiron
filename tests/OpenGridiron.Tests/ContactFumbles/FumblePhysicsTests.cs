// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;
using Xunit;

namespace OpenGridiron.Tests.ContactFumbles;

/// <summary>M3-06 loose-ball releases driven through the existing M2 football physics.</summary>
public sealed class FumblePhysicsTests
{
    [Fact]
    public void FumbleRelease_SettlesInsideBoundsThroughReusedM2Physics()
    {
        ContactBody carrier = FumbleCases.Carrier(
            attributes: FumbleCases.LowSecurityCarrier, balance: 0.5f);
        ContactBody contact = FumbleCases.Defender();
        var random = new SplitMix64(10);
        FumbleDecision decision = Fumbles.EvaluateContact(carrier, contact, 0.55f, true, ref random);
        Assert.True(decision.Fumbled);

        var ball = new BallSnapshot(
            new FootballId(1),
            BallPhase.Loose,
            null,
            decision.ReleasePositionMeters,
            decision.ReleaseVelocityMetersPerSecond,
            FootballPhysics.Align(decision.ReleaseVelocityMetersPerSecond),
            decision.ReleaseAngularVelocityRadiansPerSecond);
        FootballProperties properties = FootballProperties.Reference;
        var halfExtents = new Vector2(50, 30);
        bool groundContact = false;

        for (int tick = 0; tick < 120; tick++)
        {
            BallStep step = FootballPhysics.Step(ball, properties, halfExtents, FumbleCases.TickSeconds);
            ball = step.Ball;
            groundContact |= step.GroundContact;

            FumbleCases.AssertFinite(ball.PositionMeters);
            FumbleCases.AssertFinite(ball.VelocityMetersPerSecond);
            FumbleCases.AssertFinite(ball.AngularVelocityRadiansPerSecond);
            FumbleCases.AssertFinite(ball.Orientation);
            Assert.InRange(ball.PositionMeters.X, -halfExtents.X, halfExtents.X);
            Assert.InRange(ball.PositionMeters.Y, -halfExtents.Y, halfExtents.Y);
            Assert.True(
                ball.PositionMeters.Z >= properties.RadiusMeters - 0.0001f,
                $"The loose ball sank below the ground at tick {tick}: {ball.PositionMeters.Z}.");
            Assert.Equal(BallPhase.Loose, ball.Phase);
        }

        Assert.True(groundContact, "The released football must reach the ground within two seconds.");
        Assert.True(
            ball.VelocityMetersPerSecond.Length() <= 0.5f,
            $"The football should settle within two seconds but still moves at "
            + $"{ball.VelocityMetersPerSecond.Length()} m/s.");
        Assert.InRange(
            ball.PositionMeters.Z, properties.RadiusMeters - 0.0001f, properties.RadiusMeters + 0.001f);
    }

    [Fact]
    public void FumbleRelease_CapsAtTheDocumentedSpeedWithHighCarrierMomentum()
    {
        ContactBody carrier = FumbleCases.Carrier(
            attributes: FumbleCases.LowSecurityCarrier,
            velocity: new Vector3(20, 20, 0),
            balance: 0.5f);
        ContactBody contact = FumbleCases.Defender();
        var random = new SplitMix64(3);

        FumbleDecision decision = Fumbles.EvaluateContact(carrier, contact, 0.95f, true, ref random);

        Assert.True(decision.Fumbled);
        FumbleCases.AssertDecisionIsBounded(decision, carrier);
        Assert.Equal(
            Fumbles.MaximumFumbleReleaseSpeedMetersPerSecond,
            decision.ReleaseVelocityMetersPerSecond.Length(),
            3);
    }

    [Fact]
    public void FumbleRelease_RemainsDirectedAwayAndCappedWhenCarrierMomentumOpposesTheStrip()
    {
        ContactBody carrier = FumbleCases.Carrier(
            attributes: FumbleCases.LowSecurityCarrier,
            velocity: new Vector3(-8, -8, 0),
            balance: 0.5f);
        ContactBody contact = FumbleCases.Defender();
        var random = new SplitMix64(3);

        FumbleDecision decision = Fumbles.EvaluateContact(carrier, contact, 0.95f, false, ref random);

        Assert.True(decision.Fumbled);
        FumbleCases.AssertDecisionIsBounded(decision, carrier);
        Vector2 away = Vector2.Normalize(new Vector2(
            carrier.PositionMeters.X - contact.PositionMeters.X,
            carrier.PositionMeters.Y - contact.PositionMeters.Y));
        var planarVelocity = new Vector2(
            decision.ReleaseVelocityMetersPerSecond.X, decision.ReleaseVelocityMetersPerSecond.Y);
        Assert.True(
            Vector2.Dot(planarVelocity, away) > 0,
            "Carrier momentum toward the contact must not reverse the strip direction.");
        Assert.True(decision.ReleaseVelocityMetersPerSecond.Length()
            <= Fumbles.MaximumFumbleReleaseSpeedMetersPerSecond + 0.0001f);
    }
}
