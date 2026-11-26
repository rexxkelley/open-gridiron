// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.ContactFumbles;

/// <summary>M3-06 seeded carrier strips and quarterback throw-preparation strips.</summary>
public sealed class ContactFumbleEvaluationTests
{
    private const ulong FumbleSeed = 3;
    private const ulong NoDrawSeed = 10;

    [Fact]
    public void EvaluateContact_LowIntensityConsumesNoDrawAndCannotFumble()
    {
        ContactBody carrier = FumbleCases.Carrier(attributes: FumbleCases.LowSecurityCarrier);
        ContactBody contact = FumbleCases.Defender();
        var random = new SplitMix64(NoDrawSeed);

        FumbleDecision decision = Fumbles.EvaluateContact(carrier, contact, 0.2f, false, ref random);

        Assert.Equal(FumbleDecision.None, decision);
        Assert.Equal(NoDrawSeed, random.State);
    }

    [Fact]
    public void EvaluateContact_AtThresholdConsumesNoDraw()
    {
        ContactBody carrier = FumbleCases.Carrier(attributes: FumbleCases.LowSecurityCarrier);
        ContactBody contact = FumbleCases.Defender();
        var random = new SplitMix64(NoDrawSeed);

        FumbleDecision decision = Fumbles.EvaluateContact(
            carrier, contact, Fumbles.ContactEvaluationThreshold, false, ref random);

        Assert.False(decision.Fumbled);
        Assert.Equal(FumbleReason.None, decision.Reason);
        Assert.Equal(NoDrawSeed, random.State);
    }

    [Fact]
    public void EvaluateContact_HighIntensityBlindsideLowSecurityFumblesOnTheContactSide()
    {
        ContactBody carrier = FumbleCases.Carrier(
            attributes: FumbleCases.LowSecurityCarrier, balance: 0.5f);
        ContactBody contact = FumbleCases.Defender();
        var random = new SplitMix64(FumbleSeed);

        FumbleDecision decision = Fumbles.EvaluateContact(carrier, contact, 0.95f, false, ref random);

        Assert.True(decision.Fumbled);
        Assert.Equal(FumbleReason.CollisionStrip, decision.Reason);
        Assert.Equal(SplitMix64.StateAfter(FumbleSeed, 1), random.State);
        FumbleCases.AssertDecisionIsBounded(decision, carrier);

        Vector2 away = Vector2.Normalize(new Vector2(
            carrier.PositionMeters.X - contact.PositionMeters.X,
            carrier.PositionMeters.Y - contact.PositionMeters.Y));
        var planarVelocity = new Vector2(
            decision.ReleaseVelocityMetersPerSecond.X, decision.ReleaseVelocityMetersPerSecond.Y);
        Assert.True(
            Vector2.Dot(planarVelocity, away) > 0,
            "A stripped football must leave away from the contact.");

        var towardContact = new Vector2(-away.X, -away.Y);
        var releaseOffset = new Vector2(
            decision.ReleasePositionMeters.X - carrier.PositionMeters.X,
            decision.ReleasePositionMeters.Y - carrier.PositionMeters.Y);
        Assert.True(
            Vector2.Dot(releaseOffset, towardContact) > 0,
            "The release must start on the contact side of the carrier.");
    }

    [Fact]
    public void EvaluateContact_AboveThresholdConsumesOneDrawEvenWithoutAFumble()
    {
        ContactBody carrier = FumbleCases.Carrier(
            attributes: FumbleCases.EliteSecurityCarrier, balance: 1f);
        ContactBody contact = FumbleCases.Defender();
        var random = new SplitMix64(1);

        FumbleDecision decision = Fumbles.EvaluateContact(carrier, contact, 0.4f, false, ref random);

        Assert.False(decision.Fumbled);
        Assert.Equal(SplitMix64.StateAfter(1, 1), random.State);
    }

    [Fact]
    public void EvaluateThrowHit_AboveThresholdConsumesOneDrawEvenWithoutAFumble()
    {
        ContactBody quarterback = FumbleCases.Quarterback(
            attributes: ContactProfiles.Quarterback with
            {
                BallSecurity = 0.95f,
                ContactStability = 1f
            });
        var random = new SplitMix64(1);

        FumbleDecision decision = Fumbles.EvaluateThrowHit(quarterback, 0.56f, ref random);

        Assert.False(decision.Fumbled);
        Assert.Equal(SplitMix64.StateAfter(1, 1), random.State);
    }

    [Fact]
    public void EvaluateContact_IsDeterministicForTheSameSeed()
    {
        ContactBody carrier = FumbleCases.Carrier(
            attributes: FumbleCases.LowSecurityCarrier, balance: 0.5f);
        ContactBody contact = FumbleCases.Defender();
        var firstRandom = new SplitMix64(FumbleSeed);
        var secondRandom = new SplitMix64(FumbleSeed);

        FumbleDecision first = Fumbles.EvaluateContact(carrier, contact, 0.95f, false, ref firstRandom);
        FumbleDecision second = Fumbles.EvaluateContact(carrier, contact, 0.95f, false, ref secondRandom);

        Assert.Equal(first, second);
        Assert.Equal(firstRandom.State, secondRandom.State);
    }

    [Fact]
    public void EvaluateContact_FrontSideBracingLowersRiskVersusABlindsideHit()
    {
        ContactBody carrier = FumbleCases.Carrier(
            attributes: FumbleCases.LowSecurityCarrier, balance: 0.5f);
        ContactBody front = FumbleCases.Defender(position: new Vector3(1, 0, 0));
        ContactBody behind = FumbleCases.Defender(position: new Vector3(-1, 0, 0));
        var frontRandom = new SplitMix64(4);
        var behindRandom = new SplitMix64(4);

        FumbleDecision frontDecision = Fumbles.EvaluateContact(
            carrier, front, 0.95f, false, ref frontRandom);
        FumbleDecision behindDecision = Fumbles.EvaluateContact(
            carrier, behind, 0.95f, false, ref behindRandom);

        Assert.False(frontDecision.Fumbled);
        Assert.True(behindDecision.Fumbled);
    }

    [Fact]
    public void EvaluateContact_BallSideExposureRaisesRiskVersusTheOffBallSide()
    {
        ContactBody carrier = FumbleCases.Carrier(
            attributes: FumbleCases.LowSecurityCarrier, balance: 0.5f);
        ContactBody ballSide = FumbleCases.Defender(position: new Vector3(0, -1, 0));
        ContactBody offBallSide = FumbleCases.Defender(position: new Vector3(0, 1, 0));
        var ballSideRandom = new SplitMix64(4);
        var offBallSideRandom = new SplitMix64(4);

        FumbleDecision ballSideDecision = Fumbles.EvaluateContact(
            carrier, ballSide, 0.95f, false, ref ballSideRandom);
        FumbleDecision offBallSideDecision = Fumbles.EvaluateContact(
            carrier, offBallSide, 0.95f, false, ref offBallSideRandom);

        Assert.True(ballSideDecision.Fumbled);
        Assert.False(offBallSideDecision.Fumbled);
    }

    [Fact]
    public void EvaluateContact_DownedCarrierSelectsTackleStrip()
    {
        ContactBody carrier = FumbleCases.Carrier(
            attributes: FumbleCases.LowSecurityCarrier, balance: 0.5f);
        ContactBody contact = FumbleCases.Defender();
        var random = new SplitMix64(FumbleSeed);

        FumbleDecision decision = Fumbles.EvaluateContact(carrier, contact, 0.95f, true, ref random);

        Assert.True(decision.Fumbled);
        Assert.Equal(FumbleReason.TackleStrip, decision.Reason);
        FumbleCases.AssertDecisionIsBounded(decision, carrier);
    }

    [Fact]
    public void EvaluateContact_SecurityBatchSeparatesLowAndHighBallSecurity()
    {
        ContactBody contact = FumbleCases.Defender();
        ContactBody lowSecurity = FumbleCases.Carrier(
            attributes: FumbleCases.LowSecurityCarrier, balance: 0.5f);
        ContactBody highSecurity = FumbleCases.Carrier(
            attributes: FumbleCases.EliteSecurityCarrier, balance: 0.5f);
        int lowFumbles = 0;
        int highFumbles = 0;

        for (int seed = 1; seed <= 20; seed++)
        {
            var lowRandom = new SplitMix64((ulong)seed);
            var highRandom = new SplitMix64((ulong)seed);
            if (Fumbles.EvaluateContact(lowSecurity, contact, 0.95f, true, ref lowRandom).Fumbled)
            {
                lowFumbles++;
            }

            if (Fumbles.EvaluateContact(highSecurity, contact, 0.95f, true, ref highRandom).Fumbled)
            {
                highFumbles++;
            }
        }

        Assert.True(
            lowFumbles >= 10 * Math.Max(highFumbles, 1),
            $"Low security fumbled {lowFumbles}/20 versus high security {highFumbles}/20; "
            + "the low profile must fumble at least an order of magnitude more often.");
    }

    [Fact]
    public void EvaluateThrowHit_LowIntensityConsumesNoDraw()
    {
        ContactBody quarterback = FumbleCases.Quarterback();
        var random = new SplitMix64(NoDrawSeed);

        FumbleDecision decision = Fumbles.EvaluateThrowHit(
            quarterback, Fumbles.ThrowHitEvaluationThreshold, ref random);

        Assert.Equal(FumbleDecision.None, decision);
        Assert.Equal(NoDrawSeed, random.State);
    }

    [Fact]
    public void EvaluateThrowHit_HighIntensityStripsWhilePreparing()
    {
        ContactBody quarterback = FumbleCases.Quarterback();
        var random = new SplitMix64(NoDrawSeed);

        FumbleDecision decision = Fumbles.EvaluateThrowHit(quarterback, 0.95f, ref random);

        Assert.True(decision.Fumbled);
        Assert.Equal(FumbleReason.HitWhilePreparing, decision.Reason);
        Assert.Equal(SplitMix64.StateAfter(NoDrawSeed, 1), random.State);
        FumbleCases.AssertDecisionIsBounded(decision, quarterback);

        // A stationary passer is treated as absorbing a front-side pocket hit.
        Assert.True(
            decision.ReleaseVelocityMetersPerSecond.X < 0,
            "A stationary passer's strip must travel backward relative to his facing.");
        Assert.Equal(0.20f, decision.ReleasePositionMeters.X, 4);
        Assert.Equal(-0.16f, decision.ReleasePositionMeters.Y, 4);
    }

    [Fact]
    public void EvaluateThrowHit_MovingQuarterbackReleasesAlongHisMomentum()
    {
        ContactBody quarterback = FumbleCases.Quarterback(velocity: new Vector3(3, 0, 0));
        var random = new SplitMix64(NoDrawSeed);

        FumbleDecision decision = Fumbles.EvaluateThrowHit(quarterback, 0.95f, ref random);

        Assert.True(decision.Fumbled);
        Assert.True(
            decision.ReleaseVelocityMetersPerSecond.X > 0,
            "A moving passer's strip must follow the approximated hit direction.");
    }

    [Fact]
    public void EvaluateContact_RejectsInvalidInputs()
    {
        ContactBody carrier = FumbleCases.Carrier();
        ContactBody contact = FumbleCases.Defender();
        var random = new SplitMix64(1);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => Fumbles.EvaluateContact(carrier, contact, float.NaN, false, ref random));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => Fumbles.EvaluateContact(carrier, contact, 1.01f, false, ref random));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => Fumbles.EvaluateContact(carrier, contact, -0.01f, false, ref random));
        Assert.Throws<ArgumentException>(
            () => Fumbles.EvaluateContact(
                carrier with { PositionMeters = new Vector3(float.NaN, 0, 0) },
                contact, 0.5f, false, ref random));
        ContactBody unknownStatus = carrier with { Status = (ContactStatus)99 };
        Assert.Throws<ArgumentException>(
            () => Fumbles.EvaluateContact(unknownStatus, contact, 0.5f, false, ref random));
        ContactBody invalidAttributes = carrier with
        {
            Attributes = ContactProfiles.RunningBack with { Strength = 2f }
        };
        Assert.Throws<ArgumentOutOfRangeException>(
            () => Fumbles.EvaluateContact(invalidAttributes, contact, 0.5f, false, ref random));
        ContactBody missingAttributes = carrier with { Attributes = null! };
        Assert.Throws<ArgumentException>(
            () => Fumbles.EvaluateContact(missingAttributes, contact, 0.5f, false, ref random));
        Assert.Throws<ArgumentException>(
            () => Fumbles.EvaluateContact(
                carrier, FumbleCases.Defender(playerId: carrier.Player.Value), 0.5f, false, ref random));
        Assert.Throws<ArgumentException>(
            () => Fumbles.EvaluateContact(
                carrier, FumbleCases.Defender(slot: carrier.Slot), 0.5f, false, ref random));
    }

    [Fact]
    public void EvaluateThrowHit_RejectsInvalidInputs()
    {
        ContactBody quarterback = FumbleCases.Quarterback();
        var random = new SplitMix64(1);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => Fumbles.EvaluateThrowHit(quarterback, float.PositiveInfinity, ref random));
        Assert.Throws<ArgumentException>(
            () => Fumbles.EvaluateThrowHit(
                quarterback with { VelocityMetersPerSecond = new Vector3(0, 0, float.NaN) }, 0.6f, ref random));
    }
}
